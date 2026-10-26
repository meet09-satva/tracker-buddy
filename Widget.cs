using System.Drawing.Drawing2D;
using System.Media;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;

namespace TrackerBuddy;

class Widget : Form
{
    const string TrackerDir = @"C:\Program Files (x86)\Satva\TimeTracker";
    const string ConnStr = @"Server=(localdb)\MSSQLLocalDB;Database=Time_Tracker;Integrated Security=true;Encrypt=false;Connect Timeout=10;Application Name=TrackerBuddy";
    const int W = 310, PillH = 38, CardH = 172, WeekRowH = 38, P = 14;

    public static readonly Icon AppIcon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application;

    static readonly Color Bg = Color.FromArgb(28, 28, 32), Border = Color.FromArgb(64, 64, 72), Fg = Color.FromArgb(242, 242, 246),
        Sub = Color.FromArgb(158, 158, 170), Faint = Color.FromArgb(105, 105, 115), Track = Color.FromArgb(54, 54, 62),
        Green = Color.FromArgb(108, 203, 95), Orange = Color.FromArgb(255, 170, 68), Red = Color.FromArgb(255, 99, 99),
        Blue = Color.FromArgb(96, 205, 255), Accent = Color.FromArgb(0, 183, 195), Purple = Color.FromArgb(167, 139, 250);

