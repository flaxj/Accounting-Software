using System.Globalization;
using AccountingSoftware.Core;

namespace AccountingSoftware.Scheduling;

/// <summary>State of one pending instance of a scheduled transaction.</summary>
public enum SxInstanceState
{
    /// <summary>Skipped: no transaction, but the occurrence is consumed.</summary>
    Ignored,
    /// <summary>Put off: kept on the scheduled transaction until created or ignored later.</summary>
    Postponed,
    /// <summary>Due: a transaction will be created when the model is applied.</summary>
    ToCreate,
    /// <summary>Not yet due; shown as a reminder only.</summary>
    Reminder,
    /// <summary>The transaction has been created.</summary>
    Created,
}

/// <summary>A formula variable of an instance. A null <see cref="Value"/> means "not bound yet".</summary>
public sealed class SxVariable
{
    internal SxVariable(string name, Rational? value, bool editable) { Name = name; Value = value; Editable = editable; }

    /// <summary>Variable name as used in the formulas; exchange-rate variables are named <c>"EUR -&gt; USD"</c>.</summary>
    public string Name { get; }

    /// <summary>The value, or null while unbound.</summary>
    public Rational? Value { get; set; }

    /// <summary>False for the predefined instance counter <c>i</c>.</summary>
    public bool Editable { get; }

    /// <summary>True for an exchange-rate variable (optional: an unbound rate counts as 1).</summary>
    public bool IsExchangeRate => Name.Contains(" -> ", StringComparison.Ordinal);
}

/// <summary>One pending instance of a scheduled transaction.</summary>
public sealed class SxInstance
{
    private readonly Dictionary<string, SxVariable> _variables = new(StringComparer.Ordinal);

    internal SxInstance(SxInstances parent, SxInstanceState state, DateOnly date, SxTemporalState temporalState)
    {
        Parent = parent;
        State = OriginalState = state;
        Date = date;
        TemporalState = temporalState;
    }

    /// <summary>The group (one per scheduled transaction) this instance belongs to.</summary>
    public SxInstances Parent { get; }

    /// <summary>The scheduled transaction.</summary>
    public ScheduledTransaction Sx => Parent.Sx;

    /// <summary>Sequence position <em>before</em> this instance.</summary>
    public SxTemporalState TemporalState { get; }

    /// <summary>State when the model was generated.</summary>
    public SxInstanceState OriginalState { get; }

    /// <summary>Current state; change it with <see cref="SxInstanceModel.ChangeState"/>.</summary>
    public SxInstanceState State { get; internal set; }

    /// <summary>Date of the occurrence (posted date of the created transactions).</summary>
    public DateOnly Date { get; }

    /// <summary>Sequence number of the instance (the value of the variable <c>i</c>).</summary>
    public int SequenceNumber => TemporalState.InstanceNumber;

    /// <summary>True once <see cref="SxInstanceModel.Apply"/> has acted on this instance; it is then frozen.</summary>
    public bool IsApplied { get; internal set; }

    /// <summary>Ids of the transactions created for this instance.</summary>
    public IReadOnlyList<Guid> CreatedTransactionIds { get; internal set; } = Array.Empty<Guid>();

    /// <summary>Variables by name, including the non-editable <c>i</c>.</summary>
    public IReadOnlyDictionary<string, SxVariable> Variables => _variables;

    /// <summary>Editable variables that still need a value (exchange rates are optional and not listed).</summary>
    public IEnumerable<SxVariable> UnboundVariables => _variables.Values.Where(v => v.Editable && v.Value is null && !v.IsExchangeRate);

    internal void AddVariable(SxVariable v) => _variables[v.Name] = v;

    /// <summary>Binds a variable.</summary>
    /// <exception cref="AccountingException">Unknown or non-editable variable.</exception>
    public void SetVariable(string name, Rational? value)
    {
        if (!_variables.TryGetValue(name, out var v)) throw new AccountingException(ErrorCode.NotFound, $"The instance has no variable '{name}'.");
        if (!v.Editable) throw new AccountingException(ErrorCode.InvalidState, $"Variable '{name}' cannot be changed.");
        v.Value = value;
    }

    internal Dictionary<string, Rational> Bindings() =>
        _variables.Values.Where(v => v.Value is not null).ToDictionary(v => v.Name, v => v.Value!.Value, StringComparer.Ordinal);
}

