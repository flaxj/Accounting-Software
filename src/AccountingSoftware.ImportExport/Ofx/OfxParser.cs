using System.Globalization;
using System.Text;
using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport;

/// <summary>An element of an OFX document: either a leaf with a text value or an aggregate with children.</summary>
public sealed class OfxElement
{
    internal OfxElement(string name) { Name = name; }

    /// <summary>Tag name, upper case.</summary>
    public string Name { get; }
    /// <summary>Text value (trimmed, entities decoded); "" for aggregates.</summary>
    public string Value { get; internal set; } = "";
    /// <summary>Child elements in document order.</summary>
    public List<OfxElement> Children { get; } = new();
    internal bool Closed;

    /// <summary>First direct child with the given tag name; null when absent.</summary>
    public OfxElement? Child(string name) => Children.FirstOrDefault(c => c.Name == name);

    /// <summary>Text of the first direct child with the given tag name; null when absent or empty.</summary>
    public string? Text(string name)
    {
        var v = Child(name)?.Value;
        return string.IsNullOrEmpty(v) ? null : v;
    }

    /// <summary>All descendants (depth-first) with the given tag name.</summary>
    public IEnumerable<OfxElement> Descendants(string name)
    {
        foreach (var c in Children)
        {
            if (c.Name == name) yield return c;
            foreach (var d in c.Descendants(name)) yield return d;
        }
    }
}

/// <summary>Kind of an OFX statement.</summary>
public enum OfxStatementKind
{
    /// <summary>Bank statement (STMTRS).</summary>
    Bank,
    /// <summary>Credit-card statement (CCSTMTRS).</summary>
    CreditCard,
}

/// <summary>One transaction (STMTTRN) of an OFX statement.</summary>
public sealed class OfxTransaction
{
    /// <summary>Transaction type (TRNTYPE), upper case: CREDIT, DEBIT, CHECK, ...</summary>
    public string Type { get; set; } = "";
    /// <summary>Date posted (DTPOSTED).</summary>
    public DateTimeOffset? DatePosted { get; set; }
    /// <summary>Date the user initiated the transaction (DTUSER).</summary>
    public DateTimeOffset? DateInitiated { get; set; }
    /// <summary>Date funds are available (DTAVAIL).</summary>
    public DateTimeOffset? DateAvailable { get; set; }
    /// <summary>Amount (TRNAMT); positive = money into the account. Null when missing or unreadable.</summary>
    public Rational? Amount { get; set; }
    /// <summary>Institution's unique transaction id (FITID).</summary>
    public string? FitId { get; set; }
    /// <summary>Cheque number (CHECKNUM).</summary>
    public string? CheckNumber { get; set; }
    /// <summary>Reference number (REFNUM).</summary>
    public string? ReferenceNumber { get; set; }
    /// <summary>Payee name (NAME, or PAYEE/NAME).</summary>
    public string? Name { get; set; }
    /// <summary>Memo (MEMO).</summary>
    public string? Memo { get; set; }
    /// <summary>Server transaction id (SRVRTID).</summary>
    public string? ServerTransactionId { get; set; }
    /// <summary>Standard industrial code (SIC).</summary>
    public string? Sic { get; set; }
    /// <summary>Payee id (PAYEEID).</summary>
    public string? PayeeId { get; set; }
    /// <summary>FITID of the transaction this one corrects (CORRECTFITID).</summary>
    public string? CorrectsFitId { get; set; }
    /// <summary>Exchange rate to the statement currency (CURRENCY/CURRATE or ORIGCURRENCY/CURRATE).</summary>
    public Rational? CurrencyRate { get; set; }
    /// <summary>Currency of the transaction when it differs from the statement currency.</summary>
    public string? CurrencySymbol { get; set; }
}

/// <summary>One statement of an OFX file: an account and its transactions.</summary>
public sealed class OfxStatement
{
    /// <summary>Bank or credit card.</summary>
    public OfxStatementKind Kind { get; set; }
    /// <summary>Bank routing id (BANKID); null for credit cards.</summary>
    public string? BankId { get; set; }
    /// <summary>Branch id (BRANCHID).</summary>
    public string? BranchId { get; set; }
    /// <summary>Account number (ACCTID).</summary>
    public string? AccountNumber { get; set; }
    /// <summary>Account type (ACCTTYPE): CHECKING, SAVINGS, MONEYMRKT, CREDITLINE, CMA; "CREDITCARD" for card statements.</summary>
    public string AccountType { get; set; } = "";
    /// <summary>Statement currency code (CURDEF).</summary>
    public string? Currency { get; set; }
    /// <summary>Start of the statement period (DTSTART).</summary>
    public DateTimeOffset? StartDate { get; set; }
    /// <summary>End of the statement period (DTEND).</summary>
    public DateTimeOffset? EndDate { get; set; }
    /// <summary>Ledger (statement ending) balance (LEDGERBAL/BALAMT), in the bank's sign: positive = money in the account.</summary>
    public Rational? LedgerBalance { get; set; }
    /// <summary>Date of the ledger balance.</summary>
    public DateTimeOffset? LedgerBalanceDate { get; set; }
    /// <summary>Available balance (AVAILBAL/BALAMT).</summary>
    public Rational? AvailableBalance { get; set; }
    /// <summary>Transactions in file order.</summary>
    public List<OfxTransaction> Transactions { get; } = new();

