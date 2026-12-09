using AccountingSoftware.Core;
using static AccountingSoftware.Core.AccountType;

namespace AccountingSoftware.Core.Tests;

public class AccountTypeRuleTests
{
    private static readonly AccountType[] AssetLiab = { Bank, Cash, Asset, Stock, Mutual, AccountType.Currency, Credit, Liability, Receivable, Payable };
    private static readonly AccountType[] AllReal = { Bank, Cash, Asset, Credit, Liability, Stock, Mutual, AccountType.Currency, Income, Expense, Equity, Receivable, Payable, Trading };

    [Fact]
    public void Parent_child_compatibility_matrix()
    {
        foreach (var child in AllReal)
        {
            Assert.True(AccountTypeRules.CanBeChildOf(child, Root), $"{child} under Root");
            foreach (var parent in AllReal)
            {
                bool expected =
                    AssetLiab.Contains(child) ? AssetLiab.Contains(parent)
                    : child is Income or Expense ? parent is Income or Expense
                    : child == Equity ? parent == Equity
                    : parent == Trading; // child is Trading
                Assert.True(expected == AccountTypeRules.CanBeChildOf(child, parent), $"{child} under {parent}");
            }
        }
        Assert.False(AccountTypeRules.CanBeChildOf(Root, Root));
        Assert.False(AccountTypeRules.CanBeChildOf(None, Asset));
    }

    [Fact]
    public void Type_conversion_groups()
    {
        var groups = new[]
        {
            new[] { Bank, Cash, Asset, Credit, Liability, Income, Expense, Equity },
            new[] { Stock, Mutual, AccountType.Currency },
            new[] { Receivable }, new[] { Payable }, new[] { Trading },
        };
        foreach (var from in AllReal)
            foreach (var to in AllReal)
            {
                bool expected = groups.Any(g => g.Contains(from) && g.Contains(to));
                Assert.True(expected == AccountTypeRules.CanConvert(from, to), $"{from} -> {to}");
            }
        Assert.False(AccountTypeRules.CanConvert(Root, Asset));
    }

    [Fact]
    public void Fundamental_classes_and_flags()
    {
        foreach (var t in new[] { Bank, Cash, Asset, Stock, Mutual, AccountType.Currency, Receivable }) Assert.Equal(Asset, AccountTypeRules.Fundamental(t));
        foreach (var t in new[] { Credit, Liability, Payable }) Assert.Equal(Liability, AccountTypeRules.Fundamental(t));
        Assert.Equal(Income, AccountTypeRules.Fundamental(Income));
        Assert.Equal(Expense, AccountTypeRules.Fundamental(Expense));
        Assert.Equal(Equity, AccountTypeRules.Fundamental(Equity));
        Assert.Equal(None, AccountTypeRules.Fundamental(Trading));
        Assert.True(AccountTypeRules.IsPriced(Stock) && AccountTypeRules.IsPriced(Mutual) && !AccountTypeRules.IsPriced(Bank));
        Assert.True(AccountTypeRules.IsApAr(Receivable) && AccountTypeRules.IsApAr(Payable) && !AccountTypeRules.IsApAr(Asset));
        Assert.True(AccountTypeRules.IsAssetOrLiability(Credit) && !AccountTypeRules.IsAssetOrLiability(Receivable) && !AccountTypeRules.IsAssetOrLiability(Income));
        Assert.DoesNotContain(Root, AccountTypeRules.CreatableTypes);
        Assert.DoesNotContain(AccountType.Currency, AccountTypeRules.CreatableTypes);
        Assert.Equal(13, AccountTypeRules.CreatableTypes.Count);
    }

    [Fact]
    public void Sign_reversal_policy_and_labels()
    {
        foreach (var t in new[] { Liability, Payable, Equity, Income, Credit }) Assert.True(AccountTypeRules.IsReversed(t, SignReversalPolicy.CreditAccounts));
        foreach (var t in new[] { Bank, Asset, Expense, Receivable }) Assert.False(AccountTypeRules.IsReversed(t, SignReversalPolicy.CreditAccounts));
        Assert.True(AccountTypeRules.IsReversed(Expense, SignReversalPolicy.IncomeExpense));
        Assert.False(AccountTypeRules.IsReversed(Liability, SignReversalPolicy.IncomeExpense));
        Assert.False(AccountTypeRules.IsReversed(Income, SignReversalPolicy.None));
        Assert.Equal(("Deposit", "Withdrawal"), AccountTypeRules.ColumnLabels(Bank));
        Assert.Equal(("Payment", "Charge"), AccountTypeRules.ColumnLabels(Credit));
        Assert.Equal(("Invoice", "Payment"), AccountTypeRules.ColumnLabels(Receivable));
        Assert.Equal(("Funds In", "Funds Out"), AccountTypeRules.ColumnLabels(None));
        Assert.Equal(("Debit", "Credit"), AccountTypeRules.ColumnLabels(Root));
    }
}

