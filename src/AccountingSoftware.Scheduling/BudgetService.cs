using AccountingSoftware.Core;

namespace AccountingSoftware.Scheduling;

/// <summary>What "apply to all periods" does with the entered amount.</summary>
public enum BudgetBulkAction
{
    /// <summary>Set every period to the amount.</summary>
    Replace,
    /// <summary>Add the amount to every period.</summary>
    Add,
    /// <summary>Multiply every set period by the amount.</summary>
    Multiply,
    /// <summary>Clear every period.</summary>
    Unset,
}

/// <summary>How a report picks a budget period.</summary>
public enum BudgetPeriodSelector
{
    /// <summary>The first period.</summary>
    First,
    /// <summary>The period before the current one.</summary>
    Previous,
    /// <summary>The period containing today (first when today is before the budget, last when after).</summary>
    Current,
    /// <summary>The period after the current one.</summary>
    Next,
    /// <summary>The last period.</summary>
    Last,
    /// <summary>An explicit, one-based period number.</summary>
    Manual,
}

/// <summary>
/// Totals rows of the budget screen in the book's default currency, already negated for display: income is
/// positive, expenses and transfers into asset accounts are negative, and <see cref="Remaining"/> is what is left
/// to budget (income minus expenses minus transfers).
/// </summary>
public sealed record BudgetTotals(Rational Income, Rational Expenses, Rational Transfer, Rational Remaining);

/// <summary>Options of <see cref="BudgetService.BuildReport"/>.</summary>
public sealed record BudgetReportOptions
{
    /// <summary>Accounts to list, in order; null = every account of the book in tree order.</summary>
    public IReadOnlyList<Account>? Accounts { get; init; }

    /// <summary>First period (zero-based, inclusive); default 0.</summary>
    public int FromPeriod { get; init; }

    /// <summary>Last period (zero-based, inclusive); null = the last period of the budget.</summary>
    public int? ToPeriod { get; init; }

    /// <summary>Each column covers all periods from the start of the budget up to its own.</summary>
    public bool Accumulate { get; init; }

    /// <summary>Apply the book's sign-reversal policy so credit-normal accounts show positive figures (default true).</summary>
    public bool DisplaySign { get; init; } = true;

    /// <summary>Leave out accounts whose budget and actual figures are all zero.</summary>
    public bool OmitZeroRows { get; init; }
}

/// <summary>Budget, actual and difference (budget minus actual) of one account in one column.</summary>
public sealed record BudgetReportCell(Rational Budget, Rational Actual, Rational Difference, string? Note, bool IsExplicit);

/// <summary>A column of the budget report.</summary>
public sealed record BudgetReportPeriod(int Period, DateOnly Start, DateOnly End);

/// <summary>One account row of the budget report.</summary>
public sealed record BudgetReportRow(Account Account, IReadOnlyList<BudgetReportCell> Cells, BudgetReportCell Total);

/// <summary>Budget versus actual figures per account and period.</summary>
public sealed record BudgetReport(Budget Budget, IReadOnlyList<BudgetReportPeriod> Periods, IReadOnlyList<BudgetReportRow> Rows);

/// <summary>
/// Budgets of a book: maintenance, cell editing, roll-up of sub-accounts, actual figures, bulk operations,
/// estimating from history and budget-versus-actual figures. Cheap to construct; holds no state besides the book.
/// </summary>
public sealed class BudgetService
{
    private readonly Book _book;

    /// <summary>Creates the service for a book.</summary>
    public BudgetService(Book book)
    {
        _book = book ?? throw new ArgumentNullException(nameof(book));
        SchedulingModule.Register();
    }

    private EntityCollection<Budget> Collection => _book.Collection<Budget>();

    /// <summary>All budgets in creation order.</summary>
    public IReadOnlyList<Budget> All => Collection.ToList();

    /// <summary>Finds a budget by id.</summary>
    public Budget? Find(Guid id) => Collection.Find(id);

