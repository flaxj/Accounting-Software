using AccountingSoftware.Core;

namespace AccountingSoftware.Core.Tests;

public class TransactionTests
{
    [Fact]
    public void Post_balanced_transaction_updates_balances()
    {
        var f = new Fx();
        var t = f.Book.Post(Fx.D(6, 1), "Groceries", (f.Food, 42.50m), (f.Bank, -42.50m));
        Assert.True(t.IsBalanced);
        Assert.False(t.IsNew);
        Assert.False(t.IsEditing);
        Assert.Equal(2, t.Splits.Count);
        Assert.Equal(Fx.R(42.50m), f.Food.Balance);
        Assert.Equal(Fx.R(-42.50m), f.Bank.Balance);
        Assert.Same(t, f.Book.FindTransaction(t.Id));
        Assert.Same(f.Usd, t.Currency);
        Assert.Equal(new DateTimeOffset(2026, 6, 1, 10, 59, 0, TimeSpan.Zero), t.PostedTimestamp);
        Assert.Equal(Fx.D(6, 1), t.DueDate);
        Assert.Same(t.Splits[1], t.Splits[0].OtherSplit());
        Assert.Same(t.Splits[0], f.Book.FindSplit(t.Splits[0].Id));
    }

    [Fact]
    public void Mutation_requires_an_open_edit()
    {
        var f = new Fx();
        var t = f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Food, 10);
        Fx.Throws(ErrorCode.NotEditing, () => t.Description = "changed");
        Fx.Throws(ErrorCode.NotEditing, () => t.Splits[0].Memo = "m");
        Fx.Throws(ErrorCode.NotEditing, () => t.Splits[0].Value = 5);
        Fx.Throws(ErrorCode.NotEditing, () => t.AddSplit(f.Cash, 1));
        Fx.Throws(ErrorCode.NotEditing, () => t.Commit());
        t.BeginEdit();
        t.Description = "changed";
        t.Commit();
        Assert.Equal("changed", t.Description);
    }

    [Fact]
    public void Rollback_restores_fields_and_splits()
    {
        var f = new Fx();
        var t = f.Book.Transfer(Fx.D(6, 1), "original", f.Bank, f.Food, 10);
        var foodSplit = t.FindSplit(f.Food)!;
        t.BeginEdit();
        t.Description = "edited";
        t.PostedDate = Fx.D(7, 1);
        foodSplit.Value = 99; foodSplit.Amount = 99;
        t.RemoveSplit(t.FindSplit(f.Bank)!);
        t.AddSplit(f.Cash, -99);
        t.AddDocumentReference("doc-1");
        t.Rollback();
        Assert.Equal("original", t.Description);
        Assert.Equal(Fx.D(6, 1), t.PostedDate);
        Assert.Equal(2, t.Splits.Count);
        Assert.Equal(Fx.R(10), foodSplit.Value);
        Assert.NotNull(t.FindSplit(f.Bank));
        Assert.Empty(t.DocumentReferences);
        Assert.Equal(Fx.R(-10), f.Bank.Balance);
        Assert.False(f.Cash.HasSplits);
        Assert.Equal(JournalKind.Rollback, f.Book.Journal.Entries[^1].Kind);

        var fresh = f.Book.NewTransaction(description: "never committed");
        fresh.AddSplit(f.Bank, 1);
        fresh.Rollback();
        Assert.True(fresh.IsDeleted);
        Assert.Null(f.Book.FindTransaction(fresh.Id));
    }

    [Fact]
    public void Nested_edits_commit_only_at_outermost_level()
    {
        var f = new Fx();
        var t = f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Food, 10);
        int commits = 0;
        f.Book.TransactionCommitted += (_, _) => commits++;
        t.BeginEdit(); t.BeginEdit();
        t.Num = "7";
        t.Commit();
        Assert.True(t.IsEditing);
        Assert.Equal(0, commits);
        t.Commit();
        Assert.False(t.IsEditing);
        Assert.Equal(1, commits);
    }

    [Fact]
    public void Edit_helper_rolls_back_on_exception()
    {
        var f = new Fx();
        var t = f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Food, 10);
        Assert.Throws<InvalidOperationException>(() => t.Edit(x => { x.Description = "boom"; throw new InvalidOperationException(); }));
        Assert.Equal("x", t.Description);
        Assert.False(t.IsEditing);
        t.Edit(x => x.Description = "ok");
        Assert.Equal("ok", t.Description);
    }

    [Fact]
    public void Unbalanced_commit_adds_imbalance_split()
    {
        var f = new Fx();
        var t = f.Book.NewTransaction(f.Usd, Fx.D(6, 1), "one-sided");
        t.AddSplit(f.Food, 30);
        Assert.False(t.IsBalanced);
        Assert.Equal(Fx.R(30), t.ImbalanceValue());
        t.Commit();
        var imbalance = f.Book.FindAccountByFullName("Imbalance-USD")!;
        Assert.Equal(AccountType.Bank, imbalance.Type);
        Assert.False(imbalance.Placeholder);
        Assert.Same(f.Usd, imbalance.Commodity);
        Assert.Equal(Fx.R(-30), imbalance.Balance);
        Assert.True(t.IsBalanced);

        // fixing the transaction removes the now-empty balancing split; the existing split is reused meanwhile
        t.BeginEdit();
        t.FindSplit(f.Food)!.Value = 50; t.FindSplit(f.Food)!.Amount = 50;
        t.Commit();
        Assert.Equal(Fx.R(-50), imbalance.Balance);
        Assert.Equal(2, t.Splits.Count);
        t.BeginEdit();
        t.AddSplit(f.Bank, -50);
        t.Commit();
        Assert.Equal(2, t.Splits.Count);
        Assert.False(imbalance.HasSplits);
    }

    [Fact]
    public void Annotated_zero_imbalance_split_is_kept()
    {
        var f = new Fx();
        var t = f.Book.NewTransaction(f.Usd, Fx.D(6, 1), "one-sided");
        t.AddSplit(f.Food, 30);
        t.Commit();
        var imbalance = f.Book.FindAccountByFullName("Imbalance-USD")!;
        t.BeginEdit();
        t.FindSplit(imbalance)!.Memo = "to investigate";
        t.AddSplit(f.Bank, -30);
        t.Commit();
        Assert.Equal(3, t.Splits.Count);
        Assert.True(t.FindSplit(imbalance)!.Value.IsZero);
    }

    [Fact]
    public void Preferred_balancing_account_is_used_when_in_currency()
    {
        var f = new Fx();
        var t = f.Book.NewTransaction(f.Usd, Fx.D(6, 1), "one-sided");
        t.AddSplit(f.Food, 30);
        Scrubber.ScrubImbalance(t, f.Cash);
        t.Commit();
        Assert.Equal(Fx.R(-30), f.Cash.Balance);
        Assert.Null(f.Book.FindAccountByFullName("Imbalance-USD"));
    }

    [Fact]
    public void Orphan_split_goes_to_orphan_account()
    {
        var f = new Fx();
        var t = f.Book.NewTransaction(f.Usd, Fx.D(6, 1), "orphan");
        var s = t.AddSplit(null, new Rational(12345, 1000)); // unrounded while it has no account
        Assert.Equal(new Rational(12345, 1000), s.Amount);
        t.AddSplit(f.Bank, -12.35m);
        t.Commit();
        var orphan = f.Book.FindAccountByFullName("Orphan-USD")!;
        Assert.Same(orphan, s.Account);
        Assert.Equal(AccountType.Bank, orphan.Type);
        Assert.Equal(Fx.R(12.35m), orphan.Balance); // rounded half-up when the account was assigned
    }

    [Fact]
    public void Amount_and_value_round_half_up_to_scu()
    {
        var f = new Fx();
        var t = f.Book.NewTransaction(f.Usd, Fx.D(6, 1), "rounding");
        var s = t.AddSplit(f.Food, 10.005m);
        Assert.Equal(Fx.R(10.01m), s.Value);
        Assert.Equal(Fx.R(10.01m), s.Amount);
        Assert.Equal(new System.Numerics.BigInteger(100), s.Value.Denominator);
        s.Value = -0.125m;
        Assert.Equal(Fx.R(-0.13m), s.Value);
        Fx.Throws(ErrorCode.InvalidArgument, () => s.Value = 0.001m); // non-zero would round to zero
        Assert.Equal(Fx.R(-0.13m), s.Value);
        t.Rollback();
    }

    [Fact]
    public void Amount_is_forced_to_value_when_commodities_match()
    {
        var f = new Fx();
        var t = f.Book.NewTransaction(f.Usd, Fx.D(6, 1), "mismatch");
        var s = t.AddSplit(f.Food, amount: 100, value: 90);
        t.AddSplit(f.Bank, -90);
        Assert.True(Scrubber.ScrubSplit(s, dryRun: true));
        t.Commit();
        Assert.Equal(Fx.R(90), s.Amount);
        Assert.False(Scrubber.ScrubSplit(s, dryRun: true));
    }

    [Fact]
    public void Emptied_transaction_is_deleted_on_commit()
    {
        var f = new Fx();
        var t = f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Food, 10);
        Transaction? deleted = null;
        f.Book.TransactionDeleted += (_, e) => deleted = e.Transaction;
        t.BeginEdit();
        foreach (var s in t.Splits.ToList()) t.RemoveSplit(s);
        t.Commit();
        Assert.True(t.IsDeleted);
        Assert.Same(t, deleted);
        Assert.Empty(f.Book.Transactions);
        Assert.True(f.Bank.Balance.IsZero);
        Assert.Equal(JournalKind.Delete, f.Book.Journal.Entries[^1].Kind);
        Fx.Throws(ErrorCode.InvalidState, () => t.BeginEdit());
    }

    [Fact]
    public void Multi_currency_without_trading_accounts()
    {
        var f = new Fx();
        var eurBank = f.Book.CreateAccount("Euro Bank", AccountType.Bank, f.Eur, f.Assets);
        var t = f.Book.NewTransaction(f.Usd, Fx.D(6, 1), "buy euros");
        Fx.Throws(ErrorCode.InvalidArgument, () => t.AddSplit(eurBank, 100)); // needs amount and value
        var s = t.AddSplit(eurBank, amount: 100, value: 120);
        t.AddSplit(f.Bank, -120);
        t.Commit();
        Assert.Equal(2, t.Splits.Count);
        Assert.Equal(Fx.R(100), eurBank.Balance);
        Assert.Equal(Fx.R(-120), f.Bank.Balance);
        Assert.Equal(new Rational(6, 5), s.SharePrice);
        Assert.Equal(new Rational(5, 6), t.GetConversionRate(eurBank));
        Assert.Equal(Rational.One, t.GetConversionRate(f.Bank));
        Assert.Equal(Fx.R(120), t.GetAccountValue(eurBank));
        Assert.Equal(Fx.R(100), t.GetAccountAmount(eurBank));
        Assert.Equal(Fx.R(100), t.FindSplit(f.Bank)!.ConvertAmountTo(eurBank).Negate());
        Assert.Equal(Fx.R(100), s.ConvertAmountTo(eurBank));
    }

    [Fact]
    public void Trading_accounts_balance_each_commodity()
    {
        var f = new Fx();
        f.Book.UseTradingAccounts = true;
        var eurBank = f.Book.CreateAccount("Euro Bank", AccountType.Bank, f.Eur, f.Assets);
        var t = f.Book.NewTransaction(f.Usd, Fx.D(6, 1), "buy euros");
        t.AddSplit(eurBank, amount: 100, value: 120);
        t.AddSplit(f.Bank, -120);
        Assert.False(t.IsBalanced);
        var imb = t.Imbalances();
        Assert.Equal(Fx.R(100), imb[f.Eur]);
        Assert.Equal(Fx.R(-120), imb[f.Usd]);
        t.Commit();

        Assert.True(t.IsBalanced);
        Assert.Equal(4, t.Splits.Count);
        var tradingEur = f.Book.FindAccountByFullName("Trading:CURRENCY:EUR")!;
        var tradingUsd = f.Book.FindAccountByFullName("Trading:CURRENCY:USD")!;
        Assert.Equal(AccountType.Trading, tradingEur.Type);
        Assert.Same(f.Eur, tradingEur.Commodity);
        Assert.True(tradingEur.Parent!.Placeholder && tradingEur.Parent.Parent!.Placeholder && !tradingEur.Placeholder);
        var se = t.FindSplit(tradingEur)!; var su = t.FindSplit(tradingUsd)!;
        Assert.Equal(Fx.R(-100), se.Amount); Assert.Equal(Fx.R(-120), se.Value);
        Assert.Equal(Fx.R(120), su.Amount); Assert.Equal(Fx.R(120), su.Value);
        Assert.Null(f.Book.FindAccountByFullName("Imbalance-USD"));
        Assert.Same(t.FindSplit(f.Bank), t.FindSplit(eurBank)!.OtherSplit()); // trading splits are ignored

        // editing the amounts rebuilds the trading splits
        t.BeginEdit();
        t.FindSplit(eurBank)!.Amount = 110;
        t.Commit();
        Assert.True(t.IsBalanced);
        Assert.Equal(Fx.R(-110), t.FindSplit(tradingEur)!.Amount);
        Assert.Equal(4, t.Splits.Count);

        // a plain single-currency transaction needs no trading splits
        var plain = f.Book.Transfer(Fx.D(6, 2), "plain", f.Bank, f.Food, 5);
        Assert.Equal(2, plain.Splits.Count);
        // a one-sided transaction still gets an Imbalance split, and no trading splits
        var lone = f.Book.NewTransaction(f.Usd, Fx.D(6, 3), "lone");
        lone.AddSplit(f.Food, 7);
        lone.Commit();
        Assert.True(lone.IsBalanced);
        Assert.Equal(Fx.R(-7), f.Book.FindAccountByFullName("Imbalance-USD")!.Balance);
    }

    [Fact]
    public void Trading_and_normal_splits_must_balance_separately()
    {
        var f = new Fx();
        f.Book.UseTradingAccounts = true;
        f.Book.AutoScrub = false;
        var trading = Scrubber.GetTradingAccount(f.Book, f.Usd);
        var t = f.Book.Post(Fx.D(6, 1), "joint", (f.Food, 10), (trading, -10));
        Assert.True(t.ImbalanceValue().IsZero);
        Assert.False(t.IsBalanced);
    }

    [Fact]
    public void Set_currency_reexpresses_values()
    {
        var f = new Fx();
        var eurBank = f.Book.CreateAccount("Euro Bank", AccountType.Bank, f.Eur, f.Assets);
        var t = f.Book.NewTransaction(f.Usd, Fx.D(6, 1), "buy euros");
        t.AddSplit(eurBank, amount: 100, value: 120);
        t.AddSplit(f.Bank, -120);
        t.Commit();
        t.BeginEdit();
        t.SetCurrency(f.Eur);
        Assert.Equal(Fx.R(100), t.FindSplit(eurBank)!.Value);
        Assert.Equal(Fx.R(-100), t.FindSplit(f.Bank)!.Value);
        Assert.Equal(Fx.R(-120), t.FindSplit(f.Bank)!.Amount);
        t.Commit();
        Assert.True(t.IsBalanced);
        Assert.Same(f.Eur, t.Currency);
        Assert.Equal(2, t.Splits.Count);
    }

    [Fact]
    public void Share_price_helpers_and_base_value()
    {
        var f = new Fx();
        var acme = f.Book.Commodities.Add("NYSE", "ACME", "Acme", 10000);
        var stock = f.Book.CreateAccount("ACME", AccountType.Stock, acme, f.Assets);
        var t = f.Book.NewTransaction(f.Usd, Fx.D(6, 1), "buy");
        var s = t.AddSplit(stock, 0, 0);
        Assert.True(s.SharePrice.IsZero);
        s.SetSharePriceAndAmount(12.345m, 10.00005m);
        Assert.Equal(Fx.R(10.0001m), s.Amount);
        Assert.Equal(Fx.R(123.45m), s.Value);
        s.SetSharePrice(0);
        Assert.Equal(Fx.R(123.45m), s.Value);
        s.SetSharePrice(2);
        Assert.Equal(Fx.R(20.00m), s.Value);
        s.SetBaseValue(50, f.Usd);
        Assert.Equal(Fx.R(50), s.Value);
        Assert.Equal(Fx.R(10.0001m), s.Amount);
        s.SetBaseValue(7, acme);
        Assert.Equal(Fx.R(7), s.Amount);
        Fx.Throws(ErrorCode.InvalidArgument, () => s.SetBaseValue(1, f.Eur));
        var cash = t.AddSplit(f.Bank, -50);
        cash.SetBaseValue(-60, f.Usd);
        Assert.Equal(Fx.R(-60), cash.Amount);
        t.Rollback();
    }

    [Fact]
    public void Stock_split_rescales_earlier_adjusted_amounts()
    {
        var f = new Fx();
        var acme = f.Book.Commodities.Add("NYSE", "ACME", "Acme", 10000);
        var stock = f.Book.CreateAccount("ACME", AccountType.Stock, acme, f.Assets);
        var buy = f.Book.NewTransaction(f.Usd, Fx.D(1, 10), "buy");
        buy.AddSplit(stock, 100, 1000);
        buy.AddSplit(f.Bank, -1000);
        buy.Commit();
        var split = f.Book.NewTransaction(f.Usd, Fx.D(3, 1), "2:1 split");
        var ss = split.AddSplit(stock, 100, 0);
        ss.IsStockSplit = true;
        ss.Value = 55; // forced to zero
        Assert.True(ss.Value.IsZero);
        split.Commit();
        Assert.Single(split.Splits);
        Assert.True(stock.HasStockSplit);
        Assert.Equal(Fx.R(200), stock.Balance);
        Assert.Equal(Fx.R(200), stock.Splits[0].AdjustedAmount);
        Assert.Equal(Fx.R(100), stock.Splits[0].Amount);
        Assert.True(ss.SharePrice.IsZero);
    }

    [Fact]
    public void Commits_are_attributed_to_current_user_and_clock()
    {
        var f = new Fx();
        var created = f.Clock.Now;
        var t = f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Food, 10);
        Assert.Equal("alice", t.EnteredBy);
        Assert.Equal(created, t.EnteredAt);
        Assert.Equal("alice", t.ModifiedBy);

        f.Clock.Advance(TimeSpan.FromDays(1));
        f.Book.CurrentUser = "bob";
        t.Edit(x => x.Description = "y");
        Assert.Equal("alice", t.EnteredBy);
        Assert.Equal(created, t.EnteredAt);
        Assert.Equal("bob", t.ModifiedBy);
        Assert.Equal(f.Clock.Now, t.ModifiedAt);
        Fx.Throws(ErrorCode.InvalidArgument, () => f.Book.CurrentUser = " ");
    }

    [Fact]
    public void Approval_is_recorded_and_cleared_by_later_edits()
    {
        var f = new Fx();
        var t = f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Food, 10);
        Assert.Null(t.ApprovedBy);
        f.Book.CurrentUser = "carol";
        f.Clock.Advance(TimeSpan.FromMinutes(5));
        t.Approve();
        Assert.Equal("carol", t.ApprovedBy);
        Assert.Equal(f.Clock.Now, t.ApprovedAt);
        Assert.Equal("alice", t.EnteredBy);

        // reconciling and read-only flags do not disturb the approval
        t.Splits[0].SetReconcileState(ReconcileState.Cleared);
        t.SetReadOnly("posted"); t.ClearReadOnly();
        Assert.Equal("carol", t.ApprovedBy);

        // a content edit clears it
        f.Book.CurrentUser = "alice";
        t.Edit(x => x.Description = "changed after approval");
        Assert.Null(t.ApprovedBy);
        Assert.Null(t.ApprovedAt);

        t.Approve("dave");
        Assert.Equal("dave", t.ApprovedBy);
        t.ClearApproval();
        Assert.Null(t.ApprovedBy);
    }

    [Fact]
    public void Document_references()
    {
        var f = new Fx();
        var t = f.Book.NewTransaction(f.Usd, Fx.D(6, 1), "with docs");
        t.AddSplit(f.Food, 10); t.AddSplit(f.Bank, -10);
        t.AddDocumentReference("file:///receipts/1.pdf");
        t.AddDocumentReference("INV-2026-001");
        t.AddDocumentReference("INV-2026-001");
        Fx.Throws(ErrorCode.InvalidArgument, () => t.AddDocumentReference(" "));
        t.Commit();
        Assert.Equal(new[] { "file:///receipts/1.pdf", "INV-2026-001" }, t.DocumentReferences);
        Fx.Throws(ErrorCode.NotEditing, () => t.AddDocumentReference("x"));
        t.Edit(x => x.RemoveDocumentReference("INV-2026-001"));
        Assert.Single(t.DocumentReferences);
    }

    [Fact]
    public void Events_report_kind_user_and_affected_accounts()
    {
        var f = new Fx();
        var seen = new List<TransactionEventArgs>();
        f.Book.TransactionCommitted += (_, e) => seen.Add(e);
        f.Book.TransactionDeleted += (_, e) => seen.Add(e);
        var t = f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Food, 10);
        t.Edit(x => x.FindSplit(f.Food)!.Account = f.Cash);
        t.Delete();
        Assert.Equal(new[] { ChangeKind.Added, ChangeKind.Modified, ChangeKind.Removed }, seen.Select(e => e.Kind));
        Assert.All(seen, e => Assert.Equal("alice", e.User));
        Assert.Equal(new[] { f.Bank, f.Food }.ToHashSet(), seen[0].AffectedAccounts.ToHashSet());
        Assert.Equal(new[] { f.Bank, f.Food, f.Cash }.ToHashSet(), seen[1].AffectedAccounts.ToHashSet());
        Assert.False(f.Food.HasSplits);
        Assert.False(f.Cash.HasSplits);
    }

    [Fact]
    public void Transaction_ordering()
    {
        var f = new Fx();
        Transaction Make(int day, string num, string desc, bool closing = false)
        {
            var t = f.Book.NewTransaction(f.Usd, Fx.D(6, day), desc);
            t.Num = num; t.IsClosing = closing;
            t.AddSplit(f.Food, 1); t.AddSplit(f.Bank, -1);
            t.Commit();
            f.Clock.Advance(TimeSpan.FromSeconds(1));
            return t;
        }
        var closing = Make(2, "1", "closing", closing: true);
        var n10 = Make(2, "10", "ten");
        var n9 = Make(2, "9", "nine");
        var text = Make(2, "abc", "text");
        var zero = Make(2, "007", "leading zero is text");
        var early = Make(1, "999", "early");
        var b = Make(3, "", "b");
        var a = Make(3, "", "a"); // same date and num: entered time decides before description
        Assert.Equal(new[] { early, zero, n9, n10, text, closing, b, a }, f.Book.Transactions);
        Assert.Equal(new[] { early, zero, n9, n10, text, closing, b, a }, f.Bank.Splits.Select(s => s.Transaction));
        Assert.True(Ordering.CompareNum("9", "10") < 0);
        Assert.True(Ordering.CompareNum("10a", "10b") < 0);
    }

    [Fact]
    public void Split_action_can_replace_num_for_ordering()
    {
        var f = new Fx();
        Transaction Make(string num, string action)
        {
            var t = f.Book.NewTransaction(f.Usd, Fx.D(6, 1), "same");
            t.Num = num;
            t.AddSplit(f.Food, 1, 1, action: action); t.AddSplit(f.Bank, -1, -1, action: action);
            t.Commit();
            return t;
        }
        var x = Make("1", "20");
        var y = Make("2", "10");
        Assert.Equal(new[] { x, y }, f.Bank.Splits.Select(s => s.Transaction));
        f.Book.UseSplitActionForNum = true;
        Assert.Equal(new[] { y, x }, f.Bank.Splits.Select(s => s.Transaction));
        Assert.True(f.Book.HasFeature(Book.Features.NumberFieldSource));
    }

    [Fact]
    public void Read_only_book_rejects_every_mutation()
    {
        var f = new Fx();
        var t = f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Food, 10);
        f.Book.IsReadOnly = true;
        Fx.Throws(ErrorCode.ReadOnly, () => f.Book.NewTransaction());
        Fx.Throws(ErrorCode.ReadOnly, () => t.BeginEdit(overrideReadOnly: true));
        Fx.Throws(ErrorCode.ReadOnly, () => t.Delete(overrideReadOnly: true));
        Fx.Throws(ErrorCode.ReadOnly, () => f.Book.CreateAccount("X", AccountType.Asset));
        Fx.Throws(ErrorCode.ReadOnly, () => f.Bank.Name = "Renamed");
        Fx.Throws(ErrorCode.ReadOnly, () => t.Splits[0].SetReconcileState(ReconcileState.Cleared));
        Fx.Throws(ErrorCode.ReadOnly, () => f.Book.Prices.Add(f.Eur, f.Usd, Fx.D(6, 1), 1.1m));
        Fx.Throws(ErrorCode.ReadOnly, () => f.Book.NextCounter("x"));
        Fx.Throws(ErrorCode.ReadOnly, () => f.Book.Journal.RecordEvent("x", "y"));
        Fx.Throws(ErrorCode.ReadOnly, () => f.Book.UseTradingAccounts = true);
        Assert.Equal("x", t.Description);
    }

    [Fact]
    public void Counters_increment_and_format()
    {
        var b = new Book(new ManualClock(2026, 1, 1));
        Assert.Equal(0, b.GetCounter("gncInvoice"));
        Assert.Equal("000001", b.NextCounter("gncInvoice"));
        Assert.Equal("000002", b.NextCounter("gncInvoice"));
        b.SetCounterFormat("gncInvoice", "INV-%04d%%");
        Assert.Equal("INV-0003%", b.NextCounter("gncInvoice"));
        b.SetCounterFormat("gncBill", "B%li");
        b.SetCounter("gncBill", 41);
        Assert.Equal("B42", b.NextCounter("gncBill"));
        Fx.Throws(ErrorCode.InvalidArgument, () => b.SetCounterFormat("x", "%s"));
        Fx.Throws(ErrorCode.InvalidArgument, () => b.SetCounterFormat("x", "%d-%d"));
        Fx.Throws(ErrorCode.InvalidArgument, () => b.SetCounterFormat("x", "plain"));
        Assert.Equal(Book.DefaultCounterFormat, b.GetCounterFormat("x"));
    }
}