    /// <summary>
    /// The identifier under which the book account is remembered: bank id, branch id and account number joined by
    /// blanks (just the account number for credit cards). Null when the statement has no account number.
    /// </summary>
    public string? OnlineAccountId
    {
        get
        {
            if (string.IsNullOrWhiteSpace(AccountNumber)) return null;
            var parts = new[] { BankId, BranchId, AccountNumber }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim());
            return string.Join(" ", parts);
        }
    }
}

/// <summary>A parsed OFX/QFX file.</summary>
public sealed class OfxDocument
{
    /// <summary>Header fields (OFXHEADER, VERSION, CHARSET, ...), upper-case keys.</summary>
    public Dictionary<string, string> Header { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The root OFX element.</summary>
    public OfxElement Root { get; internal set; } = new("OFX");
    /// <summary>Financial institution name (SONRS/FI/ORG).</summary>
    public string? Organization { get; internal set; }
    /// <summary>Financial institution id (SONRS/FI/FID).</summary>
    public string? InstitutionId { get; internal set; }
    /// <summary>Bank and credit-card statements.</summary>
    public List<OfxStatement> Statements { get; } = new();
    /// <summary>True when the file carries investment statements (INVSTMTRS), which are not imported.</summary>
    public bool HasInvestmentStatements { get; internal set; }
}

/// <summary>Parser for OFX 1.x (SGML, unclosed leaf tags) and OFX 2.x (XML) files, including QFX.</summary>
public static class OfxParser
{
    /// <summary>Reads a file; the character set is taken from the header (CHARSET/ENCODING) or the XML declaration.</summary>
    public static OfxDocument Load(string path) => Parse(File.ReadAllBytes(path));

    /// <summary>Reads a stream to its end and parses it.</summary>
    public static OfxDocument Parse(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return Parse(ms.ToArray());
    }

    /// <summary>Parses raw bytes, detecting the encoding.</summary>
    public static OfxDocument Parse(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        string probe = Encoding.Latin1.GetString(bytes, 0, Math.Min(bytes.Length, 2048));
        string? encoding = null;
        string upper = probe.ToUpperInvariant();
        if (upper.Contains("ENCODING:UTF-8") || upper.Contains("ENCODING=\"UTF-8\"") || upper.Contains("ENCODING:UNICODE")) encoding = "UTF-8";
        else
        {
            int i = upper.IndexOf("CHARSET:", StringComparison.Ordinal);
            if (i >= 0)
            {
                string cs = new string(upper[(i + 8)..].TakeWhile(c => !char.IsWhiteSpace(c) && c != '<').ToArray());
                if (int.TryParse(cs, NumberStyles.None, CultureInfo.InvariantCulture, out _)) encoding = cs;
                else if (cs.StartsWith("ISO-8859", StringComparison.Ordinal)) encoding = cs;
            }
        }
        return Parse(ImportText.Decode(bytes, encoding));
    }

    /// <summary>Parses OFX text.</summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.DataCorrupt"/> when the text contains no OFX element.</exception>
    public static OfxDocument Parse(string text)
    {
        var doc = new OfxDocument();
        text ??= "";
        int start = FindOfxStart(text);
        if (start < 0) throw new AccountingException(ErrorCode.DataCorrupt, "The file is not an OFX file (no <OFX> element).");

        // header: "KEY:VALUE" lines (OFX 1.x) or <?OFX KEY="VALUE" ...?> (OFX 2.x)
        string head = text[..start];
        foreach (var line in head.Split('\n'))
        {
            string l = line.Trim();
            int colon = l.IndexOf(':');
            if (colon > 0 && !l.StartsWith('<')) doc.Header[l[..colon].Trim()] = l[(colon + 1)..].Trim();
        }
        int pi = head.IndexOf("<?OFX", StringComparison.OrdinalIgnoreCase);
        if (pi >= 0)
        {
            int end = head.IndexOf("?>", pi, StringComparison.Ordinal);
            string body = end > pi ? head[(pi + 5)..end] : head[(pi + 5)..];
            foreach (var part in body.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                if (eq > 0) doc.Header[part[..eq].Trim()] = part[(eq + 1)..].Trim().Trim('"');
            }
        }

        doc.Root = ParseElements(text, start);
        var fi = doc.Root.Descendants("SONRS").FirstOrDefault()?.Child("FI");
        doc.Organization = fi?.Text("ORG");
        doc.InstitutionId = fi?.Text("FID");
        doc.HasInvestmentStatements = doc.Root.Descendants("INVSTMTRS").Any();
        foreach (var rs in doc.Root.Descendants("STMTRS")) doc.Statements.Add(ReadStatement(rs, OfxStatementKind.Bank));
        foreach (var rs in doc.Root.Descendants("CCSTMTRS")) doc.Statements.Add(ReadStatement(rs, OfxStatementKind.CreditCard));
        return doc;
    }