    /// <summary>
    /// Creates and adds a budget. Defaults: name "Unnamed Budget", 12 monthly periods starting on the first day of
    /// the current month.
    /// </summary>
    public Budget Create(string? name = null, Recurrence? recurrence = null, int numPeriods = 12, string description = "")
    {
        var today = _book.Clock.Today();
        var budget = new Budget
        {
            Description = description ?? "",
            NumPeriods = numPeriods,
            Recurrence = recurrence ?? Recurrence.Create(1, PeriodType.Month, new DateOnly(today.Year, today.Month, 1)),
        };
        if (!string.IsNullOrEmpty(name)) budget.Name = name;
        return Collection.Add(budget);
    }

    /// <summary>Adds a budget built elsewhere (for example a <see cref="Budget.Clone"/>).</summary>
    public Budget Add(Budget budget) => Collection.Add(budget ?? throw new ArgumentNullException(nameof(budget)));

    /// <summary>Declares that a budget was edited directly: stamps the modification and marks the book dirty.</summary>
    public void Update(Budget budget) => Collection.Update(budget ?? throw new ArgumentNullException(nameof(budget)));

    /// <summary>Deletes a budget; when it was the default budget the default is cleared.</summary>
    public bool Delete(Budget budget)
    {
        ArgumentNullException.ThrowIfNull(budget);
        _book.EnsureWritable();
        if (!Collection.Remove(budget.Id)) return false;
        if (_book.Slots.TryGet<Guid>(SchedulingModule.DefaultBudgetSlot, out var id) && id == budget.Id)
            _book.Slots.Remove(SchedulingModule.DefaultBudgetSlot);
        return true;
    }

    /// <summary>Adds a copy of a budget (amounts but not notes). The copy is named "Copy of ..." unless a name is given.</summary>
    public Budget Clone(Budget budget, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(budget);
        var copy = budget.Clone();
        copy.Name = string.IsNullOrEmpty(name) ? "Copy of " + budget.Name : name;
        return Collection.Add(copy);
    }

    /// <summary>The book's default budget if it exists, otherwise any budget, otherwise null.</summary>
    public Budget? GetDefault()
    {
        if (_book.Slots.TryGet<Guid>(SchedulingModule.DefaultBudgetSlot, out var id) && Collection.Find(id) is { } b) return b;
        return Collection.FirstOrDefault();
    }

    /// <summary>Makes a budget the book's default (null clears the choice).</summary>
    public void SetDefault(Budget? budget)
    {
        _book.EnsureWritable();
        if (budget is null) _book.Slots.Remove(SchedulingModule.DefaultBudgetSlot);
        else _book.Slots.Set(SchedulingModule.DefaultBudgetSlot, budget.Id);
    }

    // ---- cells ----------------------------------------------------------------------------------------

    /// <summary>Sets (null: unsets) the amount of an account in a period, natural sign, in the account's commodity.</summary>
    public void SetValue(Budget budget, Account account, int period, Rational? value)
    {
        Check(budget, account);
        _book.EnsureWritable();
        budget.SetValue(account.Id, period, value);
        Collection.Update(budget);
    }

    /// <summary>
    /// Sets the amount as the user typed it on the budget screen: for accounts shown sign-reversed (per
    /// <see cref="Book.SignReversal"/>) the entry is negated before storing. Null (empty input) unsets the cell.
    /// </summary>
    public void SetDisplayValue(Budget budget, Account account, int period, Rational? displayValue) =>
        SetValue(budget, account, period, displayValue is { } v ? account.ToDisplaySign(v) : null);

    /// <summary>Sets or clears the note of an account in a period.</summary>
    public void SetNote(Budget budget, Account account, int period, string? note)
    {
        Check(budget, account);
        _book.EnsureWritable();
        budget.SetNote(account.Id, period, note);
        Collection.Update(budget);
    }

    private static void Check(Budget budget, Account account)
    {
        ArgumentNullException.ThrowIfNull(budget);
        ArgumentNullException.ThrowIfNull(account);
    }

