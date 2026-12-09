using AccountingSoftware.Core;
using static AccountingSoftware.Reconciliation.Tests.Fixture;

namespace AccountingSoftware.Reconciliation.Tests;

/// <summary>Regression tests for the findings of the independent review.</summary>
public class ReviewRegressionTests
{
    // ------------------------------------------------------------------ reconciliation

    [Fact]
    public void Refreshed_suggestion_on_a_credit_account_round_trips_through_Begin()
    {
        var f = new Fixture();
        f.Book.Post(D(2026, 5, 3), "Laptop", (f.Food, R("500")), (f.Card, R("-500")));
        var svc = new ReconciliationService(f.Book);

        Assert.Equal(R("-500"), svc.SuggestedEndingBalance(f.Card, D(2026, 5, 31), false));          // raw
        var shown = svc.SuggestedEndingBalanceDisplay(f.Card, D(2026, 5, 31), false);                  // what the box shows
        Assert.Equal(R("500"), shown);
        Assert.Equal(svc.GetDefaults(f.Card).EndingBalanceDisplay, svc.SuggestedEndingBalanceDisplay(f.Card, D(2026, 6, 15), false));

        var s = svc.Begin(f.Card, D(2026, 5, 31), shown);
        Assert.Equal(R("-500"), s.EndingBalance);
        svc.SetAllMarked(s, true);
        Assert.True(svc.GetTotals(s).Difference.IsZero);
        var result = svc.Finish(s);
        Assert.NotNull(result.PaymentSuggestion);
        Assert.Equal(R("500"), result.PaymentSuggestion!.Amount);

        // the raw value works with balanceIsDisplaySign: false; on a normal-balance account both agree
        f.Deposit(D(2026, 5, 2), "70");
        Assert.Equal(svc.SuggestedEndingBalance(f.Bank, D(2026, 5, 31), false), svc.SuggestedEndingBalanceDisplay(f.Bank, D(2026, 5, 31), false));
    }

