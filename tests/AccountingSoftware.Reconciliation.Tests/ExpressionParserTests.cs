using System.Globalization;
using AccountingSoftware.Core;
using static AccountingSoftware.Reconciliation.Tests.Fixture;

namespace AccountingSoftware.Reconciliation.Tests;

public class ExpressionParserTests
{
    private static Rational Eval(string text) 
    {
        var r = new ExpressionParser().Evaluate(text);
        Assert.True(r.Success, $"{text}: {r.Message} at {r.ErrorPosition}");
        return r.Value;
    }

    [Theory]
    [InlineData("1+2", "3")]
    [InlineData("2 + 3 * 4", "14")]
    [InlineData("(2 + 3) * 4", "20")]
    [InlineData("10 / 4", "5/2")]
    [InlineData("-3 + 5", "2")]
    [InlineData("--3", "3")]
    [InlineData("2 * -3", "-6")]
    [InlineData("1,234.50 + .5", "1235")]
    [InlineData("12.345", "12345/1000")]
    [InlineData("100 - 10 - 5", "85")]
    [InlineData("100 / 10 / 5", "2")]
    [InlineData("((((7))))", "7")]
    [InlineData("  42  ", "42")]
    [InlineData("", "0")]
    [InlineData("   ", "0")]
    public void Evaluates_arithmetic_exactly(string text, string expected)
    {
        Assert.Equal(R(expected), Eval(text));
    }

    [Fact]
    public void Arithmetic_is_exact_and_the_result_is_reduced()
    {
        var third = Eval("1/3");
        Assert.Equal(new Rational(1, 3), third);
        Assert.Equal(R("1"), Eval("1/3 + 1/3 + 1/3"));
        var r = Eval("2/4");
        Assert.Equal(System.Numerics.BigInteger.One, r.Numerator);
        Assert.Equal(new System.Numerics.BigInteger(2), r.Denominator);
        Assert.Equal(R("0.3"), Eval("0.1 + 0.2"));
    }

    [Theory]
    [InlineData("(1 + 2", ExpressionError.UnbalancedParens)]
    [InlineData("1 + 2)", ExpressionError.UnbalancedParens)]
    [InlineData("1 / 0", ExpressionError.NumericError)]
    [InlineData("1 / (2 - 2)", ExpressionError.NumericError)]
    [InlineData("1 + ", ExpressionError.StackUnderflow)]
    [InlineData("* 3", ExpressionError.StackUnderflow)]
    [InlineData("1 $ 2", ExpressionError.UndefinedCharacter)]
    [InlineData("#", ExpressionError.UndefinedCharacter)]
    [InlineData("unknown + 1", ExpressionError.IllegalVariable)]
    [InlineData("nofunc(1)", ExpressionError.NotAFunction)]
    [InlineData("5 = 3", ExpressionError.NotAVariable)]
    [InlineData("pmt = 3", ExpressionError.NotAVariable)]
    [InlineData("1.2.3", ExpressionError.ExpressionError)]
    [InlineData("1 2", ExpressionError.ExpressionError)]
    [InlineData("\"text\"", ExpressionError.ExpressionError)]
    public void Reports_errors(string text, ExpressionError expected)
    {
        var r = new ExpressionParser().Evaluate(text);
        Assert.False(r.Success);
        Assert.Equal(expected, r.Error);
        Assert.NotNull(r.Message);
        Assert.InRange(r.ErrorPosition, 0, text.Length);
        Assert.Equal(Rational.Zero, r.Value);
    }

    [Fact]
    public void Error_position_points_at_the_problem()
    {
        var p = new ExpressionParser();
        Assert.Equal(4, p.Evaluate("12 + $").ErrorPosition - 1);
        Assert.Equal(2, p.Evaluate("1 / 0").ErrorPosition);
        Assert.Equal(6, p.Evaluate("1 + 2 )").ErrorPosition);
        Assert.Equal("Illegal variable in expression.", p.Evaluate("x").Message);
    }

    [Fact]
    public void Deep_nesting_is_a_stack_overflow_error_not_a_crash()
    {
        var text = new string('(', 5000) + "1" + new string(')', 5000);
        Assert.Equal(ExpressionError.StackOverflow, new ExpressionParser().Evaluate(text).Error);
    }

