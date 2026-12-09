using System.Globalization;
using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport;

/// <summary>One learned mapping, as listed by the import-map editor.</summary>
/// <param name="BaseAccount">Account that owns the mapping (null = book-wide).</param>
/// <param name="Category">"bayes", <see cref="AccountImportMap.DescriptionCategory"/>, <see cref="AccountImportMap.MemoCategory"/> or <see cref="AccountImportMap.CsvAccountCategory"/>.</param>
/// <param name="Key">Token or exact text.</param>
/// <param name="TargetAccountId">Id of the mapped account.</param>
/// <param name="TargetAccount">The mapped account; null when it no longer exists.</param>
/// <param name="Count">Number of observations (Bayes only; 1 otherwise).</param>
public sealed record ImportMapEntry(Account? BaseAccount, string Category, string Key, Guid TargetAccountId, Account? TargetAccount, long Count);

/// <summary>
/// Learned import mappings: which destination account imported text usually goes to, and which book account
/// belongs to a bank's account identifier. Everything is stored in account (or book) slots under the
/// <c>import.</c> prefix, so it is saved with the book.
/// </summary>
public static class AccountImportMap
{
    /// <summary>Exact-text category keyed by transaction description.</summary>
    public const string DescriptionCategory = "desc";
    /// <summary>Exact-text category keyed by split memo.</summary>
    public const string MemoCategory = "memo";
    /// <summary>Exact-text category mapping account names found in CSV files to accounts.</summary>
    public const string CsvAccountCategory = "csv-account-map";
    /// <summary>Category name used for Bayesian entries in <see cref="ImportMapEntry"/>.</summary>
    public const string BayesCategory = "bayes";

    /// <summary>Slot holding the Bayesian token counts of a base account.</summary>
    public const string BayesSlot = "import.map.bayes";
    /// <summary>Prefix of the slots holding the exact-text maps (followed by the category).</summary>
    public const string MapSlotPrefix = "import.map.";
    /// <summary>Account slot remembering the "append text on update" choice.</summary>
    public const string AppendTextSlot = "import.appendText";

    /// <summary>Minimum Bayesian probability (in 1/100000) for a guess to be returned: 90 %.</summary>
    public const int BayesThreshold = 90000;

    // ------------------------------------------------------------------ tokens

    /// <summary>
    /// Tokens of a draft: the unique space-separated words of the description, the English weekday name of the
    /// posting date, and the unique words of every split memo.
    /// </summary>
    public static IReadOnlyList<string> Tokenize(ImportDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return Tokenize(draft.Description, draft.PostedDate, draft.Splits.Select(s => s.Memo));
    }

    /// <summary>Tokens for a description, posting date and memos (see <see cref="Tokenize(ImportDraft)"/>).</summary>
    public static IReadOnlyList<string> Tokenize(string? description, DateOnly postedDate, IEnumerable<string?>? memos = null)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var tokens = new List<string>();
        void AddWords(string? text)
        {
            if (string.IsNullOrEmpty(text)) return;
            foreach (var w in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (seen.Add(w)) tokens.Add(w);
        }
        AddWords(description);
        string weekday = CultureInfo.InvariantCulture.DateTimeFormat.GetDayName(postedDate.DayOfWeek);
        if (seen.Add(weekday)) tokens.Add(weekday);
        if (memos is not null) foreach (var m in memos) AddWords(m);
        return tokens;
    }

    // ------------------------------------------------------------------ Bayes

    private static Dictionary<string, Dictionary<string, long>> ReadBayes(Account baseAccount) =>
        baseAccount.Slots.Get<Dictionary<string, Dictionary<string, long>>>(BayesSlot) ?? new();

    /// <summary>
    /// Bayesian destination guess. For every token the share of each account among the token's observations is
    /// multiplied up; the best account is returned when its probability reaches 90 % and it still exists.
    /// </summary>
    public static Account? FindBayes(Account baseAccount, IEnumerable<string> tokens) => FindBayes(baseAccount, tokens, out _);

