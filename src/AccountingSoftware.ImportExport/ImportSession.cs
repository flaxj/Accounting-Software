using System.Globalization;
using System.Text;
using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport;

/// <summary>
/// One imported transaction under review: the draft, its candidate matches, the chosen action and the
/// destination account that will balance it.
/// </summary>
public sealed class ImportRow
{
    private readonly List<MatchInfo> _matches = new();

    internal ImportRow(ImportDraft draft) { Draft = draft; }

    /// <summary>The imported transaction.</summary>
    public ImportDraft Draft { get; }
    /// <summary>The source split (first split of the draft).</summary>
    public ImportDraftSplit FirstSplit => Draft.Splits[0];
    /// <summary>Candidate matches, best first.</summary>
    public IReadOnlyList<MatchInfo> Matches => _matches;
    /// <summary>The match the Clear/Update action applies to.</summary>
    public MatchInfo? SelectedMatch { get; internal set; }
    /// <summary>True when the user picked the match.</summary>
    public bool MatchSelectedManually { get; internal set; }
    /// <summary>The action that <see cref="ImportSession.Apply"/> will perform.</summary>
    public ImportAction Action { get; internal set; }
    /// <summary>The action before the last change.</summary>
    public ImportAction PreviousAction { get; internal set; }
    /// <summary>Destination account used to balance an unbalanced draft on Add.</summary>
    public Account? DestAccount { get; internal set; }
    /// <summary>True when the user picked the destination account.</summary>
    public bool DestSelectedManually { get; internal set; }
    /// <summary>Explicit amount for the destination split in the destination commodity (foreign-currency destinations).</summary>
    public Rational? DestAmount { get; set; }
    /// <summary>On Update: append imported description/notes to the existing text instead of replacing it.</summary>
    public bool AppendText { get; set; }
    /// <summary>External job id (online banking); informational.</summary>
    public uint RefId { get; set; }
    /// <summary>Cached tokens used by the Bayesian destination guess.</summary>
    public IReadOnlyList<string> Tokens { get; internal set; } = Array.Empty<string>();
    /// <summary>Outcome after <see cref="ImportSession.Apply"/>.</summary>
    public ImportRowStatus Status { get; internal set; } = ImportRowStatus.Pending;
    /// <summary>Failure reason when <see cref="Status"/> is Failed.</summary>
    public string? Error { get; internal set; }
    /// <summary>The transaction created (Add) or touched (Clear/Update).</summary>
    public Transaction? ResultTransaction { get; internal set; }

    /// <summary>True when the draft does not balance on its own and needs a destination split.</summary>
    public bool NeedsDestination => !Draft.Imbalance().IsZero;

    /// <summary>Value (in the draft currency) the balancing split will get: minus the draft imbalance.</summary>
    public Rational DestValue => Draft.Imbalance().Negate();

    /// <summary>
    /// Amount of the balancing split in the destination commodity: the value when the destination is in the draft
    /// currency; else the explicit <see cref="DestAmount"/>; else value divided by the price hint; else null
    /// (exchange rate unknown).
    /// </summary>
    public Rational? ComputeDestAmount()
    {
        var value = DestValue;
        if (DestAccount is null || value.IsZero) return null;
        if (DestAccount.Commodity is null || DestAccount.Commodity.Equiv(Draft.Currency)) return value;
        if (DestAmount is { } a) return a;
        if (Draft.LastSplit?.Amount is { } hinted) return hinted;
        if (Draft.LastSplit?.Price is { } p && p.IsPositive) return (value / p).ConvertTo(DestAccount.Scu, RoundingMode.HalfUp);
        return null;
    }

    internal List<MatchInfo> MatchList => _matches;
}

/// <summary>
/// The generic import matcher and review model. Importers produce <see cref="ImportDraft"/>s; the session drops
/// rows already imported (same online id), scores existing splits as possible matches, proposes an action and a
/// destination account per row, lets the user change both, and finally applies the decisions to the book.
/// </summary>
/// <remarks>
/// Nothing is written to the book before <see cref="Apply"/>. Call the session inside <c>book.Execute(user, ...)</c>
/// in a multi-user host; created and changed transactions are attributed to <c>book.CurrentUser</c>.
/// </remarks>
public sealed class ImportSession
{
    private readonly List<ImportRow> _rows = new();
    private readonly HashSet<(Guid Account, string OnlineId)> _seenOnlineIds = new();
    private int _sequence;

