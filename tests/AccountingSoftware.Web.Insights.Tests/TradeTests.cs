using AccountingSoftware.Investments;
using AccountingSoftware.Web.Insights.Pages.Investments;

namespace AccountingSoftware.Web.Insights.Tests;

/// <summary>The stock transaction assistant: buy, sell, split, dividends, validation and roles.</summary>
public class TradeTests : InsightsTest
{
    private const string Gains = "Income:Capital Gains", Dividends = "Income:Dividend Income", Commissions = "Expenses:Commissions";

    private sealed record LotState(string Title, DateOnly? Opened, Rational Balance, Rational Basis, Rational Gain);
    private sealed record State(Rational Shares, Rational Checking, Rational Gains, Rational Dividends, Rational Commissions, List<LotState> Lots, int Transactions, int Unassigned);

    private State Snapshot() => Read(book =>
    {
        Account A(string name) => book.Accounts.Single(a => a.FullName == name);
        var lots = new LotService(book);
        return new State(A(AcmePath).Balance, A(Checking).Balance, A(Gains).Balance, A(Dividends).Balance, A(Commissions).Balance,
            lots.DescribeLots(A(AcmePath), includeClosed: true).OrderBy(l => l.OpenedOn).ThenBy(l => l.Lot.Title).Select(l => new LotState(l.Lot.Title, l.OpenedOn, l.Balance, l.RemainingBasis, l.RealizedGain)).ToList(),
            book.Transactions.Count, lots.GetUnassignedSplits(A(AcmePath)).Count);
    });

    private void OpenAssistant(string user = "clerk")
    {
        LoadDemoCompany(user: user);
        RenderPage<TradePage>();
        AssertText("Choose");
        Assert.False(HasButton("Record transaction"));
        SelectOption("Stock or fund account", AcmeOption);
        Assert.Equal(Money.Date(Today), ValueOf("Date"));
    }

    private string Recorded(string term)
    {
        var card = Find(".card[role='status']");
        var terms = card.QuerySelectorAll("dt").Select(t => Norm(t.TextContent)).ToList();
        var values = card.QuerySelectorAll("dd").Select(t => Norm(t.TextContent)).ToList();
        Assert.Contains(term, terms);
        return values[terms.IndexOf(term)];
    }

    [Fact]
    public void Buying_shares_opens_a_lot_pays_from_the_bank_and_records_the_price()
    {
        OpenAssistant();
        var before = Snapshot();
        Assert.Equal("Buy", ValueOf("All kinds"));
        AssertText($"The share balance on that day is {Ui.Shares(before.Shares)} ACME.");

        Fill("Shares", "10");
        Fill("Price per share (USD)", "30");
        Assert.Equal("300.00", ValueOf("Total value of the shares"));
        Assert.Equal("300.00", ValueOf("Cash paid"));
        Fill("Fees or commission", "4.95");
        Assert.Equal("304.95", ValueOf("Cash paid"));
        Assert.Equal("Checking Account", ValueOf("Pay from account").Split(':')[^1]);
        Fill("Description", "Buy ten ACME");
        Fill("Number", "T-1");
        Assert.Empty(FindAll("li.alert-danger"));

        Click("Record transaction");

        AssertSuccess("Stock transaction recorded.");
        Assert.Equal("Buy ten ACME", Recorded("Transaction"));
        Assert.Equal(Money.Date(Today), Recorded("Date"));
        Assert.Equal($"30.00 USD on {Money.Date(Today)}", Recorded("Price recorded"));
        AssertText("Entered by " + User.DisplayName);
        Assert.Equal("", ValueOf("Shares"));                         // the form is ready for the next entry

        var after = Snapshot();
        Assert.Equal(before.Shares + 10, after.Shares);
        Assert.Equal(before.Checking - new Rational(30495, 100), after.Checking);
        Assert.Equal(before.Commissions + new Rational(495, 100), after.Commissions);
        Assert.Equal(before.Gains, after.Gains);
        Assert.Equal(before.Lots.Count + 1, after.Lots.Count);
        var lot = after.Lots.Single(l => l.Opened == Today);
        Assert.Equal(new Rational(10), lot.Balance);
        Assert.Equal(new Rational(300), lot.Basis);
        Assert.Equal(0, after.Unassigned);
        Assert.Equal(before.Transactions + 1, after.Transactions);
        var t = Read(book =>
        {
            var txn = book.Transactions.Single(x => x.Description == "Buy ten ACME");
            var price = book.Prices.LookupLatest(book.Accounts.Single(a => a.FullName == AcmePath).Commodity!, book.DefaultCurrency)!;
            return (txn.Num, txn.PostedDate, Sum: txn.Splits.Aggregate(Rational.Zero, (s, x) => s + x.Value), PriceDate: price.Date, Price: price.Value);
        });
        Assert.Equal(("T-1", Today, Rational.Zero), (t.Num, t.PostedDate, t.Sum));
        Assert.Equal((Today, new Rational(30)), (t.PriceDate, t.Price));
        AssertText($"The share balance on that day is {Ui.Shares(after.Shares)} ACME.");

        // the recorded transaction opens from the result card
        Click("Buy ten ACME");
        AssertDialog("Transaction");
        Assert.Contains(AcmePath, Text);
        Assert.Contains("304.95", Text);
        Click("Close dialog");
        AssertNoErrors();
    }

