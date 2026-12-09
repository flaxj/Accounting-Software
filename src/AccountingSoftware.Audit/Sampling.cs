using System.Numerics;
using AccountingSoftware.Core;

namespace AccountingSoftware.Audit;

/// <summary>An item of a population to sample from.</summary>
/// <param name="Id">Identity of the item (split, transaction, invoice ...).</param>
/// <param name="BookValue">Recorded amount; its absolute value is the item's weight.</param>
/// <param name="Stratum">Optional stratum label for stratified sampling.</param>
public sealed record SamplingItem(Guid Id, Rational BookValue, string Stratum = "");

/// <summary>A selected sample.</summary>
/// <param name="Method">How it was selected.</param>
/// <param name="Seed">The seed used; the same seed and population give the same sample.</param>
/// <param name="Items">The selected items, in population order.</param>
/// <param name="PopulationCount">Number of items in the population.</param>
/// <param name="PopulationValue">Sum of the absolute book values of the population.</param>
/// <param name="Interval">Sampling interval (systematic: items; monetary unit: money), when one applies.</param>
public sealed record SampleSelection(SamplingMethod Method, int Seed, IReadOnlyList<SamplingItem> Items, int PopulationCount,
    Rational PopulationValue, Rational? Interval)
{
    /// <summary>True when every population item was selected.</summary>
    public bool IsWholePopulation => Items.Count >= PopulationCount;
}

/// <summary>An audited sample item: book value and the misstatement found (book less audited).</summary>
public sealed record SampleObservation(Rational BookValue, Rational Misstatement, string Stratum = "");

/// <summary>Projection of sample misstatements to the population.</summary>
/// <param name="KnownMisstatement">Net misstatement found in the sample.</param>
/// <param name="ProjectedMisstatement">Net misstatement projected to the population (includes the known part).</param>
/// <param name="UpperLimit">Projected misstatement (absolute) plus basic precision, where the method provides one.</param>
public sealed record MisstatementProjection(Rational KnownMisstatement, Rational ProjectedMisstatement, Rational UpperLimit);

/// <summary>
/// Deterministic audit sampling: random, systematic, stratified and monetary-unit selection, sample-size calculation
/// and projection of misstatements. Given the same seed and the same population (in the same order) every method
/// returns the same sample on every machine; the generator is a fixed SplitMix64, not <see cref="Random"/>.
/// </summary>
public static class SamplingService
{
    /// <summary>Deterministic pseudo-random generator (SplitMix64).</summary>
    public sealed class Generator
    {
        private ulong _state;
        /// <summary>Creates a generator for a seed.</summary>
        public Generator(int seed) => _state = unchecked((ulong)seed * 0x9E3779B97F4A7C15UL + 0x2545F4914F6CDD1DUL);
        /// <summary>Next 64 random bits.</summary>
        public ulong NextUInt64()
        {
            _state += 0x9E3779B97F4A7C15UL;
            ulong z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
        /// <summary>A uniformly distributed integer in [0, exclusiveMax).</summary>
        public int Next(int exclusiveMax)
        {
            if (exclusiveMax <= 0) throw new ArgumentOutOfRangeException(nameof(exclusiveMax));
            ulong bound = (ulong)exclusiveMax, limit = ulong.MaxValue - ulong.MaxValue % bound;
            ulong v;
            do v = NextUInt64(); while (v >= limit);
            return (int)(v % bound);
        }
        /// <summary>An exact fraction in [0, 1) with 32 random bits.</summary>
        public Rational NextFraction() => new(new BigInteger(NextUInt64() >> 32), BigInteger.One << 32);
    }

    private static Rational Total(IReadOnlyList<SamplingItem> p) => p.Aggregate(Rational.Zero, (a, i) => a + i.BookValue.Abs()).Reduce();

    private static void Check(IReadOnlyList<SamplingItem> population, int sampleSize)
    {
        ArgumentNullException.ThrowIfNull(population);
        if (sampleSize < 0) throw new AccountingException(ErrorCode.InvalidArgument, "Sample size cannot be negative.");
    }

    /// <summary>Simple random sampling without replacement.</summary>
    public static SampleSelection Random(IReadOnlyList<SamplingItem> population, int sampleSize, int seed)
    {
        Check(population, sampleSize);
        int n = Math.Min(sampleSize, population.Count);
        var idx = Enumerable.Range(0, population.Count).ToArray();
        var g = new Generator(seed);
        for (int i = 0; i < n; i++) { int j = i + g.Next(idx.Length - i); (idx[i], idx[j]) = (idx[j], idx[i]); }
        var chosen = idx.Take(n).OrderBy(i => i).Select(i => population[i]).ToList();
        return new SampleSelection(SamplingMethod.Random, seed, chosen, population.Count, Total(population), null);
    }