public class AccountTests
{
    [Fact]
    public void Create_validates_name_type_and_parent()
    {
        var f = new Fx();
        Assert.Equal("Assets:Bank", f.Bank.FullName);
        Assert.Same(f.Usd, f.Bank.Commodity);
        Assert.Equal(100, f.Bank.Scu);
        Assert.Equal(2, f.Bank.Depth);
        Fx.Throws(ErrorCode.InvalidArgument, () => f.Book.CreateAccount("", Asset));
        Fx.Throws(ErrorCode.InvalidArgument, () => f.Book.CreateAccount("A:B", Asset));
        Fx.Throws(ErrorCode.IncompatibleAccountType, () => f.Book.CreateAccount("Rent", Expense, parent: f.Assets));
        Fx.Throws(ErrorCode.IncompatibleAccountType, () => f.Book.CreateAccount("X", Root));
        Fx.Throws(ErrorCode.IncompatibleAccountType, () => f.Book.CreateAccount("X", AccountType.Currency));
        Fx.Throws(ErrorCode.InvalidArgument, () => f.Bank.Name = "Has:Colon");
    }

    [Fact]
    public void Lookup_by_full_name_code_and_id()
    {
        var f = new Fx();
        Assert.Same(f.Food, f.Book.FindAccountByFullName("Expenses:Food"));
        Assert.Null(f.Book.FindAccountByFullName("Expenses:Nope"));
        Assert.Same(f.Cash, f.Book.FindAccountByCode("1020"));
        Assert.Same(f.Bank, f.Book.GetAccount(f.Bank.Id));
        Fx.Throws(ErrorCode.NotFound, () => f.Book.GetAccount(Guid.NewGuid()));
        f.Book.AccountSeparator = "/";
        Assert.Equal("Assets/Bank", f.Bank.FullName);
        Assert.Same(f.Bank, f.Book.FindAccountByFullName("Assets/Bank"));
        var odd = f.Book.CreateAccount("A:B", Asset);
        f.Book.AccountSeparator = ":";
        Assert.Equal(new[] { odd }, f.Book.AccountsWithSeparatorInName());
    }

    [Fact]
    public void Hidden_is_inherited_placeholder_is_not()
    {
        var f = new Fx();
        f.Assets.Hidden = true;
        Assert.True(f.Bank.IsEffectivelyHidden);
        Assert.False(f.Bank.Hidden);
        Assert.False(f.Food.IsEffectivelyHidden);
        f.Bank.Placeholder = true;
        Assert.Equal(PlaceholderStatus.This, f.Bank.GetPlaceholderStatus());
        Assert.Equal(PlaceholderStatus.Child, f.Assets.GetPlaceholderStatus());
        Assert.Equal(PlaceholderStatus.None, f.Expenses.GetPlaceholderStatus());
    }

    [Fact]
    public void Opening_balance_flag_only_on_equity()
    {
        var f = new Fx();
        f.Bank.IsOpeningBalance = true;
        Assert.False(f.Bank.IsOpeningBalance);
        f.Opening.IsOpeningBalance = true;
        Assert.True(f.Opening.IsOpeningBalance);
        Assert.Same(f.Opening, f.Book.FindOpeningBalanceAccount(f.Usd));
        Assert.Null(f.Book.FindOpeningBalanceAccount(f.Eur));
    }

    [Fact]
    public void Reparent_rules()
    {
        var f = new Fx();
        f.Card.MoveTo(f.Assets);
        Assert.Equal("Assets:Card", f.Card.FullName);
        Assert.DoesNotContain(f.Card, f.Liabilities.Children);
        Fx.Throws(ErrorCode.IncompatibleAccountType, () => f.Food.MoveTo(f.Assets));
        Fx.Throws(ErrorCode.InvalidArgument, () => f.Assets.MoveTo(f.Bank));
        Fx.Throws(ErrorCode.InvalidArgument, () => f.Assets.MoveTo(f.Assets));
        Fx.Throws(ErrorCode.InvalidState, () => f.Book.Root.MoveTo(f.Assets));
        Fx.Throws(ErrorCode.InvalidArgument, () => f.Bank.MoveTo(new Book().Root));
    }