/// <summary>The pending instances of one scheduled transaction.</summary>
public sealed class SxInstances
{
    private readonly List<SxInstance> _instances = new();

    private DateOnly? _expectedLast;
    private int _expectedCount, _expectedRemaining;

    internal SxInstances(ScheduledTransaction sx)
    {
        Sx = sx;
        Snapshot();
    }

    /// <summary>Remembers the position of the scheduled transaction as this model last saw or wrote it.</summary>
    internal void Snapshot()
    {
        _expectedLast = Sx.LastOccurrence;
        _expectedCount = Sx.InstanceCount;
        _expectedRemaining = Sx.RemainingOccurrences;
    }

    /// <summary>
    /// True when the scheduled transaction has been moved on since this group was generated (another instance list
    /// was applied, or its position was edited): the not yet applied instances of this group are then out of date.
    /// </summary>
    public bool IsStale =>
        Sx.LastOccurrence != _expectedLast || Sx.InstanceCount != _expectedCount || Sx.RemainingOccurrences != _expectedRemaining;

    /// <summary>The scheduled transaction.</summary>
    public ScheduledTransaction Sx { get; }

    /// <summary>The first not-yet-processed occurrence, or null when the schedule is finished.</summary>
    public DateOnly? NextInstanceDate { get; internal set; }

    /// <summary>Names of the variables used by the templates (without <c>i</c>).</summary>
    public IReadOnlyList<string> VariableNames { get; internal set; } = Array.Empty<string>();

    /// <summary>Instances in order: postponed, to-create, reminders.</summary>
    public IReadOnlyList<SxInstance> Instances => _instances;

    internal void Add(SxInstance i) => _instances.Add(i);
}

/// <summary>Counts over an instance model (the "since last run" summary).</summary>
public sealed record SxSummary
{
    /// <summary>All instances.</summary>
    public int InstanceCount { get; init; }

    /// <summary>To-create instances that need the user (not auto-create).</summary>
    public int ToCreateCount { get; init; }

    /// <summary>To-create instances of auto-create scheduled transactions with notification.</summary>
    public int AutoCreateCount { get; init; }

    /// <summary>To-create instances of auto-create scheduled transactions without notification.</summary>
    public int AutoCreateNoNotifyCount { get; init; }

    /// <summary>True when the user should review the list: there are instances and not all of them are silent auto-creates.</summary>
    public bool NeedsReview => InstanceCount != 0 && AutoCreateNoNotifyCount != InstanceCount;
}

/// <summary>A problem met while creating the transactions of an instance.</summary>
public sealed record SxCreationError(Guid ScheduledTransactionId, string ScheduledTransactionName, DateOnly Date, string Message);

/// <summary>Outcome of <see cref="SxInstanceModel.Apply"/>.</summary>
public sealed class SxApplyResult
{
    /// <summary>Ids of the transactions that were created.</summary>
    public List<Guid> CreatedTransactionIds { get; } = new();

    /// <summary>Instances that were turned into transactions.</summary>
    public List<SxInstance> CreatedInstances { get; } = new();

    /// <summary>Creation errors; the affected instances stay <see cref="SxInstanceState.ToCreate"/>.</summary>
    public List<SxCreationError> Errors { get; } = new();

    /// <summary>
    /// Instances that were refused because the scheduled transaction was processed elsewhere after this model was
    /// generated (each also has an entry in <see cref="Errors"/>). Generate a fresh model to continue.
    /// </summary>
    public List<SxInstance> StaleInstances { get; } = new();

    /// <summary>True when nothing was done because the book is read-only.</summary>
    public bool SkippedReadOnly { get; internal set; }
}

/// <summary>
/// The pending instances of the scheduled transactions up to a date: what the "since last run" screen shows
/// and edits. Nothing is written to the book until <see cref="Apply"/>.
/// </summary>
public sealed class SxInstanceModel
{
    private readonly Book _book;
    private readonly List<SxInstances> _groups = new();

    internal SxInstanceModel(Book book, DateOnly rangeEnd, bool includeDisabled)
    {
        _book = book;
        RangeEnd = rangeEnd;
        IncludeDisabled = includeDisabled;
    }

    /// <summary>Instances are generated up to this date (plus each scheduled transaction's advance days).</summary>
    public DateOnly RangeEnd { get; }