    /// <summary>
    /// The budgeted amount of an account in a period with sub-accounts rolled up: an explicitly set amount is used
    /// as it is (it already includes the sub-accounts, even when it is zero); otherwise the sum of the children's
    /// rolled-up amounts, each converted to the account's commodity at the price nearest to the period start (a
    /// child without a price contributes nothing); a leaf without an amount gives zero.
    /// </summary>
    public Rational GetRolledUpValue(Budget budget, Account account, int period)
    {
        Check(budget, account);
        if (budget.GetValueOrNull(account.Id, period) is { } own) return own;
        if (account.Children.Count == 0) return Rational.Zero;
        var sum = Rational.Zero;
        foreach (var child in account.Children)
            sum += Convert(GetRolledUpValue(budget, child, period), child.Commodity, account.Commodity, budget.GetPeriodStart(period));
        return sum.Reduce();
    }

    private Rational Convert(Rational value, Commodity? from, Commodity? to, DateOnly date)
    {
        if (value.IsZero || from is null || to is null || from.Equiv(to)) return value;
        return _book.Prices.TryConvert(value, from, to, out var converted, PriceLookup.NearestInTime, _book.Clock.StartOfDay(date))
            ? converted.ConvertTo(to.Fraction, RoundingMode.HalfUp)
            : Rational.Zero;
    }

    /// <summary>Rolled-up amount with the display sign of the account applied (see <see cref="Account.ToDisplaySign"/>).</summary>
    public Rational GetDisplayValue(Budget budget, Account account, int period) =>
        account.ToDisplaySign(GetRolledUpValue(budget, account, period));

    /// <summary>Row total: the rolled-up amounts of an account summed over all periods.</summary>
    public Rational GetAccountTotal(Budget budget, Account account)
    {
        Check(budget, account);
        var sum = Rational.Zero;
        for (int p = 0; p < budget.NumPeriods; p++) sum += GetRolledUpValue(budget, account, p);
        return sum.Reduce();
    }

    /// <summary>
    /// The actual figure of an account in a period: the change of its balance from the first to the last day of the
    /// period, including all sub-accounts (converted to the account's commodity) and excluding closing entries.
    /// Natural sign.
    /// </summary>
    public Rational GetActual(Budget budget, Account account, int period)
    {
        Check(budget, account);
        var (start, end) = budget.GetPeriodBounds(period);
        return Actual(account, start, end);
    }

    private static Rational Actual(Account account, DateOnly start, DateOnly end) =>
        account.GetBalance(new BalanceQuery
        {
            Kind = BalanceKind.NoClosing,
            From = start,
            AsOf = end,
            IncludeDescendants = true,
            ReportCurrency = account.Commodity,
        });

    /// <summary>
    /// Totals of the budget screen for one period, or over all periods when <paramref name="period"/> is null, in
    /// the book's default currency (amounts converted at the price nearest to each period start).
    /// </summary>
    public BudgetTotals GetTotals(Budget budget, int? period = null)
    {
        ArgumentNullException.ThrowIfNull(budget);
        var currency = _book.DefaultCurrency;
        Rational income = Rational.Zero, expenses = Rational.Zero, transfer = Rational.Zero, all = Rational.Zero;
        int from = period ?? 0, to = period ?? budget.NumPeriods - 1;
        foreach (var account in _book.Root.Children)
        {
            var value = Rational.Zero;
            for (int p = from; p <= to; p++)
                value += Convert(GetRolledUpValue(budget, account, p), account.Commodity, currency, budget.GetPeriodStart(p));
            all += value;
            switch (AccountTypeRules.Fundamental(account.Type))
            {
                case AccountType.Income: income += value; break;
                case AccountType.Expense: expenses += value; break;
                case AccountType.Asset or AccountType.Liability or AccountType.Equity: transfer += value; break;
            }
        }
        return new BudgetTotals(income.Negate().Reduce(), expenses.Negate().Reduce(), transfer.Negate().Reduce(), all.Negate().Reduce());
    }

