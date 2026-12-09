using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AccountingSoftware.Core;

/// <summary>How to dispose of the remainder when a value is converted to a coarser denominator.</summary>
public enum RoundingMode
{
    /// <summary>Toward negative infinity.</summary>
    Floor,
    /// <summary>Toward positive infinity.</summary>
    Ceiling,
    /// <summary>Toward zero.</summary>
    Truncate,
    /// <summary>Away from zero.</summary>
    Promote,
    /// <summary>To nearest; ties toward zero.</summary>
    HalfDown,
    /// <summary>To nearest; ties away from zero. The kernel default for money.</summary>
    HalfUp,
    /// <summary>To nearest; ties to even (banker's rounding).</summary>
    Bankers,
    /// <summary>Do not round: a non-zero remainder is an error (<see cref="ErrorCode.Remainder"/>).</summary>
    Never,
}

/// <summary>How the denominator of an arithmetic result is chosen when no explicit denominator is given.</summary>
public enum DenominatorPolicy
{
    /// <summary>Whatever denominator represents the result exactly (not necessarily lowest terms).</summary>
    Exact,
    /// <summary>Exact result in lowest terms.</summary>
    Reduce,
    /// <summary>Least common multiple of the operands' denominators (result rounded to it).</summary>
    Lcd,
    /// <summary>Operands must share one denominator (else <see cref="ErrorCode.DenominatorMismatch"/>); result keeps it.</summary>
    Fixed,
    /// <summary>Result rounded to a power-of-ten denominator giving the requested number of significant figures.</summary>
    SigFigs,
}

