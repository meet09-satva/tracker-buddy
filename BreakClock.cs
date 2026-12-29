namespace TrackerBuddy;

// Decides when to suggest a break: after `limit` minutes of tracked work without a real break, once more 30 minutes
// later, then quiet until the next break. A break = 5 minutes without input, the tracker off for 5 minutes, or the
// PC asleep (no ticks for 5 minutes).
class BreakClock
{
    static readonly TimeSpan Break = TimeSpan.FromMinutes(5), Again = TimeSpan.FromMinutes(30), AtDesk = TimeSpan.FromMinutes(1);
    DateTime? since, offSince, lastTick;
    DateTime next;
    int said;

    // Call every few seconds. Returns the minutes worked non-stop when it's time to suggest a break, else null.
    // limit 0 = off. quiet = not now (full-screen app, daily target nearly done): the suggestion waits, it isn't lost.
    public int? Tick(DateTime now, bool running, TimeSpan idle, int limit, Func<bool> quiet)
    {
        var slept = now - lastTick >= Break;
        lastTick = now;
        offSince = running ? null : offSince ?? now - Calc.StaleAfter; // "not running" shows up that long after the stop
        if (slept || idle >= Break || now - offSince >= Break) since = null;
        if (since is not DateTime start)
        {
            if (running && idle < Break) (since, said) = (now, 0);
            return null;
        }
        var due = said == 0 ? start.AddMinutes(limit) : next;
        if (limit <= 0 || !running || said >= 2 || now < due || idle >= AtDesk || quiet()) return null;
        said++;
        next = now + Again;
        return (int)(now - start).TotalMinutes;
    }

    public static void SelfTest(Action<bool, string> check)
    {
        var t0 = new DateTime(2026, 12, 29, 10, 0, 0);
        // Ticks every 5 s for `minutes`; returns "minute offset:minutes said" for each nudge.
        static string Run(int minutes, int limit, DateTime t0, Func<double, bool>? running = null, Func<double, double>? idle = null, Func<double, bool>? quiet = null, Func<double, bool>? asleep = null)
        {
            var c = new BreakClock();
            var said = new List<string>();
            for (var s = 0; s <= minutes * 60; s += 5)
            {
                var m = s / 60.0;
                if (asleep?.Invoke(m) == true) continue;
                if (c.Tick(t0.AddSeconds(s), running?.Invoke(m) ?? true, TimeSpan.FromMinutes(idle?.Invoke(m) ?? 0), limit, () => quiet?.Invoke(m) == true) is int n)
                    said.Add($"{(int)m}:{n}");
            }
            return string.Join(" ", said);
        }
        static double Away(double m, double from, double to) => m >= from && m < to ? m - from : 0;

        check(Run(300, 90, t0) == "90:90 120:120", "break: at 90, once more at 120, then quiet");
        check(Run(300, 60, t0) == "60:60 90:90" && Run(300, 0, t0) == "", "break: 60 min limit, off");
        check(Run(200, 90, t0, idle: m => Away(m, 95, 101)) == "90:90 191:90", "break: 6 min away starts over");
        check(Run(100, 90, t0, idle: m => Away(m, 40, 44)) == "90:90", "break: 4 min away is not a break");
        check(Run(100, 90, t0, idle: m => Away(m, 89, 92)) == "92:92", "break: waits until you're back at the desk");
        check(Run(140, 90, t0, running: m => m is < 42 or >= 46) == "136:90", "break: tracker off long enough starts over");
        check(Run(100, 90, t0, running: m => m is < 42 or >= 44) == "90:90", "break: short stop keeps counting");
        check(Run(150, 90, t0, asleep: m => m is > 30 and < 50) == "140:90", "break: PC sleep is a break");
        check(Run(200, 90, t0, quiet: m => m is >= 80 and < 100) == "100:100 130:130", "break: full screen only delays it");
        check(Run(300, 90, t0, running: _ => false) == "", "break: tracker off, no nudge");
    }
}
