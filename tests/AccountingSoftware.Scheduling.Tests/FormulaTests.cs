using AccountingSoftware.Core;

namespace AccountingSoftware.Scheduling.Tests;

public class FormulaTests
{
    private static Rational Eval(string text, params (string Name, Rational Value)[] vars) =>
        Formula.Parse(text).Evaluate(vars.ToDictionary(v => v.Name, v => v.Value));

    [Theory]
    [InlineData("1+2*3", "7")]
    [InlineData("(1+2)*3", "9")]
    [InlineData("-2^2", "-4")]
    [InlineData("2^3^2", "512")]
    [InlineData("2^-1", "1/2")]
    [InlineData("10/4", "5/2")]
    [InlineData("1.25 + .75", "2")]
    [InlineData("  1250.50  ", "2501/2")]
    [InlineData("+5 - -3", "8")]
    [InlineData("abs(-3)", "3")]
    [InlineData("min(3, 1, 2)", "1")]
    [InlineData("max(3; 1; 2)", "3")]
    [InlineData("round(2.345, 2)", "47/20")]
    [InlineData("round(2.5)", "3")]
    [InlineData("floor(-1.5)", "-2")]
    [InlineData("ceil(1.2)", "2")]
    [InlineData("1/3 + 1/6", "1/2")]
    public void Evaluates_exactly(string text, string expected) =>
        Assert.Equal(Rational.Parse(expected), Eval(text));

    [Fact]
    public void Empty_formula_is_zero()
    {
        Assert.True(Formula.Parse("").IsEmpty);
        Assert.True(Formula.Parse(null).IsEmpty);
        Assert.Equal(Rational.Zero, Formula.Parse("   ").Evaluate());
    }

    [Fact]
    public void Variables_are_discovered_in_order_and_bound_on_evaluation()
    {
        var f = Formula.Parse("amount * rate / 12 + amount + _fee2");
        Assert.Equal(new[] { "amount", "rate", "_fee2" }, f.Variables);
        Assert.Equal(new Rational(1105), Eval("amount * rate / 12 + amount + _fee2", ("amount", 1000), ("rate", new Rational(6, 100)), ("_fee2", 100)));
    }

    [Fact]
    public void Unbound_variable_and_division_by_zero_are_errors()
    {
        var f = Formula.Parse("x / y");
        Assert.False(f.TryEvaluate(null, out _, out var error));
        Assert.Contains("x", error);
        Assert.False(f.TryEvaluate(new Dictionary<string, Rational> { ["x"] = 1, ["y"] = 0 }, out _, out error));
        Assert.Contains("zero", error);
        var ex = Assert.Throws<AccountingException>(() => f.Evaluate());
        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
    }

    [Theory]
    [InlineData("1 +")]
    [InlineData("(1")]
    [InlineData("foo(1)")]
    [InlineData("1 2")]
    [InlineData("$5")]
    [InlineData("1..2")]
    [InlineData("min(1,")]
    public void Syntax_errors_are_reported(string text)
    {
        Assert.False(Formula.TryParse(text, out var formula, out var error));
        Assert.Null(formula);
        Assert.False(string.IsNullOrEmpty(error));
        Assert.Throws<AccountingException>(() => Formula.Parse(text));
    }

    [Fact]
    public void Function_argument_counts_are_checked()
    {
        Assert.False(Formula.TryEvaluate("abs(1, 2)", null, out _, out var error));
        Assert.Contains("abs", error);
    }

    [Fact]
    public void Loan_functions_are_exact()
    {
        // 1000 borrowed at 1% per period over 12 periods
        var payment = Eval("pmt(0.01, 12, 1000)");
        Assert.Equal(Rational.Parse("-88.85"), payment.Round(2));
        Assert.Equal(new Rational(-10), Eval("ipmt(0.01, 1, 12, 1000)"));
        Assert.Equal(payment + 10, Eval("ppmt(0.01, 1, 12, 1000)"));

        var principal = Rational.Zero;
        var interest = Rational.Zero;
        for (int i = 1; i <= 12; i++)
        {
            principal += Eval("ppmt(0.01, i, 12, 1000)", ("i", i));
            interest += Eval("ipmt(0.01, i, 12, 1000)", ("i", i));
        }
        Assert.Equal(new Rational(-1000), principal);
        Assert.Equal(payment * 12, principal + interest);

        Assert.Equal(new Rational(-100), Eval("pmt(0, 10, 1000)"));
        Assert.Equal(Rational.Zero, Eval("ipmt(0, 3, 10, 1000)"));
    }

    [Fact]
    public void Fractional_power_is_approximated()
    {
        Assert.Equal(new Rational(3), Eval("9^0.5"));
        Assert.Equal(new Rational(1), Eval("7^0"));
    }
}