    /// <summary>Creates a session for a book.</summary>
    public ImportSession(Book book, ImportSettings? settings = null)
    {
        Book = book ?? throw new ArgumentNullException(nameof(book));
        Settings = settings ?? ImportSettings.Default;
    }

    /// <summary>The target book.</summary>
    public Book Book { get; }
    /// <summary>Matcher preferences.</summary>
    public ImportSettings Settings { get; }
    /// <summary>The rows under review, in the order they were added.</summary>
    public IReadOnlyList<ImportRow> Rows => _rows;
    /// <summary>Number of drafts dropped because their online id already exists in the account (previously imported).</summary>
    public int DuplicatesDropped { get; private set; }
    /// <summary>Number of drafts dropped because they had no split or no source account.</summary>
    public int InvalidDropped { get; private set; }
    /// <summary>True once <see cref="Apply"/> has run.</summary>
    public bool IsApplied { get; private set; }

    // ------------------------------------------------------------------ building

    /// <summary>True when the draft's source split carries an online id that already exists in its account.</summary>
    public bool ExistsOnlineId(ImportDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var first = draft.FirstSplit;
        if (first?.Account is null || string.IsNullOrEmpty(first.OnlineId)) return false;
        return first.Account.FindSplitByOnlineId(first.OnlineId) is not null;
    }

    /// <summary>
    /// Adds drafts to the review: drops previously imported ones (see <see cref="DuplicatesDropped"/>), scores the
    /// remaining ones against existing splits, resolves conflicts between rows and proposes actions and
    /// destination accounts. Returns the rows created by this call.
    /// </summary>
    public IReadOnlyList<ImportRow> AddDrafts(IEnumerable<ImportDraft> drafts)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        if (IsApplied) throw new AccountingException(ErrorCode.InvalidState, "The import session has already been applied.");
        var added = new List<ImportRow>();
        foreach (var draft in drafts)
        {
            var first = draft.FirstSplit;
            if (first?.Account is null || draft.Currency is null) { InvalidDropped++; continue; }
            if (!string.IsNullOrEmpty(first.OnlineId))
            {
                if (ExistsOnlineId(draft) || !_seenOnlineIds.Add((first.Account.Id, first.OnlineId!))) { DuplicatesDropped++; continue; }
            }
            var row = new ImportRow(draft) { Tokens = AccountImportMap.Tokenize(draft) };
            row.AppendText = AccountImportMap.GetAppendText(first.Account);
            added.Add(row);
        }
        if (added.Count == 0) return added;
        _rows.AddRange(added);