    [Fact]
    public void Variables_can_be_assigned_read_and_supplied()
    {
        var p = new ExpressionParser();
        Assert.Equal(R("5"), p.Evaluate("rent = 2 + 3").Value);
        Assert.Equal(R("5"), p.Variables["rent"]);
        Assert.Equal(R("15"), p.Evaluate("rent * 3").Value);
        Assert.Equal(R("7"), p.Evaluate("a = 3 + (b = 4)").Value);
        Assert.Equal(R("4"), p.Variables["b"]);

        var extra = new Dictionary<string, Rational> { ["i"] = 7, ["rent"] = 100 };
        Assert.Equal(R("107"), p.Evaluate("rent + i", extra).Value);      // supplied variables win
        Assert.False(p.Evaluate("i").Success);                              // and are not kept

        // a failed expression assigns nothing
        Assert.False(p.Evaluate("c = 1 / 0").Success);
        Assert.False(p.Variables.ContainsKey("c"));
    }

    [Fact]
    public void User_variables_persist_in_the_book()
    {
        var f = new Fixture();
        var p = ExpressionParser.ForBook(f.Book);
        p.Evaluate("tax_rate = 19 / 100");
        p.SaveVariables(f.Book);

        var loaded = BookSerializer.Deserialize(BookSerializer.Serialize(f.Book), f.Clock);
        var q = ExpressionParser.ForBook(loaded);
        Assert.Equal(R("19"), q.Evaluate("100 * tax_rate").Value);
    }

    [Fact]
    public void Unbound_variables_can_be_listed()
    {
        var p = new ExpressionParser();
        p.Variables["known"] = 1;
        Assert.Equal(new[] { "amount", "i" }, p.FindUnboundVariables("amount * known + pmt(0.01 : i : 100) + amount").ToArray());
        Assert.Empty(p.FindUnboundVariables("1 + 2"));
        Assert.Empty(p.FindUnboundVariables("1 +"));
    }

    [Fact]
    public void Functions_use_colon_separated_arguments()
    {
        var p = new ExpressionParser();
        Assert.Equal(R("3"), p.Evaluate("max(1 : 3 : 2)").Value);
        Assert.Equal(R("1"), p.Evaluate("min(1 : 3 : 2)").Value);
        Assert.Equal(R("4.5"), p.Evaluate("abs(-4.5)").Value);
        Assert.Equal(R("3.14"), p.Evaluate("round(3.14159 : 2)").Value);
        Assert.Equal(R("599.55"), p.Evaluate("pmt( 0.06 / 12 : 360 : 100000 : 0 : 0 )").Value.Round(2));
        Assert.Equal(R("500.00"), p.Evaluate("ipmt( 0.06 / 12 : 1 : 360 : 100000 : 0 : 0 )").Value.Round(2));
        Assert.Equal(R("99.55"), p.Evaluate("ppmt( 0.06 / 12 : 1 : 360 : 100000 : 0 : 0 )").Value.Round(2));
        Assert.Equal(ExpressionError.NumericError, p.Evaluate("abs(1 : 2)").Error);
        Assert.Equal(ExpressionError.NumericError, p.Evaluate("abs(\"x\")").Error);

        p.RegisterFunction("double", a => (Rational)a[0] * 2);
        Assert.Equal(R("14"), p.Evaluate("double(3 + 4)").Value);
        p.RegisterFunction("len", a => ((string)a[0]).Length);
        Assert.Equal(R("5"), p.Evaluate("len(\"hello\")").Value);
        Assert.Throws<AccountingException>(() => p.RegisterFunction("1bad", a => 0));
    }

    [Fact]
    public void Number_format_follows_the_locale()
    {
        var german = new ExpressionParser(ExpressionNumberFormat.FromCulture(CultureInfo.GetCultureInfo("de-DE")));
        Assert.Equal(R("1234.56"), german.Evaluate("1.234,56").Value);
        Assert.Equal(R("3"), german.Evaluate("1,5 + 1,5").Value);

        var custom = new ExpressionParser(new ExpressionNumberFormat(',', ' '));
        Assert.Equal(R("1234567.5"), custom.Evaluate("1 234 567,5").Value);
    }

    [Fact]
    public void Amount_cells_round_half_up_and_treat_invalid_text_as_zero()
    {
        var p = new ExpressionParser();
        Assert.Equal(R("33.33"), p.EvaluateAmount("100 / 3", 100));
        Assert.Equal(R("0.13"), p.EvaluateAmount("0.125", 100));
        Assert.Equal(R("0"), p.EvaluateAmount("12 +", 100));
        Assert.True(p.TryEvaluate("19.99 * 3", out var v));
        Assert.Equal(R("59.97"), v);
        Assert.False(p.TryEvaluate("19.99 *", out _));
    }
}
