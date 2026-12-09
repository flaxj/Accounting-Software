using AccountingSoftware.Investments;
using AccountingSoftware.Web.Insights.Pages.Investments;

namespace AccountingSoftware.Web.Insights.Tests;

/// <summary>The lot viewer: lots and their entries, scrub, manual assignment, gains, policy and roles.</summary>
public class LotsTests : InsightsTest
{
    private const string Gains = "Income:Capital Gains";

    private sealed record LotState(Guid Id, string Title, string Notes, DateOnly? Opened, Rational Bought, Rational Balance, Rational Basis, Rational Gain, int Entries);
    private sealed record State(Rational Shares, Rational GainsAccount, List<LotState> Lots, int Unassigned, int Transactions);

    private State Snapshot() => Read(book =>
    {
        var acme = book.Accounts.Single(a => a.FullName == AcmePath);
        var lots = new LotService(book);
        return new State(acme.Balance, book.Accounts.Single(a => a.FullName == Gains).Balance,
            lots.DescribeLots(acme, includeClosed: true).OrderBy(l => l.OpenedOn).Select(l => new LotState(l.Lot.Id, l.Lot.Title, l.Lot.Notes, l.OpenedOn, l.OpenedAmount, l.Balance, l.RemainingBasis, l.RealizedGain, l.Splits.Count)).ToList(),
            lots.GetUnassignedSplits(acme).Count, book.Transactions.Count);
    });

    private void AssertUnchanged(State before)
    {
        var now = Snapshot();
        Assert.Equal(before with { Lots = now.Lots }, now);
        Assert.Equal(before.Lots, now.Lots);
    }

    private static Rational Sum(IEnumerable<Rational> values) => values.Aggregate(Rational.Zero, (a, b) => a + b);

    private void OpenAcme(string user = "clerk")
    {
        LoadDemoCompany(user: user);
        RenderPageWith<LotsPage>(new { AccountId = AcmeId });
    }

    [Fact]
    public void The_lot_viewer_shows_the_lots_of_the_chosen_account_and_the_entries_of_a_lot()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<LotsPage>();
        AssertText("Choose an account");
        var s = Snapshot();

        SelectOption("Stock or fund account", AcmeOption);
        AssertUrl("/insights/investments/lots/" + AcmeId.ToString("D"));
        Assert.Equal(Ui.Shares(s.Shares) + " ACME", Tile("Shares held"));
        Assert.Equal(s.Lots.Count(l => !l.Balance.IsZero).ToString(), Tile("Open lots"));
        Assert.Equal("0 closed", TileNote("Open lots"));
        Assert.Equal(Usd(Sum(s.Lots.Select(l => l.Basis))), Tile("Remaining basis"));
        Assert.Equal(Usd(Sum(s.Lots.Select(l => l.Gain))), Tile("Realized gain in lots"));
        Assert.True(Sum(s.Lots.Select(l => l.Gain)).IsPositive);
        Assert.Equal(s.Shares, Sum(s.Lots.Select(l => l.Balance)));

        var rows = TableRows("Lots of the account");
        Assert.Equal(s.Lots.Count, rows.Count);
        for (int i = 0; i < rows.Count; i++)
            Assert.Equal(new[] { s.Lots[i].Title, Money.Date(s.Lots[i].Opened), "", Ui.Shares(s.Lots[i].Bought), Ui.Shares(s.Lots[i].Balance), Plain(s.Lots[i].Basis), s.Lots[i].Gain.IsZero ? "" : Plain(s.Lots[i].Gain), "Open" }, rows[i]);
        AssertText("Every entry of the account belongs to a lot.");
        AssertText("Select a lot to see its entries and to work with it.");

        // the lot that was partly sold: purchase, sale and the realized gain
        var sold = s.Lots.Single(l => !l.Gain.IsZero);
        Click(sold.Title);
        Assert.Equal(sold.Title, Norm(Find("#lot-detail-heading").TextContent));
        var entries = TableRows("Entries of the lot");
        Assert.Equal(sold.Entries, entries.Count);
        Assert.Contains(entries, e => e[1].EndsWith("opening") && e[2] == Ui.Shares(sold.Bought));
        Assert.Contains(entries, e => e[1].EndsWith("realized gain") && e[4] == Plain(sold.Gain));
        Assert.Contains(entries, e => e[2] == Ui.Shares(sold.Balance - sold.Bought) && e[4] == Plain(sold.Gain));
        var footer = FindAll("table tfoot td").Select(c => Norm(c.TextContent)).ToList();
        Assert.Contains(Ui.Shares(sold.Balance), footer);
        Assert.Contains(Plain(sold.Basis), footer);
        Assert.Contains(Plain(sold.Gain), footer);

