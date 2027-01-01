// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using Llm.Api.Models;
using Llm.Core.Models;

namespace Llm.Tests;

/// <summary>When a schedule is open: zones, several windows, nights, holidays, and the days the clocks change.</summary>
public sealed class WorkingHoursTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    private static readonly int[] Weekdays = [1, 2, 3, 4, 5];
    private static readonly int[] EveryDay = [1, 2, 3, 4, 5, 6, 7];

    private static OpenWindow Window(int[] days, string start, string end) => new()
    {
        Days = [.. days], Start = TimeOnly.Parse(start, CultureInfo.InvariantCulture), End = TimeOnly.Parse(end, CultureInfo.InvariantCulture),
    };

    private static ModelSchedule Schedule(params OpenWindow[] windows) => new() { Name = "Office", Models = ["qwen"], Windows = [.. windows] };

    private static DateTimeOffset Utc(string at) => DateTimeOffset.Parse(at + "Z", CultureInfo.InvariantCulture);

    private static (string State, DateTimeOffset? Opens, DateTimeOffset? Closes) At(ModelSchedule s, string utc, TimeZoneInfo? zone = null)
    {
        var o = WorkingHours.At(s, zone ?? Berlin, Utc(utc));
        return (o.State, o.OpensAt, o.ClosesAt);
    }

    [Fact]
    public void Office_hours_are_the_zones_own_clock_from_their_start_until_their_end()
    {
        // 2027-01-04 is a Monday; Berlin is an hour ahead of UTC in winter.
        var s = Schedule(Window(Weekdays, "08:00", "18:00"));
        Assert.Equal((OpenState.Closed, Utc("2027-01-04T07:00"), null), At(s, "2027-01-04T06:59:59"));
        Assert.Equal((OpenState.OpenNow, null, Utc("2027-01-04T17:00")), At(s, "2027-01-04T07:00"));
        Assert.Equal((OpenState.OpenNow, null, Utc("2027-01-04T17:00")), At(s, "2027-01-04T16:59:59"));
        Assert.Equal((OpenState.Closed, Utc("2027-01-05T07:00"), null), At(s, "2027-01-04T17:00"));
        // Friday evening: Monday is next.
        Assert.Equal((OpenState.Closed, Utc("2027-01-11T07:00"), null), At(s, "2027-01-08T20:00"));
        // The same moment in Tehran, three and a half hours ahead, is past its 08:00.
        Assert.Equal(OpenState.OpenNow, At(s, "2027-01-04T06:00", TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran")).State);
    }

    [Fact]
    public void Several_windows_a_day_close_between_and_those_that_touch_are_one()
    {
        var s = Schedule(Window(Weekdays, "13:00", "18:00"), Window(Weekdays, "08:00", "12:00"));
        Assert.Equal((OpenState.OpenNow, null, Utc("2027-01-04T11:00")), At(s, "2027-01-04T10:00"));
        Assert.Equal((OpenState.Closed, Utc("2027-01-04T12:00"), null), At(s, "2027-01-04T11:30"));
        var touching = Schedule(Window(Weekdays, "08:00", "12:00"), Window([1], "12:00", "15:00"), Window([1], "14:00", "18:00"));
        Assert.Equal((OpenState.OpenNow, null, Utc("2027-01-04T17:00")), At(touching, "2027-01-04T10:00"));
    }

    [Fact]
    public void A_night_runs_into_the_next_morning_and_belongs_to_the_day_it_starts_on()
    {
        var s = Schedule(Window([5], "22:00", "06:00"));
        // Friday 2027-01-08, 22:00 to Saturday 06:00 in Berlin.
        Assert.Equal((OpenState.OpenNow, null, Utc("2027-01-09T05:00")), At(s, "2027-01-08T21:00"));
        Assert.Equal((OpenState.OpenNow, null, Utc("2027-01-09T05:00")), At(s, "2027-01-09T04:59"));
        Assert.Equal((OpenState.Closed, Utc("2027-01-15T21:00"), null), At(s, "2027-01-09T05:00"));
        // Friday morning is Thursday's night, which is not one of its nights.
        Assert.Equal(OpenState.Closed, At(s, "2027-01-08T04:00").State);
        // Every night: closed by day only.
        Assert.Equal((OpenState.Closed, Utc("2027-01-06T21:00"), null), At(Schedule(Window(EveryDay, "22:00", "06:00")), "2027-01-06T12:00"));
    }

    [Fact]
    public void A_holiday_stops_what_starts_on_it_and_not_the_night_before()
    {
        var day = Schedule(Window(Weekdays, "08:00", "18:00"));
        day.Holidays = [new DateOnly(2027, 1, 6)];
        Assert.Equal((OpenState.Closed, Utc("2027-01-07T07:00"), null), At(day, "2027-01-06T10:00"));
        Assert.Equal((OpenState.Closed, Utc("2027-01-07T07:00"), null), At(day, "2027-01-05T18:00"));
        var night = Schedule(Window(EveryDay, "22:00", "06:00"));
        night.Holidays = [new DateOnly(2027, 1, 6)];
        // The night from the 5th ends on the holiday's morning; the holiday's own does not start.
        Assert.Equal((OpenState.OpenNow, null, Utc("2027-01-06T05:00")), At(night, "2027-01-06T04:00"));
        Assert.Equal((OpenState.Closed, Utc("2027-01-07T21:00"), null), At(night, "2027-01-06T23:00"));
    }

    [Fact]
    public void The_day_the_clocks_go_forward_opens_by_the_wall_clock_and_a_skipped_time_is_the_change()
    {
        // 2027-03-28, 02:00 becomes 03:00 in Berlin (01:00 UTC).
        var office = Schedule(Window(EveryDay, "08:00", "18:00"));
        Assert.Equal((OpenState.Closed, Utc("2027-03-27T07:00"), null), At(office, "2027-03-27T06:00"));
        Assert.Equal((OpenState.Closed, Utc("2027-03-28T06:00"), null), At(office, "2027-03-28T05:00"));
        var early = Schedule(Window([7], "02:30", "04:00"));
        Assert.Equal((OpenState.Closed, Utc("2027-03-28T01:00"), null), At(early, "2027-03-28T00:59"));
        Assert.Equal((OpenState.OpenNow, null, Utc("2027-03-28T02:00")), At(early, "2027-03-28T01:00"));
        // A window wholly in the hour that is skipped is not there that day.
        var skipped = Schedule(Window([7], "02:10", "02:50"));
        Assert.Equal((OpenState.Closed, Utc("2027-04-04T00:10"), null), At(skipped, "2027-03-28T01:00"));
        // A night over the change is an hour shorter, in one piece.
        var night = Schedule(Window([6], "22:00", "06:00"));
        Assert.Equal((OpenState.OpenNow, null, Utc("2027-03-28T04:00")), At(night, "2027-03-28T01:00"));
    }

    [Fact]
    public void The_day_the_clocks_go_back_an_hour_that_comes_twice_never_cuts_a_window_in_two()
    {
        // 2027-10-31, 03:00 becomes 02:00 in Berlin (01:00 UTC): 02:30 is 00:30 and 01:30 UTC.
        var start = Schedule(Window([7], "02:30", "08:00"));
        Assert.Equal((OpenState.Closed, Utc("2027-10-31T00:30"), null), At(start, "2027-10-31T00:29"));
        foreach (var at in new[] { "2027-10-31T00:30", "2027-10-31T01:00", "2027-10-31T01:29", "2027-10-31T01:30", "2027-10-31T06:59" })
        {
            Assert.Equal((OpenState.OpenNow, null, Utc("2027-10-31T07:00")), At(start, at));
        }
        var end = Schedule(Window([6], "22:00", "02:30"));
        Assert.Equal((OpenState.OpenNow, null, Utc("2027-10-31T01:30")), At(end, "2027-10-31T00:45"));
        Assert.Equal(OpenState.Closed, At(end, "2027-10-31T01:30").State);
        Assert.Equal((OpenState.Closed, Utc("2027-10-31T07:00"), null), At(Schedule(Window(EveryDay, "08:00", "18:00")), "2027-10-31T06:00"));
    }

    [Fact]
    public void It_warms_up_its_minutes_before_opening_and_not_without_any()
    {
        var s = Schedule(Window(Weekdays, "08:00", "18:00"));
        Assert.Equal(OpenState.Closed, At(s, "2027-01-04T06:59").State);
        s.PrewarmMinutes = 20;
        Assert.Equal(OpenState.Closed, At(s, "2027-01-04T06:39:59").State);
        Assert.Equal((OpenState.Warming, Utc("2027-01-04T07:00"), null), At(s, "2027-01-04T06:40"));
        Assert.Equal(OpenState.OpenNow, At(s, "2027-01-04T07:00").State);
    }

    [Fact]
    public void All_week_never_closes_and_no_window_never_opens()
    {
        Assert.Equal((OpenState.OpenNow, null, null), At(Schedule(Window(EveryDay, "00:00", "00:00")), "2027-01-04T10:00"));
        Assert.Equal((OpenState.Closed, null, null), At(Schedule(), "2027-01-04T10:00"));
    }

    [Fact]
    public void Its_hours_are_said_in_words()
    {
        Assert.Equal("Mon-Fri 08:00-12:00, 13:00-18:00; Sat 10:00-14:00",
            WorkingHours.Describe(Schedule(Window([6], "10:00", "14:00"), Window(Weekdays, "13:00", "18:00"), Window(Weekdays, "08:00", "12:00"))));
        Assert.Equal("always closed", WorkingHours.Describe(Schedule()));
        Assert.Equal("Mon 2027-01-04 08:00", WorkingHours.Wall(Utc("2027-01-04T07:00"), Berlin));
    }
}
