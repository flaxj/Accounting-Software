using AccountingSoftware.Core;

namespace AccountingSoftware.Core.Tests;

public class PriceDbTests
{
    private static DateTimeOffset T(int month, int day, int hour = 12) => new(2026, month, day, hour, 0, 0, TimeSpan.Zero);

    private static (Book book, Commodity usd, Commodity eur, Commodity gbp, Commodity acme) Setup()
    {
        var book = new Book(new ManualClock(2026, 6, 15));
        var c = book.Commodities;
        return (book, c.Currency("USD"), c.Currency("EUR"), c.Currency("GBP"), c.Add("NYSE", "ACME", "Acme", 10000));
    }

    [Fact]
    public void Latest_and_bidirectional_lookup()
    {
        var (book, usd, eur, _, _) = Setup();
        var db = book.Prices;
        Assert.Null(db.LookupLatest(eur, usd));
        var p1 = db.Add(eur, usd, T(1, 1), 1.10m)!;
        var p2 = db.Add(usd, eur, T(2, 1), 0.80m)!;   // stored in the reverse direction
        Assert.Same(p2, db.LookupLatest(eur, usd));
        Assert.Same(p2, db.LookupLatest(usd, eur));
        Assert.Equal(new[] { p1 }, db.GetPrices(eur, usd));    // forward only
        Assert.True(db.HasPrices(eur) && db.HasPrices(usd, eur) && !db.HasPrices(usd, usd));
        Assert.Equal(new Rational(5, 4), db.GetRate(eur, usd)); // 1 / 0.80, reduced
        Assert.Equal(new Rational(4, 5), db.GetRate(usd, eur));
        Assert.Equal(Rational.One, db.GetRate(usd, usd));
        var inv = p1.Invert();
        Assert.Equal(PriceSource.Temporary, inv.Source);
        Assert.Same(usd, inv.Commodity);
        Assert.Equal(new Rational(10, 11), inv.Value);
        Fx.Throws(ErrorCode.InvalidArgument, () => db.Add(inv));
    }

