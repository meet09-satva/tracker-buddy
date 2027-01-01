using System.Globalization;

namespace TrackerBuddy;

// Own copy of daily totals: the tracker's local DB can be wiped (DeleteAllRecord / ReSeedAllTables).
static class History
{
    public static readonly string Dir =Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TrackerBuddy");
    static readonly string CsvPath = Path.Combine(Dir, "history.csv");
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static Dictionary<DateTime, Day> Load()
    {
        var days = new Dictionary<DateTime, Day>();
        foreach (var line in Files.ReadLines(CsvPath))
            if (ParseDay(line) is Day d) days[d.Date] = d;
        return days;
    }

    // Null for the header and for a damaged line: versions before 2.4.2 could cut the file short on a full disk.
    public static Day? ParseDay(string line)
    {
        var p = line.Split(',');
        return p.Length >= 5 && DateTime.TryParseExact(p[0], "yyyy-MM-dd", Inv, DateTimeStyles.None, out var date)
            && TimeSpan.TryParse(p[1], Inv, out var first) && TimeSpan.TryParse(p[2], Inv, out var last)
            && int.TryParse(p[3], Inv, out var worked) && int.TryParse(p[4], Inv, out var idle)
            ? new Day(date, date + first, date + last, TimeSpan.FromMinutes(worked), TimeSpan.FromMinutes(idle)) : null;
    }

    public static void Save(Dictionary<DateTime, Day> days)
    {
        var lines = days.Values.OrderBy(d => d.Date).Select(d => FormattableString.Invariant(
            $"{d.Date:yyyy-MM-dd},{d.First:HH:mm},{d.Last:HH:mm},{(int)d.Worked.TotalMinutes},{(int)d.Idle.TotalMinutes}"));
        Files.Save(CsvPath, string.Join(Environment.NewLine, lines.Prepend("date,first_start,last_stop,worked_min,idle_min").Append("")));
    }

    // The DB is the truth while it still has the day's first log (it may correct minutes down, e.g. idle removed).
    // Once that log is gone the DB was wiped, so only a bigger day replaces ours. Returns true if something changed.
    public static bool Merge(Dictionary<DateTime, Day> days, Day d)
    {
        if (days.TryGetValue(d.Date, out var old) && (old == d || (d.First > old.First && old.Worked > d.Worked))) return false;
        days[d.Date] = d;
        return true;
    }

    // Raw log cache: logout runs DeleteAllRecord on the tracker DB, so the day's earlier logs vanish from it.
    // We keep every log we've seen (start → live end) and union it back in. Keyed by start (ids get reseeded).
    static readonly string LogsPath = Path.Combine(Dir, "logs.csv");

    public static Dictionary<DateTime, DateTime> LoadLogs()
    {
        var logs = new Dictionary<DateTime, DateTime>();
        foreach (var line in Files.ReadLines(LogsPath))
        {
            var p = line.Split(',');
            if (p.Length == 2 && DateTime.TryParseExact(p[0], "yyyy-MM-dd HH:mm", Inv, DateTimeStyles.None, out var s)
                && DateTime.TryParseExact(p[1], "yyyy-MM-dd HH:mm", Inv, DateTimeStyles.None, out var e)) logs[s] = e;
        }
        return logs;
    }

    public static void SaveLogs(Dictionary<DateTime, DateTime> logs, DateTime keepFrom)
    {
        Files.Save(LogsPath, string.Join(Environment.NewLine, logs.Where(kv => kv.Key >= keepFrom).OrderBy(kv => kv.Key)
            .Select(kv => FormattableString.Invariant($"{kv.Key:yyyy-MM-dd HH:mm},{kv.Value:yyyy-MM-dd HH:mm}")).Append("")));
    }

    // DB rows are the truth while present (they may shrink when idle is removed). Returns true if the cache changed.
    public static bool Remember(Dictionary<DateTime, DateTime> cache, IEnumerable<Log> db, int? persistLogId, int persistMinutes)
    {
        var changed = false;
        foreach (var l in db)
        {
            var end = l.Start + Calc.Dur(l, persistLogId, persistMinutes);
            if (cache.TryGetValue(l.Start, out var old) && old == end) continue;
            cache[l.Start] = end;
            changed = true;
        }
        return changed;
    }

    public static List<Log> Union(Dictionary<DateTime, DateTime> cache, List<Log> db)
    {
        var starts = db.Select(l => l.Start).ToHashSet();
        return db.Concat(cache.Where(kv => !starts.Contains(kv.Key)).Select(kv => new Log(0, kv.Key, kv.Value))).ToList();
    }
}
