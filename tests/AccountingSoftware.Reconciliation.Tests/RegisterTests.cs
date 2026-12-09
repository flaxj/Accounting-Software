using AccountingSoftware.Core;
using static AccountingSoftware.Reconciliation.Tests.Fixture;

namespace AccountingSoftware.Reconciliation.Tests;

public class RegisterTests
{
    [Fact]
    public void Register_rows_carry_running_balances_and_transfer_accounts()
    {
        var f = new Fixture();
        f.Deposit(D(2026, 6, 1), "1000", "Pay");
        f.Spend(D(2026, 6, 2), "40");
        var multi = f.Book.NewTransaction(null, D(2026, 6, 3), "Shopping");
        multi.AddSplit(f.Food, R("30"), "bread");
        multi.AddSplit(f.Interest, R("5"));
        multi.AddSplit(f.Bank, R("-35"));
        multi.Commit();
        f.Spend(D(2026, 6, 20), "10", "Future");
        var svc = new RegisterService(f.Book);

        var view = svc.Load(f.Bank);

        Assert.Equal(RegisterType.Bank, view.Type);
        Assert.Equal(("Deposit", "Withdrawal"), (view.DebitLabel, view.CreditLabel));
        Assert.Contains("ATM Deposit", view.Actions);
        Assert.Equal(4, view.Rows.Count);
        Assert.Equal(new[] { "1000", "960", "925", "915" }, view.Rows.Select(r => r.Balance!.Value.ToDecimalString(0)).ToArray());
        Assert.Equal(view.Rows.Select(r => r.Balance), view.Rows.Select(r => r.RunningBalance));
        Assert.Equal(R("1000"), view.Rows[0].Debit);
        Assert.Null(view.Rows[0].Credit);
        Assert.Equal(R("40"), view.Rows[1].Credit);
        Assert.Null(view.Rows[1].Debit);
        Assert.Equal("Income:Salary", view.Rows[0].Transfer);
        Assert.Same(f.Salary, view.Rows[0].TransferAccount);
        Assert.Equal(RegisterService.SplitTransactionLabel, view.Rows[2].Transfer);
        Assert.Null(view.Rows[2].TransferAccount);
        Assert.Equal(3, view.Rows[2].Lines.Count);
        Assert.Equal(R("30"), view.Rows[2].Lines[0].Debit);
        Assert.Equal("bread", view.Rows[2].Lines[0].Memo);
        Assert.True(view.Rows[3].IsFuture);
        Assert.Equal(3, view.FirstFutureRowIndex);
        Assert.Equal(R("915"), view.EndingBalance);
        Assert.Equal(R("925"), view.PresentBalance);
        Assert.Equal(R("0"), view.ClearedBalance);
        Assert.Same(f.Book.DefaultCurrency, view.BlankTransactionCurrency);
        Assert.False(view.Rows[0].IsReadOnly);
    }

    [Fact]
    public void Balances_are_shown_in_display_sign_for_reverse_balance_accounts()
    {
        var f = new Fixture();
        f.Book.Post(D(2026, 6, 1), "Shoes", (f.Food, R("80")), (f.Card, R("-80")));
        var view = new RegisterService(f.Book).Load(f.Card);
        Assert.Equal(R("-80"), view.Rows[0].Balance);
        Assert.Equal(R("80"), view.Rows[0].BalanceDisplay);
        Assert.Equal(("Payment", "Charge"), (view.DebitLabel, view.CreditLabel));
    }

    [Fact]
    public void Sub_account_view_combines_the_family()
    {
        var f = new Fixture();
        f.Deposit(D(2026, 6, 1), "1000");
        f.Post(D(2026, 6, 2), "Save", f.Savings, f.Bank, "300");
        f.Post(D(2026, 6, 3), "Interest", f.Savings, f.Salary, "2");
        var svc = new RegisterService(f.Book);

        var view = svc.Load(f.Assets, new RegisterOptions { IncludeSubAccounts = true });

        Assert.Equal(4, view.Rows.Count);                                    // the transfer shows once per account
        Assert.Equal(new[] { "1000", "700", "1000", "1002" }.OrderBy(x => x), view.Rows.Select(r => r.Balance!.Value.ToDecimalString(0)).OrderBy(x => x));
        Assert.Equal(R("1002"), view.Rows[^1].Balance);
        Assert.Equal(R("1002"), view.EndingBalance);
        Assert.Equal(RegisterType.GeneralJournal, view.Type);
        Assert.Equal(RegisterType.IncomeLedger, RegisterService.LedgerTypeFor(f.Book.Root.Children.Count == 0 ? f.Income : MixedIncome(f)));

        // a family with mixed commodities has no combined balance
        f.Book.CreateAccount("Euro", AccountType.Bank, f.Book.Commodities.Currency("EUR"), f.Assets);
        var mixed = svc.Load(f.Assets, new RegisterOptions { IncludeSubAccounts = true });
        Assert.All(mixed.Rows, r => Assert.Null(r.Balance));
        Assert.Null(mixed.EndingBalance);
    }

