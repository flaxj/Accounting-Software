using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport.Tests;

public class ImportMapTests
{
    private static readonly DateOnly Monday = new(2026, 6, 1);

    [Fact]
    public void Tokens_are_unique_description_words_the_weekday_and_memo_words()
    {
        var t = new TestBook();
        var draft = t.Draft(t.Bank, "-1", Monday, "SHELL  FUEL SHELL", memo: "card 1234 FUEL");
        Assert.Equal(new[] { "SHELL", "FUEL", "Monday", "card", "1234" }, AccountImportMap.Tokenize(draft));
    }

    [Fact]
    public void A_token_seen_with_one_account_only_gives_full_confidence()
    {
        var t = new TestBook();
        AccountImportMap.AddBayes(t.Bank, new[] { "SHELL" }, t.Fuel);
        var found = AccountImportMap.FindBayes(t.Bank, new[] { "SHELL", "never-seen" }, out int probability);
        Assert.Same(t.Fuel, found);
        Assert.Equal(100000, probability);
        Assert.Null(AccountImportMap.FindBayes(t.Savings, new[] { "SHELL" }));      // maps are per base account
        Assert.Null(AccountImportMap.FindBayes(t.Bank, new[] { "unknown" }));
    }

    [Fact]
    public void Bayes_combines_tokens_and_needs_ninety_percent()
    {
        var t = new TestBook();
        // "MARKET": 3x Food, 1x Fuel -> 75 % alone: below the threshold
        for (int i = 0; i < 3; i++) AccountImportMap.AddBayes(t.Bank, new[] { "MARKET" }, t.Food);
        AccountImportMap.AddBayes(t.Bank, new[] { "MARKET" }, t.Fuel);
        Assert.Null(AccountImportMap.FindBayes(t.Bank, new[] { "MARKET" }, out int p1));
        Assert.Equal(75000, p1);

        // a second token with the same split: 0.75*0.75 / (0.75*0.75 + 0.25*0.25) = 90 %
        for (int i = 0; i < 3; i++) AccountImportMap.AddBayes(t.Bank, new[] { "FRESH" }, t.Food);
        AccountImportMap.AddBayes(t.Bank, new[] { "FRESH" }, t.Fuel);
        Assert.Same(t.Food, AccountImportMap.FindBayes(t.Bank, new[] { "MARKET", "FRESH" }, out int p2));
        Assert.Equal(90000, p2);
    }

    [Fact]
    public void A_guess_pointing_to_a_deleted_account_is_ignored_and_can_be_cleaned_up()
    {
        var t = new TestBook();
        var temp = t.Book.CreateAccount("Temp", AccountType.Expense, parent: t.Expenses);
        AccountImportMap.AddBayes(t.Bank, new[] { "TEMP" }, temp);
        AccountImportMap.Add(t.Book, t.Bank, AccountImportMap.DescriptionCategory, "Temp shop", temp);
        t.Book.DeleteAccount(temp);

        Assert.Null(AccountImportMap.FindBayes(t.Bank, new[] { "TEMP" }));
        Assert.Null(AccountImportMap.Find(t.Book, t.Bank, AccountImportMap.DescriptionCategory, "Temp shop"));
        var entries = AccountImportMap.List(t.Book);
        Assert.Equal(2, entries.Count);
        Assert.All(entries, e => Assert.Null(e.TargetAccount));
        Assert.Equal(2, AccountImportMap.RemoveDangling(t.Book));
        Assert.Empty(AccountImportMap.List(t.Book));
        Assert.False(t.Bank.Slots.Contains(AccountImportMap.BayesSlot));
    }

    [Fact]
    public void The_session_learns_destinations_and_proposes_them_next_time()
    {
        var t = new TestBook();
        for (int i = 0; i < 2; i++)
        {
            var s = new ImportSession(t.Book);
            var row = s.AddDrafts(new[] { t.Draft(t.Bank, "-30", Monday.AddDays(7 * i), "SHELL STATION 0042") })[0];
            if (i == 0) Assert.Null(row.DestAccount);
            s.SetAction(row, ImportAction.Add);
            s.SetDestination(row, t.Fuel);
            s.Apply();
        }
        var next = new ImportSession(t.Book).AddDrafts(new[] { t.Draft(t.Bank, "-31", Monday.AddDays(21), "SHELL STATION 0099") })[0];
        Assert.Same(t.Fuel, next.DestAccount);
        Assert.False(next.DestSelectedManually);

        var entries = AccountImportMap.List(t.Book).Where(e => e.Category == AccountImportMap.BayesCategory).ToList();
        Assert.Contains(entries, e => e.Key == "SHELL" && e.Count == 2 && e.TargetAccount == t.Fuel && e.BaseAccount == t.Bank);
    }

