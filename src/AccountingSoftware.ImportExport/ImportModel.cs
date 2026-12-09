using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport;

/// <summary>What happens to one imported row when the import is applied.</summary>
public enum ImportAction
{
    /// <summary>Ignore the row.</summary>
    Skip,
    /// <summary>Create a new transaction from the row.</summary>
    Add,
    /// <summary>Mark the selected existing split as cleared and attach the online id; the row itself is not added.</summary>
    Clear,
    /// <summary>Overwrite date/amount/text of the selected existing transaction from the row, then clear it.</summary>
    Update,
}

/// <summary>Whether an existing split is already claimed by an imported row of the current session.</summary>
public enum PendingMatchType
{
    /// <summary>No row selects the split.</summary>
    None,
    /// <summary>Only automatically selected rows claim the split.</summary>
    Auto,
    /// <summary>At least one row claims the split by the user's explicit choice.</summary>
    Manual,
}

/// <summary>Outcome of one row after <see cref="ImportSession.Apply"/>.</summary>
public enum ImportRowStatus
{
    /// <summary>Not applied yet.</summary>
    Pending,
    /// <summary>A new transaction was created.</summary>
    Added,
    /// <summary>The matched split was cleared.</summary>
    Cleared,
    /// <summary>The matched transaction was updated and cleared.</summary>
    Updated,
    /// <summary>The row was skipped on request.</summary>
    Skipped,
    /// <summary>The row could not be applied; see <see cref="ImportRow.Error"/>.</summary>
    Failed,
}

/// <summary>Preferences of the generic import matcher. Immutable; use <c>with</c> to change values.</summary>
/// <param name="SkipEnabled">Skip may be chosen automatically for uncertain matches.</param>
/// <param name="UpdateEnabled">Update may be chosen automatically.</param>
/// <param name="DisplayThreshold">Minimum score for a candidate to be listed.</param>
/// <param name="AddThreshold">A best score at or below this defaults to <see cref="ImportAction.Add"/>.</param>
/// <param name="ClearThreshold">A best score at or above this defaults to <see cref="ImportAction.Clear"/> (or Update).</param>
/// <param name="DateThresholdDays">A date difference up to this many days is "likely".</param>
/// <param name="DateNotThresholdDays">A date difference above this many days is "unlikely".</param>
/// <param name="FuzzyAmount">Tolerance on the amount ("ATM fee"), in units of the account commodity. Null means 2.</param>
/// <param name="MatchDateHardLimitDays">Search window for candidates either side of the imported date range.</param>
/// <param name="UseBayes">Use the token-based Bayesian destination guess instead of the exact description map.</param>
/// <param name="StampOriginalEntry">Record original-entry attribution (<see cref="Transaction.SetOriginalEntry"/>) on added transactions.</param>
/// <param name="MarkAddedAsCleared">Mark the source split of an added transaction as cleared when the file gives it no state (it comes from a bank statement). Switch off when re-importing a backup.</param>
public sealed record ImportSettings(
    bool SkipEnabled = true,
    bool UpdateEnabled = true,
    int DisplayThreshold = 1,
    int AddThreshold = 3,
    int ClearThreshold = 6,
    int DateThresholdDays = 4,
    int DateNotThresholdDays = 14,
    Rational? FuzzyAmount = null,
    int MatchDateHardLimitDays = 42,
    bool UseBayes = true,
    bool StampOriginalEntry = true,
    bool MarkAddedAsCleared = true)
{
    /// <summary>The default settings.</summary>
    public static ImportSettings Default { get; } = new();

    /// <summary>The effective amount tolerance (2 when <see cref="FuzzyAmount"/> is null).</summary>
    public Rational EffectiveFuzzyAmount => FuzzyAmount ?? new Rational(2);
}

/// <summary>One split of an <see cref="ImportDraft"/>.</summary>
public sealed class ImportDraftSplit
{
    /// <summary>Account posted to (null = orphan; the kernel assigns Orphan-CUR at commit).</summary>
    public Account? Account { get; set; }
    /// <summary>Quantity in the account commodity; positive = debit.</summary>
    public Rational Amount { get; set; }
    /// <summary>Value in the draft currency; positive = debit.</summary>
    public Rational Value { get; set; }
    /// <summary>Split memo.</summary>
    public string Memo { get; set; } = "";
    /// <summary>Split action.</summary>
    public string Action { get; set; } = "";
    /// <summary>Bank-assigned unique transaction id (OFX FITID); null when the source has none.</summary>
    public string? OnlineId { get; set; }
    /// <summary>Reconcile state to give the split.</summary>
    public ReconcileState ReconcileState { get; set; } = ReconcileState.NotReconciled;
    /// <summary>Reconcile date (used with <see cref="ReconcileState.Reconciled"/>).</summary>
    public DateOnly? ReconcileDate { get; set; }
    /// <summary>Marks a stock-split leg (share count changes, value stays zero).</summary>
    public bool IsStockSplit { get; set; }
}

