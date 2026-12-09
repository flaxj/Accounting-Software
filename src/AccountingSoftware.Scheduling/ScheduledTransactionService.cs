using System.Globalization;
using System.Numerics;
using AccountingSoftware.Core;

namespace AccountingSoftware.Scheduling;

/// <summary>Whether a validation issue blocks saving or only needs the user's confirmation.</summary>
public enum SxIssueSeverity
{
    /// <summary>Must be fixed.</summary>
    Error,
    /// <summary>Ask the user "continue anyway?".</summary>
    Confirmation,
}

/// <summary>Kinds of scheduled-transaction validation issues.</summary>
public enum SxIssueCode
{
    /// <summary>A template split has no valid account.</summary>
    InvalidAccount,
    /// <summary>A formula cannot be parsed.</summary>
    InvalidFormula,
    /// <summary>A template transaction does not balance.</summary>
    Unbalanced,
    /// <summary>The name is empty.</summary>
    NameRequired,
    /// <summary>Another scheduled transaction has the same name.</summary>
    DuplicateName,
    /// <summary>Auto-create is not possible with user variables.</summary>
    AutoCreateWithVariables,
    /// <summary>Auto-create is not possible with more than one commodity.</summary>
    AutoCreateMultiCommodity,
    /// <summary>Auto-create is not possible without template splits.</summary>
    AutoCreateWithoutSplits,
    /// <summary>The end specification is inconsistent.</summary>
    InvalidEnd,
    /// <summary>The schedule never produces an occurrence.</summary>
    NeverRuns,
}

/// <summary>One finding of <see cref="ScheduledTransactionService.Validate"/>.</summary>
public sealed record SxValidationIssue(SxIssueSeverity Severity, SxIssueCode Code, string Message);

/// <summary>Defaults applied to new scheduled transactions (stored in the book).</summary>
public sealed record SxDefaults
{
    /// <summary>New scheduled transactions are auto-create.</summary>
    public bool AutoCreate { get; init; }
    /// <summary>Notify about auto-created transactions.</summary>
    public bool Notify { get; init; }
    /// <summary>Advance-create days.</summary>
    public int AdvanceCreateDays { get; init; }
    /// <summary>Advance-remind days.</summary>
    public int AdvanceRemindDays { get; init; }
}

/// <summary>An entry of the upcoming calendar.</summary>
public sealed record UpcomingOccurrence(DateOnly Date, ScheduledTransaction Sx, int SequenceNumber, bool IsPostponed);

/// <summary>Projected effect of the scheduled transactions on account balances over a date range.</summary>
public sealed class CashFlowProjection
{
    internal readonly Dictionary<Guid, Rational> Totals = new();

    /// <summary>Net change per account id (positive = debit), in the account's commodity.</summary>
    public IReadOnlyDictionary<Guid, Rational> ByAccount => Totals;

    /// <summary>Problems (formulas needing variables, missing exchange rates, unknown accounts).</summary>
    public List<string> Errors { get; } = new();

    /// <summary>Net change of one account (zero when not affected).</summary>
    public Rational For(Account account) => Totals.TryGetValue(account.Id, out var v) ? v : Rational.Zero;
}

/// <summary>Outcome of <see cref="ScheduledTransactionService.RunSinceLastRun"/>.</summary>
public sealed class SinceLastRunResult
{
    internal SinceLastRunResult(SxInstanceModel model, SxSummary summary, SxApplyResult autoCreated)
    {
        Model = model;
        Summary = summary;
        AutoCreated = autoCreated;
    }

    /// <summary>The instance model, already applied for auto-create scheduled transactions; show it when <see cref="NeedsReview"/>.</summary>
    public SxInstanceModel Model { get; }

    /// <summary>Counts taken before the automatic creation.</summary>
    public SxSummary Summary { get; }

    /// <summary>What the automatic pass created, and its errors.</summary>
    public SxApplyResult AutoCreated { get; }

