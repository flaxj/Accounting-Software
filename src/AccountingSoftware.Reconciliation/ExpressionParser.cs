using System.Globalization;
using System.Numerics;
using AccountingSoftware.Core;

namespace AccountingSoftware.Reconciliation;

/// <summary>Why an expression could not be evaluated.</summary>
public enum ExpressionError
{
    /// <summary>No error.</summary>
    None,
    /// <summary>Parentheses do not match.</summary>
    UnbalancedParens,
    /// <summary>The expression nests too deeply.</summary>
    StackOverflow,
    /// <summary>An operand is missing.</summary>
    StackUnderflow,
    /// <summary>A character that is not part of the grammar.</summary>
    UndefinedCharacter,
    /// <summary>The left side of an assignment is not a variable.</summary>
    NotAVariable,
    /// <summary>A call to something that is not a known function.</summary>
    NotAFunction,
    /// <summary>The expression is too large.</summary>
    OutOfMemory,
    /// <summary>Arithmetic failure such as division by zero.</summary>
    NumericError,
    /// <summary>Malformed expression.</summary>
    ExpressionError,
    /// <summary>A variable without a value.</summary>
    IllegalVariable,
}

/// <summary>Outcome of an expression evaluation.</summary>
/// <param name="Error">None on success.</param>
/// <param name="Value">The exact, reduced result (zero on failure).</param>
/// <param name="ErrorPosition">Zero-based position in the text where the error was detected (-1 on success).</param>
public sealed record ExpressionResult(ExpressionError Error, Rational Value, int ErrorPosition)
{
    /// <summary>True when the expression evaluated.</summary>
    public bool Success => Error == ExpressionError.None;

    /// <summary>User-facing message (null on success).</summary>
    public string? Message => Error switch
    {
        ExpressionError.None => null,
        ExpressionError.UnbalancedParens => "Unbalanced parenthesis",
        ExpressionError.StackOverflow => "Stack overflow",
        ExpressionError.StackUnderflow => "Stack underflow",
        ExpressionError.UndefinedCharacter => "Undefined character",
        ExpressionError.NotAVariable => "Not a variable",
        ExpressionError.NotAFunction => "Not a defined function",
        ExpressionError.OutOfMemory => "Out of memory",
        ExpressionError.NumericError => "Numeric error",
        ExpressionError.IllegalVariable => "Illegal variable in expression.",
        _ => "Expression error",
    };
}

/// <summary>Number format accepted by the expression parser.</summary>
/// <param name="DecimalSeparator">Decimal point character.</param>
/// <param name="GroupSeparator">Thousands separator (ignored between digits); '\0' for none.</param>
public sealed record ExpressionNumberFormat(char DecimalSeparator = '.', char GroupSeparator = ',')
{
    /// <summary>"1,234.56".</summary>
    public static ExpressionNumberFormat Invariant { get; } = new();

    /// <summary>The monetary separators of a culture.</summary>
    public static ExpressionNumberFormat FromCulture(CultureInfo culture)
    {
        var nf = culture.NumberFormat;
        char dec = nf.CurrencyDecimalSeparator.Length > 0 ? nf.CurrencyDecimalSeparator[0] : '.';
        char grp = nf.CurrencyGroupSeparator.Length > 0 ? nf.CurrencyGroupSeparator[0] : '\0';
        if (grp == ' ' || grp == ' ') grp = ' ';
        return new ExpressionNumberFormat(dec, grp == dec ? '\0' : grp);
    }
}

/// <summary>A function callable from expressions. Arguments are <see cref="Rational"/> or <see cref="string"/> values.</summary>
public delegate Rational ExpressionFunction(IReadOnlyList<object> arguments);

