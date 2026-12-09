using AccountingSoftware.Audit;
using AccountingSoftware.Business;
using AccountingSoftware.Web.AuditUi;

namespace AccountingSoftware.Web.AuditUi.Tests;

public abstract partial class AuditFlow
{
    protected const string Checking = "Assets:Current Assets:Checking Account", Savings = "Assets:Current Assets:Savings Account", Vehicle = "Assets:Fixed Assets:Vehicle";

    protected static string Raw(Rational value) => Parse.Raw(value);

    /// <summary>What the bank statement at period end shows when it agrees with the books: the book balance less the entries the bank has not cleared yet.</summary>
    protected Rational StatementBalance(string account) => Read(book =>
    {
        var a = book.FindAccountByFullName(account)!;
        var outstanding = a.Splits.Where(s => s.Transaction.PostedDate <= PeriodEnd && !s.Transaction.IsVoided
                                              && (s.ReconcileState != ReconcileState.Reconciled || s.ReconciledDate > PeriodEnd))
            .Aggregate(Rational.Zero, (sum, s) => sum + s.Amount);
        return a.GetBalanceAsOf(PeriodEnd) - outstanding;
    });

    protected void Tab(string id) => ClickSelector("#tab-" + id);

    /// <summary>
    /// Step 11 on its page, tab by tab. <paramref name="checkingStatementShortfall"/> makes the bank statement of the
    /// checking account show that much less than the books can explain (an unexplained reconciliation difference).
    /// </summary>
    protected void Step11_TestsOfDetails(Rational? checkingStatementShortfall = null)
    {
        GoStep(11);
        ClearToasts();

        // ---- cash and bank: re-performance of the bank reconciliations
        Click("Re-perform the reconciliation");
        Assert.Equal("Choose the bank account.", FieldError("Bank account"));
        foreach (string account in new[] { Checking, Savings })
        {
            var statement = StatementBalance(account) - (account == Checking ? checkingStatementShortfall ?? Rational.Zero : Rational.Zero);
            PickAccount("Bank account", account);
            Assert.Equal(PeriodEnd.ToString("yyyy-MM-dd"), ValueOf("Statement date"));
            Fill("Statement balance", Raw(statement));
            Fill("Statement reference", "Statement " + PeriodEnd.ToString("yyyy-MM"));
            Click("Re-perform the reconciliation");
            AssertToast("Bank reconciliation re-performed.", ToastLevel.Success);
        }
        var bank = TableRows("Bank reconciliations re-performed");
        Assert.Equal(2, bank.Count);
        Assert.Contains(bank, r => r[0] == Savings && r[6] == "0.00");
        Assert.Contains(bank, r => r[0] == Checking && r[6] == M(checkingStatementShortfall ?? Rational.Zero));
        AssertNoErrorPanel();

        // ---- confirmations
        Tab("confirmations");
        Click("Select bank confirmations (every bank account)");
        AssertToast("Bank confirmations selected.", ToastLevel.Success);
        Click("Select receivable confirmations...");
        AssertDialog("Select receivable confirmations");
        Check("Confirm every open customer balance");
        Click("Save");
        AssertNoDialog();
        AssertToast("Receivable confirmations selected.", ToastLevel.Success);
        var confirmations = Engagement(e => e.Confirmations.ToList());
        Assert.Contains(confirmations, c => c.Area == AccountArea.CashAndBank);
        var customers = confirmations.Where(c => c.Area == AccountArea.Receivables).ToList();
        Assert.NotEmpty(customers);

        // one customer does not answer: alternative procedures
        var silent = customers[0];
        ClickInRowOf("Confirmations log", r => r[1] == silent.PartyName, "No reply");
        AssertToast("No reply recorded.", ToastLevel.Success);
        ClickInRowOf("Confirmations log", r => r[1] == silent.PartyName, "Alternative procedures");
        AssertDialog("Alternative procedures");
        Click("Save");
        Assert.Equal("This field is required.", FieldError("Alternative procedures performed"));
        Fill("Alternative procedures performed", "Subsequent receipts inspected; invoices and time sheets vouched.");
        Click("Save");
        AssertNoDialog();
        // the others confirm the balance in the books
        foreach (var c in confirmations.Where(c => c.Id != silent.Id))
        {
            ClickInRowOf("Confirmations log", r => r[1] == c.PartyName && r[0] == L.Area(c.Area), "Reply");
            AssertDialog("Record the reply");
            Assert.Equal(Raw(c.BookAmount), ValueOf("Amount confirmed by the party").Replace(",", ""));
            Click("Save");
            AssertNoDialog();
        }
        Assert.All(Engagement(e => e.Confirmations.ToList()), c =>
            Assert.True(c.Status == ConfirmationStatus.AlternativeProceduresPerformed || (c.Status == ConfirmationStatus.Received && c.Difference is null or { IsZero: true }), $"{c.PartyName}: {c.Status}"));
        Assert.Contains(TableRows("Confirmations log"), r => r[1] == silent.PartyName && r[6].StartsWith(L.Of(ConfirmationStatus.AlternativeProceduresPerformed)));
        Assert.DoesNotContain(TableRows("Confirmations log"), r => r[6].Contains("difference open"));
        AssertNoErrorPanel();

        // ---- receivables: aging and allowance, subsequent receipts
        Tab("receivables");
        Click("Run", nth: 0);
        Click("Run", nth: 0);
        Assert.NotNull(Engagement(e => e.Result(AuditTest.AgingAndAllowanceReview)));
        Assert.NotNull(Engagement(e => e.Result(AuditTest.SubsequentReceipts)));

        // ---- liabilities: unrecorded liabilities, one vendor statement
        Tab("liabilities");
        Click("Run");
        Assert.NotNull(Engagement(e => e.Result(AuditTest.UnrecordedLiabilitiesSearch)));
        Click("Reconcile with the books");
        Assert.Equal("Choose the vendor.", FieldError("Vendor"));
        var (vendor, owed) = Read(book =>
        {
            var biz = book.Business();
            var v = biz.Vendors.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).First();
            var total = biz.GetAging(new AgingOptions { Receivable = false, ReportDate = PeriodEnd, Owner = v.Ref, ShowZeroBalances = true }).Rows.Aggregate(Rational.Zero, (a, r) => a + r.Buckets.Total);
            return (v.Name, total);
        });
        Fill("Vendor", vendor);
        Fill("Balance on the vendor's statement", Raw(owed));
        Click("Reconcile with the books");
        AssertToast("Vendor statement reconciled.", ToastLevel.Success);
        Assert.Contains(TableRows("Vendor statements reconciled"), r => r[0] == vendor && r[4] == "0.00");

