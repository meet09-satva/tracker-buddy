using System.Globalization;
using System.Text.Json;

namespace TrackerBuddy;

class Settings
{
    public int DailyMinutes { get; set; } = 8 * 60 + 30;
    public int WeeklyMinutes { get; set; } = 42 * 60 + 30;
    public Dictionary<string, int> WeekOverrides { get; set; } = new(); // Monday "yyyy-MM-dd" → required minutes
    public int HalfDayMinutes { get; set; } = 4 * 60 + 30;
    public Dictionary<string, int> DayOverrides { get; set; } = new(); // "yyyy-MM-dd" → target minutes (half day)
    public int Hotkey { get; set; } = (int)(Keys.Control | Keys.Alt | Keys.B);
    public bool IdleWarning { get; set; } = true;
    public bool OffAlert { get; set; } = true;
    public int BreakMinutes { get; set; } = 90; // suggest a break after this much non-stop work; 0 = off
    public bool WaterReminder { get; set; } = false; // a sip of water every 30 tracked minutes
    public bool MergeManual { get; set; } = false; // pull portal manual logs via the tracker's token
    public bool ShowWeeklyBar { get; set; } = true; // card row; week view (calendar icon) always available regardless
    public Dictionary<string, int> MonthOverrides { get; set; } = new(); // "yyyy-MM" → own monthly hours (dedicated developers), that month only
    public bool ShowMonthlyBar { get; set; } = false;
    public Dictionary<string, int> Flexi { get; set; } = new(); // "yyyy-MM-dd" → flexi leave minutes taken that day
    public Dictionary<string, int> PortalFlexi { get; set; } = new(); // same, from applied or approved requests on the portal; wins over Flexi
    public string Theme { get; set; } = "System"; // System / Light / Dark / Pink
    public string Look { get; set; } = "Island"; // Island (top-centre pill) / Classic (corner pill + card)
    public string IslandSlot { get; set; } = "0.5,0"; // where the island snaps: x 0/0.5/1 (left/centre/right), y 0/1 (top/bottom)
    public Dictionary<string, string> Holidays { get; set; } = new(); // "yyyy-MM-dd" → festival name, last good copy from the portal
    public bool ReadLeave { get; set; } = true; // read own leave and the company holidays from the portal
    public List<Leave> Leave { get; set; } = new(); // last good copy from the portal, so targets hold offline

    public const int FlexiMax = 120; // company rule: 2:00 of flexi leave per month

    static readonly string JsonPath = Path.Combine(History.Dir, "settings.json");

    public TimeSpan Daily() => TimeSpan.FromMinutes(DailyMinutes);

    // Day target: 0 on a weekend (unless marked a half day), a festival holiday or a full leave day, a half day for half-day leave or the
    // half-day override, else the default; minus any flexi leave taken that day.
    public TimeSpan Daily(DateTime day)
    {
        var leave = LeaveOn(day);
        var m = DaysOff.Weekday(day) && (Holidays.ContainsKey(Key(day)) || leave >= 1) ? 0
            : DayOverrides.TryGetValue(Key(day), out var o) ? o
            : !DaysOff.Weekday(day) ? 0
            : leave > 0 ? HalfDayMinutes
            : DailyMinutes;
        return TimeSpan.FromMinutes(Math.Max(0, m - FlexiOn(day)));
    }

    // 1 = full day of leave, 0.5 = half day, 0 = none. A range covers its weekdays; a lone day under 1 is a half day.
    public double LeaveOn(DateTime day)
    {
        var d = day.Date;
        var l = Leave.FirstOrDefault(x => x.From <= d && d <= x.To);
        return l == null || !DaysOff.Weekday(d) ? 0 : l.From == l.To && l.Days is > 0 and < 1 ? .5 : 1;
    }

    // Weekends, holidays and full leave days: nothing to work.
    public bool Off(DateTime day) => Daily(day) == TimeSpan.Zero;

    public bool HalfDay(DateTime day) => DayOverrides.ContainsKey(Key(day));

