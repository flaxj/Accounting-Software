using AccountingSoftware.Core;

namespace AccountingSoftware.Audit.Tests;

public class RoundTripTests
{
    private static (Book Book, AuditEngagement Engagement, ManualClock Clock) Reload(AuditTestBook t, AuditEngagement e)
    {
        var json = BookSerializer.Serialize(t.Book);
        var clock = new ManualClock(t.Clock.Now);
        var book = BookSerializer.Deserialize(json, clock);
        book.CurrentUser = t.Book.CurrentUser;
        var loaded = book.Audit().Engagements.Get(e.Id);
        // a second save gives the same file: nothing is lost or reordered
        Assert.Equal(json, BookSerializer.Serialize(book));
        return (book, loaded, clock);
    }

    [Fact]
    public void an_issued_engagement_round_trips_through_the_book_file()
    {
        var t = new AuditTestBook();
        var e = t.ReadyForOpinion();
        t.As(AuditTestBook.Senior, () =>
        {
            t.Audit.AddMisstatement(e, new Misstatement { Description = "Accrual missing", Amount = new Rational(4567, 100), Area = AccountArea.Expenses, Classification = MisstatementClassification.OmittedDisclosure });
            t.Audit.AddControlDeficiency(e, new ControlDeficiency { Description = "No backup of the accounting data", Recommendation = "Introduce daily backups." });
            t.Audit.AddEvidence(e, AuditStepId.AccumulateEvidenceAndFormOverallConclusion, new EvidenceItem { Method = EvidenceMethod.Inquiry, Description = "Management representation letter", DocumentReferences = { "wp/Z-1.pdf" } });
        });
        var report = t.Issue(e);
        var (book, x, _) = Reload(t, e);

        Assert.NotSame(e, x);
        Assert.Equal(e.ClientName, x.ClientName);
        Assert.Equal(EngagementStatus.Issued, x.Status);
        Assert.True(x.IsLocked);
        Assert.Equal(e.LeadAuditor, x.LeadAuditor);
        Assert.Equal(e.Team.Select(m => (m.User, m.Role)), x.Team.Select(m => (m.User, m.Role)));
        Assert.Equal(e.Steps.Select(s => (s.Step, s.Status, s.PreparedBy, s.ReviewedBy, s.PreparedAt, s.Conclusion)), x.Steps.Select(s => (s.Step, s.Status, s.PreparedBy, s.ReviewedBy, s.PreparedAt, s.Conclusion)));
        Assert.Equal(e.Materiality!.OverallMateriality, x.Materiality!.OverallMateriality);
        Assert.Equal(e.Materiality.PerformanceMateriality, x.Materiality.PerformanceMateriality);
        Assert.Equal(e.AcceptedAuditRisk, x.AcceptedAuditRisk);
        Assert.Equal(e.RiskAssessments.Select(r => (r.Area, r.InherentRisk, r.ControlRisk, r.PlannedDetectionRisk, r.Extent, r.LikelihoodOfMisstatement)),
                     x.RiskAssessments.Select(r => (r.Area, r.InherentRisk, r.ControlRisk, r.PlannedDetectionRisk, r.Extent, r.LikelihoodOfMisstatement)));
        Assert.Equal(e.Program.Select(p => (p.Id, p.Test, p.Area, p.Status, p.SampleSize, p.PerformedBy, p.ReviewedBy)), x.Program.Select(p => (p.Id, p.Test, p.Area, p.Status, p.SampleSize, p.PerformedBy, p.ReviewedBy)));
        Assert.Equal(e.TestResults.Select(r => (r.Test, r.Area, r.PopulationCount, r.PopulationValue, r.ItemsTested, r.ExceptionCount, r.Seed, r.Conclusion)),
                     x.TestResults.Select(r => (r.Test, r.Area, r.PopulationCount, r.PopulationValue, r.ItemsTested, r.ExceptionCount, r.Seed, r.Conclusion)));
        Assert.Equal(e.Findings.Select(f => (f.Id, f.Key, f.Kind, f.Amount, f.Disposition, f.TransactionId)), x.Findings.Select(f => (f.Id, f.Key, f.Kind, f.Amount, f.Disposition, f.TransactionId)));
        Assert.Equal(e.Analytics.Select(a => (a.Id, a.Key, a.Current, a.Expectation, a.Flagged)), x.Analytics.Select(a => (a.Id, a.Key, a.Current, a.Expectation, a.Flagged)));
        Assert.Equal(e.Confirmations.Select(c => (c.Id, c.PartyName, c.BookAmount, c.Status, c.ConfirmedAmount)), x.Confirmations.Select(c => (c.Id, c.PartyName, c.BookAmount, c.Status, c.ConfirmedAmount)));
        Assert.Equal(e.BankReconciliations.Select(b => (b.AccountId, b.StatementBalance, b.Difference)), x.BankReconciliations.Select(b => (b.AccountId, b.StatementBalance, b.Difference)));
        Assert.Equal(e.DetailSamples.Select(s => (s.Id, s.Area, s.Seed, s.Interval, s.Items.Count, s.Evaluated)), x.DetailSamples.Select(s => (s.Id, s.Area, s.Seed, s.Interval, s.Items.Count, s.Evaluated)));
        Assert.Equal(e.DetailSamples.SelectMany(s => s.Items).Select(i => (i.SplitId, i.BookValue, i.AuditedValue)), x.DetailSamples.SelectMany(s => s.Items).Select(i => (i.SplitId, i.BookValue, i.AuditedValue)));
        Assert.NotEmpty(x.DetailSamples);
        Assert.NotEmpty(x.TestResults);
        Assert.Equal(new Rational(4567, 100), x.Misstatements.Single().Amount);
        Assert.Equal(MisstatementClassification.OmittedDisclosure, x.Misstatements.Single().Classification);
        Assert.Equal("No backup of the accounting data", x.ControlDeficiencies.Single().Description);
        Assert.Equal(e.Acceptance.Checklist.Select(c => (c.Key, c.Answer)), x.Acceptance.Checklist.Select(c => (c.Key, c.Answer)));
        Assert.True(x.Acceptance.Accepted);
        Assert.Equal(e.Independence.Statement, x.Independence.Statement);
        Assert.Equal(e.Understanding.Select(u => (u.Area, u.Response)), x.Understanding.Select(u => (u.Area, u.Response)));
        Assert.Equal(e.BusinessRisks.Single().Description, x.BusinessRisks.Single().Description);
        Assert.Equal(e.BusinessRisks.Single().AffectedAreas, x.BusinessRisks.Single().AffectedAreas);
        Assert.Equal(e.PriceList.Single().UnitPrice, x.PriceList.Single().UnitPrice);
        Assert.Equal(e.Settings.AuthorizationThreshold, x.Settings.AuthorizationThreshold);
        Assert.Equal(e.Settings.AllowanceRates, x.Settings.AllowanceRates);
        Assert.Equal("wp/Z-1.pdf", x.Step(AuditStepId.AccumulateEvidenceAndFormOverallConclusion).Evidence.Single(v => v.Key is null).DocumentReferences.Single());
        Assert.Equal(e.GoingConcern.Select(c => (c.Key, c.Answer)), x.GoingConcern.Select(c => (c.Key, c.Answer)));
        Assert.Equal(e.Opinion!.Selected, x.Opinion!.Selected);
        Assert.Equal(e.Opinion.RecommendationReasons, x.Opinion.RecommendationReasons);
        Assert.Equal(report.Text, x.Report!.Text);
        Assert.Equal(report.Html, x.Report.Html);
        Assert.Equal(report.Hash, x.Report.Hash);
        Assert.Equal(report.ManagementLetter, x.Report.ManagementLetter);
        Assert.Equal(e.Trail.Select(a => (a.Sequence, a.At, a.User, a.Action, a.Detail, a.Step)), x.Trail.Select(a => (a.Sequence, a.At, a.User, a.Action, a.Detail, a.Step)));

        // after loading: the report still verifies, the summary is the same and the lock holds
        var audit = book.Audit();
        Assert.True(audit.VerifyReport(x));
        var (s1, s2) = (t.Audit.GetMisstatementSummary(e), audit.GetMisstatementSummary(x));
        Assert.Equal((s1.Materiality, s1.UncorrectedTotal, s1.LargestUncorrected, s1.Material), (s2.Materiality, s2.UncorrectedTotal, s2.LargestUncorrected, s2.Material));
        Assert.Equal(report.Text, audit.PreviewReport(x, report.ReportDate).Text);
        var ex = Assert.Throws<AccountingException>(() => book.Execute(AuditTestBook.Partner, _ => audit.AddNote(x, AuditStepId.IssueAuditReport, "late")));
        Assert.Equal(ErrorCode.ReadOnly, ex.Code);
    }