    // ---- bulk operations ------------------------------------------------------------------------------

    private static Rational RoundSignificant(Rational value, int figures) =>
        value.IsZero ? Rational.Zero : value.RoundToSignificantFigures(Math.Max(figures, 1), RoundingMode.HalfUp);

    /// <summary>
    /// Fills the budget of the given accounts from history. The history periods have the budget's period type and
    /// multiplier but start on <paramref name="historyStart"/>. Per-period mode copies the actual of history period
    /// i into budget period i; average mode puts the actual over the whole history divided by the number of periods
    /// into every period. Values are rounded half-up to <paramref name="significantFigures"/> (digits before the
    /// decimal point are never rounded away).
    /// </summary>
    /// <exception cref="AccountingException">No account was given.</exception>
    public void EstimateFromHistory(Budget budget, IEnumerable<Account> accounts, DateOnly historyStart, bool average = false, int significantFigures = 1)
    {
        ArgumentNullException.ThrowIfNull(budget);
        var list = (accounts ?? throw new ArgumentNullException(nameof(accounts))).ToList();
        if (list.Count == 0) throw new AccountingException(ErrorCode.InvalidArgument, "You must select at least one account to estimate.");
        _book.EnsureWritable();

        var history = Recurrence.Create(budget.Recurrence.Multiplier, budget.Recurrence.Period, historyStart, budget.Recurrence.Weekend);
        int n = budget.NumPeriods;
        var starts = new DateOnly[n + 1];
        starts[0] = history.Start;
        for (int i = 1; i <= n; i++) starts[i] = history.NextInstance(starts[i - 1])!.Value;

        foreach (var account in list)
        {
            if (average)
            {
                var total = Actual(account, starts[0], starts[n].AddDays(-1));
                var value = RoundSignificant(total / new Rational(n), significantFigures);
                for (int i = 0; i < n; i++) budget.SetValue(account.Id, i, value);
            }
            else
            {
                for (int i = 0; i < n; i++)
                    budget.SetValue(account.Id, i, RoundSignificant(Actual(account, starts[i], starts[i + 1].AddDays(-1)), significantFigures));
            }
        }
        Collection.Update(budget);
    }

    /// <summary>
    /// Applies one amount to every period of the given accounts. <paramref name="value"/> is as typed by the user:
    /// for Replace and Add it is negated for accounts shown sign-reversed; for Multiply it is a plain factor (unset
    /// periods stay unset). Replace without a value, and Unset, clear every period. Results are rounded half-up to
    /// <paramref name="significantFigures"/>.
    /// </summary>
    public void ApplyToAllPeriods(Budget budget, IEnumerable<Account> accounts, BudgetBulkAction action, Rational? value, int significantFigures = 1)
    {
        ArgumentNullException.ThrowIfNull(budget);
        var list = (accounts ?? throw new ArgumentNullException(nameof(accounts))).ToList();
        if (list.Count == 0) throw new AccountingException(ErrorCode.InvalidArgument, "You must select at least one account.");
        if (action == BudgetBulkAction.Replace && value is null) action = BudgetBulkAction.Unset;
        if (action != BudgetBulkAction.Unset && value is null)
            throw new AccountingException(ErrorCode.InvalidArgument, "An amount is required.");
        _book.EnsureWritable();

        foreach (var account in list)
            for (int p = 0; p < budget.NumPeriods; p++)
                switch (action)
                {
                    case BudgetBulkAction.Unset:
                        budget.SetValue(account.Id, p, null);
                        break;
                    case BudgetBulkAction.Replace:
                        budget.SetValue(account.Id, p, RoundSignificant(account.ToDisplaySign(value!.Value), significantFigures));
                        break;
                    case BudgetBulkAction.Add:
                        budget.SetValue(account.Id, p, RoundSignificant(budget.GetValue(account.Id, p) + account.ToDisplaySign(value!.Value), significantFigures));
                        break;
                    case BudgetBulkAction.Multiply:
                        if (budget.GetValueOrNull(account.Id, p) is { } current)
                            budget.SetValue(account.Id, p, RoundSignificant(current * value!.Value, significantFigures));
                        break;
                }
        Collection.Update(budget);
    }

