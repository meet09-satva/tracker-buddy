namespace TrackerBuddy;

record Log(int Id, DateTime Start, DateTime End, string? Project = null);

record Status(TimeSpan Worked, TimeSpan Left, DateTime FinishAt, TimeSpan Idle, bool Running);

record Day(DateTime Date, DateTime First, DateTime Last, TimeSpan Worked, TimeSpan Idle);

record Work(DateTime Date, string Project, TimeSpan Dur);

static class Calc
{
    public static readonly TimeSpan DefaultDaily = TimeSpan.FromMinutes(8 * 60 + 30);

    // The tracker rewrites its persist file about every 63 s while running; older than this = stopped.
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(2);

    // DB EndDateTime of the running log lags until stop; the persist file has its live minutes.
    public static TimeSpan Dur(Log l, int? persistLogId, int persistMinutes)
    {
        var db = l.End - l.Start;
        var live = l.Id == persistLogId ? TimeSpan.FromMinutes(persistMinutes) : TimeSpan.Zero;
        return db > live ? db : live;
    }

    // manual = portal-entered time for this day (not in the local DB); it counts as worked and fills gaps.
    public static Status Compute(IReadOnlyList<Log> logs, int? persistLogId, int persistMinutes, bool running, DateTime now, TimeSpan target, TimeSpan manual = default)
    {
        var worked = manual;
        foreach (var l in logs) worked += Dur(l, persistLogId, persistMinutes);
        var left = worked >= target ? TimeSpan.Zero : target - worked;
        var idle = logs.Count == 0 ? TimeSpan.Zero : now - logs.Min(l => l.Start) - worked;
        if (idle < TimeSpan.Zero) idle = TimeSpan.Zero;
        return new Status(worked, left, now + left, idle, running);
    }

    // One day's history row; idle = gaps between first start and last stop.
    public static Day Summarize(IReadOnlyList<Log> logs, int? persistLogId, int persistMinutes)
    {
        var worked = TimeSpan.Zero;
        var last = DateTime.MinValue;
        foreach (var l in logs)
        {
            var d = Dur(l, persistLogId, persistMinutes);
            worked += d;
            if (l.Start + d > last) last = l.Start + d;
        }
        var first = logs.Min(l => l.Start);
        var idle = last - first - worked;
        return new Day(first.Date, first, last, worked, idle < TimeSpan.Zero ? TimeSpan.Zero : idle);
    }

    // The tracker writes a time slot every 10 min while a log runs. If the PC sleeps mid-log, the log's end
    // can be stamped days later (seen: Oct 16 18:46 → Oct 21 09:33, portal 00:10). So a log ends no later than
    // its first unbroken run of slots; no break in the slots = trust the DB end.
    // A gap alone is fine: the tracker normally saves End = Start + counted seconds, so sleep is already left out.
    // Only a log longer than all its slots can cover (plus one slot of slack) has a bad end.
    public static DateTime SlotCap(DateTime start, DateTime end, IReadOnlyList<TimeSpan> slots)
    {
        var step = TimeSpan.FromMinutes(10);
        if (end - start <= (slots.Count + 1) * step) return end;
        for (var i = 1; i < slots.Count; i++)
            if ((slots[i] - slots[i - 1] + TimeSpan.FromDays(1)).Ticks % TimeSpan.TicksPerDay != step.Ticks)
            {
                var cap = start.Date + slots[0] + i * step;
                return cap < end ? cap : end;
            }
        return end;
    }

    // Hours a day still needed for the monthly goal: what was left this morning spread over the weekdays from
    // today to month end. Uses time before today, so the number stays put while you work. Null = no weekdays left.
    // Mon–Fri, minus days off (holidays, full leave) when the caller passes them.
    public static TimeSpan? NeedPerDay(TimeSpan required, TimeSpan workedBeforeToday, DateTime today, Func<DateTime, bool>? off = null)
    {
        var days = Enumerable.Range(0, MonthStart(today).AddMonths(1).Subtract(today.Date).Days).Select(i => today.Date.AddDays(i))
            .Count(d => DaysOff.Weekday(d) && off?.Invoke(d) != true);
        if (days == 0) return null;
        var left = required - workedBeforeToday;
        return left > TimeSpan.Zero ? left / days : TimeSpan.Zero;
    }

