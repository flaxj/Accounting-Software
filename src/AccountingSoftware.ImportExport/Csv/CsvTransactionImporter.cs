using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport;

/// <summary>One line of a loaded CSV file with its parse state.</summary>
public sealed class CsvImportLine
{
    internal CsvImportLine(int index, IReadOnlyList<string> fields) { Index = index; Fields = fields; }

    /// <summary>0-based position among the non-empty lines of the file.</summary>
    public int Index { get; }
    /// <summary>The raw field values.</summary>
    public IReadOnlyList<string> Fields { get; }
    /// <summary>True when the line is skipped (header/footer/alternate rows, or an error line when error lines are skipped).</summary>
    public bool Skipped { get; internal set; }
    /// <summary>Errors found on the line; empty when it parsed.</summary>
    public IReadOnlyList<string> Errors => ErrorList;
    /// <summary>All errors joined into one text ("" when none).</summary>
    public string ErrorText => string.Join("; ", ErrorList);

    internal List<string> ErrorList { get; } = new();
}

/// <summary>
/// CSV transaction import: loads a delimited or fixed-width file, maps columns to transaction and split
/// properties, validates every line and produces <see cref="ImportDraft"/>s for the <see cref="ImportSession"/>.
/// The book is not modified (except for account-name mappings saved through <see cref="MapAccount"/>).
/// </summary>
public sealed class CsvTransactionImporter
{
    private List<List<string>> _raw = new();
    private List<CsvImportLine> _lines = new();
    private List<ImportDraft> _drafts = new();
    private List<string> _unresolved = new();
    private string _text = "";
    private bool _built;

    /// <summary>Creates an importer for a book.</summary>
    public CsvTransactionImporter(Book book, CsvTransactionImportSettings? settings = null)
    {
        Book = book ?? throw new ArgumentNullException(nameof(book));
        Settings = settings ?? new CsvTransactionImportSettings();
    }

    /// <summary>The target book.</summary>
    public Book Book { get; }

    /// <summary>The settings; change them (or assign a preset's clone) and the lines are re-evaluated on the next call.</summary>
    public CsvTransactionImportSettings Settings { get; set; }

    /// <summary>When true, lines (in multi-split mode: whole transactions) with errors are skipped instead of blocking the import.</summary>
    public bool SkipErrorLines { get; set; }

    /// <summary>Loads file content given as text.</summary>
    public void Load(string text)
    {
        _text = text ?? "";
        _built = false;
    }

    /// <summary>Loads a file using <see cref="CsvImportSettings.Encoding"/> (a byte order mark wins).</summary>
    public void LoadFile(string path) => Load(ImportText.Decode(File.ReadAllBytes(path), Settings.Encoding));

    /// <summary>Applies a preset's settings (a copy).</summary>
    public void ApplyPreset(CsvImportPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        if (preset.Transactions is null) throw new AccountingException(ErrorCode.InvalidArgument, "The preset is not a transaction-import preset.");
        Settings = preset.Transactions.Clone();
        _built = false;
    }

    /// <summary>Number of columns of the widest line.</summary>
    public int ColumnCount { get { Build(); return _raw.Count == 0 ? 0 : _raw.Max(r => r.Count); } }

    /// <summary>All lines with their skip state and errors (for the preview grid).</summary>
    public IReadOnlyList<CsvImportLine> Lines { get { Build(); return _lines; } }

    /// <summary>Account texts found in the file that are neither mapped nor a full account name.</summary>
    public IReadOnlyList<string> UnresolvedAccounts { get { Build(); return _unresolved; } }

    /// <summary>Maps an account text found in the file to an account; the mapping is remembered in the book.</summary>
    public void MapAccount(string text, Account account)
    {
        AccountImportMap.Add(Book, null, AccountImportMap.CsvAccountCategory, text, account);
        _built = false;
    }

    /// <summary>
    /// Checks the column assignment and every line. Returns the problems that block the import; an empty list means
    /// <see cref="CreateDrafts"/> will succeed.
    /// </summary>
    public IReadOnlyList<string> Verify()
    {
        _built = false;
        Build();
        var errors = ColumnErrors();
        if (_unresolved.Count > 0 && !SkipErrorLines)
            errors.Add("Accounts that could not be found: " + string.Join(", ", _unresolved) + ". Map them to existing accounts.");
        int bad = _lines.Count(l => !l.Skipped && l.ErrorList.Count > 0);
        if (bad > 0) errors.Add($"Not all fields could be parsed ({bad} line(s)). Fix the column settings or skip the lines with errors.");
        return errors;
    }