    /// <summary>As <see cref="FindBayes(Account, IEnumerable{string})"/>, also returning the best probability in 1/100000.</summary>
    public static Account? FindBayes(Account baseAccount, IEnumerable<string> tokens, out int probability)
    {
        ArgumentNullException.ThrowIfNull(baseAccount);
        probability = 0;
        var data = ReadBayes(baseAccount);
        if (data.Count == 0) return null;
        var product = new Dictionary<string, Rational>();
        var productDiff = new Dictionary<string, Rational>();
        var order = new List<string>();
        foreach (var token in tokens.Where(t => !string.IsNullOrEmpty(t)).Distinct(StringComparer.Ordinal))
        {
            if (!data.TryGetValue(token, out var counts)) continue;
            long total = counts.Values.Sum();
            if (total <= 0) continue;
            foreach (var (accountId, count) in counts)
            {
                if (count <= 0) continue;
                var p = new Rational(count, total).Reduce();
                var q = (Rational.One - p).Reduce();
                if (product.TryGetValue(accountId, out var old))
                {
                    product[accountId] = (old * p).Reduce();
                    productDiff[accountId] = (productDiff[accountId] * q).Reduce();
                }
                else { product[accountId] = p; productDiff[accountId] = q; order.Add(accountId); }
            }
        }
        string? best = null; int bestProb = -1;
        foreach (var id in order)
        {
            var sum = product[id] + productDiff[id];
            if (sum.IsZero) continue;
            var scaled = (product[id] / sum * new Rational(100000)).Reduce();
            int prob = (int)System.Numerics.BigInteger.Divide(scaled.Numerator, scaled.Denominator);   // floor (non-negative)
            if (prob > bestProb) { bestProb = prob; best = id; }
        }
        if (best is null) return null;
        probability = bestProb;
        if (bestProb < BayesThreshold) return null;
        return Guid.TryParse(best, out var guid) ? Live(baseAccount.Book.FindAccount(guid)) : null;
    }

    /// <summary>Learns: increments the count of every non-empty token for the destination account.</summary>
    public static void AddBayes(Account baseAccount, IEnumerable<string> tokens, Account destination)
    {
        ArgumentNullException.ThrowIfNull(baseAccount);
        ArgumentNullException.ThrowIfNull(destination);
        var data = ReadBayes(baseAccount);
        string key = destination.Id.ToString();
        bool any = false;
        foreach (var token in tokens.Where(t => !string.IsNullOrEmpty(t)).Distinct(StringComparer.Ordinal))
        {
            if (!data.TryGetValue(token, out var counts)) data[token] = counts = new Dictionary<string, long>();
            counts[key] = counts.TryGetValue(key, out var c) ? c + 1 : 1;
            any = true;
        }
        if (any) baseAccount.Slots.Set(BayesSlot, data);
    }

    // ------------------------------------------------------------------ exact-text maps

    private static SlotBag Bag(Book book, Account? baseAccount) => baseAccount?.Slots ?? book.Slots;

    private static Dictionary<string, Guid> ReadMap(SlotBag bag, string category) =>
        bag.Get<Dictionary<string, Guid>>(MapSlotPrefix + category) ?? new();

    /// <summary>Exact-text lookup in a category map of a base account (null = the book-wide map).</summary>
    public static Account? Find(Book book, Account? baseAccount, string category, string? key)
    {
        ArgumentNullException.ThrowIfNull(book);
        if (string.IsNullOrEmpty(key)) return null;
        return ReadMap(Bag(book, baseAccount), category).TryGetValue(key, out var id) ? Live(book.FindAccount(id)) : null;
    }

