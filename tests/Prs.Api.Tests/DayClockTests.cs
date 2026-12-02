using Prs.Contracts;
using Xunit;

namespace Prs.Api.Tests;

public sealed class DayClockTests
{
    private static readonly DateTime T0 = new(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc);
    private static (DateTime, DateTime) Span(int fromMin, int toMin) => (T0.AddMinutes(fromMin), T0.AddMinutes(toMin));

    [Fact]
    public void Overlapping_segments_are_counted_once()
    {
        // Two agent copies (or two devices) reporting the same 10 minutes.
        Assert.Equal(600, DayClock.UnionSeconds([Span(0, 10), Span(0, 10)]));
        Assert.Equal(900, DayClock.UnionSeconds([Span(0, 10), Span(5, 15)]));
        Assert.Equal(600, DayClock.UnionSeconds([Span(0, 10), Span(2, 4)]));
    }

    [Fact]
    public void Separate_segments_add_up_and_clip_applies()
    {
        Assert.Equal(1200, DayClock.UnionSeconds([Span(20, 30), Span(0, 10)]));
        Assert.Equal(600, DayClock.UnionSeconds([Span(0, 10), Span(20, 30)], T0.AddMinutes(5), T0.AddMinutes(25)));
        Assert.Equal(0, DayClock.UnionSeconds([]));
    }

    [Fact]
    public void Overlapping_work_sessions_count_once_on_the_day()
    {
        var day = new DateOnly(2026, 11, 30);
        var secs = DayClock.SecondsOnDay([(T0, T0.AddHours(2)), (T0.AddHours(1), (DateTime?)T0.AddHours(3))], day, TimeZoneInfo.Utc, T0.AddHours(5));
        Assert.Equal(3 * 3600, secs);
    }
}