    [Fact]
    public void Clearing_a_two_split_match_learns_the_other_account()
    {
        var t = new TestBook();
        t.Book.Post(Monday, "x", (t.Food, 12), (t.Bank, -12));
        var s = new ImportSession(t.Book);
        s.AddDrafts(new[] { t.Draft(t.Bank, "-12", Monday, "BAKERY CORNER") });
        Assert.Equal(1, s.Apply().Cleared);
        Assert.Same(t.Food, AccountImportMap.FindBayes(t.Bank, new[] { "BAKERY" }));
    }

    [Fact]
    public void Without_bayes_the_exact_description_and_memo_are_mapped()
    {
        var t = new TestBook();
        var settings = ImportSettings.Default with { UseBayes = false };
        var s = new ImportSession(t.Book, settings);
        var row = s.AddDrafts(new[] { t.Draft(t.Bank, "-30", Monday, "City Parking", memo: "garage") })[0];
        s.SetDestination(row, t.Fuel);
        s.Apply();

        Assert.Same(t.Fuel, AccountImportMap.Find(t.Book, t.Bank, AccountImportMap.DescriptionCategory, "City Parking"));
        Assert.Same(t.Fuel, AccountImportMap.Find(t.Book, t.Bank, AccountImportMap.MemoCategory, "garage"));
        Assert.Null(AccountImportMap.FindBayes(t.Bank, new[] { "City" }));

        var next = new ImportSession(t.Book, settings).AddDrafts(new[]
        {
            t.Draft(t.Bank, "-5", Monday.AddDays(20), "City Parking"), t.Draft(t.Bank, "-6", Monday.AddDays(20), "City Parking 2"),
        });
        Assert.Same(t.Fuel, next[0].DestAccount);
        Assert.Null(next[1].DestAccount);
    }

    [Fact]
    public void Mappings_can_be_listed_and_removed_one_by_one()
    {
        var t = new TestBook();
        AccountImportMap.AddBayes(t.Bank, new[] { "A", "B" }, t.Food);
        AccountImportMap.Add(t.Book, null, AccountImportMap.CsvAccountCategory, "Giro", t.Bank);
        var list = AccountImportMap.List(t.Book);
        Assert.Equal(3, list.Count);
        var csv = list.Single(e => e.Category == AccountImportMap.CsvAccountCategory);
        Assert.Null(csv.BaseAccount);
        Assert.True(AccountImportMap.Remove(t.Book, csv));
        Assert.False(AccountImportMap.Remove(t.Book, csv));
        Assert.True(AccountImportMap.Remove(t.Book, list.First(e => e.Key == "A")));
        Assert.Single(AccountImportMap.List(t.Book));
    }

    [Fact]
    public void Merging_accounts_repoints_learned_mappings_to_the_survivor()
    {
        var t = new TestBook();
        var other = t.Book.CreateAccount("Groceries", AccountType.Expense, parent: t.Expenses);
        AccountImportMap.AddBayes(t.Bank, new[] { "MARKET" }, other);
        AccountImportMap.Add(t.Book, t.Bank, AccountImportMap.DescriptionCategory, "Market", other);
        Assert.Equal(2, AccountImportMap.Repoint(t.Book, other.Id, t.Food));
        Assert.Same(t.Food, AccountImportMap.FindBayes(t.Bank, new[] { "MARKET" }));
        Assert.Same(t.Food, AccountImportMap.Find(t.Book, t.Bank, AccountImportMap.DescriptionCategory, "Market"));
    }

    [Fact]
    public void Accounts_are_found_by_online_id_exactly_or_by_longest_unique_prefix()
    {
        var t = new TestBook();
        AccountImportMap.SetOnlineId(t.Bank, "0001 12345 ");
        AccountImportMap.SetOnlineId(t.Savings, "0001 9");
        Assert.Same(t.Bank, AccountImportMap.FindByOnlineId(t.Book, "0001 12345"));        // trailing blank ignored
        Assert.Same(t.Savings, AccountImportMap.FindByOnlineId(t.Book, "0001 987 CUSIP"));  // prefix
        Assert.Null(AccountImportMap.FindByOnlineId(t.Book, "0002 1"));
        Assert.Null(AccountImportMap.FindByOnlineId(t.Book, ""));

        AccountImportMap.SetOnlineId(t.Visa, "0001 9");                                      // two equal-length prefixes: ambiguous
        Assert.Null(AccountImportMap.FindByOnlineId(t.Book, "0001 987 CUSIP"));
        AccountImportMap.SetOnlineId(t.Visa, "0001 98");                                     // longer prefix wins
        Assert.Same(t.Visa, AccountImportMap.FindByOnlineId(t.Book, "0001 987 CUSIP"));
        AccountImportMap.SetOnlineId(t.Visa, null);
        Assert.Null(AccountImportMap.GetOnlineId(t.Visa));
    }
}