/// <summary>
/// Hints for the balancing ("last") split that an importer could not create itself, e.g. a CSV transfer account in a
/// foreign commodity without a usable rate.
/// </summary>
public sealed record LastSplitInfo
{
    /// <summary>Destination account.</summary>
    public Account? Account { get; init; }
    /// <summary>Price of one unit of the destination commodity in the draft currency.</summary>
    public Rational? Price { get; init; }
    /// <summary>Explicit amount in the destination commodity.</summary>
    public Rational? Amount { get; init; }
    /// <summary>Action of the balancing split.</summary>
    public string? Action { get; init; }
    /// <summary>Memo of the balancing split.</summary>
    public string? Memo { get; init; }
    /// <summary>Reconcile state of the balancing split.</summary>
    public ReconcileState? ReconcileState { get; init; }
    /// <summary>Reconcile date of the balancing split.</summary>
    public DateOnly? ReconcileDate { get; init; }
}

/// <summary>
/// A transaction read from an import file that is not part of the book yet. The first split is the "source split"
/// in the account being imported; only it takes part in matching.
/// </summary>
public sealed class ImportDraft
{
    /// <summary>Posting date.</summary>
    public DateOnly PostedDate { get; set; }
    /// <summary>Transaction number (cheque number, reference).</summary>
    public string Num { get; set; } = "";
    /// <summary>Description (payee).</summary>
    public string Description { get; set; } = "";
    /// <summary>Notes; null when none.</summary>
    public string? Notes { get; set; }
    /// <summary>Transaction currency (a commodity registered in the book).</summary>
    public Commodity Currency { get; set; } = null!;
    /// <summary>Splits; the first one is the source split.</summary>
    public List<ImportDraftSplit> Splits { get; } = new();
    /// <summary>When set the transaction is voided with this reason right after it has been added.</summary>
    public string? VoidReason { get; set; }
    /// <summary>When the transaction was originally entered at the source (e.g. the OFX posting timestamp); null = unknown.</summary>
    public DateTimeOffset? OriginalEnteredAt { get; set; }
    /// <summary>Who entered it at the source (e.g. "ofx:MYBANK"); null = the source label.</summary>
    public string? OriginalEnteredBy { get; set; }
    /// <summary>Short source label: "ofx", "qif", "csv".</summary>
    public string Source { get; set; } = "import";
    /// <summary>Hints for a balancing split the importer could not create.</summary>
    public LastSplitInfo? LastSplit { get; set; }
    /// <summary>1-based line or record number in the source file (0 = unknown).</summary>
    public int SourceLine { get; set; }

    /// <summary>The source split (first split); null for an empty draft.</summary>
    public ImportDraftSplit? FirstSplit => Splits.Count > 0 ? Splits[0] : null;

    /// <summary>Sum of the split values rounded to the currency fraction; zero when the draft balances.</summary>
    public Rational Imbalance()
    {
        Rational sum = Rational.Zero;
        foreach (var s in Splits) sum += s.IsStockSplit ? Rational.Zero : s.Value;
        return Currency is null ? sum.Reduce() : sum.ConvertTo(Currency.Fraction, RoundingMode.HalfUp);
    }

    /// <summary>Adds a split and returns it.</summary>
    public ImportDraftSplit AddSplit(Account? account, Rational amount, Rational value, string memo = "", string action = "")
    {
        var s = new ImportDraftSplit { Account = account, Amount = amount, Value = value, Memo = memo ?? "", Action = action ?? "" };
        Splits.Add(s);
        return s;
    }
}

/// <summary>A scored candidate: an existing split that may be the same real-world transaction as an imported row.</summary>
public sealed class MatchInfo
{
    internal MatchInfo(Split split, int probability, bool updateProposed)
    {
        Split = split; Probability = probability; UpdateProposed = updateProposed;
    }

    /// <summary>The existing split (in the same account as the row's source split).</summary>
    public Split Split { get; }
    /// <summary>The existing transaction.</summary>
    public Transaction Transaction => Split.Transaction;
    /// <summary>Heuristic score; higher is a better match.</summary>
    public int Probability { get; }
    /// <summary>True unless amount and date both matched exactly, i.e. an update would change something.</summary>
    public bool UpdateProposed { get; }
}

/// <summary>Summary returned by <see cref="ImportSession.Apply"/>.</summary>
public sealed class ImportResult
{
    /// <summary>Rows added as new transactions.</summary>
    public int Added { get; internal set; }
    /// <summary>Rows that cleared an existing split.</summary>
    public int Cleared { get; internal set; }
    /// <summary>Rows that updated an existing transaction.</summary>
    public int Updated { get; internal set; }
    /// <summary>Rows skipped.</summary>
    public int Skipped { get; internal set; }
    /// <summary>Rows that failed.</summary>
    public int Failed { get; internal set; }
    /// <summary>The transactions created by Add.</summary>
    public List<Transaction> CreatedTransactions { get; } = new();
    /// <summary>Human-readable warnings (assumed exchange rates, ignored rows, failures).</summary>
    public List<string> Warnings { get; } = new();
}
