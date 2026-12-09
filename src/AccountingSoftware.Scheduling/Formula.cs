using System.Globalization;
using System.Numerics;
using AccountingSoftware.Core;

namespace AccountingSoftware.Scheduling;

/// <summary>
/// A parsed amount formula of a template split. Formulas are arithmetic expressions over exact rationals:
/// numbers (<c>1250.75</c>, invariant culture), <c>+ - * / ^</c>, parentheses, variables (identifiers made of
/// letters, digits and underscores) and the functions <c>abs min max round floor ceil pmt ipmt ppmt</c>.
/// An empty formula is valid and evaluates to zero.
/// </summary>
public sealed class Formula
{
    private readonly Node? _root;

    private Formula(string text, Node? root, IReadOnlyList<string> variables)
    {
        Text = text;
        _root = root;
        Variables = variables;
    }

    /// <summary>The formula text as given.</summary>
    public string Text { get; }

    /// <summary>True when the formula is empty or blank.</summary>
    public bool IsEmpty => _root is null;

    /// <summary>Names of the variables the formula refers to, in order of first appearance.</summary>
    public IReadOnlyList<string> Variables { get; }

    /// <summary>Names of the built-in functions.</summary>
    public static IReadOnlyCollection<string> FunctionNames { get; } = new[] { "abs", "min", "max", "round", "floor", "ceil", "pmt", "ipmt", "ppmt" };

    /// <summary>Parses a formula.</summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidArgument"/> when the text is not a valid expression.</exception>
    public static Formula Parse(string? text)
    {
        text ??= "";
        if (string.IsNullOrWhiteSpace(text)) return new Formula(text, null, Array.Empty<string>());
        var parser = new Parser(text);
        var root = parser.ParseAll();
        return new Formula(text, root, parser.Variables);
    }

    /// <summary>Parses a formula without throwing; <paramref name="error"/> describes the problem on failure.</summary>
    public static bool TryParse(string? text, out Formula? formula, out string? error)
    {
        try { formula = Parse(text); error = null; return true; }
        catch (AccountingException ex) { formula = null; error = ex.Message; return false; }
    }

    /// <summary>Evaluates the formula with the given variable values.</summary>
    /// <exception cref="AccountingException">A variable is not bound, a division by zero or an invalid function call.</exception>
    public Rational Evaluate(IReadOnlyDictionary<string, Rational>? variables = null) =>
        _root is null ? Rational.Zero : _root.Eval(variables);

    /// <summary>Evaluates without throwing.</summary>
    public bool TryEvaluate(IReadOnlyDictionary<string, Rational>? variables, out Rational value, out string? error)
    {
        try { value = Evaluate(variables); error = null; return true; }
        catch (AccountingException ex) { value = Rational.Zero; error = ex.Message; return false; }
    }

    /// <summary>Parses and evaluates in one step without throwing.</summary>
    public static bool TryEvaluate(string? text, IReadOnlyDictionary<string, Rational>? variables, out Rational value, out string? error)
    {
        value = Rational.Zero;
        return TryParse(text, out var f, out error) && f!.TryEvaluate(variables, out value, out error);
    }

    /// <inheritdoc/>
    public override string ToString() => Text;

    private static AccountingException Error(string message) => new(ErrorCode.InvalidArgument, message);

    // ---- syntax tree ----------------------------------------------------------------------------------

    private abstract class Node
    {
        public abstract Rational Eval(IReadOnlyDictionary<string, Rational>? vars);
    }

    private sealed class Number(Rational value) : Node
    {
        public override Rational Eval(IReadOnlyDictionary<string, Rational>? vars) => value;
    }

    private sealed class Variable(string name) : Node
    {
        public override Rational Eval(IReadOnlyDictionary<string, Rational>? vars) =>
            vars is not null && vars.TryGetValue(name, out var v) ? v : throw Error($"Variable '{name}' has no value.");
    }

    private sealed class Negate(Node operand) : Node
    {
        public override Rational Eval(IReadOnlyDictionary<string, Rational>? vars) => operand.Eval(vars).Negate();
    }

