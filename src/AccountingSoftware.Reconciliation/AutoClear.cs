using System.Diagnostics;
using System.Numerics;
using AccountingSoftware.Core;

namespace AccountingSoftware.Reconciliation;

/// <summary>Why an auto-clear search did not produce a selection.</summary>
public enum AutoClearError
{
    /// <summary>A unique selection was found.</summary>
    None,
    /// <summary>The account is already at the requested cleared balance.</summary>
    AlreadyAtBalance,
    /// <summary>More than one selection reaches the balance.</summary>
    Ambiguous,
    /// <summary>The search exceeded its time or node budget.</summary>
    Timeout,
    /// <summary>No selection reaches the balance.</summary>
    Unreachable,
}

/// <summary>Budget of an auto-clear search.</summary>
public sealed record AutoClearOptions
{
    /// <summary>Wall-time limit of the search (default 5 seconds; the reconcile window uses 1 second).</summary>
    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>Optional hard limit on visited search nodes (deterministic alternative to the time limit); 0 = none.</summary>
    public long MaxNodes { get; init; }
}

/// <summary>Result of an auto-clear search.</summary>
/// <param name="Error">None when <paramref name="Splits"/> is the unique selection.</param>
/// <param name="Splits">The uncleared splits to clear (empty on failure).</param>
public sealed record AutoClearResult(AutoClearError Error, IReadOnlyList<Split> Splits)
{
    /// <summary>True when a unique selection was found.</summary>
    public bool Success => Error == AutoClearError.None;

    /// <summary>User-facing message for the error (empty on success).</summary>
    public string Message => Error switch
    {
        AutoClearError.AlreadyAtBalance => "Account is already at Auto-Clear Balance.",
        AutoClearError.Ambiguous => "Cannot uniquely clear splits. Found multiple possibilities.",
        AutoClearError.Timeout => "Auto-clear exceeds allocated time",
        AutoClearError.Unreachable => "The selected amount cannot be cleared.",
        _ => "",
    };
}

/// <summary>
/// Auto-clear: finds the unique set of uncleared splits whose clearing brings an account's cleared balance to a
/// target. The search is an exact subset-sum over integer amounts with pruning and a time budget.
/// </summary>
public static class AutoClear
{
    /// <summary>
    /// Searches the splits of <paramref name="account"/> posted on or before <paramref name="endDate"/> (all when null).
    /// </summary>
    /// <param name="account">The account.</param>
    /// <param name="targetClearedBalance">Cleared balance to reach, raw sign (positive = debit).</param>
    /// <param name="endDate">Only splits posted on or before this date take part.</param>
    /// <param name="options">Search budget; null = defaults.</param>
    /// <param name="includeDescendants">Search the account together with its sub-accounts (they must share its commodity).</param>
    public static AutoClearResult FindSplits(Account account, Rational targetClearedBalance, DateOnly? endDate = null,
        AutoClearOptions? options = null, bool includeDescendants = false)
    {
        ArgumentNullException.ThrowIfNull(account);
        IEnumerable<Split> splits = includeDescendants ? account.SelfAndDescendants().SelectMany(a => a.Splits) : account.Splits;
        return FindSplits(splits, targetClearedBalance, account.Scu, endDate, options);
    }

    /// <summary>Core search over an arbitrary split set whose amounts share one commodity with smallest unit 1/<paramref name="scu"/>.</summary>
    public static AutoClearResult FindSplits(IEnumerable<Split> splits, Rational targetClearedBalance, int scu, DateOnly? endDate = null,
        AutoClearOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(splits);
        options ??= new AutoClearOptions();
        BigInteger target = ToUnits(targetClearedBalance, scu);
        var candidates = new List<(Split Split, BigInteger Amount)>();
        foreach (var s in splits)
        {
            if (endDate is { } end && s.Transaction.PostedDate > end) continue;
            var amount = ToUnits(s.Amount, scu);
            if (s.ReconcileState != ReconcileState.NotReconciled) { target -= amount; continue; }
            if (!amount.IsZero) candidates.Add((s, amount));
        }
        if (target.IsZero) return new AutoClearResult(AutoClearError.AlreadyAtBalance, Array.Empty<Split>());

        // largest absolute amount first; on ties debits before credits (stable for equal amounts)
        candidates = candidates
            .Select((c, i) => (c, i))
            .OrderByDescending(x => BigInteger.Abs(x.c.Amount))
            .ThenByDescending(x => x.c.Amount.Sign)
            .ThenBy(x => x.i)
            .Select(x => x.c).ToList();

        int n = candidates.Count;
        var amounts = candidates.Select(c => c.Amount).ToArray();
        var remainingPositive = new BigInteger[n + 1];
        var remainingNegative = new BigInteger[n + 1];
        for (int i = n - 1; i >= 0; i--)
        {
            remainingPositive[i] = remainingPositive[i + 1] + (amounts[i].Sign > 0 ? amounts[i] : BigInteger.Zero);
            remainingNegative[i] = remainingNegative[i + 1] + (amounts[i].Sign < 0 ? amounts[i] : BigInteger.Zero);
        }

        var included = new bool[n];
        var phase = new byte[n + 1];
        bool[]? solution = null;
        var error = AutoClearError.None;
        long nodes = 0;
        var watch = Stopwatch.StartNew();
        int depth = 0;
        while (depth >= 0)
        {
            if (depth == n) { depth--; continue; }
            if (phase[depth] == 0)
            {
                nodes++;
                if (options.MaxNodes > 0 && nodes > options.MaxNodes) { error = AutoClearError.Timeout; break; }
                if (nodes % 100_000 == 0 && watch.Elapsed > options.TimeLimit) { error = AutoClearError.Timeout; break; }
                if (target < remainingNegative[depth] || target > remainingPositive[depth]) { depth--; continue; }
                // first branch: include this candidate
                phase[depth] = 1;
                included[depth] = true;
                target -= amounts[depth];
                if (target.IsZero)
                {
                    if (solution is not null) { error = AutoClearError.Ambiguous; break; }
                    solution = (bool[])included.Clone();
                    continue;                       // nothing below a hit is explored; fall through to the exclusion branch
                }
                depth++;
                phase[depth] = 0;
                continue;
            }
            if (phase[depth] == 1)
            {
                // second branch: exclude this candidate
                included[depth] = false;
                target += amounts[depth];
                phase[depth] = 2;
                depth++;
                phase[depth] = 0;
                continue;
            }
            depth--;
        }

        if (error != AutoClearError.None) return new AutoClearResult(error, Array.Empty<Split>());
        if (solution is null) return new AutoClearResult(AutoClearError.Unreachable, Array.Empty<Split>());
        var found = new List<Split>();
        for (int i = 0; i < n; i++) if (solution[i]) found.Add(candidates[i].Split);
        found.Sort(Ordering.CompareSplits);
        return new AutoClearResult(AutoClearError.None, found);
    }

    /// <summary>Marks the given splits as cleared. Returns the number of splits changed.</summary>
    public static int Apply(IEnumerable<Split> splits)
    {
        ArgumentNullException.ThrowIfNull(splits);
        int changed = 0;
        foreach (var s in splits.ToList())
        {
            if (s.ReconcileState != ReconcileState.NotReconciled) continue;
            s.SetReconcileState(ReconcileState.Cleared);
            changed++;
        }
        return changed;
    }

    private static BigInteger ToUnits(Rational value, int scu) => value.ConvertTo(scu, RoundingMode.HalfUp).Numerator;
}