        // ---- counts and valuation
        Tab("assets");
        var cost = Read(book => book.FindAccountByFullName(Vehicle)!.GetBalanceAsOf(PeriodEnd));
        Assert.True(cost.IsPositive);
        Click("Record the count");
        Assert.Equal("Choose the account counted.", FieldError("Account counted"));
        PickAccount("Account counted", Vehicle);
        Fill("Counted by", "Connor Controller");
        Fill("Count lines", "Delivery van");
        Click("Record the count");
        Assert.Equal("Line 1 is not 'item; quantity; unit cost': Delivery van", FieldError("Count lines"));
        Fill("Count lines", $"Delivery van; 1; {Raw(cost)}");
        Check("The auditor observed the count being performed");
        Click("Record the count");
        AssertToast("Count recorded.", ToastLevel.Success);
        var sheet = Engagement(e => e.CountSheets.Single());
        Assert.True(sheet.Difference.IsZero && sheet.ObservedByAuditor, $"count difference {sheet.Difference}");
        AssertText("observed by the auditor");

        Click("Recompute");
        Assert.Equal("Name the asset.", FieldError("Asset"));
        Fill("Asset", "Delivery van");
        Fill("In service since", new DateOnly(Year - 1, 1, 1));
        Fill("Cost", Raw(cost));
        Fill("Useful life in months", "60");
        Fill("Depreciation recorded for the period", Raw(cost / 5));
        Click("Recompute");
        AssertToast("Depreciation recomputed.", ToastLevel.Success);
        Assert.Contains(TableRows("Depreciation recomputed"), r => r[0] == "Delivery van" && r[6] == "0.00");
        Click("Run", nth: 0);
        Click("Run", nth: 0);
        Assert.NotNull(Engagement(e => e.Result(AuditTest.AdditionsAndDisposalsVouching)));
        Assert.NotNull(Engagement(e => e.Result(AuditTest.InvestmentValuation)));
        AssertNoErrorPanel();

        // ---- detail samples: one per area the program plans a sample for
        Tab("samples");
        AssertText("No detail sample selected yet.");
        var areas = Engagement(e => e.Program.Where(p => p.Test == AuditTest.DetailSampling).Select(p => p.Area).ToList());
        Assert.NotEmpty(areas);
        bool single = false;
        foreach (var area in areas)
        {
            Fill("Area", L.Area(area));
            Click("Select sample");
            AssertToast("Sample selected.", ToastLevel.Success);
            var sample = Engagement(e => e.DetailSamples.Single(s => s.Area == area));
            Assert.All(sample.Items, i => Assert.False(i.Tested));
            if (!single && sample.Items.Count > 1)
            {
                // one item on its own: the audited value is proposed from the books and agreed to the document
                single = true;
                Assert.False(IsEnabled("Evaluate"));                               // not before every item is tested
                Table("Sample items of " + L.Area(area)).QuerySelectorAll("tbody tr")[0].Click();
                Settle();
                AssertDialog("Sample item");
                Fill("Evidence examined", "Agreed to the signed agreement and the bank statement");
                Click("Save");
                AssertNoDialog();
                AssertToast("Sample item recorded.", ToastLevel.Success);
                Assert.Equal(1, Engagement(e => e.DetailSamples.Single(s => s.Area == area).Items.Count(i => i.Tested)));
            }
            if (sample.Items.Count > (single && sample.Items.Count > 1 && Engagement(e => e.DetailSamples.Single(s => s.Area == area).Items.Any(i => i.Tested)) ? 1 : 0))
            {
                Click("Accept the remaining");
                AssertDialog("Accept the remaining items");
                Click("Save");
                Assert.Equal("Describe the evidence examined.", FieldError("Evidence examined"));
                Fill("Evidence examined", "Agreed to supporting documents without exception");
                Click("Save");
                AssertNoDialog();
            }
            else Assert.False(HasButton("Accept the remaining"));                 // a population without entries: nothing to test
            Click("Evaluate");
            AssertToast("Sample evaluated.", ToastLevel.Success);
            var evaluated = Engagement(e => e.DetailSamples.Single(s => s.Area == area));
            Assert.True(evaluated.Evaluated && evaluated.KnownMisstatement.IsZero);
        }
        Assert.True(single, "no sample had more than one item");
        AssertNoErrorPanel();

        // ---- year-end scrutiny
        Tab("yearend");
        Click("Run");
        Assert.NotNull(Engagement(e => e.Result(AuditTest.YearEndScrutiny)));
        AssertText("This engagement has no interim date");
        Assert.Empty(ErrorToasts);
        AssertNoErrorPanel();
    }
}
