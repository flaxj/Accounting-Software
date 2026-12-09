using AngleSharp.Dom;
using AccountingSoftware.Audit;
using AccountingSoftware.Web.AuditUi;

namespace AccountingSoftware.Web.AuditUi.Tests;

public abstract partial class AuditFlow
{
    // ------------------------------------------------------------------ tables

    private IElement Table(string caption)
    {
        var tables = FindAll("table").Where(t => Norm(t.QuerySelector("caption")?.TextContent) == caption).ToList();
        Assert.True(tables.Count == 1, $"{tables.Count} tables have the caption '{caption}'.");
        return tables[0];
    }

    private static List<string> Cells(IElement row) => row.QuerySelectorAll("td, th").Select(c => Norm(c.TextContent)).ToList();

    private IElement Row(string caption, Func<List<string>, bool> match)
    {
        var rows = Table(caption).QuerySelectorAll("tbody tr").Where(r => match(Cells(r))).ToList();
        Assert.True(rows.Count == 1, $"{rows.Count} rows of '{caption}' match. Rows: {string.Join(" || ", TableRows(caption).Select(r => string.Join(" | ", r)))}");
        return rows[0];
    }

    /// <summary>Clicks the one row of the table whose cells match (the row click of a DataTable).</summary>
    protected void ClickRowOf(string caption, Func<List<string>, bool> match)
    {
        Row(caption, match).Click();
        Settle();
    }

    /// <summary>Clicks a button inside the one row of the table whose cells match.</summary>
    protected void ClickInRowOf(string caption, Func<List<string>, bool> match, string button)
    {
        var buttons = Row(caption, match).QuerySelectorAll("button").Where(b => Norm(b.TextContent) == button).ToList();
        Assert.True(buttons.Count == 1, $"{buttons.Count} buttons '{button}' in the row.");
        Assert.False(buttons[0].HasAttribute("disabled"), $"'{button}' is disabled.");
        buttons[0].Click();
        Settle();
    }

    /// <summary>Ticks the selection box of the one row of a selectable table whose cells match.</summary>
    protected void SelectRowOf(string caption, Func<List<string>, bool> match)
    {
        Row(caption, match).QuerySelector("input[type=checkbox]")!.Change(true);
        Settle();
    }

    /// <summary>Opens every collapsed "Show n finding(s)" list of the page.</summary>
    protected void ExpandFindings()
    {
        while (FindAll("button[aria-expanded='false']").Count > 0) ClickSelector("button[aria-expanded='false']");
    }

    // ------------------------------------------------------------------ Phase II

