using System.Globalization;
using AccountingSoftware.Core;

namespace AccountingSoftware.Scheduling;

/// <summary>Kind of period of a <see cref="Recurrence"/>.</summary>
public enum PeriodType
{
    /// <summary>Happens exactly once, on the start date.</summary>
    Once,
    /// <summary>Every N days.</summary>
    Day,
    /// <summary>Every N weeks, on the weekday of the start date.</summary>
    Week,
    /// <summary>Every N months, on the day-of-month of the start date (last day in shorter months).</summary>
    Month,
    /// <summary>Every N months, on the last day of the month.</summary>
    EndOfMonth,
    /// <summary>Every N months, on the same "n-th weekday" as the start date (e.g. 2nd Tuesday).</summary>
    NthWeekday,
    /// <summary>Every N months, on the last occurrence of the start date's weekday.</summary>
    LastWeekday,
    /// <summary>Every N years, on the month and day of the start date.</summary>
    Year,
}

/// <summary>What to do with an occurrence that lands on a Saturday or Sunday.</summary>
public enum WeekendAdjust
{
    /// <summary>Leave the date alone.</summary>
    None,
    /// <summary>Move to the previous Friday.</summary>
    Back,
    /// <summary>Move to the next Monday.</summary>
    Forward,
}

/// <summary>
/// An immutable period-plus-phase description: "every <see cref="Multiplier"/> <see cref="Period"/>s, counted
/// from <see cref="Start"/>". Scheduled transactions use a list of recurrences (the next occurrence is the
/// earliest over all members); a budget uses exactly one to define its periods.
/// Create instances with <see cref="Create"/>, which normalises the fields.
/// </summary>
public sealed record Recurrence
{
    /// <summary>Kind of period.</summary>
    public PeriodType Period { get; init; } = PeriodType.Month;

    /// <summary>Every N periods; 0 for <see cref="PeriodType.Once"/>, otherwise at least 1.</summary>
    public int Multiplier { get; init; } = 1;

    /// <summary>First date of the recurrence; it defines the phase.</summary>
    public DateOnly Start { get; init; }

    /// <summary>Weekend handling; only meaningful for Month, EndOfMonth and Year.</summary>
    public WeekendAdjust Weekend { get; init; } = WeekendAdjust.None;

    /// <summary>
    /// Creates a normalised recurrence: <see cref="PeriodType.Once"/> gets multiplier 0, every other kind at least 1;
    /// an end-of-month start moves to the last day of its month; a last-weekday start moves to the last such weekday
    /// of its month; an n-th-weekday start in the fifth week becomes last-weekday; the weekend adjustment is kept only
    /// for Month, EndOfMonth and Year.
    /// </summary>
    public static Recurrence Create(int multiplier, PeriodType period, DateOnly start, WeekendAdjust weekend = WeekendAdjust.None)
    {
        if (!Enum.IsDefined(period)) period = PeriodType.Month;
        if (!Enum.IsDefined(weekend)) weekend = WeekendAdjust.None;
        multiplier = period == PeriodType.Once ? 0 : Math.Max(multiplier, 1);
        if (multiplier > ushort.MaxValue) multiplier = ushort.MaxValue;

        int dim = DateTime.DaysInMonth(start.Year, start.Month);
        switch (period)
        {
            case PeriodType.EndOfMonth:
                start = new DateOnly(start.Year, start.Month, dim);
                break;
            case PeriodType.LastWeekday:
                while (dim - start.Day >= 7) start = start.AddDays(7);
                break;
            case PeriodType.NthWeekday:
                if ((start.Day - 1) / 7 == 4) period = PeriodType.LastWeekday;
                break;
        }
        if (period is not (PeriodType.Month or PeriodType.EndOfMonth or PeriodType.Year)) weekend = WeekendAdjust.None;
        return new Recurrence { Period = period, Multiplier = multiplier, Start = start, Weekend = weekend };
    }

    /// <summary>Returns the normalised form of this recurrence (see <see cref="Create"/>).</summary>
    public Recurrence Normalize() => Create(Multiplier, Period, Start, Weekend);

    private bool IsMonthFamily => Period is PeriodType.Month or PeriodType.EndOfMonth or PeriodType.NthWeekday or PeriodType.LastWeekday or PeriodType.Year;