    private static Account MixedIncome(Fixture f)
    {
        f.Book.CreateAccount("Rebates", AccountType.Expense, parent: f.Income);
        return f.Income;
    }

    [Fact]
    public void Filter_and_sort_options()
    {
        var f = new Fixture();
        var a = f.Deposit(D(2026, 6, 1), "1000", "Pay");
        var b = f.Spend(D(2026, 6, 2), "40", "Bakery");
        var c = f.Spend(D(2026, 6, 3), "70", "Aldi");
        b.SetReconcileState(ReconcileState.Cleared);
        var svc = new RegisterService(f.Book);

        var cleared = svc.Load(f.Bank, new RegisterOptions { Status = ReconcileFlags.Cleared });
        var only = Assert.Single(cleared.Rows);
        Assert.Same(b, only.Split);
        Assert.Equal(R("960"), only.Balance);                               // true account balance
        Assert.Equal(R("-40"), only.RunningBalance);                        // total of the rows shown

        var dated = svc.Load(f.Bank, new RegisterOptions { From = D(2026, 6, 2), To = D(2026, 6, 2) });
        Assert.Same(b, Assert.Single(dated.Rows).Split);

        var byAmount = svc.Load(f.Bank, new RegisterOptions { Sort = RegisterSort.Amount });
        Assert.Equal(new[] { c, b, a }, byAmount.Rows.Select(r => r.Split).ToArray());
        Assert.Equal(-1, byAmount.FirstFutureRowIndex);
        var byDescription = svc.Load(f.Bank, new RegisterOptions { Sort = RegisterSort.Description });
        Assert.Equal(new[] { "Aldi", "Bakery", "Pay" }, byDescription.Rows.Select(r => r.Description).ToArray());
        var reversed = svc.Load(f.Bank, new RegisterOptions { ReverseOrder = true });
        Assert.Equal(new[] { c, b, a }, reversed.Rows.Select(r => r.Split).ToArray());
        Assert.Equal(R("890"), reversed.Rows[0].Balance);

        var options = new RegisterOptions { Sort = RegisterSort.Amount, Status = ReconcileFlags.Cleared | ReconcileFlags.Reconciled, Style = RegisterStyle.Journal, From = D(2026, 1, 1) };
        svc.SaveOptions(f.Bank, options);
        Assert.Equal(options, svc.LoadOptions(f.Bank));
        Assert.Equal(new RegisterOptions(), svc.LoadOptions(f.Savings));
        svc.SaveOptions(f.Bank, null);
        Assert.Equal(new RegisterOptions(), svc.LoadOptions(f.Bank));
    }

    [Fact]
    public void General_journal_and_search_ledger_list_transactions_with_all_splits()
    {
        var f = new Fixture();
        f.Deposit(D(2026, 5, 1), "1000", "Pay");
        var s = f.Spend(D(2026, 6, 2), "40", "Bakery");
        var svc = new RegisterService(f.Book);

        var journal = svc.LoadGeneralJournal();
        Assert.Equal(RegisterType.GeneralJournal, journal.Type);
        Assert.Equal(("Funds In", "Funds Out"), (journal.DebitLabel, journal.CreditLabel));
        Assert.Equal(2, journal.Rows.Count);
        Assert.All(journal.Rows, r => { Assert.Null(r.Split); Assert.Null(r.Balance); Assert.Equal(2, r.Lines.Count); });
        Assert.Equal(new[] { "Buy", "Sell", "Equity" }, journal.Actions);

        var june = svc.LoadGeneralJournal(new RegisterOptions { From = D(2026, 6, 1) });
        Assert.Equal("Bakery", Assert.Single(june.Rows).Description);
        var sorted = svc.LoadGeneralJournal(new RegisterOptions { Sort = RegisterSort.Description });
        Assert.Equal("Bakery", sorted.Rows[0].Description);

        var search = svc.LoadSearchLedger(new[] { s, s.OtherSplit()! });
        Assert.Equal(RegisterType.SearchLedger, search.Type);
        Assert.Single(search.Rows);
    }