    /// <summary>True when nothing was done because the book is read-only.</summary>
    public bool SkippedReadOnly => AutoCreated.SkippedReadOnly;

    /// <summary>True when the user should review <see cref="Model"/> and then call <see cref="SxInstanceModel.Apply"/>.</summary>
    public bool NeedsReview => !SkippedReadOnly && Summary.NeedsReview;

    /// <summary>Number of transactions created automatically.</summary>
    public int AutoCreatedCount => AutoCreated.CreatedTransactionIds.Count;

    /// <summary>
    /// Number of automatically created transactions the user asked to be told about (those of scheduled
    /// transactions with <see cref="ScheduledTransaction.AutoCreateNotify"/>).
    /// </summary>
    public int NotifyCount => AutoCreated.CreatedInstances.Where(i => i.Sx.AutoCreateNotify).Sum(i => i.CreatedTransactionIds.Count);
}

/// <summary>
/// Scheduled transactions of a book: maintenance, validation, instance generation, the since-last-run pass,
/// the upcoming calendar and the cash-flow projection. Cheap to construct; holds no state besides the book.
/// </summary>
public sealed class ScheduledTransactionService
{
    private const string DefaultsSlot = "sched.sxDefaults";
    private readonly Book _book;

    /// <summary>Creates the service for a book.</summary>
    public ScheduledTransactionService(Book book)
    {
        _book = book ?? throw new ArgumentNullException(nameof(book));
        SchedulingModule.Register();
    }

    private EntityCollection<ScheduledTransaction> Collection => _book.Collection<ScheduledTransaction>();

    /// <summary>All scheduled transactions in creation order.</summary>
    public IReadOnlyList<ScheduledTransaction> All => Collection.ToList();

    /// <summary>Finds a scheduled transaction by id.</summary>
    public ScheduledTransaction? Find(Guid id) => Collection.Find(id);

