using AccountingSoftware.Reconciliation;
using AccountingSoftware.Scheduling;
using AccountingSoftware.Web.Banking.Pages;

namespace AccountingSoftware.Web.Banking.Tests;

public class LoanTests : BankingTest
{
    private const string VanLoan = "Liabilities:Van Loan", Interest = "Expenses:Loan Interest", Insurance = "Expenses:Insurance:Liability Insurance";

    /// <summary>The first of the month three months ago: four monthly instalments have fallen due by today.</summary>
    private static DateOnly Start => new DateOnly(Today.Year, Today.Month, 1).AddMonths(-3);

    /// <summary>The demo company with the two accounts a loan needs (they are made in the chart of accounts, another area).</summary>
    private void LoadCompanyWithLoanAccounts(string user = "clerk")
    {
        LoadDemoCompany(user: user);
        Host.Execute("admin", book =>
        {
            book.CreateAccount("Van Loan", AccountType.Liability, parent: book.Accounts.Single(a => a.FullName == "Liabilities"));
            book.CreateAccount("Loan Interest", AccountType.Expense, parent: book.Accounts.Single(a => a.FullName == "Expenses"));
        });
    }

    private Rational Balance(string account) => Read(book => book.Accounts.Single(a => a.FullName == account).Balance);

    private T TheLoan<T>(Func<Loan, T> read) => Read(book => read(new LoanAssistant(book).Loans.Single()));

    /// <summary>24,000 at 6 % over two years, paid monthly from checking: 1,063.69 a month, 120.00 interest in the first.</summary>
    private void FillVanLoan()
    {
        Fill("Name", "Delivery van");
        PickAccount("Loan account (the liability)", VanLoan);
        Fill("Loan amount", "24000");
        Fill("Interest rate (% per year)", "6");
        Fill("Start date", Start);
        Fill("Length", "2");
        Fill("Memo of the payments", "Van loan repayment");
        PickAccount("Paid from", Checking);
        PickAccount("Interest goes to", Interest);
    }

    private void SaveVanLoan()
    {
        RenderPage<LoanEditor>(AreaNav.Loans + "/new");
        FillVanLoan();
        Click("Save loan");
        AssertSuccess("Loan saved.");
        ClearToasts();
    }

