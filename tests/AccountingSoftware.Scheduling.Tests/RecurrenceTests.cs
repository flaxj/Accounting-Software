using AccountingSoftware.Core;

namespace AccountingSoftware.Scheduling.Tests;

public class RecurrenceTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    [Fact]
    public void Create_normalises_multiplier_start_and_weekend_adjustment()
    {
        Assert.Equal(0, Recurrence.Create(5, PeriodType.Once, D(2024, 1, 1)).Multiplier);
        Assert.Equal(1, Recurrence.Create(0, PeriodType.Day, D(2024, 1, 1)).Multiplier);
        Assert.Equal(D(2024, 2, 29), Recurrence.Create(1, PeriodType.EndOfMonth, D(2024, 2, 10)).Start);
        Assert.Equal(D(2024, 3, 29), Recurrence.Create(1, PeriodType.LastWeekday, D(2024, 3, 8)).Start);

        var fifthWeek = Recurrence.Create(1, PeriodType.NthWeekday, D(2024, 3, 29));
        Assert.Equal(PeriodType.LastWeekday, fifthWeek.Period);

        Assert.Equal(WeekendAdjust.None, Recurrence.Create(1, PeriodType.Week, D(2024, 1, 1), WeekendAdjust.Back).Weekend);
        Assert.Equal(WeekendAdjust.None, Recurrence.Create(1, PeriodType.NthWeekday, D(2024, 1, 9), WeekendAdjust.Forward).Weekend);
        Assert.Equal(WeekendAdjust.Back, Recurrence.Create(1, PeriodType.Month, D(2024, 1, 1), WeekendAdjust.Back).Weekend);
        Assert.Equal(WeekendAdjust.Forward, Recurrence.Create(1, PeriodType.Year, D(2024, 1, 1), WeekendAdjust.Forward).Weekend);
        Assert.Equal(PeriodType.Month, Recurrence.Create(1, (PeriodType)99, D(2024, 1, 1)).Period);
    }

    [Fact]
    public void Daily_and_weekly_step_in_phase_with_the_start()
    {
        var daily = Recurrence.Create(3, PeriodType.Day, D(2024, 1, 1));
        Assert.Equal(D(2024, 1, 1), daily.NextInstance(D(2023, 12, 1)));
        Assert.Equal(D(2024, 1, 4), daily.NextInstance(D(2024, 1, 1)));
        Assert.Equal(D(2024, 1, 4), daily.NextInstance(D(2024, 1, 2)));
        Assert.Equal(D(2024, 1, 7), daily.NextInstance(D(2024, 1, 4)));

        var biweekly = Recurrence.Create(2, PeriodType.Week, D(2024, 1, 1));
        Assert.Equal(D(2024, 1, 15), biweekly.NextInstance(D(2024, 1, 1)));
        Assert.Equal(D(2024, 1, 15), biweekly.NextInstance(D(2024, 1, 10)));
        Assert.Equal(D(2024, 1, 29), biweekly.NextInstance(D(2024, 1, 15)));
    }

    [Fact]
    public void Monthly_on_the_31st_uses_the_last_day_of_short_months()
    {
        var r = Recurrence.Create(1, PeriodType.Month, D(2024, 1, 31));
        Assert.Equal(D(2024, 2, 29), r.NextInstance(D(2024, 1, 31)));
        Assert.Equal(D(2024, 3, 31), r.NextInstance(D(2024, 2, 29)));
        Assert.Equal(D(2024, 4, 30), r.NextInstance(D(2024, 3, 31)));
        Assert.Equal(D(2024, 4, 30), r.NthInstance(3));
        Assert.Equal(D(2024, 1, 31), r.NthInstance(0));
    }

    [Fact]
    public void Monthly_and_quarterly_keep_the_day_of_month()
    {
        var monthly = Recurrence.Create(1, PeriodType.Month, D(2024, 1, 15));
        Assert.Equal(D(2024, 1, 15), monthly.NextInstance(D(2024, 1, 14)));
        Assert.Equal(D(2024, 2, 15), monthly.NextInstance(D(2024, 1, 15)));
        Assert.Equal(D(2024, 2, 15), monthly.NextInstance(D(2024, 2, 14)));

        var quarterly = Recurrence.Create(3, PeriodType.Month, D(2024, 1, 15));
        Assert.Equal(D(2024, 4, 15), quarterly.NextInstance(D(2024, 1, 20)));
        Assert.Equal(D(2024, 4, 15), quarterly.NextInstance(D(2024, 2, 10)));
        Assert.Equal(D(2024, 4, 15), quarterly.NextInstance(D(2024, 3, 10)));
        Assert.Equal(D(2024, 7, 15), quarterly.NextInstance(D(2024, 4, 15)));
    }

    [Fact]
    public void End_of_month_and_yearly()
    {
        var eom = Recurrence.Create(1, PeriodType.EndOfMonth, D(2024, 1, 31));
        Assert.Equal(D(2024, 2, 29), eom.NextInstance(D(2024, 1, 31)));
        Assert.Equal(D(2024, 2, 29), eom.NextInstance(D(2024, 2, 15)));
        Assert.Equal(D(2024, 3, 31), eom.NextInstance(D(2024, 2, 29)));

        var leap = Recurrence.Create(1, PeriodType.Year, D(2024, 2, 29));
        Assert.Equal(D(2025, 2, 28), leap.NextInstance(D(2024, 2, 29)));
        Assert.Equal(D(2026, 2, 28), leap.NextInstance(D(2025, 2, 28)));
        Assert.Equal(D(2028, 2, 29), leap.NextInstance(D(2027, 3, 1)));

        var everyTwoYears = Recurrence.Create(2, PeriodType.Year, D(2024, 6, 10));
        Assert.Equal(D(2026, 6, 10), everyTwoYears.NextInstance(D(2024, 6, 10)));
        Assert.Equal(D(2026, 6, 10), everyTwoYears.NextInstance(D(2025, 8, 1)));
    }

    [Fact]
    public void Nth_and_last_weekday()
    {
        var secondTuesday = Recurrence.Create(1, PeriodType.NthWeekday, D(2024, 1, 9));
        Assert.Equal(PeriodType.NthWeekday, secondTuesday.Period);
        Assert.Equal(D(2024, 2, 13), secondTuesday.NextInstance(D(2024, 1, 9)));
        Assert.Equal(D(2024, 2, 13), secondTuesday.NextInstance(D(2024, 2, 1)));
        Assert.Equal(D(2024, 3, 12), secondTuesday.NextInstance(D(2024, 2, 13)));

        var firstSunday = Recurrence.Create(1, PeriodType.NthWeekday, D(2024, 1, 7));
        Assert.Equal(D(2024, 2, 4), firstSunday.NextInstance(D(2024, 1, 7)));
        Assert.Equal(D(2024, 9, 1), firstSunday.NextInstance(D(2024, 8, 4)));

        var lastFriday = Recurrence.Create(1, PeriodType.LastWeekday, D(2024, 1, 26));
        Assert.Equal(D(2024, 2, 23), lastFriday.NextInstance(D(2024, 1, 26)));
        Assert.Equal(D(2024, 3, 29), lastFriday.NextInstance(D(2024, 2, 23)));
        Assert.Equal(D(2024, 3, 29), lastFriday.NextInstance(D(2024, 3, 28)));
    }

    [Fact]
    public void Weekend_adjustment_back_moves_to_friday()
    {
        var r = Recurrence.Create(1, PeriodType.Month, D(2024, 6, 15), WeekendAdjust.Back);   // 15 June 2024 is a Saturday
        Assert.Equal(D(2024, 6, 14), r.NextInstance(D(2024, 6, 1)));
        Assert.Equal(D(2024, 7, 15), r.NextInstance(D(2024, 6, 14)));
        Assert.Equal(D(2024, 8, 15), r.NextInstance(D(2024, 7, 15)));
        Assert.Equal(D(2024, 9, 13), r.NextInstance(D(2024, 8, 15)));      // 15 September is a Sunday
        Assert.Equal(D(2024, 10, 15), r.NextInstance(D(2024, 9, 13)));
        Assert.Equal(D(2024, 10, 15), r.NextInstance(D(2024, 9, 14)));
    }

    [Fact]
    public void Weekend_adjustment_forward_moves_to_monday()
    {
        var r = Recurrence.Create(1, PeriodType.Month, D(2024, 6, 15), WeekendAdjust.Forward);
        Assert.Equal(D(2024, 6, 17), r.NextInstance(D(2024, 6, 10)));
        Assert.Equal(D(2024, 7, 15), r.NextInstance(D(2024, 6, 17)));
        Assert.Equal(D(2024, 9, 16), r.NextInstance(D(2024, 8, 15)));
        Assert.Equal(D(2024, 10, 15), r.NextInstance(D(2024, 9, 16)));
    }

    [Fact]
    public void Once_fires_on_the_start_date_only()
    {
        var r = Recurrence.Create(1, PeriodType.Once, D(2024, 5, 5));
        Assert.Equal(D(2024, 5, 5), r.NextInstance(D(2024, 5, 4)));
        Assert.Null(r.NextInstance(D(2024, 5, 5)));
        Assert.Null(r.NextInstance(D(2030, 1, 1)));
        Assert.Throws<AccountingException>(() => r.NthInstance(1));
    }

    [Fact]
    public void Composite_schedule_takes_the_earliest_member()
    {
        var schedule = new[]
        {
            Recurrence.Create(1, PeriodType.Month, D(2024, 1, 1)),
            Recurrence.Create(1, PeriodType.Month, D(2024, 1, 15)),
        };
        Assert.Equal(D(2024, 1, 15), Recurrence.NextInstance(schedule, D(2024, 1, 1)));
        Assert.Equal(D(2024, 2, 1), Recurrence.NextInstance(schedule, D(2024, 1, 15)));
        Assert.Null(Recurrence.NextInstance(Array.Empty<Recurrence>(), D(2024, 1, 1)));
    }

    [Fact]
    public void Period_bounds_run_to_the_day_before_the_next_instance()
    {
        var monthly = Recurrence.Create(1, PeriodType.Month, D(2024, 1, 1));
        Assert.Equal((D(2024, 2, 1), D(2024, 2, 29)), monthly.PeriodBounds(1));
        var quarterly = Recurrence.Create(3, PeriodType.Month, D(2024, 1, 1));
        Assert.Equal((D(2024, 1, 1), D(2024, 3, 31)), quarterly.PeriodBounds(0));
        Assert.Equal((D(2024, 10, 1), D(2024, 12, 31)), quarterly.PeriodBounds(3));
        var weekly = Recurrence.Create(1, PeriodType.Week, D(2024, 1, 1));
        Assert.Equal((D(2024, 1, 8), D(2024, 1, 14)), weekly.PeriodBounds(1));
    }

    public static IEnumerable<object[]> PropertyCases()
    {
        foreach (var adjust in new[] { WeekendAdjust.None, WeekendAdjust.Back, WeekendAdjust.Forward })
        {
            yield return new object[] { PeriodType.Day, 1, D(2023, 11, 28), adjust };
            yield return new object[] { PeriodType.Day, 5, D(2023, 11, 28), adjust };
            yield return new object[] { PeriodType.Week, 1, D(2023, 11, 28), adjust };
            yield return new object[] { PeriodType.Week, 3, D(2023, 12, 2), adjust };
            yield return new object[] { PeriodType.Month, 1, D(2023, 11, 1), adjust };
            yield return new object[] { PeriodType.Month, 1, D(2023, 11, 15), adjust };
            yield return new object[] { PeriodType.Month, 1, D(2023, 12, 31), adjust };
            yield return new object[] { PeriodType.Month, 2, D(2023, 12, 30), adjust };
            yield return new object[] { PeriodType.Month, 3, D(2023, 11, 29), adjust };
            yield return new object[] { PeriodType.EndOfMonth, 1, D(2023, 11, 30), adjust };
            yield return new object[] { PeriodType.EndOfMonth, 2, D(2023, 12, 31), adjust };
            yield return new object[] { PeriodType.NthWeekday, 1, D(2023, 11, 7), adjust };
            yield return new object[] { PeriodType.NthWeekday, 1, D(2023, 11, 28), adjust };
            yield return new object[] { PeriodType.NthWeekday, 2, D(2023, 12, 14), adjust };
            yield return new object[] { PeriodType.LastWeekday, 1, D(2023, 11, 30), adjust };
            yield return new object[] { PeriodType.LastWeekday, 3, D(2023, 12, 25), adjust };
            yield return new object[] { PeriodType.Year, 1, D(2023, 12, 2), adjust };
            yield return new object[] { PeriodType.Year, 1, D(2024, 2, 29), adjust };
        }
    }

    /// <summary>
    /// For every reference date between two consecutive instances the next instance is the later one: the result is
    /// strictly after the reference and no instance is skipped.
    /// </summary>
    [Theory]
    [MemberData(nameof(PropertyCases))]
    public void Next_instance_is_the_earliest_instance_after_any_reference(PeriodType period, int multiplier, DateOnly start, WeekendAdjust adjust)
    {
        var r = Recurrence.Create(multiplier, period, start, adjust);
        var first = r.NextInstance(r.Start.AddDays(-10))!.Value;
        Assert.True(first >= r.Start.AddDays(-2));

        var current = first;
        var end = start.AddDays(period == PeriodType.Year ? 365 * 6 : 800);
        while (current < end)
        {
            var next = r.NextInstance(current)!.Value;
            Assert.True(next > current, $"{next} should be after {current}");
            for (var reference = current; reference < next; reference = reference.AddDays(1))
                Assert.Equal(next, r.NextInstance(reference));
            current = next;
        }
    }

    [Fact]
    public void Compact_strings()
    {
        Assert.Equal("None", Recurrence.ToCompactString(Array.Empty<Recurrence>()));
        Assert.Equal("Once", Recurrence.Create(1, PeriodType.Once, D(2024, 1, 1)).ToCompactString());
        Assert.Equal("Daily", Recurrence.Create(1, PeriodType.Day, D(2024, 1, 1)).ToCompactString());
        Assert.Equal("Daily (x3)", Recurrence.Create(3, PeriodType.Day, D(2024, 1, 1)).ToCompactString());
        Assert.Equal("Weekly: -M-----", Recurrence.Create(1, PeriodType.Week, D(2024, 1, 1)).ToCompactString());
        Assert.Equal("Weekly: -M-W-F- (x2)", Recurrence.ToCompactString(new[]
        {
            Recurrence.Create(2, PeriodType.Week, D(2024, 1, 1)),
            Recurrence.Create(2, PeriodType.Week, D(2024, 1, 3)),
            Recurrence.Create(2, PeriodType.Week, D(2024, 1, 5)),
        }));
        Assert.Equal("Monthly: 15", Recurrence.Create(1, PeriodType.Month, D(2024, 1, 15)).ToCompactString());
        Assert.Equal("Monthly: 15 (x3)", Recurrence.Create(3, PeriodType.Month, D(2024, 1, 15)).ToCompactString());
        Assert.Equal("Monthly: last day", Recurrence.Create(1, PeriodType.EndOfMonth, D(2024, 1, 15)).ToCompactString());
        Assert.Equal("Monthly: last Fri", Recurrence.Create(1, PeriodType.LastWeekday, D(2024, 1, 26)).ToCompactString());
        Assert.Equal("Monthly: 2nd Tue", Recurrence.Create(1, PeriodType.NthWeekday, D(2024, 1, 9)).ToCompactString());
        Assert.Equal("Yearly", Recurrence.Create(1, PeriodType.Year, D(2024, 1, 9)).ToCompactString());
        Assert.Equal("Semi-monthly: 1, 15", Recurrence.ToCompactString(new[]
        {
            Recurrence.Create(1, PeriodType.Month, D(2024, 1, 1)),
            Recurrence.Create(1, PeriodType.Month, D(2024, 1, 15)),
        }));
        Assert.Equal("Unknown, 2-size list.", Recurrence.ToCompactString(new[]
        {
            Recurrence.Create(1, PeriodType.Day, D(2024, 1, 1)),
            Recurrence.Create(1, PeriodType.Month, D(2024, 1, 15)),
        }));
    }

    [Fact]
    public void Compare_orders_by_frequency_then_multiplier()
    {
        var list = new List<Recurrence>
        {
            Recurrence.Create(1, PeriodType.Once, D(2024, 1, 1)),
            Recurrence.Create(1, PeriodType.Year, D(2024, 1, 1)),
            Recurrence.Create(1, PeriodType.LastWeekday, D(2024, 1, 26)),
            Recurrence.Create(2, PeriodType.Month, D(2024, 1, 1)),
            Recurrence.Create(1, PeriodType.Month, D(2024, 1, 1)),
            Recurrence.Create(1, PeriodType.Week, D(2024, 1, 1)),
            Recurrence.Create(1, PeriodType.Day, D(2024, 1, 1)),
        };
        list.Sort(Recurrence.Compare);
        Assert.Equal(new[] { PeriodType.Day, PeriodType.Week, PeriodType.Month, PeriodType.Month, PeriodType.LastWeekday, PeriodType.Year, PeriodType.Once },
            list.Select(r => r.Period).ToArray());
        Assert.Equal(1, list[2].Multiplier);
        Assert.Equal(2, list[3].Multiplier);
    }

    [Fact]
    public void Recurrences_are_value_objects()
    {
        Assert.Equal(Recurrence.Create(1, PeriodType.Month, D(2024, 1, 1)), Recurrence.Create(1, PeriodType.Month, D(2024, 1, 1)));
        Assert.NotEqual(Recurrence.Create(1, PeriodType.Month, D(2024, 1, 1)), Recurrence.Create(2, PeriodType.Month, D(2024, 1, 1)));
    }
}