    [Fact]
    public void Nearest_in_time_rules()
    {
        var (book, usd, eur, _, _) = Setup();
        var db = book.Prices;
        var jan = db.Add(eur, usd, T(1, 10), 1.10m)!;
        var mar = db.Add(eur, usd, T(3, 10), 1.20m)!;
        Assert.Same(jan, db.LookupNearestInTime(eur, usd, T(1, 20)));
        Assert.Same(mar, db.LookupNearestInTime(eur, usd, T(3, 1)));
        Assert.Same(mar, db.LookupNearestInTime(eur, usd, T(12, 1)));
        Assert.Same(jan, db.LookupNearestInTime(eur, usd, new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero))); // before the first: oldest
        var mid = jan.Time + (mar.Time - jan.Time) / 2;
        Assert.Same(jan, db.LookupNearestInTime(eur, usd, mid));                                                   // tie: the older price
        Assert.Null(db.LookupNearestBefore(eur, usd, T(1, 1)));
        Assert.Same(jan, db.LookupNearestBefore(eur, usd, T(3, 9)));
        Assert.Same(mar, db.LookupNearestBefore(eur, usd, mar.Time));
        Assert.Same(mar, db.LookupDay(eur, usd, T(3, 10, 23)));
        Assert.Null(db.LookupDay(eur, usd, T(3, 11, 1)));
        Assert.Equal(Fx.R(1.10m), db.GetRate(eur, usd, PriceLookup.NearestBefore, T(2, 1)));
        Assert.True(db.GetRate(eur, usd, PriceLookup.NearestBefore, T(1, 1)).IsZero);
    }

    [Fact]
    public void Same_day_price_replaced_by_equal_or_better_source()
    {
        var (book, usd, eur, _, _) = Setup();
        var db = book.Prices;
        var user = db.Add(eur, usd, T(5, 1, 9), 1.10m, PriceSource.UserPrice)!;
        Assert.Null(db.Add(eur, usd, T(5, 1, 15), 1.30m, PriceSource.SplitRegister));           // worse source: rejected
        Assert.Same(user, db.LookupLatest(eur, usd));
        var again = db.Add(eur, usd, T(5, 1, 16), 1.12m, PriceSource.UserPrice)!;               // equal: replaces
        Assert.Equal(new[] { again }, db.GetPrices(eur, usd));
        var quote = db.Add(usd, eur, T(5, 1, 17), 0.9m, PriceSource.Quote)!;                    // better, reverse direction: replaces too
        Assert.Empty(db.GetPrices(eur, usd));
        Assert.Equal(new[] { quote }, db.All);
        Assert.NotNull(db.Add(eur, usd, T(5, 2, 9), 1.15m, PriceSource.SplitRegister));         // another day is independent

        db.BulkUpdate = true;
        Assert.NotNull(db.Add(eur, usd, T(5, 2, 10), 1.16m, PriceSource.Invoice));              // checks skipped while loading
        db.BulkUpdate = false;
        Assert.Equal(3, db.All.Count());
        Assert.True(db.Remove(quote));
        Assert.False(db.Remove(quote));
    }

    [Fact]
    public void Conversion_rounds_bankers_to_target_fraction()
    {
        var (book, usd, eur, _, acme) = Setup();
        var db = book.Prices;
        db.Add(eur, usd, T(1, 1), 1.25m);
        Assert.Equal(Fx.R(1.12m), db.Convert(0.90m, eur, usd));     // 1.125 -> ties to even
        Assert.Equal(Fx.R(1.14m), db.Convert(0.91m, eur, usd));     // 1.1375
        Assert.Equal(Fx.R(1.38m), db.Convert(1.10m, eur, usd));     // 1.375 -> even is 8
        Assert.Equal(new System.Numerics.BigInteger(100), db.Convert(0.90m, eur, usd).Denominator);
        Assert.Equal(Fx.R(80), db.Convert(100, usd, eur));
        Assert.Equal(Fx.R(5), db.Convert(5, usd, usd));
        Assert.True(db.Convert(0, eur, acme).IsZero);
        Assert.True(db.Convert(10, eur, acme).IsZero);              // no price: zero
        Assert.False(db.TryConvert(10, eur, acme, out _));
        Assert.True(db.TryConvert(0, eur, acme, out _));
    }

    [Fact]
    public void Indirect_rate_through_one_intermediate()
    {
        var (book, usd, eur, gbp, acme) = Setup();
        var db = book.Prices;
        db.Add(acme, usd, T(1, 1), 50);          // 1 ACME = 50 USD
        db.Add(eur, usd, T(1, 1), 1.25m);        // 1 EUR = 1.25 USD
        Assert.Equal(new Rational(40), db.GetRate(acme, eur));          // both quoted in USD
        Assert.Equal(new Rational(1, 40), db.GetRate(eur, acme));
        db.Add(usd, gbp, T(1, 1), 0.8m);         // 1 USD = 0.8 GBP (mixed orientation)
        Assert.Equal(new Rational(40), db.GetRate(acme, gbp));
        Assert.Equal(Fx.R(1), db.GetRate(eur, gbp));
        Assert.Equal(Fx.R(4000.00m), db.Convert(100, acme, eur));
        var chf = book.Commodities.Currency("CHF");
        Assert.True(db.GetRate(acme, chf).IsZero);
        db.Add(gbp, chf, T(1, 1), 1.1m);
        Assert.True(db.GetRate(acme, chf).IsZero); // two hops are not attempted
        Assert.Equal(3, db.LookupAnyCurrency(usd).Count);
    }

    [Fact]
    public void Remove_old_prices_with_thinning()
    {
        var (book, usd, eur, _, acme) = Setup();
        var db = book.Prices;
        for (int day = 1; day <= 28; day++) db.Add(eur, usd, T(1, day), 1 + day / 100m, PriceSource.Quote);
        db.Add(eur, usd, T(2, 3), 1.5m, PriceSource.UserPrice);
        db.Add(acme, usd, T(1, 5), 10, PriceSource.Quote);
        var cutoff = T(3, 1);

        Assert.Equal(0, db.RemoveOldPrices(new[] { eur }, cutoff, PriceRemoveSource.App, PriceRemoveKeep.None));
        int removed = db.RemoveOldPrices(new[] { eur }, cutoff, PriceRemoveSource.Quote, PriceRemoveKeep.LastWeekly);
        // January 2026: ISO weeks 1 (Jan 1-4), 2, 3, 4, 5 (26-28) => 5 kept of 28
        Assert.Equal(23, removed);
        Assert.Equal(5 + 1, db.GetPrices(eur, usd).Count);
        Assert.Single(db.GetPrices(acme, usd));
        Assert.Equal(4, db.RemoveOldPrices(new[] { eur }, cutoff, PriceRemoveSource.Quote, PriceRemoveKeep.LastMonthly));
        Assert.Equal(1, db.RemoveOldPrices(new[] { eur }, cutoff, PriceRemoveSource.Quote | PriceRemoveSource.User, PriceRemoveKeep.LastPeriod));
        // the newest price of the period (3 Feb) is the survivor, so only ACME's 5 Jan quote is left to remove
        Assert.Equal(Fx.R(1.5m), Assert.Single(db.GetPrices(eur, usd)).Value);
        Assert.Equal(1, db.RemoveOldPrices(new[] { eur, acme }, T(1, 6), PriceRemoveSource.Quote, PriceRemoveKeep.None));
        Assert.Contains(book.Journal.Entries, e => e.Category == "prices.pruned");
    }
}