    [Fact]
    public void Type_change_rules()
    {
        var f = new Fx();
        f.Cash.SetType(Bank);
        Assert.Equal(Bank, f.Cash.Type);
        Fx.Throws(ErrorCode.IncompatibleAccountType, () => f.Cash.SetType(Stock));       // different group
        Fx.Throws(ErrorCode.IncompatibleAccountType, () => f.Cash.SetType(Income));      // same group, wrong parent
        Fx.Throws(ErrorCode.IncompatibleAccountType, () => f.Assets.SetType(Equity));    // children incompatible
        var top = f.Book.CreateAccount("Misc", Asset);
        top.SetType(Income);
        Assert.Equal(Income, top.Type);
    }

    [Fact]
    public void Commodity_and_scu_cannot_change_once_posted()
    {
        var f = new Fx();
        f.Cash.Commodity = f.Eur;
        Assert.Same(f.Eur, f.Cash.Commodity);
        f.Cash.SetNonStandardScu(1000);
        Assert.Equal(1000, f.Cash.Scu);
        Assert.True(f.Cash.HasNonStandardScu);
        f.Cash.SetNonStandardScu(null);
        f.Cash.Commodity = f.Usd;
        f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Cash, 10);
        Fx.Throws(ErrorCode.InvalidState, () => f.Cash.Commodity = f.Eur);
        Fx.Throws(ErrorCode.InvalidState, () => f.Cash.SetNonStandardScu(10));
    }

    [Fact]
    public void Currency_quote_flag_follows_usage()
    {
        var f = new Fx();
        var chf = f.Book.Commodities.Currency("CHF");
        Assert.False(chf.QuoteFlag);
        var acct = f.Book.CreateAccount("Swiss", Bank, chf, f.Assets);
        Assert.True(chf.QuoteFlag);
        Assert.Equal(1, chf.UsageCount);
        f.Book.DeleteAccount(acct);
        Assert.False(chf.QuoteFlag);
        Assert.Equal(0, chf.UsageCount);
    }

    [Fact]
    public void Account_ordering_code_then_type_then_name()
    {
        var f = new Fx();
        var b = f.Book.CreateAccount("Zeta", Bank, parent: f.Assets);
        var a = f.Book.CreateAccount("Alpha", Asset, parent: f.Assets);
        var s = f.Book.CreateAccount("Shares", Stock, f.Book.Commodities.Add("NYSE", "ACME", "Acme"), f.Assets);
        var b2 = f.Book.CreateAccount("Beta", Bank, parent: f.Assets);
        // no code sorts first (ordinal ""), then by type order Bank < Stock < Asset, then name; coded accounts follow
        Assert.Equal(new[] { b2, b, s, a, f.Bank, f.Cash }, f.Assets.SortedChildren());
    }

    [Fact]
    public void Account_changes_are_attributed_and_raise_events()
    {
        var f = new Fx();
        var events = new List<(ChangeKind, string, string)>();
        f.Book.AccountChanged += (_, e) => events.Add((e.Kind, e.Account.Name, e.User));
        Assert.Equal("alice", f.Bank.EnteredBy);
        Assert.Equal(f.Clock.Now, f.Bank.EnteredAt);
        f.Clock.Advance(TimeSpan.FromHours(1));
        f.Book.CurrentUser = "bob";
        f.Bank.Description = "Main account";
        Assert.Equal("alice", f.Bank.EnteredBy);
        Assert.Equal("bob", f.Bank.ModifiedBy);
        Assert.Equal(f.Clock.Now, f.Bank.ModifiedAt);
        var n = f.Book.CreateAccount("New", Asset);
        f.Book.DeleteAccount(n);
        Assert.Equal(new[] { (ChangeKind.Modified, "Bank", "bob"), (ChangeKind.Added, "New", "bob"), (ChangeKind.Removed, "New", "bob") }, events);
        Assert.True(n.IsDeleted);
    }

    [Fact]
    public void Merge_duplicate_children_moves_splits_and_children()
    {
        var f = new Fx();
        var dup = f.Book.CreateAccount("Bank", AccountType.Bank, parent: f.Assets, code: "1010");
        var sub = f.Book.CreateAccount("Savings", AccountType.Bank, parent: dup);
        var other = f.Book.CreateAccount("Bank", AccountType.Bank, parent: f.Assets, code: "9999"); // differs by code: kept
        f.Book.Transfer(Fx.D(6, 1), "to dup", f.Cash, dup, 25);
        f.Book.Transfer(Fx.D(6, 2), "to bank", f.Cash, f.Bank, 5);
        int removed = f.Assets.MergeDuplicateChildren();
        Assert.Equal(1, removed);
        Assert.True(dup.IsDeleted);
        Assert.False(other.IsDeleted);
        Assert.Same(f.Bank, sub.Parent);
        Assert.Equal(Fx.R(30), f.Bank.Balance);
        Assert.True(f.Book.Transactions.All(t => t.IsBalanced));
    }

    [Fact]
    public void Move_all_splits_to_another_account()
    {
        var f = new Fx();
        var t = f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Food, 40);
        f.Food.MoveAllSplitsTo(f.Cash);
        Assert.False(f.Food.HasSplits);
        Assert.Equal(Fx.R(40), f.Cash.Balance);
        Assert.Same(f.Cash, t.Splits.Single(s => s.Value.IsPositive).Account);
    }

    [Fact]
    public void Delete_account_default_removes_subtree_and_whole_transactions()
    {
        var f = new Fx();
        f.Book.Transfer(Fx.D(6, 1), "groceries", f.Bank, f.Food, 40);
        f.Book.Transfer(Fx.D(6, 2), "salary", f.Salary, f.Bank, 1000);
        f.Book.DeleteAccount(f.Expenses);
        Assert.True(f.Expenses.IsDeleted && f.Food.IsDeleted);
        Assert.Null(f.Book.FindAccount(f.Food.Id));
        Assert.Single(f.Book.Transactions);
        Assert.Equal(Fx.R(1000), f.Bank.Balance);
        Assert.Contains(f.Book.Journal.Entries, e => e.Kind == JournalKind.Event && e.Category == "account.deleted" && e.User == "alice");
        Assert.Contains(f.Book.Journal.Entries, e => e.Kind == JournalKind.Delete);
    }

    [Fact]
    public void Delete_account_splits_only_leaves_imbalance()
    {
        var f = new Fx();
        f.Book.Transfer(Fx.D(6, 1), "groceries", f.Bank, f.Food, 40);
        f.Book.DeleteAccount(f.Food, new AccountDeletion { DeleteWholeTransactions = false });
        var imbalance = f.Book.FindAccountByFullName("Imbalance-USD");
        Assert.NotNull(imbalance);
        Assert.Equal(Fx.R(40), imbalance!.Balance);
        Assert.Equal(Fx.R(-40), f.Bank.Balance);
        Assert.True(f.Book.Transactions.Single().IsBalanced);
    }

    [Fact]
    public void Delete_account_with_rehoming()
    {
        var f = new Fx();
        var fruit = f.Book.CreateAccount("Fruit", Expense, parent: f.Food);
        f.Book.Transfer(Fx.D(6, 1), "groceries", f.Bank, f.Food, 40);
        f.Book.Transfer(Fx.D(6, 2), "apples", f.Bank, fruit, 5);
        f.Book.DeleteAccount(f.Food, new AccountDeletion { MoveSplitsTo = f.Expenses, MoveChildrenTo = f.Expenses });
        Assert.True(f.Food.IsDeleted);
        Assert.False(fruit.IsDeleted);
        Assert.Same(f.Expenses, fruit.Parent);
        Assert.Equal(Fx.R(40), f.Expenses.Balance);
        Assert.Equal(Fx.R(5), fruit.Balance);
        Assert.Equal(2, f.Book.Transactions.Count);
        Fx.Throws(ErrorCode.InvalidArgument, () => f.Book.DeleteAccount(f.Expenses, new AccountDeletion { MoveSplitsTo = fruit }));

        // sub-tree deleted, descendants' splits re-homed
        f.Book.DeleteAccount(f.Expenses, new AccountDeletion { MoveSplitsTo = f.Cash, MoveChildSplitsTo = f.Cash });
        Assert.True(fruit.IsDeleted);
        Assert.Equal(Fx.R(45), f.Cash.Balance);
    }

    [Fact]
    public void Delete_account_can_be_vetoed_and_respects_read_only()
    {
        var f = new Fx();
        var t = f.Book.Transfer(Fx.D(6, 1), "groceries", f.Bank, f.Food, 40);
        EventHandler<AccountDeletingEventArgs> veto = (_, e) => { if (e.Account == f.Food) e.Veto("Referenced by invoice 42"); };
        f.Book.AccountDeleting += veto;
        var ex = Fx.Throws(ErrorCode.Vetoed, () => f.Book.DeleteAccount(f.Expenses));
        Assert.Contains("invoice 42", ex.Message);
        Assert.False(f.Food.IsDeleted);
        f.Book.AccountDeleting -= veto;

        t.SetReadOnly("posted");
        Fx.Throws(ErrorCode.ReadOnly, () => f.Book.DeleteAccount(f.Food));
        Assert.False(f.Food.IsDeleted);
        f.Book.DeleteAccount(f.Food, new AccountDeletion { OverrideReadOnly = true });
        Assert.True(f.Food.IsDeleted);
        Assert.Empty(f.Book.Transactions);
        Assert.Contains(f.Book.Journal.Entries, e => e.Kind == JournalKind.Delete && e.OverrodeReadOnly);
        Fx.Throws(ErrorCode.InvalidState, () => f.Book.DeleteAccount(f.Book.Root));
    }
}

