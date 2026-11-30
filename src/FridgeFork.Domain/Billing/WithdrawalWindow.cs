namespace FridgeFork.Domain.Billing;

/// <summary>The 14-day withdrawal window: ends at the end of day N (local time), rolled to Monday if it falls on a weekend (Reg. 1182/71). Public holidays are not modelled.</summary>
public static class WithdrawalWindow
{
    public static DateTime Deadline(DateTime concludedAtUtc, int days, TimeZoneInfo tz)
    {
        ArgumentNullException.ThrowIfNull(tz);
        var utc = DateTime.SpecifyKind(concludedAtUtc, DateTimeKind.Utc);
        var localDate = TimeZoneInfo.ConvertTimeFromUtc(utc, tz).Date.AddDays(days);
        localDate = localDate.DayOfWeek switch
        {
            DayOfWeek.Saturday => localDate.AddDays(2),
            DayOfWeek.Sunday => localDate.AddDays(1),
            _ => localDate,
        };

        var endLocal = DateTime.SpecifyKind(localDate.AddDays(1).AddTicks(-1), DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(endLocal, tz);
    }

    public static bool IsOpen(DateTime concludedAtUtc, DateTime nowUtc, int days, TimeZoneInfo tz) =>
        nowUtc <= Deadline(concludedAtUtc, days, tz);
}