    /// <summary>Builds the draft transactions, ordered by date.</summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidState"/> when <see cref="Verify"/> reports problems.</exception>
    public IReadOnlyList<ImportDraft> CreateDrafts()
    {
        var errors = Verify();
        if (errors.Count > 0) throw new AccountingException(ErrorCode.InvalidState, "The file cannot be imported: " + string.Join(" ", errors));
        return _drafts;
    }

    // ------------------------------------------------------------------ implementation

    private bool Has(TransPropType t) => Settings.ColumnTypes.Contains(t);

    private List<string> ColumnErrors()
    {
        var e = new List<string>();
        bool multi = Settings.MultiSplit;
        if (!Has(TransPropType.Date)) e.Add("Please select a date column.");
        if (!Has(TransPropType.Account))
        {
            if (multi) e.Add("Please select an account column.");
            else if (Settings.ResolveBaseAccount(Book) is null) e.Add("Please select an account column or set a base account.");
        }
        if (!Has(TransPropType.Description)) e.Add("Please select a description column.");
        if (!Has(TransPropType.Amount) && !Has(TransPropType.AmountNeg)) e.Add("Please select an amount or amount (negated) column.");
        if (!multi && Has(TransPropType.UniqueId)) e.Add("A Transaction ID column can only be used in multi-split mode.");
        if (multi && Settings.ColumnTypes.Any(t => t >= TransPropType.TAction)) e.Add("Transfer columns cannot be used in multi-split mode.");
        foreach (var single in Settings.ColumnTypes.Where(t => t != TransPropType.None && !IsMultiColumn(t)).GroupBy(t => t).Where(g => g.Count() > 1))
            e.Add($"Column type {single.Key} is assigned more than once.");
        return e;
    }

    private static bool IsMultiColumn(TransPropType t) =>
        t is TransPropType.Amount or TransPropType.AmountNeg or TransPropType.TAmount or TransPropType.TAmountNeg or TransPropType.Value or TransPropType.ValueNeg;

    private sealed class Parsed
    {
        public CsvImportLine Line = null!;
        public string Id = "", DateText = "", Num = "", Desc = "", Notes = "", CommodityText = "", VoidReason = "";
        public DateOnly? Date;
        public Commodity? Commodity;
        public string Action = "", Memo = "", TAction = "", TMemo = "";
        public Account? Account, TAccount;
        public Rational Amount;
        public Rational? Value, Price, TAmount;
        public ReconcileState Rec = ReconcileState.NotReconciled, TRec = ReconcileState.NotReconciled;
        public DateOnly? RecDate, TRecDate;
    }

    private void Build()
    {
        if (_built) return;
        _built = true;
        _raw = CsvTokenizer.Tokenize(_text, Settings);
        _lines = _raw.Select((r, i) => new CsvImportLine(i, r)).ToList();
        _drafts = new List<ImportDraft>();
        var unresolved = new List<string>();
        _unresolved = unresolved;
        if (ColumnErrors().Count > 0)
        {
            for (int i = 0; i < _lines.Count; i++) _lines[i].Skipped = Settings.IsSkipped(i, _lines.Count);
            return;
        }

        var today = Book.Clock.Today();
        var baseAccount = Settings.ResolveBaseAccount(Book);
        var groups = new List<List<Parsed>>();
        Parsed? parent = null;

        for (int i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            if (Settings.IsSkipped(i, _lines.Count)) { line.Skipped = true; continue; }
            var p = ParseLine(line, today, baseAccount, unresolved);

            bool continuation = false;
            if (Settings.MultiSplit && parent is not null)
            {
                continuation =
                    Same(p.Id, parent.Id) && (p.DateText.Length == 0 || p.Date == parent.Date) && Same(p.Num, parent.Num) && Same(p.Desc, parent.Desc)
                    && Same(p.Notes, parent.Notes) && Same(p.CommodityText, parent.CommodityText) && Same(p.VoidReason, parent.VoidReason);
            }
            if (continuation) groups[^1].Add(p);
            else
            {
                if (p.DateText.Length == 0 && Settings.MultiSplit) line.ErrorList.Add("Date: no date given for a new transaction.");
                if (p.Desc.Length == 0 && Settings.MultiSplit) line.ErrorList.Add("Description: no description given for a new transaction.");
                groups.Add(new List<Parsed> { p });
                parent = p;
            }
        }

        int seq = 0;
        var drafts = new List<(ImportDraft Draft, int Seq)>();
        foreach (var g in groups)
        {
            ImportDraft? draft = null;
            if (g.All(x => x.Line.ErrorList.Count == 0)) draft = MakeDraft(g);
            if (draft is not null && g.All(x => x.Line.ErrorList.Count == 0)) drafts.Add((draft, seq++));
            else if (SkipErrorLines) foreach (var x in g) x.Line.Skipped = true;
        }
        _drafts = drafts.OrderBy(d => d.Draft.PostedDate).ThenBy(d => d.Seq).Select(d => d.Draft).ToList();
    }