/// <summary>
/// Immutable exact rational number (numerator / positive denominator) backed by <see cref="BigInteger"/>,
/// so no intermediate overflow or binary-fraction drift can occur. The denominator is preserved
/// (100/100 is not silently reduced) because it carries the unit precision (e.g. cents).
/// Equality and ordering are by numeric value.
/// </summary>
[JsonConverter(typeof(RationalJsonConverter))]
public readonly struct Rational : IComparable<Rational>, IEquatable<Rational>, IFormattable
{
    private readonly BigInteger _num;
    private readonly BigInteger _den; // 0 only for default(Rational), treated as 1

    /// <summary>Creates num/den. The sign is normalised onto the numerator.</summary>
    /// <exception cref="AccountingException">Denominator is zero.</exception>
    public Rational(BigInteger numerator, BigInteger denominator)
    {
        if (denominator.IsZero) throw new AccountingException(ErrorCode.DivideByZero, "Rational denominator cannot be zero.");
        if (denominator.Sign < 0) { numerator = -numerator; denominator = -denominator; }
        _num = numerator; _den = denominator;
    }

    /// <summary>Creates num/den from 64-bit integers.</summary>
    public Rational(long numerator, long denominator = 1) : this(new BigInteger(numerator), new BigInteger(denominator)) { }

    /// <summary>Numerator (carries the sign).</summary>
    public BigInteger Numerator => _num;
    /// <summary>Denominator (always positive).</summary>
    public BigInteger Denominator => _den.IsZero ? BigInteger.One : _den;

    /// <summary>0/1.</summary>
    public static Rational Zero => new(0, 1);
    /// <summary>1/1.</summary>
    public static Rational One => new(1, 1);

    /// <summary>True when the value is zero.</summary>
    public bool IsZero => _num.IsZero;
    /// <summary>True when the value is below zero.</summary>
    public bool IsNegative => _num.Sign < 0;
    /// <summary>True when the value is above zero.</summary>
    public bool IsPositive => _num.Sign > 0;
    /// <summary>-1, 0 or 1.</summary>
    public int Sign => _num.Sign;

    /// <summary>Additive inverse, same denominator.</summary>
    public Rational Negate() => new(-_num, Denominator);
    /// <summary>Absolute value, same denominator.</summary>
    public Rational Abs() => new(BigInteger.Abs(_num), Denominator);
    /// <summary>Same value in lowest terms.</summary>
    public Rational Reduce()
    {
        if (_num.IsZero) return Zero;
        var g = BigInteger.GreatestCommonDivisor(BigInteger.Abs(_num), Denominator);
        return g.IsOne ? this : new Rational(_num / g, Denominator / g);
    }
    /// <summary>Reciprocal.</summary>
    /// <exception cref="AccountingException">Value is zero.</exception>
    public Rational Invert()
    {
        if (_num.IsZero) throw new AccountingException(ErrorCode.DivideByZero, "Cannot invert zero.");
        return new Rational(Denominator, _num);
    }

    /// <summary>
    /// Converts to the given denominator, rounding the remainder per <paramref name="mode"/>
    /// (default half-up, ties away from zero).
    /// </summary>
    /// <exception cref="AccountingException"><see cref="RoundingMode.Never"/> and the value is not representable; or a non-positive denominator.</exception>
    public Rational ConvertTo(BigInteger denominator, RoundingMode mode = RoundingMode.HalfUp)
    {
        if (denominator.Sign <= 0) throw new AccountingException(ErrorCode.InvalidArgument, "Target denominator must be positive.");
        var den = Denominator;
        if (den == denominator) return this;
        var scaled = _num * denominator;
        var q = BigInteger.DivRem(scaled, den, out var rem); // truncated toward zero; rem has sign of scaled
        if (rem.IsZero) return new Rational(q, denominator);
        int sign = scaled.Sign;
        var twice = BigInteger.Abs(rem) * 2;
        bool bump = mode switch
        {
            RoundingMode.Floor => sign < 0,
            RoundingMode.Ceiling => sign > 0,
            RoundingMode.Truncate => false,
            RoundingMode.Promote => true,
            RoundingMode.HalfDown => twice > den,
            RoundingMode.HalfUp => twice >= den,
            RoundingMode.Bankers => twice > den || (twice == den && !q.IsEven),
            RoundingMode.Never => throw new AccountingException(ErrorCode.Remainder, $"{this} cannot be represented exactly with denominator {denominator}."),
            _ => throw new AccountingException(ErrorCode.InvalidArgument, "Unknown rounding mode."),
        };
        if (bump) q += sign;
        return new Rational(q, denominator);
    }

    /// <summary>Rounds to a number of decimal places (denominator 10^places).</summary>
    public Rational Round(int decimalPlaces, RoundingMode mode = RoundingMode.HalfUp) =>
        ConvertTo(BigInteger.Pow(10, decimalPlaces), mode);

    private static BigInteger Lcm(BigInteger a, BigInteger b) => a / BigInteger.GreatestCommonDivisor(a, b) * b;

    private static Rational Finish(Rational exact, Rational a, Rational b, BigInteger denom, RoundingMode mode, DenominatorPolicy policy, int sigFigs)
    {
        if (policy == DenominatorPolicy.Fixed && a.Denominator != b.Denominator)
            throw new AccountingException(ErrorCode.DenominatorMismatch, $"Operands have different denominators ({a.Denominator} vs {b.Denominator}).");
        if (!denom.IsZero) return exact.ConvertTo(denom, mode);
        switch (policy)
        {
            case DenominatorPolicy.Exact: return exact;
            case DenominatorPolicy.Reduce: return exact.Reduce();
            case DenominatorPolicy.Lcd: return exact.ConvertTo(Lcm(a.Denominator, b.Denominator), mode);
            case DenominatorPolicy.Fixed: return exact.ConvertTo(a.Denominator, mode);
            case DenominatorPolicy.SigFigs: return exact.RoundToSignificantFigures(sigFigs, mode);
            default: throw new AccountingException(ErrorCode.InvalidArgument, "Unknown denominator policy.");
        }
    }

    /// <summary>Rounds to a power-of-ten denominator that yields <paramref name="figures"/> significant digits.</summary>
    public Rational RoundToSignificantFigures(int figures, RoundingMode mode = RoundingMode.HalfUp)
    {
        if (figures < 1) throw new AccountingException(ErrorCode.InvalidArgument, "Significant figures must be at least 1.");
        if (IsZero) return Zero;
        // digits before the decimal point (may be <= 0 for values below 1)
        var abs = Abs();
        int intDigits = 0;
        var whole = BigInteger.Divide(abs._num, abs.Denominator);
        if (!whole.IsZero) intDigits = whole.ToString(CultureInfo.InvariantCulture).Length;
        else
        {
            var probe = abs;
            while (probe._num * 10 < probe.Denominator) { probe = new Rational(probe._num * 10, probe.Denominator); intDigits--; }
        }
        int places = Math.Max(0, figures - intDigits);
        return ConvertTo(BigInteger.Pow(10, places), mode);
    }

    /// <summary>a + b. With <paramref name="denominator"/> 0 the result denominator follows <paramref name="policy"/>.</summary>
    public static Rational Add(Rational a, Rational b, long denominator = 0, RoundingMode mode = RoundingMode.Never, DenominatorPolicy policy = DenominatorPolicy.Exact, int sigFigs = 0)
    {
        var l = Lcm(a.Denominator, b.Denominator);
        var exact = new Rational(a._num * (l / a.Denominator) + b._num * (l / b.Denominator), l);
        return Finish(exact, a, b, denominator, mode, policy, sigFigs);
    }
    /// <summary>a − b. See <see cref="Add"/>.</summary>
    public static Rational Subtract(Rational a, Rational b, long denominator = 0, RoundingMode mode = RoundingMode.Never, DenominatorPolicy policy = DenominatorPolicy.Exact, int sigFigs = 0) =>
        Add(a, b.Negate(), denominator, mode, policy, sigFigs);
    /// <summary>a × b. See <see cref="Add"/>.</summary>
    public static Rational Multiply(Rational a, Rational b, long denominator = 0, RoundingMode mode = RoundingMode.Never, DenominatorPolicy policy = DenominatorPolicy.Exact, int sigFigs = 0) =>
        Finish(new Rational(a._num * b._num, a.Denominator * b.Denominator), a, b, denominator, mode, policy, sigFigs);
    /// <summary>a ÷ b. See <see cref="Add"/>.</summary>
    /// <exception cref="AccountingException"><paramref name="b"/> is zero.</exception>
    public static Rational Divide(Rational a, Rational b, long denominator = 0, RoundingMode mode = RoundingMode.Never, DenominatorPolicy policy = DenominatorPolicy.Exact, int sigFigs = 0)
    {
        if (b.IsZero) throw new AccountingException(ErrorCode.DivideByZero, "Division by zero.");
        return Finish(new Rational(a._num * b.Denominator, a.Denominator * b._num), a, b, denominator, mode, policy, sigFigs);
    }

    /// <summary>Exact sum; denominator is the least common multiple.</summary>
    public static Rational operator +(Rational a, Rational b) => Add(a, b);
    /// <summary>Exact difference; denominator is the least common multiple.</summary>
    public static Rational operator -(Rational a, Rational b) => Subtract(a, b);
    /// <summary>Exact product in lowest terms.</summary>
    public static Rational operator *(Rational a, Rational b) => Multiply(a, b, policy: DenominatorPolicy.Reduce);
    /// <summary>Exact quotient in lowest terms.</summary>
    public static Rational operator /(Rational a, Rational b) => Divide(a, b, policy: DenominatorPolicy.Reduce);
    /// <summary>Negation.</summary>
    public static Rational operator -(Rational a) => a.Negate();
    /// <summary>Value equality.</summary>
    public static bool operator ==(Rational a, Rational b) => a.Equals(b);
    /// <summary>Value inequality.</summary>
    public static bool operator !=(Rational a, Rational b) => !a.Equals(b);
    /// <summary>Less than.</summary>
    public static bool operator <(Rational a, Rational b) => a.CompareTo(b) < 0;
    /// <summary>Greater than.</summary>
    public static bool operator >(Rational a, Rational b) => a.CompareTo(b) > 0;
    /// <summary>Less than or equal.</summary>
    public static bool operator <=(Rational a, Rational b) => a.CompareTo(b) <= 0;
    /// <summary>Greater than or equal.</summary>
    public static bool operator >=(Rational a, Rational b) => a.CompareTo(b) >= 0;
    /// <summary>Whole number conversion.</summary>
    public static implicit operator Rational(long value) => new(value, 1);
    /// <summary>Whole number conversion.</summary>
    public static implicit operator Rational(int value) => new(value, 1);
    /// <summary>Exact conversion from a decimal literal (e.g. <c>12.34m</c> becomes 1234/100).</summary>
    public static implicit operator Rational(decimal value) => FromDecimal(value);

    /// <summary>Exact conversion from <see cref="decimal"/>; the denominator is 10^scale.</summary>
    public static Rational FromDecimal(decimal value)
    {
        var bits = decimal.GetBits(value);
        int scale = (bits[3] >> 16) & 0xFF;
        bool negative = (bits[3] & unchecked((int)0x80000000)) != 0;
        var mantissa = new BigInteger((uint)bits[2]) << 64 | new BigInteger((uint)bits[1]) << 32 | new BigInteger((uint)bits[0]);
        return new Rational(negative ? -mantissa : mantissa, BigInteger.Pow(10, scale));
    }

    /// <summary>Converts a floating-point number by rounding it to the given denominator. For import boundaries only.</summary>
    public static Rational FromDouble(double value, long denominator, RoundingMode mode = RoundingMode.HalfUp)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) throw new AccountingException(ErrorCode.InvalidArgument, "Not a finite number.");
        return FromDecimal((decimal)value).ConvertTo(denominator, mode);
    }

    /// <summary>Nearest <see cref="decimal"/> (28 significant digits).</summary>
    /// <exception cref="AccountingException">Value is outside the decimal range.</exception>
    public decimal ToDecimal()
    {
        try
        {
            var den = Denominator;
            var whole = BigInteger.DivRem(_num, den, out var rem);
            decimal result = (decimal)whole;
            if (!rem.IsZero)
            {
                // 28 fractional digits is the most decimal can hold
                var scale = BigInteger.Pow(10, 28);
                var frac = new Rational(rem, den).ConvertTo(scale, RoundingMode.HalfUp);
                result += (decimal)frac._num / (decimal)scale;
            }
            return result;
        }
        catch (OverflowException e) { throw new AccountingException(ErrorCode.Overflow, "Value does not fit in a decimal.", e); }
    }

    /// <summary>Exact decimal with at most <paramref name="maxPlaces"/> places; false when not exactly representable.</summary>
    public bool TryToDecimal(int maxPlaces, out decimal value)
    {
        value = 0;
        var pow = BigInteger.Pow(10, Math.Clamp(maxPlaces, 0, 28));
        var scaled = _num * pow;
        var q = BigInteger.DivRem(scaled, Denominator, out var rem);
        if (!rem.IsZero) return false;
        try { value = (decimal)q / (decimal)pow; return true; } catch (OverflowException) { return false; }
    }

    /// <summary>Nearest double. For charts and display only; never store the result.</summary>
    public double ToDouble()
    {
        if (_num.IsZero) return 0d;
        double direct = (double)_num / (double)Denominator;
        if (!double.IsNaN(direct) && !double.IsInfinity(direct)) return direct;
        return Sign * Math.Exp(BigInteger.Log(BigInteger.Abs(_num)) - BigInteger.Log(Denominator));
    }

    /// <summary>Numerator as a 64-bit integer.</summary>
    /// <exception cref="AccountingException">Does not fit.</exception>
    public long NumeratorAsInt64() => _num >= long.MinValue && _num <= long.MaxValue ? (long)_num : throw new AccountingException(ErrorCode.Overflow, "Numerator exceeds 64 bits.");

    /// <summary>True when both values, converted to <paramref name="denominator"/> with <paramref name="mode"/>, are equal.</summary>
    public static bool Same(Rational a, Rational b, long denominator, RoundingMode mode = RoundingMode.HalfUp) =>
        a.ConvertTo(denominator, mode) == b.ConvertTo(denominator, mode);

    /// <summary>Parses "n/d", an integer, or a decimal string using the invariant culture ("-12.50").</summary>
    /// <exception cref="AccountingException">Not parseable.</exception>
    public static Rational Parse(string text) =>
        TryParse(text, out var r) ? r : throw new AccountingException(ErrorCode.InvalidArgument, $"'{text}' is not a valid number.");

    /// <summary>Parses "n/d", an integer, or an invariant-culture decimal string.</summary>
    public static bool TryParse(string? text, out Rational value)
    {
        value = Zero;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        int slash = text.IndexOf('/');
        if (slash >= 0)
        {
            if (!BigInteger.TryParse(text.AsSpan(0, slash).Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)) return false;
            if (!BigInteger.TryParse(text.AsSpan(slash + 1).Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var d) || d.IsZero) return false;
            value = new Rational(n, d);
            return true;
        }
        bool neg = false;
        if (text[0] is '+' or '-') { neg = text[0] == '-'; text = text[1..]; }
        if (text.Length == 0) return false;
        int exponent = 0;
        int e = text.IndexOfAny(new[] { 'e', 'E' });
        if (e >= 0)
        {
            // scientific notation (JSON numbers); the exponent is bounded so a hostile file cannot allocate gigabytes
            if (!int.TryParse(text.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent) || Math.Abs(exponent) > 4096) return false;
            text = text[..e];
            if (text.Length == 0) return false;
        }
        int dot = text.IndexOf('.');
        string digits = dot < 0 ? text : string.Concat(text.AsSpan(0, dot), text.AsSpan(dot + 1));
        if (digits.Length == 0) return false;
        foreach (char c in digits) if (c is < '0' or > '9') return false;
        var mant = BigInteger.Parse(digits, CultureInfo.InvariantCulture);
        int places = (dot < 0 ? 0 : text.Length - dot - 1) - exponent;
        if (places < 0) { mant *= BigInteger.Pow(10, -places); places = 0; }
        value = new Rational(neg ? -mant : mant, BigInteger.Pow(10, places));
        return true;
    }

    /// <inheritdoc/>
    public int CompareTo(Rational other)
    {
        var da = Denominator; var db = other.Denominator;
        return da == db ? _num.CompareTo(other._num) : (_num * db).CompareTo(other._num * da);
    }
    /// <inheritdoc/>
    public bool Equals(Rational other) => CompareTo(other) == 0;
    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Rational r && Equals(r);
    /// <inheritdoc/>
    public override int GetHashCode() { var r = Reduce(); return HashCode.Combine(r._num, r.Denominator); }

    /// <summary>Canonical lossless form "n/d" (this is also the JSON form).</summary>
    public override string ToString() => Denominator.IsOne ? _num.ToString(CultureInfo.InvariantCulture) : $"{_num.ToString(CultureInfo.InvariantCulture)}/{Denominator.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>
    /// Formats the value. Format "R" (or null) gives "n/d"; any other format string is applied to the
    /// decimal approximation (e.g. "N2", "0.00").
    /// </summary>
    public string ToString(string? format, IFormatProvider? formatProvider = null) =>
        string.IsNullOrEmpty(format) || format == "R" ? ToString() : ToDecimal().ToString(format, formatProvider ?? CultureInfo.InvariantCulture);

    /// <summary>Plain decimal string with exactly <paramref name="places"/> places (half-up), invariant culture.</summary>
    public string ToDecimalString(int places)
    {
        var r = Round(places);
        var abs = BigInteger.Abs(r._num).ToString(CultureInfo.InvariantCulture).PadLeft(places + 1, '0');
        string s = places == 0 ? abs : abs[..^places] + "." + abs[^places..];
        return r._num.Sign < 0 ? "-" + s : s;
    }
}

/// <summary>Serialises <see cref="Rational"/> as the string "n/d"; also accepts JSON numbers on read.</summary>
public sealed class RationalJsonConverter : JsonConverter<Rational>
{
    /// <inheritdoc/>
    public override Rational Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        string? s;
        if (reader.TokenType == JsonTokenType.Number)
        {
            // parse the raw digits: exact for any magnitude / precision (GetDecimal would round or overflow)
            s = reader.HasValueSequence ? System.Text.Encoding.UTF8.GetString(System.Buffers.BuffersExtensions.ToArray(reader.ValueSequence)) : System.Text.Encoding.UTF8.GetString(reader.ValueSpan);
        }
        else if (reader.TokenType == JsonTokenType.String) s = reader.GetString();
        else throw new JsonException($"A rational must be a string \"n/d\" or a number, not {reader.TokenType}.");
        return Rational.TryParse(s, out var r) ? r : throw new JsonException($"Invalid rational '{s}'.");
    }
    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, Rational value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}