    private bool AdjustsWeekends => Period is PeriodType.Month or PeriodType.EndOfMonth or PeriodType.Year;

    private DateOnly AdjustForWeekend(DateOnly date)
    {
        if (!AdjustsWeekends || Weekend == WeekendAdjust.None) return date;
        return (date.DayOfWeek, Weekend) switch
        {
            (DayOfWeek.Saturday, WeekendAdjust.Back) => date.AddDays(-1),
            (DayOfWeek.Sunday, WeekendAdjust.Back) => date.AddDays(-2),
            (DayOfWeek.Saturday, WeekendAdjust.Forward) => date.AddDays(2),
            (DayOfWeek.Sunday, WeekendAdjust.Forward) => date.AddDays(1),
            _ => date,
        };
    }

    private static bool IsLastOfMonth(DateOnly d) => d.Day == DateTime.DaysInMonth(d.Year, d.Month);

    /// <summary>
    /// Day of the month, in the month of <paramref name="inMonth"/>, on which the weekday pattern of the start date
    /// falls: the same n-th weekday (first to fourth) or the last such weekday.
    /// </summary>
    private int WeekdayPatternDay(DateOnly inMonth, bool last)
    {
        int dim = DateTime.DaysInMonth(inMonth.Year, inMonth.Month);
        var first = new DateOnly(inMonth.Year, inMonth.Month, 1);
        int firstMatch = 1 + (((int)Start.DayOfWeek - (int)first.DayOfWeek) % 7 + 7) % 7;   // 1..7
        if (last)
        {
            int day = firstMatch;
            while (day + 7 <= dim) day += 7;
            return day;
        }
        int week = Math.Min((Start.Day - 1) / 7, 3);
        return firstMatch + 7 * week;
    }

    /// <summary>
    /// The earliest occurrence strictly after <paramref name="reference"/>: on or after the start date and a whole
    /// number of periods from it. Returns null only for <see cref="PeriodType.Once"/> when the reference is on or
    /// after the (weekend-adjusted) start date.
    /// </summary>
    public DateOnly? NextInstance(DateOnly reference)
    {
        var adjustedStart = AdjustForWeekend(Start);
        if (reference < adjustedStart) return adjustedStart;
        if (Period == PeriodType.Once) return null;

        int mult = Math.Max(Multiplier, 1);
        var next = reference;

        if (!IsMonthFamily)
        {
            int step = Period == PeriodType.Day ? mult : 7 * mult;
            next = next.AddDays(step);
            int over = (next.DayNumber - Start.DayNumber) % step;
            return next.AddDays(-over);
        }

        int months = Period == PeriodType.Year ? mult * 12 : mult;
        if (Weekend == WeekendAdjust.Forward && AdjustsWeekends)
        {
            // an occurrence falling on this weekend is still to come (on Monday): look from the Friday before,
            // every occurrence after that Friday is also after the reference
            if (next.DayOfWeek == DayOfWeek.Saturday) next = next.AddDays(-1);
            else if (next.DayOfWeek == DayOfWeek.Sunday) next = next.AddDays(-2);
            if (next < adjustedStart) return adjustedStart;
        }
        bool back = Weekend == WeekendAdjust.Back && AdjustsWeekends;
        if (back)
        {
            // an occurrence on this weekend has already been pulled back to the Friday
            if (next.DayOfWeek == DayOfWeek.Saturday) next = next.AddDays(-1);
            else if (next.DayOfWeek == DayOfWeek.Sunday) next = next.AddDays(-2);
        }

        if (back && next.DayOfWeek == DayOfWeek.Friday)
        {
            // the following Saturday and Sunday count as "today"
            var sat = next.AddDays(1);
            var sun = next.AddDays(2);
            if (Period == PeriodType.EndOfMonth)
            {
                bool passed = IsLastOfMonth(next) || IsLastOfMonth(sat) || IsLastOfMonth(sun);
                next = next.AddMonths(passed ? months : months - 1);
            }
            else if (sat.Day == Start.Day) next = sat.AddMonths(months);
            else if (sun.Day == Start.Day) next = sun.AddMonths(months);
            else if (next.Day >= Start.Day) next = next.AddMonths(months);
            else if (IsLastOfMonth(next)) next = next.AddMonths(months);
            else if (IsLastOfMonth(sat)) next = sat.AddMonths(months);
            else if (IsLastOfMonth(sun)) next = sun.AddMonths(months);
            else next = next.AddMonths(months - 1);
        }
        else
        {
            bool passed = IsLastOfMonth(next)
                || (Period is PeriodType.Month or PeriodType.Year && next.Day >= Start.Day)
                || (Period is PeriodType.NthWeekday or PeriodType.LastWeekday
                    && WeekdayPatternDay(next, Period == PeriodType.LastWeekday) <= next.Day);
            next = next.AddMonths(passed ? months : months - 1);
        }

        // back into phase
        int elapsed = 12 * (next.Year - Start.Year) + (next.Month - Start.Month);
        int surplus = ((elapsed % months) + months) % months;
        if (surplus != 0) next = next.AddMonths(-surplus);

        int dim = DateTime.DaysInMonth(next.Year, next.Month);
        int day = Period switch
        {
            PeriodType.NthWeekday => WeekdayPatternDay(next, last: false),
            PeriodType.LastWeekday => WeekdayPatternDay(next, last: true),
            PeriodType.EndOfMonth => dim,
            _ => Math.Min(Start.Day, dim),
        };
        return AdjustForWeekend(new DateOnly(next.Year, next.Month, day));
    }

