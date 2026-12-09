using AccountingSoftware.Core;

namespace AccountingSoftware.Scheduling.Tests;

/// <summary>A small book: clock at 15 March 2024, USD, a few accounts.</summary>
public sealed class TestBook
{
    public ManualClock Clock { get; } = new(2024, 3, 15);
    public Book Book { get; }
    public Account Assets { get; }
    public Account Bank { get; }
    public Account Savings { get; }
    public Account Expenses { get; }
    public Account Rent { get; }
    public Account Food { get; }
    public Account Income { get; }
    public Account Salary { get; }
    public ScheduledTransactionService Sx { get; }
    public BudgetService Budgets { get; }

    public TestBook()
    {
        SchedulingModule.Register();
        Book = new Book(Clock, "USD") { CurrentUser = "alice" };
        Assets = Book.CreateAccount("Assets", AccountType.Asset);
        Bank = Book.CreateAccount("Bank", AccountType.Bank, parent: Assets);
        Savings = Book.CreateAccount("Savings", AccountType.Bank, parent: Assets);
        Expenses = Book.CreateAccount("Expenses", AccountType.Expense);
        Rent = Book.CreateAccount("Rent", AccountType.Expense, parent: Expenses);
        Food = Book.CreateAccount("Food", AccountType.Expense, parent: Expenses);
        Income = Book.CreateAccount("Income", AccountType.Income);
        Salary = Book.CreateAccount("Salary", AccountType.Income, parent: Income);
        Sx = new ScheduledTransactionService(Book);
        Budgets = new BudgetService(Book);
    }

    public static DateOnly D(int y, int m, int d) => new(y, m, d);

    /// <summary>Monthly rent of 1000 from the bank, starting 1 January 2024.</summary>
    public ScheduledTransaction AddRent(string name = "Rent", DateOnly? start = null, string amount = "1000")
    {
        var s = start ?? D(2024, 1, 1);
        return Sx.Create(name, s, Recurrence.Create(1, PeriodType.Month, s),
            new TemplateTransaction { Description = name }.Debit(Rent, amount, "rent").Credit(Bank, amount));
    }
}