    // A day is a half day or a flexi day, never both. Returns false when refused.
    public bool SetHalfDay(DateTime day, bool on)
    {
        if (on && FlexiOn(day) > 0) return false;
        if (on) DayOverrides[Key(day)] = HalfDayMinutes;
        else DayOverrides.Remove(Key(day));
        return true;
    }

    public bool FlexiFromPortal(DateTime day) => PortalFlexi.ContainsKey(Key(day));

    public int FlexiOn(DateTime day) => FlexiMonth(day).GetValueOrDefault(Key(day));

    public int FlexiInMonth(DateTime day) => FlexiMonth(day).Values.Sum();

    // The month's flexi per day, 2:00 in total: the portal's days first, then days set by hand. A half day takes none.
    Dictionary<string, int> FlexiMonth(DateTime day)
    {
        var month = day.ToString("yyyy-MM-", CultureInfo.InvariantCulture);
        var left = FlexiMax;
        var used = new Dictionary<string, int>();
        foreach (var (key, minutes) in PortalFlexi.OrderBy(kv => kv.Key).Concat(Flexi.Where(kv => !PortalFlexi.ContainsKey(kv.Key)).OrderBy(kv => kv.Key)))
        {
            if (!key.StartsWith(month) || DayOverrides.ContainsKey(key)) continue;
            left -= used[key] = Math.Min(minutes, left);
        }
        return used;
    }

    // Minutes this day may still take: the month's unused allowance plus what the day already has.
    public int FlexiAvailable(DateTime day) => HalfDay(day) ? 0 : FlexiMax - FlexiInMonth(day) + FlexiOn(day);

    // 0 clears. Refused on a half day, past the month's allowance, or when the portal already has the day.
    public bool SetFlexi(DateTime day, int minutes)
    {
        if (FlexiFromPortal(day) || minutes < 0 || minutes > FlexiAvailable(day) && minutes > 0) return false;
        if (minutes == 0) Flexi.Remove(Key(day));
        else Flexi[Key(day)] = minutes;
        return true;
    }

    static IEnumerable<DateTime> MonthWeekdays(DateTime day) =>
        Enumerable.Range(1, DateTime.DaysInMonth(day.Year, day.Month)).Select(i => new DateTime(day.Year, day.Month, i)).Where(DaysOff.Weekday);

    // Every month starts from its own Mon–Fri days × the daily target, before days off.
    public static int MonthAuto(DateTime day, int dailyMinutes) => MonthWeekdays(day).Count() * dailyMinutes;

    // A copy with another daily target, for previews in the settings window.
    public Settings WithDaily(int minutes)
    {
        var copy = (Settings)MemberwiseClone();
        copy.DailyMinutes = minutes;
        return copy;
    }

    public static string MonthKey(DateTime day) => day.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    // The month's hours before days off: the person's own number for that month, else the automatic one.
    public int MonthBase(DateTime day) => MonthOverrides.TryGetValue(MonthKey(day), out var m) ? m : MonthAuto(day, DailyMinutes);

    // Monthly goal shrinks by each weekday's cut: holidays, leave, half days and flexi leave.
    public int MonthCut(DateTime day) => MonthWeekdays(day).Sum(d => DailyMinutes - (int)Daily(d).TotalMinutes);

    public TimeSpan MonthlyFor(DateTime day) => TimeSpan.FromMinutes(Math.Max(0, MonthBase(day) - MonthCut(day)));

    // An explicit week override wins; otherwise the default week shrinks by each weekday's cut.
    public TimeSpan WeeklyFor(DateTime monday)
    {
        if (WeekOverrides.TryGetValue(Key(monday), out var m)) return TimeSpan.FromMinutes(m);
        var cut = Enumerable.Range(0, 5).Sum(i => DailyMinutes - (int)Daily(monday.AddDays(i)).TotalMinutes);
        return TimeSpan.FromMinutes(WeeklyMinutes - cut);
    }

    public static string Key(DateTime monday) => monday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Describe(Keys k) => new KeysConverter().ConvertToString(k) ?? k.ToString();

    public static Settings Load()
    {
        try { return File.Exists(JsonPath) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(JsonPath)) ?? new() : new(); }
        catch (JsonException) { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(History.Dir);
        File.WriteAllText(JsonPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