    protected void Step7_TestsOfControls()
    {
        var defects = Defects();
        GoStep(7);
        AssertText("so the tests of controls must be performed");
        AssertText("Run the tests to see the deviation rates.");

        // completing without the planned tests is refused
        Click("Complete step");
        Assert.Contains(InlineErrors, x => x.Contains("Planned procedure not performed"));
        ClearToasts();

        Fill("Items examined", "Whole population");
        Click("Run all four tests of controls");
        AssertSuccess("Procedures performed.");
        Assert.Equal(4, Engagement(e => e.TestResults.Count(r => r.ControlEffective is not null)));
        Assert.False(HasButton("Keep control risk at maximum and skip the tests of controls"));      // no skipping once tests were run

        var unapproved = FindingOf(AuditTest.TransactionAuthorization, "unapproved", defects["unapprovedPayment"]);
        var selfApproved = FindingOf(AuditTest.TransactionAuthorization, "self-approved", defects["selfApproved"]);
        var segregation = FindingOf(AuditTest.SegregationOfDuties, "enter-and-approve", defects["selfApproved"]);
        var unreconciled = FindingOf(AuditTest.AccountReconciliations, "not-reconciled-to-period-end", defects["unreconciledFinalMonth"]);
        Assert.All(new[] { unapproved, selfApproved, segregation, unreconciled }, f => Assert.True(f.IsControlDeviation));

        ExpandFindings();
        var authorization = TableRows("Findings of " + L.Test(AuditTest.TransactionAuthorization));
        Assert.Contains(authorization, r => r.Contains("unapproved") && r.Contains(unapproved.Title));
        Assert.Contains(authorization, r => r.Contains("self-approved") && r.Contains(selfApproved.Title));
        Assert.Contains(TableRows("Findings of " + L.Test(AuditTest.SegregationOfDuties)), r => r.Contains("enter-and-approve"));
        Assert.Contains(TableRows("Findings of " + L.Test(AuditTest.AccountReconciliations)), r => r.Contains("not-reconciled-to-period-end"));

        // the control that failed cannot be relied on: control risk goes to maximum
        var evaluation = TableRows("Deviation evaluation per test of controls");
        Assert.Equal(4, evaluation.Count);
        // two deviations in 149 approvals stay below the tolerable rate; one of three accounts not reconciled does not
        Assert.Contains(evaluation, r => r[0] == L.Test(AuditTest.TransactionAuthorization) && r[2] == "2" && r[^1] == "Effective: reliance supported");
        Assert.Contains(evaluation, r => r[0] == L.Test(AuditTest.AccountReconciliations) && r[2] == "1" && r[^1] == "Not effective: control risk to maximum");
        Assert.Equal(RiskLevel.Maximum, Engagement(e => e.Risk(AccountArea.CashAndBank)!.RevisedControlRisk));
        Assert.Contains(TableRows("Risk assessment per account area"), r => r[0] == L.Area(AccountArea.CashAndBank) && r[5] == L.Of(RiskLevel.Maximum));
        AssertNoErrors();
        CompleteAndReview(7);
    }

    protected void LoadDemoPriceList()
    {
        AssertText("Not loaded");
        Click("Load price list");
        AssertInlineError("Enter at least one item with its unit price.");
        Click("Fill in the demo company's approved price list");
        Assert.Contains("Workshop day; 1500.00", ValueOf("Price list"));
        Click("Load price list");
        AssertToast("Price list loaded: 4 item(s).", ToastLevel.Success);
        Assert.Equal(new Rational(1500), Engagement(e => e.PriceList.Single(p => p.Item == "Workshop day").UnitPrice));
        Assert.Contains(TableRows("Approved price list"), r => r[0] == "Workshop day" && r[1] == "1,500.00");
    }

    protected void Step8_SubstantiveTests()
    {
        var defects = Defects();
        GoStep(8);
        LoadDemoPriceList();
        ClearToasts();
        Fill("Items examined", "Whole population");
        Click("Run all nine substantive tests of transactions");
        AssertSuccess("Procedures performed.");
        Assert.Equal(9, Engagement(e => e.TestResults.Count(r => r.Step == AuditStepId.PerformSubstantiveTestsOfTransactions)));

        var price = FindingOf(AuditTest.PricingAccuracy, "price-deviation", defects["offPriceInvoice"]);
        var duplicate = FindingOf(AuditTest.DuplicateDetection, "duplicate-transaction", defects["duplicatePayment"]);
        var cutoff = FindingOf(AuditTest.Cutoff, "recorded-early", defects["cutoffInvoice"]);
        var unsupported = FindingOf(AuditTest.Vouching, "unsupported", defects["roundPeriodEndEntry"]);
        var gap = Assert.Single(Findings(), f => f.Test == AuditTest.SequenceCompleteness && f.Kind == "sequence-gap");

        ExpandFindings();
        foreach (var f in new[] { price, duplicate, cutoff, unsupported, gap })
            Assert.Contains(TableRows("Findings of " + L.Test(f.Test)), r => r.Contains(f.Kind) && r.Contains(f.Title));

        // exactly the seeded defects: five exceptions of the substantive tests, and with the tests of controls
        // four control deviations (defect 2 is reported by two tests)
        var exceptions = Findings().Where(f => f.Severity != FindingSeverity.Info).ToList();
        Assert.True(exceptions.Count == (StatusOf(7) == StepStatus.NotApplicable ? 5 : 9), "Exceptions: " + string.Join(" | ", exceptions.Select(f => $"{f.Test}/{f.Kind} '{f.Title}'")));
        AssertNoErrors();
        CompleteAndReview(8);
    }