    /// <summary>
    /// For a recurrence that pulls weekend dates back to Friday: the adjusted date of the first occurrence whose
    /// <em>unadjusted</em> date is on or after <paramref name="from"/>, when that adjusted date lies before
    /// <paramref name="from"/> (the occurrence falls on the weekend that starts at or just after it). Null otherwise.
    /// Lets a scheduled transaction whose start date is a Saturday or Sunday keep its first occurrence.
    /// </summary>
    internal DateOnly? BackAdjustedBefore(DateOnly from)
    {
        if (!AdjustsWeekends || Weekend != WeekendAdjust.Back) return null;
        if (from.Year >= 9990) return null;
        DateOnly unadjusted;
        if (from <= Start) unadjusted = Start;
        else
        {
            int months = Math.Max(Multiplier, 1) * (Period == PeriodType.Year ? 12 : 1);
            int elapsed = 12 * (from.Year - Start.Year) + (from.Month - Start.Month);
            int k = elapsed - elapsed % months;
            unadjusted = UnadjustedInMonth(k);
            if (unadjusted < from) unadjusted = UnadjustedInMonth(k + months);
        }
        var adjusted = AdjustForWeekend(unadjusted);
        return adjusted < from ? adjusted : null;
    }

    private DateOnly UnadjustedInMonth(int monthsFromStart)
    {
        var m = new DateOnly(Start.Year, Start.Month, 1).AddMonths(monthsFromStart);
        int dim = DateTime.DaysInMonth(m.Year, m.Month);
        return new DateOnly(m.Year, m.Month, Period == PeriodType.EndOfMonth ? dim : Math.Min(Start.Day, dim));
    }

    /// <summary>
    /// The n-th instance: n = 0 is the start date itself, each further one is <see cref="NextInstance(DateOnly)"/>
    /// of the previous.
    /// </summary>
    /// <exception cref="AccountingException">The recurrence has no such instance (<see cref="PeriodType.Once"/> with n &gt; 0).</exception>
    public DateOnly NthInstance(int n)
    {
        if (n < 0) throw new AccountingException(ErrorCode.InvalidArgument, "Instance index must not be negative.");
        var date = Start;
        for (int i = 0; i < n; i++)
            date = NextInstance(date) ?? throw new AccountingException(ErrorCode.InvalidState, "A one-time recurrence has only one instance.");
        return date;
    }

    /// <summary>
    /// First and last day (both inclusive) of period <paramref name="n"/> (zero-based): from the n-th instance to
    /// the day before the following instance.
    /// </summary>
    public (DateOnly Start, DateOnly End) PeriodBounds(int n)
    {
        var start = NthInstance(n);
        var following = NextInstance(start) ?? throw new AccountingException(ErrorCode.InvalidState, "A one-time recurrence has no periods.");
        return (start, following.AddDays(-1));
    }