public class QueryTests
{
    private static Fx Data()
    {
        var f = new Fx();
        f.Book.Transfer(Fx.D(6, 1), "Supermarket", f.Bank, f.Food, 80);
        f.Book.Transfer(Fx.D(6, 2), "Salary June", f.Salary, f.Bank, 3000);
        var t = f.Book.NewTransaction(f.Usd, Fx.D(6, 3), "Restaurant");
        t.Num = "1001"; t.Notes = "team lunch";
        t.AddSplit(f.Food, 45, 45, "lunch", "Meal"); t.AddSplit(f.Card, -45);
        t.Commit();
        f.Book.Transfer(Fx.D(6, 4), "ATM", f.Bank, f.Cash, 200).FindSplit(f.Bank)!.SetReconcileState(ReconcileState.Cleared);
        f.Book.CurrentUser = "bob";
        f.Book.Transfer(Fx.D(6, 5), "Card payment", f.Bank, f.Card, 45).Void("mistake");
        return f;
    }

    [Fact]
    public void Account_matching_modes()
    {
        var f = Data();
        var q = f.Book.Query();
        Assert.Equal(4, q.InAccount(f.Bank).Run(f.Book).Count);
        Assert.Equal(5, q.InAccount(f.Assets, includeDescendants: true).Run(f.Book).Count);
        Assert.Equal(new[] { "ATM" }, q.InAccounts(new[] { f.Bank, f.Cash }, AccountMatch.All).RunTransactions(f.Book).Select(t => t.Description));
        Assert.Equal(new[] { "Restaurant" }, q.InAccounts(new[] { f.Bank }, AccountMatch.None).RunTransactions(f.Book).Select(t => t.Description));
    }

    [Fact]
    public void Date_text_numeric_and_state_terms()
    {
        var f = Data();
        var q = SplitQuery.All;
        Assert.Equal(new[] { "Salary June", "Restaurant" }, q.PostedBetween(Fx.D(6, 2), Fx.D(6, 3)).RunTransactions(f.Book).Select(t => t.Description));
        Assert.Equal(2, q.PostedOn(Fx.D(6, 1)).Run(f.Book).Count);
        Assert.Equal(2, q.PostedBetween(null, Fx.D(6, 1)).Run(f.Book).Count);
        Assert.Single(q.DescriptionContains("super").RunTransactions(f.Book));
        Assert.Empty(q.DescriptionContains("super", ignoreCase: false).RunTransactions(f.Book));
        Assert.Single(q.MemoContains("lunch").Run(f.Book));
        Assert.Single(q.ActionContains("meal").Run(f.Book));
        Assert.Single(q.NumContains("100").RunTransactions(f.Book));
        Assert.Single(q.NotesContain("team").RunTransactions(f.Book));
        Assert.Equal(new[] { "Salary June" }, q.Value(CompareOp.GreaterThan, 1000).RunTransactions(f.Book).Select(t => t.Description));
        Assert.Single(q.Amount(CompareOp.Equal, 45).Run(f.Book));
        Assert.Single(q.Amount(CompareOp.Equal, 45, SignMatch.Credit).Run(f.Book));
        Assert.Equal(2, q.Amount(CompareOp.GreaterOrEqual, 200, SignMatch.Debit).Run(f.Book).Count);
        Assert.Single(q.State(ReconcileFlags.Cleared).Run(f.Book));
        Assert.Equal(2, q.State(ReconcileFlags.Voided).Run(f.Book).Count);
        Assert.Equal(3, q.State(ReconcileFlags.Cleared | ReconcileFlags.Voided).Run(f.Book).Count);
        Assert.Equal(10, q.State(ReconcileFlags.All).Run(f.Book).Count);
        Assert.Equal(new[] { "Card payment" }, q.Voided().RunTransactions(f.Book).Select(t => t.Description));
        Assert.Equal(new[] { "Card payment" }, q.EnteredBy("bob").RunTransactions(f.Book).Select(t => t.Description));
        Assert.Equal(10, q.Balanced().Run(f.Book).Count);
        Assert.Empty(q.Closing().Run(f.Book));
    }