    /// <summary>Systematic sampling: every k-th item from a random start, k = population / sample size.</summary>
    public static SampleSelection Systematic(IReadOnlyList<SamplingItem> population, int sampleSize, int seed)
    {
        Check(population, sampleSize);
        int n = Math.Min(sampleSize, population.Count);
        var chosen = new List<SamplingItem>();
        Rational? interval = null;
        if (n > 0)
        {
            var k = new Rational(population.Count, n);
            interval = k;
            var pos = k * new Generator(seed).NextFraction();
            for (int i = 0; i < n; i++, pos += k)
                chosen.Add(population[Math.Min(population.Count - 1, Floor(pos))]);
        }
        return new SampleSelection(SamplingMethod.Systematic, seed, chosen.Distinct().ToList(), population.Count, Total(population), interval);
    }

    /// <summary>
    /// Stratified sampling. Items are grouped by <see cref="SamplingItem.Stratum"/>; items whose absolute value is at
    /// least <paramref name="individuallySignificant"/> are all selected; the rest of the sample is allocated to the
    /// strata in proportion to their value (at least one item per stratum) and drawn at random within each stratum.
    /// </summary>
    public static SampleSelection Stratified(IReadOnlyList<SamplingItem> population, int sampleSize, int seed, Rational? individuallySignificant = null)
    {
        Check(population, sampleSize);
        var selected = new HashSet<Guid>();
        var rest = new List<SamplingItem>();
        foreach (var item in population)
        {
            if (individuallySignificant is { } t && item.BookValue.Abs() >= t) selected.Add(item.Id);
            else rest.Add(item);
        }
        int remaining = Math.Max(0, Math.Min(sampleSize, population.Count) - selected.Count);
        var strata = rest.GroupBy(i => i.Stratum).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.ToList()).ToList();
        var total = Total(rest);
        int s = 0;
        foreach (var stratum in strata)
        {
            if (remaining <= 0) break;
            int alloc = total.IsZero ? (int)Math.Ceiling(remaining / (double)strata.Count) : Ceiling(Total(stratum) * remaining / total);
            alloc = Math.Clamp(alloc, 1, stratum.Count);
            foreach (var item in Random(stratum, alloc, unchecked(seed + 7919 * ++s)).Items) selected.Add(item.Id);
        }
        var chosen = population.Where(i => selected.Contains(i.Id)).ToList();
        return new SampleSelection(SamplingMethod.Stratified, seed, chosen, population.Count, Total(population), null);
    }

    /// <summary>
    /// Monetary-unit sampling (probability proportional to size): interval = population value / sample size, random
    /// start, one hit every interval along the cumulative absolute value. Items at least as large as the interval are
    /// always selected. Zero-value items cannot be selected.
    /// </summary>
    public static SampleSelection MonetaryUnit(IReadOnlyList<SamplingItem> population, int sampleSize, int seed)
    {
        Check(population, sampleSize);
        var total = Total(population);
        if (sampleSize == 0 || total.IsZero)
            return new SampleSelection(SamplingMethod.MonetaryUnit, seed, Array.Empty<SamplingItem>(), population.Count, total, null);
        var interval = (total / sampleSize).Reduce();
        var next = (interval * new Generator(seed).NextFraction()).Reduce();
        var cumulative = Rational.Zero;
        var chosen = new List<SamplingItem>();
        foreach (var item in population)
        {
            var value = item.BookValue.Abs();
            if (value.IsZero) continue;
            cumulative = (cumulative + value).Reduce();
            bool hit = value >= interval;
            while (next < cumulative) { hit = true; next = (next + interval).Reduce(); }
            if (hit) chosen.Add(item);
        }
        return new SampleSelection(SamplingMethod.MonetaryUnit, seed, chosen, population.Count, total, interval);
    }

    /// <summary>Selects with the given method.</summary>
    public static SampleSelection Select(SamplingMethod method, IReadOnlyList<SamplingItem> population, int sampleSize, int seed) => method switch
    {
        SamplingMethod.Random => Random(population, sampleSize, seed),
        SamplingMethod.Systematic => Systematic(population, sampleSize, seed),
        SamplingMethod.Stratified => Stratified(population, sampleSize, seed),
        _ => MonetaryUnit(population, sampleSize, seed),
    };

    // risk of incorrect acceptance (percent) -> confidence factor for zero expected errors, expansion factor
    private static readonly (int Risk, Rational Confidence, Rational Expansion)[] Factors =
    {
        (1, new Rational(461, 100), new Rational(19, 10)), (5, new Rational(300, 100), new Rational(16, 10)),
        (10, new Rational(231, 100), new Rational(15, 10)), (15, new Rational(190, 100), new Rational(14, 10)),
        (20, new Rational(161, 100), new Rational(13, 10)), (25, new Rational(139, 100), new Rational(125, 100)),
        (30, new Rational(121, 100), new Rational(12, 10)), (37, new Rational(100, 100), new Rational(115, 100)),
        (50, new Rational(70, 100), new Rational(1, 1)),
    };

