using AccountingSoftware.Core;

namespace AccountingSoftware.Scheduling.Tests;

public class BudgetTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    private static Recurrence MonthlyFrom(int y, int m) => Recurrence.Create(1, PeriodType.Month, D(y, m, 1));

    private static void PostHistory(TestBook t)
    {
        t.Book.Post(D(2024, 1, 1), "Rent", (t.Rent, 900), (t.Bank, -900));
        t.Book.Post(D(2024, 1, 5), "Food", (t.Food, Rational.Parse("45")), (t.Bank, Rational.Parse("-45")));
        t.Book.Post(D(2024, 1, 20), "Food", (t.Food, Rational.Parse("78.45")), (t.Bank, Rational.Parse("-78.45")));
        t.Book.Post(D(2024, 2, 10), "Food", (t.Food, 80), (t.Bank, -80));
        t.Book.Post(D(2024, 1, 15), "Pay", (t.Bank, 4000), (t.Salary, -4000));

        // a closing entry must not count as actual spending
        var equity = t.Book.CreateAccount("Equity", AccountType.Equity);
        var closing = t.Book.NewTransaction(t.Book.DefaultCurrency, D(2024, 1, 31), "Close");
        closing.IsClosing = true;
        closing.AddSplit(t.Food, Rational.Parse("-123.45"));
        closing.AddSplit(equity, Rational.Parse("123.45"));
        closing.Commit();
    }

    [Fact]
    public void New_budget_has_the_documented_defaults()
    {
        var t = new TestBook();
        var b = t.Budgets.Create();
        Assert.Equal("Unnamed Budget", b.Name);
        Assert.Equal("", b.Description);
        Assert.Equal(12, b.NumPeriods);
        Assert.Equal(Recurrence.Create(1, PeriodType.Month, D(2024, 3, 1)), b.Recurrence);
        Assert.Equal("alice", b.EnteredBy);
        Assert.Same(b, t.Budgets.Find(b.Id));
        Assert.Same(b, t.Budgets.All.Single());
    }

    [Fact]
    public void Period_bounds_follow_the_recurrence()
    {
        var t = new TestBook();
        var b = t.Budgets.Create("B", MonthlyFrom(2024, 3));
        Assert.Equal((D(2024, 3, 1), D(2024, 3, 31)), b.GetPeriodBounds(0));
        Assert.Equal((D(2025, 2, 1), D(2025, 2, 28)), b.GetPeriodBounds(11));
        Assert.Equal(1, b.FindPeriod(D(2024, 4, 10)));
        Assert.Equal(11, b.FindPeriod(D(2025, 2, 28)));
        Assert.Null(b.FindPeriod(D(2024, 2, 29)));
        Assert.Null(b.FindPeriod(D(2025, 3, 1)));
        Assert.Throws<AccountingException>(() => b.GetPeriodStart(12));

        b.Recurrence = Recurrence.Create(3, PeriodType.Month, D(2024, 1, 1));
        b.NumPeriods = 4;
        Assert.Equal((D(2024, 10, 1), D(2024, 12, 31)), b.GetPeriodBounds(3));
        Assert.Throws<AccountingException>(() => b.Recurrence = Recurrence.Create(1, PeriodType.Once, D(2024, 1, 1)));
        Assert.Throws<AccountingException>(() => b.NumPeriods = 0);
        Assert.Throws<AccountingException>(() => b.NumPeriods = 1000);
    }

    [Fact]
    public void Values_are_set_or_unset_and_notes_are_independent()
    {
        var t = new TestBook();
        var b = t.Budgets.Create();
        Assert.False(b.IsValueSet(t.Food.Id, 0));
        Assert.Equal(Rational.Zero, b.GetValue(t.Food.Id, 0));
        Assert.Null(b.GetValueOrNull(t.Food.Id, 0));

        t.Budgets.SetValue(b, t.Food, 0, 0);
        Assert.True(b.IsValueSet(t.Food.Id, 0));
        t.Budgets.SetValue(b, t.Food, 1, Rational.Parse("250.50"));
        t.Budgets.SetNote(b, t.Food, 1, "holiday");
        t.Budgets.SetNote(b, t.Rent, 3, "note without amount");
        Assert.Equal(Rational.Parse("250.50"), b.GetValue(t.Food.Id, 1));
        Assert.Equal("holiday", b.GetNote(t.Food.Id, 1));
        Assert.False(b.IsValueSet(t.Rent.Id, 3));
        Assert.Equal("note without amount", b.GetNote(t.Rent.Id, 3));

        t.Budgets.SetValue(b, t.Food, 1, null);
        Assert.False(b.IsValueSet(t.Food.Id, 1));
        Assert.Equal("holiday", b.GetNote(t.Food.Id, 1));
        t.Budgets.SetNote(b, t.Food, 1, null);
        Assert.Null(b.GetNote(t.Food.Id, 1));

        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => t.Budgets.SetValue(b, t.Food, 12, 1)).Code);
        Assert.Throws<AccountingException>(() => t.Budgets.SetNote(b, t.Food, -1, "x"));
        Assert.Equal(new[] { t.Food.Id, t.Rent.Id }.OrderBy(g => g), b.AccountIds.OrderBy(g => g));
    }

    [Fact]
    public void Shrinking_the_number_of_periods_drops_the_tail()
    {
        var t = new TestBook();
        var b = t.Budgets.Create();
        b.SetValue(t.Food.Id, 2, 10);
        b.SetValue(t.Food.Id, 9, 20);
        b.SetNote(t.Food.Id, 10, "gone");
        b.NumPeriods = 6;
        Assert.True(b.IsValueSet(t.Food.Id, 2));
        b.NumPeriods = 12;
        Assert.False(b.IsValueSet(t.Food.Id, 9));
        Assert.Null(b.GetNote(t.Food.Id, 10));
        Assert.Single(b.Entries);
    }

    [Fact]
    public void Parent_without_a_value_rolls_up_its_children()
    {
        var t = new TestBook();
        var b = t.Budgets.Create();
        var groceries = t.Book.CreateAccount("Groceries", AccountType.Expense, parent: t.Food);
        t.Budgets.SetValue(b, groceries, 0, 100);
        t.Budgets.SetValue(b, t.Rent, 0, 900);

        Assert.Equal(new Rational(100), t.Budgets.GetRolledUpValue(b, t.Food, 0));
        Assert.Equal(new Rational(1000), t.Budgets.GetRolledUpValue(b, t.Expenses, 0));
        Assert.Equal(Rational.Zero, t.Budgets.GetRolledUpValue(b, t.Expenses, 1));
        Assert.Equal(Rational.Zero, t.Budgets.GetRolledUpValue(b, t.Bank, 0));

        // an explicit parent value is inclusive of the children, also when it is zero
        t.Budgets.SetValue(b, t.Food, 0, 300);
        Assert.Equal(new Rational(1200), t.Budgets.GetRolledUpValue(b, t.Expenses, 0));
        t.Budgets.SetValue(b, t.Expenses, 0, 0);
        Assert.Equal(Rational.Zero, t.Budgets.GetRolledUpValue(b, t.Expenses, 0));
        t.Budgets.SetValue(b, t.Expenses, 0, null);
        Assert.Equal(new Rational(1200), t.Budgets.GetRolledUpValue(b, t.Expenses, 0));
        Assert.Equal(new Rational(1200), t.Budgets.GetAccountTotal(b, t.Expenses));
    }

    [Fact]
    public void Roll_up_converts_children_in_other_currencies()
    {
        var t = new TestBook();
        var b = t.Budgets.Create("B", MonthlyFrom(2024, 1));
        var eur = t.Book.Commodities.Currency("EUR");
        var travel = t.Book.CreateAccount("Travel", AccountType.Expense, eur, t.Expenses);
        t.Budgets.SetValue(b, travel, 0, 100);
        t.Budgets.SetValue(b, t.Rent, 0, 900);

        Assert.Equal(new Rational(900), t.Budgets.GetRolledUpValue(b, t.Expenses, 0));       // no price: the child is left out
        t.Book.Prices.Add(eur, t.Book.DefaultCurrency, D(2024, 1, 1), 2);
        Assert.Equal(new Rational(1100), t.Budgets.GetRolledUpValue(b, t.Expenses, 0));
        Assert.Equal(new Rational(100), t.Budgets.GetRolledUpValue(b, travel, 0));
    }

    [Fact]
    public void Actual_includes_descendants_and_excludes_closing_entries()
    {
        var t = new TestBook();
        PostHistory(t);
        var b = t.Budgets.Create("B", MonthlyFrom(2024, 1));
        Assert.Equal(Rational.Parse("123.45"), t.Budgets.GetActual(b, t.Food, 0));
        Assert.Equal(new Rational(80), t.Budgets.GetActual(b, t.Food, 1));
        Assert.Equal(Rational.Zero, t.Budgets.GetActual(b, t.Food, 2));
        Assert.Equal(Rational.Parse("1023.45"), t.Budgets.GetActual(b, t.Expenses, 0));
        Assert.Equal(new Rational(-4000), t.Budgets.GetActual(b, t.Income, 0));
    }

    [Fact]
    public void Display_values_are_sign_reversed_for_credit_accounts()
    {
        var t = new TestBook();
        t.Book.SignReversal = SignReversalPolicy.CreditAccounts;
        var b = t.Budgets.Create();
        t.Budgets.SetDisplayValue(b, t.Salary, 0, 5000);
        t.Budgets.SetDisplayValue(b, t.Food, 0, 100);
        Assert.Equal(new Rational(-5000), b.GetValue(t.Salary.Id, 0));
        Assert.Equal(new Rational(100), b.GetValue(t.Food.Id, 0));
        Assert.Equal(new Rational(5000), t.Budgets.GetDisplayValue(b, t.Income, 0));
        Assert.Equal(new Rational(100), t.Budgets.GetDisplayValue(b, t.Expenses, 0));
        t.Budgets.SetDisplayValue(b, t.Salary, 0, null);
        Assert.False(b.IsValueSet(t.Salary.Id, 0));
    }

    [Fact]
    public void Totals_show_income_expenses_transfers_and_the_remainder()
    {
        var t = new TestBook();
        var b = t.Budgets.Create();
        t.Budgets.SetValue(b, t.Salary, 0, -5000);
        t.Budgets.SetValue(b, t.Food, 0, 100);
        t.Budgets.SetValue(b, t.Rent, 0, 900);
        t.Budgets.SetValue(b, t.Savings, 0, 500);
        t.Budgets.SetValue(b, t.Rent, 1, 900);

        Assert.Equal(new BudgetTotals(5000, -1000, -500, 3500), t.Budgets.GetTotals(b, 0));
        Assert.Equal(new BudgetTotals(0, -900, 0, -900), t.Budgets.GetTotals(b, 1));
        Assert.Equal(new BudgetTotals(5000, -1900, -500, 2600), t.Budgets.GetTotals(b));
    }

    [Fact]
    public void Estimate_from_history_per_period()
    {
        var t = new TestBook();
        PostHistory(t);
        var b = t.Budgets.Create();          // 12 months from March 2024
        t.Budgets.EstimateFromHistory(b, new[] { t.Food, t.Expenses }, D(2024, 1, 1));
        Assert.Equal(new Rational(123), b.GetValue(t.Food.Id, 0));
        Assert.Equal(new Rational(80), b.GetValue(t.Food.Id, 1));
        Assert.True(b.IsValueSet(t.Food.Id, 2));
        Assert.Equal(Rational.Zero, b.GetValue(t.Food.Id, 2));
        Assert.Equal(new Rational(1023), b.GetValue(t.Expenses.Id, 0));

        t.Budgets.EstimateFromHistory(b, new[] { t.Food }, D(2024, 1, 1), average: false, significantFigures: 5);
        Assert.Equal(Rational.Parse("123.45"), b.GetValue(t.Food.Id, 0));

        Assert.Equal(ErrorCode.InvalidArgument,
            Assert.Throws<AccountingException>(() => t.Budgets.EstimateFromHistory(b, Array.Empty<Account>(), D(2024, 1, 1))).Code);
    }

    [Fact]
    public void Estimate_from_history_average()
    {
        var t = new TestBook();
        PostHistory(t);
        var b = t.Budgets.Create();
        t.Budgets.EstimateFromHistory(b, new[] { t.Food, t.Salary }, D(2024, 1, 1), average: true, significantFigures: 4);
        // 203.45 / 12 = 16.954...
        for (int p = 0; p < 12; p++) Assert.Equal(Rational.Parse("16.95"), b.GetValue(t.Food.Id, p));
        // -4000 / 12 = -333.33...
        Assert.Equal(Rational.Parse("-333.3"), b.GetValue(t.Salary.Id, 5));
    }

    [Fact]
    public void Apply_to_all_periods()
    {
        var t = new TestBook();
        t.Book.SignReversal = SignReversalPolicy.CreditAccounts;
        var b = t.Budgets.Create(numPeriods: 3);
        var accounts = new[] { t.Food, t.Salary };

        t.Budgets.ApplyToAllPeriods(b, accounts, BudgetBulkAction.Replace, 100);
        Assert.Equal(new Rational(100), b.GetValue(t.Food.Id, 2));
        Assert.Equal(new Rational(-100), b.GetValue(t.Salary.Id, 2));

        t.Budgets.ApplyToAllPeriods(b, accounts, BudgetBulkAction.Add, 50);
        Assert.Equal(new Rational(150), b.GetValue(t.Food.Id, 0));
        Assert.Equal(new Rational(-150), b.GetValue(t.Salary.Id, 0));

        t.Budgets.ApplyToAllPeriods(b, accounts, BudgetBulkAction.Multiply, Rational.Parse("1.5"), significantFigures: 4);
        Assert.Equal(new Rational(225), b.GetValue(t.Food.Id, 1));
        Assert.Equal(new Rational(-225), b.GetValue(t.Salary.Id, 1));

        // multiply leaves unset periods alone, add starts from zero
        t.Budgets.ApplyToAllPeriods(b, new[] { t.Rent }, BudgetBulkAction.Multiply, 2);
        Assert.False(b.IsValueSet(t.Rent.Id, 0));
        t.Budgets.ApplyToAllPeriods(b, new[] { t.Rent }, BudgetBulkAction.Add, Rational.Parse("12.345"), significantFigures: 3);
        Assert.Equal(Rational.Parse("12.3"), b.GetValue(t.Rent.Id, 0));

        t.Budgets.ApplyToAllPeriods(b, new[] { t.Food }, BudgetBulkAction.Replace, null);
        Assert.False(b.IsValueSet(t.Food.Id, 0));
        t.Budgets.ApplyToAllPeriods(b, new[] { t.Salary }, BudgetBulkAction.Unset, null);
        Assert.False(b.IsValueSet(t.Salary.Id, 2));
        Assert.Throws<AccountingException>(() => t.Budgets.ApplyToAllPeriods(b, accounts, BudgetBulkAction.Add, null));
        Assert.Throws<AccountingException>(() => t.Budgets.ApplyToAllPeriods(b, Array.Empty<Account>(), BudgetBulkAction.Unset, null));
    }

    [Fact]
    public void Clone_copies_values_but_not_notes()
    {
        var t = new TestBook();
        var b = t.Budgets.Create("Household", Recurrence.Create(3, PeriodType.Month, D(2024, 1, 1)), 4, "desc");
        t.Budgets.SetValue(b, t.Food, 1, 300);
        t.Budgets.SetNote(b, t.Food, 1, "note");

        var copy = t.Budgets.Clone(b);
        Assert.NotEqual(b.Id, copy.Id);
        Assert.Equal("Copy of Household", copy.Name);
        Assert.Equal("desc", copy.Description);
        Assert.Equal(4, copy.NumPeriods);
        Assert.Equal(b.Recurrence, copy.Recurrence);
        Assert.Equal(new Rational(300), copy.GetValue(t.Food.Id, 1));
        Assert.Null(copy.GetNote(t.Food.Id, 1));
        Assert.Equal(2, t.Budgets.All.Count);
        Assert.Equal("Household", b.Clone().Name);
        Assert.Equal("Named", t.Budgets.Clone(b, "Named").Name);
    }

    [Fact]
    public void Default_budget()
    {
        var t = new TestBook();
        Assert.Null(t.Budgets.GetDefault());
        var first = t.Budgets.Create("First");
        var second = t.Budgets.Create("Second");
        Assert.Same(first, t.Budgets.GetDefault());
        t.Budgets.SetDefault(second);
        Assert.Same(second, t.Budgets.GetDefault());
        Assert.True(t.Budgets.Delete(second));
        Assert.False(t.Book.Slots.Contains(SchedulingModule.DefaultBudgetSlot));
        Assert.Same(first, t.Budgets.GetDefault());
        Assert.False(t.Budgets.Delete(second));
    }

    [Fact]
    public void Report_compares_budget_and_actual()
    {
        var t = new TestBook();
        t.Book.SignReversal = SignReversalPolicy.CreditAccounts;
        PostHistory(t);
        var b = t.Budgets.Create("B", MonthlyFrom(2024, 1), 3);
        t.Budgets.SetValue(b, t.Food, 0, 100);
        t.Budgets.SetValue(b, t.Food, 1, 100);
        t.Budgets.SetNote(b, t.Food, 1, "tight");
        t.Budgets.SetValue(b, t.Salary, 0, -5000);

        var report = t.Budgets.BuildReport(b, new BudgetReportOptions { Accounts = new[] { t.Food, t.Salary, t.Expenses } });
        Assert.Equal(new[] { 0, 1, 2 }, report.Periods.Select(p => p.Period).ToArray());
        Assert.Equal(D(2024, 2, 1), report.Periods[1].Start);
        Assert.Equal(D(2024, 2, 29), report.Periods[1].End);

        var food = report.Rows[0];
        Assert.Same(t.Food, food.Account);
        Assert.Equal(new BudgetReportCell(100, Rational.Parse("123.45"), Rational.Parse("-23.45"), null, true), food.Cells[0]);
        Assert.Equal(new BudgetReportCell(100, 80, 20, "tight", true), food.Cells[1]);
        Assert.Equal(new BudgetReportCell(0, 0, 0, null, false), food.Cells[2]);
        Assert.Equal(new Rational(200), food.Total.Budget);
        Assert.Equal(Rational.Parse("203.45"), food.Total.Actual);
        Assert.Equal(Rational.Parse("-3.45"), food.Total.Difference);

        var salary = report.Rows[1];
        Assert.Equal(new BudgetReportCell(5000, 4000, 1000, null, true), salary.Cells[0]);

        var expenses = report.Rows[2];
        Assert.Equal(new Rational(100), expenses.Cells[0].Budget);
        Assert.False(expenses.Cells[0].IsExplicit);
        Assert.Equal(Rational.Parse("1023.45"), expenses.Cells[0].Actual);

        var raw = t.Budgets.BuildReport(b, new BudgetReportOptions { Accounts = new[] { t.Salary }, DisplaySign = false, FromPeriod = 0, ToPeriod = 0 });
        Assert.Equal(new BudgetReportCell(-5000, -4000, -1000, null, true), raw.Rows.Single().Cells.Single());

        var accumulated = t.Budgets.BuildReport(b, new BudgetReportOptions { Accounts = new[] { t.Food }, Accumulate = true, FromPeriod = 1 });
        Assert.Equal(new[] { 1, 2 }, accumulated.Periods.Select(p => p.Period).ToArray());
        Assert.Equal(D(2024, 1, 1), accumulated.Periods[0].Start);
        var cells = accumulated.Rows.Single().Cells;
        Assert.Equal(new Rational(200), cells[0].Budget);
        Assert.Equal(Rational.Parse("203.45"), cells[0].Actual);
        Assert.Equal(new Rational(200), cells[1].Budget);
        Assert.Equal(Rational.Parse("-3.45"), accumulated.Rows.Single().Total.Difference);

        var all = t.Budgets.BuildReport(b, new BudgetReportOptions { OmitZeroRows = true });
        Assert.DoesNotContain(all.Rows, r => ReferenceEquals(r.Account, t.Savings));
        Assert.Contains(all.Rows, r => ReferenceEquals(r.Account, t.Bank));       // has actual movements
    }

    [Fact]
    public void Period_selectors_resolve_relative_to_today()
    {
        var t = new TestBook();
        var b = t.Budgets.Create("B", MonthlyFrom(2024, 1));
        Assert.Equal(2, t.Budgets.ResolvePeriod(b, BudgetPeriodSelector.Current));
        Assert.Equal(1, t.Budgets.ResolvePeriod(b, BudgetPeriodSelector.Previous));
        Assert.Equal(3, t.Budgets.ResolvePeriod(b, BudgetPeriodSelector.Next));
        Assert.Equal(0, t.Budgets.ResolvePeriod(b, BudgetPeriodSelector.First));
        Assert.Equal(11, t.Budgets.ResolvePeriod(b, BudgetPeriodSelector.Last));
        Assert.Equal(4, t.Budgets.ResolvePeriod(b, BudgetPeriodSelector.Manual, 5));
        Assert.Equal(11, t.Budgets.ResolvePeriod(b, BudgetPeriodSelector.Manual, 99));
        Assert.Equal(0, t.Budgets.ResolvePeriod(b, BudgetPeriodSelector.Current, today: D(2023, 6, 1)));
        Assert.Equal(0, t.Budgets.ResolvePeriod(b, BudgetPeriodSelector.Previous, today: D(2023, 6, 1)));
        Assert.Equal(11, t.Budgets.ResolvePeriod(b, BudgetPeriodSelector.Current, today: D(2026, 1, 1)));
        Assert.Equal(11, t.Budgets.ResolvePeriod(b, BudgetPeriodSelector.Next, today: D(2026, 1, 1)));
    }

    [Fact]
    public void Deleting_an_account_removes_its_budget_values()
    {
        var t = new TestBook();
        var b = t.Budgets.Create();
        t.Budgets.SetValue(b, t.Food, 0, 100);
        t.Budgets.SetNote(b, t.Food, 1, "n");
        t.Budgets.SetValue(b, t.Rent, 0, 900);
        var foodId = t.Food.Id;
        t.Book.DeleteAccount(t.Food);
        Assert.False(b.IsValueSet(foodId, 0));
        Assert.Null(b.GetNote(foodId, 1));
        Assert.Equal(new[] { t.Rent.Id }, b.AccountIds.ToArray());
    }

    [Fact]
    public void Merging_accounts_moves_budget_values()
    {
        var t = new TestBook();
        var b = t.Budgets.Create();
        var duplicate = t.Book.CreateAccount("Food", AccountType.Expense, parent: t.Expenses);
        t.Budgets.SetValue(b, t.Food, 0, 100);
        t.Budgets.SetValue(b, duplicate, 0, 40);
        t.Budgets.SetValue(b, duplicate, 1, 60);
        t.Budgets.SetNote(b, duplicate, 1, "moved");
        t.Expenses.MergeDuplicateChildren();
        Assert.Equal(new Rational(140), b.GetValue(t.Food.Id, 0));
        Assert.Equal(new Rational(60), b.GetValue(t.Food.Id, 1));
        Assert.Equal("moved", b.GetNote(t.Food.Id, 1));
        Assert.False(b.IsValueSet(duplicate.Id, 0));
    }
}