    [Fact]
    public void Boolean_combinators_ordering_and_limit()
    {
        var f = Data();
        var food = SplitQuery.All.InAccount(f.Food);
        var june3 = SplitQuery.All.PostedOn(Fx.D(6, 3));
        Assert.Single(food.And(june3).Run(f.Book));
        Assert.Equal(3, food.Or(june3).Run(f.Book).Count);
        Assert.Equal(2, food.Xor(june3).Run(f.Book).Count);
        Assert.Equal(9, food.Nand(june3).Run(f.Book).Count);
        Assert.Equal(7, food.Nor(june3).Run(f.Book).Count);
        Assert.Equal(8, food.Not().Run(f.Book).Count);
        Assert.Equal(2, SplitQuery.All.Where(s => s.Account == f.Card).Run(f.Book).Count);
        Assert.True(food.Matches(f.Food.Splits[0]));

        var biggest = SplitQuery.All.OrderBy((a, b) => b.Value.CompareTo(a.Value)).Take(1).Run(f.Book);
        Assert.Equal(Fx.R(3000), biggest.Single().Value);
        var firstThree = SplitQuery.All.Take(3).Run(f.Book);
        Assert.Equal(3, firstThree.Count);
        Assert.Equal(Fx.D(6, 1), firstThree[0].Transaction.PostedDate);

        // plain LINQ works too
        var perAccount = f.Book.Splits.Where(s => !s.Transaction.IsVoided).GroupBy(s => s.Account!).ToDictionary(g => g.Key, g => g.Aggregate(Rational.Zero, (a, s) => a + s.Amount));
        Assert.Equal(Fx.R(125), perAccount[f.Food]);
    }
}