    private static int FindOfxStart(string text)
    {
        int i = text.IndexOf("<OFX>", StringComparison.OrdinalIgnoreCase);
        if (i >= 0) return i;
        i = text.IndexOf("<OFX ", StringComparison.OrdinalIgnoreCase);
        return i;
    }

    private static OfxElement ParseElements(string text, int start)
    {
        var root = new OfxElement("ROOT");
        var stack = new List<OfxElement> { root };
        int i = start;
        while (i < text.Length)
        {
            int lt = text.IndexOf('<', i);
            if (lt < 0) break;
            int gt = text.IndexOf('>', lt + 1);
            if (gt < 0) break;
            string tag = text[(lt + 1)..gt].Trim();
            int next = text.IndexOf('<', gt + 1);
            if (next < 0) next = text.Length;
            string value = Decode(text[(gt + 1)..next]).Trim();
            i = next;

            if (tag.Length == 0 || tag[0] == '?' || tag[0] == '!') continue;
            if (tag[0] == '/')
            {
                string name = tag[1..].Trim().ToUpperInvariant();
                int idx = stack.FindLastIndex(e => e.Name == name);
                if (idx <= 0) continue;                       // stray close tag (e.g. of a leaf already completed)
                // elements opened after it and never closed were empty leaves: hand their children to the parent
                for (int k = stack.Count - 1; k > idx; k--)
                {
                    var orphan = stack[k];
                    var parent = stack[k - 1];
                    int pos = parent.Children.IndexOf(orphan);
                    parent.Children.InsertRange(pos + 1, orphan.Children);
                    orphan.Children.Clear();
                    stack.RemoveAt(k);
                }
                stack[idx].Closed = true;
                stack.RemoveAt(idx);
                continue;
            }

            bool selfClosing = tag.EndsWith('/');
            if (selfClosing) tag = tag[..^1].Trim();
            int space = tag.IndexOfAny(new[] { ' ', '\t', '\r', '\n' });
            string elementName = (space > 0 ? tag[..space] : tag).ToUpperInvariant();
            var element = new OfxElement(elementName) { Value = value };
            stack[^1].Children.Add(element);
            if (value.Length == 0 && !selfClosing) stack.Add(element);      // aggregate (or an empty leaf, fixed up at the next close tag)
            // a leaf with a value may be followed by its own close tag (XML form); that close tag finds no open element and is ignored
        }
        return root.Children.FirstOrDefault(c => c.Name == "OFX") ?? root;
    }

    private static string Decode(string s)
    {
        if (s.IndexOf('&') < 0) return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '&') { sb.Append(s[i]); continue; }
            int semi = s.IndexOf(';', i);
            if (semi < 0 || semi - i > 10) { sb.Append('&'); continue; }
            string entity = s[(i + 1)..semi];
            string? replacement = entity switch
            {
                "amp" => "&", "lt" => "<", "gt" => ">", "quot" => "\"", "apos" => "'", "nbsp" => " ",
                _ when entity.StartsWith("#x", StringComparison.OrdinalIgnoreCase) && int.TryParse(entity[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int hex) => char.ConvertFromUtf32(hex),
                _ when entity.StartsWith('#') && int.TryParse(entity[1..], NumberStyles.None, CultureInfo.InvariantCulture, out int dec) => char.ConvertFromUtf32(dec),
                _ => null,
            };
            if (replacement is null) { sb.Append('&'); continue; }
            sb.Append(replacement);
            i = semi;
        }
        return sb.ToString();
    }