    [Fact]
    public void Read_only_and_locked_rows_are_flagged()
    {
        var f = new Fixture();
        var old = f.Deposit(D(2025, 1, 1), "10");
        var marked = f.Deposit(D(2026, 6, 1), "10");
        marked.Transaction.SetReadOnly("posted invoice");
        var normal = f.Deposit(D(2026, 6, 2), "10");
        PeriodLock.SetLockDate(f.Book, D(2025, 12, 31));
        var svc = new RegisterService(f.Book);

        var view = svc.Load(f.Bank);

        Assert.True(view.Rows[0].IsReadOnly);
        Assert.Contains("closed", view.Rows[0].ReadOnlyReason);
        Assert.True(view.Rows[1].IsReadOnly);
        Assert.Equal("posted invoice", view.Rows[1].ReadOnlyReason);
        Assert.False(view.Rows[2].IsReadOnly);

        var guard = svc.CheckEdit(marked.Transaction, marked, RegisterField.Description);
        Assert.False(guard.Allowed);
        Assert.StartsWith("Cannot modify or delete this transaction. This transaction is marked read-only because:", guard.Message);
        Assert.Contains("posted invoice", guard.Message);
        Assert.False(svc.CheckEdit(old.Transaction, old, RegisterField.Debit).Allowed);
        Assert.True(svc.CheckEdit(normal.Transaction, normal, RegisterField.Debit).Allowed);
        Assert.NotNull(old);
    }

    [Fact]
    public void Editing_reconciled_data_needs_confirmation()
    {
        var f = new Fixture();
        var bank = f.Deposit(D(2026, 6, 1), "100");
        var salary = bank.OtherSplit()!;
        var svc = new RegisterService(f.Book);
        Assert.Equal(EditConfirmation.None, svc.CheckEdit(bank.Transaction, bank, RegisterField.Description).Confirmation);

        bank.SetReconcileState(ReconcileState.Reconciled, D(2026, 6, 5));

        var txnLevel = svc.CheckEdit(bank.Transaction, salary, RegisterField.Date);
        Assert.True(txnLevel.Allowed);
        Assert.Equal(EditConfirmation.ReconciledTransaction, txnLevel.Confirmation);
        Assert.StartsWith("Change transaction containing a reconciled split?", txnLevel.Message);
        Assert.Same(f.Bank, Assert.Single(txnLevel.AffectedAccounts));

        var splitLevel = svc.CheckEdit(bank.Transaction, bank, RegisterField.Debit);
        Assert.Equal(EditConfirmation.ReconciledSplit, splitLevel.Confirmation);
        Assert.Same(bank, splitLevel.SplitToUnreconcile);
        Assert.StartsWith("Change reconciled split?", splitLevel.Message);
        // the transfer cell checks the other split
        Assert.Equal(EditConfirmation.ReconciledSplit, svc.CheckEdit(bank.Transaction, salary, RegisterField.Transfer).Confirmation);
        Assert.Equal(EditConfirmation.None, svc.CheckEdit(bank.Transaction, bank, RegisterField.Transfer).Confirmation);
        Assert.Equal(EditConfirmation.None, svc.CheckEdit(bank.Transaction, salary, RegisterField.Credit).Confirmation);
        Assert.Equal(EditConfirmation.None, svc.CheckEdit(bank.Transaction, bank, RegisterField.Memo).Confirmation);

        var unrec = svc.CheckEdit(bank.Transaction, bank, RegisterField.Reconcile, ReconcileState.NotReconciled);
        Assert.Equal(EditConfirmation.Unreconcile, unrec.Confirmation);
        Assert.StartsWith("Mark split as unreconciled?", unrec.Message);
        Assert.Equal(EditConfirmation.None, svc.CheckEdit(bank.Transaction, salary, RegisterField.Reconcile, ReconcileState.Cleared).Confirmation);

        svc.EditAndUnreconcile(bank.Transaction, t => { bank.Amount = R("120"); bank.Value = R("120"); salary.Amount = R("-120"); salary.Value = R("-120"); },
            new[] { splitLevel.SplitToUnreconcile! });
        Assert.Equal(ReconcileState.NotReconciled, bank.ReconcileState);
        Assert.Equal(R("120"), f.Bank.Balance);
        Assert.Equal(R("0"), f.Bank.ReconciledBalance);
    }