/// <summary>
/// The arithmetic expression parser behind amount cells: numbers in the configured monetary format,
/// <c>+ - * /</c>, unary sign, parentheses, variables, assignment (<c>name = expr</c>), string literals and
/// function calls <c>name(arg : arg ...)</c> with ':' as argument separator. Arithmetic is exact
/// (<see cref="Rational"/>); the result is reduced. Built-in functions: <c>pmt</c>, <c>ipmt</c>, <c>ppmt</c>
/// (loan formulas, floating point), <c>abs</c>, <c>min</c>, <c>max</c>, <c>round(x : places)</c>.
/// </summary>
public sealed class ExpressionParser
{
    private const int MaxDepth = 200;
    private const int MaxLength = 100_000;
    private readonly Dictionary<string, ExpressionFunction> _functions = new(StringComparer.Ordinal);

    /// <summary>Creates a parser with the given number format (default: invariant, "1,234.56").</summary>
    public ExpressionParser(ExpressionNumberFormat? format = null)
    {
        Format = format ?? ExpressionNumberFormat.Invariant;
        _functions["pmt"] = a => FromDouble(FinancialMath.Pmt(D(a, 0), D(a, 1), D(a, 2), D(a, 3, 0), (int)D(a, 4, 0)), Count(a, 3, 5));
        _functions["ipmt"] = a => FromDouble(FinancialMath.IPmt(D(a, 0), D(a, 1), D(a, 2), D(a, 3), D(a, 4, 0), (int)D(a, 5, 0)), Count(a, 4, 6));
        _functions["ppmt"] = a => FromDouble(FinancialMath.PPmt(D(a, 0), D(a, 1), D(a, 2), D(a, 3), D(a, 4, 0), (int)D(a, 5, 0)), Count(a, 4, 6));
        _functions["abs"] = a => { Count(a, 1, 1); return R(a, 0).Abs(); };
        _functions["min"] = a => { Count(a, 1, int.MaxValue); return a.Select((_, i) => R(a, i)).Min(); };
        _functions["max"] = a => { Count(a, 1, int.MaxValue); return a.Select((_, i) => R(a, i)).Max(); };
        _functions["round"] = a => { Count(a, 1, 2); return R(a, 0).Round(a.Count > 1 ? (int)R(a, 1).ToDecimal() : 0); };
    }

    /// <summary>The number format.</summary>
    public ExpressionNumberFormat Format { get; }

    /// <summary>User variables: read by expressions, written by assignments. Persist with <see cref="SaveVariables"/>.</summary>
    public IDictionary<string, Rational> Variables { get; } = new Dictionary<string, Rational>(StringComparer.Ordinal);

    /// <summary>Registers (or replaces) a function.</summary>
    public void RegisterFunction(string name, ExpressionFunction function)
    {
        if (string.IsNullOrEmpty(name) || !IsIdentStart(name[0]) || !name.All(IsIdentPart))
            throw new AccountingException(ErrorCode.InvalidArgument, "Function names consist of letters, digits and underscores.");
        _functions[name] = function ?? throw new ArgumentNullException(nameof(function));
    }

    /// <summary>A parser whose user variables are loaded from the book.</summary>
    public static ExpressionParser ForBook(Book book, ExpressionNumberFormat? format = null)
    {
        var parser = new ExpressionParser(format);
        var stored = book.Slots.Get<Dictionary<string, Rational>>(ReconciliationModule.Slots.ExpressionVariables);
        if (stored is not null) foreach (var kv in stored) parser.Variables[kv.Key] = kv.Value;
        return parser;
    }

    /// <summary>Stores the user variables in the book so they persist between sessions.</summary>
    public void SaveVariables(Book book)
    {
        if (Variables.Count == 0) book.Slots.Remove(ReconciliationModule.Slots.ExpressionVariables);
        else book.Slots.Set(ReconciliationModule.Slots.ExpressionVariables, new SortedDictionary<string, Rational>(Variables, StringComparer.Ordinal));
    }