    private static OfxStatement ReadStatement(OfxElement rs, OfxStatementKind kind)
    {
        var st = new OfxStatement { Kind = kind, Currency = rs.Text("CURDEF")?.ToUpperInvariant() };
        var acct = rs.Child(kind == OfxStatementKind.Bank ? "BANKACCTFROM" : "CCACCTFROM");
        if (acct is not null)
        {
            st.BankId = acct.Text("BANKID");
            st.BranchId = acct.Text("BRANCHID");
            st.AccountNumber = acct.Text("ACCTID");
            st.AccountType = kind == OfxStatementKind.CreditCard ? "CREDITCARD" : (acct.Text("ACCTTYPE") ?? "").ToUpperInvariant();
        }
        else if (kind == OfxStatementKind.CreditCard) st.AccountType = "CREDITCARD";

        var list = rs.Child("BANKTRANLIST");
        if (list is not null)
        {
            st.StartDate = ParseDate(list.Text("DTSTART"));
            st.EndDate = ParseDate(list.Text("DTEND"));
            foreach (var e in list.Children.Where(c => c.Name == "STMTTRN")) st.Transactions.Add(ReadTransaction(e));
        }
        var ledger = rs.Child("LEDGERBAL");
        if (ledger is not null)
        {
            st.LedgerBalance = ParseAmount(ledger.Text("BALAMT"));
            st.LedgerBalanceDate = ParseDate(ledger.Text("DTASOF"));
        }
        st.AvailableBalance = ParseAmount(rs.Child("AVAILBAL")?.Text("BALAMT"));
        return st;
    }

    private static OfxTransaction ReadTransaction(OfxElement e)
    {
        var t = new OfxTransaction
        {
            Type = (e.Text("TRNTYPE") ?? "").ToUpperInvariant(),
            DatePosted = ParseDate(e.Text("DTPOSTED")),
            DateInitiated = ParseDate(e.Text("DTUSER")),
            DateAvailable = ParseDate(e.Text("DTAVAIL")),
            Amount = ParseAmount(e.Text("TRNAMT")),
            FitId = e.Text("FITID"),
            CheckNumber = e.Text("CHECKNUM"),
            ReferenceNumber = e.Text("REFNUM"),
            Name = e.Text("NAME") ?? e.Child("PAYEE")?.Text("NAME"),
            Memo = e.Text("MEMO"),
            ServerTransactionId = e.Text("SRVRTID"),
            Sic = e.Text("SIC"),
            PayeeId = e.Text("PAYEEID"),
            CorrectsFitId = e.Text("CORRECTFITID"),
        };
        var cur = e.Child("CURRENCY") ?? e.Child("ORIGCURRENCY");
        if (cur is not null)
        {
            t.CurrencyRate = ParseAmount(cur.Text("CURRATE"));
            t.CurrencySymbol = cur.Text("CURSYM")?.ToUpperInvariant();
        }
        return t;
    }

    /// <summary>
    /// Parses an OFX date-time: <c>YYYYMMDD[HHMMSS[.XXX]][[offset[:TZ]]]</c>. Without an offset the time is taken as
    /// UTC. Null when the text is not a date.
    /// </summary>
    public static DateTimeOffset? ParseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string s = text.Trim();
        if (s.Length < 8) return null;
        if (!int.TryParse(s.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out int y)
            || !int.TryParse(s.AsSpan(4, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int mo)
            || !int.TryParse(s.AsSpan(6, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int d)) return null;
        if (y < 1 || mo < 1 || mo > 12 || d < 1 || d > DateTime.DaysInMonth(y, mo)) return null;
        int h = 0, mi = 0, sec = 0;
        int pos = 8;
        if (s.Length >= 14 && int.TryParse(s.AsSpan(8, 6), NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            h = int.Parse(s.AsSpan(8, 2), CultureInfo.InvariantCulture);
            mi = int.Parse(s.AsSpan(10, 2), CultureInfo.InvariantCulture);
            sec = int.Parse(s.AsSpan(12, 2), CultureInfo.InvariantCulture);
            pos = 14;
            if (h > 23 || mi > 59 || sec > 59) { h = mi = sec = 0; }
        }
        var offset = TimeSpan.Zero;
        int bracket = s.IndexOf('[', pos);
        if (bracket >= 0)
        {
            int end = s.IndexOfAny(new[] { ':', ']' }, bracket + 1);
            if (end < 0) end = s.Length;
            if (double.TryParse(s.AsSpan(bracket + 1, end - bracket - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double hours) && Math.Abs(hours) <= 14)
                offset = TimeSpan.FromMinutes(Math.Round(hours * 60));
        }
        return new DateTimeOffset(y, mo, d, h, mi, sec, offset);
    }

    /// <summary>Parses an OFX amount exactly; the decimal separator may be a period or a comma. Null when unreadable.</summary>
    public static Rational? ParseAmount(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string s = text.Trim().Replace(" ", "");
        int comma = s.LastIndexOf(','), dot = s.LastIndexOf('.');
        if (comma >= 0 && dot >= 0) s = comma > dot ? s.Replace(".", "").Replace(',', '.') : s.Replace(",", "");
        else if (comma >= 0) s = s.Replace(',', '.');
        if (s.StartsWith('+')) s = s[1..];
        if (s.Contains('/') || s.Contains('e') || s.Contains('E')) return null;
        return Rational.TryParse(s, out var r) ? r : null;
    }
}