    private static bool Same(string value, string parentValue) => value.Length == 0 || value == parentValue;

    private Parsed ParseLine(CsvImportLine line, DateOnly today, Account? baseAccount, List<string> unresolved)
    {
        var p = new Parsed { Line = line };
        var err = line.ErrorList;
        var types = Settings.ColumnTypes;
        var fmt = Settings.NumberFormat;

        string Text(TransPropType t)
        {
            int i = types.IndexOf(t);
            return i >= 0 && i < line.Fields.Count ? line.Fields[i].Trim() : "";
        }
        Rational? Sum(TransPropType plus, TransPropType minus, string label)
        {
            Rational total = Rational.Zero; bool assigned = false, any = false;
            for (int i = 0; i < types.Count; i++)
            {
                if (types[i] != plus && types[i] != minus) continue;
                assigned = true;
                string cell = i < line.Fields.Count ? line.Fields[i].Trim() : "";
                if (cell.Length == 0) continue;
                if (!ImportText.TryParseAmount(cell, fmt, out var v)) { err.Add($"{label}: '{cell}' could not be understood as a number."); continue; }
                any = true;
                total = types[i] == plus ? total + v : total - v;
            }
            return !assigned ? null : any ? total.Reduce() : Rational.Zero;
        }
        Account? Resolve(string text, string label)
        {
            var a = AccountImportMap.Find(Book, null, AccountImportMap.CsvAccountCategory, text) ?? Book.FindAccountByFullName(text);
            if (a is null || a.IsRoot)
            {
                if (!unresolved.Contains(text)) unresolved.Add(text);
                err.Add($"{label}: account '{text}' was not found.");
                return null;
            }
            return a;
        }

        p.Id = Text(TransPropType.UniqueId);
        p.DateText = Text(TransPropType.Date);
        p.Num = Text(TransPropType.Num);
        p.Desc = Text(TransPropType.Description);
        p.Notes = Text(TransPropType.Notes);
        p.CommodityText = Text(TransPropType.Commodity);
        p.VoidReason = Text(TransPropType.VoidReason);
        p.Action = Text(TransPropType.Action);
        p.Memo = Text(TransPropType.Memo);
        p.TAction = Text(TransPropType.TAction);
        p.TMemo = Text(TransPropType.TMemo);

        if (p.DateText.Length == 0) { if (!Settings.MultiSplit) err.Add("Date: no date given."); }
        else if (ImportText.TryParseDate(p.DateText, Settings.DateFormat, today, out var d)) p.Date = d;
        else err.Add($"Date: '{p.DateText}' could not be understood as a date.");

        if (p.Desc.Length == 0 && !Settings.MultiSplit) err.Add("Description: no description given.");

        if (p.CommodityText.Length > 0)
        {
            p.Commodity = ImportText.FindCommodity(Book, p.CommodityText);
            if (p.Commodity is null) err.Add($"Commodity: '{p.CommodityText}' is not a known commodity.");
        }

        if (Has(TransPropType.Account))
        {
            string text = Text(TransPropType.Account);
            if (text.Length == 0)
            {
                if (baseAccount is not null && !Settings.MultiSplit) p.Account = baseAccount;
                else err.Add("Account: no account given.");
            }
            else p.Account = Resolve(text, "Account");
        }
        else p.Account = baseAccount;

        string ttext = Text(TransPropType.TAccount);
        if (ttext.Length > 0) p.TAccount = Resolve(ttext, "Transfer account");

        p.Amount = Sum(TransPropType.Amount, TransPropType.AmountNeg, "Amount") ?? Rational.Zero;
        var value = Sum(TransPropType.Value, TransPropType.ValueNeg, "Value");
        if (value is not null && AnyCell(line, TransPropType.Value, TransPropType.ValueNeg)) p.Value = value;
        var tamount = Sum(TransPropType.TAmount, TransPropType.TAmountNeg, "Transfer amount");
        if (tamount is not null && AnyCell(line, TransPropType.TAmount, TransPropType.TAmountNeg)) p.TAmount = tamount;

        string price = Text(TransPropType.Price);
        if (price.Length > 0)
        {
            if (ImportText.TryParseAmount(price, fmt, out var pv)) p.Price = pv;
            else err.Add($"Price: '{price}' could not be understood as a number.");
        }

        ParseRec(Text(TransPropType.RecState), Text(TransPropType.RecDate), "Reconciled", today, err, out p.Rec, out p.RecDate);
        ParseRec(Text(TransPropType.TRecState), Text(TransPropType.TRecDate), "Transfer reconciled", today, err, out p.TRec, out p.TRecDate);
        return p;
    }