    [Fact]
    public void an_engagement_in_progress_can_be_continued_after_loading()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.Plan(e);
        t.LoadPrices(e);
        t.As(AuditTestBook.Senior, () => t.Audit.RunTestsOfControls(e));
        var (book, x, clock) = Reload(t, e);
        var audit = book.Audit();
        Assert.Equal(EngagementStatus.InProgress, x.Status);
        Assert.Equal(StepStatus.InProgress, x.Step(AuditStepId.PerformTestsOfControls).Status);
        Assert.Equal(4, x.TestResults.Count);

        // the same test gives the same sample and result on the loaded book
        var options = new TestOptions { SampleSize = 10, Seed = 5 };
        var before = t.As(AuditTestBook.Senior, () => t.Audit.RunVouching(e, options));
        var after = book.Execute(AuditTestBook.Senior, _ => audit.RunVouching(x, options));
        Assert.Equal((before.PopulationCount, before.PopulationValue, before.ItemsTested, before.ExceptionCount, before.Seed), (after.PopulationCount, after.PopulationValue, after.ItemsTested, after.ExceptionCount, after.Seed));

        // and the engagement can be continued there
        book.Execute(AuditTestBook.Senior, _ =>
        {
            audit.RunSubstantiveTestsOfTransactions(x, TestOptions.All);
            audit.CompleteStep(x, AuditStepId.PerformTestsOfControls);
            audit.CompleteStep(x, AuditStepId.PerformSubstantiveTestsOfTransactions);
        });
        book.Execute(AuditTestBook.Partner, _ => { audit.ReviewStep(x, AuditStepId.PerformTestsOfControls); audit.ReviewStep(x, AuditStepId.PerformSubstantiveTestsOfTransactions); });
        book.Execute(AuditTestBook.Senior, _ => audit.AssessLikelihoodOfMisstatement(x));
        Assert.All(x.RiskAssessments.Where(r => r.InScope), r => Assert.Equal(Likelihood.Low, r.LikelihoodOfMisstatement));
        var again = BookSerializer.Deserialize(BookSerializer.Serialize(book), clock).Audit().Engagements.Get(x.Id);
        Assert.Equal(x.Trail.Count, again.Trail.Count);
        Assert.Equal(x.TestResults.Count, again.TestResults.Count);
    }

    [Fact]
    public void a_book_holds_several_engagements_independently()
    {
        var t = new AuditTestBook();
        var e1 = t.NewEngagement();
        var e2 = t.As(AuditTestBook.Senior, () => t.Audit.CreateEngagement("Widget Works Ltd (interim review)", new DateOnly(2025, 1, 1), new DateOnly(2025, 6, 30)));
        t.Accept(e1);
        Assert.Equal(AuditTestBook.Senior, e2.LeadAuditor);
        Assert.Equal(StepStatus.NotStarted, e2.Step(AuditStepId.AcceptClientAndPerformInitialPlanning).Status);
        Assert.Equal(new Rational(15000), t.Audit.GetFinancials(e2).TotalRevenue);
        Assert.Equal(2, t.Audit.Engagements.Count());
        var book = BookSerializer.Deserialize(BookSerializer.Serialize(t.Book), new ManualClock(t.Clock.Now));
        Assert.Equal(2, book.Audit().Engagements.Count());
    }
}