    protected void Step9_Likelihood()
    {
        GoStep(9);
        Click("Assess the likelihood of misstatement");
        AssertSuccess("Likelihood of misstatement assessed.");
        Assert.All(Engagement(e => e.RiskAssessments.Where(r => r.InScope).ToList()), r => Assert.NotNull(r.LikelihoodOfMisstatement));
        AssertText("0 area(s) in scope not yet assessed");

        // an override needs a justification
        string area = L.Area(AccountArea.Equity);
        ClickInRowOf("Likelihood of misstatement per area", r => r[0] == area, "Override...");
        AssertDialog("Override the likelihood of misstatement: " + area);
        Fill("Likelihood of misstatement", L.Of(Likelihood.Moderate));
        Click("Override");
        Assert.Equal("Justify the override.", FieldError("Justification"));
        Fill("Justification", "Year-end journal entries affect retained earnings.");
        Click("Override");
        AssertNoDialog();
        AssertSuccess("Likelihood overridden.");
        var equity = Engagement(e => e.Risk(AccountArea.Equity)!);
        Assert.True(equity.LikelihoodOverridden);
        Assert.Equal(Likelihood.Moderate, equity.LikelihoodOfMisstatement);
        Assert.Contains(TableRows("Likelihood of misstatement per area"), r => r[0] == area && r[3].Contains("Overridden"));
        AssertNoErrors();
        CompleteAndReview(9);
    }

    // ------------------------------------------------------------------ Phase III

    protected void Step10_Analytics()
    {
        GoStep(10);
        Click("Run analytical procedures");
        AssertSuccess("Analytical procedures performed.");
        var flagged = Engagement(e => e.Analytics.Where(a => a.Flagged).ToList());
        Assert.NotEmpty(flagged);
        AssertText($"{flagged.Count} flagged fluctuation(s) to explain");

        // the first one on its own, through the row's dialog
        var first = flagged[0];
        Click(L.Test(first.Test));                                               // the tab of its procedure
        string caption = L.Test(first.Test);
        ClickRowOf(caption, r => r[1] == first.Label && r[^1].Contains("Flagged: explain"));
        AssertDialog(first.Label);
        Click("Save explanation");
        Assert.Equal("Enter the explanation.", FieldError("Explanation"));
        Fill("Explanation", "Explained by management: new customer contracts; agreed to the signed contracts.");
        Click("Save explanation");
        AssertNoDialog();
        AssertSuccess("Explanation saved.");
        Assert.True(Engagement(e => e.Analytics.Single(a => a.Id == first.Id).Corroborated));

        // the others procedure by procedure with "explain selected"
        foreach (var test in flagged.Select(a => a.Test).Distinct())
        {
            Click(L.Test(test));
            for (int guard = 0; guard < 20 && Engagement(e => e.Analytics.Any(a => a.Test == test && a.Flagged && a.Explanation.Length == 0)); guard++)
            {
                Check("Select all rows on this page", nth: 0);
                Click("Explain selected");
                Fill("Explanation", "Inquiry of management, corroborated to invoices, contracts and the budget file.");
                Click("Save explanation");
                AssertNoDialog();
            }
        }
        Assert.All(Engagement(e => e.Analytics.Where(a => a.Flagged).ToList()), a => Assert.False(string.IsNullOrWhiteSpace(a.Explanation)));
        AssertText("All flagged fluctuations explained");

        Click("Ratio and trend charts");
        AssertText("Monthly trend: revenue, expenses and net income");
        AssertNoErrors();
        CompleteAndReview(10);
    }
}