    private static (Rational Confidence, Rational Expansion) FactorsFor(Rational risk)
    {
        if (risk <= Rational.Zero || risk > Rational.One) throw new AccountingException(ErrorCode.InvalidArgument, "The risk level must be above 0 and at most 1.");
        var row = Factors[0];
        foreach (var f in Factors) if (new Rational(f.Risk, 100) <= risk) row = f;
        return (row.Confidence, row.Expansion);
    }

    /// <summary>
    /// The confidence (reliability) factor for a risk of incorrect acceptance: the Poisson factor for zero errors
    /// (3.00 at 5 %, 2.31 at 10 % ...). A risk between two table rows uses the stricter (lower-risk) row.
    /// </summary>
    public static Rational ConfidenceFactor(Rational riskOfIncorrectAcceptance) => FactorsFor(riskOfIncorrectAcceptance).Confidence;

    /// <summary>
    /// Sample size for a substantive (monetary) test:
    /// n = population value x confidence factor / (tolerable misstatement - expected misstatement x expansion factor),
    /// rounded up, at least 1 and at most <paramref name="populationCount"/> when given.
    /// </summary>
    /// <param name="populationValue">Recorded value of the population.</param>
    /// <param name="tolerableMisstatement">Tolerable misstatement (performance materiality).</param>
    /// <param name="expectedMisstatement">Misstatement the auditor expects to find.</param>
    /// <param name="riskOfIncorrectAcceptance">Detection risk accepted, 0..1 (1 - confidence level).</param>
    /// <param name="populationCount">Number of items, to cap the result.</param>
    public static int SampleSize(Rational populationValue, Rational tolerableMisstatement, Rational expectedMisstatement,
        Rational riskOfIncorrectAcceptance, int? populationCount = null)
    {
        var (cf, ef) = FactorsFor(riskOfIncorrectAcceptance);
        var denominator = tolerableMisstatement - expectedMisstatement.Abs() * ef;
        if (denominator <= Rational.Zero)
            throw new AccountingException(ErrorCode.InvalidArgument, "Tolerable misstatement must exceed the expected misstatement times the expansion factor.");
        int n = Math.Max(1, Ceiling(populationValue.Abs() * cf / denominator, int.MaxValue / 2));
        return populationCount is { } c ? Math.Min(n, Math.Max(c, 0)) : n;
    }

    /// <summary>
    /// Sample size for a test of controls (attribute sampling):
    /// n = confidence factor / (tolerable deviation rate - expected deviation rate x expansion factor), rounded up.
    /// </summary>
    public static int AttributeSampleSize(Rational tolerableDeviationRate, Rational expectedDeviationRate, Rational riskOfOverreliance, int? populationCount = null)
    {
        var (cf, ef) = FactorsFor(riskOfOverreliance);
        var denominator = tolerableDeviationRate - expectedDeviationRate.Abs() * ef;
        if (denominator <= Rational.Zero)
            throw new AccountingException(ErrorCode.InvalidArgument, "The tolerable deviation rate must exceed the expected rate times the expansion factor.");
        int n = Math.Max(1, Ceiling(cf / denominator, int.MaxValue / 2));
        return populationCount is { } c ? Math.Min(n, Math.Max(c, 0)) : n;
    }

    /// <summary>
    /// Ratio projection (random, systematic sampling): misstatement rate of the sample applied to the population value.
    /// When the whole population was examined pass the population value equal to the sample value; the projection
    /// then equals the known misstatement.
    /// </summary>
    public static MisstatementProjection ProjectRatio(IEnumerable<SampleObservation> sample, Rational populationValue)
    {
        var list = sample.ToList();
        var known = list.Aggregate(Rational.Zero, (a, o) => a + o.Misstatement).Reduce();
        var sampleValue = list.Aggregate(Rational.Zero, (a, o) => a + o.BookValue.Abs()).Reduce();
        var projected = sampleValue.IsZero ? known : (known * populationValue.Abs() / sampleValue).Reduce();
        if (projected.Abs() < known.Abs()) projected = known;
        return new MisstatementProjection(known, projected, projected.Abs());
    }