    [Fact]
    public void Selling_shares_closes_the_oldest_lot_first_and_posts_the_capital_gain()
    {
        OpenAssistant();
        var before = Snapshot();
        var oldest = before.Lots[0];
        Assert.True(oldest.Balance > 50);
        Rational expectedGain = 50 * (new Rational(40) - oldest.Basis / oldest.Balance);

        Click("Sell");
        Assert.Equal("Sell", ValueOf("All kinds"));
        Fill("Shares", "50");
        Fill("Total value of the shares", "2000");
        Assert.Equal(Money.ForInput(new Rational(40), 1000000), ValueOf("Price per share (USD)"));
        Assert.Equal("2000.00", ValueOf("Cash received"));
        Assert.Equal("", ValueOf("Capital gain (optional)"));
        Assert.Empty(FindAll("li.alert-danger"));

        Click("Record transaction");

        AssertSuccess("Stock transaction recorded.");
        Assert.Equal(Usd(expectedGain), Recorded("Realized gain"));
        var after = Snapshot();
        Assert.Equal(before.Shares - 50, after.Shares);
        Assert.Equal(before.Checking + 2000, after.Checking);
        Assert.Equal(before.Gains - expectedGain, after.Gains);                 // income is credit-normal
        Assert.Equal(oldest.Balance - 50, after.Lots[0].Balance);
        Assert.Equal(oldest.Gain + expectedGain, after.Lots[0].Gain);
        Assert.Equal(oldest.Basis - 50 * (oldest.Basis / oldest.Balance), after.Lots[0].Basis);
        Assert.Equal(before.Lots[1], after.Lots[1]);
        Assert.Equal(0, after.Unassigned);
        // the gain is a transaction of its own between the security and the gains account
        Assert.Equal(before.Transactions + 2, after.Transactions);
        var gainTxn = Read(book => book.Accounts.Single(a => a.FullName == Gains).Splits.Where(s => s.Transaction.PostedDate == Today)
            .Select(s => (s.Value, Others: s.Transaction.Splits.Where(o => o != s).Select(o => o.Account!.FullName).ToList(), Sum: s.Transaction.Splits.Aggregate(Rational.Zero, (x, o) => x + o.Value))).Single());
        Assert.Equal(-expectedGain, gainTxn.Value);
        Assert.Equal(new[] { AcmePath }, gainTxn.Others);
        Assert.Equal(Rational.Zero, gainTxn.Sum);
        AssertNoErrors();
    }

