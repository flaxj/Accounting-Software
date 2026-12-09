using AccountingSoftware.Core;

namespace AccountingSoftware.Scheduling.Tests;

public class PersistenceTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    [Fact]
    public void Module_registration_is_idempotent_and_attaches_to_books()
    {
        SchedulingModule.Register();
        SchedulingModule.Register();
        Assert.Equal(typeof(ScheduledTransaction), BookSerializer.GetModuleType(SchedulingModule.ScheduledTransactionDiscriminator));
        Assert.Equal(SchedulingModule.BudgetDiscriminator, BookSerializer.GetDiscriminator(typeof(Budget)));
        var book = new Book(new ManualClock(2024, 3, 15));
        Assert.Contains(SchedulingModule.ModuleKey, book.AttachedModules);
    }

    [Fact]
    public void Scheduled_transactions_and_budgets_round_trip_through_the_book_file()
    {
        var t = new TestBook();

        // a scheduled transaction with everything set, part-way through its life
        var sx = t.AddRent();
        sx.Schedule.Add(Recurrence.Create(2, PeriodType.Month, D(2024, 1, 15), WeekendAdjust.Back));
        sx.Templates[0].Num = "R";
        sx.Templates[0].Notes = "note";
        sx.Templates[0].Currency = "CURRENCY::USD";
        sx.Templates[0].Splits[0].Action = "act";
        sx.Templates.Add(new TemplateTransaction { Description = "Variable part" }.Debit(t.Food, "x * 1.5").Credit(t.Bank, "x * 1.5"));
        sx.EndAfter(10);
        sx.AutoCreate = false;
        sx.AdvanceCreateDays = 3;
        sx.AdvanceRemindDays = 7;
        t.Sx.Update(sx);

        var model = t.Sx.GenerateInstances(D(2024, 2, 1));
        var instances = model.AllInstances.ToList();       // 1 Jan, 15 Jan, 1 Feb
        Assert.Equal(new[] { D(2024, 1, 1), D(2024, 1, 15), D(2024, 2, 1) }, instances.Where(i => i.State == SxInstanceState.ToCreate).Select(i => i.Date).ToArray());
        model.ChangeState(instances[0], SxInstanceState.Postponed);
        model.ChangeState(instances[1], SxInstanceState.Ignored);
        instances[2].SetVariable("x", 10);
        foreach (var reminder in instances.Skip(3).ToList()) Assert.Equal(SxInstanceState.Reminder, reminder.State);
        var applied = model.Apply();
        Assert.Empty(applied.Errors);
        Assert.Equal(2, applied.CreatedTransactionIds.Count);

        var endsOnDate = t.AddRent("Ends");
        endsOnDate.EndOnDate(D(2024, 12, 31));
        endsOnDate.Enabled = false;
        endsOnDate.AutoCreate = true;
        endsOnDate.AutoCreateNotify = true;
        t.Sx.Update(endsOnDate);
        t.Sx.Defaults = new SxDefaults { AutoCreate = true, AdvanceRemindDays = 4 };

        // a budget with values, notes and a non-default recurrence
        var budget = t.Budgets.Create("Household", Recurrence.Create(3, PeriodType.Month, D(2024, 1, 1)), 8, "quarterly");
        t.Budgets.SetValue(budget, t.Food, 0, Rational.Parse("250.25"));
        t.Budgets.SetValue(budget, t.Salary, 7, new Rational(-10000, 3));
        t.Budgets.SetValue(budget, t.Rent, 2, 0);
        t.Budgets.SetNote(budget, t.Food, 0, "groceries");
        t.Budgets.SetNote(budget, t.Rent, 5, "note only");
        var other = t.Budgets.Create("Other");
        t.Budgets.SetDefault(other);

        string json = BookSerializer.Serialize(t.Book);
        Assert.Contains("sched.sx", json);
        Assert.Contains("sched.budget", json);
        var loaded = BookSerializer.Deserialize(json, t.Clock);

        var sxService = new ScheduledTransactionService(loaded);
        Assert.Equal(2, sxService.All.Count);
        var sx2 = sxService.Find(sx.Id)!;
        Assert.Equal("Rent", sx2.Name);
        Assert.Equal(sx.Schedule, sx2.Schedule);
        Assert.Equal(D(2024, 1, 1), sx2.StartDate);
        Assert.Null(sx2.EndDate);
        Assert.Equal(D(2024, 2, 1), sx2.LastOccurrence);
        Assert.Equal(10, sx2.TotalOccurrences);
        Assert.Equal(7, sx2.RemainingOccurrences);
        Assert.Equal(3, sx2.InstanceCount);
        Assert.True(sx2.Enabled);
        Assert.False(sx2.AutoCreate);
        Assert.Equal(3, sx2.AdvanceCreateDays);
        Assert.Equal(7, sx2.AdvanceRemindDays);
        Assert.Equal(sx.Deferred, sx2.Deferred);
        Assert.Equal(new SxTemporalState(null, 10, 0), sx2.Deferred.Single());
        Assert.Equal("alice", sx2.EnteredBy);
        Assert.Equal(sx.EnteredAt, sx2.EnteredAt);

        Assert.Equal(2, sx2.Templates.Count);
        var template = sx2.Templates[0];
        Assert.Equal(("Rent", "R", "note", "CURRENCY::USD"), (template.Description, template.Num, template.Notes, template.Currency));
        Assert.Equal(t.Rent.Id, template.Splits[0].AccountId);
        Assert.Equal(("rent", "act", "1000", ""), (template.Splits[0].Memo, template.Splits[0].Action, template.Splits[0].DebitFormula, template.Splits[0].CreditFormula));
        Assert.Equal("x * 1.5", sx2.Templates[1].Splits[1].CreditFormula);
        Assert.Equal(loaded.FindAccountByFullName("Assets:Bank")!.Id, sx2.Templates[1].Splits[1].AccountId);

        var ends2 = sxService.Find(endsOnDate.Id)!;
        Assert.Equal(D(2024, 12, 31), ends2.EndDate);
        Assert.Equal(SxEndType.OnDate, ends2.EndType);
        Assert.False(ends2.Enabled);
        Assert.True(ends2.AutoCreate);
        Assert.True(ends2.AutoCreateNotify);
        Assert.Equal(new SxDefaults { AutoCreate = true, AdvanceRemindDays = 4 }, sxService.Defaults);

        // generated transactions keep their link, and the loaded book continues where the original stopped
        Assert.Equal(2, sxService.GetCreatedTransactions(sx2).Count);
        var original = t.Sx.GenerateInstances().AllInstances.Select(i => (i.Date, i.State, i.SequenceNumber)).ToList();
        var reloaded = sxService.GenerateInstances().AllInstances.Select(i => (i.Date, i.State, i.SequenceNumber)).ToList();
        Assert.Equal(original, reloaded);
        Assert.Equal((D(2024, 1, 1), SxInstanceState.Postponed, 0), reloaded[0]);
        Assert.Contains((D(2024, 3, 1), SxInstanceState.ToCreate, 3), reloaded);

        var budgetService = new BudgetService(loaded);
        Assert.Equal(2, budgetService.All.Count);
        var budget2 = budgetService.Find(budget.Id)!;
        Assert.Equal(("Household", "quarterly", 8), (budget2.Name, budget2.Description, budget2.NumPeriods));
        Assert.Equal(budget.Recurrence, budget2.Recurrence);
        Assert.Equal(Rational.Parse("250.25"), budget2.GetValue(t.Food.Id, 0));
        Assert.Equal(new Rational(-10000, 3), budget2.GetValue(t.Salary.Id, 7));
        Assert.True(budget2.IsValueSet(t.Rent.Id, 2));
        Assert.Equal(Rational.Zero, budget2.GetValue(t.Rent.Id, 2));
        Assert.False(budget2.IsValueSet(t.Rent.Id, 5));
        Assert.Equal("groceries", budget2.GetNote(t.Food.Id, 0));
        Assert.Equal("note only", budget2.GetNote(t.Rent.Id, 5));
        Assert.Equal(budget.Entries.Count, budget2.Entries.Count);
        Assert.Equal((D(2025, 10, 1), D(2025, 12, 31)), budget2.GetPeriodBounds(7));
        Assert.Equal(other.Id, budgetService.GetDefault()!.Id);

        // the module's account hooks are active on the loaded book too
        Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => loaded.DeleteAccount(loaded.FindAccountByFullName("Expenses:Rent")!)).Code);

        // a second round trip is stable
        var again = BookSerializer.Deserialize(json, t.Clock);
        again.CurrentUser = "alice";
        Assert.Equal(json, BookSerializer.Serialize(again));
    }

    [Fact]
    public void Changes_are_attributed_and_mark_the_book_dirty()
    {
        var t = new TestBook();
        t.Book.MarkClean();
        var sx = t.AddRent();
        Assert.True(t.Book.IsDirty);
        t.Book.MarkClean();

        using (t.Book.ActAs("bob"))
        {
            t.Sx.GenerateInstances().Apply();
        }
        Assert.True(t.Book.IsDirty);
        Assert.Equal("bob", sx.ModifiedBy);
        Assert.All(t.Book.Transactions, x => Assert.Equal("bob", x.EnteredBy));

        t.Book.MarkClean();
        var budget = t.Book.Execute("carol", b => new BudgetService(b).Create("B"));
        Assert.Equal("carol", budget.EnteredBy);
        t.Book.Execute("dave", b => new BudgetService(b).SetValue(budget, t.Food, 0, 5));
        Assert.Equal("dave", budget.ModifiedBy);
        Assert.True(t.Book.IsDirty);
    }
}