    /// <summary>
    /// Evaluates an expression. Empty text evaluates to zero. <paramref name="variables"/> supplies extra read-only
    /// variables for this call (they win over <see cref="Variables"/>), e.g. <c>i</c> for an instance number.
    /// </summary>
    public ExpressionResult Evaluate(string? text, IReadOnlyDictionary<string, Rational>? variables = null)
    {
        text ??= "";
        if (text.Length > MaxLength) return new ExpressionResult(ExpressionError.OutOfMemory, Rational.Zero, MaxLength);
        var run = new Run(this, text, variables, null);
        try
        {
            run.SkipWhite();
            if (run.AtEnd) return new ExpressionResult(ExpressionError.None, Rational.Zero, -1);
            var value = run.Expression(0);
            run.SkipWhite();
            if (!run.AtEnd)
                throw new ParseFailure(run.Peek == ')' ? ExpressionError.UnbalancedParens : IsKnownChar(run.Peek) ? ExpressionError.ExpressionError : ExpressionError.UndefinedCharacter, run.Position);
            if (value is not Rational r) throw new ParseFailure(ExpressionError.ExpressionError, 0);
            foreach (var kv in run.Assignments) Variables[kv.Key] = kv.Value;
            return new ExpressionResult(ExpressionError.None, r.Reduce(), -1);
        }
        catch (ParseFailure f)
        {
            return new ExpressionResult(f.Error, Rational.Zero, Math.Min(f.Position, text.Length));
        }
    }

    /// <summary>Evaluates; false when the expression is invalid.</summary>
    public bool TryEvaluate(string? text, out Rational value, IReadOnlyDictionary<string, Rational>? variables = null)
    {
        var result = Evaluate(text, variables);
        value = result.Value;
        return result.Success;
    }

    /// <summary>
    /// Evaluates an amount cell: the result rounded half-up to the commodity fraction; invalid text gives zero
    /// (use <see cref="Evaluate"/> when the error matters).
    /// </summary>
    public Rational EvaluateAmount(string? text, int fraction, IReadOnlyDictionary<string, Rational>? variables = null) =>
        (TryEvaluate(text, out var v, variables) ? v : Rational.Zero).ConvertTo(fraction, RoundingMode.HalfUp);

    /// <summary>
    /// The variables an expression reads that have no value yet (neither in <see cref="Variables"/>, in
    /// <paramref name="variables"/> nor assigned earlier in the expression). Scheduled-transaction style callers
    /// use this to ask the user for values. Returns an empty list for text that does not parse.
    /// </summary>
    public IReadOnlyList<string> FindUnboundVariables(string? text, IReadOnlyDictionary<string, Rational>? variables = null)
    {
        var unbound = new List<string>();
        var run = new Run(this, text ?? "", variables, unbound);
        try
        {
            run.SkipWhite();
            if (!run.AtEnd) run.Expression(0);
            run.SkipWhite();
            return run.AtEnd ? unbound : Array.Empty<string>();
        }
        catch (ParseFailure) { return Array.Empty<string>(); }
    }

    // ------------------------------------------------------------------ implementation

    private sealed class ParseFailure : Exception
    {
        public ParseFailure(ExpressionError error, int position) { Error = error; Position = position; }
        public ExpressionError Error { get; }
        public int Position { get; }
    }

    private static bool IsIdentStart(char c) => char.IsLetter(c) || c == '_';
    private static bool IsIdentPart(char c) => char.IsLetterOrDigit(c) || c == '_';
    private bool IsKnownChar(char c) => char.IsLetterOrDigit(c) || c == '_' || "+-*/()=:\"".Contains(c) || c == Format.DecimalSeparator || c == Format.GroupSeparator;

    private static double D(IReadOnlyList<object> a, int i, double? fallback = null)
    {
        if (i >= a.Count) return fallback ?? throw new AccountingException(ErrorCode.InvalidArgument, "Missing function argument.");
        return R(a, i).ToDouble();
    }

    private static Rational R(IReadOnlyList<object> a, int i) =>
        i < a.Count && a[i] is Rational r ? r : throw new AccountingException(ErrorCode.InvalidArgument, "A numeric function argument is required.");

    private static long Count(IReadOnlyList<object> a, int min, int max)
    {
        if (a.Count < min || a.Count > max) throw new AccountingException(ErrorCode.InvalidArgument, "Wrong number of function arguments.");
        return 100_000_000;
    }

