using System.Globalization;

namespace AIGauge;

internal sealed record WindowSchedule(string Times, DateTimeOffset LastFired)
{
    public static bool TryNormalize(string input, out string times)
    {
        var entries = input.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var parsed = new SortedSet<TimeOnly>();
        foreach (var entry in entries)
        {
            if (!TimeOnly.TryParseExact(entry, ["H:m", "H:mm", "HH:m", "HH:mm"],
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            {
                times = "";
                return false;
            }
            parsed.Add(time);
        }
        times = string.Join(", ", parsed.Select(time => time.ToString("HH:mm", CultureInfo.InvariantCulture)));
        return parsed.Count > 0;
    }

    public static DateTimeOffset? MostRecent(string input, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (!TryNormalize(input, out var times)) return null;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        DateTimeOffset? latest = null;
        foreach (var token in times.Split(", "))
        {
            var time = TimeOnly.ParseExact(token, "HH:mm", CultureInfo.InvariantCulture);
            var occurrence = At(today, time, zone);
            if (occurrence > now) occurrence = At(today.AddDays(-1), time, zone);
            if (latest is null || occurrence > latest) latest = occurrence;
        }
        return latest;
    }

    private static DateTimeOffset At(DateOnly day, TimeOnly time, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(time);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new(local, offset);
    }
}