    /// <summary>True for the "selected scheduled transactions" variant, which also covers disabled ones.</summary>
    public bool IncludeDisabled { get; }

    /// <summary>One group per scheduled transaction.</summary>
    public IReadOnlyList<SxInstances> Groups => _groups;

    /// <summary>All instances of all groups.</summary>
    public IEnumerable<SxInstance> AllInstances => _groups.SelectMany(g => g.Instances);

    internal void Add(SxInstances group) => _groups.Add(group);

    /// <summary>
    /// Changes the state of an instance, keeping reminders after every non-reminder of the same scheduled
    /// transaction: moving an instance out of Reminder turns all earlier reminders into Postponed; moving one
    /// to Reminder turns all later instances into reminders.
    /// </summary>
    /// <exception cref="AccountingException">The instance was already applied, or the target state is <see cref="SxInstanceState.Created"/>.</exception>
    public void ChangeState(SxInstance instance, SxInstanceState newState)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (!_groups.Contains(instance.Parent)) throw new AccountingException(ErrorCode.NotFound, "The instance does not belong to this model.");
        if (instance.IsApplied) throw new AccountingException(ErrorCode.InvalidState, "The instance has already been processed.");
        if (newState == SxInstanceState.Created) throw new AccountingException(ErrorCode.InvalidState, "Instances become Created only by applying the model.");
        if (instance.State == newState) return;
        instance.State = newState;

