using System.Globalization;
using AccountingSoftware.Core;

namespace AccountingSoftware.Reports;

/// <summary>Relative report dates, resolved when the report runs so saved configurations roll forward.</summary>
public enum RelativeDate
{
#pragma warning disable CS1591 // names are self-explanatory
    Today,
    OneWeekAgo, OneWeekAhead, OneMonthAgo, OneMonthAhead, ThreeMonthsAgo, ThreeMonthsAhead,
    SixMonthsAgo, SixMonthsAhead, OneYearAgo, OneYearAhead,
    StartThisMonth, EndThisMonth, StartPreviousMonth, EndPreviousMonth, StartNextMonth, EndNextMonth,
    StartThisQuarter, EndThisQuarter, StartPreviousQuarter, EndPreviousQuarter, StartNextQuarter, EndNextQuarter,
    StartThisYear, EndThisYear, StartPreviousYear, EndPreviousYear, StartNextYear, EndNextYear,
    StartAccountingPeriod, EndAccountingPeriod,
#pragma warning restore CS1591
}

/// <summary>A report date option value: an absolute day or a relative period.</summary>
public readonly record struct ReportDate
{
    /// <summary>The fixed day, when absolute.</summary>
    public DateOnly? Absolute { get; init; }
    /// <summary>The relative period, when relative.</summary>
    public RelativeDate? Relative { get; init; }

    /// <summary>An absolute date.</summary>
    public static implicit operator ReportDate(DateOnly date) => new() { Absolute = date };
    /// <summary>A relative date.</summary>
    public static implicit operator ReportDate(RelativeDate relative) => new() { Relative = relative };

    /// <summary>The calendar day this value means today (<paramref name="today"/>), with the accounting period starting on the given month and day.</summary>
    public DateOnly Resolve(DateOnly today, int periodStartMonth = 1, int periodStartDay = 1) =>
        Absolute ?? ResolveRelative(Relative ?? RelativeDate.Today, today, periodStartMonth, periodStartDay);

    /// <summary>Resolves a relative period.</summary>
    public static DateOnly ResolveRelative(RelativeDate r, DateOnly today, int periodStartMonth = 1, int periodStartDay = 1)
    {
        static DateOnly First(DateOnly d) => new(d.Year, d.Month, 1);
        static DateOnly Last(DateOnly d) => new(d.Year, d.Month, DateTime.DaysInMonth(d.Year, d.Month));
        static DateOnly OnDay(int y, int m, int day) => new(y, m, Math.Min(day, DateTime.DaysInMonth(y, m)));
        DateOnly Quarter(int shift)
        {
            int delta = (12 + today.Month - periodStartMonth) % 3;
            var m = First(today).AddMonths(-delta);
            var q = OnDay(m.Year, m.Month, periodStartDay);
            if (q > today) { m = m.AddMonths(-3); q = OnDay(m.Year, m.Month, periodStartDay); }
            m = First(q).AddMonths(3 * shift);
            return OnDay(m.Year, m.Month, periodStartDay);
        }
        DateOnly QuarterEnd(int shift) { var n = Quarter(shift + 1); return n.AddDays(-1); }
        DateOnly Period()
        {
            var p = OnDay(today.Year, periodStartMonth, periodStartDay);
            return p > today ? OnDay(today.Year - 1, periodStartMonth, periodStartDay) : p;
        }
        return r switch
        {
            RelativeDate.Today => today,
            RelativeDate.OneWeekAgo => today.AddDays(-7),
            RelativeDate.OneWeekAhead => today.AddDays(7),
            RelativeDate.OneMonthAgo => today.AddMonths(-1),
            RelativeDate.OneMonthAhead => today.AddMonths(1),
            RelativeDate.ThreeMonthsAgo => today.AddMonths(-3),
            RelativeDate.ThreeMonthsAhead => today.AddMonths(3),
            RelativeDate.SixMonthsAgo => today.AddMonths(-6),
            RelativeDate.SixMonthsAhead => today.AddMonths(6),
            RelativeDate.OneYearAgo => today.AddYears(-1),
            RelativeDate.OneYearAhead => today.AddYears(1),
            RelativeDate.StartThisMonth => First(today),
            RelativeDate.EndThisMonth => Last(today),
            RelativeDate.StartPreviousMonth => First(today).AddMonths(-1),
            RelativeDate.EndPreviousMonth => First(today).AddDays(-1),
            RelativeDate.StartNextMonth => First(today).AddMonths(1),
            RelativeDate.EndNextMonth => Last(First(today).AddMonths(1)),
            RelativeDate.StartThisQuarter => Quarter(0),
            RelativeDate.EndThisQuarter => QuarterEnd(0),
            RelativeDate.StartPreviousQuarter => Quarter(-1),
            RelativeDate.EndPreviousQuarter => QuarterEnd(-1),
            RelativeDate.StartNextQuarter => Quarter(1),
            RelativeDate.EndNextQuarter => QuarterEnd(1),
            RelativeDate.StartThisYear => new DateOnly(today.Year, 1, 1),
            RelativeDate.EndThisYear => new DateOnly(today.Year, 12, 31),
            RelativeDate.StartPreviousYear => new DateOnly(today.Year - 1, 1, 1),
            RelativeDate.EndPreviousYear => new DateOnly(today.Year - 1, 12, 31),
            RelativeDate.StartNextYear => new DateOnly(today.Year + 1, 1, 1),
            RelativeDate.EndNextYear => new DateOnly(today.Year + 1, 12, 31),
            RelativeDate.StartAccountingPeriod => Period(),
            RelativeDate.EndAccountingPeriod => Period().AddYears(1).AddDays(-1),
            _ => today,
        };
    }

    /// <inheritdoc />
    public override string ToString() => Absolute is { } d ? "abs:" + d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "rel:" + (Relative ?? RelativeDate.Today);

    /// <summary>Parses the text produced by <see cref="ToString"/> (a bare ISO date is accepted too).</summary>
    public static ReportDate Parse(string text)
    {
        if (text.StartsWith("rel:", StringComparison.Ordinal)) return Enum.Parse<RelativeDate>(text[4..]);
        if (text.StartsWith("abs:", StringComparison.Ordinal)) text = text[4..];
        return DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}

/// <summary>Type of a report option; decides the editor a UI shows and the CLR type of the value.</summary>
public enum OptionKind
{
    /// <summary><see cref="string"/>.</summary>
    Text,
    /// <summary><see cref="bool"/>.</summary>
    Flag,
    /// <summary><see cref="int"/> (see <see cref="OptionDefinition.Min"/> / <see cref="OptionDefinition.Max"/>).</summary>
    Integer,
    /// <summary><see cref="Rational"/>.</summary>
    Number,
    /// <summary><see cref="ReportDate"/>.</summary>
    Date,
    /// <summary>A value of the enum <see cref="OptionDefinition.EnumType"/>.</summary>
    Choice,
    /// <summary>Nullable account id (<see cref="Guid"/>).</summary>
    Account,
    /// <summary>List of account ids; null means "the report's default selection".</summary>
    Accounts,
    /// <summary>Commodity unique name (<c>CURRENCY::USD</c>); null means the book's default currency.</summary>
    Commodity,
    /// <summary>Nullable id of a module entity (budget, owner, invoice); <see cref="OptionDefinition.EntityKind"/> says which.</summary>
    Entity,
}

/// <summary>Describes one option of a report: identity, page, type and default.</summary>
public sealed record OptionDefinition(string Key, string Label, string Page, OptionKind Kind, object? Default)
{
    /// <summary>Enum type of a <see cref="OptionKind.Choice"/> option.</summary>
    public Type? EnumType { get; init; }
    /// <summary>Discriminator of the entity an <see cref="OptionKind.Entity"/> option refers to (e.g. <c>sched.budget</c>, <c>business.owner</c>).</summary>
    public string? EntityKind { get; init; }
    /// <summary>Tooltip.</summary>
    public string? Help { get; init; }
    /// <summary>Smallest integer allowed.</summary>
    public int? Min { get; init; }
    /// <summary>Largest integer allowed.</summary>
    public int? Max { get; init; }
    /// <summary>Account types a UI should offer for account options (null = all).</summary>
    public IReadOnlyList<AccountType>? AccountTypes { get; init; }
}

/// <summary>Fluent builder for a report's option list.</summary>
public sealed class OptionSetBuilder
{
    private readonly List<OptionDefinition> _list = new();

    /// <summary>The definitions built so far.</summary>
    public IReadOnlyList<OptionDefinition> Definitions => _list;

    /// <summary>Adds (or replaces, by key) a definition.</summary>
    public OptionSetBuilder Add(OptionDefinition d)
    {
        int i = _list.FindIndex(x => x.Key == d.Key);
        if (i >= 0) _list[i] = d; else _list.Add(d);
        return this;
    }

    /// <summary>Removes a definition.</summary>
    public OptionSetBuilder Remove(string key) { _list.RemoveAll(x => x.Key == key); return this; }

#pragma warning disable CS1591 // one-line factory helpers named after OptionKind
    public OptionSetBuilder Text(string key, string label, string page, string value = "") => Add(new(key, label, page, OptionKind.Text, value));
    public OptionSetBuilder Flag(string key, string label, string page, bool value) => Add(new(key, label, page, OptionKind.Flag, value));
    public OptionSetBuilder Integer(string key, string label, string page, int value, int? min = null, int? max = null) => Add(new(key, label, page, OptionKind.Integer, value) { Min = min, Max = max });
    public OptionSetBuilder Number(string key, string label, string page, Rational value) => Add(new(key, label, page, OptionKind.Number, value));
    public OptionSetBuilder Date(string key, string label, string page, ReportDate value) => Add(new(key, label, page, OptionKind.Date, value));
    public OptionSetBuilder Choice<TEnum>(string key, string label, string page, TEnum value) where TEnum : struct, Enum => Add(new(key, label, page, OptionKind.Choice, value) { EnumType = typeof(TEnum) });
    public OptionSetBuilder Account(string key, string label, string page, params AccountType[] types) => Add(new(key, label, page, OptionKind.Account, null) { AccountTypes = types.Length == 0 ? null : types });
    public OptionSetBuilder Accounts(string key, string label, string page, bool emptyByDefault = false, params AccountType[] types) => Add(new(key, label, page, OptionKind.Accounts, emptyByDefault ? Array.Empty<Guid>() : null) { AccountTypes = types.Length == 0 ? null : types });
    public OptionSetBuilder Commodity(string key, string label, string page) => Add(new(key, label, page, OptionKind.Commodity, null));
    public OptionSetBuilder Entity(string key, string label, string page, string entityKind) => Add(new(key, label, page, OptionKind.Entity, null) { EntityKind = entityKind });
#pragma warning restore CS1591
}

/// <summary>The option values of one report run. Unset options return their default.</summary>
public sealed class ReportOptions
{
    private readonly Dictionary<string, OptionDefinition> _defs;
    private readonly Dictionary<string, object?> _values = new();

    /// <summary>Creates a value set over the given definitions, all at their defaults.</summary>
    public ReportOptions(IEnumerable<OptionDefinition> definitions)
    {
        Definitions = definitions.ToList();
        _defs = Definitions.ToDictionary(d => d.Key);
    }

    /// <summary>The option definitions, in display order.</summary>
    public IReadOnlyList<OptionDefinition> Definitions { get; }

    /// <summary>True when the report has this option.</summary>
    public bool Has(string key) => _defs.ContainsKey(key);

    /// <summary>True when the option was changed from its default.</summary>
    public bool IsSet(string key) => _values.ContainsKey(key);

    private OptionDefinition Def(string key) => _defs.TryGetValue(key, out var d) ? d
        : throw new AccountingException(ErrorCode.InvalidArgument, $"Unknown report option '{key}'.");

    /// <summary>The raw value of an option (its default when unset).</summary>
    public object? this[string key]
    {
        get => _values.TryGetValue(key, out var v) ? v : Def(key).Default;
        set => Set(key, value);
    }

    /// <summary>
    /// Sets an option. The value is coerced to the option's type: accounts may be given as <see cref="Account"/>
    /// objects or ids, dates as <see cref="DateOnly"/>, <see cref="RelativeDate"/> or <see cref="ReportDate"/>,
    /// commodities as <see cref="Core.Commodity"/> or unique name, entities as <see cref="IEntity"/> or id.
    /// </summary>
    public ReportOptions Set(string key, object? value)
    {
        var d = Def(key);
        _values[key] = Coerce(d, value);
        return this;
    }

    /// <summary>Restores an option to its default.</summary>
    public void Reset(string key) => _values.Remove(key);

    private static object? Coerce(OptionDefinition d, object? v)
    {
        AccountingException Bad() => new(ErrorCode.InvalidArgument, $"Value of type {v?.GetType().Name ?? "null"} is not valid for option '{d.Key}' ({d.Kind}).");
        switch (d.Kind)
        {
            case OptionKind.Text: return v as string ?? (v is null ? "" : throw Bad());
            case OptionKind.Flag: return v is bool b ? b : throw Bad();
            case OptionKind.Integer:
                int i = v is int n ? n : v is long l ? (int)l : throw Bad();
                if ((d.Min is { } min && i < min) || (d.Max is { } max && i > max))
                    throw new AccountingException(ErrorCode.InvalidArgument, $"Option '{d.Key}' must be between {d.Min} and {d.Max}.");
                return i;
            case OptionKind.Number: return v switch { Rational r => r, int n2 => (Rational)n2, long l2 => (Rational)l2, decimal m => (Rational)m, _ => throw Bad() };
            case OptionKind.Date: return v switch { ReportDate rd => rd, DateOnly dt => (ReportDate)dt, RelativeDate rel => (ReportDate)rel, _ => throw Bad() };
            case OptionKind.Choice: return v is not null && v.GetType() == d.EnumType ? v : throw Bad();
            case OptionKind.Account: return v switch { null => null, Guid g => g, Core.Account a => a.Id, _ => throw Bad() };
            case OptionKind.Entity: return v switch { null => null, Guid g => g, IEntity e => e.Id, _ => throw Bad() };
            case OptionKind.Accounts:
                return v switch
                {
                    null => null,
                    IEnumerable<Guid> ids => ids.ToList(),
                    IEnumerable<Core.Account> accounts => accounts.Select(a => a.Id).ToList(),
                    _ => throw Bad(),
                };
            case OptionKind.Commodity: return v switch { null => null, string s => s, Core.Commodity c => c.UniqueName, _ => throw Bad() };
            default: throw Bad();
        }
    }

    /// <summary>Text option.</summary>
    public string Text(string key) => (string?)this[key] ?? "";
    /// <summary>Flag option.</summary>
    public bool Flag(string key) => (bool)this[key]!;
    /// <summary>Integer option.</summary>
    public int Integer(string key) => (int)this[key]!;
    /// <summary>Number option.</summary>
    public Rational Number(string key) => (Rational)this[key]!;
    /// <summary>Choice option.</summary>
    public TEnum Choice<TEnum>(string key) where TEnum : struct, Enum => (TEnum)this[key]!;
    /// <summary>Date option, unresolved.</summary>
    public ReportDate DateValue(string key) => (ReportDate)this[key]!;
    /// <summary>Date option resolved against the book's clock and accounting period.</summary>
    public DateOnly Date(Book book, string key)
    {
        var s = ReportSettings.For(book);
        return DateValue(key).Resolve(book.Clock.Today(), s.PeriodStartMonth, s.PeriodStartDay);
    }
    /// <summary>Single account option; null when unset or the account no longer exists.</summary>
    public Account? Account(Book book, string key) => this[key] is Guid g ? book.FindAccount(g) : null;
    /// <summary>Entity id option.</summary>
    public Guid? Entity(string key) => this[key] as Guid?;
    /// <summary>Account list option; null when the report default applies. Deleted accounts are dropped.</summary>
    public List<Account>? Accounts(Book book, string key) =>
        this[key] is IEnumerable<Guid> ids ? ids.Select(book.FindAccount).Where(a => a is not null).Select(a => a!).Distinct().ToList() : null;
    /// <summary>Commodity option; the book default currency when unset or unknown.</summary>
    public Commodity Commodity(Book book, string key) =>
        this[key] is string name && book.Commodities.LookupUnique(name) is { } c ? c : book.DefaultCurrency;

    /// <summary>The non-default values as text, for saving (see <see cref="Load"/>).</summary>
    public Dictionary<string, string> ToStorage()
    {
        var result = new Dictionary<string, string>();
        foreach (var (key, value) in _values) result[key] = ToText(_defs[key], value);
        return result;
    }

    /// <summary>All values (defaults included) as text, for an options summary.</summary>
    public Dictionary<string, string> Describe() => Definitions.ToDictionary(d => d.Key, d => ToText(d, this[d.Key]));

    /// <summary>Loads stored values; unknown keys and unparsable values are ignored (the default stays).</summary>
    public ReportOptions Load(IReadOnlyDictionary<string, string> stored)
    {
        foreach (var (key, text) in stored)
        {
            if (!_defs.TryGetValue(key, out var d)) continue;
            try { _values[key] = FromText(d, text); }
            catch (Exception e) when (e is FormatException or ArgumentException or OverflowException or AccountingException) { }
        }
        return this;
    }

    private const string NullText = "(default)";

    private static string ToText(OptionDefinition d, object? v) => v switch
    {
        null => NullText,
        bool b => b ? "true" : "false",
        int i => i.ToString(CultureInfo.InvariantCulture),
        Rational r => r.ToString(),
        Guid g => g.ToString("D"),
        IEnumerable<Guid> ids => string.Join(",", ids.Select(x => x.ToString("D"))),
        _ => v.ToString() ?? "",
    };

    private static object? FromText(OptionDefinition d, string text)
    {
        if (text == NullText) return null;
        return d.Kind switch
        {
            OptionKind.Text or OptionKind.Commodity => text,
            OptionKind.Flag => text == "true",
            OptionKind.Integer => Coerce(d, int.Parse(text, CultureInfo.InvariantCulture)),
            OptionKind.Number => Rational.Parse(text),
            OptionKind.Date => ReportDate.Parse(text),
            OptionKind.Choice => Enum.Parse(d.EnumType!, text),
            OptionKind.Account or OptionKind.Entity => Guid.Parse(text),
            OptionKind.Accounts => text.Length == 0 ? new List<Guid>() : text.Split(',').Select(Guid.Parse).ToList(),
            _ => null,
        };
    }
}