    private bool AnyCell(CsvImportLine line, TransPropType a, TransPropType b)
    {
        for (int i = 0; i < Settings.ColumnTypes.Count && i < line.Fields.Count; i++)
            if ((Settings.ColumnTypes[i] == a || Settings.ColumnTypes[i] == b) && line.Fields[i].Trim().Length > 0) return true;
        return false;
    }

    private void ParseRec(string stateText, string dateText, string label, DateOnly today, List<string> err, out ReconcileState state, out DateOnly? date)
    {
        state = ReconcileState.NotReconciled; date = null;
        if (stateText.Length > 0 && !ImportText.TryParseReconcileState(stateText, out state))
            err.Add($"{label}: '{stateText}' is not a reconcile state (n, c, y, f, v).");
        if (dateText.Length > 0)
        {
            if (ImportText.TryParseDate(dateText, Settings.DateFormat, today, out var d)) date = d;
            else err.Add($"{label} date: '{dateText}' could not be understood as a date.");
        }
        if (state == ReconcileState.Reconciled && date is null && dateText.Length == 0)
            err.Add($"{label}: a reconciled split needs a reconcile date.");
        if (state != ReconcileState.Reconciled) date = null;
    }

    private ImportDraft? MakeDraft(List<Parsed> group)
    {
        var head = group[0];
        if (head.Date is null || head.Account is null) return null;

        Commodity currency;
        if (head.Commodity is { IsCurrency: true } c) currency = c;
        else currency = CurrencyOf(head.Account);

        var draft = new ImportDraft
        {
            PostedDate = head.Date.Value, Num = head.Num, Description = head.Desc, Notes = head.Notes.Length > 0 ? head.Notes : null,
            Currency = currency, Source = "csv", SourceLine = head.Line.Index + 1,
            VoidReason = head.VoidReason.Length > 0 ? head.VoidReason : null,
        };
        var time = Book.Clock.StartOfDay(draft.PostedDate).AddHours(12);

        foreach (var p in group)
        {
            if (p.Account is null) { p.Line.ErrorList.Add("Account: no account given."); continue; }
            var acctCommodity = p.Account.Commodity ?? currency;
            Rational amount = p.Amount;
            Rational value;
            bool tSame = p.TAccount is not null && (p.TAccount.Commodity is null || p.TAccount.Commodity.Equiv(currency));
            if (p.Value is { } given) value = given;
            else if (acctCommodity.Equiv(currency)) value = amount;
            else if (p.TAmount is { } ta && !Settings.MultiSplit && tSame) value = ta.Negate();
            else if (p.Price is { } pr) value = amount * pr;
            else if (Book.Prices.TryConvert(amount, acctCommodity, currency, out var conv, PriceLookup.NearestInTime, time)) value = conv;
            else { p.Line.ErrorList.Add($"Value: no price found to convert {acctCommodity.Mnemonic} to {currency.Mnemonic}; add a price or value column."); continue; }
            value = value.ConvertTo(currency.Fraction, RoundingMode.HalfUp);
            amount = amount.ConvertTo(p.Account.Scu, RoundingMode.HalfUp);

            var split = draft.AddSplit(p.Account, amount, value, p.Memo, p.Action);
            split.ReconcileState = p.Rec; split.ReconcileDate = p.RecDate;

            if (Settings.MultiSplit || p.TAccount is null) continue;

            var tCommodity = p.TAccount.Commodity ?? currency;
            Rational tvalue = value.Negate();
            Rational? tamount = null;
            if (tCommodity.Equiv(currency)) tamount = tvalue;
            else if (p.TAmount is { } explicitAmount) tamount = explicitAmount;
            else if (p.Price is { } tp && tp.IsPositive && acctCommodity.Equiv(currency)) tamount = tvalue / tp;
            else if (Book.Prices.TryConvert(tvalue, currency, tCommodity, out var tconv, PriceLookup.NearestInTime, time)) tamount = tconv;

            if (tamount is { } tam)
            {
                var ts = draft.AddSplit(p.TAccount, tam.ConvertTo(p.TAccount.Scu, RoundingMode.HalfUp), tvalue, p.TMemo, p.TAction);
                ts.ReconcileState = p.TRec; ts.ReconcileDate = p.TRecDate;
            }
            else
            {
                draft.LastSplit = new LastSplitInfo
                {
                    Account = p.TAccount, Price = p.Price, Action = p.TAction, Memo = p.TMemo,
                    ReconcileState = p.TRec, ReconcileDate = p.TRecDate,
                };
            }
        }
        return draft.Splits.Count == 0 ? null : draft;
    }

    private Commodity CurrencyOf(Account account)
    {
        for (Account? a = account; a is not null && !a.IsRoot; a = a.Parent)
            if (a.Commodity is { IsCurrency: true } c) return c;
        return Book.DefaultCurrency;
    }
}
