using AccountingSoftware.Core;

namespace AccountingSoftware.Audit;

/// <summary>One account's figure in a <see cref="FinancialSnapshot"/>.</summary>
/// <param name="AccountId">The account.</param>
/// <param name="FullName">Its full name.</param>
/// <param name="Type">Its type.</param>
/// <param name="Area">The audit area it belongs to.</param>
/// <param name="Amount">Balance in natural sign: assets and expenses positive when debit, liabilities, equity and income positive when credit.</param>
/// <param name="Raw">The same amount in raw sign (positive = debit).</param>
public sealed record AccountFigure(Guid AccountId, string FullName, AccountType Type, AccountArea Area, Rational Amount, Rational Raw);

/// <summary>
/// Financial figures of a period computed directly from kernel balances, in the book's default currency:
/// balance-sheet accounts as of the period end, income and expense accounts as the movement of the period
/// without closing entries.
/// </summary>
public sealed class FinancialSnapshot
{
    internal FinancialSnapshot(DateOnly from, DateOnly to, string currency, IReadOnlyList<AccountFigure> lines, Rational incomeTax)
    {
        From = from; To = to; Currency = currency; Lines = lines;
        TotalAssets = Sum(l => IsAsset(l.Type));
        TotalLiabilities = Sum(l => l.Type is AccountType.Credit or AccountType.Liability or AccountType.Payable);
        TotalRevenue = Sum(l => l.Type == AccountType.Income);
        TotalExpenses = Sum(l => l.Type == AccountType.Expense);
        IncomeTaxExpense = incomeTax;
    }

    /// <summary>First day of the period.</summary>
    public DateOnly From { get; }
    /// <summary>Last day of the period.</summary>
    public DateOnly To { get; }
    /// <summary>Mnemonic of the currency the figures are in.</summary>
    public string Currency { get; }
    /// <summary>All accounts with a non-zero figure.</summary>
    public IReadOnlyList<AccountFigure> Lines { get; }
    /// <summary>Bank, cash, asset, stock, mutual and receivable accounts.</summary>
    public Rational TotalAssets { get; }
    /// <summary>Credit, liability and payable accounts.</summary>
    public Rational TotalLiabilities { get; }
    /// <summary>Income accounts, period movement.</summary>
    public Rational TotalRevenue { get; }
    /// <summary>Expense accounts, period movement.</summary>
    public Rational TotalExpenses { get; }
    /// <summary>The part of the expenses that is income tax (accounts named in the settings).</summary>
    public Rational IncomeTaxExpense { get; }
    /// <summary>Net assets: total assets less total liabilities.</summary>
    public Rational Equity => TotalAssets - TotalLiabilities;
    /// <summary>Revenue less expenses.</summary>
    public Rational NetIncome => TotalRevenue - TotalExpenses;
    /// <summary>Net income before income tax.</summary>
    public Rational PreTaxIncome => NetIncome + IncomeTaxExpense;

    /// <summary>Sum of the natural-sign amounts of an area.</summary>
    public Rational AreaTotal(AccountArea area) => Sum(l => l.Area == area);
    /// <summary>Sum of the absolute amounts of an area (its size for scoping and sampling).</summary>
    public Rational AreaSize(AccountArea area) => Lines.Where(l => l.Area == area).Aggregate(Rational.Zero, (a, l) => a + l.Amount.Abs());
    /// <summary>The figure of one account, zero when absent.</summary>
    public Rational Of(Guid accountId) => Lines.FirstOrDefault(l => l.AccountId == accountId)?.Amount ?? Rational.Zero;
    /// <summary>The value of a materiality benchmark.</summary>
    public Rational Benchmark(MaterialityBenchmark benchmark) => benchmark switch
    {
        MaterialityBenchmark.TotalRevenue => TotalRevenue,
        MaterialityBenchmark.TotalAssets => TotalAssets,
        MaterialityBenchmark.PreTaxIncome => PreTaxIncome,
        MaterialityBenchmark.TotalExpenses => TotalExpenses,
        _ => Equity,
    };

    private Rational Sum(Func<AccountFigure, bool> which) => Lines.Where(which).Aggregate(Rational.Zero, (a, l) => a + l.Amount);