        var list = instance.Parent.Instances;
        int index = -1;
        for (int i = 0; i < list.Count; i++) if (ReferenceEquals(list[i], instance)) { index = i; break; }
        if (newState != SxInstanceState.Reminder)
        {
            for (int i = 0; i < index; i++)
                if (list[i].State == SxInstanceState.Reminder && !list[i].IsApplied) list[i].State = SxInstanceState.Postponed;
        }
        else
        {
            for (int i = index + 1; i < list.Count; i++)
                if (!list[i].IsApplied) list[i].State = SxInstanceState.Reminder;
        }
    }

    /// <summary>Unbound variables on to-create instances; creation of those instances fails until they are bound.</summary>
    public IReadOnlyList<(SxInstance Instance, SxVariable Variable)> FindUnboundVariables() =>
        AllInstances.Where(i => i.State == SxInstanceState.ToCreate)
            .SelectMany(i => i.UnboundVariables.Select(v => (i, v))).ToList();

    /// <summary>Counts the instances.</summary>
    public SxSummary Summarize()
    {
        int all = 0, manual = 0, auto = 0, silent = 0;
        foreach (var g in _groups)
            foreach (var i in g.Instances)
            {
                all++;
                if (i.State != SxInstanceState.ToCreate) continue;
                if (!g.Sx.AutoCreate) manual++;
                else if (g.Sx.AutoCreateNotify) auto++;
                else silent++;
            }
        return new SxSummary { InstanceCount = all, ToCreateCount = manual, AutoCreateCount = auto, AutoCreateNoNotifyCount = silent };
    }

    /// <summary>
    /// Carries out the decisions: creates transactions for to-create instances, records postponed ones on the
    /// scheduled transaction, consumes ignored ones and advances each scheduled transaction's position.
    /// With <paramref name="autoCreateOnly"/> only auto-create scheduled transactions are processed.
    /// Does nothing on a read-only book. Safe to call again: instances already applied are skipped.
    /// Instances that are out of date are refused and reported in <see cref="SxApplyResult.StaleInstances"/> and
    /// <see cref="SxApplyResult.Errors"/>, never processed a second time: that is the case when the scheduled
    /// transaction's position changed after this model was generated (another model was applied in between, see
    /// <see cref="SxInstances.IsStale"/>), or when a postponed instance is no longer recorded on it.
    /// </summary>
    public SxApplyResult Apply(bool autoCreateOnly = false)
    {
        var result = new SxApplyResult();
        if (_book.IsReadOnly) { result.SkippedReadOnly = true; return result; }
        var collection = _book.Collection<ScheduledTransaction>();

        foreach (var group in _groups)
        {
            if (group.Instances.Count == 0) continue;
            var sx = group.Sx;
            if (!ReferenceEquals(collection.Find(sx.Id), sx)) continue;       // deleted since the model was generated
            bool stale = group.IsStale;
            DateOnly? last = sx.LastOccurrence;
            int count = sx.InstanceCount;
            int remaining = sx.RemainingOccurrences;
            bool changed = false;

            void AdvanceState(SxInstance inst)
            {
                if (last is null || inst.Date > last) last = inst.Date;
                count = Math.Max(count, inst.SequenceNumber + 1);
                if (remaining > 0) remaining--;
                changed = true;
            }

            foreach (var inst in group.Instances)
            {
                if (autoCreateOnly && !sx.AutoCreate)
                {
                    if (inst.State != SxInstanceState.ToCreate) break;
                    continue;
                }
                if (inst.IsApplied) continue;

                // a postponed instance already consumed its occurrence when it was postponed
                bool wasPostponed = inst.OriginalState == SxInstanceState.Postponed;

                bool acts = inst.State is SxInstanceState.Ignored or SxInstanceState.ToCreate
                    || (inst.State == SxInstanceState.Postponed && !wasPostponed);
                if (acts && (wasPostponed ? !sx.Deferred.Any(d => d.LastDate == inst.TemporalState.LastDate) : stale))
                {
                    result.StaleInstances.Add(inst);
                    result.Errors.Add(new SxCreationError(sx.Id, sx.Name, inst.Date,
                        $"The occurrence of scheduled transaction [{sx.Name}] was already processed elsewhere; refresh the list."));
                    continue;
                }

                switch (inst.State)
                {
                    case SxInstanceState.Ignored:
                        if (wasPostponed) { if (sx.RemoveDeferred(inst.TemporalState)) changed = true; }
                        else AdvanceState(inst);
                        inst.IsApplied = true;
                        break;
                    case SxInstanceState.Postponed:
                        if (!wasPostponed)
                        {
                            sx.AddDeferred(inst.TemporalState);
                            AdvanceState(inst);
                            inst.IsApplied = true;
                        }
                        break;
                    case SxInstanceState.ToCreate:
                        var errors = new List<string>();
                        var ids = SxTransactionFactory.Create(_book, inst, errors);
                        if (errors.Count == 0)
                        {
                            if (wasPostponed) { if (sx.RemoveDeferred(inst.TemporalState)) changed = true; }
                            else AdvanceState(inst);
                            inst.State = SxInstanceState.Created;
                            inst.IsApplied = true;
                            inst.CreatedTransactionIds = ids;
                            result.CreatedTransactionIds.AddRange(ids);
                            result.CreatedInstances.Add(inst);
                        }
                        else
                        {
                            foreach (var e in errors) result.Errors.Add(new SxCreationError(sx.Id, sx.Name, inst.Date, e));
                        }
                        break;
                    case SxInstanceState.Created:
                    case SxInstanceState.Reminder:
                        break;
                }
            }

            if (changed)
            {
                sx.LastOccurrence = last;
                sx.InstanceCount = count;
                if (sx.TotalOccurrences > 0) sx.RemainingOccurrences = Math.Min(remaining, sx.TotalOccurrences);
                collection.Update(sx);
                if (!stale) group.Snapshot();
            }
        }
        return result;
    }
}

/// <summary>Turns the templates of an instance into real transactions.</summary>
internal static class SxTransactionFactory
{
    internal static string RateVariableName(Commodity split, Commodity transaction) => $"{split.Mnemonic} -> {transaction.Mnemonic}";

    private sealed record PlannedSplit(Account Account, Rational Value, Rational Amount, string Memo, string Action);

    private sealed record PlannedTransaction(TemplateTransaction Template, Commodity Currency, List<PlannedSplit> Splits);

    /// <summary>
    /// The currency a template's transaction will use: a real currency found among the non-marker splits wins over a
    /// template currency that is missing from the splits or is not a currency; otherwise the template currency when a
    /// split uses it; otherwise the first split commodity.
    /// </summary>
    internal static Commodity? ResolveCurrency(Book book, TemplateTransaction template, List<string>? errors, string sxName)
    {
        Commodity? templateCurrency = string.IsNullOrEmpty(template.Currency) ? book.DefaultCurrency : book.Commodities.LookupUnique(template.Currency!);
        Commodity? first = null, firstCurrency = null;
        bool templateFound = false;
        foreach (var s in template.Splits)
        {
            if (s.IsMarker) continue;
            var account = book.FindAccount(s.AccountId);
            if (account is null)
            {
                errors?.Add($"Unknown account for guid [{s.AccountId}], cancelling SX [{sxName}] creation.");
                return null;
            }
            var c = account.Commodity;
            if (c is null) continue;
            first ??= c;
            if (c.IsCurrency) firstCurrency ??= c;
            if (templateCurrency is not null && c.Equiv(templateCurrency)) templateFound = true;
        }
        if (firstCurrency is not null && (!templateFound || templateCurrency is null || !templateCurrency.IsCurrency)) return firstCurrency;
        if (!templateFound) return first ?? templateCurrency ?? book.DefaultCurrency;
        return templateCurrency;
    }