    [Fact]
    public void Transfer_account_validation()
    {
        var f = new Fixture();
        var svc = new RegisterService(f.Book);
        Assert.Same(f.Food, svc.ValidateTransferAccount("Expenses:Food").Account);
        var missing = svc.ValidateTransferAccount("Expenses:Nope");
        Assert.Null(missing.Account);
        Assert.False(missing.Exists);
        f.Expenses.Placeholder = true;
        var placeholder = svc.ValidateTransferAccount("Expenses");
        Assert.Null(placeholder.Account);
        Assert.True(placeholder.Exists);
        Assert.Equal("The account Expenses does not allow transactions.", placeholder.Message);
    }

    [Fact]
    public void Quick_fill_copies_the_most_recent_matching_transaction()
    {
        var f = new Fixture();
        f.Spend(D(2026, 5, 1), "40", "Bakery");
        var latest = f.Book.NewTransaction(null, D(2026, 5, 20), "Bakery");
        latest.Notes = "weekly";
        latest.AddSplit(f.Food, R("55"), "bread");
        latest.AddSplit(f.Bank, R("-55"));
        latest.AddDocumentReference("receipt.pdf");
        latest.Commit();
        latest.FindSplit(f.Bank)!.SetReconcileState(ReconcileState.Reconciled, D(2026, 5, 31));
        f.Book.Post(D(2026, 5, 25), "Bakery", (f.Food, R("9")), (f.Card, R("-9")));       // another account's history
        var svc = new RegisterService(f.Book);

        var match = svc.FindAutoCompleteTransaction(f.Bank, "bakery");

        Assert.NotNull(match);
        Assert.Same(latest, match!.Source);
        Assert.Same(latest.FindSplit(f.Bank), match.AnchorSplit);
        Assert.True(match.FocusCredit);
        Assert.Equal(D(2026, 5, 25), svc.FindAutoCompleteTransaction(null, "Bakery")!.Source.PostedDate);
        Assert.Null(svc.FindAutoCompleteTransaction(f.Bank, "Baker"));
        Assert.Null(svc.FindAutoCompleteTransaction(f.Bank, " "));

        var blank = svc.CreateFromQuickFill(match, D(2026, 6, 10), "17", f.Bank);
        Assert.True(blank.IsEditing);
        Assert.Equal("Bakery", blank.Description);
        Assert.Equal("weekly", blank.Notes);
        Assert.Equal("17", blank.Num);
        Assert.Empty(blank.DocumentReferences);
        Assert.Equal(2, blank.Splits.Count);
        Assert.All(blank.Splits, s => Assert.Equal(ReconcileState.NotReconciled, s.ReconcileState));
        Assert.Equal("bread", blank.FindSplit(f.Food)!.Memo);
        blank.Commit();
        Assert.Equal(R("-150"), f.Bank.Balance);

        // voided transactions are not offered
        blank.Void("mistake");
        latest.Void("mistake");
        Assert.Equal(D(2026, 5, 1), svc.FindAutoCompleteTransaction(f.Bank, "Bakery")!.Source.PostedDate);
    }

