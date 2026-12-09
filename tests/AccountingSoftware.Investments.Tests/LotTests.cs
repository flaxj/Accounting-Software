using AccountingSoftware.Core;

namespace AccountingSoftware.Investments.Tests;

public class LotTests : InvestTestBase
{
    [Fact]
    public void default_lot_titles_count_up_per_account()
    {
        var a = Lots.CreateLot(Stock);
        var b = Lots.CreateLot(Stock);
        var c = Lots.CreateLot(Stock, "Vintage 2020", "notes");
        Assert.Equal("Lot 0", a.Title);
        Assert.Equal("Lot 1", b.Title);
        Assert.Equal("Vintage 2020", c.Title);
        Assert.Equal("notes", c.Notes);
        Assert.All(new[] { a, b, c }, l => Assert.Equal(InvestmentsModule.LotOwnerKind, l.OwnerKind));
        Assert.Equal(3, Lots.GetLots(Stock).Count);
        Assert.False(Lots.IsClosed(a));          // an empty lot is open
        Assert.True(Lots.GetBalance(a).IsZero);
    }

    [Fact]
    public void lots_of_other_modules_are_ignored_and_refused()
    {
        var foreign = Book.CreateLot(Stock, "Invoice 1", "business.invoice");
        Assert.Empty(Lots.GetLots(Stock));
        var s = RawTrade(D(1, 5), 10, 100);
        var e = Assert.Throws<AccountingException>(() => Lots.AssignToLot(s, foreign));
        Assert.Equal(ErrorCode.InvalidArgument, e.Code);
        Assert.Throws<AccountingException>(() => Lots.DeleteLot(foreign));
    }

    [Fact]
    public void account_has_trades_for_priced_accounts_and_foreign_currency_use()
    {
        Assert.True(Lots.AccountHasTrades(Stock));
        Assert.False(Lots.AccountHasTrades(Bank));
        var eur = Book.Commodities.Currency("EUR");
        var eurBank = Book.CreateAccount("Euro account", AccountType.Bank, eur, Bank.Parent);
        Assert.False(Lots.AccountHasTrades(eurBank));
        var t = Book.NewTransaction(Usd, D(1, 5), "fx");
        t.AddSplit(eurBank, 100, 110);
        t.AddSplit(Bank, -110);
        t.Commit();
        Assert.True(Lots.AccountHasTrades(eurBank));
    }

    [Fact]
    public void fifo_assigns_sale_to_earliest_lot_and_divides_it()
    {
        var buy1 = RawTrade(D(1, 5), 100, 1000);
        var buy2 = RawTrade(D(2, 5), 100, 1200);
        var sell = RawTrade(D(3, 5), -150, 2250);

        Assert.True(Lots.AssignLots(Stock));

        var lots = Lots.GetLots(Stock);
        Assert.Equal(2, lots.Count);
        Assert.Equal(lots[0].Id, buy1.LotId);
        Assert.Equal(lots[1].Id, buy2.LotId);
        Assert.True(Lots.IsClosed(lots[0]));
        Assert.False(Lots.IsClosed(lots[1]));
        Assert.Equal(R(50), Lots.GetBalance(lots[1]));

        // the sale was divided: -100 / -1500 stays in the original split, -50 / -750 is the new piece
        Assert.Equal(R(-100), sell.Amount);
        Assert.Equal(R(-1500), sell.Value);
        Assert.Equal(lots[0].Id, sell.LotId);
        var piece = sell.Transaction.Splits.Single(s => ReferenceEquals(s.Account, Stock) && !ReferenceEquals(s, sell));
        Assert.Equal(R(-50), piece.Amount);
        Assert.Equal(R(-750), piece.Value);
        Assert.Equal(lots[1].Id, piece.LotId);
        Assert.True(sell.Transaction.IsBalanced);
        Assert.Empty(Lots.GetUnassignedSplits(Stock));
        Assert.Equal(R(50), Stock.Balance);
    }