    // Behind on the week: what today must reach so the week still completes by Friday. The hours left this morning are
    // shared over the remaining weekdays by each day's own target, so holidays and leave get none and half days half.
    // Null = on track (under 5 min extra), nothing planned today, or more than 16 h, which nobody can catch up.
    public static TimeSpan? CatchUp(TimeSpan required, TimeSpan workedBeforeToday, DateTime today, Func<DateTime, TimeSpan> target)
    {
        var plan = Enumerable.Range(0, 7).Select(i => today.Date.AddDays(i))
            .TakeWhile(d => d < Monday(today).AddDays(5)).Aggregate(TimeSpan.Zero, (sum, d) => sum + target(d));
        var mine = target(today);
        if (plan <= TimeSpan.Zero || mine <= TimeSpan.Zero) return null;
        var need = (required - workedBeforeToday) * (mine / plan);
        return need >= mine + TimeSpan.FromMinutes(5) && need <= TimeSpan.FromHours(16) ? need : null;
    }

    public static DateTime Monday(DateTime d) => d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    public static TimeSpan WeekWorked(IEnumerable<Day> days, DateTime monday) =>
        days.Where(d => d.Date >= monday && d.Date < monday.AddDays(7)).Aggregate(TimeSpan.Zero, (sum, d) => sum + d.Worked);

    public static DateTime MonthStart(DateTime t) => new(t.Year, t.Month, 1);

    public static TimeSpan MonthWorked(IEnumerable<Day> days, DateTime first) =>
        days.Where(d => d.Date >= first && d.Date < first.AddMonths(1)).Aggregate(TimeSpan.Zero, (sum, d) => sum + d.Worked);

    // Tracker 2.7 hard-codes this (DashBoard.Idle_Timer_Tick: GetIdleTime() > 600000).
    public static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan WarnAt = IdleLimit - TimeSpan.FromMinutes(2);

    // Persist Minutes runs fast (the tracker bumps it every 59 ticks), so time the running log by the clock instead,
    // like the tracker's own Start + Seconds. On idle stop the tracker ends the log where idle began, so whole idle
    // minutes are left out while running; they come back if input returns before the limit.
    // Not running: keep persist minutes (the tracker adds them to the log on its next launch).
    public static int LiveMinutes(int persistMinutes, TimeSpan? runningFor, TimeSpan idle) =>
        runningFor is TimeSpan r ? Math.Max(0, (int)r.TotalMinutes - (int)idle.TotalMinutes) : persistMinutes;

    public static string Hm(TimeSpan t) => $"{(int)t.TotalHours}:{t.Minutes:00}";

    public static string Signed(TimeSpan t) => (t < TimeSpan.Zero ? "−" : "+") + Hm(t.Duration());