    [Fact]
    public void Split_quick_fill_and_type_ahead()
    {
        var f = new Fixture();
        var t = f.Book.NewTransaction(null, D(2026, 5, 1), "Supermarket");
        t.Num = "101";
        t.AddSplit(f.Food, R("30"), "weekly shop").Action = "Buy";
        t.AddSplit(f.Bank, R("-30"));
        t.Commit();
        f.Spend(D(2026, 5, 5), "12", "Supper club");
        f.Deposit(D(2026, 5, 6), "500", "Salary May");
        var svc = new RegisterService(f.Book);

        var split = svc.FindAutoCompleteSplit(f.Bank, "WEEKLY SHOP");
        Assert.NotNull(split);
        Assert.Same(f.Food, split!.Account);
        Assert.Equal("Buy", split.Action);
        Assert.Equal(R("30"), split.Amount);
        Assert.Null(svc.FindAutoCompleteSplit(f.Savings, "weekly shop"));
        Assert.NotNull(svc.FindAutoCompleteSplit(null, "weekly shop", unitPriceOnly: true));
        Assert.Null(svc.FindAutoCompleteSplit(f.Bank, ""));

        Assert.Equal(new[] { "Supper club", "Supermarket" }, svc.Complete(RegisterField.Description, "sup", f.Bank).ToArray());
        Assert.Equal(new[] { "Salary May", "Supper club", "Supermarket" }, svc.Complete(RegisterField.Description, "").ToArray());
        Assert.Single(svc.Complete(RegisterField.Description, "s", null, max: 1));
        Assert.Equal(new[] { "weekly shop" }, svc.Complete(RegisterField.Memo, "w").ToArray());
        Assert.Equal(new[] { "101" }, svc.Complete(RegisterField.Num, "1").ToArray());
        Assert.Equal("Buy", svc.Complete(RegisterField.Action, "b", f.Bank)[0]);
        Assert.Contains("ATM Deposit", svc.Complete(RegisterField.Action, "a", f.Bank));
        Assert.Equal(new[] { "Expenses:Food", "Expenses:Interest" }, svc.Complete(RegisterField.Transfer, "expenses:").ToArray());
        f.Food.Placeholder = true;
        Assert.DoesNotContain("Expenses:Food", svc.Complete(RegisterField.Account, "expenses"));
    }

    [Fact]
    public void Number_accelerators_and_last_number()
    {
        var f = new Fixture();
        var svc = new RegisterService(f.Book);
        Assert.Null(svc.NextNumber(f.Bank));
        Assert.True(svc.RecordNumber(f.Bank, "0107"));
        Assert.Equal("0107", f.Bank.LastNum);
        Assert.Equal("0108", svc.NextNumber(f.Bank));
        Assert.False(svc.RecordNumber(f.Bank, "ATM"));
        Assert.Equal("0107", f.Bank.LastNum);

        Assert.Equal("0108", RegisterService.ApplyNumAccelerator("", '+', svc.NextNumber(f.Bank)));
        Assert.Equal("1", RegisterService.ApplyNumAccelerator("", '=', null));
        Assert.Equal("0", RegisterService.ApplyNumAccelerator(null, '-', null));
        Assert.Equal("10", RegisterService.ApplyNumAccelerator("", ']', null));
        Assert.Equal("43", RegisterService.ApplyNumAccelerator("42", '+', "999"));
        Assert.Equal("43", RegisterService.ApplyNumAccelerator("42", '=', null));
        Assert.Equal("41", RegisterService.ApplyNumAccelerator("42", '-', null));
        Assert.Equal("41", RegisterService.ApplyNumAccelerator("42", '_', null));
        Assert.Equal("52", RegisterService.ApplyNumAccelerator("42", ']', null));
        Assert.Equal("52", RegisterService.ApplyNumAccelerator("42", '}', null));
        Assert.Equal("32", RegisterService.ApplyNumAccelerator("42", '[', null));
        Assert.Equal("32", RegisterService.ApplyNumAccelerator("42", '{', null));
        Assert.Equal("0", RegisterService.ApplyNumAccelerator("5", '[', null));          // never below zero
        Assert.Equal("0", RegisterService.ApplyNumAccelerator("0", '-', null));
        Assert.Equal("0100", RegisterService.ApplyNumAccelerator("0099", '+', null));
        Assert.Null(RegisterService.ApplyNumAccelerator("A12", '+', null));               // not a number: type the key
        Assert.Null(RegisterService.ApplyNumAccelerator("42", 'x', null));
        Assert.True(RegisterService.IsNumAccelerator('{'));
        Assert.False(RegisterService.IsNumAccelerator('1'));
    }

