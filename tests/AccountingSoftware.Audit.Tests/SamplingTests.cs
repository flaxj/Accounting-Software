using AccountingSoftware.Core;

namespace AccountingSoftware.Audit.Tests;

public class SamplingTests
{
    private static List<SamplingItem> Population(int count = 200)
    {
        var list = new List<SamplingItem>();
        for (int i = 1; i <= count; i++)
            list.Add(new SamplingItem(new Guid(i, 0, 0, new byte[8]), new Rational(i * 37 % 500 + 10), i % 3 == 0 ? "A" : "B"));
        return list;
    }

    [Theory]
    [InlineData(SamplingMethod.Random)]
    [InlineData(SamplingMethod.Systematic)]
    [InlineData(SamplingMethod.Stratified)]
    [InlineData(SamplingMethod.MonetaryUnit)]
    public void the_same_seed_gives_the_same_sample_and_another_seed_a_different_one(SamplingMethod method)
    {
        var population = Population();
        var a = SamplingService.Select(method, population, 25, 42);
        var b = SamplingService.Select(method, population, 25, 42);
        var c = SamplingService.Select(method, population, 25, 43);
        Assert.Equal(a.Items.Select(i => i.Id), b.Items.Select(i => i.Id));
        Assert.NotEqual(a.Items.Select(i => i.Id), c.Items.Select(i => i.Id));
        Assert.Equal(200, a.PopulationCount);
        Assert.InRange(a.Items.Count, 20, 30);
        Assert.Equal(a.Items.Count, a.Items.Select(i => i.Id).Distinct().Count());
    }

    [Fact]
    public void the_generator_is_stable_across_runs()
    {
        var g = new SamplingService.Generator(1);
        var first = new[] { g.Next(1000), g.Next(1000), g.Next(1000) };
        var h = new SamplingService.Generator(1);
        Assert.Equal(first, new[] { h.Next(1000), h.Next(1000), h.Next(1000) });
        Assert.All(first, v => Assert.InRange(v, 0, 999));
        var f = new SamplingService.Generator(7).NextFraction();
        Assert.True(f >= Rational.Zero && f < Rational.One);
    }

    [Fact]
    public void random_sampling_returns_exactly_the_requested_size_in_population_order()
    {
        var population = Population(50);
        var s = SamplingService.Random(population, 10, 5);
        Assert.Equal(10, s.Items.Count);
        var order = s.Items.Select(i => population.IndexOf(i)).ToList();
        Assert.Equal(order.OrderBy(x => x), order);
        Assert.True(SamplingService.Random(population, 80, 5).IsWholePopulation);
    }

    [Fact]
    public void systematic_sampling_takes_every_kth_item()
    {
        var population = Population(100);
        var s = SamplingService.Systematic(population, 10, 3);
        Assert.Equal(10, s.Items.Count);
        Assert.Equal(new Rational(10), s.Interval!.Value);
        var idx = s.Items.Select(i => population.IndexOf(i)).ToList();
        for (int i = 1; i < idx.Count; i++) Assert.Equal(10, idx[i] - idx[i - 1]);
    }

    [Fact]
    public void monetary_unit_sampling_always_selects_items_larger_than_the_interval()
    {
        var population = Population(100).ToList();
        var big = new SamplingItem(Guid.NewGuid(), 100_000);
        population.Insert(40, big);
        var s = SamplingService.MonetaryUnit(population, 20, 9);
        Assert.Contains(big, s.Items);
        Assert.NotNull(s.Interval);
        Assert.Equal(s.PopulationValue / 20, s.Interval!.Value);
        // zero-value items cannot be hit
        var zero = new SamplingItem(Guid.NewGuid(), 0);
        Assert.DoesNotContain(zero, SamplingService.MonetaryUnit(population.Append(zero).ToList(), 50, 9).Items);
    }

    [Fact]
    public void stratified_sampling_covers_every_stratum_and_takes_individually_significant_items()
    {
        var population = Population(90);
        var s = SamplingService.Stratified(population, 12, 11, individuallySignificant: 500);
        Assert.Contains(s.Items, i => i.Stratum == "A");
        Assert.Contains(s.Items, i => i.Stratum == "B");
        Assert.All(population.Where(i => i.BookValue >= 500), i => Assert.Contains(i, s.Items));
    }

