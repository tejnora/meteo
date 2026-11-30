using System.Globalization;

namespace Meteo.Api.Admin;

/// <summary>Daily update times in local time (DST aware): the next and the previous scheduled run in UTC.</summary>
public static class UpdateSchedule
{
    public static TimeOnly Parse(string s) => TryParse(s, out var t) ? t : throw new FormatException(s);

    public static bool TryParse(string? s, out TimeOnly time) =>
        TimeOnly.TryParseExact(s?.Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    /// <summary>First scheduled run strictly after <paramref name="nowUtc"/>; null when the schedule is empty.</summary>
    public static DateTime? NextRunUtc(IReadOnlyList<TimeOnly> times, DateTime nowUtc, TimeZoneInfo tz) =>
        Candidates(times, nowUtc, tz).Where(t => t > nowUtc).Cast<DateTime?>().Min();

    /// <summary>Last scheduled run at or before <paramref name="nowUtc"/>; null when the schedule is empty.</summary>
    public static DateTime? PreviousRunUtc(IReadOnlyList<TimeOnly> times, DateTime nowUtc, TimeZoneInfo tz) =>
        Candidates(times, nowUtc, tz).Where(t => t <= nowUtc).Cast<DateTime?>().Max();

    private static IEnumerable<DateTime> Candidates(IReadOnlyList<TimeOnly> times, DateTime nowUtc, TimeZoneInfo tz)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz));
        for (int d = -1; d <= 1; d++)
            foreach (var t in times)
            {
                var local = today.AddDays(d).ToDateTime(t, DateTimeKind.Unspecified);
                if (tz.IsInvalidTime(local)) continue; // skipped hour of the spring DST change
                yield return TimeZoneInfo.ConvertTimeToUtc(local, tz);
            }
    }
}