    [Fact]
    public void Shares_price_value_rule()
    {
        static StockRecalc Rule(string shares, string price, string value, bool s, bool p, bool v, StockField choice = StockField.None) =>
            RegisterService.ResolveSharesPriceValue(R(shares), R(price), R(value), s, p, v, 10000, 100, choice);

        // nothing changed
        Assert.Equal(StockField.None, Rule("10", "5", "999", false, false, false).Recalculated);
        // income-only split is accepted as it is
        var income = Rule("0", "0", "25", false, false, true);
        Assert.Equal(StockField.None, income.Recalculated);
        Assert.False(income.NeedsChoice);
        // exactly one zero: compute it
        Assert.Equal(R("50"), Rule("10", "5", "0", true, true, false).Value);
        Assert.Equal(R("5"), Rule("10", "0", "50", true, false, true).Price);
        Assert.Equal(R("10"), Rule("0", "5", "50", false, true, true).Shares);
        // two changed: compute the third
        var third = Rule("10", "5", "70", true, false, true);
        Assert.Equal(StockField.Price, third.Recalculated);
        Assert.Equal(R("7"), third.Price);
        Assert.Equal(StockField.Shares, Rule("10", "7", "35", false, true, true).Recalculated);
        Assert.Equal(R("5"), Rule("10", "7", "35", false, true, true).Shares);
        // rounding: shares to the security fraction, value to the currency fraction
        Assert.Equal(R("3.3333"), Rule("1", "3", "10", false, true, true).Shares);
        Assert.Equal(R("33.33"), Rule("3.3333", "10", "1", true, true, false).Value);
        // inconsistent with one (or three) changed: ask, defaulting to Value when the price changed, else Price
        var askP = Rule("10", "6", "50", false, true, false);
        Assert.True(askP.NeedsChoice);
        Assert.Equal(StockField.Value, askP.DefaultChoice);
        var askS = Rule("11", "5", "50", true, false, false);
        Assert.True(askS.NeedsChoice);
        Assert.Equal(StockField.Price, askS.DefaultChoice);
        Assert.Equal(R("60"), Rule("10", "6", "50", false, true, false, StockField.Value).Value);
        // consistent within rounding: nothing to do
        Assert.False(Rule("3", "3.333", "10", true, false, false).NeedsChoice);
        // a negative computed price is normalised by flipping the value
        var neg = Rule("-10", "0", "50", true, false, true);
        Assert.Equal(R("5"), neg.Price);
        Assert.Equal(R("-50"), neg.Value);
    }

    [Fact]
    public void Rebalance_choices_and_their_effect()
    {
        var f = new Fixture();
        var svc = new RegisterService(f.Book);

        var two = f.Book.NewTransaction(null, D(2026, 6, 1), "two");
        two.AddSplit(f.Bank, R("-50"));
        two.AddSplit(f.Food, R("45"));
        var (choices, def) = svc.RebalanceOptions(two, f.Bank);
        Assert.Equal(new[] { RebalanceChoice.Manual, RebalanceChoice.AddAdjustingSplit, RebalanceChoice.AdjustCurrentAccount, RebalanceChoice.AdjustOtherAccount }, choices);
        Assert.Equal(RebalanceChoice.AdjustOtherAccount, def);
        Assert.False(svc.ApplyRebalance(two, RebalanceChoice.Manual, f.Bank));
        Assert.True(svc.ApplyRebalance(two, RebalanceChoice.AdjustOtherAccount, f.Bank));
        Assert.Equal(R("50"), two.FindSplit(f.Food)!.Value);
        Assert.Empty(svc.RebalanceOptions(two, f.Bank).Choices);
        two.Commit();

        var three = f.Book.NewTransaction(null, D(2026, 6, 2), "three");
        three.AddSplit(f.Bank, R("-50"));
        three.AddSplit(f.Food, R("30"));
        three.AddSplit(f.Interest, R("10"));
        (choices, def) = svc.RebalanceOptions(three, f.Bank);
        Assert.Equal(new[] { RebalanceChoice.Manual, RebalanceChoice.AddAdjustingSplit, RebalanceChoice.AdjustCurrentAccount }, choices);
        Assert.Equal(RebalanceChoice.AdjustCurrentAccount, def);
        Assert.Equal(new[] { RebalanceChoice.Manual, RebalanceChoice.AddAdjustingSplit }, svc.RebalanceOptions(three, null).Choices);
        svc.ApplyRebalance(three, RebalanceChoice.AdjustCurrentAccount, f.Bank);
        Assert.Equal(R("-40"), three.FindSplit(f.Bank)!.Value);
        three.Commit();

        var adjusting = f.Book.NewTransaction(null, D(2026, 6, 3), "adjusting");
        adjusting.AddSplit(f.Bank, R("-50"));
        adjusting.AddSplit(f.Food, R("30"));
        adjusting.AddSplit(f.Interest, R("10"));
        svc.ApplyRebalance(adjusting, RebalanceChoice.AddAdjustingSplit, f.Bank);
        adjusting.Commit();
        Assert.True(adjusting.IsBalanced);
        Assert.Contains(adjusting.Splits, s => s.Account!.Name == "Imbalance-USD" && s.Value == R("10"));
        Assert.Throws<AccountingException>(() => svc.ApplyRebalance(adjusting, RebalanceChoice.AdjustCurrentAccount, f.Bank));   // not editing
    }