    // ---- reporting ------------------------------------------------------------------------------------

    /// <summary>
    /// Resolves a period selector to a zero-based period. "Current" is the period containing
    /// <paramref name="today"/> (default: the book clock); before the budget it is the first period, after it the
    /// last. Previous/next are clamped to the budget; a manual number is one-based and clamped.
    /// </summary>
    public int ResolvePeriod(Budget budget, BudgetPeriodSelector selector, int manualPeriod = 1, DateOnly? today = null)
    {
        ArgumentNullException.ThrowIfNull(budget);
        int last = budget.NumPeriods - 1;
        var date = today ?? _book.Clock.Today();
        int current = budget.FindPeriod(date) ?? (date < budget.GetPeriodStart(0) ? 0 : last);
        int result = selector switch
        {
            BudgetPeriodSelector.First => 0,
            BudgetPeriodSelector.Previous => current - 1,
            BudgetPeriodSelector.Current => current,
            BudgetPeriodSelector.Next => current + 1,
            BudgetPeriodSelector.Last => last,
            _ => manualPeriod - 1,
        };
        return Math.Clamp(result, 0, last);
    }

    /// <summary>
    /// Budget versus actual per account and period: the rolled-up budget, the actual and the difference
    /// (budget minus actual), plus a total over the listed periods. Figures carry the display sign unless
    /// <see cref="BudgetReportOptions.DisplaySign"/> is off.
    /// </summary>
    public BudgetReport BuildReport(Budget budget, BudgetReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(budget);
        options ??= new BudgetReportOptions();
        int from = Math.Clamp(options.FromPeriod, 0, budget.NumPeriods - 1);
        int to = Math.Clamp(options.ToPeriod ?? budget.NumPeriods - 1, from, budget.NumPeriods - 1);

        var periods = new List<BudgetReportPeriod>();
        for (int p = from; p <= to; p++)
            periods.Add(new BudgetReportPeriod(p, options.Accumulate ? budget.GetPeriodStart(0) : budget.GetPeriodStart(p), budget.GetPeriodEnd(p)));

        var rows = new List<BudgetReportRow>();
        foreach (var account in options.Accounts ?? _book.Accounts.ToList())
        {
            Rational Sign(Rational v) => options.DisplaySign ? account.ToDisplaySign(v) : v;
            var cells = new List<BudgetReportCell>();
            Rational runBudget = Rational.Zero, runActual = Rational.Zero;
            if (options.Accumulate)
                for (int p = 0; p < from; p++) { runBudget += GetRolledUpValue(budget, account, p); runActual += GetActual(budget, account, p); }
            Rational totalBudget = Rational.Zero, totalActual = Rational.Zero;
            for (int p = from; p <= to; p++)
            {
                var b = GetRolledUpValue(budget, account, p);
                var a = GetActual(budget, account, p);
                totalBudget += b; totalActual += a;
                if (options.Accumulate) { runBudget += b; runActual += a; b = runBudget; a = runActual; }
                cells.Add(new BudgetReportCell(Sign(b).Reduce(), Sign(a).Reduce(), Sign(b - a).Reduce(), budget.GetNote(account.Id, p), budget.IsValueSet(account.Id, p)));
            }
            if (options.Accumulate) { totalBudget = runBudget; totalActual = runActual; }
            if (options.OmitZeroRows && cells.All(c => c.Budget.IsZero && c.Actual.IsZero)) continue;
            var total = new BudgetReportCell(Sign(totalBudget).Reduce(), Sign(totalActual).Reduce(), Sign(totalBudget - totalActual).Reduce(), null, false);
            rows.Add(new BudgetReportRow(account, cells, total));
        }
        return new BudgetReport(budget, periods, rows);
    }
}
