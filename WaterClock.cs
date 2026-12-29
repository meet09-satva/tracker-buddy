namespace TrackerBuddy;

// Decides when to suggest a sip of water: every 30 minutes of tracked time, breaks or not. We found no WHO
// interval; our estimate: about 2 L of drinks over a waking day is 100-125 ml an hour, so a few sips each half hour.
// 30 minutes with the tracker off or the PC asleep (lunch, overnight) starts the count again.
class WaterClock
{
    static readonly TimeSpan Every = TimeSpan.FromMinutes(30), Near = TimeSpan.FromMinutes(20);
    static readonly TimeSpan Fresh = TimeSpan.FromMinutes(30), Gap = TimeSpan.FromMinutes(1), AtDesk = TimeSpan.FromMinutes(1);
    DateTime? lastRun;
    TimeSpan run;

    // Call every few seconds; true = remind now. quiet = not now: the reminder waits, it isn't lost.
    public bool Tick(DateTime now, bool running, TimeSpan idle, bool on, Func<bool> quiet)
    {
        if (running)
        {
            var gap = now - lastRun ?? TimeSpan.Zero;
            run = gap >= Fresh ? TimeSpan.Zero : gap > TimeSpan.Zero && gap < Gap ? run + gap : run; // negative = clock set back
            lastRun = now;
        }
        if (!on) run = TimeSpan.Zero; // switched on later: a full interval first
        if (!running || run < Every || idle >= AtDesk || quiet()) return false;
        run = TimeSpan.Zero;
        return true;
    }

    // A break reminder is showing now: true if water is due within 10 minutes too, so one message covers both.
    public bool JoinBreak()
    {
        if (run < Near) return false;
        run = TimeSpan.Zero;
        return true;
    }

    public static void SelfTest(Action<bool, string> check)
    {
        static string Run(int minutes, bool on = true, Func<double, bool>? running = null, Func<double, double>? idle = null, Func<double, bool>? quiet = null, Func<double, bool>? asleep = null, int joinAt = -1)
        {
            var c = new WaterClock();
            var said = new List<string>();
            for (var s = 0; s <= minutes * 60; s += 5)
            {
                var m = s / 60.0;
                if (asleep?.Invoke(m) == true) continue;
                if (c.Tick(new DateTime(2026, 12, 29, 10, 0, 0).AddSeconds(s), running?.Invoke(m) ?? true, TimeSpan.FromMinutes(idle?.Invoke(m) ?? 0), on, () => quiet?.Invoke(m) == true)) said.Add($"{(int)m}");
                if (s == joinAt * 60 && c.JoinBreak()) said.Add($"{(int)m}+break");
            }
            return string.Join(" ", said);
        }
        check(Run(100) == "30 60 90" && Run(100, on: false) == "", "water: every 30 min, off");
        check(Run(100, idle: m => m is >= 40 and < 46 ? m - 40 : 0) == "30 60 90", "water: a short break doesn't reset it");
        check(Run(60, running: m => m is < 10 or >= 20) == "40", "water: 10 min off is not counted");
        check(Run(100, running: m => m is < 20 or >= 55) == "85", "water: lunch starts it again");
        check(Run(100, asleep: m => m is > 20 and < 55) == "85", "water: PC sleep starts it again");
        check(Run(50, quiet: m => m < 40) == "40" && Run(50, idle: m => m is >= 28 and < 33 ? m - 27 : 0) == "33", "water: waits for full screen / until you're back");
        check(Run(60, joinAt: 25) == "25+break 55" && Run(40, joinAt: 15) == "30", "water: joins a break reminder only when nearly due");
        check(Run(100, running: _ => false) == "", "water: tracker off, no reminder");
    }
}