    /// <summary>Finds a scheduled transaction by exact name.</summary>
    public ScheduledTransaction? FindByName(string name) => Collection.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));

    /// <summary>Defaults for new scheduled transactions (kept in a book slot).</summary>
    public SxDefaults Defaults
    {
        get => _book.Slots.Get<SxDefaults>(DefaultsSlot) ?? new SxDefaults();
        set { _book.EnsureWritable(); _book.Slots.Set(DefaultsSlot, value ?? new SxDefaults()); }
    }

    /// <summary>A new, not yet added scheduled transaction carrying the book's <see cref="Defaults"/>.</summary>
    public ScheduledTransaction NewWithDefaults(string name = "")
    {
        var d = Defaults;
        return new ScheduledTransaction
        {
            Name = name,
            AutoCreate = d.AutoCreate,
            AutoCreateNotify = d.AutoCreate && d.Notify,
            AdvanceCreateDays = d.AdvanceCreateDays,
            AdvanceRemindDays = d.AdvanceRemindDays,
        };
    }

    /// <summary>Adds a scheduled transaction to the book (recurrences are normalised).</summary>
    /// <exception cref="AccountingException">The book is read-only, or the end date is before the start date.</exception>
    public ScheduledTransaction Add(ScheduledTransaction sx)
    {
        ArgumentNullException.ThrowIfNull(sx);
        _book.EnsureWritable();
        CheckEnd(sx);
        Normalize(sx);
        return Collection.Add(sx);
    }

    /// <summary>Creates and adds a scheduled transaction with one recurrence, using the book's defaults.</summary>
    public ScheduledTransaction Create(string name, DateOnly startDate, Recurrence recurrence, params TemplateTransaction[] templates)
    {
        ArgumentNullException.ThrowIfNull(recurrence);
        var sx = NewWithDefaults(name);
        sx.StartDate = startDate;
        sx.Schedule.Add(recurrence);
        sx.Templates.AddRange(templates);
        return Add(sx);
    }

    /// <summary>Declares that a scheduled transaction was edited: normalises it, stamps the modification and marks the book dirty.</summary>
    /// <exception cref="AccountingException">The book is read-only, or the end date is before the start date.</exception>
    public void Update(ScheduledTransaction sx)
    {
        ArgumentNullException.ThrowIfNull(sx);
        _book.EnsureWritable();
        CheckEnd(sx);
        Normalize(sx);
        Collection.Update(sx);
    }

    /// <summary>Deletes a scheduled transaction with its templates and postponed instances. Created transactions stay.</summary>
    public bool Delete(ScheduledTransaction sx)
    {
        ArgumentNullException.ThrowIfNull(sx);
        _book.EnsureWritable();
        return Collection.Remove(sx.Id);
    }

    private static void CheckEnd(ScheduledTransaction sx)
    {
        if (sx.EndDate is { } end && sx.StartDate is { } start && end < start)
            throw new AccountingException(ErrorCode.InvalidArgument, "The end date must not be before the start date.");
    }

    private static void Normalize(ScheduledTransaction sx)
    {
        for (int i = 0; i < sx.Schedule.Count; i++) sx.Schedule[i] = sx.Schedule[i].Normalize();
        if (!sx.AutoCreate) sx.AutoCreateNotify = false;
    }

    /// <summary>Scheduled transactions with a template split posting to the account (warn before deleting it).</summary>
    public IReadOnlyList<ScheduledTransaction> GetReferencing(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return Collection.Where(s => s.ReferencesAccount(account.Id)).ToList();
    }

    /// <summary>Transactions that were created from the scheduled transaction.</summary>
    public IReadOnlyList<Transaction> GetCreatedTransactions(ScheduledTransaction sx)
    {
        ArgumentNullException.ThrowIfNull(sx);
        return _book.Transactions.Where(t => t.Slots.TryGet<Guid>(WellKnownSlots.ScheduledTransactionId, out var id) && id == sx.Id).ToList();
    }

    // ---- variables ------------------------------------------------------------------------------------

    /// <summary>
    /// Names of the variables an instance of the scheduled transaction needs: the identifiers used in its formulas
    /// (without the predefined <c>i</c>) plus one exchange-rate variable <c>"XXX -&gt; YYY"</c> for every split whose
    /// account commodity differs from the transaction currency. Unparsable formulas are skipped.
    /// </summary>
    public IReadOnlyList<string> GetVariableNames(ScheduledTransaction sx)
    {
        ArgumentNullException.ThrowIfNull(sx);
        var names = new List<string>();
        void AddName(string n) { if (n != SchedulingModule.InstanceVariable && !names.Contains(n)) names.Add(n); }
        foreach (var template in sx.Templates)
        {
            var currency = SxTransactionFactory.ResolveCurrency(_book, template, null, sx.Name);
            foreach (var split in template.Splits)
            {
                if (split.IsMarker) continue;
                foreach (var text in new[] { split.CreditFormula, split.DebitFormula })
                    if (Formula.TryParse(text, out var f, out _))
                        foreach (var v in f!.Variables) AddName(v);
                var commodity = _book.FindAccount(split.AccountId)?.Commodity;
                if (currency is not null && commodity is not null && !commodity.Equiv(currency))
                    AddName(SxTransactionFactory.RateVariableName(commodity, currency));
            }
        }
        return names;
    }

    // ---- validation -----------------------------------------------------------------------------------

    /// <summary>
    /// The checks of the scheduled-transaction editor. <see cref="SxIssueSeverity.Error"/> issues must be fixed;
    /// <see cref="SxIssueSeverity.Confirmation"/> issues are questions for the user ("save anyway?").
    /// </summary>
    public IReadOnlyList<SxValidationIssue> Validate(ScheduledTransaction sx)
    {
        ArgumentNullException.ThrowIfNull(sx);
        var issues = new List<SxValidationIssue>();
        void Error(SxIssueCode code, string message) => issues.Add(new SxValidationIssue(SxIssueSeverity.Error, code, message));
        void Confirm(SxIssueCode code, string message) => issues.Add(new SxValidationIssue(SxIssueSeverity.Confirmation, code, message));

        // 1. accounts and formulas
        bool formulasOk = true;
        var commodities = new HashSet<string>(StringComparer.Ordinal);
        int splitCount = 0;
        foreach (var template in sx.Templates)
            foreach (var split in template.Splits)
            {
                splitCount++;
                var account = _book.FindAccount(split.AccountId);
                if (account is null) Error(SxIssueCode.InvalidAccount, $"Split with memo {split.Memo} has an invalid account.");
                else if (!split.IsMarker && account.Commodity is { } c) commodities.Add(c.UniqueName);
                foreach (var (text, side) in new[] { (split.CreditFormula, "Credit"), (split.DebitFormula, "Debit") })
                    if (!Formula.TryParse(text, out _, out var err))
                    {
                        formulasOk = false;
                        Error(SxIssueCode.InvalidFormula, $"Split with memo {split.Memo} has an unparsable {side} Formula: {err}");
                    }
            }

        // 2. balance, with random values for the variables
        if (formulasOk)
        {
            var random = new Random(20240229);
            foreach (var template in sx.Templates)
            {
                var debits = template.Splits.Select(s => Formula.Parse(s.DebitFormula)).ToList();
                var credits = template.Splits.Select(s => Formula.Parse(s.CreditFormula)).ToList();
                var names = debits.Concat(credits).SelectMany(f => f.Variables).Distinct().ToList();
                int passes = names.Count > 0 ? 5 : 1;
                bool balanced = true;
                for (int pass = 0; pass < passes && balanced; pass++)
                {
                    var values = names.ToDictionary(n => n, _ => new Rational(random.Next(1, 1000)));
                    var sum = Rational.Zero;
                    bool ok = true;
                    foreach (var f in debits) { ok &= f.TryEvaluate(values, out var v, out _); sum += v; }
                    foreach (var f in credits) { ok &= f.TryEvaluate(values, out var v, out _); sum -= v; }
                    if (ok && !sum.IsZero) balanced = false;
                }
                if (!balanced)
                    Confirm(SxIssueCode.Unbalanced, $"The Scheduled Transaction Editor cannot automatically balance this transaction ('{template.Description}'). Should it still be entered?");
            }
        }

        // 3. name
        if (string.IsNullOrWhiteSpace(sx.Name)) Error(SxIssueCode.NameRequired, "Please name the Scheduled Transaction.");
        else if (Collection.Any(o => o.Id != sx.Id && string.Equals(o.Name, sx.Name, StringComparison.Ordinal)))
            Confirm(SxIssueCode.DuplicateName, $"A Scheduled Transaction with the name \"{sx.Name}\" already exists. Are you sure you want to name this one the same?");

        // 4. auto-create restrictions
        if (sx.AutoCreate)
        {
            if (splitCount == 0) Error(SxIssueCode.AutoCreateWithoutSplits, "Scheduled Transactions without a template transaction cannot be automatically created.");
            else if (commodities.Count > 1) Error(SxIssueCode.AutoCreateMultiCommodity, "Scheduled Transactions with multiple commodities cannot be automatically created.");
            else if (GetVariableNames(sx).Count > 0) Error(SxIssueCode.AutoCreateWithVariables, "Scheduled Transactions with variables cannot be automatically created.");
        }

        // 5. end specification
        if (sx.EndDate is not null && sx.TotalOccurrences > 0)
            Error(SxIssueCode.InvalidEnd, "Choose either an end date or a number of occurrences, not both.");
        if (sx.EndDate is { } end && sx.StartDate is { } start && end < start)
            Error(SxIssueCode.InvalidEnd, "The end date must not be before the start date.");
        if (sx.TotalOccurrences > 0 && sx.RemainingOccurrences > sx.TotalOccurrences)
            Error(SxIssueCode.InvalidEnd, "The number of remaining occurrences is greater than the number of total occurrences.");

        // 6. will it ever run?
        var first = sx.NextUnbounded(null);
        if (first is null || (sx.EndDate is { } e && first > e))
            Confirm(SxIssueCode.NeverRuns, "You have attempted to create a Scheduled Transaction which will never run. Do you really want to do this?");

        return issues;
    }

    // ---- from an existing transaction -----------------------------------------------------------------

    internal static string FormatNumber(Rational value, int minPlaces = 0)
    {
        var r = value.Reduce();
        var pow = BigInteger.One;
        for (int places = 0; places <= 12; places++, pow *= 10)
            if ((pow % r.Denominator).IsZero) return r.ToDecimalString(Math.Max(places, minPlaces));
        return $"{r.Numerator.ToString(CultureInfo.InvariantCulture)}/{r.Denominator.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>The recurrence of a quick frequency starting on a date.</summary>
    public static Recurrence QuickRecurrence(QuickFrequency frequency, DateOnly start) => frequency switch
    {
        QuickFrequency.Daily => Recurrence.Create(1, PeriodType.Day, start),
        QuickFrequency.Weekly => Recurrence.Create(1, PeriodType.Week, start),
        QuickFrequency.BiWeekly => Recurrence.Create(2, PeriodType.Week, start),
        QuickFrequency.Monthly => Recurrence.Create(1, PeriodType.Month, start),
        QuickFrequency.Quarterly => Recurrence.Create(3, PeriodType.Month, start),
        QuickFrequency.Annually => Recurrence.Create(12, PeriodType.Month, start),
        _ => throw new AccountingException(ErrorCode.InvalidArgument, "Unknown frequency."),
    };

    /// <summary>
    /// Builds and adds a scheduled transaction from an existing transaction: name and description from the
    /// transaction, one template split per split (positive value = debit formula, otherwise credit formula),
    /// instance counter 1, auto-create settings from <see cref="Defaults"/>. Use <see cref="Validate"/> afterwards
    /// to learn whether the template balances.
    /// </summary>
    /// <param name="transaction">Source transaction; must not be open for editing.</param>
    /// <param name="frequency">Quick frequency.</param>
    /// <param name="startDate">First occurrence.</param>
    /// <param name="end">How the schedule ends.</param>
    /// <param name="endDate">Required for <see cref="SxEndType.OnDate"/>.</param>
    /// <param name="occurrences">Required for <see cref="SxEndType.AfterOccurrences"/>.</param>
    /// <param name="name">Name; defaults to the transaction description.</param>
    /// <exception cref="AccountingException">The transaction is being edited, or the end arguments are missing.</exception>
    public ScheduledTransaction CreateFromTransaction(Transaction transaction, QuickFrequency frequency, DateOnly startDate,
        SxEndType end = SxEndType.Never, DateOnly? endDate = null, int? occurrences = null, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (transaction.IsEditing)
            throw new AccountingException(ErrorCode.InvalidState, "Cannot create a Scheduled Transaction from a Transaction currently being edited. Please Enter the Transaction before Scheduling.");

        var sx = NewWithDefaults(string.IsNullOrEmpty(name) ? transaction.Description : name);
        sx.StartDate = startDate;
        sx.Schedule.Add(QuickRecurrence(frequency, startDate));
        sx.InstanceCount = 1;
        switch (end)
        {
            case SxEndType.OnDate:
                sx.EndOnDate(endDate ?? throw new AccountingException(ErrorCode.InvalidArgument, "An end date is required."));
                break;
            case SxEndType.AfterOccurrences:
                sx.EndAfter(occurrences ?? throw new AccountingException(ErrorCode.InvalidArgument, "The number of occurrences is required."));
                break;
        }

        var template = new TemplateTransaction
        {
            Description = transaction.Description,
            Num = transaction.Num,
            Notes = transaction.Notes,
            Currency = transaction.Currency.UniqueName,
        };
        int places = 0;
        for (long f = transaction.Currency.Fraction; f >= 10 && f % 10 == 0; f /= 10) places++;
        foreach (var split in transaction.Splits)
        {
            var ts = new TemplateSplit { AccountId = split.Account?.Id ?? Guid.Empty, Memo = split.Memo, Action = split.Action };
            if (split.Value.IsPositive) ts.DebitFormula = FormatNumber(split.Value, places);
            else ts.CreditFormula = FormatNumber(split.Value.Abs(), places);
            template.Splits.Add(ts);
        }
        sx.Templates.Add(template);
        return Add(sx);
    }

    // ---- instances ------------------------------------------------------------------------------------

    /// <summary>
    /// The pending instances of all enabled scheduled transactions up to <paramref name="rangeEnd"/> (default:
    /// today by the book clock): postponed instances, to-create instances up to the range end plus the
    /// advance-create days, then reminders for the advance-remind days after that.
    /// </summary>
    public SxInstanceModel GenerateInstances(DateOnly? rangeEnd = null)
    {
        var model = new SxInstanceModel(_book, rangeEnd ?? _book.Clock.Today(), includeDisabled: false);
        foreach (var sx in Collection)
            if (sx.Enabled) model.Add(GenerateGroup(sx, model.RangeEnd, addNextWhenEmpty: false));
        return model;
    }

    /// <summary>
    /// The pending instances of the given scheduled transactions, disabled ones included. One without any pending
    /// instance gets its single next occurrence as a reminder, so there is always something to act on.
    /// </summary>
    public SxInstanceModel GenerateInstances(IEnumerable<ScheduledTransaction> selected, DateOnly? rangeEnd = null)
    {
        ArgumentNullException.ThrowIfNull(selected);
        var model = new SxInstanceModel(_book, rangeEnd ?? _book.Clock.Today(), includeDisabled: true);
        foreach (var sx in selected.Distinct()) model.Add(GenerateGroup(sx, model.RangeEnd, addNextWhenEmpty: true));
        return model;
    }

    private SxInstances GenerateGroup(ScheduledTransaction sx, DateOnly rangeEnd, bool addNextWhenEmpty)
    {
        var group = new SxInstances(sx) { VariableNames = GetVariableNames(sx) };
        var creationEnd = AddDaysSafe(rangeEnd, sx.AdvanceCreateDays);
        var remindEnd = AddDaysSafe(creationEnd, sx.AdvanceRemindDays);

        void Emit(SxInstanceState state, DateOnly date, SxTemporalState temporal)
        {
            var inst = new SxInstance(group, state, date, temporal);
            inst.AddVariable(new SxVariable(SchedulingModule.InstanceVariable, new Rational(temporal.InstanceNumber), editable: false));
            foreach (var name in group.VariableNames) inst.AddVariable(new SxVariable(name, null, editable: true));
            group.Add(inst);
        }

        foreach (var deferred in sx.Deferred)
        {
            var date = sx.GetNextInstance(deferred)
                ?? sx.NextUnbounded(deferred.LastDate);
            if (date is { } d) Emit(SxInstanceState.Postponed, d, deferred);
        }

        var state = sx.CreateTemporalState();
        var current = sx.GetNextInstance(state);
        group.NextInstanceDate = current;
        while (current is { } due && due <= creationEnd)
        {
            Emit(SxInstanceState.ToCreate, due, state);
            state = sx.Advance(state);
            current = sx.GetNextInstance(state);
        }
        while (current is { } soon && soon <= remindEnd)
        {
            Emit(SxInstanceState.Reminder, soon, state);
            state = sx.Advance(state);
            current = sx.GetNextInstance(state);
        }
        if (addNextWhenEmpty && group.Instances.Count == 0 && group.NextInstanceDate is { } next)
            Emit(SxInstanceState.Reminder, next, sx.CreateTemporalState());
        return group;
    }

    private static DateOnly AddDaysSafe(DateOnly date, int days) =>
        days <= 0 ? date : DateOnly.MaxValue.DayNumber - date.DayNumber < days ? DateOnly.MaxValue : date.AddDays(days);

    /// <summary>
    /// The "since last run" pass (run it when a book is opened, or on demand): generates the instances up to
    /// today, creates the transactions of auto-create scheduled transactions and returns the model. When
    /// <see cref="SinceLastRunResult.NeedsReview"/> is set, show the model, let the user change states and bind
    /// variables, then call <see cref="SxInstanceModel.Apply"/>. Does nothing on a read-only book.
    /// </summary>
    public SinceLastRunResult RunSinceLastRun(DateOnly? today = null)
    {
        var model = GenerateInstances(today);
        var summary = model.Summarize();
        var auto = model.Apply(autoCreateOnly: true);
        return new SinceLastRunResult(model, summary, auto);
    }

    // ---- calendar and projection ----------------------------------------------------------------------

    /// <summary>
    /// The upcoming calendar: every future occurrence dated within [<paramref name="from"/>, <paramref name="to"/>],
    /// sorted by date, including postponed instances. Disabled scheduled transactions are left out unless asked for.
    /// </summary>
    public IReadOnlyList<UpcomingOccurrence> GetUpcoming(DateOnly from, DateOnly to, bool includeDisabled = false)
    {
        var result = new List<UpcomingOccurrence>();
        foreach (var sx in Collection)
        {
            if (!sx.Enabled && !includeDisabled) continue;
            foreach (var deferred in sx.Deferred)
                if (sx.GetNextInstance(deferred) is { } d && d >= from && d <= to)
                    result.Add(new UpcomingOccurrence(d, sx, deferred.InstanceNumber, true));
            var state = sx.CreateTemporalState();
            while (sx.GetNextInstance(state) is { } date && date <= to)
            {
                if (date >= from) result.Add(new UpcomingOccurrence(date, sx, state.InstanceNumber, false));
                state = sx.Advance(state);
            }
        }
        return result.OrderBy(o => o.Date).ThenBy(o => o.Sx.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Projects the effect of all enabled scheduled transactions over a date range: for every template split,
    /// (debit - credit) times the number of occurrences in the range is added to the split's account. Formulas are
    /// evaluated without variables; a formula that needs one, and a split in a commodity other than its template's
    /// first split, contribute nothing and are reported in <see cref="CashFlowProjection.Errors"/>.
    /// </summary>
    public CashFlowProjection ProjectCashFlow(DateOnly from, DateOnly to)
    {
        var projection = new CashFlowProjection();
        foreach (var sx in Collection)
        {
            if (!sx.Enabled) continue;
            int count = sx.CountOccurrences(from, to);
            if (count == 0) continue;
            foreach (var template in sx.Templates)
            {
                Commodity? firstCommodity = null;
                foreach (var split in template.Splits)
                {
                    var account = _book.FindAccount(split.AccountId);
                    if (account is null)
                    {
                        projection.Errors.Add($"Unknown account for guid [{split.AccountId}] in SX [{sx.Name}].");
                        continue;
                    }
                    firstCommodity ??= account.Commodity;
                    if (firstCommodity is not null && account.Commodity is { } c && !c.Equiv(firstCommodity))
                    {
                        projection.Errors.Add($"No exchange rate available in SX [{sx.Name}] for {c.Mnemonic} -> {firstCommodity.Mnemonic}, value is zero.");
                        continue;
                    }
                    if (!Formula.TryEvaluate(split.DebitFormula, null, out var debit, out var err))
                    {
                        projection.Errors.Add($"Error parsing SX [{sx.Name}] debit formula '{split.DebitFormula}': {err}");
                        continue;
                    }
                    if (!Formula.TryEvaluate(split.CreditFormula, null, out var credit, out err))
                    {
                        projection.Errors.Add($"Error parsing SX [{sx.Name}] credit formula '{split.CreditFormula}': {err}");
                        continue;
                    }
                    var change = ((debit - credit) * new Rational(count)).Reduce();
                    projection.Totals[account.Id] = projection.Totals.TryGetValue(account.Id, out var sum) ? (sum + change).Reduce() : change;
                }
            }
        }
        return projection;
    }
}