    public static void SelfTest()
    {
        DateTime T(int h, int m) => new(2026, 9, 11, h, m, 0);
        TimeSpan Min(int m) => TimeSpan.FromMinutes(m);
        var today = new List<Log> { new(1, T(10, 3), T(10, 3)), new(2, T(10, 7), T(10, 38)), new(3, T(11, 4), T(11, 4)) };

        // Running: 0 + 31 + 39 live minutes = 70
        var s = Compute(today, 3, 39, true, T(11, 45), DefaultDaily);
        Check(s.Worked == Min(70), "worked");
        Check(s.Left == Min(440), "left");
        Check(s.FinishAt == T(19, 5), "finish");
        Check(s.Idle == Min(32), "idle"); // 102 min span - 70 worked
        Check(Compute(today, 3, 39, true, T(11, 45), Min(480)).FinishAt == T(18, 35), "custom daily target");

        // Manual portal minutes add to worked (fills a gap, so idle shrinks; clamped at zero)
        var man = Compute(today, 3, 39, true, T(11, 45), DefaultDaily, Min(40));
        Check(man.Worked == Min(110) && man.Left == Min(400) && man.Idle == TimeSpan.Zero, "manual merge");

        // History row: last activity 11:43 (11:04 + 39 live), 100 min span - 70 worked
        var day = Summarize(today, 3, 39);
        Check(day.First == T(10, 3) && day.Last == T(11, 43) && day.Worked == Min(70) && day.Idle == Min(30), "summary");

        // DB rows win while the day's first log is still there; a wipe (first log gone) never shrinks history
        var h = new Dictionary<DateTime, Day>();
        Check(History.Merge(h, day), "merge new");
        Check(History.Merge(h, day with { Worked = Min(65) }) && h[day.Date].Worked == Min(65), "merge takes db correction");
        Check(!History.Merge(h, day with { First = T(11, 4), Worked = Min(39) }) && h[day.Date].Worked == Min(65), "merge survives wipe");

        // Logout wipes the DB (Settings.btnLogout_Click → DeleteAllRecord); cached logs keep the morning.
        // Cached-only rows get Id 0 so they never pick up the new running log's persist minutes.
        var cache = new Dictionary<DateTime, DateTime>();
        History.Remember(cache, today, 3, 39);
        Check(cache[T(11, 4)] == T(11, 43), "cache stores live end");
        var afterLogin = new List<Log> { new(3, T(13, 0), T(13, 0)) }; // reseeded id collides with an old one
        var merged = History.Union(cache, afterLogin);
        Check(merged.Count == 4 && merged.Single(l => l.Start == T(11, 4)).Id == 0, "union keeps wiped logs");
        Check(Compute(merged, 3, 20, true, T(13, 20), DefaultDaily).Worked == Min(90), "morning + afternoon"); // 70 + 20
        Check(History.Union(cache, today).Count == 3, "db row wins over cache");

        // Week: Mon Sep 7 .. Sun Sep 13; the Sunday before must not count
        var mon = new DateTime(2026, 9, 7);
        Check(Monday(T(10, 0)) == mon && Monday(mon) == mon && Monday(new DateTime(2026, 9, 13, 23, 0, 0)) == mon, "monday");
        var week = new[] { day, day with { Date = mon, Worked = Min(480) }, day with { Date = mon.AddDays(-1), Worked = Min(300) } };
        Check(WeekWorked(week, mon) == Min(550), "week worked");
        // Mon Oct 26 → Fri Oct 30 = 5 weekdays; Sat Oct 31 has none left
        Check(NeedPerDay(Min(160 * 60), Min(130 * 60), new DateTime(2026, 10, 26)) == Min(6 * 60), "need per day");
        Check(NeedPerDay(Min(160 * 60), Min(170 * 60), new DateTime(2026, 10, 26)) == TimeSpan.Zero, "goal met");
        Check(NeedPerDay(Min(160 * 60), Min(0), new DateTime(2026, 10, 31)) == null, "no weekdays left");
        TimeSpan S(int h, int m) => new(h, m, 0);
        var slept = new DateTime(2026, 10, 16, 18, 46, 0);
        Check(SlotCap(slept, new DateTime(2026, 10, 21, 9, 33, 0), [S(18, 40), S(18, 50), S(9, 10), S(9, 20)]) == slept.Date + S(19, 0), "slot gap caps log");
        Check(SlotCap(T(10, 3), T(11, 0), [S(10, 0), S(10, 10), S(10, 20), S(10, 30), S(10, 40), S(10, 50)]) == T(11, 0), "unbroken slots keep end");
        Check(SlotCap(T(10, 3), T(10, 30), [S(10, 0), S(10, 10), S(10, 20), S(10, 30), S(11, 50)]) == T(10, 30), "late gap keeps earlier end");
        // 1 h worked, 1:30 asleep, 1 h worked in one log: the tracker saves 2:00, keep all of it
        Check(SlotCap(T(10, 0), T(12, 0), [S(10, 0), S(10, 10), S(10, 20), S(10, 30), S(10, 40), S(10, 50), S(12, 30), S(12, 40), S(12, 50), S(13, 0), S(13, 10), S(13, 20)]) == T(12, 0), "sleep gap keeps counted time");
        Check(SlotCap(slept, slept.AddHours(6), [S(23, 50), S(0, 0), S(0, 10)]) == slept.AddHours(6), "midnight wrap is unbroken");
        var aug = day with { Date = new DateTime(2026, 8, 31), Worked = Min(100) };
        Check(MonthWorked([.. week, aug], MonthStart(T(10, 0))) == Min(850), "month worked"); // Aug 31 excluded

        // Per-week override of required hours
        var st = new Settings();
        st.WeekOverrides[Settings.Key(mon)] = 40 * 60;
        Check(st.WeeklyFor(mon) == Min(2400) && st.WeeklyFor(mon.AddDays(7)) == Min(2550), "week override");

        // Half day: 4:30 target, default week shrinks by the cut, explicit week override untouched
        st.SetHalfDay(mon.AddDays(8), true);
        Check(st.Daily(mon.AddDays(8)) == Min(270) && st.Daily(mon.AddDays(9)) == Min(510), "half day target");
        Check(st.WeeklyFor(mon.AddDays(7)) == Min(2310), "half day week");
        st.SetHalfDay(mon.AddDays(1), true);
        Check(st.WeeklyFor(mon) == Min(2400), "half day keeps week override");

        // Flexi leave: 2:00 a month, cuts the day, week and month targets; never on a half day
        var fl = new Settings();
        var nov2 = new DateTime(2026, 11, 2);
        Check(fl.SetFlexi(nov2, 45) && fl.Daily(nov2) == Min(465) && fl.WeeklyFor(nov2) == Min(2505), "flexi cuts day + week");
        Check(fl.MonthlyFor(nov2) == Min(21 * 510 - 45) && fl.FlexiAvailable(nov2.AddDays(1)) == 75, "flexi month");
        Check(!fl.SetFlexi(nov2.AddDays(1), 90) && fl.SetFlexi(nov2.AddDays(1), 75), "flexi capped at 2:00");
        Check(fl.SetFlexi(nov2, 30) && fl.FlexiInMonth(nov2) == 105, "flexi change own day");
        Check(fl.SetFlexi(new DateTime(2026, 12, 1), 120), "flexi resets next month");
        Check(!fl.SetHalfDay(nov2, true) && !fl.HalfDay(nov2), "no half day on flexi day");
        Check(fl.SetHalfDay(nov2.AddDays(2), true) && !fl.SetFlexi(nov2.AddDays(2), 15) && fl.FlexiAvailable(nov2.AddDays(2)) == 0, "no flexi on half day");
        Check(fl.SetFlexi(nov2, 0) && fl.FlexiOn(nov2) == 0 && fl.Daily(nov2) == Min(510), "flexi removed");

        // After stop the DB end is updated; must not double count with the persist minutes
        today[2] = new(3, T(11, 4), T(11, 43));
        Check(Compute(today, 3, 39, false, T(12, 0), DefaultDaily).Worked == Min(70), "no double count");

        // Target reached
        var done = Compute([new(9, T(9, 0), T(18, 0))], null, 0, false, T(18, 5), DefaultDaily);
        Check(done.Left == TimeSpan.Zero && done.FinishAt == T(18, 5), "done");

        // Nothing yet
        var none = Compute([], null, 0, false, T(9, 0), DefaultDaily);
        Check(none.Worked == TimeSpan.Zero && none.Idle == TimeSpan.Zero && none.Left == DefaultDaily, "empty");

        // Idle minutes while running are not counted (tracker removes them on idle stop)
        // Running log timed by the clock: 16:46 → 19:21:35 is 155 min though persist said 158 (log 11520, 2026-09-14)
        var ranFor = new DateTime(2026, 9, 14, 19, 21, 35) - new DateTime(2026, 9, 14, 16, 46, 0);
        Check(LiveMinutes(158, ranFor, TimeSpan.FromSeconds(20)) == 155, "clock not persist");
        Check(LiveMinutes(99, Min(49), TimeSpan.FromSeconds(9 * 60 + 40)) == 40, "live minus idle");
        Check(LiveMinutes(99, Min(3), Min(9)) == 0 && LiveMinutes(49, null, Min(9)) == 49, "live clamp / stopped");
        Check(WarnAt == Min(8), "warn at");
        Check(Signed(Min(-65)) == "−1:05" && Signed(Min(12)) == "+0:12" && Hm(Min(2550)) == "42:30", "format");

        // Days off: a holiday or full leave day zeroes the day and cuts week + month; half-day leave is a half day
        var off = new Settings { Holidays = new() { ["2026-12-25"] = "Christmas", ["2026-12-26"] = "Sat holiday" } };
        off.Leave.Add(new Leave(new DateTime(2026, 12, 11), new DateTime(2026, 12, 11), 1, "PL", false));
        off.Leave.Add(new Leave(new DateTime(2026, 12, 24), new DateTime(2026, 12, 24), .5, "PL", true));
        var dec7 = new DateTime(2026, 12, 7);
        Check(off.Daily(new DateTime(2026, 12, 25)) == TimeSpan.Zero && off.Daily(new DateTime(2026, 12, 11)) == TimeSpan.Zero, "day off zero");
        Check(off.Daily(new DateTime(2026, 12, 24)) == Min(270) && off.Daily(new DateTime(2026, 12, 26)) == TimeSpan.Zero, "half leave; weekend holiday");

        // Weekends have no target and never change the week; a Saturday marked as a half day has one
        var we = new Settings();
        var (sat, sun) = (new DateTime(2027, 1, 2), new DateTime(2027, 1, 3));
        Check(we.Off(sat) && we.Off(sun) && !we.Off(sat.AddDays(-1)) && !we.Off(sun.AddDays(1)), "weekend has no target");
        Check(we.WeeklyFor(new DateTime(2026, 12, 28)) == Min(2550) && we.MonthlyFor(sat) == Min(21 * 510), "weekend leaves week and month alone");
        Check(Compute([], null, 0, false, sat.AddHours(10), we.Daily(sat)).Left == TimeSpan.Zero, "weekend: nothing left, so no tracker-off alert");
        Check(we.SetHalfDay(sat, true) && we.Daily(sat) == Min(270) && we.WeeklyFor(new DateTime(2026, 12, 28)) == Min(2550), "working Saturday half day");
        Check(off.WeeklyFor(dec7) == Min(2040) && off.WeeklyFor(dec7.AddDays(14)) == Min(2550 - 510 - 240), "week cut by days off");
        Check(off.MonthlyFor(dec7) == Min(23 * 510 - 510 - 510 - 240), "month cut by days off");

        // Monthly goal: Mon–Fri days × daily target, new every 1st; an own number (dedicated developers) counts for its month only
        var mo = new Settings();
        foreach (var (y, m, hrs) in new[] { (2026, 12, 195.5), (2027, 1, 178.5), (2027, 2, 170.0), (2027, 3, 195.5), (2028, 2, 178.5) })
            Check(mo.MonthlyFor(new DateTime(y, m, 1)) == TimeSpan.FromHours(hrs) && mo.MonthlyFor(new DateTime(y, m, 28)) == TimeSpan.FromHours(hrs), $"month auto {y}-{m}");
        mo.MonthOverrides[Settings.MonthKey(new DateTime(2027, 1, 15))] = 160 * 60;
        Check(mo.MonthlyFor(new DateTime(2027, 1, 1)) == Min(9600) && mo.MonthlyFor(new DateTime(2027, 1, 31)) == Min(9600), "own month hours");
        Check(mo.MonthlyFor(new DateTime(2027, 2, 1)) == TimeSpan.FromHours(170) && mo.MonthlyFor(new DateTime(2026, 12, 31)) == TimeSpan.FromHours(195.5) && mo.MonthlyFor(new DateTime(2028, 1, 3)) == TimeSpan.FromHours(178.5), "automatic again on the 1st");
        mo.Leave.Add(new Leave(new DateTime(2027, 1, 28), new DateTime(2027, 2, 2), 4, "PL", false)); // Thu–Tue: 2 weekdays in each month
        Check(mo.MonthlyFor(new DateTime(2027, 1, 1)) == Min(9600 - 1020) && mo.MonthlyFor(new DateTime(2027, 2, 1)) == Min(20 * 510 - 1020), "leave over the 1st lowers both months");
        mo.DailyMinutes = 480;
        Check(mo.MonthlyFor(new DateTime(2027, 3, 1)) == TimeSpan.FromHours(184), "month follows the daily target");
        var old = System.Text.Json.JsonSerializer.Deserialize<Settings>("{\"MonthlyMinutes\":9600,\"ShowMonthlyBar\":true}")!;
        Check(old.ShowMonthlyBar && old.MonthlyFor(new DateTime(2027, 1, 1)) == TimeSpan.FromHours(178.5), "old fixed goal is dropped, bar stays on");
        Check(SettingsForm.StepTo(10710, -1, 60) == 10680 && SettingsForm.StepTo(10710, 1, 60) == 10740 && SettingsForm.StepTo(9600, -1, 60) == 9540 && SettingsForm.StepTo(9600, 1, 60) == 9660, "stepper lands on whole steps");
        Check(SettingsForm.DailyHint(510, 2550) == null && SettingsForm.DailyHint(450, 2250) == null && SettingsForm.DailyHint(505, 2520) == null, "daily hint: matching week stays quiet");
        Check(SettingsForm.DailyHint(450, 2550) == "5 days = 37:30, default week 42:30" && SettingsForm.DailyHint(510, 2400) == "5 days = 42:30, default week 40:00", "daily hint: mismatch");
        Check(NeedPerDay(Min(600), TimeSpan.Zero, new DateTime(2026, 12, 21), off.Off) == Min(75), "need per day skips days off"); // 21–31 Dec: 9 weekdays minus the 25th

        // Week catch-up. Mon 21 Dec 2026: Thu 24 = half-day leave, Fri 25 = Christmas, so the week is 30:00
        TimeSpan? Up(Settings x, DateTime d, int before) => CatchUp(x.WeeklyFor(Monday(d)), Min(before), d, x.Daily) is TimeSpan u ? Min((int)u.TotalMinutes) : null;
        var (tue, wed) = (new DateTime(2026, 12, 22), new DateTime(2026, 12, 23));
        Check(Up(off, tue, 510) == null, "catch-up: on track");
        Check(Up(off, tue, 381) == Min(561), "catch-up: 2:09 behind over Tue 8:30, Wed 8:30, Thu 4:30 = 9:21 today");
        Check(Up(off, wed, 900) == Min(588), "catch-up: 2:00 behind, holiday gets no share"); // 900 left × 510 / 780
        Check(Up(off, new DateTime(2026, 12, 24), 1500) == Min(300), "catch-up: half day takes the rest"); // 1800 − 1500
        Check(Up(off, new DateTime(2026, 12, 25), 1500) == null && Up(off, new DateTime(2026, 12, 26), 0) == null, "catch-up: none on a day off or weekend");
        var plain = new Settings();
        Check(Up(plain, new DateTime(2026, 12, 17), 3 * 480) == Min(555), "catch-up: 1:30 behind on Thursday = 9:15 today");
        Check(Up(plain, new DateTime(2026, 12, 18), 4 * 510 - 4) == null && Up(plain, new DateTime(2026, 12, 18), 0) == null, "catch-up: 4 min or impossible stays quiet");
        plain.SetFlexi(new DateTime(2026, 12, 18), 60);
        Check(Up(plain, new DateTime(2026, 12, 18), 4 * 510) == null, "catch-up: flexi leave is not a debt");

        BreakClock.SelfTest(Check);
        WaterClock.SelfTest(Check);
        DaysOff.SelfTest(Check);

        ManualLogs.SelfTest();
        Files.SelfTest(Check);
        Check(History.ParseDay("2026-09-11,10:03,11:43,70,30") == day, "history line");
        Check(History.ParseDay("2026-09-11,10:03,11:43,70,") == null && History.ParseDay("2026-09-11,10:0") == null
            && History.ParseDay("date,first_start,last_stop,worked_min,idle_min") == null, "damaged history line is skipped");
        Island.SelfTest(Check);
    }

    public static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception("FAIL: " + name);
    }
}