public class ScrubTests
{
    [Fact]
    public void Clean_book_has_no_findings()
    {
        var f = new Fx();
        f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Food, 10);
        var report = Scrubber.Run(f.Book);
        Assert.True(report.DryRun);
        Assert.Empty(report.Findings);
        Assert.True(report.IsClean);
    }

    [Fact]
    public void Dry_run_reports_and_real_run_fixes_unbalanced_and_orphans()
    {
        var f = new Fx();
        f.Book.AutoScrub = false;
        var lone = f.Book.NewTransaction(f.Usd, Fx.D(6, 1), "lone");
        lone.AddSplit(f.Food, 30);
        lone.Commit();
        var orphan = f.Book.NewTransaction(f.Usd, Fx.D(6, 2), "orphan");
        orphan.AddSplit(null, 5); orphan.AddSplit(f.Bank, -5);
        orphan.Commit();
        var mismatch = f.Book.NewTransaction(f.Usd, Fx.D(6, 3), "mismatch");
        mismatch.AddSplit(f.Food, 7, 9); mismatch.AddSplit(f.Bank, -9);
        mismatch.Commit();
        f.Book.AutoScrub = true;
        int journalBefore = f.Book.Journal.Entries.Count;

        var dry = Scrubber.Run(f.Book, dryRun: true);
        Assert.Equal(new[] { ScrubFindingKind.UnbalancedTransaction, ScrubFindingKind.OrphanSplit, ScrubFindingKind.AmountValueMismatch }, dry.Findings.Select(x => x.Kind));
        Assert.All(dry.Findings, x => { Assert.True(x.Fixable); Assert.False(x.Fixed); Assert.Equal(ScrubSeverity.Error, x.Severity); });
        Assert.Equal(lone.Id, dry.Findings[0].TransactionId);
        Assert.False(dry.IsClean);
        Assert.Equal(0, dry.FixedCount);
        Assert.Equal(journalBefore, f.Book.Journal.Entries.Count);       // nothing changed
        Assert.False(lone.IsBalanced);
        Assert.Null(f.Book.FindAccountByFullName("Imbalance-USD"));

        f.Book.CurrentUser = "auditor";
        var progress = new List<double>();
        var real = Scrubber.Run(f.Book, dryRun: false, progress: new SyncProgress(progress));
        Assert.Equal(3, real.FixedCount);
        Assert.True(lone.IsBalanced);
        Assert.Equal(Fx.R(-30), f.Book.FindAccountByFullName("Imbalance-USD")!.Balance);
        Assert.Equal(Fx.R(5), f.Book.FindAccountByFullName("Orphan-USD")!.Balance);
        Assert.Equal(Fx.R(9), mismatch.FindSplit(f.Food)!.Amount);
        Assert.Equal("auditor", lone.ModifiedBy);
        Assert.Equal("alice", lone.EnteredBy);
        Assert.Equal(1.0, progress[^1]);
        Assert.Empty(Scrubber.Run(f.Book).Findings);
        Assert.Contains(f.Book.Journal.Entries, e => e.Kind == JournalKind.Commit && e.Message == "scrub" && e.User == "auditor");
    }

    private sealed class SyncProgress(List<double> sink) : IProgress<double> { public void Report(double value) => sink.Add(value); }

    [Fact]
    public void Scope_and_cancellation()
    {
        var f = new Fx();
        f.Book.AutoScrub = false;
        var a = f.Book.NewTransaction(f.Usd, Fx.D(6, 1), "a"); a.AddSplit(f.Food, 1); a.Commit();
        var b = f.Book.NewTransaction(f.Usd, Fx.D(6, 2), "b"); b.AddSplit(f.Cash, 1); b.Commit();
        f.Book.AutoScrub = true;
        var scoped = Scrubber.Run(f.Book, scope: f.Assets);
        Assert.Equal(b.Id, scoped.Findings.Single().TransactionId);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var aborted = Scrubber.Run(f.Book, cancellation: cts.Token);
        Assert.True(aborted.Aborted);
        Assert.Empty(aborted.Findings);
    }

    [Fact]
    public void Structural_findings_are_reported()
    {
        var f = new Fx();
        f.Bank.Placeholder = true;
        f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Food, 10);
        f.Book.CreateAccount("Food", AccountType.Expense, parent: f.Expenses);     // duplicate sibling name
        f.Book.AccountSeparator = "/";
        f.Book.CreateAccount("Odd:Name", AccountType.Asset);
        f.Book.AccountSeparator = ":";
        var kinds = Scrubber.Run(f.Book).Findings.ToDictionary(x => x.Kind);
        Assert.Equal(ScrubSeverity.Info, kinds[ScrubFindingKind.PostingToPlaceholder].Severity);
        Assert.Equal(f.Bank.Id, kinds[ScrubFindingKind.PostingToPlaceholder].AccountId);
        Assert.True(kinds.ContainsKey(ScrubFindingKind.DuplicateSiblingName));
        Assert.True(kinds.ContainsKey(ScrubFindingKind.AccountNameContainsSeparator));
        Assert.All(kinds.Values, x => Assert.False(x.Fixable));
        Assert.Equal(3, kinds.Count);
    }

    [Fact]
    public void Currency_scrub_picks_most_common_currency()
    {
        var f = new Fx();
        var acme = f.Book.Commodities.Add("NYSE", "ACME", "Acme", 10000);
        var stock = f.Book.CreateAccount("ACME", AccountType.Stock, acme, f.Assets);
        f.Book.AutoScrub = false;
        var t = f.Book.NewTransaction(acme, Fx.D(6, 1), "bad currency");
        t.AddSplit(stock, 10, 500); t.AddSplit(f.Bank, -500, -500);
        t.Commit();
        f.Book.AutoScrub = true;
        Assert.Contains(Scrubber.CheckTransaction(t), x => x.Kind == ScrubFindingKind.NonCurrencyTransactionCurrency);
        var report = Scrubber.Run(f.Book, dryRun: false);
        Assert.True(report.FixedCount >= 1);
        Assert.Same(f.Usd, t.Currency);
        Assert.Equal(Fx.R(-500), t.FindSplit(f.Bank)!.Value);
        Assert.Equal(new System.Numerics.BigInteger(100), t.FindSplit(f.Bank)!.Value.Denominator);
        Assert.True(t.IsBalanced);
        Assert.Empty(Scrubber.Run(f.Book).Findings);
    }

    [Fact]
    public void Deleting_a_reversal_leaves_no_dangling_link()
    {
        var f = new Fx();
        var t = f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Food, 10);
        var r = t.Reverse();
        r.Delete();
        Assert.Null(t.ReversedBy);
        Assert.Empty(Scrubber.Run(f.Book).Findings);
    }
}