    private sealed class Binary(char op, Node left, Node right) : Node
    {
        public override Rational Eval(IReadOnlyDictionary<string, Rational>? vars)
        {
            var a = left.Eval(vars);
            var b = right.Eval(vars);
            switch (op)
            {
                case '+': return (a + b).Reduce();
                case '-': return (a - b).Reduce();
                case '*': return a * b;
                case '/':
                    if (b.IsZero) throw Error("Division by zero.");
                    return a / b;
                default: return Power(a, b);
            }
        }
    }

    private sealed class Call(string name, List<Node> args) : Node
    {
        public override Rational Eval(IReadOnlyDictionary<string, Rational>? vars)
        {
            var v = args.Select(a => a.Eval(vars)).ToArray();
            void Need(int min, int max)
            {
                if (v.Length < min || v.Length > max)
                    throw Error(min == max ? $"{name}() takes {min} argument(s)." : $"{name}() takes {min} to {max} arguments.");
            }
            switch (name)
            {
                case "abs": Need(1, 1); return v[0].Abs();
                case "min": Need(1, int.MaxValue); return v.Min();
                case "max": Need(1, int.MaxValue); return v.Max();
                case "round": Need(1, 2); return v[0].Round(v.Length == 2 ? ToInt(v[1], "round places", 0, 30) : 0).Reduce();
                case "floor": Need(1, 1); return v[0].ConvertTo(1, RoundingMode.Floor);
                case "ceil": Need(1, 1); return v[0].ConvertTo(1, RoundingMode.Ceiling);
                case "pmt": Need(3, 4); return Payment(v[0], ToInt(v[1], "number of periods", 1, 100000), v[2], v.Length > 3 ? v[3] : Rational.Zero);
                case "ipmt":
                case "ppmt":
                    {
                        Need(4, 5);
                        int nper = ToInt(v[2], "number of periods", 1, 100000);
                        int per = ToInt(v[1], "period", 1, nper);
                        var fv = v.Length > 4 ? v[4] : Rational.Zero;
                        var interest = Interest(v[0], per, nper, v[3], fv);
                        return name == "ipmt" ? interest : (Payment(v[0], nper, v[3], fv) - interest).Reduce();
                    }
                default: throw Error($"Unknown function '{name}'.");
            }
        }
    }

    private static int ToInt(Rational value, string what, int min, int max)
    {
        var r = value.Reduce();
        if (!r.Denominator.IsOne || r.Numerator < min || r.Numerator > max)
            throw Error($"The {what} must be a whole number between {min} and {max}.");
        return (int)r.Numerator;
    }

    private static Rational IntPower(Rational b, int exponent)
    {
        b = b.Reduce();
        if (exponent == 0) return Rational.One;
        if (exponent < 0)
        {
            if (b.IsZero) throw Error("Division by zero.");
            b = b.Invert();
            exponent = -exponent;
        }
        return new Rational(BigInteger.Pow(b.Numerator, exponent), BigInteger.Pow(b.Denominator, exponent));
    }

    private static Rational Power(Rational b, Rational exponent)
    {
        var e = exponent.Reduce();
        if (e.Denominator.IsOne)
        {
            if (BigInteger.Abs(e.Numerator) > 10000) throw Error("Exponent is too large.");
            return IntPower(b, (int)e.Numerator);
        }
        // a fractional exponent is inherently irrational: computed in floating point, kept to nine decimals
        double result = Math.Pow(b.ToDouble(), e.ToDouble());
        if (double.IsNaN(result) || double.IsInfinity(result)) throw Error("The power has no real value.");
        return Rational.FromDouble(result, 1_000_000_000).Reduce();
    }

    /// <summary>Level payment per period of a loan (spreadsheet sign convention: the result has the opposite sign of pv).</summary>
    private static Rational Payment(Rational rate, int nper, Rational pv, Rational fv)
    {
        if (rate.IsZero) return ((pv + fv).Negate() / new Rational(nper)).Reduce();
        var growth = IntPower(Rational.One + rate, nper);
        if ((growth - Rational.One).IsZero) throw Error("Division by zero.");
        return ((pv * growth + fv).Negate() * rate / (growth - Rational.One)).Reduce();
    }

