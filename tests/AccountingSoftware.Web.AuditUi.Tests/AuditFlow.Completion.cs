using System.Security.Cryptography;
using System.Text;
using AccountingSoftware.Audit;
using AccountingSoftware.Web.AuditUi;

namespace AccountingSoftware.Web.AuditUi.Tests;

public abstract partial class AuditFlow
{
    protected const string Register = "Findings register", Summary = "Summary of identified misstatements";

    /// <summary>Ticks every row of a selectable table that matches (row after row: each tick re-renders the table).</summary>
    protected int SelectRowsOf(string caption, Func<List<string>, bool> match)
    {
        int n = 0;
        while (true)
        {
            var box = Table(caption).QuerySelectorAll("tbody tr").Where(r => match(Cells(r)))
                .Select(r => r.QuerySelector("input[type=checkbox]")).FirstOrDefault(b => b is not null && !b.HasAttribute("checked"));
            if (box is null) return n;
            box.Change(true);
            Settle();
            Assert.True(++n < 200, "the selection does not stick");
        }
    }

    private static bool IsRow(List<string> row, AuditFinding f) => row.Contains(L.Test(f.Test)) && row.Contains(f.Kind) && row.Contains(f.Title);

    /// <summary>Opens a finding of the register (the row click) and returns the text of its dialog.</summary>
    protected string OpenFinding(AuditFinding f)
    {
        ClickRowOf(Register, r => IsRow(r, f));
        AssertDialog(f.Title);
        return Text;
    }

    /// <summary>Control deviations become control deficiencies; in one go, through "Resolve selected".</summary>
    protected void DispositionControlDeviations()
    {
        SignIn(Lead);
        Go("findings");
        ClearToasts();
        var deviations = Findings().Where(f => f.IsControlDeviation && f.Disposition == FindingDisposition.Open).ToList();
        Assert.Equal(4, deviations.Count);
        Assert.Equal(4, SelectRowsOf(Register, r => deviations.Any(f => IsRow(r, f))));
        Click("Resolve selected (4)");
        AssertDialog("Resolve 4 finding(s)");
        Fill("Disposition", L.Of(FindingDisposition.ControlDeficiency));
        Click("Resolve");
        Assert.Equal("Enter an explanation.", FieldError("Explanation (applied to every selected finding)"));
        Fill("Explanation (applied to every selected finding)", "Deviation from the approval and reconciliation controls; reported to management.");
        Click("Resolve");
        AssertNoDialog();
        AssertSuccess("4 finding(s) resolved.");
        Assert.All(Findings().Where(f => f.IsControlDeviation), f => Assert.Equal(FindingDisposition.ControlDeficiency, f.Disposition));
    }

    /// <summary>The findings without an amount, one by one or in bulk; leaves the ones with an amount to the misstatement summary.</summary>
    protected void DispositionFindingsWithoutAmount()
    {
        SignIn(Lead);
        Go("findings");
        ClearToasts();

        // the gap in the invoice numbers is explained
        var gap = Findings().Single(f => f.Kind == "sequence-gap");
        OpenFinding(gap);
        Click("Save disposition");
        Assert.Equal("Enter an explanation.", FieldError("Explanation"));
        Fill("Explanation", "The invoice was saved and deleted before posting; the number is void. Inspected the deletion in the journal.");
        Click("Save disposition");
        AssertNoDialog();
        AssertSuccess("Disposition saved.");
        Assert.Equal(FindingDisposition.Explained, Findings().Single(f => f.Id == gap.Id).Disposition);

        // the unsupported round year-end entry is a misstatement: it has no amount, so the auditor quantifies it
        var unsupported = Findings().Single(f => f.Test == AuditTest.Vouching && f.Kind == "unsupported");
        OpenFinding(unsupported);
        Fill("Disposition", L.Of(FindingDisposition.Misstatement));
        AssertText("Quantify the misstatement");
        Fill("Explanation", "No document supports the entry; management could not explain the income.");
        Click("Save disposition");
        Assert.Equal("Enter the amount, or mark the item as material by nature, or give your reasoning why it is not.", FieldError("Amount by which the books are misstated"));
        Assert.Equal(FindingDisposition.Open, Findings().Single(f => f.Id == unsupported.Id).Disposition);
        Fill("Amount by which the books are misstated", "25000");
        Click("Save disposition");
        AssertNoDialog();
        AssertSuccess("Disposition saved; the misstatement was entered in the summary.");
        var entered = Engagement(e => e.Misstatements.Single(m => m.SourceFindingId == unsupported.Id));
        Assert.Equal(new Rational(25000), entered.Amount);

        // informational findings are dismissed, the remaining ones without an amount explained after inspection
        ResolveSelected(r => r.Contains("Info") && r.Contains(L.Of(FindingDisposition.Open)), FindingDisposition.Dismissed, "Informational; inspected, no exception.");
        var rest = Findings().Where(f => f.Disposition == FindingDisposition.Open && f.Amount is not { IsZero: false }).ToList();
        if (rest.Count > 0)
            ResolveSelected(r => rest.Any(f => IsRow(r, f)) && r.Contains(L.Of(FindingDisposition.Open)), FindingDisposition.Explained, "Payment and entry inspected with the supporting documents; no exception.");
        Assert.All(Findings(), f => Assert.True(f.Disposition != FindingDisposition.Open || f.Amount is { IsZero: false }, $"{f.Test}/{f.Kind} is still open"));
    }