    [Fact]
    public void Undo_restores_the_interval_that_was_stored_before_the_undone_session()
    {
        var f = new Fixture();
        f.Deposit(D(2026, 4, 2), "100");
        var svc = new ReconciliationService(f.Book);
        var s1 = svc.Begin(f.Bank, D(2026, 4, 30), R("100"));
        svc.SetAllMarked(s1, true);
        svc.Finish(s1);
        f.Spend(D(2026, 5, 3), "10");
        var s2 = svc.Begin(f.Bank, D(2026, 5, 31), R("90"));
        svc.SetAllMarked(s2, true);
        svc.Finish(s2);
        var monthly = StatementInfoStore.Read(f.Bank);
        Assert.Equal((1, 0), (monthly.IntervalMonths, monthly.IntervalDays));

        // an out-of-cycle statement 14 days later, with the date corrected once through "Reconcile information..."
        f.Spend(D(2026, 6, 5), "20");
        var s3 = svc.Begin(f.Bank, D(2026, 6, 10), R("70"));
        svc.ChangeStatement(s3, D(2026, 6, 14), R("70"), false);
        svc.SetAllMarked(s3, true);
        var entry = svc.Finish(s3).History;
        var odd = StatementInfoStore.Read(f.Bank);
        Assert.Equal((0, 14), (odd.IntervalMonths, odd.IntervalDays));
        Assert.Equal((1, 0), (entry.PreviousIntervalMonths, entry.PreviousIntervalDays));

        svc.UndoLast(f.Bank);

        var info = StatementInfoStore.Read(f.Bank);
        Assert.Equal(D(2026, 5, 31), info.LastDate);
        Assert.Equal((1, 0), (info.IntervalMonths, info.IntervalDays));
        f.Clock.Now = new DateTimeOffset(2026, 7, 15, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(D(2026, 6, 30), svc.GetDefaults(f.Bank).StatementDate);
    }

    // ------------------------------------------------------------------ loans

    private static (Fixture F, Account Mortgage, LoanAssistant Assistant, Loan Loan) ShortLoan(string principal, string rate, int months)
    {
        var f = new Fixture();
        var mortgage = f.Book.CreateAccount("Mortgage", AccountType.Liability, parent: f.Liabilities);
        var assistant = new LoanAssistant(f.Book);
        var loan = assistant.NewLoan();
        loan.PrimaryAccountId = mortgage.Id;
        loan.Principal = R(principal);
        loan.InterestRate = R(rate);
        loan.StartDate = D(2026, 7, 1);
        loan.NumPeriods = months;
        loan.PeriodSize = LoanPeriodSize.Months;
        loan.RepayFromAccountId = f.Bank.Id;
        loan.RepayInterestAccountId = f.Interest.Id;
        return (f, mortgage, assistant, loan);
    }

    [Theory]
    [InlineData("1000", "6", 12)]
    [InlineData("10000", "7.25", 7)]
    [InlineData("1000", "0", 3)]
    public void Posting_every_instalment_brings_the_loan_account_to_exactly_zero(string principal, string rate, int months)
    {
        var (f, mortgage, assistant, loan) = ShortLoan(principal, rate, months);
        OpeningBalances.Post(mortgage, R(principal), D(2026, 7, 1));
        Assert.Equal(R(principal).Negate(), mortgage.Balance);
        assistant.Save(loan);

        var preview = assistant.Preview(loan);
        Assert.Equal(months, preview.Count);
        Assert.Equal(R(principal), preview.Aggregate(Rational.Zero, (sum, row) => sum + row.Principal));
        Assert.All(preview, row => Assert.Equal(row.Payment, row.Principal + row.Interest));

        for (int i = 1; i <= months; i++)
        {
            var txn = Assert.Single(assistant.PostPayment(loan));
            Assert.True(txn.IsBalanced);
            Assert.Equal(preview[i - 1].Principal, txn.FindSplit(mortgage)!.Amount);
        }

        Assert.True(mortgage.Balance.IsZero);
        Assert.Equal(months, loan.LastPostedInstance);
        Assert.DoesNotContain(f.Book.Accounts, a => a.Name.StartsWith("Imbalance"));
    }

    [Fact]
    public void The_last_instalment_of_a_long_loan_is_trued_up()
    {
        var (_, _, assistant, loan) = ShortLoan("100000", "6", 360);
        var regular = assistant.ComputePayment(loan, 359);
        var last = assistant.ComputePayment(loan, 360);
        Assert.Equal(R("599.55"), regular.Payment);
        Assert.NotEqual(regular.Payment, last.Payment);                      // 360 x 599.55 does not repay 100000 exactly
        Assert.True((last.Payment - regular.Payment).Abs() < R("5"));
        Assert.Equal(last.Payment, last.Principal + last.Interest);
        var rows = assistant.Preview(loan);
        Assert.Equal(R("100000"), rows.Aggregate(Rational.Zero, (sum, row) => sum + row.Principal));
    }

    // ------------------------------------------------------------------ transfer

    [Fact]
    public void Transfer_from_a_non_currency_account_is_refused()
    {
        var f = new Fixture();
        var acme = f.Book.Commodities.Add("NASDAQ", "ACME", "Acme Corp", 10000);
        var stock = f.Book.CreateAccount("Acme", AccountType.Stock, acme, f.Assets);
        var svc = new RegisterService(f.Book);
        int before = f.Book.Transactions.Count;

        var ex = Assert.Throws<AccountingException>(() => svc.Transfer(new TransferRequest { From = stock, To = f.Bank, Amount = R("10"), ToAmount = R("250") }));

        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.StartsWith("You can't transfer from a non-currency account.", ex.Message);
        Assert.Equal(before, f.Book.Transactions.Count);
        Assert.Empty(f.Book.Prices.All);
    }

    [Fact]
    public void Transfer_between_commodities_records_a_same_day_price()
    {
        var f = new Fixture();
        var usd = f.Book.DefaultCurrency;
        var acme = f.Book.Commodities.Add("NASDAQ", "ACME", "Acme Corp", 10000);
        var stock = f.Book.CreateAccount("Acme", AccountType.Stock, acme, f.Assets);
        var eur = f.Book.Commodities.Currency("EUR");
        var euro = f.Book.CreateAccount("Euro", AccountType.Bank, eur, f.Assets);
        var svc = new RegisterService(f.Book);

        // same commodity: no price
        svc.Transfer(new TransferRequest { From = f.Bank, To = f.Savings, Amount = R("5") });
        Assert.Empty(f.Book.Prices.All);

        // currency -> security: the security is priced in the currency
        var buy = svc.Transfer(new TransferRequest { Date = D(2026, 6, 1), From = f.Bank, To = stock, Amount = R("1000"), ToAmount = R("40") });
        Assert.Same(usd, buy.Currency);
        var p = Assert.Single(f.Book.Prices.All);
        Assert.Same(acme, p.Commodity);
        Assert.Same(usd, p.Currency);
        Assert.Equal(R("25"), p.Value);
        Assert.Equal(D(2026, 6, 1), p.Date);
        Assert.Equal(PriceSource.TransferDialog, p.Source);

        // a different rate on the same day overwrites; the same rate (to display precision) is left alone
        svc.Transfer(new TransferRequest { Date = D(2026, 6, 1), From = f.Bank, To = stock, Amount = R("520"), ToAmount = R("20") });
        p = Assert.Single(f.Book.Prices.All);
        Assert.Equal(R("26"), p.Value);
        svc.Transfer(new TransferRequest { Date = D(2026, 6, 1), From = f.Bank, To = stock, Amount = R("260"), ToAmount = R("10") });
        Assert.Same(p, Assert.Single(f.Book.Prices.All));

        // a price from a more preferred source is kept
        var editor = f.Book.Prices.Add(acme, usd, D(2026, 6, 2), R("30"), PriceSource.EditDialog)!;
        svc.Transfer(new TransferRequest { Date = D(2026, 6, 2), From = f.Bank, To = stock, Amount = R("270"), ToAmount = R("10") });
        Assert.Same(editor, f.Book.Prices.LookupDay(acme, usd, editor.Time));
        Assert.Equal(2, f.Book.Prices.All.Count());

        // two currencies: the foreign currency is priced in the book default currency, whichever way the money flows
        svc.Transfer(new TransferRequest { Date = D(2026, 6, 3), From = f.Bank, To = euro, Amount = R("110"), ToAmount = R("100") });
        var fx = f.Book.Prices.GetPrices(eur, usd).Single();
        Assert.Equal(R("1.1"), fx.Value);
        svc.Transfer(new TransferRequest { Date = D(2026, 6, 4), From = euro, To = f.Bank, Amount = R("50"), ExchangeRate = R("1.2") });
        var back = f.Book.Prices.GetPrices(eur, usd).Single(x => x.Date == D(2026, 6, 4));
        Assert.Equal(R("1.2"), back.Value);
        Assert.Empty(f.Book.Prices.GetPrices(usd, eur));
    }

    // ------------------------------------------------------------------ rebalance

    [Fact]
    public void Adjust_choices_are_refused_where_they_are_not_offered()
    {
        var f = new Fixture();
        var eur = f.Book.Commodities.Currency("EUR");
        var euro = f.Book.CreateAccount("Euro", AccountType.Bank, eur, f.Assets);
        var svc = new RegisterService(f.Book);

        var txn = f.Book.NewTransaction(null, D(2026, 6, 1), "fx");
        txn.AddSplit(f.Bank, R("-50"));
        var foreign = txn.AddSplit(euro, R("40"), R("45"), "", "");
        Assert.False(txn.IsBalanced);
        var (choices, _) = svc.RebalanceOptions(txn, euro);
        Assert.DoesNotContain(RebalanceChoice.AdjustCurrentAccount, choices);
        Assert.DoesNotContain(RebalanceChoice.AdjustOtherAccount, choices);

        foreach (var choice in new[] { RebalanceChoice.AdjustCurrentAccount, RebalanceChoice.AdjustOtherAccount })
        {
            foreach (var register in new[] { euro, f.Bank })
            {
                var ex = Assert.Throws<AccountingException>(() => svc.ApplyRebalance(txn, choice, register));
                Assert.Equal(ErrorCode.InvalidState, ex.Code);
            }
        }
        Assert.Equal(R("40"), foreign.Amount);          // the EUR quantity was not overwritten with a USD value
        Assert.Equal(R("45"), foreign.Value);

        Assert.True(svc.ApplyRebalance(txn, RebalanceChoice.AddAdjustingSplit, euro));
        Assert.True(txn.IsBalanced);
        Assert.Equal(R("40"), foreign.Amount);
        txn.Rollback();

        // three splits: "adjust other" is not offered and therefore refused
        var three = f.Book.NewTransaction(null, D(2026, 6, 1), "three");
        three.AddSplit(f.Bank, R("-50"));
        three.AddSplit(f.Food, R("20"));
        three.AddSplit(f.Interest, R("20"));
        Assert.Throws<AccountingException>(() => svc.ApplyRebalance(three, RebalanceChoice.AdjustOtherAccount, f.Bank));
        Assert.True(svc.ApplyRebalance(three, RebalanceChoice.AdjustCurrentAccount, f.Bank));
        Assert.Equal(R("-40"), three.FindSplit(f.Bank)!.Amount);
        three.Rollback();
    }

    // ------------------------------------------------------------------ periods

    [Fact]
    public void Suggested_closing_dates_stay_on_month_end()
    {
        var f = new Fixture();
        f.Deposit(D(2026, 1, 10), "100");
        var a = new PeriodCloseAssistant(f.Book);

        a.Close(new PeriodCloseRequest { ClosingDate = D(2026, 2, 28) });
        Assert.Equal(D(2026, 3, 31), a.SuggestClosingDate());
        Assert.Equal(D(2026, 5, 31), a.SuggestClosingDate(PeriodRecurrence.Quarterly));
        Assert.Equal(D(2027, 2, 28), a.SuggestClosingDate(PeriodRecurrence.Yearly));
        Assert.Equal(D(2026, 3, 7), a.SuggestClosingDate(new PeriodRecurrence(PeriodUnit.Week, 1)));

        a.Close(new PeriodCloseRequest { ClosingDate = D(2026, 4, 30) });
        Assert.Equal(D(2026, 5, 31), a.SuggestClosingDate());

        // a mid-month close keeps its day
        a.Close(new PeriodCloseRequest { ClosingDate = D(2026, 5, 15) });
        Assert.Equal(D(2026, 6, 15), a.SuggestClosingDate());

        Assert.Equal(D(2028, 2, 29), PeriodRecurrence.Yearly.OccurrenceKeepingMonthEnd(D(2027, 2, 28), 1));
        Assert.Equal(D(2026, 11, 30), PeriodRecurrence.Quarterly.OccurrenceKeepingMonthEnd(D(2026, 8, 31), 1));
    }

    [Fact]
    public void A_lock_override_applies_only_to_the_book_it_was_given()
    {
        var a = new Fixture();
        var b = new Fixture();
        var oldA = a.Deposit(D(2025, 3, 10), "100").Transaction;
        var oldB = b.Deposit(D(2025, 3, 10), "100").Transaction;
        PeriodLock.SetLockDate(a.Book, D(2025, 12, 31));
        PeriodLock.SetLockDate(b.Book, D(2025, 12, 31));

        using (PeriodLock.Override(a.Book, "correction in book A"))
        {
            oldA.Edit(t => t.Description = "fixed");
            Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => oldB.Edit(t => t.Description = "sneaked")).Code);
            Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => oldB.Delete()).Code);

            using (PeriodLock.Override(b.Book, "and B"))
            {
                oldB.Edit(t => t.Description = "fixed too");
                using (PeriodLock.Override(a.Book, "nested")) { }
                oldA.Edit(t => t.Description = "still open after the nested scope ended");
            }
            Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => oldB.Edit(t => t.Description = "again")).Code);
            oldA.Edit(t => t.Description = "fixed again");
        }

        Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => oldA.Edit(t => t.Description = "closed")).Code);
        Assert.Equal("fixed again", oldA.Description);
        Assert.Equal("fixed too", oldB.Description);

        // closing book A (which suspends A's lock internally) does not open book B
        a.Deposit(D(2026, 2, 1), "5");
        new PeriodCloseAssistant(a.Book).Close(new PeriodCloseRequest { ClosingDate = D(2026, 3, 31) });
        Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => oldB.Delete()).Code);
    }
}