public class CommodityTests
{
    [Fact]
    public void Table_is_preloaded_with_iso_currencies_and_template()
    {
        var table = new Book().Commodities;
        Assert.True(table.GetCommodities("CURRENCY").Count > 150);
        var usd = table.Currency("USD");
        Assert.Equal(100, usd.Fraction);
        Assert.Equal("840", usd.Cusip);
        Assert.Equal("$", usd.Symbol);
        Assert.True(usd.IsCurrency && usd.IsIso);
        Assert.Equal("currency", usd.QuoteSource);
        Assert.Equal(1, table.Currency("JPY").Fraction);
        Assert.Equal(1000, table.Currency("KWD").Fraction);
        Assert.Equal("CURRENCY::EUR", table.Currency("EUR").UniqueName);
        Assert.Equal("EUR (Euro)", table.Currency("EUR").PrintName);
        Assert.NotNull(table.Lookup("template", "template"));
        Fx.Throws(ErrorCode.NotFound, () => table.Currency("ZZZ"));
    }

    [Fact]
    public void Namespace_alias_renamed_codes_and_template_guard()
    {
        var table = new Book().Commodities;
        Assert.Same(table.Currency("USD"), table.Lookup("ISO4217", "USD"));
        Assert.Same(table.Currency("RUB"), table.Lookup("CURRENCY", "RUR"));
        Assert.Same(table.Currency("ILS"), table.LookupUnique("CURRENCY::NIS"));
        var bogus = table.Insert(new Commodity("template", "foo"));
        Assert.Equal("User", bogus.Namespace);
        Assert.Null(table.LookupUnique("nonsense"));
    }

