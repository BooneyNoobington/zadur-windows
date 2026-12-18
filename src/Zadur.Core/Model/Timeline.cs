using System.Globalization;
using System.Text.RegularExpressions;

namespace Zadur.Core.Model;

public sealed partial record StoryTime(int Year, int? Month, int? Day, int? Minutes) : IComparable<StoryTime>
{
    [GeneratedRegex(@"^(\d{4})-(\d{1,2})-(\d{1,2})")]
    private static partial Regex IsoDateRegex();

    [GeneratedRegex(@"^(\d{1,2})\.\s*(\d{1,2})\.\s*(\d{4})")]
    private static partial Regex GermanDotDateRegex();

    [GeneratedRegex(@"^(\d{1,2})\.?\s+([a-zäöü]+)\s+(\d{3,4})")]
    private static partial Regex DayMonthYearRegex();

    [GeneratedRegex(@"^([a-zäöü]+)\s+(\d{3,4})")]
    private static partial Regex MonthOrSeasonYearRegex();

    [GeneratedRegex(@"^(\d{1,2})/(\d{4})$")]
    private static partial Regex SlashMonthYearRegex();

    [GeneratedRegex(@"^(\d{3,4})$")]
    private static partial Regex YearOnlyRegex();

    [GeneratedRegex(@"^(\d{1,2})(?:[:.](\d{2}))?\s*(uhr)?$")]
    private static partial Regex TimeRegex();

    private static readonly Dictionary<string, int> MonthNames = new(StringComparer.Ordinal)
    {
        ["januar"] = 1, ["jänner"] = 1, ["january"] = 1,
        ["februar"] = 2, ["february"] = 2,
        ["märz"] = 3, ["maerz"] = 3, ["march"] = 3,
        ["april"] = 4,
        ["mai"] = 5, ["may"] = 5,
        ["juni"] = 6, ["june"] = 6,
        ["juli"] = 7, ["july"] = 7,
        ["august"] = 8,
        ["september"] = 9,
        ["oktober"] = 10, ["october"] = 10,
        ["november"] = 11,
        ["dezember"] = 12, ["december"] = 12,
    };

    private static readonly Dictionary<string, int> SeasonMonths = new(StringComparer.Ordinal)
    {
        ["frühling"] = 4, ["frühjahr"] = 4, ["spring"] = 4,
        ["sommer"] = 7, ["summer"] = 7,
        ["herbst"] = 10, ["autumn"] = 10, ["fall"] = 10,
        ["winter"] = 1,
    };

    public double DecimalYear =>
        Year +
        ((Month ?? 7) - 1) / 12.0 +
        ((Day ?? (Month is null ? 1 : 15)) - 1) / 365.0 +
        (Minutes ?? 720) / (365.0 * 1440.0);

    public DateTime ApproximateDate
    {
        get
        {
            var y = Math.Clamp(Year, 1, 9999);
            var m = Math.Clamp(Month ?? 7, 1, 12);
            var maxDay = DateTime.DaysInMonth(y, m);
            var d = Math.Clamp(Day ?? (Month is null ? 1 : 15), 1, maxDay);
            var mins = Math.Clamp(Minutes ?? 720, 0, 1439);
            return new DateTime(y, m, d, mins / 60, mins % 60, 0, DateTimeKind.Unspecified);
        }
    }

    public int CompareTo(StoryTime? other)
    {
        if (other is null) return 1;
        var c = Year.CompareTo(other.Year);
        if (c != 0) return c;
        c = (Month ?? 0).CompareTo(other.Month ?? 0);
        if (c != 0) return c;
        c = (Day ?? 0).CompareTo(other.Day ?? 0);
        if (c != 0) return c;
        return (Minutes ?? -1).CompareTo(other.Minutes ?? -1);
    }

    public static bool operator <(StoryTime a, StoryTime b) => a.CompareTo(b) < 0;
    public static bool operator >(StoryTime a, StoryTime b) => a.CompareTo(b) > 0;
    public static bool operator <=(StoryTime a, StoryTime b) => a.CompareTo(b) <= 0;
    public static bool operator >=(StoryTime a, StoryTime b) => a.CompareTo(b) >= 0;