        var candidates = FindCandidates(added);
        foreach (var row in added)
        {
            if (candidates.TryGetValue(row.FirstSplit.Account!.Id, out var list))
                foreach (var split in list)
                    if (Score(row.Draft, split) is { } m) row.MatchList.Add(m);
            InitMatches(row);
            GuessDestination(row);
        }
        ResolveConflicts();
        return added;
    }

    /// <summary>
    /// Existing splits that may match the given rows, grouped by account: splits of the rows' source accounts posted
    /// within the hard date limit of the imported date range that do not carry an online id yet.
    /// </summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<Split>> FindCandidates(IEnumerable<ImportRow> rows)
    {
        var list = rows.ToList();
        var result = new Dictionary<Guid, IReadOnlyList<Split>>();
        if (list.Count == 0) return result;
        var min = list.Min(r => r.Draft.PostedDate);
        var max = list.Max(r => r.Draft.PostedDate);
        var from = SafeAddDays(min, -Settings.MatchDateHardLimitDays);
        var to = SafeAddDays(max, Settings.MatchDateHardLimitDays);
        foreach (var account in list.Select(r => r.FirstSplit.Account!).Distinct())
        {
            result[account.Id] = account.Splits
                .Where(s => s.Transaction.PostedDate >= from && s.Transaction.PostedDate <= to && string.IsNullOrEmpty(s.OnlineId))
                .ToList();
        }
        return result;
    }

    private static DateOnly SafeAddDays(DateOnly d, int days)
    {
        long n = d.DayNumber + (long)days;
        return DateOnly.FromDayNumber((int)Math.Clamp(n, DateOnly.MinValue.DayNumber, DateOnly.MaxValue.DayNumber));
    }

    // ------------------------------------------------------------------ scoring

    /// <summary>
    /// Scores an existing split against a draft's source split (amount, date, number, memo, description).
    /// Returns null when the score is below <see cref="ImportSettings.DisplayThreshold"/>.
    /// </summary>
    public MatchInfo? Score(ImportDraft draft, Split candidate)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(candidate);
        var first = draft.FirstSplit ?? throw new AccountingException(ErrorCode.InvalidArgument, "The draft has no splits.");
        int prob = 0;

        var diff = (first.Amount - candidate.Amount).Abs();
        if (diff.IsZero) prob += 3;
        else if (diff <= Settings.EffectiveFuzzyAmount) prob += 2;
        else prob -= 5;

        int days = Math.Abs(draft.PostedDate.DayNumber - candidate.Transaction.PostedDate.DayNumber);
        if (days == 0) prob += 3;
        else if (days <= Settings.DateThresholdDays) prob += 2;
        else if (days > Settings.DateNotThresholdDays) prob -= 5;

        bool updateProposed = prob < 6;

        bool actionAsNum = Book.UseSplitActionForNum;
        string newNum = (actionAsNum ? first.Action : draft.Num) ?? "";
        string oldNum = (actionAsNum ? candidate.Action : candidate.Transaction.Num) ?? "";
        if (newNum.Length > 0 && oldNum.Length > 0)
        {
            bool numericEqual = long.TryParse(newNum.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var a)
                                && long.TryParse(oldNum.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var b) && a == b;
            if (numericEqual || string.Equals(newNum, oldNum, StringComparison.Ordinal)) prob += 4;
            else prob -= 2;
        }

        prob += TextScore(first.Memo, candidate.Memo);
        prob += TextScore(draft.Description, candidate.Transaction.Description);

        return prob < Settings.DisplayThreshold ? null : new MatchInfo(candidate, prob, updateProposed);
    }

    private static int TextScore(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return 0;
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return 2;
        if (a.Length > 1 && b.Length > 1)
        {
            int n = Math.Max(a.Length, b.Length) / 2;
            if (n > 0 && a.Length >= n && b.Length >= n && string.Compare(a, 0, b, 0, n, StringComparison.OrdinalIgnoreCase) == 0) return 1;
        }
        return 0;
    }

    private void InitMatches(ImportRow row)
    {
        var sorted = row.MatchList.Select((m, i) => (m, i)).OrderByDescending(x => x.m.Probability).ThenBy(x => x.i).Select(x => x.m).ToList();
        row.MatchList.Clear();
        row.MatchList.AddRange(sorted);
        row.SelectedMatch = row.MatchList.Count > 0 ? row.MatchList[0] : null;
        row.MatchSelectedManually = false;
        row.Action = DefaultAction(row);
        row.PreviousAction = row.Action;
    }

    private ImportAction DefaultAction(ImportRow row)
    {
        var best = row.SelectedMatch;
        if (best is null) return ImportAction.Add;
        if (best.Probability >= Settings.ClearThreshold)
            return Settings.UpdateEnabled && best.UpdateProposed ? ImportAction.Update : ImportAction.Clear;
        if (best.Probability <= Settings.AddThreshold) return ImportAction.Add;
        if (Settings.SkipEnabled) return ImportAction.Skip;
        return Settings.UpdateEnabled ? ImportAction.Update : ImportAction.Add;
    }

    /// <summary>
    /// Makes sure no two rows keep the same existing split as their top match: the row with the highest score keeps
    /// it (ties favour the earlier row); the others fall back to their next match or to Add.
    /// </summary>
    public void ResolveConflicts()
    {
        bool restart = true;
        while (restart)
        {
            restart = false;
            for (int i = 0; i < _rows.Count && !restart; i++)
            {
                var row = _rows[i];
                if (row.Status != ImportRowStatus.Pending || row.MatchSelectedManually || row.MatchList.Count == 0) continue;
                var top = row.MatchList[0];
                var conflicts = new List<ImportRow> { row };
                for (int j = i + 1; j < _rows.Count; j++)
                {
                    var other = _rows[j];
                    if (other.Status != ImportRowStatus.Pending || other.MatchSelectedManually || other.MatchList.Count == 0) continue;
                    if (ReferenceEquals(other.MatchList[0].Split, top.Split)) conflicts.Add(other);
                }
                if (conflicts.Count < 2) continue;
                var keeper = conflicts[0];
                foreach (var c in conflicts) if (c.MatchList[0].Probability > keeper.MatchList[0].Probability) keeper = c;
                foreach (var c in conflicts)
                {
                    if (ReferenceEquals(c, keeper)) continue;
                    c.MatchList.RemoveAt(0);
                    c.SelectedMatch = c.MatchList.Count > 0 ? c.MatchList[0] : null;
                    c.Action = DefaultAction(c);
                    c.PreviousAction = c.Action;
                }
                restart = true;
            }
        }
    }

    // ------------------------------------------------------------------ destination guess

    private void GuessDestination(ImportRow row)
    {
        if (row.Draft.LastSplit?.Account is { } hinted)
        {
            row.DestAccount = hinted; row.DestSelectedManually = true;
            return;
        }
        if (!row.NeedsDestination) return;
        row.DestAccount = FindDestination(row);
        row.DestSelectedManually = false;
    }

    /// <summary>The learned destination account for a row (Bayesian or exact description, per settings); null when unknown.</summary>
    public Account? FindDestination(ImportRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var baseAccount = row.FirstSplit.Account!;
        var found = Settings.UseBayes
            ? AccountImportMap.FindBayes(baseAccount, row.Tokens)
            : AccountImportMap.Find(Book, baseAccount, AccountImportMap.DescriptionCategory, row.Draft.Description);
        return ReferenceEquals(found, baseAccount) ? null : found;
    }

    // ------------------------------------------------------------------ review

    private void RequirePending(ImportRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!_rows.Contains(row)) throw new AccountingException(ErrorCode.InvalidArgument, "The row does not belong to this session.");
        if (row.Status != ImportRowStatus.Pending) throw new AccountingException(ErrorCode.InvalidState, "The row has already been applied.");
    }

    /// <summary>Sets the action of a row. Clear and Update need a selected match.</summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidState"/> when Clear/Update is chosen without a match.</exception>
    public void SetAction(ImportRow row, ImportAction action)
    {
        RequirePending(row);
        if (action is ImportAction.Clear or ImportAction.Update && row.SelectedMatch is null)
            throw new AccountingException(ErrorCode.InvalidState, "Select a matching transaction before choosing Clear or Update.");
        row.PreviousAction = row.Action;
        row.Action = action;
    }

    /// <summary>
    /// Selects the existing split a row matches (one of its <see cref="ImportRow.Matches"/> or any other split of the
    /// source account) by the user's choice; the action becomes Clear unless it already is Clear/Update.
    /// Passing null removes the selection and falls back to Add.
    /// </summary>
    public void SelectMatch(ImportRow row, Split? existing)
    {
        RequirePending(row);
        if (existing is null)
        {
            row.SelectedMatch = null; row.MatchSelectedManually = true;
            if (row.Action is ImportAction.Clear or ImportAction.Update) SetAction(row, ImportAction.Add);
            return;
        }
        if (!ReferenceEquals(existing.Account, row.FirstSplit.Account))
            throw new AccountingException(ErrorCode.InvalidArgument, "The selected split is not in the account being imported.");
        var match = row.MatchList.FirstOrDefault(m => ReferenceEquals(m.Split, existing));
        if (match is null)
        {
            var scored = new ImportSession(Book, Settings with { DisplayThreshold = int.MinValue }).Score(row.Draft, existing)!;
            match = scored;
            row.MatchList.Add(match);
        }
        row.SelectedMatch = match;
        row.MatchSelectedManually = true;
        if (row.Action is not (ImportAction.Clear or ImportAction.Update)) SetAction(row, ImportAction.Clear);
    }

    /// <summary>Sets (or with null clears) the destination account of a row by the user's choice.</summary>
    public void SetDestination(ImportRow row, Account? account, Rational? amount = null)
    {
        RequirePending(row);
        if (account is not null && (account.IsRoot || account.IsDeleted || !ReferenceEquals(account.Book, Book)))
            throw new AccountingException(ErrorCode.InvalidArgument, "The destination must be a live account of this book.");
        row.DestAccount = account;
        row.DestSelectedManually = account is not null;
        row.DestAmount = amount;
    }

    /// <summary>Whether an existing split is claimed (Clear/Update) by a pending row, and how.</summary>
    public PendingMatchType GetPendingMatch(Split existing)
    {
        ArgumentNullException.ThrowIfNull(existing);
        int manual = 0, auto = 0;
        foreach (var r in _rows)
        {
            if (r.Status != ImportRowStatus.Pending || r.SelectedMatch is null || !ReferenceEquals(r.SelectedMatch.Split, existing)) continue;
            if (r.Action is not (ImportAction.Clear or ImportAction.Update)) continue;
            if (r.MatchSelectedManually) manual++; else auto++;
        }
        return manual > 0 ? PendingMatchType.Manual : auto > 0 ? PendingMatchType.Auto : PendingMatchType.None;
    }

    // ------------------------------------------------------------------ apply

    /// <summary>
    /// Applies every pending row's action to the book. Each row is independent: a row that fails (for example
    /// because the matched transaction is read-only) is marked Failed with a reason and the others still go
    /// through. Added transactions carry original-entry attribution and the slots <c>import.source</c>.
    /// </summary>
    public ImportResult Apply()
    {
        if (IsApplied) throw new AccountingException(ErrorCode.InvalidState, "The import session has already been applied.");
        Book.EnsureWritable();
        var result = new ImportResult();
        foreach (var row in _rows)
        {
            if (row.Status != ImportRowStatus.Pending) continue;
            try
            {
                switch (row.Action)
                {
                    case ImportAction.Skip:
                        row.Status = ImportRowStatus.Skipped; result.Skipped++;
                        break;
                    case ImportAction.Add:
                        ApplyAdd(row, result);
                        row.Status = ImportRowStatus.Added; result.Added++;
                        break;
                    case ImportAction.Clear:
                    case ImportAction.Update:
                        if (row.SelectedMatch is null)
                        {
                            row.Status = ImportRowStatus.Skipped; result.Skipped++;
                            result.Warnings.Add($"{Describe(row)}: no matching transaction selected; row ignored.");
                            break;
                        }
                        if (row.Action == ImportAction.Update) { ApplyUpdate(row, result); row.Status = ImportRowStatus.Updated; result.Updated++; }
                        else { ApplyClear(row); row.Status = ImportRowStatus.Cleared; result.Cleared++; }
                        break;
                }
            }
            catch (AccountingException ex)
            {
                row.Status = ImportRowStatus.Failed; row.Error = ex.Message; result.Failed++;
                result.Warnings.Add($"{Describe(row)}: {ex.Message}");
            }
        }
        IsApplied = true;
        return result;
    }

    private static string Describe(ImportRow row) =>
        $"{row.Draft.PostedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} {row.Draft.Description}".TrimEnd();

    private void ApplyAdd(ImportRow row, ImportResult result)
    {
        var draft = row.Draft;
        Rational? destValue = null, destAmount = null;
        var imbalance = draft.Imbalance();
        if (!imbalance.IsZero && row.DestAccount is not null)
        {
            destValue = imbalance.Negate();
            destAmount = row.ComputeDestAmount();
            if (destAmount is null || destAmount.Value.IsZero)
            {
                destAmount = destValue;
                result.Warnings.Add($"{Describe(row)}: no exchange rate for '{row.DestAccount.FullName}'; a rate of 1 was assumed.");
            }
        }

        DateTimeOffset? originalAt = null;
        if (Settings.StampOriginalEntry)
            originalAt = draft.OriginalEnteredAt ?? Book.Clock.StartOfDay(draft.PostedDate).AddMilliseconds(_sequence++);

        var txn = DraftPoster.Post(Book, draft, originalAt, t =>
        {
            if (destValue is { } v)
            {
                var hint = draft.LastSplit;
                var s = t.AddSplit(row.DestAccount, destAmount!.Value, v, hint?.Memo ?? "", hint?.Action ?? "");
                if (hint?.ReconcileState is { } rs && rs != ReconcileState.NotReconciled)
                    s.SetReconcileState(rs, rs == ReconcileState.Reconciled ? hint.ReconcileDate : null);
            }
            var first = t.Splits[0];
            if (Settings.MarkAddedAsCleared && first.ReconcileState == ReconcileState.NotReconciled)
                first.SetReconcileState(ReconcileState.Cleared, Book.Clock.Today());
        });
        row.ResultTransaction = txn;
        result.CreatedTransactions.Add(txn);
        DraftPoster.RecordPrices(Book, txn);

        // learn the destination
        var baseAccount = row.FirstSplit.Account!;
        Account? learned = destValue is not null ? row.DestAccount
            : draft.Splits.Count == 2 ? draft.Splits[1].Account : null;
        Learn(row, baseAccount, learned);
    }

    private void ApplyClear(ImportRow row)
    {
        var split = row.SelectedMatch!.Split;
        if (split.Transaction.IsDeleted || !ReferenceEquals(Book.FindSplit(split.Id), split))
            throw new AccountingException(ErrorCode.NotFound, "The matched transaction no longer exists.");
        if (split.ReconcileState == ReconcileState.NotReconciled)
            split.SetReconcileState(ReconcileState.Cleared, Book.Clock.Today());
        if (!string.IsNullOrEmpty(row.FirstSplit.OnlineId))
            split.SetOnlineId(row.FirstSplit.OnlineId);
        row.ResultTransaction = split.Transaction;
        var other = split.Transaction.Splits.Count == 2 ? split.OtherSplit() : null;
        Learn(row, row.FirstSplit.Account!, other?.Account);
    }

    private void ApplyUpdate(ImportRow row, ImportResult result)
    {
        var split = row.SelectedMatch!.Split;
        var txn = split.Transaction;
        if (txn.IsDeleted || !ReferenceEquals(Book.FindSplit(split.Id), split))
            throw new AccountingException(ErrorCode.NotFound, "The matched transaction no longer exists.");
        var draft = row.Draft;
        var first = row.FirstSplit;
        var destValue = draft.Imbalance().Negate();
        string? warning = null;

        txn.Edit(t =>
        {
            t.PostedDate = draft.PostedDate;
            var oldAmount = split.Amount;
            split.Amount = first.Amount;
            split.Value = ConvertValue(first.Value, draft.Currency, t, first.Amount, split);
            if (!destValue.IsZero && t.Splits.Count == 2)
            {
                var other = t.Splits.First(s => !ReferenceEquals(s, split));
                if (other.ReconcileState == ReconcileState.NotReconciled)
                {
                    var oldOtherAmount = other.Amount;
                    other.Value = split.Value.Negate();
                    Rational? amount = null;
                    if (other.Account?.Commodity is null || other.Account.Commodity.Equiv(t.Currency)) amount = other.Value;
                    else if (row.DestAmount is { } explicitAmount && ReferenceEquals(row.DestAccount, other.Account)) amount = explicitAmount;
                    else if (!oldAmount.IsZero && !oldOtherAmount.IsZero)
                        amount = (first.Amount * oldOtherAmount / oldAmount).ConvertTo(other.Account.Scu, RoundingMode.HalfUp);   // keep the old rate
                    if (amount is { } a) other.Amount = a;
                }
                else warning = $"{Describe(row)}: the other side is already cleared or reconciled and was not changed; the transaction may need balancing.";
            }
            if (!string.IsNullOrEmpty(first.Memo)) split.Memo = first.Memo;
            if (row.AppendText)
            {
                t.Description = AppendText(t.Description, draft.Description) ?? "";
                t.Notes = AppendText(t.Notes, draft.Notes);
            }
            else
            {
                t.Description = draft.Description;
                t.Notes = draft.Notes;
            }
        });
        if (warning is not null) result.Warnings.Add(warning);
        AccountImportMap.SetAppendText(first.Account!, row.AppendText);
        ApplyClear(row);
    }

    private static Rational ConvertValue(Rational draftValue, Commodity draftCurrency, Transaction txn, Rational amount, Split split)
    {
        if (draftCurrency.Equiv(txn.Currency)) return draftValue;
        // the existing transaction is in another currency: the source account is in its own commodity, keep the old rate
        if (split.Account?.Commodity is { } c && c.Equiv(txn.Currency)) return amount;
        var price = split.SharePrice;
        return price.IsZero ? draftValue : amount * price;
    }

    private static string? AppendText(string? existing, string? imported)
    {
        if (string.IsNullOrEmpty(existing)) return imported;
        if (string.IsNullOrEmpty(imported)) return existing;
        string e = existing.Normalize(NormalizationForm.FormC), i = imported.Normalize(NormalizationForm.FormC);
        return e.Contains(i, StringComparison.Ordinal) ? existing : existing + "|" + imported;
    }

    private void Learn(ImportRow row, Account baseAccount, Account? destination)
    {
        if (destination is null || ReferenceEquals(destination, baseAccount) || destination.IsDeleted) return;
        if (destination.Type == AccountType.Trading) return;
        if (IsBalancingAccount(destination)) return;
        if (Settings.UseBayes) AccountImportMap.AddBayes(baseAccount, row.Tokens, destination);
        else
        {
            AccountImportMap.Add(Book, baseAccount, AccountImportMap.DescriptionCategory, row.Draft.Description, destination);
            AccountImportMap.Add(Book, baseAccount, AccountImportMap.MemoCategory, row.FirstSplit.Memo, destination);
        }
    }

    private static bool IsBalancingAccount(Account a) =>
        a.Parent is { IsRoot: true } && (a.Name.StartsWith("Imbalance-", StringComparison.Ordinal) || a.Name.StartsWith("Orphan-", StringComparison.Ordinal));
}