    /// <summary>Stratified projection: a ratio projection per stratum, summed. <paramref name="stratumValues"/> gives each stratum's population value.</summary>
    public static MisstatementProjection ProjectStratified(IEnumerable<SampleObservation> sample, IReadOnlyDictionary<string, Rational> stratumValues)
    {
        Rational known = Rational.Zero, projected = Rational.Zero;
        foreach (var g in sample.GroupBy(o => o.Stratum))
        {
            var p = ProjectRatio(g, stratumValues.TryGetValue(g.Key, out var v) ? v : g.Aggregate(Rational.Zero, (a, o) => a + o.BookValue.Abs()));
            known += p.KnownMisstatement; projected += p.ProjectedMisstatement;
        }
        return new MisstatementProjection(known.Reduce(), projected.Reduce(), projected.Abs().Reduce());
    }

    /// <summary>
    /// Monetary-unit projection: an item smaller than the interval projects its tainting (misstatement / book value)
    /// times the interval; an item at least as large as the interval counts with its actual misstatement. The upper
    /// limit adds basic precision (interval x confidence factor).
    /// </summary>
    public static MisstatementProjection ProjectMonetaryUnit(IEnumerable<SampleObservation> sample, Rational interval, Rational riskOfIncorrectAcceptance)
    {
        Rational known = Rational.Zero, projected = Rational.Zero;
        foreach (var o in sample)
        {
            known += o.Misstatement;
            var value = o.BookValue.Abs();
            projected += value.IsZero || value >= interval ? o.Misstatement : o.Misstatement / value * interval;
        }
        var upper = projected.Abs() + interval * ConfidenceFactor(riskOfIncorrectAcceptance);
        return new MisstatementProjection(known.Reduce(), projected.Reduce(), upper.Reduce());
    }

    internal static int Floor(Rational r) => (int)BigInteger.Divide(r.Numerator - (r.Numerator.Sign < 0 ? r.Denominator - 1 : 0), r.Denominator);

    internal static int Ceiling(Rational r, int max = int.MaxValue)
    {
        var q = BigInteger.Divide(r.Numerator + (r.Numerator.Sign > 0 ? r.Denominator - 1 : 0), r.Denominator);
        return q > max ? max : (int)q;
    }
}

/// <summary>
/// The audit risk model. The article names accepted audit risk (AAR), inherent risk (IR) and control risk (CR) without
/// defining a procedure; this is the standard model: planned detection risk PDR = AAR / (IR x CR).
/// </summary>
public static class RiskModel
{
    /// <summary>Numeric value of a risk level: Low 0.40, Moderate 0.60, High 0.80, Maximum 1.00.</summary>
    public static Rational Numeric(RiskLevel level) => level switch
    {
        RiskLevel.Low => new Rational(40, 100),
        RiskLevel.Moderate => new Rational(60, 100),
        RiskLevel.High => new Rational(80, 100),
        _ => Rational.One,
    };

    /// <summary>PDR = AAR / (IR x CR), capped at 1.</summary>
    public static Rational PlannedDetectionRisk(Rational acceptedAuditRisk, RiskLevel inherentRisk, RiskLevel controlRisk)
    {
        if (acceptedAuditRisk <= Rational.Zero || acceptedAuditRisk >= Rational.One)
            throw new AccountingException(ErrorCode.InvalidArgument, "Accepted audit risk must be between 0 and 1 (exclusive).");
        var pdr = (acceptedAuditRisk / (Numeric(inherentRisk) * Numeric(controlRisk))).Reduce();
        return pdr > Rational.One ? Rational.One : pdr;
    }

    /// <summary>Evidence extent for a planned detection risk: up to 10 % extensive, up to 25 % substantial, up to 50 % moderate, above minimal.</summary>
    public static EvidenceExtent ExtentFor(Rational plannedDetectionRisk) =>
        plannedDetectionRisk <= new Rational(10, 100) ? EvidenceExtent.Extensive
        : plannedDetectionRisk <= new Rational(25, 100) ? EvidenceExtent.Substantial
        : plannedDetectionRisk <= new Rational(50, 100) ? EvidenceExtent.Moderate : EvidenceExtent.Minimal;

    /// <summary>The Phase III emphasis that follows from control risk: strong controls favour analytical procedures, weak controls tests of details.</summary>
    public static SubstantiveApproach ApproachFor(RiskLevel controlRisk) => controlRisk switch
    {
        RiskLevel.Low => SubstantiveApproach.AnalyticalProceduresEmphasis,
        RiskLevel.Moderate => SubstantiveApproach.Combined,
        _ => SubstantiveApproach.TestsOfDetailsEmphasis,
    };

    /// <summary>Smallest sample an extent level accepts for a test of details.</summary>
    public static int MinimumSample(EvidenceExtent extent) => extent switch
    {
        EvidenceExtent.Minimal => 5, EvidenceExtent.Moderate => 10, EvidenceExtent.Substantial => 25, _ => 40,
    };
}
