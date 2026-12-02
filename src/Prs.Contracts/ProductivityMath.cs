namespace Prs.Contracts;

/// <summary>
/// The single definition of how time and productivity are calculated.
/// The API, the reports and the desktop agent all use this, so the numbers always match.
/// </summary>
public static class ProductivityMath
{
    public const int MaxShiftMinutes = 16 * 60;

    /// <summary>Minutes between start and end. An end before the start means the shift crossed midnight.</summary>
    public static int DurationMinutes(TimeOnly start, TimeOnly end)
    {
        var mins = (int)Math.Round((end.ToTimeSpan() - start.ToTimeSpan()).TotalMinutes);
        return mins <= 0 ? mins + 24 * 60 : mins;
    }

    /// <summary>Productive minutes = duration minus break and typing practice.</summary>
    public static int WorkMinutes(int durationMinutes, int breakMinutes, int typingMinutes)
        => durationMinutes - breakMinutes - typingMinutes;

    public static double? ExpectedUnits(double? targetPerHour, int workMinutes)
        => targetPerHour is > 0 ? targetPerHour.Value * workMinutes / 60.0 : null;

    public static double? UnitsPerHour(double units, int workMinutes)
        => workMinutes > 0 ? units / (workMinutes / 60.0) : null;

    public static double? PercentOfTarget(double units, double? targetPerHour, int workMinutes)
    {
        var expected = ExpectedUnits(targetPerHour, workMinutes);
        return expected is > 0 ? units / expected.Value * 100.0 : null;
    }
}