public class ScheduledTransactionTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    [Fact]
    public void A_scheduled_transaction_fires_on_its_start_date_and_then_follows_the_schedule()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        Assert.Equal(D(2024, 1, 1), sx.GetNextInstance());
        var state = sx.Advance(sx.CreateTemporalState());
        Assert.Equal(new SxTemporalState(D(2024, 1, 1), 0, 1), state);
        Assert.Equal(D(2024, 2, 1), sx.GetNextInstance(state));
        Assert.Equal("Monthly: 1", sx.ScheduleSummary);
    }

    [Fact]
    public void Start_date_later_than_the_recurrence_start_delays_the_first_occurrence()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        sx.StartDate = D(2024, 2, 10);
        Assert.Equal(D(2024, 3, 1), sx.GetNextInstance());
    }

    [Fact]
    public void End_date_stops_the_schedule()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        sx.EndOnDate(D(2024, 2, 15));
        Assert.Equal(SxEndType.OnDate, sx.EndType);
        Assert.Equal(new[] { D(2024, 1, 1), D(2024, 2, 1) }, sx.GetOccurrences(D(2024, 1, 1), D(2030, 1, 1)));
    }

    [Fact]
    public void Occurrence_cap_stops_the_schedule()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        sx.EndAfter(2);
        Assert.Equal(SxEndType.AfterOccurrences, sx.EndType);
        Assert.Equal(2, sx.RemainingOccurrences);
        Assert.Equal(2, sx.CountOccurrences(D(2024, 1, 1), D(2030, 1, 1)));

        sx.EndAfter(5, remaining: 0);
        Assert.Null(sx.GetNextInstance());

        sx.EndNever();
        Assert.Equal(SxEndType.Never, sx.EndType);
        Assert.Equal(12, sx.CountOccurrences(D(2024, 1, 1), D(2024, 12, 31)));
    }

    [Fact]
    public void With_an_end_date_the_occurrence_cap_is_not_consulted()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        sx.TotalOccurrences = 3;
        sx.RemainingOccurrences = 0;
        Assert.Null(sx.GetNextInstance());
        sx.EndDate = D(2024, 12, 31);
        Assert.Equal(D(2024, 1, 1), sx.GetNextInstance());
    }

    [Fact]
    public void Setters_validate()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => sx.EndOnDate(D(2023, 12, 31))).Code);
        Assert.Null(sx.EndDate);
        sx.TotalOccurrences = 4;
        Assert.Equal(4, sx.RemainingOccurrences);
        Assert.Throws<AccountingException>(() => sx.RemainingOccurrences = 5);
        Assert.Throws<AccountingException>(() => sx.AdvanceCreateDays = -1);
        Assert.Throws<AccountingException>(() => sx.EndAfter(0));
        sx.EndDate = null;
        Assert.Null(sx.EndDate);
    }

    [Fact]
    public void Empty_schedule_never_fires()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        sx.Schedule.Clear();
        Assert.Null(sx.GetNextInstance());
        Assert.Empty(t.Sx.GenerateInstances().Groups.Single().Instances);
    }

    [Fact]
    public void Deferred_states_are_kept_sorted_and_removed_by_date()
    {
        var sx = new ScheduledTransaction();
        sx.AddDeferred(new SxTemporalState(D(2024, 3, 1), 0, 3));
        sx.AddDeferred(new SxTemporalState(D(2024, 1, 1), 0, 1));
        sx.AddDeferred(new SxTemporalState(null, 0, 0));
        Assert.Equal(new DateOnly?[] { null, D(2024, 1, 1), D(2024, 3, 1) }, sx.Deferred.Select(d => d.LastDate).ToArray());
        Assert.True(sx.RemoveDeferred(new SxTemporalState(D(2024, 1, 1), 99, 99)));
        Assert.False(sx.RemoveDeferred(new SxTemporalState(D(2024, 1, 1), 0, 1)));
        Assert.Equal(2, sx.Deferred.Count);
    }

    [Fact]
    public void Instances_are_generated_up_to_today()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        var model = t.Sx.GenerateInstances();
        Assert.Equal(D(2024, 3, 15), model.RangeEnd);
        var group = model.Groups.Single();
        Assert.Same(sx, group.Sx);
        Assert.Equal(D(2024, 1, 1), group.NextInstanceDate);
        Assert.Equal(new[] { D(2024, 1, 1), D(2024, 2, 1), D(2024, 3, 1) }, group.Instances.Select(i => i.Date).ToArray());
        Assert.All(group.Instances, i => Assert.Equal(SxInstanceState.ToCreate, i.State));
        Assert.Equal(new[] { 0, 1, 2 }, group.Instances.Select(i => i.SequenceNumber).ToArray());
        Assert.Equal(new Rational(2), group.Instances[2].Variables["i"].Value);
        Assert.False(group.Instances[2].Variables["i"].Editable);
    }

    [Fact]
    public void Advance_create_and_remind_days_extend_the_range()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        sx.AdvanceCreateDays = 20;     // creation end 4 April
        sx.AdvanceRemindDays = 30;     // remind end 4 May
        t.Sx.Update(sx);
        var instances = t.Sx.GenerateInstances().Groups.Single().Instances;
        Assert.Equal(new[] { D(2024, 1, 1), D(2024, 2, 1), D(2024, 3, 1), D(2024, 4, 1), D(2024, 5, 1) }, instances.Select(i => i.Date).ToArray());
        Assert.Equal(new[] { SxInstanceState.ToCreate, SxInstanceState.ToCreate, SxInstanceState.ToCreate, SxInstanceState.ToCreate, SxInstanceState.Reminder },
            instances.Select(i => i.State).ToArray());
    }

    [Fact]
    public void Disabled_scheduled_transactions_are_skipped_unless_selected()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        sx.Enabled = false;
        t.Sx.Update(sx);
        Assert.Empty(t.Sx.GenerateInstances().Groups);

        var selected = t.Sx.GenerateInstances(new[] { sx });
        Assert.True(selected.IncludeDisabled);
        Assert.Equal(3, selected.Groups.Single().Instances.Count);

        var future = t.AddRent("Future", D(2025, 1, 1));
        var instance = t.Sx.GenerateInstances(new[] { future }).Groups.Single().Instances.Single();
        Assert.Equal(SxInstanceState.Reminder, instance.State);
        Assert.Equal(D(2025, 1, 1), instance.Date);
    }

    [Fact]
    public void Applying_creates_transactions_and_advances_the_scheduled_transaction()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        sx.Templates[0].Num = "R1";
        sx.Templates[0].Notes = "auto rent";
        var model = t.Sx.GenerateInstances();
        var result = model.Apply();

        Assert.Empty(result.Errors);
        Assert.Equal(3, result.CreatedTransactionIds.Count);
        Assert.Equal(new Rational(-3000), t.Bank.Balance);
        Assert.Equal(new Rational(3000), t.Rent.Balance);
        Assert.All(model.AllInstances, i => { Assert.Equal(SxInstanceState.Created, i.State); Assert.True(i.IsApplied); Assert.Single(i.CreatedTransactionIds); });

        var txn = t.Book.FindTransaction(result.CreatedTransactionIds[1])!;
        Assert.Equal(D(2024, 2, 1), txn.PostedDate);
        Assert.Equal("Rent", txn.Description);
        Assert.Equal("R1", txn.Num);
        Assert.Equal("auto rent", txn.Notes);
        Assert.Equal("alice", txn.EnteredBy);
        Assert.Equal("rent", txn.FindSplit(t.Rent)!.Memo);
        Assert.Equal(sx.Id, txn.Slots.Get<Guid>(WellKnownSlots.ScheduledTransactionId));
        Assert.Equal("2024-02-01", txn.Slots.GetString(SchedulingModule.InstanceDateSlot));
        Assert.Equal(3, t.Sx.GetCreatedTransactions(sx).Count);

        Assert.Equal(D(2024, 3, 1), sx.LastOccurrence);
        Assert.Equal(3, sx.InstanceCount);
        Assert.Equal("alice", sx.ModifiedBy);

        // applying again does nothing, and a fresh model has nothing left
        Assert.Empty(model.Apply().CreatedTransactionIds);
        Assert.Empty(t.Sx.GenerateInstances().AllInstances);
        Assert.Equal(new Rational(-3000), t.Bank.Balance);
        Assert.Equal(D(2024, 4, 1), sx.GetNextInstance());
    }

    [Fact]
    public void Occurrence_cap_is_consumed_by_created_instances()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        sx.EndAfter(2);
        var model = t.Sx.GenerateInstances();
        Assert.Equal(2, model.AllInstances.Count());
        model.Apply();
        Assert.Equal(0, sx.RemainingOccurrences);
        Assert.Equal(2, sx.TotalOccurrences);
        Assert.Null(sx.GetNextInstance());
        Assert.Empty(t.Sx.GenerateInstances().AllInstances);
    }

    [Fact]
    public void Variables_must_be_bound_before_creation()
    {
        var t = new TestBook();
        var sx = t.Sx.Create("Wages", D(2024, 3, 1), Recurrence.Create(1, PeriodType.Month, D(2024, 3, 1)),
            new TemplateTransaction { Description = "Wages" }.Debit(t.Bank, "hours * 20 + i").Credit(t.Salary, "hours * 20 + i"));
        Assert.Equal(new[] { "hours" }, t.Sx.GetVariableNames(sx));

        var model = t.Sx.GenerateInstances();
        var instance = model.AllInstances.Single();
        Assert.Equal(new[] { "hours" }, model.Groups[0].VariableNames);
        var unbound = model.FindUnboundVariables();
        Assert.Single(unbound);
        Assert.Equal("hours", unbound[0].Variable.Name);
        Assert.Same(instance, unbound[0].Instance);

        var failed = model.Apply();
        Assert.Empty(failed.CreatedTransactionIds);
        Assert.Contains("hours", failed.Errors.Single().Message);
        Assert.Equal(sx.Id, failed.Errors[0].ScheduledTransactionId);
        Assert.Equal(SxInstanceState.ToCreate, instance.State);
        Assert.Null(sx.LastOccurrence);
        Assert.Empty(t.Book.Transactions);

        Assert.Throws<AccountingException>(() => instance.SetVariable("i", 5));
        Assert.Throws<AccountingException>(() => instance.SetVariable("nope", 5));
        instance.SetVariable("hours", 8);
        Assert.Empty(model.FindUnboundVariables());
        var ok = model.Apply();
        Assert.Single(ok.CreatedTransactionIds);
        Assert.Equal(new Rational(160), t.Bank.Balance);      // 8 * 20 + i, i = 0
        Assert.Equal(1, sx.InstanceCount);
    }

    [Fact]
    public void Instance_counter_is_available_as_i()
    {
        var t = new TestBook();
        var sx = t.Sx.Create("Counter", D(2024, 1, 1), Recurrence.Create(1, PeriodType.Month, D(2024, 1, 1)),
            new TemplateTransaction { Description = "n" }.Debit(t.Food, "100 + i").Credit(t.Bank, "100 + i"));
        sx.InstanceCount = 1;
        t.Sx.GenerateInstances().Apply();
        Assert.Equal(new Rational(101 + 102 + 103), t.Food.Balance);
        Assert.Equal(4, sx.InstanceCount);
    }

    [Fact]
    public void Reminders_never_precede_other_states()
    {
        var t = new TestBook();
        var sx = t.AddRent(start: D(2024, 3, 1));
        sx.AdvanceRemindDays = 60;     // remind end 14 May
        var model = t.Sx.GenerateInstances();
        var list = model.Groups.Single().Instances;
        Assert.Equal(new[] { SxInstanceState.ToCreate, SxInstanceState.Reminder, SxInstanceState.Reminder }, list.Select(i => i.State).ToArray());

        model.ChangeState(list[2], SxInstanceState.ToCreate);
        Assert.Equal(new[] { SxInstanceState.ToCreate, SxInstanceState.Postponed, SxInstanceState.ToCreate }, list.Select(i => i.State).ToArray());

        model.ChangeState(list[0], SxInstanceState.Reminder);
        Assert.All(list, i => Assert.Equal(SxInstanceState.Reminder, i.State));

        Assert.Throws<AccountingException>(() => model.ChangeState(list[0], SxInstanceState.Created));
        Assert.Empty(model.Apply().CreatedTransactionIds);
        Assert.Null(sx.LastOccurrence);
    }

    [Fact]
    public void Postponed_and_ignored_instances_consume_their_occurrence()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        sx.EndAfter(5);
        var model = t.Sx.GenerateInstances();
        var list = model.Groups.Single().Instances;
        model.ChangeState(list[0], SxInstanceState.Postponed);
        model.ChangeState(list[1], SxInstanceState.Ignored);
        var result = model.Apply();

        Assert.Single(result.CreatedTransactionIds);
        Assert.Equal(D(2024, 3, 1), t.Book.Transactions.Single().PostedDate);
        Assert.Equal(new SxTemporalState(null, 5, 0), sx.Deferred.Single());
        Assert.Equal(D(2024, 3, 1), sx.LastOccurrence);
        Assert.Equal(3, sx.InstanceCount);
        Assert.Equal(2, sx.RemainingOccurrences);
        Assert.Throws<AccountingException>(() => model.ChangeState(list[1], SxInstanceState.ToCreate));

        // next run: only the postponed instance comes back, keeping its own sequence number
        var second = t.Sx.GenerateInstances();
        var postponed = second.AllInstances.Single();
        Assert.Equal(SxInstanceState.Postponed, postponed.State);
        Assert.Equal(SxInstanceState.Postponed, postponed.OriginalState);
        Assert.Equal(D(2024, 1, 1), postponed.Date);
        Assert.Equal(0, postponed.SequenceNumber);

        // leaving it postponed changes nothing
        Assert.Empty(second.Apply().CreatedTransactionIds);
        Assert.Single(sx.Deferred);
        Assert.Equal(2, sx.RemainingOccurrences);

        // creating it later removes it from the deferred list without consuming another occurrence
        second.ChangeState(postponed, SxInstanceState.ToCreate);
        var created = second.Apply();
        Assert.Single(created.CreatedTransactionIds);
        Assert.Equal(D(2024, 1, 1), t.Book.FindTransaction(created.CreatedTransactionIds[0])!.PostedDate);
        Assert.Empty(sx.Deferred);
        Assert.Equal(D(2024, 3, 1), sx.LastOccurrence);
        Assert.Equal(3, sx.InstanceCount);
        Assert.Equal(2, sx.RemainingOccurrences);
    }

    [Fact]
    public void A_postponed_instance_can_be_ignored_later()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        var model = t.Sx.GenerateInstances();
        foreach (var i in model.AllInstances.ToList()) model.ChangeState(i, SxInstanceState.Postponed);
        model.Apply();
        Assert.Equal(3, sx.Deferred.Count);
        Assert.Empty(t.Book.Transactions);

        var second = t.Sx.GenerateInstances();
        Assert.Equal(new[] { D(2024, 1, 1), D(2024, 2, 1), D(2024, 3, 1) }, second.AllInstances.Select(i => i.Date).ToArray());
        second.ChangeState(second.AllInstances.First(), SxInstanceState.Ignored);
        second.Apply();
        Assert.Equal(2, sx.Deferred.Count);
        Assert.Equal(new[] { D(2024, 2, 1), D(2024, 3, 1) }, t.Sx.GenerateInstances().AllInstances.Select(i => i.Date).ToArray());
    }

    [Fact]
    public void Summary_distinguishes_manual_and_automatic_instances()
    {
        var t = new TestBook();
        t.AddRent("Manual");
        var silent = t.AddRent("Silent");
        silent.AutoCreate = true;
        var notify = t.AddRent("Notify", D(2024, 3, 1));
        notify.AutoCreate = true;
        notify.AutoCreateNotify = true;

        var summary = t.Sx.GenerateInstances().Summarize();
        Assert.Equal(7, summary.InstanceCount);
        Assert.Equal(3, summary.ToCreateCount);
        Assert.Equal(3, summary.AutoCreateNoNotifyCount);
        Assert.Equal(1, summary.AutoCreateCount);
        Assert.True(summary.NeedsReview);
    }

    [Fact]
    public void Since_last_run_creates_automatic_transactions_and_leaves_the_rest_for_review()
    {
        var t = new TestBook();
        var manual = t.AddRent("Manual");
        var auto = t.AddRent("Auto");
        auto.AutoCreate = true;
        auto.AutoCreateNotify = true;

        var run = t.Sx.RunSinceLastRun();
        Assert.False(run.SkippedReadOnly);
        Assert.True(run.NeedsReview);
        Assert.Equal(3, run.AutoCreatedCount);
        Assert.Equal(3, run.NotifyCount);
        Assert.Equal(D(2024, 3, 1), auto.LastOccurrence);
        Assert.Null(manual.LastOccurrence);
        Assert.Equal(new Rational(-3000), t.Bank.Balance);

        // the user reviews the rest
        var applied = run.Model.Apply();
        Assert.Equal(3, applied.CreatedTransactionIds.Count);
        Assert.Equal(new Rational(-6000), t.Bank.Balance);

        // nothing left on the next run
        var again = t.Sx.RunSinceLastRun();
        Assert.False(again.NeedsReview);
        Assert.Equal(0, again.AutoCreatedCount);

        // a month later only the automatic one runs by itself
        t.Clock.Now = t.Clock.Now.AddDays(20);
        manual.Enabled = false;
        var later = t.Sx.RunSinceLastRun();
        Assert.Equal(1, later.AutoCreatedCount);
        Assert.True(later.NeedsReview);          // auto-create with notification still shows the list
        auto.AutoCreateNotify = false;
        t.Clock.Now = t.Clock.Now.AddDays(30);
        var silent = t.Sx.RunSinceLastRun();
        Assert.Equal(1, silent.AutoCreatedCount);
        Assert.Equal(0, silent.NotifyCount);
        Assert.False(silent.NeedsReview);
    }

    [Fact]
    public void Read_only_book_is_left_alone()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        sx.AutoCreate = true;
        t.Book.IsReadOnly = true;
        var run = t.Sx.RunSinceLastRun();
        Assert.True(run.SkippedReadOnly);
        Assert.False(run.NeedsReview);
        Assert.Empty(t.Book.Transactions);
        Assert.Null(sx.LastOccurrence);
    }

    [Fact]
    public void Unknown_account_cancels_the_instance()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        sx.Templates[0].Splits[1].AccountId = Guid.NewGuid();
        var result = t.Sx.GenerateInstances().Apply();
        Assert.Empty(result.CreatedTransactionIds);
        Assert.Equal(3, result.Errors.Count);
        Assert.Contains("Unknown account", result.Errors[0].Message);
        Assert.Empty(t.Book.Transactions);
        Assert.Null(sx.LastOccurrence);
    }

    [Fact]
    public void A_failing_instance_does_not_advance_but_later_ones_do()
    {
        var t = new TestBook();
        var sx = t.AddRent(amount: "1000 / (2 - i)");      // i = 2 divides by zero
        sx.InstanceCount = 1;                               // instances get i = 1, 2, 3
        var model = t.Sx.GenerateInstances();
        var result = model.Apply();
        Assert.Equal(2, result.CreatedTransactionIds.Count);
        Assert.Equal(2, result.Errors.Count);                // the debit and the credit formula
        Assert.All(result.Errors, e => { Assert.Contains("zero", e.Message); Assert.Equal(D(2024, 2, 1), e.Date); });
        Assert.Equal(new[] { SxInstanceState.Created, SxInstanceState.ToCreate, SxInstanceState.Created }, model.AllInstances.Select(i => i.State).ToArray());
        Assert.Equal(D(2024, 3, 1), sx.LastOccurrence);
        Assert.Equal(new Rational(1000 - 1000), t.Rent.Balance);
    }

    [Fact]
    public void Dates_before_the_read_only_threshold_are_reported_as_errors()
    {
        var t = new TestBook();
        var sx = t.AddRent(start: D(2024, 2, 1));
        t.Book.AutoReadOnlyDays = 20;        // threshold 24 February
        var result = t.Sx.GenerateInstances().Apply();
        Assert.Single(result.CreatedTransactionIds);
        Assert.Single(result.Errors);
        Assert.Equal(D(2024, 2, 1), result.Errors[0].Date);
        Assert.Equal(D(2024, 3, 1), t.Book.Transactions.Single().PostedDate);
    }

    [Fact]
    public void Unbalanced_template_is_balanced_by_the_kernel_like_any_transaction()
    {
        var t = new TestBook();
        var sx = t.Sx.Create("Lopsided", D(2024, 3, 1), Recurrence.Create(1, PeriodType.Month, D(2024, 3, 1)),
            new TemplateTransaction { Description = "Lopsided" }.Debit(t.Food, "100").Credit(t.Bank, "60"));
        Assert.Equal(SxIssueCode.Unbalanced, t.Sx.Validate(sx).Single().Code);
        var result = t.Sx.GenerateInstances().Apply();
        Assert.Empty(result.Errors);
        var txn = t.Book.FindTransaction(result.CreatedTransactionIds.Single())!;
        Assert.True(txn.IsBalanced);
        Assert.Equal(new Rational(-40), t.Book.FindAccountByFullName("Imbalance-USD")!.Balance);
    }

    [Fact]
    public void Several_templates_create_several_transactions_per_instance()
    {
        var t = new TestBook();
        var sx = t.AddRent(start: D(2024, 3, 1));
        sx.Templates.Add(new TemplateTransaction { Description = "Groceries" }.Debit(t.Food, "250.50").Credit(t.Bank, "250.50"));
        var result = t.Sx.GenerateInstances().Apply();
        Assert.Equal(2, result.CreatedTransactionIds.Count);
        Assert.Equal(Rational.Parse("-1250.50"), t.Bank.Balance);
        Assert.Equal(new[] { "Groceries", "Rent" }, t.Book.Transactions.Select(x => x.Description).OrderBy(x => x).ToArray());
    }

    [Fact]
    public void Foreign_currency_split_uses_the_exchange_rate_variable()
    {
        var t = new TestBook();
        var eur = t.Book.Commodities.Currency("EUR");
        var euroBank = t.Book.CreateAccount("Euro Bank", AccountType.Bank, eur, t.Assets);
        var sx = t.Sx.Create("Transfer", D(2024, 3, 1), Recurrence.Create(1, PeriodType.Month, D(2024, 3, 1)),
            new TemplateTransaction { Description = "To Europe" }.Debit(euroBank, "100").Credit(t.Bank, "100"));
        Assert.Equal(new[] { "EUR -> USD" }, t.Sx.GetVariableNames(sx));

        var model = t.Sx.GenerateInstances();
        var instance = model.AllInstances.Single();
        Assert.True(instance.Variables["EUR -> USD"].IsExchangeRate);
        Assert.Empty(model.FindUnboundVariables());           // a missing rate counts as 1
        instance.SetVariable("EUR -> USD", Rational.Parse("0.9"));
        var result = model.Apply();
        Assert.Empty(result.Errors);

        var txn = t.Book.FindTransaction(result.CreatedTransactionIds.Single())!;
        Assert.Equal("USD", txn.Currency.Mnemonic);
        var split = txn.FindSplit(euroBank)!;
        Assert.Equal(new Rational(100), split.Value);
        Assert.Equal(new Rational(90), split.Amount);
        Assert.Equal(new Rational(-100), t.Bank.Balance);
    }

    [Fact]
    public void Security_split_divides_the_value_by_the_rate()
    {
        var t = new TestBook();
        var acme = t.Book.Commodities.Add("NASDAQ", "ACME", "Acme Corp", 1000);
        var shares = t.Book.CreateAccount("Acme shares", AccountType.Stock, acme, t.Assets);
        var sx = t.Sx.Create("Savings plan", D(2024, 3, 1), Recurrence.Create(1, PeriodType.Month, D(2024, 3, 1)),
            new TemplateTransaction { Description = "Buy" }.Debit(shares, "100").Credit(t.Bank, "100"));
        var model = t.Sx.GenerateInstances();
        model.AllInstances.Single().SetVariable("ACME -> USD", 30);
        var result = model.Apply();
        Assert.Empty(result.Errors);
        var split = t.Book.FindTransaction(result.CreatedTransactionIds.Single())!.FindSplit(shares)!;
        Assert.Equal(new Rational(100), split.Value);
        Assert.Equal(Rational.Parse("3.333"), split.Amount);
    }

    [Fact]
    public void Validation_reports_errors_and_confirmations()
    {
        var t = new TestBook();
        var good = t.AddRent();
        Assert.Empty(t.Sx.Validate(good));

        var bad = new ScheduledTransaction { Name = "", AutoCreate = true };
        bad.Templates.Add(new TemplateTransaction
        {
            Splits =
            {
                new TemplateSplit { AccountId = Guid.NewGuid(), Memo = "m1", DebitFormula = "1 +" },
                new TemplateSplit { AccountId = t.Bank.Id, CreditFormula = "x" },
            },
        });
        var issues = t.Sx.Validate(bad);
        Assert.Contains(issues, i => i.Code == SxIssueCode.InvalidAccount && i.Severity == SxIssueSeverity.Error && i.Message.Contains("m1"));
        Assert.Contains(issues, i => i.Code == SxIssueCode.InvalidFormula && i.Severity == SxIssueSeverity.Error);
        Assert.Contains(issues, i => i.Code == SxIssueCode.NameRequired);
        Assert.Contains(issues, i => i.Code == SxIssueCode.AutoCreateWithVariables);
        Assert.Contains(issues, i => i.Code == SxIssueCode.NeverRuns && i.Severity == SxIssueSeverity.Confirmation);
        Assert.DoesNotContain(issues, i => i.Code == SxIssueCode.Unbalanced);     // not checked while formulas are broken
    }

    [Fact]
    public void Validation_checks_balance_names_auto_create_and_end()
    {
        var t = new TestBook();
        t.AddRent();

        var duplicate = new ScheduledTransaction { Name = "Rent", StartDate = D(2024, 1, 1) };
        duplicate.Schedule.Add(Recurrence.Create(1, PeriodType.Month, D(2024, 1, 1)));
        duplicate.Templates.Add(new TemplateTransaction { Description = "u" }.Debit(t.Rent, "x * 2").Credit(t.Bank, "x"));
        var issues = t.Sx.Validate(duplicate);
        Assert.Equal(new[] { SxIssueCode.Unbalanced, SxIssueCode.DuplicateName }, issues.Select(i => i.Code).ToArray());
        Assert.All(issues, i => Assert.Equal(SxIssueSeverity.Confirmation, i.Severity));

        // balanced with variables
        duplicate.Name = "Other";
        duplicate.Templates[0].Splits[0].DebitFormula = "x + y";
        duplicate.Templates[0].Splits[1].CreditFormula = "y + x";
        Assert.Empty(t.Sx.Validate(duplicate));

        duplicate.AutoCreate = true;
        Assert.Equal(SxIssueCode.AutoCreateWithVariables, t.Sx.Validate(duplicate).Single().Code);

        duplicate.Templates.Clear();
        Assert.Equal(SxIssueCode.AutoCreateWithoutSplits, t.Sx.Validate(duplicate).Single().Code);

        var eur = t.Book.Commodities.Currency("EUR");
        var euroBank = t.Book.CreateAccount("Euro Bank", AccountType.Bank, eur, t.Assets);
        duplicate.Templates.Add(new TemplateTransaction().Debit(euroBank, "5").Credit(t.Bank, "5"));
        Assert.Equal(SxIssueCode.AutoCreateMultiCommodity, t.Sx.Validate(duplicate).Single().Code);

        duplicate.AutoCreate = false;
        duplicate.EndOnDate(D(2024, 1, 1));
        Assert.Empty(t.Sx.Validate(duplicate));
        duplicate.StartDate = D(2024, 1, 2);    // first occurrence 1 February, after the end date
        Assert.Contains(t.Sx.Validate(duplicate), i => i.Code == SxIssueCode.NeverRuns);
    }

    [Fact]
    public void Scheduled_transaction_from_an_existing_transaction()
    {
        var t = new TestBook();
        t.Sx.Defaults = new SxDefaults { AutoCreate = true, Notify = true, AdvanceCreateDays = 2, AdvanceRemindDays = 5 };
        var txn = t.Book.NewTransaction(t.Book.DefaultCurrency, D(2024, 3, 1), "Gym");
        txn.Num = "77";
        txn.Notes = "membership";
        txn.AddSplit(t.Food, Rational.Parse("12.50"), "fee");
        txn.AddSplit(t.Bank, Rational.Parse("-12.50"));

        Assert.Equal(ErrorCode.InvalidState,
            Assert.Throws<AccountingException>(() => t.Sx.CreateFromTransaction(txn, QuickFrequency.Monthly, D(2024, 4, 1))).Code);
        txn.Commit();

        var sx = t.Sx.CreateFromTransaction(txn, QuickFrequency.Quarterly, D(2024, 4, 1), SxEndType.AfterOccurrences, occurrences: 4);
        Assert.Equal("Gym", sx.Name);
        Assert.Equal(1, sx.InstanceCount);
        Assert.Equal(4, sx.TotalOccurrences);
        Assert.True(sx.AutoCreate);
        Assert.True(sx.AutoCreateNotify);
        Assert.Equal(2, sx.AdvanceCreateDays);
        Assert.Equal(5, sx.AdvanceRemindDays);
        Assert.Equal(Recurrence.Create(3, PeriodType.Month, D(2024, 4, 1)), sx.Schedule.Single());
        var template = sx.Templates.Single();
        Assert.Equal("Gym", template.Description);
        Assert.Equal("77", template.Num);
        Assert.Equal("membership", template.Notes);
        Assert.Equal("CURRENCY::USD", template.Currency);
        Assert.Equal("12.50", template.Splits[0].DebitFormula);
        Assert.Equal("", template.Splits[0].CreditFormula);
        Assert.Equal("fee", template.Splits[0].Memo);
        Assert.Equal("12.50", template.Splits[1].CreditFormula);
        Assert.Equal(t.Bank.Id, template.Splits[1].AccountId);
        Assert.Empty(t.Sx.Validate(sx));
        Assert.Same(sx, t.Sx.FindByName("Gym"));

        Assert.Throws<AccountingException>(() => t.Sx.CreateFromTransaction(txn, QuickFrequency.Daily, D(2024, 4, 1), SxEndType.OnDate));
        Assert.Equal(Recurrence.Create(2, PeriodType.Week, D(2024, 4, 1)), ScheduledTransactionService.QuickRecurrence(QuickFrequency.BiWeekly, D(2024, 4, 1)));
        Assert.Equal(Recurrence.Create(12, PeriodType.Month, D(2024, 4, 1)), ScheduledTransactionService.QuickRecurrence(QuickFrequency.Annually, D(2024, 4, 1)));
    }

    [Fact]
    public void Cash_flow_projection_multiplies_by_the_occurrence_count()
    {
        var t = new TestBook();
        t.AddRent();
        var disabled = t.AddRent("Off");
        disabled.Enabled = false;
        t.Sx.Create("Variable", D(2024, 1, 1), Recurrence.Create(1, PeriodType.Month, D(2024, 1, 1)),
            new TemplateTransaction().Debit(t.Food, "x").Credit(t.Bank, "50"));

        var projection = t.Sx.ProjectCashFlow(D(2024, 1, 1), D(2024, 3, 31));
        Assert.Equal(new Rational(3000), projection.For(t.Rent));
        Assert.Equal(new Rational(-3150), projection.For(t.Bank));
        Assert.Equal(Rational.Zero, projection.For(t.Food));
        Assert.Single(projection.Errors);
        Assert.Contains("Variable", projection.Errors[0]);

        // occurrences already processed are not counted again
        t.Sx.GenerateInstances(D(2024, 1, 31)).Apply();
        Assert.Equal(new Rational(2000), t.Sx.ProjectCashFlow(D(2024, 1, 1), D(2024, 3, 31)).For(t.Rent));
    }

    [Fact]
    public void Upcoming_calendar_lists_future_occurrences_in_date_order()
    {
        var t = new TestBook();
        var rent = t.AddRent(start: D(2024, 4, 1));
        var weekly = t.Sx.Create("Weekly", D(2024, 4, 5), Recurrence.Create(1, PeriodType.Week, D(2024, 4, 5)));
        var off = t.AddRent("Off", D(2024, 4, 2));
        off.Enabled = false;

        var upcoming = t.Sx.GetUpcoming(D(2024, 4, 1), D(2024, 4, 20));
        Assert.Equal(new[] { D(2024, 4, 1), D(2024, 4, 5), D(2024, 4, 12), D(2024, 4, 19) }, upcoming.Select(u => u.Date).ToArray());
        Assert.Same(rent, upcoming[0].Sx);
        Assert.Same(weekly, upcoming[3].Sx);
        Assert.Equal(2, upcoming[3].SequenceNumber);
        Assert.Equal(5, t.Sx.GetUpcoming(D(2024, 4, 1), D(2024, 4, 20), includeDisabled: true).Count);
    }

    [Fact]
    public void Account_used_by_a_template_cannot_be_deleted()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        Assert.Equal(new[] { sx }, t.Sx.GetReferencing(t.Rent));
        Assert.Empty(t.Sx.GetReferencing(t.Food));

        var ex = Assert.Throws<AccountingException>(() => t.Book.DeleteAccount(t.Rent));
        Assert.Equal(ErrorCode.Vetoed, ex.Code);
        Assert.NotNull(t.Book.FindAccount(t.Rent.Id));

        Assert.True(t.Sx.Delete(sx));
        Assert.Empty(t.Sx.All);
        t.Book.DeleteAccount(t.Rent);
        Assert.Null(t.Book.FindAccount(t.Rent.Id));
    }

    [Fact]
    public void Merging_accounts_repoints_template_splits()
    {
        var t = new TestBook();
        var duplicate = t.Book.CreateAccount("Rent", AccountType.Expense, parent: t.Expenses);
        var sx = t.Sx.Create("Dup", D(2024, 1, 1), Recurrence.Create(1, PeriodType.Month, D(2024, 1, 1)),
            new TemplateTransaction().Debit(duplicate, "10").Credit(t.Bank, "10"));
        t.Expenses.MergeDuplicateChildren();
        Assert.Null(t.Book.FindAccount(duplicate.Id));
        Assert.Equal(t.Rent.Id, sx.Templates[0].Splits[0].AccountId);
    }

    [Fact]
    public void Update_normalises_the_scheduled_transaction()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        sx.Schedule[0] = new Recurrence { Period = PeriodType.Week, Multiplier = 0, Start = D(2024, 1, 1), Weekend = WeekendAdjust.Back };
        sx.AutoCreateNotify = true;
        t.Clock.Advance(TimeSpan.FromHours(1));
        t.Book.CurrentUser = "bob";
        t.Sx.Update(sx);
        Assert.Equal(Recurrence.Create(1, PeriodType.Week, D(2024, 1, 1)), sx.Schedule[0]);
        Assert.False(sx.AutoCreateNotify);
        Assert.Equal("bob", sx.ModifiedBy);
        Assert.Equal("alice", sx.EnteredBy);
        Assert.Same(sx, t.Sx.Find(sx.Id));
    }

    // ---- review findings ------------------------------------------------------------------------------

    [Fact]
    public void A_second_model_generated_before_the_first_was_applied_does_not_post_again()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        sx.EndAfter(5);
        t.Sx.Update(sx);

        var first = t.Sx.GenerateInstances(D(2024, 2, 10));       // 1 Jan, 1 Feb
        var second = t.Sx.GenerateInstances(D(2024, 2, 10));
        Assert.Empty(first.Apply().Errors);
        Assert.Equal(2, t.Book.Transactions.Count());
        Assert.Equal(3, sx.RemainingOccurrences);
        Assert.True(second.Groups[0].IsStale);
        Assert.False(first.Groups[0].IsStale);

        var again = second.Apply();
        Assert.Empty(again.CreatedTransactionIds);
        Assert.Equal(2, again.StaleInstances.Count);
        Assert.Equal(2, again.Errors.Count);
        Assert.Equal(2, t.Book.Transactions.Count());
        Assert.Equal(3, sx.RemainingOccurrences);
        Assert.Equal(2, sx.InstanceCount);
        Assert.Equal(D(2024, 2, 1), sx.LastOccurrence);

        // ignoring or postponing in the stale model is refused as well
        var third = t.Sx.GenerateInstances(D(2024, 3, 1));
        var fourth = t.Sx.GenerateInstances(D(2024, 3, 1));
        third.ChangeState(third.AllInstances.Single(), SxInstanceState.Postponed);
        third.Apply();
        fourth.ChangeState(fourth.AllInstances.Single(), SxInstanceState.Ignored);
        Assert.Single(fourth.Apply().StaleInstances);
        Assert.Equal(2, sx.RemainingOccurrences);
        Assert.Single(sx.Deferred);
    }

    [Fact]
    public void A_postponed_instance_is_created_only_once_across_models()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        var model = t.Sx.GenerateInstances(D(2024, 1, 10));
        model.ChangeState(model.AllInstances.Single(), SxInstanceState.Postponed);
        model.Apply();
        Assert.Single(sx.Deferred);

        var a = t.Sx.GenerateInstances(D(2024, 1, 10));
        var b = t.Sx.GenerateInstances(D(2024, 1, 10));
        a.ChangeState(a.AllInstances.Single(), SxInstanceState.ToCreate);
        b.ChangeState(b.AllInstances.Single(), SxInstanceState.ToCreate);
        Assert.Single(a.Apply().CreatedTransactionIds);
        Assert.Empty(sx.Deferred);

        var result = b.Apply();
        Assert.Empty(result.CreatedTransactionIds);
        Assert.Single(result.StaleInstances);
        Assert.Single(t.Book.Transactions);
    }

    [Fact]
    public void One_model_can_still_be_applied_in_several_steps()
    {
        var t = new TestBook();
        var sx = t.Sx.Create("Var", D(2024, 1, 1), Recurrence.Create(1, PeriodType.Month, D(2024, 1, 1)),
            new TemplateTransaction { Description = "Var" }.Debit(t.Food, "x").Credit(t.Bank, "x"));
        var model = t.Sx.GenerateInstances(D(2024, 2, 10));
        var instances = model.AllInstances.ToList();
        instances[1].SetVariable("x", 5);
        var step1 = model.Apply();                    // January fails (unbound), February is created
        Assert.Single(step1.CreatedTransactionIds);
        Assert.Empty(step1.StaleInstances);
        instances[0].SetVariable("x", 7);
        var step2 = model.Apply();
        Assert.Empty(step2.Errors);
        Assert.Single(step2.CreatedTransactionIds);
        Assert.Equal(2, sx.InstanceCount);
        Assert.Equal(D(2024, 2, 1), sx.LastOccurrence);
    }

    [Theory]
    // start on Saturday 15 June 2024 and on Sunday 16 June 2024: first occurrence Friday 14 June
    [InlineData(PeriodType.Month, 15, "2024-06-14", "2024-07-15")]
    [InlineData(PeriodType.Month, 16, "2024-06-14", "2024-07-16")]
    [InlineData(PeriodType.Year, 15, "2024-06-14", "2025-06-13")]       // 15 June 2025 is a Sunday
    [InlineData(PeriodType.Year, 16, "2024-06-14", "2025-06-16")]
    public void Start_on_a_weekend_with_back_adjustment_keeps_the_first_occurrence(PeriodType period, int day, string first, string second)
    {
        var t = new TestBook();
        var start = D(2024, 6, day);
        var sx = t.Sx.Create("Pay", start, Recurrence.Create(1, period, start, WeekendAdjust.Back),
            new TemplateTransaction { Description = "Pay" }.Debit(t.Rent, "10").Credit(t.Bank, "10"));
        Assert.Equal(DateOnly.ParseExact(first, "yyyy-MM-dd"), sx.GetNextInstance());
        var state = sx.Advance(sx.CreateTemporalState());
        Assert.Equal(DateOnly.ParseExact(second, "yyyy-MM-dd"), sx.GetNextInstance(state));

        // it is generated and, once created, not offered again
        var model = t.Sx.GenerateInstances(D(2024, 6, 30));
        Assert.Equal(DateOnly.ParseExact(first, "yyyy-MM-dd"), model.AllInstances.Single().Date);
        Assert.Empty(model.Apply().Errors);
        Assert.Equal(DateOnly.ParseExact(second, "yyyy-MM-dd"), sx.GetNextInstance());
        Assert.Empty(t.Sx.GenerateInstances(D(2024, 6, 30)).AllInstances);
    }

    [Theory]
    [InlineData(29, "2024-06-28", "2024-07-31")]      // Saturday 29 June: month end is Sunday 30 June -> Friday 28
    [InlineData(30, "2024-06-28", "2024-07-31")]
    public void End_of_month_start_on_a_weekend_with_back_adjustment_keeps_the_first_occurrence(int day, string first, string second)
    {
        var t = new TestBook();
        var start = D(2024, 6, day);
        var sx = t.Sx.Create("Pay", start, Recurrence.Create(1, PeriodType.EndOfMonth, start, WeekendAdjust.Back),
            new TemplateTransaction { Description = "Pay" }.Debit(t.Rent, "10").Credit(t.Bank, "10"));
        Assert.Equal(new[] { DateOnly.ParseExact(first, "yyyy-MM-dd"), DateOnly.ParseExact(second, "yyyy-MM-dd") },
            sx.GetOccurrences(D(2024, 6, 1), D(2024, 7, 31)).ToArray());
    }

    [Fact]
    public void Weekend_start_first_occurrence_respects_validation_upcoming_and_real_earlier_dates()
    {
        var t = new TestBook();
        var start = D(2024, 6, 15);                                           // Saturday
        var sx = t.Sx.Create("Pay", start, Recurrence.Create(1, PeriodType.Month, start, WeekendAdjust.Back),
            new TemplateTransaction { Description = "Pay" }.Debit(t.Rent, "10").Credit(t.Bank, "10"));
        sx.EndOnDate(D(2024, 6, 20));
        t.Sx.Update(sx);
        Assert.DoesNotContain(t.Sx.Validate(sx), i => i.Code == SxIssueCode.NeverRuns);
        Assert.Equal(new[] { D(2024, 6, 14) }, t.Sx.GetUpcoming(D(2024, 6, 1), D(2024, 12, 31)).Select(o => o.Date).ToArray());

        // a recurrence whose own (unadjusted) date is before the start date is not pulled in:
        // monthly on the 14th from January, scheduled transaction starting Saturday 15 June
        var other = t.Sx.Create("Other", start, Recurrence.Create(1, PeriodType.Month, D(2024, 1, 14), WeekendAdjust.Back),
            new TemplateTransaction { Description = "Other" }.Debit(t.Rent, "10").Credit(t.Bank, "10"));
        Assert.Equal(D(2024, 7, 12), other.GetNextInstance());                  // 14 July 2024 is a Sunday

        // a later start in the middle of a running recurrence: Saturday 14 September 2024
        var late = t.Sx.Create("Late", D(2024, 9, 14), Recurrence.Create(1, PeriodType.Month, D(2024, 1, 14), WeekendAdjust.Back),
            new TemplateTransaction { Description = "Late" }.Debit(t.Rent, "10").Credit(t.Bank, "10"));
        Assert.Equal(D(2024, 9, 13), late.GetNextInstance());
    }

    [Fact]
    public void Start_date_moved_past_the_end_date_is_rejected_on_update_and_never_breaks_loading()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        sx.EndOnDate(D(2024, 1, 31));
        t.Sx.Update(sx);

        sx.StartDate = D(2024, 3, 1);
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => t.Sx.Update(sx)).Code);
        Assert.Contains(t.Sx.Validate(sx), i => i.Code == SxIssueCode.InvalidEnd);

        // even if the inconsistent entity reaches the file, the book loads and the problem is reported
        string json = BookSerializer.Serialize(t.Book);
        var loaded = BookSerializer.Deserialize(json, t.Clock);
        var service = new ScheduledTransactionService(loaded);
        var sx2 = service.Find(sx.Id)!;
        Assert.Equal(D(2024, 3, 1), sx2.StartDate);
        Assert.Equal(D(2024, 1, 31), sx2.EndDate);
        Assert.Contains(service.Validate(sx2), i => i.Code == SxIssueCode.InvalidEnd);

        // start and end can be edited in either order, then saved
        sx.EndDate = D(2024, 12, 31);
        t.Sx.Update(sx);
        var fresh = t.Sx.NewWithDefaults("Bad");
        fresh.StartDate = D(2024, 5, 1);
        fresh.EndDate = D(2024, 4, 1);
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => t.Sx.Add(fresh)).Code);
        Assert.Null(t.Sx.FindByName("Bad"));
    }

    [Fact]
    public void Read_only_book_rejects_service_edits_before_anything_changes()
    {
        var t = new TestBook();
        var sx = t.AddRent();
        sx.Schedule[0] = new Recurrence { Period = PeriodType.Once, Multiplier = 7, Start = D(2024, 1, 1) };   // not normalised
        var budget = t.Budgets.Create("B");
        t.Budgets.SetValue(budget, t.Food, 0, 100);
        t.Budgets.SetNote(budget, t.Food, 0, "n");
        t.Budgets.SetDefault(budget);
        var defaults = t.Sx.Defaults;
        t.Book.IsReadOnly = true;

        static void ReadOnly(Action a) => Assert.Equal(ErrorCode.ReadOnly, Assert.Throws<AccountingException>(a).Code);
        ReadOnly(() => t.Budgets.SetValue(budget, t.Food, 0, 5));
        ReadOnly(() => t.Budgets.SetDisplayValue(budget, t.Food, 1, 5));
        ReadOnly(() => t.Budgets.SetNote(budget, t.Food, 0, "changed"));
        ReadOnly(() => t.Budgets.EstimateFromHistory(budget, new[] { t.Food }, D(2023, 1, 1)));
        ReadOnly(() => t.Budgets.ApplyToAllPeriods(budget, new[] { t.Food }, BudgetBulkAction.Replace, 9));
        ReadOnly(() => t.Budgets.SetDefault(null));
        ReadOnly(() => t.Budgets.Delete(budget));
        ReadOnly(() => t.Sx.Update(sx));
        ReadOnly(() => t.Sx.Delete(sx));
        ReadOnly(() => t.Sx.Add(t.Sx.NewWithDefaults("New")));
        ReadOnly(() => t.Sx.Defaults = new SxDefaults { AutoCreate = true });

        Assert.Equal(new Rational(100), budget.GetValue(t.Food.Id, 0));
        Assert.False(budget.IsValueSet(t.Food.Id, 1));
        Assert.Equal("n", budget.GetNote(t.Food.Id, 0));
        Assert.Single(budget.Entries);
        Assert.Equal(budget.Id, t.Budgets.GetDefault()!.Id);
        Assert.Single(t.Budgets.All);
        Assert.Equal(7, sx.Schedule[0].Multiplier);
        Assert.Single(t.Sx.All);
        Assert.Equal(defaults, t.Sx.Defaults);
    }
}