    /// <summary>Interest part of the payment of period <paramref name="per"/> (1-based).</summary>
    private static Rational Interest(Rational rate, int per, int nper, Rational pv, Rational fv)
    {
        if (rate.IsZero) return Rational.Zero;
        var payment = Payment(rate, nper, pv, fv);
        var growth = IntPower(Rational.One + rate, per - 1);
        var balance = pv * growth + payment * (growth - Rational.One) / rate;
        return (balance * rate).Negate().Reduce();
    }

    // ---- parser ---------------------------------------------------------------------------------------

    private sealed class Parser(string text)
    {
        private int _pos;
        private readonly List<string> _variables = new();

        public IReadOnlyList<string> Variables => _variables;

        public Node ParseAll()
        {
            var node = Expression();
            SkipSpace();
            if (_pos < text.Length) throw Error($"Unexpected '{text[_pos]}' at position {_pos + 1} in formula '{text}'.");
            return node;
        }

        private void SkipSpace() { while (_pos < text.Length && char.IsWhiteSpace(text[_pos])) _pos++; }

        private char Peek() { SkipSpace(); return _pos < text.Length ? text[_pos] : '\0'; }

        private Node Expression()
        {
            var left = Term();
            while (Peek() is '+' or '-')
            {
                char op = text[_pos++];
                left = new Binary(op, left, Term());
            }
            return left;
        }

        private Node Term()
        {
            var left = Unary();
            while (Peek() is '*' or '/')
            {
                char op = text[_pos++];
                left = new Binary(op, left, Unary());
            }
            return left;
        }

        private Node Unary()
        {
            char c = Peek();
            if (c == '-') { _pos++; return new Negate(Unary()); }
            if (c == '+') { _pos++; return Unary(); }
            var b = Primary();
            if (Peek() == '^') { _pos++; return new Binary('^', b, Unary()); }
            return b;
        }

        private Node Primary()
        {
            char c = Peek();
            if (c == '(')
            {
                _pos++;
                var inner = Expression();
                if (Peek() != ')') throw Error($"Missing ')' in formula '{text}'.");
                _pos++;
                return inner;
            }
            if (char.IsDigit(c) || c == '.')
            {
                int start = _pos;
                while (_pos < text.Length && char.IsAsciiDigit(text[_pos])) _pos++;
                if (_pos < text.Length && text[_pos] == '.')
                {
                    _pos++;
                    while (_pos < text.Length && char.IsAsciiDigit(text[_pos])) _pos++;
                }
                string token = text[start.._pos];
                if (token == "." || !Rational.TryParse(token.StartsWith('.') ? "0" + token : token.EndsWith('.') ? token + "0" : token, out var value))
                    throw Error($"'{token}' is not a number in formula '{text}'.");
                return new Number(value);
            }
            if (char.IsLetter(c) || c == '_')
            {
                int start = _pos;
                while (_pos < text.Length && (char.IsLetterOrDigit(text[_pos]) || text[_pos] == '_')) _pos++;
                string name = text[start.._pos];
                if (Peek() == '(')
                {
                    _pos++;
                    string function = name.ToLowerInvariant();
                    if (!FunctionNames.Contains(function)) throw Error($"Unknown function '{name}' in formula '{text}'.");
                    var args = new List<Node>();
                    if (Peek() == ')') { _pos++; return new Call(function, args); }
                    while (true)
                    {
                        args.Add(Expression());
                        char sep = Peek();
                        if (sep == ',' || sep == ';') { _pos++; continue; }
                        if (sep == ')') { _pos++; break; }
                        throw Error($"Missing ')' in formula '{text}'.");
                    }
                    return new Call(function, args);
                }
                if (!_variables.Contains(name)) _variables.Add(name);
                return new Variable(name);
            }
            throw Error(c == '\0' ? $"Formula '{text}' is incomplete." : $"Unexpected '{c}' at position {_pos + 1} in formula '{text}'.");
        }
    }
}