    public static StoryTime? Parse(string? date, string? time = null)
    {
        if (string.IsNullOrWhiteSpace(date))
            return null;

        var s = date.Trim().ToLowerInvariant();
        var mins = ParseTime(time);

        Match m;
        if ((m = IsoDateRegex().Match(s)).Success)
        {
            var y = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var mo = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            var d = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            if (mo is >= 1 and <= 12 && d is >= 1 and <= 31)
                return new StoryTime(y, mo, d, mins);
        }

        if ((m = GermanDotDateRegex().Match(s)).Success)
        {
            var d = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var mo = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            var y = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            if (mo is >= 1 and <= 12 && d is >= 1 and <= 31)
                return new StoryTime(y, mo, d, mins);
        }

        if ((m = DayMonthYearRegex().Match(s)).Success)
        {
            var d = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var name = m.Groups[2].Value;
            var y = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            if (MonthNames.TryGetValue(name, out var mo) && d is >= 1 and <= 31)
                return new StoryTime(y, mo, d, mins);
        }

        if ((m = MonthOrSeasonYearRegex().Match(s)).Success)
        {
            var name = m.Groups[1].Value;
            var y = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            if (MonthNames.TryGetValue(name, out var mo))
                return new StoryTime(y, mo, null, mins);
            if (SeasonMonths.TryGetValue(name, out var seasonMo))
                return new StoryTime(y, seasonMo, null, mins);
        }

        if ((m = SlashMonthYearRegex().Match(s)).Success)
        {
            var mo = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var y = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            if (mo is >= 1 and <= 12)
                return new StoryTime(y, mo, null, mins);
        }

        if ((m = YearOnlyRegex().Match(s)).Success)
        {
            var y = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            return new StoryTime(y, null, null, mins);
        }

        return null;
    }

    internal static int? ParseTime(string? time)
    {
        if (string.IsNullOrWhiteSpace(time))
            return null;
        var s = time.Trim().ToLowerInvariant();
        var m = TimeRegex().Match(s);
        if (!m.Success)
            return null;

        var hasMinutes = m.Groups[2].Success;
        var hasUhr = m.Groups[3].Success;
        if (!hasMinutes && !hasUhr)
            return null;

        var hour = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var min = hasMinutes ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
        if (hour is < 0 or >= 24 || min is < 0 or >= 60)
            return null;

        return hour * 60 + min;
    }
}

public sealed record TimelineEntry(
    string SceneId,
    string Title,
    string ChapterTitle,
    int Position,
    StoryTime? Time,
    string TimeText,
    string? Place,
    bool IsFlashback)
{
    public string Id => SceneId;
}

public static class TimelineBuilder
{
    private static readonly string[] DateKeys = ["datum", "date", "tag"];
    private static readonly string[] TimeKeys = ["uhrzeit", "zeit", "time"];
    private static readonly string[] PlaceKeys = ["ort", "place", "schauplatz"];

    public static List<TimelineEntry> Build(Manifest manifest, Func<string, SceneFile?> readScene)
    {
        var entries = new List<TimelineEntry>();
        StoryTime? latest = null;
        var pos = 0;

        foreach (var ch in manifest.Chapters)
        {
            foreach (var sceneId in ch.SceneIds)
            {
                pos++;
                var scene = readScene(sceneId);
                var title = scene?.DisplayTitle ?? sceneId;
                var facts = manifest.EffectiveFacts(sceneId, scene?.FactList ?? []);

                var dateFact = FindFact(facts, DateKeys);
                var timeFact = FindFact(facts, TimeKeys);
                var placeFact = FindFact(facts, PlaceKeys);

                var parsed = StoryTime.Parse(dateFact?.DisplayValue, timeFact?.DisplayValue);
                var isFlashback = false;
                if (parsed is not null)
                {
                    if (latest is not null && parsed < latest)
                        isFlashback = true;
                    else
                        latest = parsed;
                }

                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(dateFact?.DisplayValue)) parts.Add(dateFact!.DisplayValue);
                if (!string.IsNullOrWhiteSpace(timeFact?.DisplayValue)) parts.Add(timeFact!.DisplayValue);

                entries.Add(new TimelineEntry(
                    sceneId,
                    title,
                    ch.Title,
                    pos,
                    parsed,
                    string.Join(" · ", parts),
                    placeFact?.DisplayValue,
                    isFlashback));
            }
        }

        return entries;
    }

    private static Fact? FindFact(IReadOnlyList<Fact> facts, string[] keys) =>
        facts.FirstOrDefault(f => keys.Any(k => string.Equals(f.Key, k, StringComparison.OrdinalIgnoreCase)));
}