    [Fact]
    public void Selling_from_a_chosen_lot_uses_that_lots_cost()
    {
        OpenAssistant();
        var before = Snapshot();
        var newest = before.Lots[^1];
        Rational expectedGain = 10 * (new Rational(40) - newest.Basis / newest.Balance);
        Assert.NotEqual(before.Lots[0].Basis / before.Lots[0].Balance, newest.Basis / newest.Balance);

        Click("Sell");
        Fill("Shares", "10");
        Fill("Price per share (USD)", "40");
        ClickSelector("details > summary");
        Assert.Equal(before.Lots.Count, TableRows("Open lots").Count);

        // the chosen shares must add up to the shares sold
        Fill("Shares to close from " + newest.Title, "4");
        Assert.NotEmpty(FindAll("li.alert-danger"));
        long version = Host.Version;
        Click("Record transaction");
        AssertInlineError("Correct the problems listed below the form.");
        Assert.Equal(before.Transactions, Snapshot().Transactions);

        Fill("Shares to close from " + newest.Title, "10");
        Assert.Empty(FindAll("li.alert-danger"));
        ClearToasts();
        Click("Record transaction");

        AssertSuccess("Stock transaction recorded.");
        Assert.Equal(Usd(expectedGain), Recorded("Realized gain"));
        var after = Snapshot();
        Assert.Equal(before.Lots[0], after.Lots[0]);
        Assert.Equal(newest.Balance - 10, after.Lots[^1].Balance);
        Assert.Equal(newest.Gain + expectedGain, after.Lots[^1].Gain);
        Assert.Equal(before.Gains - expectedGain, after.Gains);
        AssertNoErrorPanel();
    }

