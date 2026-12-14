namespace PayLink.Api.Payments;

/// <summary>Daily limits and promotions use the calendar day in Egypt (D-02).</summary>
public static class CairoCalendar
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");

    public static DateOnly Day(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Zone).DateTime);

    public static DateTimeOffset StartOfDayUtc(DateTimeOffset instant)
    {
        var midnight = Day(instant).ToDateTime(TimeOnly.MinValue);
        // Egypt's summer time starts at midnight, so on that date 00:00 does not exist.
        if (Zone.IsInvalidTime(midnight)) midnight = midnight.AddHours(1);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(midnight, Zone), TimeSpan.Zero);
    }
}