    /// <summary>The earliest next instance over all members of a composite schedule; null when there is none (or the list is empty).</summary>
    public static DateOnly? NextInstance(IEnumerable<Recurrence> schedule, DateOnly reference)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        DateOnly? best = null;
        foreach (var r in schedule)
            if (r.NextInstance(reference) is { } d && (best is null || d < best)) best = d;
        return best;
    }

    private static int FamilyOrder(PeriodType p) => p switch
    {
        PeriodType.Day => 1,
        PeriodType.Week => 2,
        PeriodType.NthWeekday or PeriodType.Month or PeriodType.EndOfMonth or PeriodType.LastWeekday => 3,
        PeriodType.Year => 4,
        _ => 5,
    };

    private static int MonthlyOrder(PeriodType p) => p switch
    {
        PeriodType.NthWeekday => 1,
        PeriodType.Month => 2,
        PeriodType.EndOfMonth => 3,
        PeriodType.LastWeekday => 4,
        _ => 0,
    };

    /// <summary>
    /// Sort order of recurrences by frequency: day, week, monthly kinds (n-th weekday, month, end of month, last
    /// weekday), year, once; then by multiplier.
    /// </summary>
    public static int Compare(Recurrence a, Recurrence b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        int c = FamilyOrder(a.Period).CompareTo(FamilyOrder(b.Period));
        if (c != 0) return c;
        c = MonthlyOrder(a.Period).CompareTo(MonthlyOrder(b.Period));
        return c != 0 ? c : a.Multiplier.CompareTo(b.Multiplier);
    }

    private static string Ordinal(int n) => n switch { 1 => "1st", 2 => "2nd", 3 => "3rd", _ => n.ToString(CultureInfo.InvariantCulture) + "th" };

    private static string WeekdayAbbreviation(DayOfWeek d) => CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedDayNames[(int)d];

    private string MonthlyDayText() => Period switch
    {
        PeriodType.EndOfMonth => "last day",
        PeriodType.LastWeekday => "last " + WeekdayAbbreviation(Start.DayOfWeek),
        PeriodType.NthWeekday => Ordinal(Math.Min((Start.Day - 1) / 7, 3) + 1) + " " + WeekdayAbbreviation(Start.DayOfWeek),
        _ => Start.Day.ToString(CultureInfo.InvariantCulture),
    };

    private static string Times(int multiplier) => multiplier > 1 ? $" (x{multiplier.ToString(CultureInfo.InvariantCulture)})" : "";

    private static string WeeklyText(IEnumerable<Recurrence> weekly, int multiplier)
    {
        const string letters = "SMTWTFS";
        var chars = "-------".ToCharArray();
        foreach (var r in weekly) { int i = (int)r.Start.DayOfWeek; chars[i] = letters[i]; }
        return "Weekly: " + new string(chars) + Times(multiplier);
    }

    /// <summary>
    /// A short English summary of a schedule: "None", "Once", "Daily", "Weekly: -M-W-F-", "Monthly: 15",
    /// "Monthly: last Fri", "Monthly: 2nd Tue", "Semi-monthly: 1, 15", "Yearly", with " (xN)" for a multiplier above 1.
    /// </summary>
    public static string ToCompactString(IReadOnlyList<Recurrence> schedule)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        if (schedule.Count == 0) return "None";
        if (schedule.Count > 1)
        {
            if (schedule.All(r => r.Period == PeriodType.Week)) return WeeklyText(schedule, schedule[0].Multiplier);
            if (schedule.Count == 2 && schedule.All(r => FamilyOrder(r.Period) == 3))
                return $"Semi-monthly: {schedule[0].MonthlyDayText()}, {schedule[1].MonthlyDayText()}{Times(schedule[0].Multiplier)}";
            return $"Unknown, {schedule.Count.ToString(CultureInfo.InvariantCulture)}-size list.";
        }
        var one = schedule[0];
        return one.Period switch
        {
            PeriodType.Once => "Once",
            PeriodType.Day => "Daily" + Times(one.Multiplier),
            PeriodType.Week => WeeklyText(schedule, one.Multiplier),
            PeriodType.Year => "Yearly" + Times(one.Multiplier),
            _ => "Monthly: " + one.MonthlyDayText() + Times(one.Multiplier),
        };
    }

    /// <summary>Compact summary of this single recurrence (see <see cref="ToCompactString(IReadOnlyList{Recurrence})"/>).</summary>
    public string ToCompactString() => ToCompactString(new[] { this });
}