    [Fact]
    public void Duplicate_copies_a_transaction_to_a_new_date()
    {
        var f = new Fixture();
        var source = f.Book.NewTransaction(null, D(2026, 5, 1), "Rent");
        source.Num = "0041";
        source.Notes = "monthly";
        source.AddSplit(f.Food, R("700"), "flat");
        source.AddSplit(f.Bank, R("-700"));
        source.AddDocumentReference("contract.pdf");
        source.Commit();
        source.FindSplit(f.Bank)!.SetReconcileState(ReconcileState.Reconciled, D(2026, 5, 31));
        var svc = new RegisterService(f.Book);
        svc.RecordNumber(f.Bank, "0041");
        Assert.Equal("0042", svc.SuggestDuplicateNumber(source, f.Bank));

        var copy = svc.Duplicate(source, D(2026, 6, 1), "0042", f.Bank);

        Assert.NotSame(source, copy);
        Assert.Equal("Rent", copy.Description);
        Assert.Equal("monthly", copy.Notes);
        Assert.Equal("0042", copy.Num);
        Assert.Equal(D(2026, 6, 1), copy.PostedDate);
        Assert.Empty(copy.DocumentReferences);
        Assert.Equal(ReconcileState.NotReconciled, copy.FindSplit(f.Bank)!.ReconcileState);
        Assert.Equal("flat", copy.FindSplit(f.Food)!.Memo);
        Assert.Equal(R("-1400"), f.Bank.Balance);
        Assert.Equal("0042", f.Bank.LastNum);
        Assert.Single(svc.Duplicate(source, D(2026, 6, 2), copyDocumentReferences: true).DocumentReferences);

        source.Edit(t => t.Num = "cash");
        Assert.Equal("cash", svc.SuggestDuplicateNumber(source, f.Bank));

        f.Book.AutoReadOnlyDays = 30;
        var ex = Assert.Throws<AccountingException>(() => svc.Duplicate(source, D(2026, 1, 1)));
        Assert.Equal(ErrorCode.ReadOnly, ex.Code);
        Assert.Equal("Cannot store a transaction at this date.", ex.Message);
    }

    [Fact]
    public void Transfer_between_accounts_and_currencies()
    {
        var f = new Fixture();
        var svc = new RegisterService(f.Book);

        var t = svc.Transfer(new TransferRequest { Date = D(2026, 6, 1), Num = "7", Description = "To savings", Memo = "m", From = f.Bank, To = f.Savings, Amount = R("250") });
        Assert.Equal(R("-250"), f.Bank.Balance);
        Assert.Equal(R("250"), f.Savings.Balance);
        Assert.Equal("7", t.Num);
        Assert.Equal("7", f.Bank.LastNum);
        Assert.All(t.Splits, s => Assert.Equal("m", s.Memo));

        var eur = f.Book.Commodities.Currency("EUR");
        var euro = f.Book.CreateAccount("Euro", AccountType.Bank, eur, f.Assets);
        var fx = svc.Transfer(new TransferRequest { From = f.Bank, To = euro, Amount = R("110"), ToAmount = R("100") });
        Assert.Equal(D(2026, 6, 15), fx.PostedDate);
        Assert.Same(f.Book.DefaultCurrency, fx.Currency);
        Assert.Equal(R("100"), euro.Balance);
        Assert.Equal(R("110"), fx.FindSplit(euro)!.Value);
        Assert.Equal(R("-360"), f.Bank.Balance);
        var byRate = svc.Transfer(new TransferRequest { From = f.Bank, To = euro, Amount = R("50"), ExchangeRate = R("0.9") });
        Assert.Equal(R("45"), byRate.FindSplit(euro)!.Amount);

        Assert.Throws<AccountingException>(() => svc.Transfer(new TransferRequest { From = f.Bank, To = euro, Amount = R("50") }));
        Assert.Throws<AccountingException>(() => svc.Transfer(new TransferRequest { From = f.Bank, To = f.Bank, Amount = R("50") }));
        Assert.Throws<AccountingException>(() => svc.Transfer(new TransferRequest { From = f.Bank, To = f.Savings, Amount = R("0") }));
        f.Savings.Placeholder = true;
        Assert.Throws<AccountingException>(() => svc.Transfer(new TransferRequest { From = f.Bank, To = f.Savings, Amount = R("5") }));

        f.Savings.Placeholder = false;
        f.Book.UseSplitActionForNum = true;
        var action = svc.Transfer(new TransferRequest { Num = "8", From = f.Bank, To = f.Savings, Amount = R("1") });
        Assert.Equal("", action.Num);
        Assert.All(action.Splits, s => Assert.Equal("8", s.Action));
        Assert.Equal("8", svc.Load(f.Bank).Rows[^1].Num);
        Assert.True(svc.Load(f.Bank).UseSplitActionForNum);
    }