    /// <summary>Stores an exact-text mapping (replacing an earlier one for the same key).</summary>
    public static void Add(Book book, Account? baseAccount, string category, string? key, Account destination)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(destination);
        if (string.IsNullOrEmpty(key)) return;
        var bag = Bag(book, baseAccount);
        var map = ReadMap(bag, category);
        map[key] = destination.Id;
        bag.Set(MapSlotPrefix + category, map);
    }

    // ------------------------------------------------------------------ editor support

    /// <summary>Lists every learned mapping of the book (Bayesian and exact-text), for an import-map editor.</summary>
    public static IReadOnlyList<ImportMapEntry> List(Book book)
    {
        ArgumentNullException.ThrowIfNull(book);
        var result = new List<ImportMapEntry>();
        void Exact(Account? owner, SlotBag bag)
        {
            foreach (var cat in new[] { DescriptionCategory, MemoCategory, CsvAccountCategory })
                foreach (var (key, id) in ReadMap(bag, cat).OrderBy(k => k.Key, StringComparer.Ordinal))
                    result.Add(new ImportMapEntry(owner, cat, key, id, Live(book.FindAccount(id)), 1));
        }
        Exact(null, book.Slots);
        foreach (var a in book.Accounts)
        {
            foreach (var (token, counts) in ReadBayes(a).OrderBy(k => k.Key, StringComparer.Ordinal))
                foreach (var (idText, count) in counts)
                    if (Guid.TryParse(idText, out var id))
                        result.Add(new ImportMapEntry(a, BayesCategory, token, id, Live(book.FindAccount(id)), count));
            Exact(a, a.Slots);
        }
        return result;
    }

    /// <summary>Deletes one mapping; returns false when it was not found.</summary>
    public static bool Remove(Book book, ImportMapEntry entry)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Category == BayesCategory)
        {
            if (entry.BaseAccount is null) return false;
            var data = ReadBayes(entry.BaseAccount);
            if (!data.TryGetValue(entry.Key, out var counts) || !counts.Remove(entry.TargetAccountId.ToString())) return false;
            if (counts.Count == 0) data.Remove(entry.Key);
            if (data.Count == 0) entry.BaseAccount.Slots.Remove(BayesSlot); else entry.BaseAccount.Slots.Set(BayesSlot, data);
            return true;
        }
        var bag = Bag(book, entry.BaseAccount);
        var map = ReadMap(bag, entry.Category);
        if (!map.Remove(entry.Key)) return false;
        if (map.Count == 0) bag.Remove(MapSlotPrefix + entry.Category); else bag.Set(MapSlotPrefix + entry.Category, map);
        return true;
    }

    /// <summary>Removes every mapping whose target account no longer exists; returns the number removed.</summary>
    public static int RemoveDangling(Book book)
    {
        int n = 0;
        foreach (var e in List(book).Where(e => e.TargetAccount is null)) if (Remove(book, e)) n++;
        return n;
    }

    /// <summary>
    /// Re-points every mapping from one target account to another (used when accounts are merged). The data the
    /// removed account owned itself as import account is carried over by <see cref="MergeOwnData"/>.
    /// </summary>
    public static int Repoint(Book book, Guid fromAccountId, Account to)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(to);
        int n = 0;
        string from = fromAccountId.ToString(), target = to.Id.ToString();
        void Exact(SlotBag bag)
        {
            foreach (var cat in new[] { DescriptionCategory, MemoCategory, CsvAccountCategory })
            {
                var map = ReadMap(bag, cat);
                var keys = map.Where(kv => kv.Value == fromAccountId).Select(kv => kv.Key).ToList();
                if (keys.Count == 0) continue;
                foreach (var k in keys) map[k] = to.Id;
                bag.Set(MapSlotPrefix + cat, map);
                n += keys.Count;
            }
        }
        Exact(book.Slots);
        foreach (var a in book.Accounts)
        {
            if (a.Id == fromAccountId) continue;
            Exact(a.Slots);
            var data = ReadBayes(a);
            bool changed = false;
            foreach (var counts in data.Values)
                if (counts.Remove(from, out var c))
                {
                    counts[target] = counts.TryGetValue(target, out var old) ? old + c : c;
                    changed = true; n++;
                }
            if (changed) a.Slots.Set(BayesSlot, data);
        }
        return n;
    }

    /// <summary>
    /// Carries the learned import data an account owns as import (base) account over to another account: Bayesian
    /// token counts are added, exact-text mappings (description, memo, CSV account names) are copied where the
    /// target has none for the key, the online account id is copied when the target has none, and the "append text"
    /// choice is kept when either had it. Used when <paramref name="from"/> is merged into <paramref name="to"/>;
    /// <paramref name="from"/> may already be removed from the book (its slots are still read).
    /// </summary>
    /// <returns>The number of entries added to or changed on <paramref name="to"/>.</returns>
    public static int MergeOwnData(Account from, Account to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (ReferenceEquals(from, to)) return 0;
        int n = 0;

        var source = ReadBayes(from);
        if (source.Count > 0)
        {
            var target = ReadBayes(to);
            foreach (var (token, counts) in source)
            {
                if (!target.TryGetValue(token, out var into)) target[token] = into = new Dictionary<string, long>();
                foreach (var (id, count) in counts)
                {
                    if (count <= 0) continue;
                    into[id] = into.TryGetValue(id, out var old) ? old + count : count;
                    n++;
                }
            }
            to.Slots.Set(BayesSlot, target);
        }

        foreach (var cat in new[] { DescriptionCategory, MemoCategory, CsvAccountCategory })
        {
            var map = ReadMap(from.Slots, cat);
            if (map.Count == 0) continue;
            var into = ReadMap(to.Slots, cat);
            int added = 0;
            foreach (var (key, id) in map) if (into.TryAdd(key, id)) added++;
            if (added > 0) { to.Slots.Set(MapSlotPrefix + cat, into); n += added; }
        }

        if (string.IsNullOrEmpty(GetOnlineId(to)) && GetOnlineId(from) is { Length: > 0 } onlineId) { SetOnlineId(to, onlineId); n++; }
        if (!GetAppendText(to) && GetAppendText(from)) { SetAppendText(to, true); n++; }
        return n;
    }

    // ------------------------------------------------------------------ online account ids

    /// <summary>The bank's identifier stored on an account (<see cref="WellKnownSlots.ImportOnlineAccountId"/>); null when none.</summary>
    public static string? GetOnlineId(Account account) => account.Slots.GetString(WellKnownSlots.ImportOnlineAccountId);

    /// <summary>Stores (or with null/empty clears) the bank's identifier on an account.</summary>
    public static void SetOnlineId(Account account, string? onlineId)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (string.IsNullOrEmpty(onlineId)) account.Slots.Remove(WellKnownSlots.ImportOnlineAccountId);
        else account.Slots.Set(WellKnownSlots.ImportOnlineAccountId, onlineId);
    }

    /// <summary>
    /// Finds the account for a bank account identifier. An exact match wins (a single trailing space on either side
    /// is ignored). Otherwise the account whose stored id is the longest prefix of the requested id is used, unless
    /// two accounts tie for the longest prefix (ambiguous: null).
    /// </summary>
    public static Account? FindByOnlineId(Book book, string? onlineId)
    {
        ArgumentNullException.ThrowIfNull(book);
        if (string.IsNullOrEmpty(onlineId)) return null;
        string wanted = TrimOne(onlineId);
        Account? partial = null; int partialLen = 0; bool ambiguous = false;
        foreach (var a in book.Accounts)
        {
            var stored = GetOnlineId(a);
            if (string.IsNullOrEmpty(stored)) continue;
            string s = TrimOne(stored);
            if (s.Length == 0) continue;
            if (string.Equals(s, wanted, StringComparison.Ordinal)) return a;
            if (wanted.StartsWith(s, StringComparison.Ordinal))
            {
                if (s.Length > partialLen) { partial = a; partialLen = s.Length; ambiguous = false; }
                else if (s.Length == partialLen) ambiguous = true;
            }
        }
        return ambiguous ? null : partial;
    }

    /// <summary>The remembered "append text on update" choice of an import account.</summary>
    public static bool GetAppendText(Account account) => account.Slots.Get<bool>(AppendTextSlot);

    /// <summary>Remembers the "append text on update" choice on an import account.</summary>
    public static void SetAppendText(Account account, bool append)
    {
        if (append) account.Slots.Set(AppendTextSlot, true); else account.Slots.Remove(AppendTextSlot);
    }

    private static string TrimOne(string s) => s.Length > 0 && s[^1] == ' ' ? s[..^1] : s;

    private static Account? Live(Account? a) => a is null || a.IsDeleted || a.IsRoot ? null : a;
}