/// <summary>Turns drafts into committed kernel transactions (shared by the review session and the QIF importer).</summary>
internal static class DraftPoster
{
    public const string SourceSlot = "import.source";

    public static Transaction Post(Book book, ImportDraft draft, DateTimeOffset? originalEnteredAt, Action<Transaction>? beforeCommit = null)
    {
        var txn = book.NewTransaction(draft.Currency, draft.PostedDate, draft.Description ?? "");
        try
        {
            txn.Num = draft.Num ?? "";
            txn.Notes = string.IsNullOrEmpty(draft.Notes) ? null : draft.Notes;
            if (originalEnteredAt is { } at)
                txn.SetOriginalEntry(at, string.IsNullOrWhiteSpace(draft.OriginalEnteredBy) ? "import:" + draft.Source : draft.OriginalEnteredBy);
            foreach (var d in draft.Splits)
            {
                var s = txn.AddSplit(d.Account, d.Amount, d.IsStockSplit ? Rational.Zero : d.Value, d.Memo ?? "", d.Action ?? "");
                if (d.IsStockSplit) s.IsStockSplit = true;
                if (!string.IsNullOrEmpty(d.OnlineId)) s.OnlineId = d.OnlineId;
                if (d.ReconcileState != ReconcileState.NotReconciled)
                    s.SetReconcileState(d.ReconcileState, d.ReconcileState is ReconcileState.Reconciled or ReconcileState.Frozen ? d.ReconcileDate ?? draft.PostedDate : d.ReconcileDate);
            }
            beforeCommit?.Invoke(txn);
            txn.Commit();
        }
        catch
        {
            if (txn.IsEditing) txn.Rollback();
            throw;
        }
        txn.Slots.Set(SourceSlot, draft.Source);
        if (!string.IsNullOrWhiteSpace(draft.VoidReason)) txn.Void(draft.VoidReason!);
        return txn;
    }

    /// <summary>Records a price (source "split import") for every split posted in a commodity other than the transaction currency.</summary>
    public static void RecordPrices(Book book, Transaction txn)
    {
        if (txn.IsVoided) return;
        foreach (var s in txn.Splits)
        {
            var c = s.Account?.Commodity;
            if (c is null || c.Equiv(txn.Currency) || s.Amount.IsZero || s.Value.IsZero) continue;
            if (s.Account!.Type == AccountType.Trading) continue;
            var price = (s.Value / s.Amount).Abs().Reduce();
            if (!price.IsPositive) continue;
            try { book.Prices.Add(c, txn.Currency, txn.PostedDate, price, PriceSource.SplitImport); }
            catch (AccountingException) { /* a price is a convenience; never fail the import for it */ }
        }
    }
}