    [Fact]
    public void lifo_assigns_sale_to_latest_lot()
    {
        LotPolicies.Set(Stock, LotPolicyKind.Lifo);
        var buy1 = RawTrade(D(1, 5), 100, 1000);
        var buy2 = RawTrade(D(2, 5), 100, 1200);
        RawTrade(D(3, 5), -150, 2250);

        var report = Lots.ScrubAccount(Stock);

        var lot1 = Lots.GetLot(buy1)!;
        var lot2 = Lots.GetLot(buy2)!;
        Assert.True(Lots.IsClosed(lot2));
        Assert.Equal(R(50), Lots.GetBalance(lot1));
        // 100 sold from the 12.00 lot: 1500 - 1200 = 300; 50 from the 10.00 lot: 750 - 500 = 250
        Assert.Equal(R(550), RecordedGains(Stock));
        Assert.Equal(1, report.SplitsDivided);
        Assert.DoesNotContain(report.Findings, f => f.Kind == LotFindingKind.DoubleBalance);
    }

    [Fact]
    public void policy_is_inherited_from_ancestors_then_book_default()
    {
        Assert.Equal(LotPolicyKind.Fifo, LotPolicies.Get(Stock));
        LotPolicies.SetBookDefault(Book, LotPolicyKind.Manual);
        Assert.Equal(LotPolicyKind.Manual, LotPolicies.Get(Stock));
        LotPolicies.Set(Broker, LotPolicyKind.Lifo);
        Assert.Equal(LotPolicyKind.Lifo, LotPolicies.Get(Stock));
        LotPolicies.Set(Stock, LotPolicyKind.Fifo);
        Assert.Equal(LotPolicyKind.Fifo, LotPolicies.Get(Stock));
        Assert.Equal(LotPolicyKind.Fifo, LotPolicies.GetOwn(Stock));
        LotPolicies.Set(Stock, null);
        Assert.Null(LotPolicies.GetOwn(Stock));
        Assert.Equal(3, LotPolicies.All.Count);
        Assert.Equal("Last In, First Out", LotPolicies.Resolve(LotPolicyKind.Lifo).DisplayName);
    }

    [Fact]
    public void manual_policy_assigns_nothing_until_the_user_does()
    {
        LotPolicies.Set(Stock, LotPolicyKind.Manual);
        var buy1 = RawTrade(D(1, 5), 100, 1000);
        var buy2 = RawTrade(D(2, 5), 100, 1200);
        var sell = RawTrade(D(3, 5), -60, 900);

        Assert.False(Lots.AssignLots(Stock));
        var report = Lots.ScrubAccount(Stock);
        Assert.Contains(report.Findings, f => f.Kind == LotFindingKind.UnassignedSplits);
        Assert.Equal(3, Lots.GetUnassignedSplits(Stock).Count);

        var lotA = Lots.CreateLot(Stock, "A");
        var lotB = Lots.CreateLot(Stock, "B");
        Assert.Null(Lots.AssignToLot(buy1, lotA));
        Assert.Null(Lots.AssignToLot(buy2, lotB));
        Assert.Equal(R(300), Lots.Gains.WhatIfGain(sell, lotA));      // 900 - 600
        Assert.Equal(R(180), Lots.Gains.WhatIfGain(sell, lotB));      // 900 - 720
        Assert.Null(Lots.AssignToLot(sell, lotB));                    // specific identification: sell from B
        var result = Lots.Gains.ComputeForSplit(sell, GainsIncome);
        Assert.Equal(GainsOutcome.Created, result.Outcome);
        Assert.Equal(R(180), result.Gain);
        Assert.Equal(R(-180), GainsIncome.Balance);
        Assert.Equal(R(40), Lots.GetBalance(lotB));
        Assert.Equal(R(480), Lots.GetRemainingBasis(lotB));
    }

    [Fact]
    public void assign_to_lot_return_values_follow_the_rules()
    {
        LotPolicies.Set(Stock, LotPolicyKind.Manual);
        var buy = RawTrade(D(1, 5), 100, 1000);
        var buyMore = RawTrade(D(1, 6), 20, 220);
        var sellAll = RawTrade(D(2, 5), -120, 1800);
        var late = RawTrade(D(3, 5), -5, 80);
        var lot = Lots.CreateLot(Stock);

        Assert.Null(Lots.AssignToLot(buy, lot));               // empty lot accepts anything
        Assert.Null(Lots.AssignToLot(buy, lot));               // already in a lot: nothing to do
        Assert.Null(Lots.AssignToLot(buyMore, lot));           // same sign enlarges the lot
        Assert.Equal(R(120), Lots.GetBalance(lot));
        Assert.Null(Lots.AssignToLot(sellAll, lot));           // fits exactly
        Assert.True(Lots.IsClosed(lot));
        Assert.Same(late, Lots.AssignToLot(late, lot));        // closed lot: returned untouched
        Assert.Null(late.LotId);
        Assert.True(Lots.IsOpeningSplit(lot, buy));
        Assert.Same(buy, Lots.GetEarliestSplit(lot));
        Assert.Same(sellAll, Lots.GetLatestSplit(lot));
    }