        // an entry opens its transaction
        using (Within("section[aria-labelledby='lot-detail-heading']")) ClickSelector("tbody button.link");
        AssertDialog("Transaction");
        Click("Close dialog");

        Click(sold.Title);                                           // selecting again closes the details
        AssertText("Select a lot to see its entries and to work with it.");
        AssertUnchanged(s);
        AssertNoErrors();
    }

    [Fact]
    public void Scrubbing_clean_lots_changes_nothing()
    {
        OpenAcme();
        var before = Snapshot();
        long version = Host.Version;

        Click("Scrub account");

        AssertSuccess("Scrub finished: nothing to change.");
        AssertText("Scrub result");
        AssertText("Clean Nothing needed to be changed.");
        AssertUnchanged(before);

        Click("Dismiss");
        AssertNoText("Scrub result");

        Click(before.Lots[0].Title);
        Click("Scrub lot");
        AssertSuccess("Lot scrubbed: nothing to change.");
        Assert.Equal(before.Lots, Snapshot().Lots);
        AssertNoErrors();
    }

    [Fact]
    public void A_deleted_lot_releases_its_entries_and_the_scrub_rebuilds_lots_and_gains()
    {
        OpenAcme();
        var before = Snapshot();
        var sold = before.Lots.Single(l => !l.Gain.IsZero);

        Assert.Equal("Capital Gains", ValueOf("Capital gains account (USD)").Split(':')[^1]);
        Click(sold.Title);
        Click("Delete");
        AssertDialog("Delete this lot?");
        Click("Cancel");
        AssertNoDialog();
        AssertUnchanged(before);
        Click("Delete");
        Click("Delete lot");
        AssertNoDialog();
        AssertSuccess("Lot deleted.");
        var broken = Snapshot();
        Assert.Equal(before.Lots.Count - 1, broken.Lots.Count);
        Assert.Equal(2, broken.Unassigned);                                         // the purchase and the sale; the gain is gone
        Assert.Equal(before.GainsAccount + sold.Gain, broken.GainsAccount);
        Assert.Equal(before.Transactions - 1, broken.Transactions);
        AssertText("2 unassigned");
        Assert.Equal(2, TableRows("Entries that are not assigned to a lot").Count);
        Assert.Equal((before.Lots.Count - 1).ToString(), Tile("Open lots"));
        Assert.Equal(Usd(Rational.Zero), Tile("Realized gain in lots"));

        ClearToasts();
        Click("Scrub account");

        AssertSuccess("Scrub finished: the lots were updated.");
        AssertText("Scrub result");
        AssertText("2 entries assigned");
        AssertText("1 lots created");
        var repaired = Snapshot();
        Assert.Equal(0, repaired.Unassigned);
        Assert.Equal(before.GainsAccount, repaired.GainsAccount);
        Assert.Equal(before.Transactions, repaired.Transactions);
        Assert.Equal(before.Lots.Select(l => (l.Opened, l.Bought, l.Balance, l.Basis, l.Gain, l.Entries)), repaired.Lots.Select(l => (l.Opened, l.Bought, l.Balance, l.Basis, l.Gain, l.Entries)));
        AssertText("Every entry of the account belongs to a lot.");
        Assert.Equal(Usd(sold.Gain), Tile("Realized gain in lots"));
        Assert.Equal(before.Lots.Count.ToString(), Tile("Open lots"));
        AssertNoErrors();
    }

    [Fact]
    public void In_a_locked_period_lot_changes_need_the_journaled_override()
    {
        OpenAcme();
        var before = Snapshot();
        var sold = before.Lots.Single(l => !l.Gain.IsZero);
        // the books are closed up to today: the realized gain of the sale lies in the locked period
        ExecuteElsewhere(book => AccountingSoftware.Reconciliation.PeriodLock.SetLockDate(book, book.Clock.Today()), "controller");

        Click(sold.Title);
        Click("Delete");
        Click("Delete lot");
        AssertNoDialog();
        Assert.Contains($"The accounting period is closed through {Money.Date(Today)}", InlineErrors.Single());
        AssertText("Nothing was changed. Tick \"Override read-only\" and repeat the action if the change is intended.");
        AssertUnchanged(before);
        Assert.DoesNotContain(Toasts, t => t.Level == ToastLevel.Success);

        Check("Override read-only (journaled)");
        AssertNoText("Nothing was changed.");
        ClearToasts();
        Click("Delete");
        Click("Delete lot");
        AssertSuccess("Lot deleted.");
        var broken = Snapshot();
        Assert.Equal(before.Lots.Count - 1, broken.Lots.Count);
        Assert.Equal(before.GainsAccount + sold.Gain, broken.GainsAccount);
        // the override left its trace in the audit journal and the period stays closed
        Assert.Equal("clerk", Read(book => book.Journal.Entries.Last(e => e.Category == "reconciliation.period.lock-override").User));
        Assert.Equal(Today, Read(AccountingSoftware.Reconciliation.PeriodLock.GetLockDate));

        ClearToasts();
        Click("Scrub account");
        AssertSuccess("Scrub finished: the lots were updated.");
        var repaired = Snapshot();
        Assert.Equal(before.GainsAccount, repaired.GainsAccount);
        Assert.Equal(0, repaired.Unassigned);
        AssertNoErrors();
    }

    [Fact]
    public void Unassigned_entries_are_placed_by_hand_and_the_gain_is_computed_for_the_sale()
    {
        OpenAcme();
        var before = Snapshot();
        var sold = before.Lots.Single(l => !l.Gain.IsZero);
        Click(sold.Title);
        Click("Delete");
        Click("Delete lot");
        Assert.Equal(2, Snapshot().Unassigned);
        var free = TableRows("Entries that are not assigned to a lot");
        string purchase = Ui.Shares(sold.Bought), sale = Ui.Shares(sold.Balance - sold.Bought);
        Assert.Contains(free, r => r[2] == purchase);
        Assert.Contains(free, r => r[2] == sale);
        // nothing is selected: the lot buttons explain themselves by being off
        using (Within("section[aria-labelledby='free-heading']")) Assert.False(IsEnabled("To selected lot", nth: 0));

        // the purchase opens a new lot by the policy
        using (Within("section[aria-labelledby='free-heading']")) ClickInRow(purchase, "By policy");
        AssertSuccess("Entry assigned by the lot policy.");
        var opened = Snapshot();
        Assert.Equal(1, opened.Unassigned);
        var lot = opened.Lots.Single(l => before.Lots.All(b => b.Id != l.Id));
        Assert.Equal((sold.Opened, sold.Bought, sold.Bought), (lot.Opened, lot.Bought, lot.Balance));

        // select it: the what-if column shows the gain the sale would realize there, then place the sale in it
        using (Within("section[aria-labelledby='lots-heading']")) Click(lot.Title);
        Assert.Contains("Gain if assigned to " + lot.Title, TableHeaders("Entries that are not assigned to a lot"));
        Assert.Equal(Plain(sold.Gain), TableRows("Entries that are not assigned to a lot").Single()[4]);
        ClearToasts();
        using (Within("section[aria-labelledby='free-heading']")) Click("To selected lot");
        AssertSuccess("Entry placed in the lot.");
        var placed = Snapshot();
        Assert.Equal(0, placed.Unassigned);
        Assert.Equal(sold.Balance, placed.Lots.Single(l => l.Id == lot.Id).Balance);
        Assert.Equal(Rational.Zero, placed.Lots.Single(l => l.Id == lot.Id).Gain);
        Assert.Equal(before.GainsAccount + sold.Gain, placed.GainsAccount);

        // compute the gain of the sale: a realized gain transaction is posted again
        Click("Compute the gain of the entry of");
        Assert.Contains(Toasts, t => t.Level == ToastLevel.Info && t.Message.StartsWith("Gain: ") && t.Message.Contains(Usd(sold.Gain)));
        var done = Snapshot();
        Assert.Equal(before.GainsAccount, done.GainsAccount);
        Assert.Equal(before.Transactions, done.Transactions);
        Assert.Equal((sold.Balance, sold.Basis, sold.Gain), done.Lots.Single(l => l.Id == lot.Id) is var l2 ? (l2.Balance, l2.Basis, l2.Gain) : default);
        Assert.Contains(TableRows("Entries of the lot"), e => e[1].EndsWith("realized gain") && e[4] == Plain(sold.Gain));

        // and clear it again from the entry
        ClearToasts();
        Click("Remove the recorded gain of the entry of");
        AssertSuccess("Recorded gain removed.");
        Assert.Equal(before.GainsAccount + sold.Gain, Snapshot().GainsAccount);
        Click("Compute gains");
        AssertSuccess("Gains computed.");
        Assert.Equal(before.GainsAccount, Snapshot().GainsAccount);
        AssertNoErrors();
    }

    [Fact]
    public void A_lot_is_renamed_and_an_empty_lot_is_created_and_deleted()
    {
        OpenAcme();
        var before = Snapshot();

        Click(before.Lots[1].Title);
        Click("Rename");
        AssertDialog("Lot title and notes");
        Assert.Equal(before.Lots[1].Title, ValueOf("Title"));
        Fill("Title", " ");
        ClickSelector(".modal-footer .btn-primary");
        AssertInlineError("Enter a title.");
        Fill("Title", "September purchase");
        Fill("Notes", "Bought after the summer dip");
        ClickSelector(".modal-footer .btn-primary");
        AssertNoDialog();
        AssertSuccess("Lot updated.");
        var renamed = Snapshot().Lots.Single(l => l.Id == before.Lots[1].Id);
        Assert.Equal(("September purchase", "Bought after the summer dip"), (renamed.Title, renamed.Notes));
        Assert.Contains(TableRows("Lots of the account"), r => r[0] == "September purchase");
        AssertText("Bought after the summer dip");

        ClearToasts();
        Click("New lot");
        AssertSuccess("Lot created.");
        var created = Snapshot();
        Assert.Equal(before.Lots.Count + 1, created.Lots.Count);
        var empty = created.Lots.Single(l => before.Lots.All(b => b.Id != l.Id));
        Assert.Equal(empty.Title, Norm(Find("#lot-detail-heading").TextContent));      // the new lot is selected
        Assert.Empty(TableRows("Entries of the lot"));

        ClearToasts();
        Click("Delete");
        Click("Delete lot");
        AssertSuccess("Lot deleted.");
        Assert.Equal(before.Lots.Count, Snapshot().Lots.Count);
        Assert.Equal(before.Shares, Snapshot().Shares);
        AssertNoErrors();
    }

    [Fact]
    public void The_lot_policy_of_the_account_decides_which_lot_a_sale_closes()
    {
        OpenAcme();
        var before = Snapshot();
        Assert.Equal("", ValueOf("Lot policy of this account"));
        AssertText("In effect: " + LotPolicies.Resolve(LotPolicyKind.Fifo).DisplayName);

        SelectOption("Lot policy of this account", LotPolicies.Resolve(LotPolicyKind.Lifo).DisplayName);
        AssertSuccess("Lot policy changed.");
        Assert.Equal(LotPolicyKind.Lifo, Read(book => LotPolicies.GetOwn(book.Accounts.Single(a => a.FullName == AcmePath))));
        AssertText("In effect: " + LotPolicies.Resolve(LotPolicyKind.Lifo).DisplayName);
        Assert.Equal(before.Lots, Snapshot().Lots);                                 // existing entries stay where they are

        // a sale now takes the newest lot
        Navigate($"{Ui.Invest}/trade?account={AcmeId:D}&kind=Sell");
        Page<TradePage>();
        Fill("Shares", "10");
        Fill("Price per share (USD)", "40");
        Click("Record transaction");
        AssertSuccess("Stock transaction recorded.");
        var after = Snapshot();
        Assert.Equal(before.Lots[0], after.Lots[0]);
        Assert.Equal(before.Lots[^1].Balance - 10, after.Lots[^1].Balance);

        // the book default applies to accounts that inherit
        Navigate($"{Ui.Invest}/lots/{AcmeId:D}");
        SelectOption("Lot policy of this account", "(inherit)");
        SelectOption("Default lot policy of the book", LotPolicies.Resolve(LotPolicyKind.Manual).DisplayName);
        AssertSuccess("Default lot policy changed.");
        Assert.Equal(LotPolicyKind.Manual, Read(LotPolicies.GetBookDefault));
        Assert.Null(Read(book => LotPolicies.GetOwn(book.Accounts.Single(a => a.FullName == AcmePath))));
        AssertText("In effect: " + LotPolicies.Resolve(LotPolicyKind.Manual).DisplayName);
        AssertNoErrors();
    }

    [Fact]
    public void An_auditor_sees_the_lots_but_cannot_change_them()
    {
        OpenAcme("auditor");
        var before = Snapshot();
        AssertText("Your role can view lots but not change them.");
        Assert.Equal(before.Lots.Count, TableRows("Lots of the account").Count);
        Assert.False(IsEnabled("Scrub account"));
        Assert.False(IsEnabled("New lot"));
        Click(before.Lots[0].Title);
        Assert.False(IsEnabled("Rename"));
        Assert.False(IsEnabled("Delete"));
        Assert.False(IsEnabled("Scrub lot"));
        AssertUnchanged(before);
        AssertNoErrors();
    }
}