    [Fact]
    public void A_loan_is_set_up_with_its_repayment_schedule()
    {
        LoadCompanyWithLoanAccounts();
        RenderPage<Loans>();
        AssertText("No loan has been set up yet.");

        Click("New loan");
        Page<LoanEditor>();
        AssertUrl(AreaNav.Loans + "/new");

        // ---- nothing entered yet
        Click("Save loan");
        AssertInlineError("Enter the loan amount.");
        Assert.Equal("Enter the interest rate.", FieldError("Interest rate (% per year)"));
        Assert.Empty(Read(book => new LoanAssistant(book).Loans.ToList()));

        Fill("Name", "Delivery van");
        Fill("Loan amount", "24000");
        Fill("Interest rate (% per year)", "six");
        Click("Review repayment schedule");
        Assert.Equal("Enter a number such as 4.25.", FieldError("Interest rate (% per year)"));
        Fill("Interest rate (% per year)", "6");
        Fill("Start date", Start);
        Fill("Length", "2");
        Fill("Memo of the payments", "Van loan repayment");
        Click("Review repayment schedule");
        AssertInlineError("Please select a valid loan account.");          // the engine names the first missing account
        PickAccount("Loan account (the liability)", VanLoan);
        PickAccount("Paid from", Checking);
        PickAccount("Interest goes to", Interest);

        // ---- the schedule before saving
        Click("Review repayment schedule");
        AssertNoErrors();
        Assert.Equal(new[] { "No.", "Date", "Payment", "Principal", "Interest", "Additional", "Total due" }, TableHeaders("Repayment schedule").Select(h => h.Replace("▲", "").Trim()));
        var rows = TableRows("Repayment schedule");
        Assert.Equal(24, rows.Count);
        Assert.Equal(new[] { "1", Iso(Start), "1,063.69", "943.69", "120.00", "", "1,063.69" }, rows[0]);       // 24000 * 6 % / 12 = 120
        Assert.Equal(new[] { "2", Iso(Start.AddMonths(1)), "1,063.69", "948.41", "115.28", "", "1,063.69" }, rows[1]);
        Assert.Equal(new[] { "24", Iso(Start.AddMonths(23)), "1,063.79", "1,058.50", "5.29", "", "1,063.79" }, rows[23]);
        decimal principal = rows.Sum(r => decimal.Parse(r[3], System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(24000.00m, principal);                     // the instalments pay the loan off to the cent
        AssertText("Payments left 24 instalments");
        AssertText("Regular payment 1,063.69 USD");
        AssertText("Interest still to pay 1,528.66 USD");
        AssertText("Everything still to pay 25,528.66 USD");
        Assert.Empty(Read(book => new LoanAssistant(book).Loans.ToList()));     // reviewing saves nothing

        Click("Download CSV");
        var csv = Downloads[^1];
        Assert.Equal("loan-schedule.csv", csv.FileName);
        string[] lines = csv.Text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(25, lines.Length);
        Assert.Equal("No.,Date,Payment,Principal,Interest,Additional,Total", lines[0]);
        Assert.Equal($"1,{Iso(Start)},1063.69,943.69,120.00,,1063.69", lines[1]);

        // ---- save
        Click("Save loan");
        AssertSuccess("Loan saved.");
        Guid id = TheLoan(l => l.Id);
        AssertUrl($"{AreaNav.Loans}/{id}");
        Page<LoanEditor>();
        Read(book =>
        {
            var loan = new LoanAssistant(book).Loans.Single();
            Assert.Equal(("Delivery van", new Rational(24000), new Rational(6), Start, 2, LoanPeriodSize.Years),
                (loan.Name, loan.Principal, loan.InterestRate, loan.StartDate, loan.NumPeriods, loan.PeriodSize));
            Assert.Equal(VanLoan, book.GetAccount(loan.PrimaryAccountId!.Value).FullName);
            Assert.Equal(Checking, book.GetAccount(loan.RepayFromAccountId!.Value).FullName);
            Assert.Equal(Interest, book.GetAccount(loan.RepayInterestAccountId!.Value).FullName);
            Assert.Equal("Van loan repayment", loan.RepaymentMemo);
            Assert.Equal(0, loan.LastPostedInstance);
            return 0;
        });
        Assert.Equal("Delivery van", ValueOf("Name"));
        Assert.Equal(VanLoan, ValueOf("Loan account (the liability)"));
        AssertText("Last posted instalment: none.");
        Assert.Equal(24, TableRows("Repayment schedule").Count);

        // ---- the list
        Navigate(AreaNav.Loans);
        var row = Assert.Single(TableRows("Loans"));
        Assert.Equal(new[] { "Delivery van", VanLoan, "24,000.00" }, row.Take(3));
        Assert.Equal(Iso(Start), row[4]);
        Assert.Contains("1,063.69", row[6]);
        Click("Delivery van");
        AssertUrl($"{AreaNav.Loans}/{id}");
    }

    [Fact]
    public void Single_payments_are_posted_from_the_loan()
    {
        LoadCompanyWithLoanAccounts();
        SaveVanLoan();
        Rational checking = Balance(Checking);

        Click("Post the next payment");

        AssertSuccess("Payment 1 posted (1 transaction(s)).");
        Assert.Equal(1, TheLoan(l => l.LastPostedInstance));
        var posted = Read(book => book.Accounts.Single(a => a.FullName == VanLoan).Splits.Select(s => s.Transaction).Single());
        Assert.Equal(Start, posted.PostedDate);
        Assert.Equal(checking - Rational.Parse("1063.69"), Balance(Checking));
        Assert.Equal(Rational.Parse("943.69"), Balance(VanLoan));          // a debit on the liability: the debt goes down
        Assert.Equal(Rational.Parse("120.00"), Balance(Interest));
        AssertText("Last posted instalment: 1");
        Assert.Equal(23, TableRows("Repayment schedule").Count);           // the schedule shows what is left
        AssertText("Payments left 23 instalments");

        // the second one on a date of the user's choice
        Fill("Posting date", Start.AddMonths(1).AddDays(4));
        ClearToasts();
        Click("Post the next payment");
        AssertSuccess("Payment 2 posted (1 transaction(s)).");
        Assert.Equal(Rational.Parse("943.69") + Rational.Parse("948.41"), Balance(VanLoan));
        Assert.Equal(Rational.Parse("120.00") + Rational.Parse("115.28"), Balance(Interest));
        Assert.Contains(Start.AddMonths(1).AddDays(4), Read(book => book.Accounts.Single(a => a.FullName == VanLoan).Splits.Select(s => s.Transaction.PostedDate).ToList()));
        Assert.Equal(2, TheLoan(l => l.LastPostedInstance));
    }

    [Fact]
    public void Scheduled_transactions_pay_the_loan_as_the_schedule_says()
    {
        LoadCompanyWithLoanAccounts();
        SaveVanLoan();
        Host.Execute("admin", book => { foreach (var s in new ScheduledTransactionService(book).All) s.Enabled = false; });

        Click("Create scheduled transactions");
        AssertDialog("Create scheduled transactions");
        AssertText("24 occurrence(s)");
        AssertText(VanLoan);
        Click("Create 1 scheduled transaction(s)");

        AssertNoDialog();
        AssertSuccess("1 scheduled transaction(s) created.");
        var sx = Read(book => new ScheduledTransactionService(book).All.Where(s => s.Enabled).Select(s => (s.Name, s.StartDate, s.TotalOccurrences)).Single());
        Assert.Equal((Start, 24), (sx.StartDate!.Value, sx.TotalOccurrences));

        // four instalments have fallen due; creating them posts exactly the first four rows of the schedule
        Navigate(AreaNav.SinceLastRun);
        Page<SinceLastRun>();
        AssertText("4 instance(s)");
        if (IsEnabled("Run automatic creation now")) Click("Run automatic creation now"); else Click("Apply decisions");
        AssertNoErrors();
        var principal = Read(book => book.Accounts.Single(a => a.FullName == VanLoan).Splits.OrderBy(s => s.Transaction.PostedDate)
            .Select(s => (s.Transaction.PostedDate, s.Amount)).ToList());
        Assert.Equal(new[]
        {
            (Start, Rational.Parse("943.69")), (Start.AddMonths(1), Rational.Parse("948.41")),
            (Start.AddMonths(2), Rational.Parse("953.15")), (Start.AddMonths(3), Rational.Parse("957.92")),
        }, principal);
        Assert.Equal(Rational.Parse("120.00") + Rational.Parse("115.28") + Rational.Parse("110.54") + Rational.Parse("105.77"), Balance(Interest));

        // asking again creates nothing twice
        Navigate($"{AreaNav.Loans}/{TheLoan(l => l.Id)}");
        Click("Create scheduled transactions");
        AssertText("exists already: will be skipped");
        Assert.False(IsEnabled("Create 0 scheduled transaction(s)"));
    }

    [Fact]
    public void An_additional_payment_is_added_to_every_instalment()
    {
        LoadCompanyWithLoanAccounts();
        RenderPage<LoanEditor>(AreaNav.Loans + "/new");
        FillVanLoan();

        Check("Insurance");
        Click("Review repayment schedule");
        AssertInlineError("Enter the amount of 'Insurance'.");
        Fill("Amount per payment", "85");
        PickAccount("Paid to", Insurance);
        Click("Review repayment schedule");

        AssertNoErrors();
        Assert.Equal(new[] { "1", Iso(Start), "1,063.69", "943.69", "120.00", "85.00", "1,148.69" }, TableRows("Repayment schedule")[0]);
        AssertText("Everything still to pay 27,568.66 USD");               // 25,528.66 + 24 x 85
        Click("Save loan");
        AssertSuccess("Loan saved.");
        var option = TheLoan(l => l.Options.Single(o => o.Enabled));
        Assert.Equal(("Insurance", new Rational(85)), (option.Name, option.Amount));

        Rational checking = Balance(Checking), insurance = Balance(Insurance);
        ClearToasts();
        Click("Post the next payment");
        AssertNoErrors();
        Assert.Equal(checking - Rational.Parse("1148.69"), Balance(Checking));
        Assert.Equal(insurance + new Rational(85), Balance(Insurance));
    }

    [Fact]
    public void A_loan_is_changed_and_deleted()
    {
        LoadCompanyWithLoanAccounts();
        SaveVanLoan();
        Guid id = TheLoan(l => l.Id);

        Fill("Interest rate (% per year)", "12");
        Fill("Length", "12");
        Fill("Unit of the length", "months");
        Click("Save loan");
        AssertSuccess("Loan saved.");
        Assert.Equal((new Rational(12), 12, LoanPeriodSize.Months), TheLoan(l => (l.InterestRate, l.NumPeriods, l.PeriodSize)));
        var rows = TableRows("Repayment schedule");
        Assert.Equal(12, rows.Count);
        Assert.Equal("240.00", rows[0][4]);                     // 24000 * 1 %
        Assert.Equal("2,132.37", rows[0][2]);
        AssertUrl($"{AreaNav.Loans}/{id}");

        Navigate(AreaNav.Loans);
        ClickInRow("Delivery van", "Delete");
        AssertDialog("Delete loan");
        Click("Cancel");
        Assert.Single(TableRows("Loans"));
        ClickInRow("Delivery van", "Delete");
        Click("Delete");
        AssertNoDialog();
        AssertNoErrors();
        Assert.Empty(Read(book => new LoanAssistant(book).Loans.ToList()));
        AssertText("No loan has been set up yet.");
    }

    [Fact]
    public void An_auditor_can_review_but_not_save_a_loan()
    {
        LoadCompanyWithLoanAccounts();
        SaveVanLoan();
        Guid id = TheLoan(l => l.Id);
        SignIn("auditor");
        long version = Host.Version;

        Navigate(AreaNav.Loans);
        Navigate($"{AreaNav.Loans}/{id}");
        Assert.False(IsEnabled("Save loan"));
        Assert.False(IsEnabled("Post the next payment"));
        Assert.False(IsEnabled("Create scheduled transactions"));
        Assert.Equal(24, TableRows("Repayment schedule").Count);
        Navigate(AreaNav.Loans);
        Assert.False(HasButton("New loan"));
        Assert.Equal(version, Host.Version);
        AssertNoErrorPanel();
    }
}