    internal static IReadOnlyList<Guid> Create(Book book, SxInstance instance, List<string> errors)
    {
        var sx = instance.Sx;
        foreach (var v in instance.UnboundVariables)
            errors.Add($"Variable '{v.Name}' of scheduled transaction [{sx.Name}] has no value.");
        if (errors.Count > 0) return Array.Empty<Guid>();

        var bindings = instance.Bindings();
        var planned = new List<PlannedTransaction>();

        // evaluate everything first so a failing instance leaves no partial transactions behind
        foreach (var template in sx.Templates)
        {
            var currency = ResolveCurrency(book, template, errors, sx.Name);
            if (currency is null) return Array.Empty<Guid>();
            var splits = new List<PlannedSplit>();
            foreach (var ts in template.Splits)
            {
                var account = book.FindAccount(ts.AccountId);
                if (account is null)
                {
                    errors.Add($"Unknown account for guid [{ts.AccountId}], cancelling SX [{sx.Name}] creation.");
                    return Array.Empty<Guid>();
                }
                if (!Formula.TryEvaluate(ts.DebitFormula, bindings, out var debit, out var err))
                    errors.Add($"Error parsing SX [{sx.Name}] debit formula '{ts.DebitFormula}': {err}");
                if (!Formula.TryEvaluate(ts.CreditFormula, bindings, out var credit, out err))
                    errors.Add($"Error parsing SX [{sx.Name}] credit formula '{ts.CreditFormula}': {err}");
                var value = currency.Round((debit - credit).Reduce());
                var amount = value;
                var commodity = account.Commodity;
                if (commodity is not null && !commodity.Equiv(currency))
                {
                    var rate = bindings.TryGetValue(RateVariableName(commodity, currency), out var r) ? r : Rational.One;
                    if (rate.IsZero)
                    {
                        errors.Add($"The exchange rate '{RateVariableName(commodity, currency)}' of SX [{sx.Name}] must not be zero.");
                        continue;
                    }
                    amount = commodity.IsCurrency
                        ? (value * rate).ConvertTo(1000, RoundingMode.HalfUp)
                        : (value / rate).ConvertTo(commodity.Fraction, RoundingMode.HalfUp);
                }
                splits.Add(new PlannedSplit(account, value, amount, ts.Memo, ts.Action));
            }
            planned.Add(new PlannedTransaction(template, currency, splits));
        }
        if (errors.Count > 0) return Array.Empty<Guid>();

        var created = new List<Transaction>();
        try
        {
            foreach (var p in planned)
            {
                if (p.Splits.Count == 0) continue;
                var txn = book.NewTransaction(p.Currency, instance.Date, p.Template.Description);
                try
                {
                    txn.Num = p.Template.Num;
                    if (!string.IsNullOrEmpty(p.Template.Notes)) txn.Notes = p.Template.Notes;
                    foreach (var s in p.Splits) txn.AddSplit(s.Account, s.Amount, s.Value, s.Memo, s.Action);
                    txn.Commit();
                }
                catch
                {
                    if (txn.IsEditing) txn.Rollback();
                    throw;
                }
                if (txn.IsDeleted) continue;           // every split was zero: the kernel discards an empty transaction
                txn.Slots.Set(WellKnownSlots.ScheduledTransactionId, sx.Id);
                txn.Slots.Set(SchedulingModule.InstanceDateSlot, instance.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                created.Add(txn);
            }
        }
        catch (AccountingException ex)
        {
            errors.Add($"SX [{sx.Name}] on {instance.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}: {ex.Message}");
            foreach (var t in created)
            {
                try { t.Delete(); } catch (AccountingException) { /* leave it; the error above is reported */ }
            }
            return Array.Empty<Guid>();
        }
        return created.Select(t => t.Id).ToList();
    }
}