    [Fact]
    public void Insert_overwrites_existing_and_remove_checks_identity()
    {
        var table = new Book().Commodities;
        var acme = table.Add("NYSE", "ACME", "Acme Corp", 1000);
        Assert.False(acme.IsCurrency);
        var again = table.Insert(new Commodity("NYSE", "ACME", "Acme Corporation", 10000));
        Assert.Same(acme, again);
        Assert.Equal("Acme Corporation", acme.FullName);
        Assert.Equal(10000, acme.Fraction);
        Assert.True(acme.Equiv(new Commodity("NYSE", "ACME")));
        Assert.Contains(acme, table.NonCurrency);
        Assert.False(table.Remove(new Commodity("NYSE", "ACME")));
        Assert.True(table.Remove(acme));
        Assert.Null(table.Lookup("NYSE", "ACME"));
        Fx.Throws(ErrorCode.InvalidArgument, () => new Commodity("NYSE", "X", "x", 0));
        Fx.Throws(ErrorCode.InvalidArgument, () => new Commodity("NYSE", "X", "x", 2_000_000_000));
    }

    [Fact]
    public void User_quote_flag_controls_auto_quote()
    {
        var table = new Book().Commodities;
        var gbp = table.Currency("GBP");
        table.UserSetQuoteFlag(gbp, true);       // unused + on => user override
        Assert.False(gbp.AutoQuoteControl);
        table.IncrementUsage(gbp);
        table.DecrementUsage(gbp);
        Assert.True(gbp.QuoteFlag);              // not auto-cleared
        table.UserSetQuoteFlag(gbp, false);      // unused + off => default => auto again
        Assert.True(gbp.AutoQuoteControl);
        table.DecrementUsage(gbp);               // at zero: ignored
        Assert.Equal(0, gbp.UsageCount);
        var acme = table.Add("NYSE", "ACME");
        acme.QuoteFlag = true; acme.QuoteSource = "alphavantage";
        Assert.Contains(acme, table.GetQuotable());
    }
}
