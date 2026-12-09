using AccountingSoftware.Core;

namespace AccountingSoftware.Investments;

/// <summary>How splits are matched to lots automatically.</summary>
public enum LotPolicyKind
{
    /// <summary>First in, first out: a closing split goes to the open lot that was opened earliest.</summary>
    Fifo,
    /// <summary>Last in, first out: a closing split goes to the open lot that was opened latest.</summary>
    Lifo,
    /// <summary>No automatic matching: the user assigns splits to lots (specific identification).</summary>
    Manual,
}

/// <summary>
/// A lot matching policy. The built-in policies are <see cref="FifoLotPolicy"/>, <see cref="LifoLotPolicy"/> and
/// <see cref="ManualLotPolicy"/>; resolve them with <see cref="LotPolicies.Resolve"/>.
/// </summary>
public interface ILotPolicy
{
    /// <summary>The policy kind.</summary>
    LotPolicyKind Kind { get; }
    /// <summary>Stable name stored in slots ("fifo", "lifo", "manual").</summary>
    string Name { get; }
    /// <summary>Text for pickers ("First In, First Out").</summary>
    string DisplayName { get; }
    /// <summary>False when the policy never assigns splits on its own.</summary>
    bool AssignsAutomatically { get; }
    /// <summary>The open lot an unassigned split should go to; null when a new lot has to be opened.</summary>
    Lot? GetLot(LotService lots, Split split);
    /// <summary>The next unassigned split that should be put into an open lot; null when none qualifies.</summary>
    Split? GetSplit(LotService lots, Lot lot);
}

/// <summary>First in, first out.</summary>
public sealed class FifoLotPolicy : ILotPolicy
{
    /// <inheritdoc/>
    public LotPolicyKind Kind => LotPolicyKind.Fifo;
    /// <inheritdoc/>
    public string Name => "fifo";
    /// <inheritdoc/>
    public string DisplayName => "First In, First Out";
    /// <inheritdoc/>
    public bool AssignsAutomatically => true;
    /// <inheritdoc/>
    public Lot? GetLot(LotService lots, Split split) => lots.FindOpenLotFor(split, latest: false);
    /// <inheritdoc/>
    public Split? GetSplit(LotService lots, Lot lot) => lots.FindEarliestFreeSplitFor(lot);
}

/// <summary>Last in, first out.</summary>
public sealed class LifoLotPolicy : ILotPolicy
{
    /// <inheritdoc/>
    public LotPolicyKind Kind => LotPolicyKind.Lifo;
    /// <inheritdoc/>
    public string Name => "lifo";
    /// <inheritdoc/>
    public string DisplayName => "Last In, First Out";
    /// <inheritdoc/>
    public bool AssignsAutomatically => true;
    /// <inheritdoc/>
    public Lot? GetLot(LotService lots, Split split) => lots.FindOpenLotFor(split, latest: true);
    /// <inheritdoc/>
    public Split? GetSplit(LotService lots, Lot lot) => lots.FindEarliestFreeSplitFor(lot);
}

/// <summary>Manual assignment: nothing is matched automatically.</summary>
public sealed class ManualLotPolicy : ILotPolicy
{
    /// <inheritdoc/>
    public LotPolicyKind Kind => LotPolicyKind.Manual;
    /// <inheritdoc/>
    public string Name => "manual";
    /// <inheritdoc/>
    public string DisplayName => "Manual";
    /// <inheritdoc/>
    public bool AssignsAutomatically => false;
    /// <inheritdoc/>
    public Lot? GetLot(LotService lots, Split split) => null;
    /// <inheritdoc/>
    public Split? GetSplit(LotService lots, Lot lot) => null;
}

/// <summary>Reads and writes the lot policy of an account (inherited from ancestors, then from the book; default FIFO).</summary>
public static class LotPolicies
{
    private static readonly ILotPolicy Fifo = new FifoLotPolicy(), Lifo = new LifoLotPolicy(), Manual = new ManualLotPolicy();

    /// <summary>All built-in policies, for pickers.</summary>
    public static IReadOnlyList<ILotPolicy> All { get; } = new[] { Fifo, Lifo, Manual };

    /// <summary>The policy object for a kind.</summary>
    public static ILotPolicy Resolve(LotPolicyKind kind) => kind switch
    {
        LotPolicyKind.Lifo => Lifo,
        LotPolicyKind.Manual => Manual,
        _ => Fifo,
    };

    private static LotPolicyKind? Parse(string? name) => name switch
    {
        "fifo" => LotPolicyKind.Fifo,
        "lifo" => LotPolicyKind.Lifo,
        "manual" => LotPolicyKind.Manual,
        _ => null,
    };

    /// <summary>The policy set on this very account; null when it inherits.</summary>
    public static LotPolicyKind? GetOwn(Account account) => Parse(account.Slots.GetString(InvestmentSlots.LotPolicy));

    /// <summary>The effective policy: the account's own, else the nearest ancestor's, else the book default, else FIFO.</summary>
    public static LotPolicyKind Get(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        for (Account? a = account; a is not null; a = a.Parent)
            if (GetOwn(a) is { } k) return k;
        return GetBookDefault(account.Book);
    }

    /// <summary>Sets (or with null clears) the policy of an account. Existing lot assignments are not changed.</summary>
    public static void Set(Account account, LotPolicyKind? kind)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (kind is null) account.Slots.Remove(InvestmentSlots.LotPolicy);
        else account.Slots.Set(InvestmentSlots.LotPolicy, Resolve(kind.Value).Name);
    }

    /// <summary>The book-wide default policy (FIFO unless set).</summary>
    public static LotPolicyKind GetBookDefault(Book book) => Parse(book.Slots.GetString(InvestmentSlots.LotPolicy)) ?? LotPolicyKind.Fifo;

    /// <summary>Sets the book-wide default policy.</summary>
    public static void SetBookDefault(Book book, LotPolicyKind kind) => book.Slots.Set(InvestmentSlots.LotPolicy, Resolve(kind).Name);
}