    private static Rational FromDouble(double value, long denominator)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) throw new AccountingException(ErrorCode.Overflow, "The function result is not a number.");
        return Rational.FromDouble(value, denominator).Reduce();
    }

    private sealed class Run
    {
        private readonly ExpressionParser _p;
        private readonly string _text;
        private readonly IReadOnlyDictionary<string, Rational>? _extra;
        private readonly List<string>? _unbound;
        public readonly Dictionary<string, Rational> Assignments = new(StringComparer.Ordinal);
        public int Position;

        public Run(ExpressionParser parser, string text, IReadOnlyDictionary<string, Rational>? extra, List<string>? unbound)
        { _p = parser; _text = text; _extra = extra; _unbound = unbound; }

        public bool AtEnd => Position >= _text.Length;
        public char Peek => AtEnd ? '\0' : _text[Position];
        public void SkipWhite() { while (!AtEnd && char.IsWhiteSpace(_text[Position])) Position++; }

        public object Expression(int depth)
        {
            if (depth > MaxDepth) throw new ParseFailure(ExpressionError.StackOverflow, Position);
            SkipWhite();
            // assignment: identifier '=' expression
            int save = Position;
            if (IsIdentStart(Peek))
            {
                string name = Identifier();
                SkipWhite();
                if (Peek == '=')
                {
                    int at = Position;
                    Position++;
                    if (_p._functions.ContainsKey(name)) throw new ParseFailure(ExpressionError.NotAVariable, save);
                    var value = Expression(depth + 1);
                    if (value is not Rational r) throw new ParseFailure(ExpressionError.ExpressionError, at);
                    Assignments[name] = r.Reduce();
                    return r;
                }
                Position = save;
            }
            var left = Additive(depth);
            SkipWhite();
            if (Peek == '=') throw new ParseFailure(ExpressionError.NotAVariable, save);
            return left;
        }

        private object Additive(int depth)
        {
            var left = Term(depth);
            while (true)
            {
                SkipWhite();
                char op = Peek;
                if (op != '+' && op != '-') return left;
                int at = Position++;
                var right = Term(depth);
                left = Apply(op, left, right, at);
            }
        }

        private object Term(int depth)
        {
            var left = Unary(depth);
            while (true)
            {
                SkipWhite();
                char op = Peek;
                if (op != '*' && op != '/') return left;
                int at = Position++;
                var right = Unary(depth);
                left = Apply(op, left, right, at);
            }
        }

        private object Unary(int depth)
        {
            if (depth > MaxDepth) throw new ParseFailure(ExpressionError.StackOverflow, Position);
            SkipWhite();
            if (Peek == '-' || Peek == '+')
            {
                char op = Peek;
                int at = Position++;
                var operand = Unary(depth + 1);
                if (operand is not Rational r) throw new ParseFailure(ExpressionError.ExpressionError, at);
                return op == '-' ? r.Negate() : r;
            }
            return Primary(depth);
        }

        private object Primary(int depth)
        {
            SkipWhite();
            if (AtEnd) throw new ParseFailure(ExpressionError.StackUnderflow, Position);
            char c = Peek;
            if (c == '(')
            {
                int open = Position++;
                var inner = Expression(depth + 1);
                SkipWhite();
                if (Peek != ')') throw new ParseFailure(ExpressionError.UnbalancedParens, AtEnd ? open : Position);
                Position++;
                return inner;
            }
            if (c == '"')
            {
                int start = Position++;
                int end = _text.IndexOf('"', Position);
                if (end < 0) throw new ParseFailure(ExpressionError.ExpressionError, start);
                string literal = _text[Position..end];
                Position = end + 1;
                return literal;
            }
            if (char.IsDigit(c) || c == _p.Format.DecimalSeparator) return Number();
            if (IsIdentStart(c))
            {
                int at = Position;
                string name = Identifier();
                SkipWhite();
                if (Peek == '(') return Call(name, at, depth);
                return Variable(name, at);
            }
            if (c == ')') throw new ParseFailure(ExpressionError.UnbalancedParens, Position);
            if (c is '*' or '/' or ':' or '=') throw new ParseFailure(ExpressionError.StackUnderflow, Position);
            throw new ParseFailure(ExpressionError.UndefinedCharacter, Position);
        }

        private object Call(string name, int at, int depth)
        {
            int open = Position++;
            var args = new List<object>();
            SkipWhite();
            if (Peek == ')') Position++;
            else
            {
                while (true)
                {
                    args.Add(Expression(depth + 1));
                    SkipWhite();
                    if (Peek == ':') { Position++; continue; }
                    if (Peek == ')') { Position++; break; }
                    throw new ParseFailure(AtEnd ? ExpressionError.UnbalancedParens : ExpressionError.ExpressionError, AtEnd ? open : Position);
                }
            }
            if (!_p._functions.TryGetValue(name, out var function)) throw new ParseFailure(ExpressionError.NotAFunction, at);
            if (_unbound is not null && args.Any(a => a is Rational)) { /* still evaluate so nested variables are collected */ }
            try { return function(args).Reduce(); }
            catch (AccountingException) { throw new ParseFailure(ExpressionError.NumericError, at); }
            catch (ArithmeticException) { throw new ParseFailure(ExpressionError.NumericError, at); }
        }

        private object Variable(string name, int at)
        {
            if (Assignments.TryGetValue(name, out var assigned)) return assigned;
            if (_extra is not null && _extra.TryGetValue(name, out var extra)) return extra;
            if (_p.Variables.TryGetValue(name, out var stored)) return stored;
            if (_p._functions.ContainsKey(name)) throw new ParseFailure(ExpressionError.ExpressionError, at);
            if (_unbound is not null)
            {
                if (!_unbound.Contains(name)) _unbound.Add(name);
                return Rational.One;
            }
            throw new ParseFailure(ExpressionError.IllegalVariable, at);
        }

        private string Identifier()
        {
            int start = Position;
            while (!AtEnd && IsIdentPart(_text[Position])) Position++;
            return _text[start..Position];
        }

        private Rational Number()
        {
            int start = Position;
            var digits = new System.Text.StringBuilder();
            int places = -1;
            while (!AtEnd)
            {
                char c = _text[Position];
                if (char.IsDigit(c)) { digits.Append((char)('0' + CharUnicodeInfo.GetDecimalDigitValue(c))); if (places >= 0) places++; Position++; }
                else if (c == _p.Format.DecimalSeparator)
                {
                    if (places >= 0) throw new ParseFailure(ExpressionError.ExpressionError, Position);
                    places = 0; Position++;
                }
                else if (c == _p.Format.GroupSeparator && c != '\0' && places < 0 && digits.Length > 0
                         && Position + 1 < _text.Length && char.IsDigit(_text[Position + 1])) Position++;
                else break;
            }
            if (digits.Length == 0) throw new ParseFailure(ExpressionError.ExpressionError, start);
            if (!AtEnd && IsIdentStart(_text[Position])) throw new ParseFailure(ExpressionError.ExpressionError, Position);
            var mantissa = BigInteger.Parse(digits.ToString(), CultureInfo.InvariantCulture);
            return new Rational(mantissa, BigInteger.Pow(10, Math.Max(places, 0)));
        }

        private static object Apply(char op, object left, object right, int at)
        {
            if (left is not Rational a || right is not Rational b) throw new ParseFailure(ExpressionError.ExpressionError, at);
            try
            {
                return op switch
                {
                    '+' => (a + b).Reduce(),
                    '-' => (a - b).Reduce(),
                    '*' => (a * b).Reduce(),
                    _ => b.IsZero ? throw new ParseFailure(ExpressionError.NumericError, at) : (a / b).Reduce(),
                };
            }
            catch (AccountingException) { throw new ParseFailure(ExpressionError.NumericError, at); }
        }
    }
}