    [Fact]
    public void sample_size_follows_the_monetary_unit_formula()
    {
        // 1,000,000 x 3.00 / 50,000 = 60 at 5 % risk
        Assert.Equal(60, SamplingService.SampleSize(1_000_000, 50_000, 0, new Rational(5, 100)));
        // expected misstatement widens it: 1,000,000 x 3.00 / (50,000 - 10,000 x 1.6) = 88.2 -> 89
        Assert.Equal(89, SamplingService.SampleSize(1_000_000, 50_000, 10_000, new Rational(5, 100)));
        // lower confidence, smaller sample; capped by the population count
        Assert.Equal(47, SamplingService.SampleSize(1_000_000, 50_000, 0, new Rational(10, 100)));
        Assert.Equal(30, SamplingService.SampleSize(1_000_000, 50_000, 0, new Rational(5, 100), populationCount: 30));
        Assert.Equal(new Rational(300, 100), SamplingService.ConfidenceFactor(new Rational(5, 100)));
        Assert.Equal(new Rational(300, 100), SamplingService.ConfidenceFactor(new Rational(7, 100)));   // between rows: the stricter row
        Assert.Equal(60, SamplingService.AttributeSampleSize(new Rational(5, 100), 0, new Rational(5, 100)));
        var ex = Assert.Throws<AccountingException>(() => SamplingService.SampleSize(1000, 100, 100, new Rational(5, 100)));
        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
    }

    [Fact]
    public void misstatements_are_projected_to_the_population()
    {
        // ratio: 30 misstated in 1,000 sampled -> 3 % of 50,000 = 1,500
        var ratio = SamplingService.ProjectRatio(new[] { new SampleObservation(600, 30), new SampleObservation(400, 0) }, 50_000);
        Assert.Equal(new Rational(30), ratio.KnownMisstatement);
        Assert.Equal(new Rational(1500), ratio.ProjectedMisstatement);

        // monetary unit: tainting 10 % x interval 5,000 = 500; an item above the interval counts as found
        var mus = SamplingService.ProjectMonetaryUnit(new[] { new SampleObservation(1000, 100), new SampleObservation(8000, 250), new SampleObservation(2000, 0) }, 5000, new Rational(5, 100));
        Assert.Equal(new Rational(350), mus.KnownMisstatement);
        Assert.Equal(new Rational(750), mus.ProjectedMisstatement);
        Assert.Equal(new Rational(750 + 15000), mus.UpperLimit);

        var strata = SamplingService.ProjectStratified(
            new[] { new SampleObservation(100, 10, "A"), new SampleObservation(100, 0, "B") },
            new Dictionary<string, Rational> { ["A"] = 1000, ["B"] = 5000 });
        Assert.Equal(new Rational(100), strata.ProjectedMisstatement);
    }

    [Fact]
    public void the_audit_risk_model_gives_planned_detection_risk_and_extent()
    {
        var aar = new Rational(5, 100);
        // PDR = AAR / (IR x CR)
        Assert.Equal(new Rational(5, 100), RiskModel.PlannedDetectionRisk(aar, RiskLevel.Maximum, RiskLevel.Maximum));
        Assert.Equal(aar / (new Rational(6, 10) * new Rational(4, 10)), RiskModel.PlannedDetectionRisk(aar, RiskLevel.Moderate, RiskLevel.Low));
        Assert.Equal(Rational.One, RiskModel.PlannedDetectionRisk(new Rational(50, 100), RiskLevel.Low, RiskLevel.Low));
        Assert.Equal(EvidenceExtent.Extensive, RiskModel.ExtentFor(new Rational(5, 100)));
        Assert.Equal(EvidenceExtent.Substantial, RiskModel.ExtentFor(new Rational(20, 100)));
        Assert.Equal(EvidenceExtent.Moderate, RiskModel.ExtentFor(new Rational(31, 100)));
        Assert.Equal(EvidenceExtent.Minimal, RiskModel.ExtentFor(new Rational(80, 100)));
        Assert.Equal(SubstantiveApproach.AnalyticalProceduresEmphasis, RiskModel.ApproachFor(RiskLevel.Low));
        Assert.Equal(SubstantiveApproach.TestsOfDetailsEmphasis, RiskModel.ApproachFor(RiskLevel.Maximum));
        Assert.Throws<AccountingException>(() => RiskModel.PlannedDetectionRisk(Rational.Zero, RiskLevel.Low, RiskLevel.Low));
    }
}