    internal static bool IsAsset(AccountType t) =>
        t is AccountType.Bank or AccountType.Cash or AccountType.Asset or AccountType.Stock or AccountType.Mutual or AccountType.Receivable;
}

/// <summary>Computes financial figures and maps accounts to audit areas.</summary>
public static class FinancialData
{
    private static readonly string[] InventoryWords = { "inventory", "inventories", "stock in trade", "merchandise", "raw material", "finished goods" };
    private static readonly string[] FixedAssetWords = { "equipment", "fixed", "vehicle", "building", "furniture", "depreciation", "property", "plant", "machinery", "computer", "land" };

    /// <summary>The default area of an account from its type (and, for plain asset accounts, its name).</summary>
    public static AccountArea DefaultArea(Account account)
    {
        switch (account.Type)
        {
            case AccountType.Bank: case AccountType.Cash: return AccountArea.CashAndBank;
            case AccountType.Receivable: return AccountArea.Receivables;
            case AccountType.Stock: case AccountType.Mutual: return AccountArea.Investments;
            case AccountType.Payable: return AccountArea.Payables;
            case AccountType.Credit: case AccountType.Liability: return AccountArea.OtherLiabilities;
            case AccountType.Equity: return AccountArea.Equity;
            case AccountType.Income: return AccountArea.Revenue;
            case AccountType.Expense: return AccountArea.Expenses;
            case AccountType.Asset:
                string name = account.FullName.ToLowerInvariant();
                if (InventoryWords.Any(name.Contains)) return AccountArea.Inventory;
                if (FixedAssetWords.Any(name.Contains)) return AccountArea.FixedAssets;
                return AccountArea.OtherAssets;
            default: return AccountArea.None;
        }
    }

    /// <summary>The area of an account in an engagement: the nearest assignment on the account or an ancestor, else the default.</summary>
    public static AccountArea AreaOf(AuditEngagement engagement, Account account)
    {
        if (engagement.AreaAssignments.Count > 0)
            for (Account? a = account; a is not null && !a.IsRoot; a = a.Parent)
                if (engagement.AreaAssignments.FirstOrDefault(x => x.AccountId == a.Id) is { } hit) return hit.Area;
        return DefaultArea(account);
    }

    /// <summary>True for accounts that carry a balance forward (not income or expense).</summary>
    public static bool IsBalanceSheet(AccountType type) => type is not (AccountType.Income or AccountType.Expense);

    /// <summary>The natural-sign factor of an account type: +1 debit-normal, -1 credit-normal.</summary>
    public static int NaturalSign(AccountType type) => FinancialSnapshot.IsAsset(type) || type == AccountType.Expense ? 1 : -1;

    /// <summary>Computes the figures of a period from kernel balances.</summary>
    public static FinancialSnapshot Compute(Book book, AuditEngagement engagement, DateOnly from, DateOnly to)
    {
        var currency = book.DefaultCurrency;
        var lines = new List<AccountFigure>();
        var tax = Rational.Zero;
        foreach (var account in book.Accounts)
        {
            if (account.Type is AccountType.Root or AccountType.Trading or AccountType.None || !account.HasSplits) continue;
            var query = IsBalanceSheet(account.Type)
                ? new BalanceQuery { AsOf = to, ReportCurrency = currency }
                : new BalanceQuery { Kind = BalanceKind.NoClosing, From = from, AsOf = to, ReportCurrency = currency };
            var raw = account.GetBalance(query);
            if (raw.IsZero) continue;
            var amount = NaturalSign(account.Type) > 0 ? raw : -raw;
            lines.Add(new AccountFigure(account.Id, account.FullName, account.Type, AreaOf(engagement, account), amount, raw));
            if (account.Type == AccountType.Expense && engagement.Settings.IncomeTaxAccountIds.Contains(account.Id)) tax += amount;
        }
        return new FinancialSnapshot(from, to, currency.Mnemonic, lines, tax);
    }

    /// <summary>The figures of the engagement period.</summary>
    public static FinancialSnapshot Current(Book book, AuditEngagement e) => Compute(book, e, e.PeriodStart, e.PeriodEnd);
    /// <summary>The figures of the comparative period.</summary>
    public static FinancialSnapshot Prior(Book book, AuditEngagement e) => Compute(book, e, e.PriorPeriodStart, e.PriorPeriodEnd);
}
