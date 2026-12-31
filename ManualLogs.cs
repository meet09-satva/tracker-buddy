using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace TrackerBuddy;

// Manual timesheet entries (added on the OM web portal) never reach the local tracker DB —
// the tracker exe only uploads logs, never downloads them. But the tracker's saved bearer token
// authenticates the portal's own grid endpoint, read-only against your own user id. We fetch that
// grid and keep only the rows flagged "M" (Manual); tracked rows are already in the local DB.
// ponytail: HTML-scrape the grid (no public API); if the portal markup changes, Parse yields nothing
//           and manual time drops out of the totals without a warning.
static partial class ManualLogs
{
    const string BaseUrl = "https://om.satvasolutions.com";
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    static string? Token()
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var k = hklm.OpenSubKey(@"Software\TimeTracker\UserKeys");
                if (k?.GetValue("AcccessToken") is string t && t.Length > 0) return t; // tracker's own typo
            }
            catch { /* try the other view */ }
        return null;
    }

    // Manual rows over [from, to]; empty = none entered. Null on any failure (no token, offline, expired login, or a
    // later page missing), so the caller keeps its last good rows. get is replaced in the self-test only.
    public static async Task<List<Work>?> RowsAsync(int userId, DateTime from, DateTime to, Func<string, Task<string?>>? get = null)
    {
        get ??= GetAsync;
        static string D(DateTime d) => d.ToString("dd MMM ,yyyy", CultureInfo.InvariantCulture); // "15 Sep ,2026"
        var range = Uri.EscapeDataString($"{D(from)} - {D(to)}");
        // The grid pages at ~100 rows, newest first: a busy month spills its oldest days onto page 2+.
        // ponytail: 20-page cap (~2000 rows) so a markup change can't loop forever.
        var rows = new List<Work>();
        for (var page = 1; page <= 20; page++)
        {
            var html = await get($"/TimeSheetManagement/ManageTimeLogs?btnSearch=Search&UserId={userId}&UserIdList={userId}&FillterDate={range}&page={page}");
            if (html == null) return null; // part of a month would undercount
            rows.AddRange(Parse(html));
            if (!HasPage(html, page + 1)) break;
        }
        return rows;
    }

    // One portal page as the logged-in tracker user. Null on no token, offline, or an error status.
    public static async Task<string?> GetAsync(string pathAndQuery)
    {
        var token = Token();
        if (string.IsNullOrEmpty(token)) return null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + pathAndQuery);
            req.Headers.TryAddWithoutValidation("Authorization", "bearer " + token);
            req.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
            var asked = req.RequestUri!.AbsolutePath;
            using var resp = await Http.SendAsync(req);
            // Expired token: the portal redirects to its login page, which would read as "no rows".
            var redirected = resp.RequestMessage?.RequestUri?.AbsolutePath != asked;
            return resp.IsSuccessStatusCode && !redirected ? await resp.Content.ReadAsStringAsync() : null;
        }
        catch { return null; } // offline / DNS / TLS: skip this cycle
    }

    // Grid rows look like: date | project | name | note | dur | dur | flag(U/I) | status [| "M"].
    // A standalone "M" cell means the row was entered manually.
    public static List<Work> Parse(string html)
    {
        var rows = new List<Work>();
        foreach (Match row in RowRx().Matches(html))
        {
            var cells = CellRx().Matches(row.Groups[1].Value)
                .Select(m => WebUtility.HtmlDecode(TagRx().Replace(m.Groups[1].Value, " ")).Replace(" ", " "))
                .Select(s => Regex.Replace(s, @"\s+", " ").Trim())
                .ToList();
            if (!cells.Any(c => c == "M")) continue; // manual flag; multi-day grid also prepends a checkbox cell
            var di = cells.FindIndex(c => DateRx().IsMatch(c));
            if (di < 0 || di + 1 >= cells.Count || !DateTime.TryParseExact(cells[di], "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;
            var dur = cells.FirstOrDefault(c => DurRx().IsMatch(c));
            if (dur == null || !TimeSpan.TryParse(dur, CultureInfo.InvariantCulture, out var t)) continue;
            rows.Add(new Work(date.Date, cells[di + 1], t)); // project cell follows the date
        }
        return rows;
    }

    public static bool HasPage(string html, int page) => Regex.IsMatch(html, $"[?&;]page={page}\""); // "&amp;page=2" - boundary so page=12 isn't page=2

    public static Dictionary<DateTime, TimeSpan> ByDay(IEnumerable<Work> rows) =>
        rows.GroupBy(r => r.Date).ToDictionary(g => g.Key, g => g.Aggregate(TimeSpan.Zero, (sum, r) => sum + r.Dur));

    [GeneratedRegex("<tr[^>]*>(.*?)</tr>", RegexOptions.Singleline)] private static partial Regex RowRx();
    [GeneratedRegex("<td[^>]*>(.*?)</td>", RegexOptions.Singleline)] private static partial Regex CellRx();
    [GeneratedRegex("<[^>]+>")] private static partial Regex TagRx();
    [GeneratedRegex(@"^\d{1,2}:\d{2}$")] private static partial Regex DurRx();
    [GeneratedRegex(@"^\d{2}/\d{2}/\d{4}$")] private static partial Regex DateRx();

    public static void SelfTest()
    {
        // One manual row (M flag, 00:40) + one tracked row (no M) → only the manual one counts.
        // Row 2 is single-day shape (date first); row 3 is multi-day shape (leading checkbox cell).
        var html = """
        <table><tbody>
        <tr><td>15/09/2026</td><td>STV: Internal</td><td>Meet P.</td><td>Meeting</td><td>01:45</td><td>01:45</td><td>U</td><td>Working</td></tr>
        <tr><td>15/09/2026</td><td>STV: Internal</td><td>Meet P.</td><td>KT with Harsh</td><td>00:40</td><td>00:40</td><td>U</td><td>Completed</td><td>M</td></tr>
        <tr><td><input type="checkbox" value="123"></td><td data-title="Date">14/09/2026</td><td>STV: Internal</td><td>Meet P.</td><td>Call</td><td>00:20</td><td>00:20</td><td>U</td><td>Done</td><td>M</td></tr>
        </tbody></table>
        """;
        var rows = Parse(html);
        if (rows.Any(r => r.Project != "STV: Internal")) throw new Exception("FAIL: manual project");
        var byDay = ByDay(rows);
        if (byDay.Count != 2) throw new Exception("FAIL: manual row count");
        if (byDay[new DateTime(2026, 9, 15)] != TimeSpan.FromMinutes(40)) throw new Exception("FAIL: manual 15th");
        if (byDay[new DateTime(2026, 9, 14)] != TimeSpan.FromMinutes(20)) throw new Exception("FAIL: manual 14th");
        if (Parse("<tr><td>nope</td></tr>").Count != 0) throw new Exception("FAIL: junk rows ignored");
        var pager = """<li><a href="/TimeSheetManagement/ManageTimeLogs?btnSearch=Search&amp;page=2">2</a></li>""";
        if (!HasPage(pager, 2) || HasPage(pager, 3) || HasPage(pager, 12)) throw new Exception("FAIL: pager");

        // A failed read (first page, or a later one) is null, never "no manual time"
        List<Work>? Read(params string?[] pages)
        {
            var i = 0;
            return RowsAsync(1, new DateTime(2026, 9, 1), new DateTime(2026, 9, 15), _ => Task.FromResult(pages[i++])).GetAwaiter().GetResult();
        }
        if (Read((string?)null) != null || Read(html + pager, null) != null) throw new Exception("FAIL: failed manual read must be null");
        if (Read("<table></table>") is not { Count: 0 } || Read(html + pager, html) is not { Count: 4 }) throw new Exception("FAIL: good manual read");
    }
}