    [Fact]
    public void Selling_more_than_is_held_is_refused_and_nothing_is_recorded()
    {
        OpenAssistant();
        var before = Snapshot();
        Click("Sell");
        Fill("Shares", (before.Shares + 1).ToString());
        Fill("Price per share (USD)", "40");
        var problems = FindAll("li.alert-danger").Select(p => Norm(p.TextContent)).ToList();
        // one message, the engine's (the page no longer adds a check of its own)
        Assert.StartsWith("Cannot sell more shares than are held on ", Assert.Single(problems));
        Assert.Contains($"({Ui.Shares(before.Shares)}", problems[0]);

        long version = Host.Version;
        Click("Record transaction");

        AssertInlineError("Correct the problems listed below the form.");
        Assert.Equal(before, Snapshot() with { Lots = before.Lots });
        Assert.Equal(before.Lots, Snapshot().Lots);
        Assert.False(Exists(".card[role='status']"));
        Assert.DoesNotContain(Toasts, t => t.Level == ToastLevel.Success);

        // text that is not an amount keeps the previous value and blocks recording until it is corrected
        Fill("Shares", "10");
        Assert.Empty(FindAll("li.alert-danger"));
        Fill("Shares", "ten");
        AssertText("An amount box holds an entry that was not understood");
        Click("Record transaction");
        AssertInlineError("Correct the highlighted amounts first; nothing was recorded.");
        Assert.Equal(before.Transactions, Snapshot().Transactions);

        Click("Clear");
        Assert.Equal("", ValueOf("Shares"));
        Assert.Empty(InlineErrors);
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_two_for_one_split_doubles_the_shares_and_keeps_the_cost()
    {
        OpenAssistant();
        var before = Snapshot();

        Click("Stock split");
        Assert.False(Exists("#tr-shares"));
        Fill("Split ratio: new shares", "2");
        Fill("for old shares", "1");
        Assert.Equal(Money.ForInput(before.Shares * 2, 10000), ValueOf("Share balance after the split"));
        Assert.Empty(FindAll("li.alert-danger"));

        Click("Record transaction");

        AssertSuccess("Stock transaction recorded.");
        var after = Snapshot();
        Assert.Equal(before.Shares * 2, after.Shares);
        Assert.Equal(before.Checking, after.Checking);
        Assert.Equal(before.Gains, after.Gains);
        Assert.Equal(before.Lots.Count, after.Lots.Count);
        for (int i = 0; i < before.Lots.Count; i++)
        {
            Assert.Equal(before.Lots[i].Balance * 2, after.Lots[i].Balance);
            Assert.Equal(before.Lots[i].Basis, after.Lots[i].Basis);
        }
        Assert.Equal(0, after.Unassigned);
        AssertText($"The share balance on that day is {Ui.Shares(after.Shares)} ACME.");

        // and back: a reverse split 1 for 2
        Click("Reverse split");
        Fill("Split ratio: new shares", "1");
        Fill("for old shares", "2");
        Assert.Equal(Money.ForInput(before.Shares, 10000), ValueOf("Share balance after the split"));
        Click("Record transaction");
        var back = Snapshot();
        Assert.Equal(before.Shares, back.Shares);
        Assert.Equal(before.Lots.Select(l => (l.Balance, l.Basis)), back.Lots.Select(l => (l.Balance, l.Basis)));
        AssertNoErrors();
    }

    [Fact]
    public void A_cash_dividend_is_income_and_a_reinvested_dividend_buys_shares()
    {
        OpenAssistant();
        var before = Snapshot();

        Click("Dividend");
        Assert.False(Exists("#tr-shares"));
        Fill("Dividend amount", "55");
        Assert.Equal("55.00", ValueOf("Cash received"));
        Assert.Equal("Dividend Income", ValueOf("Dividend income account").Split(':')[^1]);
        Click("Record transaction");

        AssertSuccess("Stock transaction recorded.");
        var paid = Snapshot();
        Assert.Equal(before.Shares, paid.Shares);
        Assert.Equal(before.Checking + 55, paid.Checking);
        Assert.Equal(before.Dividends - 55, paid.Dividends);
        Assert.Equal(before.Lots, paid.Lots);
        Assert.Equal(before.Transactions + 1, paid.Transactions);

        // reinvested: no cash moves, the dividend buys two more shares
        ClearToasts();
        Click("Reinvest dividend");
        Assert.False(HasField("Number"));
        Click("Record transaction");
        AssertInlineError("Enter the dividend amount and the shares received.");
        Fill("Dividend amount", "63.18");
        Fill("Shares received", "2");
        Click("Record transaction");

        AssertSuccess("Stock transaction recorded.");
        var reinvested = Snapshot();
        Assert.Equal(paid.Shares + 2, reinvested.Shares);
        Assert.Equal(paid.Checking, reinvested.Checking);
        Assert.Equal(paid.Dividends - new Rational(6318, 100), reinvested.Dividends);
        Assert.Equal(paid.Lots.Count + 1, reinvested.Lots.Count);
        var lot = reinvested.Lots.Single(l => l.Opened == Today);
        Assert.Equal((new Rational(2), new Rational(6318, 100)), (lot.Balance, lot.Basis));
        Assert.Equal(0, reinvested.Unassigned);
        AssertNoErrorPanel();
    }

    [Fact]
    public void The_assistant_asks_for_the_account_and_a_dated_entry_uses_the_share_balance_of_that_day()
    {
        LoadDemoCompany(user: "clerk");
        RenderPageWith<TradePage>(new { }, $"?account={AcmeId:D}&kind=Dividend");
        Assert.Equal(AcmeId.ToString(), ValueOf("Stock or fund account"));
        Assert.Equal("Dividend", ValueOf("All kinds"));
        Assert.True(HasField("Dividend amount"));

        // before the first purchase there is nothing to sell: only opening kinds are offered
        DateOnly early = new(FiscalYear - 2, 1, 15);
        Fill("Date", early);
        AssertText("The share balance on that day is " + Ui.Shares(Rational.Zero) + " ACME.");
        Assert.False(IsEnabled("Sell") && OptionsOf("All kinds").Contains("Sell"));
        Assert.DoesNotContain("Dividend", OptionsOf("All kinds"));

        SelectOption("Stock or fund account", "(choose an account)");
        Assert.False(HasButton("Record transaction"));
        AssertNoErrors();
    }

    [Fact]
    public void An_auditor_can_look_at_the_assistant_but_cannot_record()
    {
        LoadDemoCompany(user: "auditor");
        RenderPageWith<TradePage>(new { }, $"?account={AcmeId:D}&kind=Buy");
        AssertText("Your role cannot enter transactions.");
        Assert.False(IsEnabled("Record transaction"));
        long version = Host.Version;

        SignIn("clerk");
        AssertNoText("Your role cannot enter transactions.");
        Assert.True(IsEnabled("Record transaction"));
        Assert.Equal(version, Host.Version);
        AssertNoErrors();
    }
}