    static readonly string IconFamily = Has("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    static readonly Font Small = Ui(9f), Body = Ui(10f), Bold = Ui(10f, FontStyle.Bold), Big = Ui(22f, FontStyle.Bold, display: true),
        Icons = new(IconFamily, 12f), SmallIcons = new(IconFamily, 9f);

    static Font Ui(float size, FontStyle style = FontStyle.Regular, bool display = false)
    {
        var family = display ? "Segoe UI Variable Display" : "Segoe UI Variable Text";
        return new Font(Has(family) ? family : "Segoe UI", size, style);
    }

    static bool Has(string family) => FontFamily.Families.Any(f => f.Name == family);

    readonly NotifyIcon tray = new() { Visible = true, Text = "Tracker Buddy" };
    readonly ContextMenuStrip menu = new();
    readonly ToolStripMenuItem toggleItem = new("Show / Hide");
    readonly System.Windows.Forms.Timer timer = new() { Interval = 30_000 }, idleTimer = new() { Interval = 5_000 },
        updateTimer = new() { Interval = 6 * 60 * 60 * 1000 };
    readonly Settings settings = Settings.Load();
    Status? last;
    TimeSpan weekWorked, monthWorked, manualToday;
    Dictionary<DateTime, TimeSpan> manual = new();
    List<Work> manualRows = new();
    int? liveUserId, liveLogId; // last Refresh_'s persist ids + live minutes, for the project breakdown
    int liveMinutes;
    DateTime manualAt;
    bool manualBusy;
    // Manual logs change rarely (a user adds a few a day), so poll the portal gently. Startup, toggling
    // the setting on, and the tray Refresh each fetch immediately (they leave manualAt unset).
    static readonly TimeSpan ManualEvery = TimeSpan.FromMinutes(30);
    string? warn, error;
    bool idleWarned, wasRunning, warned, doneAlerted, expanded, dragged, settingsOpen;
    DateTime alertDay;
    int idleMin; // whole idle minutes the last Refresh_ subtracted from the running log
    DateTime? offAlertAt, offSince;
    Point dragFrom;
    Rectangle gearRect, weekRect;
    WeekForm? week;

    public Widget()
    {
        FormBorderStyle = FormBorderStyle.None;
        TopMost = true;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        BackColor = Bg;
        Icon = AppIcon;
        StartPosition = FormStartPosition.Manual;
        var wa = Screen.PrimaryScreen!.WorkingArea;
        Bounds = new Rectangle(wa.Right - W - 12, wa.Bottom - PillH - 12, W, PillH);

        tray.Icon = new Icon(AppIcon, SystemInformation.SmallIconSize);
        toggleItem.Click += (_, _) => ToggleVisible();
        menu.Items.Add(new ToolStripMenuItem($"Tracker Buddy {Updater.Version}") { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Week view", null, (_, _) => OpenWeek());
        menu.Items.Add("Settings…", null, (_, _) => OpenSettings());
        menu.Items.Add(toggleItem);
        var halfItem = new ToolStripMenuItem("Half day today") { CheckOnClick = true };
        halfItem.Click += (_, _) => { settings.SetHalfDay(DateTime.Today, halfItem.Checked); settings.Save(); Refresh_(); };
        menu.Opening += (_, _) => halfItem.Checked = settings.HalfDay(DateTime.Today);
        menu.Items.Add(halfItem);
        menu.Items.Add("Refresh", null, (_, _) => { manualAt = default; Refresh_(); }); // force manual re-fetch on demand
        menu.Items.Add("Check for updates", null, async (_, _) => await Updater.CheckAsync(tray, manual: true));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => { tray.Visible = false; Application.Exit(); });
        ContextMenuStrip = menu;
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => ToggleVisible();

        timer.Tick += (_, _) => Refresh_();
        idleTimer.Tick += (_, _) => CheckIdle();
        updateTimer.Tick += async (_, _) => await Updater.CheckAsync(tray, manual: false);
        timer.Start();
        idleTimer.Start();
        updateTimer.Start();
        Refresh_();
        _ = Updater.CheckAsync(tray, manual: false);
    }

    // Don't steal focus, and stay out of Alt+Tab.
    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80; return cp; } // WS_EX_TOOLWINDOW
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var round = 2; // DWMWCP_ROUND: Windows 11 rounded corners + shadow; ignored on Windows 10
        DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
        var border = ColorTranslator.ToWin32(Border);
        DwmSetWindowAttribute(Handle, 34, ref border, sizeof(int));
        RegisterHotkey();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312) ToggleVisible(); // WM_HOTKEY
        base.WndProc(ref m);
    }

    void ToggleVisible()
    {
        Visible = !Visible;
        if (Visible) TopMost = true;
    }

    void RegisterHotkey()
    {
        UnregisterHotKey(Handle, 1);
        var k = (Keys)settings.Hotkey;
        var mod = (k.HasFlag(Keys.Alt) ? 1u : 0) | (k.HasFlag(Keys.Control) ? 2u : 0) | (k.HasFlag(Keys.Shift) ? 4u : 0) | 0x4000u; // MOD_NOREPEAT
        var name = Settings.Describe(k);
        toggleItem.ShortcutKeyDisplayString = name;
        if (!RegisterHotKey(Handle, 1, mod, (uint)(k & Keys.KeyCode)))
            tray.ShowBalloonTip(8_000, "Shortcut not available", $"{name} is used by another app. Pick another in Settings.", ToolTipIcon.Warning);
    }

    static FileInfo? Persist() => new DirectoryInfo(TrackerDir).GetFiles("Persistance_*.xml").MaxBy(f => f.LastWriteTime);

    static bool IsRunning(FileInfo? persist, DateTime now) => persist != null && now - persist.LastWriteTime < Calc.StaleAfter;

    void Refresh_()
    {
        try
        {
            var now = DateTime.Now;
            var persist = Persist();
            int? userId = null, logId = null;
            int minutes = 0;
            if (persist != null)
            {
                var x = XDocument.Load(persist.FullName).Root!;
                userId = (int?)x.Element("UserId");
                logId = (int?)x.Element("TimeLogId");
                minutes = (int?)x.Element("Minutes") ?? 0;
            }
            var running = IsRunning(persist, now);
            var from = new[] { now.Date.AddDays(-7), Calc.MonthStart(now) }.Min(); // whole month, so corrected days heal in history
            var dbLogs = ReadLogs(userId, from);
            var runLog = running ? dbLogs.Find(l => l.Id == logId) : null;
            var idle = IdleNow();
            idleMin = (int)idle.TotalMinutes;
            minutes = Calc.LiveMinutes(minutes, now - runLog?.Start, idle);
            var cache = History.LoadLogs();
            if (History.Remember(cache, dbLogs, logId, minutes)) History.SaveLogs(cache, from);
            var logs = History.Union(cache.Where(kv => kv.Key >= from).ToDictionary(), dbLogs);

            var history = History.Load();
            var changed = false;
            foreach (var g in logs.GroupBy(l => l.Start.Date))
                changed |= History.Merge(history, Calc.Summarize(g.ToList(), logId, minutes));
            if (changed) History.Save(history);

            (liveUserId, liveLogId, liveMinutes) = (userId, logId, minutes);
            if (!settings.MergeManual) { manual.Clear(); manualRows.Clear(); }
            else if (userId is int uid && !manualBusy && now - manualAt > ManualEvery)
                _ = FetchManualAsync(uid, from, now.Date); // covers this week and month
            manualToday = manual.TryGetValue(now.Date, out var mt) ? mt : TimeSpan.Zero;

            last = Calc.Compute(logs.Where(l => l.Start.Date == now.Date).ToList(), logId, minutes, running, now, settings.Daily(DateTime.Today), manualToday);
            var mon = Calc.Monday(now);
            weekWorked = Calc.WeekWorked(history.Values, mon)
                + manual.Where(kv => kv.Key >= mon && kv.Key < mon.AddDays(7)).Aggregate(TimeSpan.Zero, (acc, kv) => acc + kv.Value);
            var first = Calc.MonthStart(now);
            monthWorked = Calc.MonthWorked(history.Values, first)
                + manual.Where(kv => kv.Key >= first).Aggregate(TimeSpan.Zero, (acc, kv) => acc + kv.Value);
            error = null;
            tray.Text = $"Today {Calc.Hm(last.Worked)}/{Calc.Hm(settings.Daily(DateTime.Today))} · Week {Calc.Hm(weekWorked)}/{Calc.Hm(WeekRequired())} · Idle {Calc.Hm(last.Idle)}"
                + (settings.ShowMonthlyBar ? $" · Month {Calc.Hm(monthWorked)}/{Calc.Hm(TimeSpan.FromMinutes(settings.MonthlyMinutes))}" : "");
            Alerts(last, now);
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        Invalidate();
    }

    TimeSpan WeekRequired() => settings.WeeklyFor(Calc.Monday(DateTime.Now));

    // Manual logs live only on the portal; fetch them off the UI thread and repaint when they land.
    // manualAt is set up front so a slow or failed call doesn't retry on every 30 s tick.
    async Task FetchManualAsync(int userId, DateTime from, DateTime to)
    {
        manualBusy = true;
        manualAt = DateTime.Now;
        try
        {
            var fetched = await ManualLogs.RowsAsync(userId, from, to);
            if (fetched.Count > 0 || manual.Count > 0) { manualRows = fetched; manual = ManualLogs.ByDay(fetched); Refresh_(); }
        }
        finally { manualBusy = false; }
    }

    // Tracked time per project from the local DB (the running log counts its live minutes) plus portal manual rows.
    // ponytail: logs the tracker wiped on logout have no project here; the views show them as "Other".
    List<Work> ProjectWork(DateTime from) =>
    [
        .. ReadLogs(liveUserId, from).Select(l => new Work(l.Start.Date, l.Project ?? "Other", Calc.Dur(l, liveLogId, liveMinutes))),
        .. manualRows.Where(m => m.Date >= from),
    ];

    static List<Log> ReadLogs(int? userId, DateTime from)
    {
        using var c = new SqlConnection(ConnStr);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = @"select l.EmployeeTimeTracker_TimeLog_Id, l.StartDateTime, l.EndDateTime, p.Name from EmployeeTimeTracker_TimeLog l
                            left join mst_ProjectList p on p.Id = l.ProjectId
                            where l.StartDateTime >= @from and (@u is null or l.UserId = @u);
                            select s.EmployeeTimeTracker_TimeLog_Id, s.TimeSlot from EmployeeTimeTracker_TimeSlots s
                            join EmployeeTimeTracker_TimeLog l on l.EmployeeTimeTracker_TimeLog_Id = s.EmployeeTimeTracker_TimeLog_Id
                            where l.StartDateTime >= @from and (@u is null or l.UserId = @u) order by s.TimeSlotId";
        cmd.Parameters.AddWithValue("@from", from);
        cmd.Parameters.AddWithValue("@u", (object?)userId ?? DBNull.Value);
        var logs = new List<Log>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var start = r.GetDateTime(1);
            logs.Add(new Log(r.GetInt32(0), start, r.IsDBNull(2) ? start : r.GetDateTime(2), r.IsDBNull(3) ? null : r.GetString(3)));
        }
        var slots = new Dictionary<int, List<TimeSpan>>();
        r.NextResult();
        while (r.Read())
        {
            if (!slots.TryGetValue(r.GetInt32(0), out var list)) slots[r.GetInt32(0)] = list = new();
            list.Add(r.GetTimeSpan(1));
        }
        return logs.Select(l => slots.TryGetValue(l.Id, out var s) ? l with { End = Calc.SlotCap(l.Start, l.End, s) } : l).ToList();
    }

    void CheckIdle()
    {
        var now = DateTime.Now;
        var persist = Persist();
        var running = IsRunning(persist, now);
        var idle = IdleNow();

        // Live minutes drop by each whole idle minute and come back on input, so recompute when that count changes
        // instead of waiting up to 30 s for the main timer (input usually means you're hovering the widget to look).
        if (running != wasRunning || running && (int)idle.TotalMinutes != idleMin) { wasRunning = running; Refresh_(); }

        // Working but the tracker is off: you're at the keyboard, today's target isn't met, the tracker isn't running.
        // Require the off state to hold for a bit — the tracker can take a few seconds to restart its persist file
        // after its own idle-stop, and a single stale tick there would otherwise look like "off".
        if (running) { offAlertAt = null; offSince = null; }
        else if (settings.OffAlert && idle < TimeSpan.FromSeconds(30) && last != null && last.Left > TimeSpan.Zero)
        {
            offSince ??= now;
            if (now - offSince > TimeSpan.FromSeconds(20) && (offAlertAt is null || now - offAlertAt > TimeSpan.FromMinutes(10)))
            {
                offAlertAt = now;
                Visible = true;
                SystemSounds.Asterisk.Play();
                tray.ShowBalloonTip(8_000, "Time Tracker is off", "You're working but the tracker isn't running. Start it so this time counts.", ToolTipIcon.Warning);
            }
        }
        else offSince = null;

        var warnAt = Calc.WarnAt;
        string? w = null;
        if (settings.IdleWarning && running && idle >= warnAt)
        {
            var left = Calc.IdleLimit - idle;
            w = $"⚠ No input {Ms(idle)}" + (left > TimeSpan.Zero ? $" · stops in ~{Ms(left)}" : " · stopping…");
            if (!idleWarned)
            {
                idleWarned = true;
                Visible = true;
                SystemSounds.Exclamation.Play();
                tray.ShowBalloonTip(8_000, $"No activity for {(int)idle.TotalMinutes} min",
                    "The tracker will stop soon. Move the mouse if you're still working.", ToolTipIcon.Warning);
            }
        }
        else if (idle < warnAt) idleWarned = false;
        if (w != warn) { warn = w; Invalidate(); }

        // Safety net: collapse if the mouse left while a menu was open.
        if (expanded && !menu.Visible && !Bounds.Contains(Cursor.Position)) SetExpanded(false);
    }

    void Alerts(Status s, DateTime now)
    {
        if (alertDay != now.Date) { alertDay = now.Date; warned = doneAlerted = false; }
        if (s.Worked == TimeSpan.Zero) return;
        if (!warned && s.Left > TimeSpan.Zero && s.Left <= TimeSpan.FromMinutes(15))
        {
            warned = true;
            tray.ShowBalloonTip(10_000, "15 minutes left", $"Your {Calc.Hm(settings.Daily(DateTime.Today))} completes at {s.FinishAt:h:mm tt}", ToolTipIcon.Info);
        }
        if (!doneAlerted && s.Left == TimeSpan.Zero)
        {
            doneAlerted = warned = true;
            tray.ShowBalloonTip(10_000, $"{Calc.Hm(settings.Daily(DateTime.Today))} hours complete ✔", $"Worked {Calc.Hm(s.Worked)} · Idle {Calc.Hm(s.Idle)}", ToolTipIcon.Info);
        }
    }

    // ---- hover, drag, clicks ----

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); SetExpanded(true); }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (!ClientRectangle.Contains(PointToClient(Cursor.Position))) SetExpanded(false);
    }

    int CardHeight => CardH - WeekRowH + (settings.ShowWeeklyBar ? WeekRowH : 0) + (settings.ShowMonthlyBar ? WeekRowH : 0);

    void SetExpanded(bool on)
    {
        if (expanded == on) return;
        expanded = on;
        Resize_();
    }

    void Resize_()
    {
        var h = expanded ? CardHeight : PillH;
        var wa = Screen.FromControl(this).WorkingArea;
        SetBounds(Left, Math.Max(wa.Top, Bottom - h), W, h); // grow upward, keep the bottom edge
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) { dragFrom = e.Location; dragged = false; }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (e.Button == MouseButtons.Left)
        {
            var dx = e.X - dragFrom.X;
            var dy = e.Y - dragFrom.Y;
            if (!dragged && Math.Abs(dx) + Math.Abs(dy) < 4) return;
            dragged = true;
            Location += new Size(dx, dy);
        }
        else Cursor = expanded && (gearRect.Contains(e.Location) || weekRect.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || dragged || !expanded) return;
        if (gearRect.Contains(e.Location)) OpenSettings();
        else if (weekRect.Contains(e.Location)) OpenWeek();
    }

    void OpenSettings()
    {
        if (settingsOpen) return;
        settingsOpen = true;
        using var f = new SettingsForm(settings, Calc.Monday(DateTime.Now));
        if (f.ShowDialog(this) == DialogResult.OK)
        {
            settings.Save();
            manualAt = default; // the monthly bar may now need older manual logs
            RegisterHotkey();
            if (expanded) Resize_();
            Refresh_();
        }
        settingsOpen = false;
    }

    void OpenWeek()
    {
        if (week is { IsDisposed: false }) { week.Activate(); return; }
        List<Work> work;
        try { work = ProjectWork(new[] { Calc.Monday(DateTime.Today), Calc.MonthStart(DateTime.Today) }.Min()); }
        catch { work = new(); } // tracker DB unreachable: the views fall back to "Other" for everything
        week = new WeekForm(History.Load(), settings, manual, work);
        week.Show();
    }

    // ---- painting ----

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (error != null || last is null)
        {
            TextRenderer.DrawText(g, error is null ? "Loading…" : "⚠ " + error, Small, new Rectangle(P, 0, W - 2 * P, PillH),
                error is null ? Sub : Red, Bg, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            return;
        }
        var color = warn != null ? Red : last.Left == TimeSpan.Zero ? Blue : last.Running ? Green : Orange;
        if (expanded) PaintCard(g, last, color);
        else PaintPill(g, last, color);
    }

    void PaintPill(Graphics g, Status s, Color c)
    {
        Dot(g, P + 2, PillH / 2, 5, c);
        var x = P + 14;
        if (warn != null) { Draw(g, warn, Bold, Red, x, 0, PillH); return; }
        x = Draw(g, Calc.Hm(s.Worked), Bold, Fg, x, 0, PillH) + 8;
        Bar(g, new Rectangle(x, PillH / 2 - 3, 64, 6), Ratio(s.Worked, settings.Daily(DateTime.Today)), c);
        x += 64 + 9;
        var (finish, fc) = s.Left == TimeSpan.Zero ? ("done ✔", Blue) : s.Running ? ($"→ {s.FinishAt:h:mm tt}", Fg) : ($"⏸ {s.FinishAt:h:mm tt}", Orange);
        x = Draw(g, finish, Body, fc, x, 0, PillH) + 6;
        x = Draw(g, "\uE708", SmallIcons, Sub, x, 0, PillH) + 3; // moon = idle
        Draw(g, Calc.Hm(s.Idle), Small, Sub, x, 0, PillH);
    }

    void PaintCard(Graphics g, Status s, Color c)
    {
        var daily = settings.Daily(DateTime.Today);

        // Status line + icon buttons
        Dot(g, P + 5, 22, 5, c);
        var status = warn ?? (s.Left == TimeSpan.Zero ? "Daily target done" : s.Running ? "Running" : "Stopped — start the tracker");
        if (warn == null && settings.HalfDay(DateTime.Today)) status += " · half day";
        Draw(g, status, Bold, warn != null ? Red : s.Running || s.Left == TimeSpan.Zero ? Fg : Orange, P + 16, 10, 24);
        gearRect = new Rectangle(W - P - 24, 10, 24, 24);
        weekRect = new Rectangle(W - P - 54, 10, 24, 24);
        TextRenderer.DrawText(g, "\uE787", Icons, weekRect, Sub, Bg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter); // calendar
        TextRenderer.DrawText(g, "\uE713", Icons, gearRect, Sub, Bg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter); // settings

        // Worked today + finish time
        var bx = Draw(g, Calc.Hm(s.Worked), Big, Fg, P - 2, 38, 46);
        Draw(g, $"of {Calc.Hm(daily)}", Small, Sub, bx + 4, 52, 28);
        DrawRight(g, s.Left == TimeSpan.Zero ? $"+{Calc.Hm(s.Worked - daily)} extra" : $"{s.FinishAt:h:mm tt}", Bold, s.Left == TimeSpan.Zero ? Blue : Fg, W - P, 42, 20);
        DrawRight(g, s.Left == TimeSpan.Zero ? "today" : $"finish · {Calc.Hm(s.Left)} left", Small, Sub, W - P, 62, 18);
        Bar(g, new Rectangle(P, 88, W - 2 * P, 6), Ratio(s.Worked, daily), c);

        // Week / month (opt-in rows; week view via the calendar icon always works regardless)
        var y = 102;
        void GoalRow(string label, TimeSpan worked, TimeSpan required, Color bar, string? tail = null)
        {
            var left = required - worked;
            Draw(g, label, Small, Sub, P, y, 18);
            DrawRight(g, $"{Calc.Hm(worked)} / {Calc.Hm(required)} · " + (left <= TimeSpan.Zero ? "done ✔" : tail ?? $"{Calc.Hm(left)} left"), Small, Fg, W - P, y, 18);
            Bar(g, new Rectangle(P, y + 22, W - 2 * P, 6), Ratio(worked, required), bar);
            y += WeekRowH;
        }
        if (settings.ShowWeeklyBar) GoalRow("This week", weekWorked, WeekRequired(), Accent);
        if (settings.ShowMonthlyBar)
        {
            var monthly = TimeSpan.FromMinutes(settings.MonthlyMinutes);
            var need = monthWorked < monthly ? Calc.NeedPerDay(monthly, monthWorked - s.Worked, DateTime.Today) : null;
            GoalRow($"{DateTime.Today:MMMM}", monthWorked, monthly, Purple, need is TimeSpan n ? $"R {Calc.Hm(n)}/day" : null); // required rate; hours left is in the month view
        }
        var footerY = y;

        // Footer
        var footer = $"Idle today {Calc.Hm(s.Idle)}" + (manualToday > TimeSpan.Zero ? $"  ·  +{(int)manualToday.TotalMinutes}m manual" : "");
        Draw(g, footer, Small, Sub, P, footerY, 22);
        DrawRight(g, $"{Settings.Describe((Keys)settings.Hotkey)} to hide", Small, Faint, W - P, footerY, 22);
    }

    static int Draw(Graphics g, string text, Font f, Color c, int x, int y, int rowH)
    {
        var size = TextRenderer.MeasureText(g, text, f, Size.Empty, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, text, f, new Point(x, y + (rowH - size.Height) / 2), c, Bg, TextFormatFlags.NoPadding);
        return x + size.Width;
    }

    static void DrawRight(Graphics g, string text, Font f, Color c, int right, int y, int rowH)
    {
        var width = TextRenderer.MeasureText(g, text, f, Size.Empty, TextFormatFlags.NoPadding).Width;
        Draw(g, text, f, c, right - width, y, rowH);
    }

    static double Ratio(TimeSpan part, TimeSpan whole) => whole <= TimeSpan.Zero ? 1 : Math.Clamp(part / whole, 0, 1);

    static void Dot(Graphics g, int cx, int cy, int r, Color c)
    {
        using var b = new SolidBrush(c);
        g.FillEllipse(b, cx - r, cy - r, 2 * r, 2 * r);
    }

    static void Bar(Graphics g, Rectangle r, double ratio, Color c)
    {
        using (var track = new SolidBrush(Track)) using (var path = Pill(r)) g.FillPath(track, path);
        if (ratio <= 0) return;
        var fill = r with { Width = Math.Max(r.Height, (int)(r.Width * ratio)) };
        using var b = new SolidBrush(c);
        using var p = Pill(fill);
        g.FillPath(b, p);
    }

    static GraphicsPath Pill(Rectangle r)
    {
        var p = new GraphicsPath();
        var d = r.Height;
        p.AddArc(r.X, r.Y, d, d, 90, 180);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 180);
        p.CloseFigure();
        return p;
    }

    static string Ms(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        tray.Visible = false;
        UnregisterHotKey(Handle, 1);
        base.OnFormClosed(e);
    }

    // ---- Win32 ----

    [StructLayout(LayoutKind.Sequential)]
    struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    // Same Windows value the tracker uses to decide you're idle.
    static TimeSpan IdleNow()
    {
        var li = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        GetLastInputInfo(ref li);
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - li.dwTime));
    }
}