    [Fact]
    public void stock_split_restates_lot_balances()
    {
        var buy = RawTrade(D(1, 5), 100, 1000);
        Lots.AssignLots(Stock);
        var lot = Lots.GetLot(buy)!;
        Assert.Equal(R(100), Lots.GetBalance(lot));

        var split = RawStockSplit(D(2, 1), 100);                // 2 for 1
        Assert.Equal(R(200), Lots.GetBalance(lot));
        Assert.Equal(R(1000), Lots.GetRemainingBasis(lot));
        Lots.AssignLots(Stock);
        Assert.Null(split.LotId);                               // stock splits are never placed in lots

        RawTrade(D(3, 1), -200, 1400);
        var report = Lots.ScrubAccount(Stock);
        Assert.True(Lots.IsClosed(lot));
        Assert.Equal(R(400), RecordedGains(Stock));             // 1400 - 1000
        Assert.Equal(0, report.SplitsDivided);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void sale_larger_than_a_pre_split_lot_is_divided_in_current_units()
    {
        var buy1 = RawTrade(D(1, 5), 100, 1000);
        var buy2 = RawTrade(D(1, 10), 50, 600);
        RawStockSplit(D(2, 1), 150);                            // 2 for 1: 150 -> 300
        var sell = RawTrade(D(3, 1), -250, 2500);
        Lots.ScrubAccount(Stock);

        var lot1 = Lots.GetLot(buy1)!;
        var lot2 = Lots.GetLot(buy2)!;
        Assert.True(Lots.IsClosed(lot1));
        Assert.Equal(R(50), Lots.GetBalance(lot2));
        Assert.Equal(R(-200), sell.Amount);
        Assert.Equal(R(-2000), sell.Value);
        // lot1: 2000 - 1000; lot2: 500 - 300
        Assert.Equal(R(1200), RecordedGains(Stock));
    }

    [Fact]
    public void balance_before_is_the_remaining_basis()
    {
        var buy = RawTrade(D(1, 5), 100, 1000);
        var sell1 = RawTrade(D(2, 5), -40, 600);
        var sell2 = RawTrade(D(3, 5), -60, 1200);
        Lots.ScrubAccount(Stock);
        var lot = Lots.GetLot(buy)!;

        var (a0, v0) = Lots.GetBalanceBefore(lot, buy);
        Assert.True(a0.IsZero); Assert.True(v0.IsZero);
        var (a1, v1) = Lots.GetBalanceBefore(lot, sell1);
        Assert.Equal(R(100), a1); Assert.Equal(R(1000), v1);
        var (a2, v2) = Lots.GetBalanceBefore(lot, sell2);
        Assert.Equal(R(60), a2); Assert.Equal(R(600), v2);     // 1000 - 600 proceeds + 200 gain

        var info = Lots.Describe(lot);
        Assert.True(info.IsClosed);
        Assert.Equal(D(1, 5), info.OpenedOn);
        Assert.Equal(D(3, 5), info.ClosedOn);
        Assert.Equal(R(100), info.OpenedAmount);
        Assert.Equal(R(800), info.RealizedGain);               // 200 + 600
        Assert.True(info.RemainingBasis.IsZero);
        Assert.Same(buy, info.OpeningSplit);
        Assert.Equal(5, info.Splits.Count);
        Assert.Single(Lots.DescribeLots(Stock));
        Assert.Empty(Lots.DescribeLots(Stock, includeClosed: false));
    }

    [Fact]
    public void lots_opened_in_another_currency_are_not_matched()
    {
        var eur = Book.Commodities.Currency("EUR");
        var eurBank = Book.CreateAccount("Euro", AccountType.Bank, eur, Bank.Parent);
        var buy = RawTrade(D(1, 5), 100, 900, currency: eur, cash: eurBank);
        var sell = RawTrade(D(2, 5), -100, 1500);
        Lots.ScrubAccount(Stock);
        Assert.NotEqual(buy.LotId, sell.LotId);
        Assert.Equal(2, Lots.GetLots(Stock).Count);
        Assert.True(RecordedGains(Stock).IsZero);
        Assert.Equal(R(0), Lots.Gains.WhatIfGain(sell, Lots.GetLot(buy)!));
    }

    [Fact]
    public void short_position_opens_a_lot_with_the_sale_and_gains_on_cover()
    {
        var shortSale = RawTrade(D(1, 5), -100, 1000);
        var cover = RawTrade(D(2, 5), 100, 800);
        var report = Lots.ScrubAccount(Stock);
        var lot = Lots.GetLot(shortSale)!;
        Assert.Equal(lot.Id, cover.LotId);
        Assert.True(Lots.IsClosed(lot));
        Assert.Equal(R(200), RecordedGains(Stock));
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void overfull_lot_is_reset_and_rematched()
    {
        var buy1 = RawTrade(D(1, 5), 100, 1000);
        var buy2 = RawTrade(D(1, 6), 100, 1100);
        var sell1 = RawTrade(D(2, 5), -80, 1200);
        var sell2 = RawTrade(D(2, 6), -80, 1200);
        var lot = Lots.CreateLot(Stock, "stuffed");
        Lots.AddSplit(lot, buy1);
        Lots.AddSplit(lot, sell1);
        Lots.AddSplit(lot, sell2);                               // -60: over-full
        Assert.Equal(R(-60), Lots.GetBalance(lot));

        var report = Lots.ScrubAccount(Stock);

        Assert.Contains(report.Findings, f => f.Kind == LotFindingKind.OverfullLotReset);
        Assert.True(Lots.IsClosed(lot));
        var lot2 = Lots.GetLot(buy2)!;
        Assert.Equal(R(40), Lots.GetBalance(lot2));
        Assert.Empty(Lots.GetUnassignedSplits(Stock));
        // total gain is independent of the path: proceeds 2400 - cost of 160 units (1000 + 660)
        Assert.Equal(R(740), RecordedGains(Stock));
        Assert.Equal(R(40), Stock.Balance);
    }

    [Fact]
    public void sub_splits_in_the_same_lot_are_merged_again()
    {
        var buy1 = RawTrade(D(1, 5), 100, 1000);
        RawTrade(D(1, 6), 100, 1100);
        var sell = RawTrade(D(2, 5), -150, 2250);
        Lots.ScrubAccount(Stock);
        var txn = sell.Transaction;
        Assert.Equal(3, txn.Splits.Count);
        var piece = txn.Splits.Single(s => ReferenceEquals(s.Account, Stock) && !ReferenceEquals(s, sell));

        // the user moves both pieces into one hand-made lot together with a big purchase
        var big = RawTrade(D(1, 7), 500, 5000);
        var manual = Lots.CreateLot(Stock, "manual");
        Lots.RemoveSplit(big);
        Lots.AddSplit(manual, big);
        Lots.AddSplit(manual, sell);
        Lots.AddSplit(manual, piece);
        Assert.True(RecordedGains(Stock).IsZero);                // gains went away with the reassignment

        Assert.True(Lots.MergeSubSplits(manual));
        Assert.Equal(2, txn.Splits.Count);
        Assert.Equal(R(-150), sell.Amount);
        Assert.Equal(R(-2250), sell.Value);
        Assert.Equal(ReconcileState.NotReconciled, sell.ReconcileState);
        Assert.Null(Book.FindSplit(piece.Id));
        Assert.Equal(R(350), Lots.GetBalance(manual));
        Assert.NotNull(buy1.LotId);
    }

    [Fact]
    public void read_only_transaction_is_not_divided_without_override()
    {
        RawTrade(D(1, 5), 100, 1000);
        RawTrade(D(2, 5), 100, 1200);
        var sell = RawTrade(D(3, 5), -150, 2250);
        sell.Transaction.SetReadOnly("posted by broker import");

        var report = Lots.ScrubAccount(Stock);
        Assert.Contains(report.Findings, f => f.Kind == LotFindingKind.SplitNotDivisible && f.SplitId == sell.Id);
        Assert.Null(sell.LotId);
        Assert.Equal(2, sell.Transaction.Splits.Count);

        Lots.OverrideReadOnly = true;
        var again = Lots.ScrubAccount(Stock);
        Assert.DoesNotContain(again.Findings, f => f.Kind == LotFindingKind.SplitNotDivisible);
        Assert.NotNull(sell.LotId);
        Assert.Equal(3, sell.Transaction.Splits.Count);
        Assert.Equal(R(650), RecordedGains(Stock));
        Assert.Equal("posted by broker import", sell.Transaction.ReadOnlyReason);
    }

    [Fact]
    public void divided_split_keeps_reconcile_state_memo_and_action()
    {
        RawTrade(D(1, 5), 100, 1000);
        RawTrade(D(2, 5), 100, 1200);
        var sell = RawTrade(D(3, 5), -150, 2250);
        sell.Transaction.Edit(_ => { sell.Memo = "limit order"; sell.Action = "Sell"; });
        sell.SetReconcileState(ReconcileState.Reconciled, D(3, 31));
        Lots.AssignLots(Stock);
        var piece = sell.Transaction.Splits.Single(s => ReferenceEquals(s.Account, Stock) && !ReferenceEquals(s, sell));
        Assert.Equal("limit order", piece.Memo);
        Assert.Equal("Sell", piece.Action);
        Assert.Equal(ReconcileState.Reconciled, piece.ReconcileState);
        Assert.Equal(D(3, 31), piece.ReconciledDate);
        Assert.Contains(sell.Id, piece.Slots.Get<List<Guid>>(InvestmentSlots.LotSplitPeers)!);
        Assert.Contains(piece.Id, sell.Slots.Get<List<Guid>>(InvestmentSlots.LotSplitPeers)!);
    }

    [Fact]
    public void delete_lot_releases_splits_and_removes_gains()
    {
        var buy = RawTrade(D(1, 5), 100, 1000);
        var sell = RawTrade(D(2, 5), -100, 1500);
        Lots.ScrubAccount(Stock);
        var lot = Lots.GetLot(buy)!;
        Assert.Equal(R(500), RecordedGains(Stock));
        int before = Book.Transactions.Count;

        Lots.DeleteLot(lot);

        Assert.Null(buy.LotId);
        Assert.Null(sell.LotId);
        Assert.Empty(Lots.GetLots(Stock));
        Assert.Equal(before - 1, Book.Transactions.Count);
        Assert.True(RecordedGains(Stock).IsZero);
        Assert.Null(Lots.Gains.GetGainsTransaction(sell));
    }

    [Fact]
    public void scrub_removes_empty_lots_and_can_recurse()
    {
        Lots.CreateLot(Stock, "never used");
        var other = Book.Commodities.Add("NASDAQ", "BETA", "Beta Inc", 1000);
        var stock2 = Book.CreateAccount("BETA", AccountType.Stock, other, Broker);
        RawTrade(D(1, 5), 10, 100, stock2);
        RawTrade(D(2, 5), -10, 150, stock2);
        RawTrade(D(1, 5), 5, 50);

        var report = Lots.ScrubAccount(Broker, includeDescendants: true);

        Assert.Contains(report.Findings, f => f.Kind == LotFindingKind.EmptyLotRemoved);
        Assert.Single(Lots.GetLots(Stock));
        Assert.Single(Lots.GetLots(stock2));
        Assert.Equal(R(50), RecordedGains(stock2));
        Assert.True(report.Changed);
        Assert.Contains(Book.Journal.Entries, e => e.Category == "invest.lots.scrubbed");
    }

    [Fact]
    public void fill_lot_pulls_later_unassigned_sales()
    {
        LotPolicies.Set(Stock, LotPolicyKind.Fifo);
        var buy = RawTrade(D(1, 5), 100, 1000);
        var sell1 = RawTrade(D(2, 5), -30, 450);
        var sell2 = RawTrade(D(3, 5), -90, 1350);
        var lot = Lots.CreateLot(Stock);
        Lots.AddSplit(lot, buy);

        Lots.FillLot(lot);

        Assert.True(Lots.IsClosed(lot));
        Assert.Equal(lot.Id, sell1.LotId);
        Assert.Equal(lot.Id, sell2.LotId);
        Assert.Equal(R(-70), sell2.Amount);                      // divided: the last 20 remain free
        var rest = Lots.GetUnassignedSplits(Stock).Single();
        Assert.Equal(R(-20), rest.Amount);
    }
}
