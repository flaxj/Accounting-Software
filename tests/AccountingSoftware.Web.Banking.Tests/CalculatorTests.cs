using System.Globalization;
using AccountingSoftware.Web.Banking.Pages;

namespace AccountingSoftware.Web.Banking.Tests;

/// <summary>The financial calculator needs no book: every test drives the page as a visitor would.</summary>
public class CalculatorTests : BankingTest
{
    private const string N = "Number of payments", Rate = "Interest rate (% per year)", Pv = "Present value", Pmt = "Periodic payment", Fv = "Future value";

    private double Number(string label) => double.Parse(ValueOf(label), NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>The textbook loan of the tests: 15,000 at 8.5 % over 12 monthly payments of 1,308.30.</summary>
    private void EnterLoan()
    {
        Fill(N, "12");
        Fill(Rate, "8.5");
        Fill(Pv, "15000");
        Fill(Pmt, "-1308.30");
        Fill(Fv, "0");
    }

    [Fact]
    public void The_page_opens_with_the_example_and_solves_the_payment()
    {
        RenderPage<Calculator>();
        Assert.Equal(new[] { "12", "8.5", "15000", "-400", "0" }, new[] { N, Rate, Pv, Pmt, Fv }.Select(l => ValueOf(l)));
        Assert.Equal("12", ValueOf("Compounding"));
        Assert.Equal("12", ValueOf("Payments"));
        AssertText("Total of all payments: -4,800.00");

        Click("Calculate Periodic payment");

        Assert.Equal("-1308.3", ValueOf(Pmt));                  // 15000 * i / (1 - (1 + i)^-12), i = 8.5 % / 12
        AssertText("Total of all payments: -15,699.60");
        AssertNoErrors();
    }

    [Fact]
    public void It_solves_the_future_value()
    {
        RenderPage<Calculator>();
        // paying only 400 a month leaves most of the 15,000 owing after a year
        double i = 0.085 / 12, growth = Math.Pow(1 + i, 12);
        double expected = -(15000 * growth - 400 * (growth - 1) / i);

        Click("Calculate Future value");

        Assert.Equal(Math.Round(expected, 2), Number(Fv), 2);
        Assert.InRange(Number(Fv), -11400, -11300);
        AssertNoErrors();
    }

    [Fact]
    public void It_solves_the_present_value()
    {
        RenderPage<Calculator>();
        EnterLoan();
        Click("Clear Present value");
        Assert.Equal("", ValueOf(Pv));

        Click("Calculate Present value");

        Assert.InRange(Number(Pv), 14999.9, 15000.1);
        AssertNoErrors();
    }

    [Fact]
    public void It_solves_the_number_of_payments()
    {
        RenderPage<Calculator>();
        EnterLoan();
        Fill(N, "999");                                         // whatever stands in the box is ignored

        Click("Calculate Number of payments");

        Assert.Equal("12", ValueOf(N));
        AssertNoErrors();
    }

    [Fact]
    public void It_solves_the_interest_rate()
    {
        RenderPage<Calculator>();
        EnterLoan();
        Click("Clear Interest rate (% per year)");

        Click("Calculate Interest rate (% per year)");

        Assert.InRange(Number(Rate), 8.49, 8.51);
        AssertNoErrors();
    }

    [Fact]
    public void Payment_timing_and_frequencies_change_the_result()
    {
        RenderPage<Calculator>();
        Fill(N, "12");
        Fill(Rate, "6");
        Fill(Pv, "0");
        Fill(Pmt, "-100");
        Click("Calculate Future value");
        double ordinary = 100 * (Math.Pow(1.005, 12) - 1) / 0.005;       // 1,233.56
        Assert.Equal(Math.Round(ordinary, 2), Number(Fv), 2);

        Check("at the beginning");
        Click("Calculate Future value");
        Assert.Equal(Math.Round(ordinary * 1.005, 2), Number(Fv), 2);    // every deposit earns one period more

        Check("at the end of each period");
        Fill("Compounding", "Quarterly");
        Fill("Payments", "Quarterly");
        Click("Calculate Future value");
        Assert.Equal(Math.Round(100 * (Math.Pow(1.015, 12) - 1) / 0.015, 2), Number(Fv), 2);

        Fill("Decimal places", "0");
        Click("Calculate Future value");
        Assert.Equal("1304", ValueOf(Fv));
        AssertNoErrors();
    }

    [Fact]
    public void The_amortization_schedule_pays_the_loan_off()
    {
        RenderPage<Calculator>();
        Click("Calculate Periodic payment");
        Fill("First payment (for the schedule)", new DateOnly(2030, 1, 31));

        Click("Show amortization schedule");

        AssertNoErrors();
        Assert.Equal(new[] { "No.", "Date", "Payment", "Interest", "Principal", "Balance" }, TableHeaders("Amortization schedule").Select(h => h.Replace("▲", "").Trim()));
        var rows = TableRows("Amortization schedule");
        Assert.Equal(12, rows.Count(r => int.TryParse(r[0], out _)));
        Assert.Equal(new[] { "1", "2030-01-31", "1,308.30", "106.25", "1,202.05", "13,797.95" }, rows[0]);      // 15000 * 8.5 % / 12 = 106.25
        Assert.Equal(new[] { "2", "2030-02-28", "1,308.30", "97.74", "1,210.56", "12,587.39" }, rows[1]);
        Assert.Equal(new[] { "12", "2030-12-31", "1,308.27", "9.20", "1,299.07", "0.00" }, rows[11]);            // the last payment takes the rounding
        decimal Sum(int column) => rows.Take(12).Sum(r => decimal.Parse(r[column], CultureInfo.InvariantCulture));
        Assert.Equal(15000.00m, Sum(4));
        Assert.Equal(699.57m, Sum(3));
        Assert.Equal(15699.57m, Sum(2));
        AssertText("Payments 12 periods");
        AssertText("Total paid 15,699.57");
        AssertText("Total interest 699.57");
        AssertText("Interest share 4.5 %");

        Click("Download CSV");
        var csv = Downloads[^1];
        Assert.Equal("amortization.csv", csv.FileName);
        string[] lines = csv.Text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(13, lines.Length);
        Assert.Equal("Period,Date,Payment,Interest,Principal,Balance", lines[0]);
        Assert.Equal("1,2030-01-31,1308.30,106.25,1202.05,13797.95", lines[1]);
        Assert.Equal("12,2030-12-31,1308.27,9.20,1299.07,0.00", lines[12]);

        // changing a quantity withdraws the schedule, which no longer matches
        Fill(Pv, "20000");
        Assert.False(Exists("table caption:contains('Amortization schedule')") && TableRows("Amortization schedule").Count > 0);
        AssertNoText("Total interest");
    }

    [Fact]
    public void A_long_schedule_is_paged()
    {
        RenderPage<Calculator>();
        Fill(N, "360");
        Fill(Rate, "6");
        Fill(Pv, "200000");
        Click("Calculate Periodic payment");
        Assert.Equal("-1199.1", ValueOf(Pmt));                  // the classic 30 year mortgage

        Click("Show amortization schedule");

        AssertText("Payments 360 periods");
        Assert.Equal("1,000.00", TableRows("Amortization schedule")[0][3]);     // 200000 * 0.5 %
        Assert.Equal(24, TableRows("Amortization schedule").Count(r => int.TryParse(r[0], out _)));
        Click("Next");
        Assert.Equal("25", TableRows("Amortization schedule")[0][0]);
        AssertNoErrors();
    }

    [Fact]
    public void Unusable_input_is_explained()
    {
        RenderPage<Calculator>();

        Fill(Pv, "a lot");
        AssertInlineError("Enter plain numbers such as 15000 or -400.5.");
        Click("Calculate Periodic payment");
        Assert.Equal("-400", ValueOf(Pmt));                     // nothing was calculated
        Assert.Equal("a lot", ValueOf(Pv));

        Fill(Pv, "15000");
        Assert.Empty(InlineErrors);
        Click("Clear Number of payments");
        Click("Calculate Periodic payment");
        AssertText("This program can only calculate one value at a time. You must enter values for all but one quantity.");
        Assert.Equal("-400", ValueOf(Pmt));
        Click("Show amortization schedule");
        AssertText("Enter the number of payments, the interest rate and the present value first.");

        Fill(N, "5000");
        Click("Show amortization schedule");
        AssertText("The schedule needs between 1 and 1200 payments.");
        Fill(N, "0");
        Click("Calculate Periodic payment");
        AssertText("The number of payments cannot be zero.");

        Fill(N, "12");
        Fill(Rate, "0");
        Click("Calculate Periodic payment");
        AssertText("The interest rate cannot be zero.");

        Click("Reset");
        Assert.Equal(new[] { "12", "8.5", "15000", "-400", "0" }, new[] { N, Rate, Pv, Pmt, Fv }.Select(l => ValueOf(l)));
        AssertNoText("cannot be zero");
        AssertNoErrorPanel();
    }

    [Fact]
    public void The_calculator_links_to_the_loans()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Calculator>();

        Click("Loans and mortgages");

        AssertUrl(AreaNav.Loans);
        Page<Loans>();
        AssertText("No loan has been set up yet.");
    }
}