    [Fact]
    public void Labels_actions_and_register_types()
    {
        Assert.Equal(("Deposit", "Withdrawal"), RegisterService.ColumnLabels(AccountType.Bank));
        Assert.Equal(("Receive", "Spend"), RegisterService.ColumnLabels(AccountType.Cash));
        Assert.Equal(("Payment", "Charge"), RegisterService.ColumnLabels(AccountType.Credit));
        Assert.Equal(("Decrease", "Increase"), RegisterService.ColumnLabels(AccountType.Liability));
        Assert.Equal(("Buy", "Sell"), RegisterService.ColumnLabels(AccountType.Stock));
        Assert.Equal(("Charge", "Income"), RegisterService.ColumnLabels(AccountType.Income));
        Assert.Equal(("Expense", "Rebate"), RegisterService.ColumnLabels(AccountType.Expense));
        Assert.Equal(("Payment", "Bill"), RegisterService.ColumnLabels(AccountType.Payable));
        Assert.Equal(("Invoice", "Payment"), RegisterService.ColumnLabels(AccountType.Receivable));
        Assert.Equal(("Funds In", "Funds Out"), RegisterService.ColumnLabels(null));
        Assert.Equal(("Tot Deposit", "Tot Withdrawal"), RegisterService.TotalColumnLabels(AccountType.Bank));

        Assert.Equal(20, RegisterService.ActionsFor(RegisterType.Bank).Count);
        Assert.Equal(new[] { "Buy", "Sell", "Fee" }, RegisterService.ActionsFor(RegisterType.Asset));
        Assert.Equal(new[] { "Invoice", "Payment", "Interest", "Credit" }, RegisterService.ActionsFor(RegisterType.Payable));
        Assert.Contains("Dividend", RegisterService.ActionsFor(RegisterType.Stock));
        Assert.Contains("Paycheck", RegisterService.ActionsFor(RegisterType.IncomeLedger));
        Assert.Equal(RegisterService.ActionsFor(RegisterType.Bank), RegisterService.ActionsFor(RegisterType.SearchLedger));

        Assert.Equal(RegisterType.Stock, RegisterService.RegisterTypeFor(AccountType.Mutual));
        Assert.Equal(RegisterType.Credit, RegisterService.RegisterTypeFor(AccountType.Credit));
        Assert.Equal(RegisterType.Trading, RegisterService.RegisterTypeFor(AccountType.Trading));
    }

    [Fact]
    public void Blank_transaction_date_follows_the_last_entry()
    {
        var f = new Fixture();
        var svc = new RegisterService(f.Book);
        Assert.Equal(D(2026, 6, 15), svc.DefaultEntryDate(f.Bank));
        f.Spend(D(2026, 6, 2), "1");
        f.Clock.Advance(TimeSpan.FromMinutes(1));
        f.Spend(D(2026, 3, 7), "1");                      // entered last, although dated earlier
        Assert.Equal(D(2026, 3, 7), svc.DefaultEntryDate(f.Bank));
        Assert.Equal(D(2026, 3, 7), svc.Load(f.Bank).BlankTransactionDate);
    }
}