    private void ResolveSelected(Func<List<string>, bool> match, FindingDisposition disposition, string explanation)
    {
        int n = SelectRowsOf(Register, match);
        Assert.True(n > 0, "no finding to select");
        Click($"Resolve selected ({n})");
        AssertDialog($"Resolve {n} finding(s)");
        Fill("Disposition", L.Of(disposition));
        Fill("Explanation (applied to every selected finding)", explanation);
        Click("Resolve");
        AssertNoDialog();
        AssertToast($"{n} finding(s) resolved.", ToastLevel.Success);
    }

    /// <summary>The open findings with an amount are accumulated as misstatements from the register's toolbar, after the confirmation.</summary>
    protected void AccumulateMisstatements(int expected)
    {
        SignIn(Lead);
        Go("misstatements");
        ClearToasts();
        Click($"Treat {expected} open finding(s) with an amount as misstatements...");
        AssertDialog("Treat open findings as misstatements");
        AssertText($"{expected} finding(s) of substantive procedures with an amount");
        Click("Cancel");
        AssertNoDialog();
        Assert.Equal(expected, Findings().Count(f => f.Disposition == FindingDisposition.Open && f.Amount is { IsZero: false }));
        Click($"Treat {expected} open finding(s) with an amount as misstatements...");
        Click("Disposition as misstatements");
        AssertNoDialog();
        AssertSuccess("Summary of identified misstatements updated.");
        Assert.All(Findings().Where(f => f.Amount is { IsZero: false }), f => Assert.Equal(FindingDisposition.Misstatement, f.Disposition));
        Assert.True(HasButton("Update from findings"));
    }

    /// <summary>Management corrects the misstatement with this amount: "Mark as corrected by management" in its dialog.</summary>
    protected void MarkCorrected(string amount)
    {
        ClickRowOf(Summary, r => r[5] == amount);
        AssertDialog("Misstatement");
        Click("Mark as corrected by management");
        AssertNoDialog();
        AssertToast("Marked as corrected.", ToastLevel.Success);
        Assert.Contains(TableRows(Summary), r => r[5] == amount && r[6].StartsWith("Corrected"));
    }

    /// <summary>The partner reviews every performed procedure on the program page; the performer cannot.</summary>
    protected void ReviewProcedures()
    {
        SignIn(Lead);
        Go("program");
        Assert.False(IsEnabled("Review all performed procedures"));              // the lead performed them
        SignIn(Reviewer);
        ClearToasts();
        int performed = Engagement(e => e.Program.Count(p => p.Status == ProcedureStatus.Performed && p.ReviewedBy is null));
        Assert.True(performed > 0);
        Click("Review all performed procedures");
        AssertSuccess($"{performed} procedure(s) reviewed.");
        Assert.All(Engagement(e => e.Program.ToList()), p => Assert.True(p.Status == ProcedureStatus.Performed && p.ReviewedBy == Reviewer, $"{p.Test} ({p.Area}): {p.Status}, reviewed by {p.ReviewedBy}"));
        SignIn(Lead);
    }

    protected void AnswerCompletionChecklists()
    {
        foreach (string tab in new[] { "events", "concern", "reps" })
        {
            Tab(tab);
            Click("Answer all open questions as expected");
        }
        Assert.All(Engagement(e => e.SubsequentEvents.Concat(e.GoingConcern).Concat(e.ManagementRepresentations).ToList()), q => Assert.Equal(q.Expected, q.Answer));
    }

    protected static string Sha256(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>Controls of the page a user could still change something with: enabled inputs other than filters, the engagement selector and row selection.</summary>
    protected List<string> EditableControls() =>
        App.FindAll("input, select, textarea").Where(c => !c.HasAttribute("disabled") && c.Closest("fieldset[disabled]") is null
                && c.GetAttribute("type") != "search" && c.Id != "au-engagement" && c.Closest(".table-pager") is null
                && c.GetAttribute("aria-label") is not ("Select row" or "Select all rows on this page"))
            .Select(c => $"{c.LocalName}#{c.Id} '{c.GetAttribute("aria-label")}'").ToList();
}
