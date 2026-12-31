using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace TrackerBuddy;

// A leave request from the portal's "My Leaves" list. Days = 0.5 on a single day means a half day.
record Leave(DateTime From, DateTime To, double Days, string Type, bool Approved);

// One entry in the island's "Coming up" list.
record DayOff(DateTime From, DateTime To, string Name, bool Holiday, bool Half, bool Pending);

// Days off: the company's festival holidays and the user's own leave, both read from the portal.
static partial class DaysOff
{
    // ---- festival holidays: one per line, date anywhere in it, the rest is the name ----
    // "25 Dec 2026 Christmas", "Christmas - 25 December 2026", "2026-12-25 Christmas", "25/12/2026, Friday, Christmas"

    static readonly string[] Formats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "d-M-yyyy", "dd.MM.yyyy",
        "d MMM yyyy", "d MMMM yyyy", "MMM d yyyy", "MMMM d yyyy", "d-MMM-yyyy", "d-MMMM-yyyy"];

    public static Dictionary<string, string> ParseHolidays(string text)
    {
        var list = new Dictionary<string, string>();
        foreach (var raw in text.Split('\n'))
        {
            var m = HolidayDateRx().Match(raw);
            if (!m.Success) continue;
            var token = Regex.Replace(m.Value.Replace(",", " "), @"(\d)(st|nd|rd|th)\b", "$1", RegexOptions.IgnoreCase);
            token = Regex.Replace(token, @"\s+", " ").Trim();
            if (!DateTime.TryParseExact(token, Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) continue;
            var name = raw.Remove(m.Index, m.Length);
            name = WeekdayRx().Replace(name, " ");
            name = Regex.Replace(name, @"^[\s\-–—:,|.\t\d]+|[\s\-–—:,|.\t]+$", "");
            name = Regex.Replace(name, @"\s+", " ").Trim();
            list[Settings.Key(d)] = name.Length > 0 ? name : "Holiday";
        }
        return list;
    }

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}|\d{1,2}[/.\-]\d{1,2}[/.\-]\d{4}|\d{1,2}(?:st|nd|rd|th)?[\s\-]+[A-Za-z]{3,9}[\s,\-]+\d{4}|[A-Za-z]{3,9}\s+\d{1,2}(?:st|nd|rd|th)?,?\s+\d{4}", RegexOptions.IgnoreCase)]
    private static partial Regex HolidayDateRx();
    [GeneratedRegex(@"\b(Mon|Tue|Tues|Wed|Thu|Thur|Thurs|Fri|Sat|Sun)(day|nesday|sday|urday)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex WeekdayRx();

    // ---- own leave from the portal (same bearer token as manual logs) ----

    public static async Task<(List<Leave> Leave, Dictionary<string, int> Flexi)?> FetchLeaveAsync(DateTime today)
    {
        var years = today.Month == 12 ? new[] { today.Year, today.Year + 1 } : [today.Year]; // December: January's leave too
        var all = new List<Leave>();
        var flexi = new Dictionary<string, int>();
        foreach (var y in years)
        {
            var html = await ManualLogs.GetAsync($"/LeaveManagement/LeaveList?FillterMonth={today.Month}&FillterYear={y}&TabId=1&SortColumn=&OrderBy=");
            if (html == null) return null; // offline / token expired: keep what we had
            all.AddRange(ParseLeave(html));
            foreach (var (day, minutes) in ParseFlexi(html)) flexi[day] = minutes; // both calls can return the same rows
        }
        return (all.DistinctBy(l => (l.From, l.To, l.Type)).ToList(), flexi);
    }

    // Company holidays from the "Upcoming Holidays" table on the portal's employee dashboard. Null = couldn't read it.
    public static async Task<Dictionary<string, string>?> FetchHolidaysAsync() =>
        await ManualLogs.GetAsync("/EmployeeDashboard/EmployeeDashboard") is { } html ? ParsePortalHolidays(html) : null;

    // Empty = the portal says there are none. Null = no table, or rows whose dates we can't read (markup changed).
    // ponytail: the table was empty when this was written (2026-12-29), so the date format is a guess; dates need a year.
    public static Dictionary<string, string>? ParsePortalHolidays(string html)
    {
        var table = HolidayTableRx().Match(html);
        if (!table.Success) return null;
        var rows = LeaveRowRx().Matches(table.Value)
            .Select(r => CellRx().Matches(r.Groups[1].Value).Select(c => WebUtility.HtmlDecode(TagRx().Replace(c.Groups[1].Value, " ")).ReplaceLineEndings(" ").Trim()).ToList())
            .Where(c => c.Count >= 2).Take(100).ToList();
        var list = ParseHolidays(string.Join('\n', rows.Select(c => $"{Cap(c[0])} {Cap(c[1])}"))); // capped: one endless cell must not hang the date search
        return rows.Count > 0 && list.Count == 0 ? null : list;
        static string Cap(string x) => x.Length > 80 ? x[..80] : x;
    }

    // The portal lists upcoming days only: keep the ones already reached (this week and month still count them),
    // and take everything ahead from the portal, so a moved or removed holiday follows. An empty portal list changes
    // nothing: HR uploads the new year late, and people on 2.2.x may have pasted their own.
    public static Dictionary<string, string> MergePortal(Dictionary<string, string> old, Dictionary<string, string> fetched, DateTime today)
    {
        if (fetched.Count == 0) return old;
        var merged = old.Where(kv => string.CompareOrdinal(kv.Key, Settings.Key(today)) <= 0).ToDictionary();
        foreach (var (day, name) in fetched) merged[day] = name;
        return merged;
    }

    [GeneratedRegex("<table[^>]*id=\"UpcomingHolidays\".*?</table>", RegexOptions.Singleline)] private static partial Regex HolidayTableRx();

    // Rows: <div class="FromToDateRangeDisplay" data-from="11/12/2026 00:00:00" data-to="..."> | days | reason | type | doc | <label class="badge lblApproved">
    // OM's types: Flexy Leave, LWP, PL, Sick Leave, WFH. WFH is a normal working day; Flexy is only some
    // hours, see ParseFlexi; cancelled and rejected requests are skipped.
    public static List<Leave> ParseLeave(string html)
    {
        var list = new List<Leave>();
        foreach (Match row in LeaveRowRx().Matches(html))
        {
            var r = row.Groups[1].Value;
            var dates = RangeRx().Match(r);
            if (!dates.Success || !TryDay(dates.Groups[1].Value, out var from)) continue;
            var to = TryDay(dates.Groups[2].Value, out var t) ? t : from;
            var cells = CellRx().Matches(r).Select(m => WebUtility.HtmlDecode(TagRx().Replace(m.Groups[1].Value, " ")).Trim()).ToList();
            if (cells.Count < 6) continue;
            var type = Regex.Replace(cells[3], @"\s+", " ");
            var status = StatusRx().Match(r).Groups[1].Value;
            if (NotLeaveRx().IsMatch(type) || status is not ("Approved" or "Applied")) continue;
            double.TryParse(cells[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var days);
            list.Add(new Leave(from, to < from ? from : to, days, type, status == "Approved"));
        }
        return list;
    }

    // Applied or approved flexi leave (like other leave, it counts before approval): "yyyy-MM-dd" → minutes. The portal shows it as 0 days; the hours are only in the reason it
    // writes: "I want flexy leave on 29 December 2026 From 18:00 To 20:00 ...". Unreadable hours are skipped.
    public static Dictionary<string, int> ParseFlexi(string html)
    {
        var list = new Dictionary<string, int>();
        foreach (Match row in LeaveRowRx().Matches(html))
        {
            var r = row.Groups[1].Value;
            var dates = RangeRx().Match(r);
            if (!dates.Success || !TryDay(dates.Groups[1].Value, out var day)) continue;
            if (TryDay(dates.Groups[2].Value, out var to) && to != day) continue;
            var cells = CellRx().Matches(r).Select(m => WebUtility.HtmlDecode(TagRx().Replace(m.Groups[1].Value, " "))).ToList();
            if (cells.Count < 6 || !cells[3].Contains("flex", StringComparison.OrdinalIgnoreCase) || StatusRx().Match(r).Groups[1].Value is not ("Approved" or "Applied")) continue;
            var hours = HoursRx().Match(cells[2]);
            if (!TimeOnly.TryParse(hours.Groups[1].Value, CultureInfo.InvariantCulture, out var a)
                || !TimeOnly.TryParse(hours.Groups[2].Value, CultureInfo.InvariantCulture, out var b) || b <= a) continue;
            list[Settings.Key(day)] = list.GetValueOrDefault(Settings.Key(day)) + (int)(b - a).TotalMinutes;
        }
        return list;
    }

    static bool TryDay(string s, out DateTime d) =>
        DateTime.TryParseExact(s.Split(' ')[0], "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out d);

    [GeneratedRegex(@"\bFrom\s+(\d{1,2}:\d{2})\s+To\s+(\d{1,2}:\d{2})\b", RegexOptions.IgnoreCase)] private static partial Regex HoursRx();
    [GeneratedRegex("<tr[^>]*>(.*?)</tr>", RegexOptions.Singleline)] private static partial Regex LeaveRowRx();
    [GeneratedRegex("<td[^>]*>(.*?)</td>", RegexOptions.Singleline)] private static partial Regex CellRx();
    [GeneratedRegex("<[^>]+>")] private static partial Regex TagRx();
    [GeneratedRegex("data-from=\"([^\"]*)\"\\s+data-to=\"([^\"]*)\"")] private static partial Regex RangeRx();
    [GeneratedRegex("class=\"badge lbl(\\w+)\"")] private static partial Regex StatusRx();
    [GeneratedRegex(@"flex|\bWFH\b|work\s*from\s*home", RegexOptions.IgnoreCase)] private static partial Regex NotLeaveRx();

    // ---- the island's list ----

    public static bool Weekday(DateTime d) => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);

    // Next days off from today on, by date: holidays and leave mixed.
    public static List<DayOff> Upcoming(Settings s, DateTime today, int count)
    {
        var items = s.Holidays
            .Select(kv => (Ok: DateTime.TryParseExact(kv.Key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d), Day: d, Name: kv.Value))
            .Where(h => h.Ok && h.Day >= today.Date)
            .Select(h => new DayOff(h.Day, h.Day, h.Name, true, false, false))
            .Concat(s.Leave.Where(l => l.To >= today.Date).Select(l =>
            {
                var half = l.From == l.To && l.Days is > 0 and < 1;
                return new DayOff(l.From, l.To, half ? "Half day" : "Leave", false, half, !l.Approved);
            }));
        return items.OrderBy(i => i.From).Take(count).ToList();
    }

    public static string Until(DateTime day, DateTime today)
    {
        var n = (day.Date - today.Date).Days;
        return n <= 0 ? "today" : n == 1 ? "tomorrow" : $"in {n} days";
    }

    public static void SelfTest(Action<bool, string> check)
    {
        var h = ParseHolidays("""
            25 Dec 2026 Christmas
            New Year - 01/01/2027
            2027-01-14, Thursday, Makar Sankranti
            Holi — Monday, March 22nd, 2027
            just a heading line
            """);
        check(h.Count == 4 && h["2026-12-25"] == "Christmas" && h["2027-01-01"] == "New Year", "holiday parse basic");
        check(h["2027-01-14"] == "Makar Sankranti" && h["2027-03-22"] == "Holi", "holiday parse weekday + ordinal");

        var html = """
            <tr><td><div class="FromToDateRangeDisplay" data-from="11/12/2026 00:00:00" data-to="11/12/2026 00:00:00"></div></td><td>1</td><td><span>Family Function.</span></td><td>PL</td><td></td><td><label id="stash" class="badge lblApplied">Applied</label></td></tr>
            <tr><td><div class="FromToDateRangeDisplay" data-from="26/11/2026 00:00:00" data-to="26/11/2026 00:00:00"></div></td><td>0</td><td>flexy</td><td>Flexy Leave</td><td></td><td><label class="badge lblApproved">Approved</label></td></tr>
            <tr><td><div class="FromToDateRangeDisplay" data-from="24/09/2026 00:00:00" data-to="24/09/2026 00:00:00"></div></td><td>0.5</td><td>x</td><td>PL</td><td></td><td><label class="badge lblApproved">Approved</label></td></tr>
            <tr><td><div class="FromToDateRangeDisplay" data-from="29/06/2026 00:00:00" data-to="07/07/2026 00:00:00"></div></td><td>9</td><td>x</td><td>LWP</td><td></td><td><label class="badge lblApproved">Approved</label></td></tr>
            <tr><td><div class="FromToDateRangeDisplay" data-from="19/06/2026 00:00:00" data-to="19/06/2026 00:00:00"></div></td><td>0</td><td>x</td><td>PL</td><td></td><td><label class="badge lblCanceled">Canceled</label></td></tr>
            """;
        var leave = ParseLeave(html);
        check(leave.Count == 3 && leave[0] is { Days: 1, Type: "PL", Approved: false } && leave[0].From == new DateTime(2026, 12, 11), "leave parse applied");
        check(leave[1].Days == 0.5 && leave[2].To == new DateTime(2026, 7, 7), "leave parse half + range");

        static string Row(string type) => $"<tr><td><div class=\"FromToDateRangeDisplay\" data-from=\"14/12/2026 00:00:00\" data-to=\"18/12/2026 00:00:00\"></div></td><td>5</td><td>WFH</td><td>{type}</td><td></td><td><label class=\"badge lblApproved\">Approved</label></td></tr>";
        var wfh = new Settings { Leave = ParseLeave(Row(" WFH ") + Row("Work From Home") + Row("Flexy Leave")) };
        check(wfh.Leave.Count == 0 && wfh.WeeklyFor(new DateTime(2026, 12, 14)) == TimeSpan.FromHours(42.5) && !wfh.Off(new DateTime(2026, 12, 16)), "WFH is a working week, not leave");
        check(new[] { "PL", "LWP", "Sick Leave" }.All(t => ParseLeave(Row(t)).Count == 1) && new Settings { Leave = ParseLeave(Row("Sick Leave")) }.WeeklyFor(new DateTime(2026, 12, 14)) == TimeSpan.Zero, "real leave types still count, whatever the reason says");

        // Flexi leave: OM says 0 days, the hours are only in the reason it generates
        static string Flex(string day, string reason, string status = "Approved", string? to = null) => $"<tr><td><div class=\"FromToDateRangeDisplay\" data-from=\"{day} 00:00:00\" data-to=\"{to ?? day + " 00:00:00"}\"></div></td><td>0</td><td><span data-original-title=\"{reason}\">{reason}</span></td><td>Flexy Leave</td><td></td><td><label class=\"badge lbl{status}\">{status}</label></td></tr>";
        const string Six = "I want flexy leave on 29 December 2026 From 18:00 To 20:00 as x From 10:00 To 11:00";
        var dec29 = new DateTime(2026, 12, 29);
        var fx = new Settings { PortalFlexi = ParseFlexi(Flex("29/12/2026", Six)), Leave = ParseLeave(Flex("29/12/2026", Six)) };
        check(fx.Daily(dec29) == TimeSpan.FromHours(6.5) && fx.WeeklyFor(new DateTime(2026, 12, 28)) == TimeSpan.FromHours(40.5) && fx.MonthlyFor(dec29) == TimeSpan.FromHours(193.5), "portal flexi cuts day, week and month");
        check(!fx.Off(dec29) && Upcoming(fx, dec29, 4).Count == 0, "portal flexi is not a day off");
        check(ParseFlexi(Flex("19/11/2026", "I want flexy leave on 19 November 2026 From 18:00 To 19:00", to: "")) is { Count: 1 } nov && nov["2026-11-19"] == 60, "portal flexi without an end date");
        foreach (var bad in new[] { "", "personal", "From 20:00 To 18:00", "From 18:00 To 18:00", "From 25:00 To 26:00", "From 18:00" })
            check(ParseFlexi(Flex("29/12/2026", bad)).Count == 0, "portal flexi unreadable: " + bad);
        check(ParseFlexi(Flex("29/12/2026", Six, "Canceled") + Flex("29/12/2026", Six, "Rejected") + Flex("28/12/2026", Six, to: "29/12/2026 00:00:00") + Row("PL")).Count == 0, "cancelled, rejected and multi-day flexi never counts");
        check(new Settings { PortalFlexi = ParseFlexi(Flex("29/12/2026", Six, "Applied")) }.Daily(dec29) == TimeSpan.FromHours(6.5), "applied flexi counts before approval");
        fx.Flexi[Settings.Key(dec29)] = 60; fx.Flexi["2026-12-10"] = 60;
        check(fx.FlexiOn(dec29) == 120 && fx.FlexiInMonth(dec29) == 120 && fx.FlexiOn(new DateTime(2026, 12, 10)) == 0, "portal flexi wins, never adds up past 2:00");
        check(!fx.SetFlexi(dec29, 30) && !fx.SetFlexi(dec29, 0) && fx.FlexiAvailable(new DateTime(2026, 12, 30)) == 0, "portal flexi can't be edited by hand");
        fx.PortalFlexi = new();
        check(fx.FlexiOn(dec29) == 60 && fx.FlexiInMonth(dec29) == 120, "cancelled on the portal: back to the hand-set value");
        fx.PortalFlexi = new() { ["2026-12-01"] = 90, ["2026-12-29"] = 90 };
        check(fx.FlexiOn(dec29) == 30 && fx.FlexiInMonth(dec29) == 120, "portal flexi capped at 2:00 a month");
        fx.DayOverrides["2026-12-01"] = 270;
        check(fx.Daily(new DateTime(2026, 12, 1)) == TimeSpan.FromMinutes(270) && fx.FlexiOn(dec29) == 90, "half day keeps its own target");

        static string Portal(string rows) => $"<table><tr><td>x</td><td>01/01/2020</td></tr></table><table class=\"table\" id=\"UpcomingHolidays\"><thead><tr><th>Holiday Date</th><th>Holiday Name</th></tr></thead><tbody>{rows}</tbody></table>";
        var none = ParsePortalHolidays(Portal("<tr><td colspan=\"3\">No Upcoming Holidays!</td></tr>"));
        check(none is { Count: 0 } && ParsePortalHolidays("<html>login</html>") == null && ParsePortalHolidays(Portal("<tr><td>soon</td><td>Holi</td></tr>")) == null, "portal holidays: none / no table / unreadable");
        foreach (var date in new[] { "14/01/2027", "14-Jan-2027", "Thursday, 14 January 2027", "Jan 14, 2027", "14/01/2027 00:00:00" })
            check(ParsePortalHolidays(Portal($"<tr><td>\n {date} \n</td><td> Uttarayan &amp; Pongal </td></tr>")) is { Count: 1 } p && p["2027-01-14"] == "Uttarayan & Pongal", "portal holiday date: " + date);
        var kept = MergePortal(new() { ["2027-01-14"] = "Uttarayan", ["2027-01-26"] = "Republic Day", ["2027-03-22"] = "Holi" }, new() { ["2027-03-23"] = "Holi" }, new DateTime(2027, 1, 26));
        check(string.Join(",", kept.Keys.Order()) == "2027-01-14,2027-01-26,2027-03-23", "portal holidays: past kept, moved day follows");
        check(MergePortal(kept, new(), new DateTime(2027, 1, 1)).SequenceEqual(kept), "portal holidays: empty list keeps the old copy");
        var ps = new Settings { Holidays = kept };
        check(ps.Off(new DateTime(2027, 1, 14)) && ps.WeeklyFor(new DateTime(2027, 1, 11)) == TimeSpan.FromHours(34) && Upcoming(ps, new DateTime(2027, 1, 20), 4) is [{ Name: "Republic Day" }, { Name: "Holi" }], "portal holiday cuts day + week");

        var s = new Settings { Holidays = h, Leave = leave };
        var tue = new DateTime(2026, 12, 8);
        var up = Upcoming(s, tue, 4);
        check(up.Count == 4 && up[0] is { Name: "Leave", Pending: true } && up[1].Name == "Christmas" && up[3].Name == "Makar Sankranti", "upcoming order");
        check(Until(new DateTime(2026, 12, 11), tue) == "in 3 days" && Until(tue, tue) == "today", "until");
    }
}
