using System.Text;
using System.Text.Json;

namespace Zadur.Core.Model;

public sealed record StatsPoint(string Commit, DateTimeOffset Date, int Words);

public sealed record StatsDay(DateOnly Day, int Words, int Minutes, int Versions);

public sealed class WritingStats
{
    public static readonly WritingStats Empty = new([], []);

    public List<StatsPoint> Progress { get; }
    public List<StatsDay> Days { get; }

    public WritingStats(List<StatsPoint> progress, List<StatsDay> days)
    {
        Progress = progress;
        Days = days;
    }

    public StatsDay? Day(DateOnly date) => Days.FirstOrDefault(d => d.Day == date);

    public (int Words, int Minutes, int WritingDays, int Versions) Total(DateOnly fromInclusive, DateOnly toInclusive)
    {
        var words = 0;
        var minutes = 0;
        var writingDays = 0;
        var versions = 0;
        foreach (var d in Days)
        {
            if (d.Day < fromInclusive || d.Day > toInclusive) continue;
            words += d.Words;
            minutes += d.Minutes;
            versions += d.Versions;
            if (d.Words > 0 || d.Minutes >= 5) writingDays++;
        }
        return (words, minutes, writingDays, versions);
    }

    public int Streak(DateOnly? until = null)
    {
        var today = until ?? DateOnly.FromDateTime(DateTime.Now);
        var byDay = Days.ToDictionary(d => d.Day);

        static bool Qualifies(StatsDay d) => d.Words > 0 || d.Minutes >= 5;

        var cursor = today;
        if (!byDay.TryGetValue(cursor, out var todayEntry) || !Qualifies(todayEntry))
            cursor = cursor.AddDays(-1);

        var streak = 0;
        while (byDay.TryGetValue(cursor, out var entry) && Qualifies(entry))
        {
            streak++;
            cursor = cursor.AddDays(-1);
        }
        return streak;
    }

    public int WordsToday(int? lastSavedWords, int currentTotalWords, DateOnly? today = null)
    {
        var date = today ?? DateOnly.FromDateTime(DateTime.Now);
        var savedToday = Day(date)?.Words ?? 0;
        var baseline = lastSavedWords ?? (Progress.Count > 0 ? Progress[^1].Words : currentTotalWords);
        return savedToday + (currentTotalWords - baseline);
    }

    public static string WordCountsFile(string bookDir) =>
        Path.Combine(bookDir, SceneFile.DeviceFolder, "zadur-word-counts.json");

    public static Dictionary<string, int> LoadWordCounts(string bookDir)
    {
        var path = WordCountsFile(bookDir);
        if (!File.Exists(path))
        {
            var legacy = Path.Combine(bookDir, SceneFile.DeviceFolder, "word-counts.json");
            if (!File.Exists(legacy)) return new Dictionary<string, int>(StringComparer.Ordinal);
            path = legacy;
        }

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize<Dictionary<string, int>>(json)
                   ?? new Dictionary<string, int>(StringComparer.Ordinal);
        }
        catch
        {
            return new Dictionary<string, int>(StringComparer.Ordinal);
        }
    }

    public static void SaveWordCounts(string bookDir, Dictionary<string, int> counts)
    {
        var path = WordCountsFile(bookDir);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var json = JsonSerializer.Serialize(counts, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json + "\n", new UTF8Encoding(false));
    }
}
