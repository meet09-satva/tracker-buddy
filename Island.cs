using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace TrackerBuddy;

record IslandState(Status S, TimeSpan Daily, TimeSpan WeekWorked, TimeSpan WeekRequired, TimeSpan MonthWorked, TimeSpan MonthRequired,
    bool ShowWeek, bool ShowMonth, int FlexiMonth, TimeSpan Manual, string? Warn, string? Error, IReadOnlyList<DayOff>? Offs = null, TimeSpan? CatchUp = null);

// "Top island" look: a black pill, top-centre by default. Drag it and it snaps to the nearest of six spots
// (top/bottom × left/centre/right), remembers it, and always grows away from the screen edge it sits on.
// It stays still unless something happens:
// one rim lap per N worked minutes, a grow-and-shrink line at each hour / 15 min left / target done,
// an amber pulsing rim only during the idle warning, and the full view on hover.
// Drawn with per-pixel alpha (UpdateLayeredWindow) so the rounded edge and shadow stay smooth.
class Island : Form
{
    const int WaterLaps = 3;
    const int LapEvery = 5; // worked minutes per rim lap; ponytail: fixed for now, make it a setting if people ask
    const float M = 16, PillW = 300, PillH = 44, BigW = 380, BigH = 92, FullW = 400, RowH = 28, FootH = 30, Inner = 8, Outer = 14, Edge = 18;
    static readonly TimeSpan GlowTime = TimeSpan.FromSeconds(2.6), LapTime = TimeSpan.FromSeconds(2.4), SayTime = TimeSpan.FromSeconds(4), NudgeTime = TimeSpan.FromSeconds(8), Fifteen = TimeSpan.FromMinutes(15);

    static readonly Color Amber = Color.FromArgb(255, 179, 71),
        Done_ = Color.FromArgb(56, 140, 255), // neon blue: target reached, in every skin
        Orange = Color.FromArgb(255, 140, 66), Red = Color.FromArgb(255, 99, 99),
        LeaveC = Color.FromArgb(255, 79, 216), HolidayC = Color.FromArgb(255, 225, 77); // days off: own leave pink, festival marigold
    const float PopW = 262, PopRow = 21, PopPad = 12;

    // Colour skin: pill fill, text, bar colours (today / week / month), hairlines, and hover sky.
    record Look(Color Ink, Color Text1, Color Text2, Color Track, Color Today, Color Week, Color Month, Color Label,
        Color Edge, Color Hair, Color Msg, Color Sky, Color Star, Color Glitter);

    static readonly Look Classic = new(Color.FromArgb(10, 10, 12), Color.White, Color.FromArgb(178, 178, 192), Color.FromArgb(42, 42, 48),
        Color.FromArgb(57, 255, 20), Color.FromArgb(0, 229, 255), Color.FromArgb(191, 64, 255), Color.FromArgb(232, 232, 240),
        Color.FromArgb(38, 255, 255, 255), Color.FromArgb(22, 255, 255, 255), Color.FromArgb(215, 215, 224),
        Color.FromArgb(18, 24, 56), Color.White, Color.FromArgb(230, 232, 255));

    static readonly Look PinkNight = new(Color.FromArgb(18, 6, 14), Color.White, Color.FromArgb(217, 168, 196), Color.FromArgb(52, 26, 44),
        Color.FromArgb(255, 45, 149), Color.FromArgb(199, 125, 255), Color.FromArgb(255, 179, 138), Color.FromArgb(255, 232, 244),
        Color.FromArgb(70, 255, 45, 149), Color.FromArgb(34, 255, 140, 198), Color.FromArgb(240, 210, 228),
        Color.FromArgb(90, 16, 60), Color.White, Color.FromArgb(255, 198, 228));

    static readonly Look PinkDay = new(Color.FromArgb(255, 246, 250), Color.FromArgb(61, 11, 42), Color.FromArgb(160, 74, 125), Color.FromArgb(246, 214, 230),
        Color.FromArgb(230, 0, 122), Color.FromArgb(155, 61, 255), Color.FromArgb(255, 122, 69), Color.FromArgb(61, 11, 42),
        Color.FromArgb(110, 230, 0, 122), Color.FromArgb(46, 120, 20, 80), Color.FromArgb(90, 30, 70),
        Color.FromArgb(255, 200, 228), Color.FromArgb(255, 95, 174), Color.FromArgb(255, 140, 198));

    // Day: light pill, deep bar colours that read on a light sky. Sky/Star/Glitter are the sun glow and cloud tints.
    static readonly Look Day = new(Color.White, Color.FromArgb(27, 34, 53), Color.FromArgb(75, 84, 104), Color.FromArgb(30, 27, 34, 53),
        Color.FromArgb(22, 163, 74), Color.FromArgb(8, 145, 178), Color.FromArgb(147, 51, 234), Color.FromArgb(27, 34, 53),
        Color.FromArgb(60, 27, 34, 53), Color.FromArgb(26, 27, 34, 53), Color.FromArgb(42, 50, 69),
        Color.FromArgb(255, 226, 140), Color.White, Color.White);

    static Look K = Classic;
    static bool live; // "Live sky": day skies 6 AM – 7 PM, the night look otherwise
    // ponytail: hard switch at 6:00 / 19:00 (day phases blend); fade day↔night too if the jump bothers anyone.
    static bool DayNow() => DateTime.Now.Hour is >= 6 and < 19;
    static Color Ink => K.Ink; static Color Text1 => K.Text1; static Color Text2 => K.Text2; static Color Track => K.Track;
    static Color Green => K.Today; static Color Cyan => K.Week; static Color Purple => K.Month;

    // Called from Theme.Apply; open islands repaint on their next frame.
    public static void Skin(string name)
    {
        live = name == "Live";
        K = name switch { "PinkNight" => PinkNight, "PinkDay" => PinkDay, "Day" => Day, "Live" => DayNow() ? Day : Classic, _ => Classic };
    }

    static bool LightSkin => K.Ink.GetBrightness() > .5f;
    static Color LeaveCol => LightSkin ? Color.FromArgb(219, 39, 119) : LeaveC;
    // Water reminder: aqua mint, kept apart from today green, week cyan and the blue "target done".
    internal static Color WaterCol => LightSkin ? Color.FromArgb(13, 148, 136) : Color.FromArgb(94, 255, 208);
    static Color HolidayCol => LightSkin ? Color.FromArgb(217, 119, 6) : HolidayC;

    static readonly string Family = FontFamily.Families.Any(f => f.Name == "Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
    static readonly string IconFamily = FontFamily.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
    static readonly Font Time = Px(17, FontStyle.Bold), Sub = Semi(13.5f), Msg = Semi(13.5f), Small = Semi(12.5f), Label = Face("Segoe UI Variable Display Semib", 14), Icons = new(IconFamily, 14, GraphicsUnit.Pixel);

    static Font Px(float size, FontStyle style = FontStyle.Regular) => new(Family, size, style, GraphicsUnit.Pixel);

    // Semibold reads clearly at a glance on black without looking heavy.
    static Font Semi(float size) => Face("Segoe UI Variable Text Semibold", size);

    // Windows 11's variable Segoe faces (crisper, more modern); Segoe UI Semibold on Windows 10.
    static Font Face(string family, float size) =>
        FontFamily.Families.Any(f => f.Name == family) ? new(family, size, FontStyle.Regular, GraphicsUnit.Pixel)
        : FontFamily.Families.Any(f => f.Name == "Segoe UI Semibold") ? new("Segoe UI Semibold", size, FontStyle.Regular, GraphicsUnit.Pixel)
        : Px(size, FontStyle.Bold);

    readonly Settings settings;
    readonly Action openSettings, openWeek;
    readonly ContextMenuStrip menu;
    readonly System.Windows.Forms.Timer anim = new() { Interval = 16 };
    IslandState? st;
    SizeF size = new(PillW, PillH);
    // Anchor: the pill's edge point that stays put while it grows (physical px), eased toward a snap target.
    float ax, ay, tax, tay, hx = .5f;
    int vy; // 0 = hangs from the top edge (grows down), 1 = sits on the bottom edge (grows up)
    Rectangle screenRect;
    bool hover, dragged, dragging;
    Point dragFrom;
    string? message;
    DateTime messageUntil, nudgeUntil, lapStart, glowStart, waterStart;
    RectangleF gearRect, weekRect, offRect; // logical, relative to the pill
    bool offHover; // pointer on the days-off icons: show the "Coming up" list
    float alpha = 1; // whole-window fade for show / hide
    bool closing;
    static readonly Graphics Meter = Graphics.FromImage(new Bitmap(1, 1));

    public Island(Settings settings, ContextMenuStrip menu, Action openSettings, Action openWeek)
    {
        this.settings = settings;
        this.openSettings = openSettings;
        this.openWeek = openWeek;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        this.menu = menu; // shown by hand on right-click, see OnMouseUp
        Text = "Tracker Buddy";
        // ponytail: slot is kept for the primary screen only; store the screen name too if people use two monitors
        var slot = settings.IslandSlot.Split(',');
        if (slot.Length == 2 && float.TryParse(slot[0], System.Globalization.CultureInfo.InvariantCulture, out var sx) && int.TryParse(slot[1], out var sy))
            (hx, vy) = (Math.Clamp(sx, 0, 1), Math.Clamp(sy, 0, 1));
        Snap(Screen.PrimaryScreen!.WorkingArea);
        (ax, ay) = (tax, tay);
        anim.Tick += (_, _) => Step();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x80 | 0x08000000; return cp; } // LAYERED | TOOLWINDOW | NOACTIVATE
    }

    protected override void OnShown(EventArgs e) { base.OnShown(e); Render(); }

    public bool Shown => Visible && !closing;

    // Safety net from the 5 s timer: fold the full view if the mouse left while a dialog or menu had it.
    public void CheckHover()
    {
        if (hover && !(menu.Visible) && !screenRect.Contains(Cursor.Position)) Unhover();
    }

    void Snap(Rectangle wa)
    {
        tax = wa.Left + 4 + hx * (wa.Width - 8);
        tay = vy == 0 ? wa.Top + 2 : wa.Bottom - 2;
    }

    // After a drag: pick the nearest slot (thirds across, halves down), keep the pill where it is, then glide it in.
    void Drop()
    {
        var r = screenRect;
        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        var cx = r.Left + r.Width / 2f;
        hx = cx < wa.Left + wa.Width / 3f ? 0 : cx > wa.Left + wa.Width * 2 / 3f ? 1 : .5f;
        vy = r.Top + r.Height / 2f > wa.Top + wa.Height / 2f ? 1 : 0;
        (ax, ay) = (r.Left + hx * r.Width, vy == 0 ? r.Top : r.Bottom);
        Snap(wa);
        settings.IslandSlot = FormattableString.Invariant($"{hx},{vy}");
        settings.Save();
        Kick();
    }

    // Grow out of a dot at its anchor and fade in (hotkey, tray, alerts).
    public void ShowAnimated()
    {
        closing = false;
        if (!Visible) { size = new(PillH, PillH); alpha = 0; Show(); }
        TopMost = true;
        Kick();
    }

    // Shrink back into a dot and fade out, then hide.
    public void HideAnimated()
    {
        if (!Visible) return;
        closing = true;
        hover = false;
        Kick();
    }

    public void Update(IslandState s)
    {
        var before = st;
        st = s;
        if (before is { Error: null } && s.Error == null)
        {
            var (lap, say) = Moments(before.S, s.S, LapEvery, s.Daily);
            var now = DateTime.Now;
            if (lap) lapStart = now;
            // An hour mark doesn't cut a break / water reminder short; reaching the target does.
            if (say != null && (now >= nudgeUntil || s.S.Left == TimeSpan.Zero)) { waterStart = default; message = say; messageUntil = now + SayTime; }
            // Goal glow: when a goal completes, and on each lap once something is complete
            if (Done(s).Count > Done(before).Count || lap && Done(s).Count > 0) glowStart = now;
        }
        Kick();
    }

    // One quiet line in the grown pill (break or water reminder); water adds a drop and its own rim colour.
    public void Say(string text, bool water)
    {
        if (water) waterStart = DateTime.Now;
        message = text;
        messageUntil = nudgeUntil = DateTime.Now + NudgeTime;
        Kick();
    }

    // What changed between two refreshes: a rim lap when worked time crosses a lap mark while running, when the
    // tracker starts or stops, and at the target; a line of text at each whole hour / 15 min left / target reached.
    public static (bool Lap, string? Say) Moments(Status a, Status b, int lapMinutes, TimeSpan daily)
    {
        var lap = a.Running != b.Running
            || lapMinutes > 0 && b.Running && (int)(b.Worked.TotalMinutes / lapMinutes) > (int)(a.Worked.TotalMinutes / lapMinutes);
        var done = daily > TimeSpan.Zero && a.Left > TimeSpan.Zero && b.Left == TimeSpan.Zero; // no target today (Friday → Saturday) is not "done"
        if (done) return (true, $"{Calc.Hm(daily)} done · you're free to go");
        if (a.Left > Fifteen && b.Left <= Fifteen && b.Left > TimeSpan.Zero) return (lap, $"15 minutes left · finish {b.FinishAt:h:mm tt}");
        if (b.Left > TimeSpan.Zero && (int)b.Worked.TotalHours > (int)a.Worked.TotalHours)
            return (lap, $"Hour {(int)b.Worked.TotalHours} done · finish {b.FinishAt:h:mm tt}");
        return (lap, null);
    }

    // ---- animation ----

    internal bool Saying => message != null && DateTime.Now < messageUntil;
    bool Watering => DateTime.Now - waterStart < LapTime * WaterLaps;
    bool Lapping => DateTime.Now - lapStart < LapTime;
    bool Glowing => DateTime.Now - glowStart < GlowTime;

    // Colours of the goals already met: today, this week, this month (when the monthly bar is on).
    static List<Color> Done(IslandState? s)
    {
        var c = new List<Color>();
        if (s == null || s.Error != null) return c;
        if (s.S.Left == TimeSpan.Zero && s.S.Worked > TimeSpan.Zero) c.Add(Done_);
        if (s.WeekRequired > TimeSpan.Zero && s.WeekWorked >= s.WeekRequired) c.Add(Cyan);
        if (s.ShowMonth && s.MonthRequired > TimeSpan.Zero && s.MonthWorked >= s.MonthRequired) c.Add(Purple);
        return c;
    }

    // Leaving the full view: fold back into the pill, with the goal glow if anything is complete.
    void Unhover()
    {
        hover = offHover = false;
        if (Done(st).Count > 0) glowStart = DateTime.Now;
        Kick();
    }

    List<(string Label, double Ratio, string Value, Color Color)> Rows()
    {
        var rows = new List<(string, double, string, Color)>();
        if (st == null) return rows;
        rows.Add(("Today", Ratio(st.S.Worked, st.Daily), $"{Calc.Hm(st.S.Worked)} / {Calc.Hm(st.Daily)}", StateColor()));
        if (st.ShowWeek) rows.Add(("Week", Ratio(st.WeekWorked, st.WeekRequired), $"{Calc.Hm(st.WeekWorked)} / {Calc.Hm(st.WeekRequired)}", Cyan));
        if (st.ShowWeek && st.CatchUp is TimeSpan up) rows.Add(("Catch up", double.NaN, $"{Calc.Hm(up)} today (+{Calc.Hm(up - st.Daily)})", Cyan)); // text only
        if (st.ShowMonth) rows.Add(($"{DateTime.Today:MMMM}", Ratio(st.MonthWorked, st.MonthRequired), $"{Calc.Hm(st.MonthWorked)} / {Calc.Hm(st.MonthRequired)}", Purple));
        return rows;
    }

    SizeF Target() =>
        closing ? new(PillH, PillH)
        : hover ? new(FullW, Math.Max(PillH + Inner + Rows().Count * RowH + FootH + Outer, offHover ? PillH + PopH() + 14 : 0))
        : st?.Warn != null || st?.Error != null || Saying ? new(BigW, BigH)
        : new(PillWidth(), PillH);

    // Collapsed pill hugs its content: dot, time, status, gap, ring.
    float PillWidth()
    {
        if (st == null) return PillW;
        var w = 30 + Meter.MeasureString(Calc.Hm(st.S.Worked), Time, PointF.Empty, StringFormat.GenericTypographic).Width + 8
            + Meter.MeasureString(SubText(), Sub, PointF.Empty, StringFormat.GenericTypographic).Width + 18 + 24 + 10;
        return Math.Clamp((float)Math.Ceiling(w), 150, BigW);
    }

    string SubText()
    {
        var s = st!.S;
        return st.Error != null ? "can't read the tracker"
            : st.Warn != null ? "idle"
            : s.Left == TimeSpan.Zero ? $"+{Calc.Hm(s.Worked - st.Daily)}"
            : !s.Running ? "stopped" : $"→ {s.FinishAt:h:mm tt}"; // when the target completes
    }

    void Kick()
    {
        Render();
        if (!anim.Enabled) anim.Start();
    }

    void Step()
    {
        if (hover && !(menu.Visible) && !screenRect.Contains(Cursor.Position)) Unhover();
        var t = Target();
        static float Ease(float from, float to) => Math.Abs(to - from) < .5f ? to : from + (to - from) * .22f;
        size = new(Ease(size.Width, t.Width), Ease(size.Height, t.Height));
        if (!dragging) (ax, ay) = (Ease(ax, tax), Ease(ay, tay));
        var ta = closing ? 0f : 1f;
        alpha = Math.Abs(ta - alpha) < .03f ? ta : alpha + (ta - alpha) * .2f;
        if (closing && alpha == 0)
        {
            anim.Stop();
            Hide();
            closing = false;
            return;
        }
        Render();
        if (size == t && alpha == ta && ax == tax && ay == tay && !hover && !Lapping && !Watering && !Glowing && !Saying && st?.Warn == null) anim.Stop(); // hover keeps the sky twinkling
    }

    // ---- input ----

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Kick(); }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (!screenRect.Contains(Cursor.Position)) Unhover();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) { dragFrom = e.Location; dragged = false; dragging = true; }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (e.Button == MouseButtons.None)
        {
            var o = hover && offRect.Contains(Logical(e.Location));
            if (o != offHover) { offHover = o; Kick(); }
        }
        if (e.Button != MouseButtons.Left) { Cursor = gearRect.Contains(Logical(e.Location)) || weekRect.Contains(Logical(e.Location)) ? Cursors.Hand : Cursors.Default; return; }
        var (dx, dy) = (e.X - dragFrom.X, e.Y - dragFrom.Y);
        if (!dragged && Math.Abs(dx) + Math.Abs(dy) < 4) return;
        dragged = true;
        ax += dx;
        ay += dy;
        Render();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Right)
        {
            // A menu from a background window closes the moment it opens unless our process is foreground first
            // (same trick NotifyIcon uses for the tray menu).
            SetForegroundWindow(Handle);
            menu.Show(Cursor.Position);
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        dragging = false;
        if (dragged) { Drop(); return; }
        var p = Logical(e.Location);
        if (gearRect.Contains(p)) { Unhover(); openSettings(); }
        else if (weekRect.Contains(p)) { Unhover(); openWeek(); }
    }

    // Client pixel → logical point inside the pill
    PointF Logical(Point p) { var sc = DeviceDpi / 96f; return new(p.X / sc - M, p.Y / sc - M); }

    // ---- drawing ----

    Color StateColor() =>
        st == null || st.Error != null ? Red
        : st.Warn != null ? Amber
        : st.S.Left == TimeSpan.Zero ? Done_
        : st.S.Running ? Green : Orange;

    static double Ratio(TimeSpan part, TimeSpan whole) => whole <= TimeSpan.Zero ? 1 : Math.Clamp(part / whole, 0, 1);

    void Render()
    {
        if (st == null || !IsHandleCreated || !Visible) return;
        if (live) K = DayNow() ? Day : Classic;
        var sc = DeviceDpi / 96f;
        var bw = (int)Math.Ceiling((size.Width + 2 * M) * sc);
        var bh = (int)Math.Ceiling((size.Height + 2 * M) * sc);
        using var bmp = new Bitmap(bw, bh, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.ScaleTransform(sc, sc);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            Draw(g);
        }
        var wa = Screen.FromPoint(new Point((int)ax, (int)ay)).WorkingArea;
        var x = (int)Math.Clamp(ax - hx * bw, wa.Left, Math.Max(wa.Left, wa.Right - bw));
        var y = (int)Math.Clamp(vy == 0 ? ay : ay - bh, wa.Top, Math.Max(wa.Top, wa.Bottom - bh));
        screenRect = new Rectangle(x, y, bw, bh);
        Push(bmp, screenRect.Location);
    }

    void Draw(Graphics g)
    {
        var r = new RectangleF(M, M, size.Width, size.Height);
        var rad = Math.Min(size.Height / 2, 30);
        for (var i = M; i >= 2; i -= 2) // soft shadow
        {
            using var sp = Round(RectangleF.Inflate(r, i * .7f, i * .7f) with { Y = r.Y - i * .7f + 3 }, rad + i * .7f);
            using var sb = new SolidBrush(Color.FromArgb(7, 0, 0, 0));
            g.FillPath(sb, sp);
        }
        Glow(g, r, rad);
        using var pill = Round(r, rad);
        using (var fill = new SolidBrush(Ink)) g.FillPath(fill, pill);
        Rim(g, pill, r);
        var state = g.Save();
        g.SetClip(pill);
        g.TranslateTransform(M, M);
        Content(g);
        g.Restore(state);
    }

    // Soft halo in the completed goals' colours, swelling in and out over GlowTime.
    void Glow(Graphics g, RectangleF r, float rad)
    {
        var water = Watering;
        var t = water ? (DateTime.Now - waterStart) / LapTime % 1 : (DateTime.Now - glowStart) / GlowTime; // one swell per water lap
        var colors = water ? [WaterCol] : Done(st);
        if (t is < 0 or >= 1 || colors.Count == 0) return;
        var k = Math.Sin(Math.PI * t);
        for (var i = M - 1; i >= 1; i--)
        {
            var a = (int)(k * 16 * (1 - i / M) + k * 3);
            using var path = Round(RectangleF.Inflate(r, i, i), rad + i);
            using Brush b = colors.Count == 1 ? new SolidBrush(Color.FromArgb(a, colors[0])) : Blend(RectangleF.Inflate(r, M, M), colors, a);
            g.FillPath(b, path);
        }
    }

    static LinearGradientBrush Blend(RectangleF r, List<Color> colors, int alpha)
    {
        var b = new LinearGradientBrush(r, colors[0], colors[^1], LinearGradientMode.Horizontal);
        b.InterpolationColors = new ColorBlend
        {
            Colors = colors.Select(c => Color.FromArgb(alpha, c)).ToArray(),
            Positions = colors.Select((_, i) => i / (float)(colors.Count - 1)).ToArray(),
        };
        return b;
    }

    void Rim(Graphics g, GraphicsPath pill, RectangleF r)
    {
        var now = DateTime.Now;
        using (var edge = new Pen(K.Edge, 1)) g.DrawPath(edge, pill);
        var c = StateColor();
        if (st!.Warn != null || st.Error != null)
        {
            var a = (int)(90 + 140 * (.5 + .5 * Math.Sin(now.TimeOfDay.TotalSeconds * 4.5)));
            using var p = new Pen(Color.FromArgb(a, c), 2.5f);
            g.DrawPath(p, pill);
        }
        else if (!st.S.Running || st.S.Left == TimeSpan.Zero) // stopped (orange) or done (blue): a calm, still rim
        {
            using var p = new Pen(Color.FromArgb(150, c), 2);
            g.DrawPath(p, pill);
        }
        if (Watering) // two streams chasing each other round the rim
        {
            var wt = (now - waterStart) / LapTime;
            var fade = Math.Min(1, Math.Min(wt, WaterLaps - wt) / .15);
            for (var side = 0; side < 2; side++)
            {
                var front = (float)(-90 + 360 * wt + 180 * side);
                Arc(g, pill, r, front - 80, 80, WaterCol, (int)(150 * fade), 3);
                Arc(g, pill, r, front - 30, 30, WaterCol, (int)(255 * fade), 3);
            }
            return;
        }
        var lt = (now - lapStart) / LapTime;
        if (lt is >= 0 and < 1)
        {
            var fade = lt < .12 ? lt / .12 : lt > .88 ? (1 - lt) / .12 : 1;
            var head = (float)(-90 + 360 * lt);
            Arc(g, pill, r, head - 50, 50, c, (int)(200 * fade), 2.5f);
            Arc(g, pill, r, head - 12, 12, Color.White, (int)(255 * fade), 2.5f);
        }
    }

    // Stroke the part of the rim that falls inside a pie slice from the pill's centre.
    static void Arc(Graphics g, GraphicsPath pill, RectangleF r, float start, float sweep, Color c, int alpha, float width)
    {
        if (alpha <= 0) return;
        using var pie = new GraphicsPath();
        var cx = r.X + r.Width / 2;
        var cy = r.Y + r.Height / 2;
        pie.AddPie(cx - 1000, cy - 1000, 2000, 2000, start, sweep);
        var state = g.Save();
        g.SetClip(pie);
        using var p = new Pen(Color.FromArgb(Math.Clamp(alpha, 0, 255), c), width);
        g.DrawPath(p, pill);
        g.Restore(state);
    }

    void Content(Graphics g)
    {
        var s = st!.S;
        var w = size.Width;
        var c = StateColor();
        var head = vy == 0 ? 0 : size.Height - PillH; // header on the anchored edge
        var extra = vy == 0 ? PillH : 0;              // where rows / message start
        if (hover) Sky(g, w, size.Height);
        var state = g.Save();
        g.TranslateTransform(0, head);

        // Header row: dot, time, short status, progress ring
        if (w < 120) { using var d = new SolidBrush(c); g.FillEllipse(d, w / 2 - 4, PillH / 2 - 4, 8, 8); g.Restore(state); return; }
        using (var dot = new SolidBrush(c)) g.FillEllipse(dot, 14, PillH / 2 - 4, 8, 8);
        var x = DrawText(g, Calc.Hm(s.Worked), Time, Text1, 30, PillH / 2) + 8;
        var ring = new RectangleF(w - 10 - 24, PillH / 2 - 12, 24, 24);
        var sub = SubText();
        var subEnd = x + g.MeasureString(sub, Sub, PointF.Empty, StringFormat.GenericTypographic).Width;
        if (subEnd < ring.X - 6) // skip while still growing
            DrawText(g, sub, Sub, st.Warn != null ? Amber : Text2, x, PillH / 2);
        offRect = hover ? OffIcons(g, subEnd + 10, ring.X - 10, head) : RectangleF.Empty;
        using (var tp = new Pen(Track, 4)) g.DrawEllipse(tp, ring);
        var ratio = (float)Ratio(s.Worked, st.Daily);
        if (ratio > 0)
        {
            using var rp = new Pen(c, 4) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(rp, ring, -90, Math.Max(ratio * 360, 1));
        }
        g.Restore(state);

        if (hover)
        {
            // Details block: even padding all round, a hairline between it and the header row.
            var divider = vy == 0 ? PillH : size.Height - PillH;
            using (var hl = new Pen(K.Hair)) g.DrawLine(hl, Edge, divider, w - Edge, divider);
            const float valueW = 96, barX = 96;
            var y = vy == 0 ? PillH + Inner : Outer;
            foreach (var (label, rr, value, col) in Rows())
            {
                var mid = y + RowH / 2;
                DrawText(g, label, Label, K.Label, Edge, mid);
                var vw = g.MeasureString(value, Small, PointF.Empty, StringFormat.GenericTypographic).Width;
                DrawText(g, value, Small, Text1, w - Edge - vw, mid);
                Bar(g, new RectangleF(barX, mid - 3, w - Edge - valueW - 12 - barX, 6), rr, col);
                y += RowH;
            }
            var foot = s.Left == TimeSpan.Zero ? $"Idle {Calc.Hm(s.Idle)}" : $"{Calc.Hm(s.Left)} left · idle {Calc.Hm(s.Idle)}";
            if (st.Manual > TimeSpan.Zero) foot += $" · +{(int)st.Manual.TotalMinutes}m manual";
            DrawText(g, foot, Small, Text2, Edge, y + FootH / 2);
            gearRect = new RectangleF(w - Edge - 24, y + FootH / 2 - 12, 24, 24);
            weekRect = new RectangleF(gearRect.X - 30, gearRect.Y, 24, 24);
            DrawIcon(g, "", weekRect); // calendar
            DrawIcon(g, "", gearRect); // settings
            if (offHover) Popover(g, w);
        }
        else
        {
            gearRect = weekRect = RectangleF.Empty;
            var text = st.Error ?? st.Warn ?? (Saying ? message : null);
            if (text != null && size.Height > PillH + 12)
            {
                var a = (int)Math.Clamp((size.Height - PillH) / (BigH - PillH) * 255, 0, 255);
                using var b = new SolidBrush(Color.FromArgb(a, K.Msg));
                var top = vy == 0 ? PillH : size.Height - BigH + 8;
                var indent = 0;
                if (Watering && text == message) { WaterDrop(g, new RectangleF(18, top + 1, 12, 16), Color.FromArgb(a, WaterCol)); indent = 18; }
                g.DrawString(text, Msg, b, new RectangleF(16 + indent, top, w - 32 - indent, BigH - PillH - 8), new StringFormat { Trimming = StringTrimming.EllipsisCharacter });
            }
        }
    }

    // ---- days off ----

    // Next leave (suitcase) and next festival holiday (sparkle), each with days to go, right-aligned before the ring.
    // Returns their area for the pointer; empty when nothing is ahead or there's no room.
    RectangleF OffIcons(Graphics g, float minX, float right, float head)
    {
        var offs = st?.Offs;
        if (offs == null || offs.Count == 0) return RectangleF.Empty;
        var items = new[] { offs.FirstOrDefault(o => !o.Holiday), offs.FirstOrDefault(o => o.Holiday) }.OfType<DayOff>().ToList();
        static string Left(DayOff o) { var n = (o.From.Date - DateTime.Today).Days; return n <= 0 ? "today" : $"{n}d"; }
        var widths = items.Select(o => 14 + 3 + g.MeasureString(Left(o), Small, PointF.Empty, StringFormat.GenericTypographic).Width).ToList();
        var total = widths.Sum() + 12 * (items.Count - 1);
        var x = right - total;
        if (x < minX) return RectangleF.Empty; // still growing
        var mid = PillH / 2;
        for (var i = 0; i < items.Count; i++)
        {
            var c = items[i].Holiday ? HolidayCol : LeaveCol;
            var icon = new RectangleF(x, mid - 7, 14, 14);
            if (offHover) { using var hb = new SolidBrush(Color.FromArgb(40, c)); using var hp = Round(RectangleF.Inflate(icon, 3, 3) with { Width = widths[i] + 6 }, 6); g.FillPath(hb, hp); }
            if (items[i].Holiday) Sparkle(g, icon, c); else Suitcase(g, icon, c);
            DrawText(g, Left(items[i]), Small, c, x + 17, mid);
            x += widths[i] + 12;
        }
        return new RectangleF(right - total - 4, head + mid - 12, total + 8, 24);
    }

    static void Suitcase(Graphics g, RectangleF r, Color c)
    {
        using var p = new Pen(c, 1.6f) { LineJoin = LineJoin.Round };
        using var body = Round(new RectangleF(r.X + 1, r.Y + 4, r.Width - 2, r.Height - 5), 2);
        g.DrawPath(p, body);
        g.DrawLines(p, new PointF[] { new(r.X + 4.5f, r.Y + 4), new(r.X + 4.5f, r.Y + 1.5f), new(r.Right - 4.5f, r.Y + 1.5f), new(r.Right - 4.5f, r.Y + 4) });
    }

    static void WaterDrop(Graphics g, RectangleF r, Color c)
    {
        using var p = new GraphicsPath();
        var (cx, d) = (r.X + r.Width / 2, r.Width);
        p.AddArc(r.X, r.Bottom - d, d, d, -30, 240); // round belly, then up both sides to the tip
        p.AddLine(p.GetLastPoint(), new PointF(cx, r.Y));
        p.CloseFigure();
        using var b = new SolidBrush(c);
        g.FillPath(b, p);
    }

    static void Sparkle(Graphics g, RectangleF r, Color c)
    {
        var (cx, cy, o, i) = (r.X + r.Width / 2, r.Y + r.Height / 2, r.Width / 2, r.Width / 7);
        PointF[] pts = [new(cx, cy - o), new(cx + i, cy - i), new(cx + o, cy), new(cx + i, cy + i), new(cx, cy + o), new(cx - i, cy + i), new(cx - o, cy), new(cx - i, cy - i)];
        using var p = new Pen(c, 1.6f) { LineJoin = LineJoin.Round };
        g.DrawPolygon(p, pts);
    }

    float PopH() => PopPad * 2 + 20 + (st?.Offs?.Count ?? 0) * PopRow;

    // "Coming up": the next days off by date, in a dark card between the header row and the details.
    void Popover(Graphics g, float w)
    {
        var offs = st?.Offs;
        if (offs == null || offs.Count == 0) return;
        var h = PopH();
        var r = new RectangleF(w - Edge - PopW + 6, vy == 0 ? PillH + 4 : size.Height - PillH - 4 - h, PopW, h);
        using (var path = Round(r, 12))
        {
            using var fill = new SolidBrush(Color.FromArgb(250, Ink));
            g.FillPath(fill, path);
            using var edge = new Pen(K.Edge, 1);
            g.DrawPath(edge, path);
        }
        var y = r.Y + PopPad + 10;
        DrawText(g, "Coming up", Small, Text1, r.X + PopPad, y);
        y += 20;
        foreach (var o in offs)
        {
            var c = o.Holiday ? HolidayCol : LeaveCol;
            using (var dot = new SolidBrush(c))
                if (o.Half) g.FillPie(dot, r.X + PopPad, y - 4, 8, 8, 90, 180); else g.FillEllipse(dot, r.X + PopPad, y - 4, 8, 8);
            var when = o.From == o.To ? $"{o.From:ddd d MMM}" : $"{o.From:d MMM} – {o.To:d MMM}";
            var name = o.Name + (o.Pending ? " · applied" : "");
            var until = DaysOff.Until(o.From, DateTime.Today);
            var uw = g.MeasureString(until, Small, PointF.Empty, StringFormat.GenericTypographic).Width;
            DrawText(g, until, Small, Text2, r.Right - PopPad - uw, y);
            using var tb = new SolidBrush(Text1);
            g.DrawString($"{when} · {name}", Small, tb, new RectangleF(r.X + PopPad + 14, y - 9, r.Width - PopPad * 2 - 14 - uw - 8, 18),
                new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
            y += PopRow;
        }
    }

    // Hover background: night sky + glitter. Still stars, a quarter of them twinkling, fine glitter specks and
    // a few four-point sparkles. Fixed seed, so the sky is the same every time. Fades in as the view opens.
    record struct Speck(float X, float Y, float Size, float Alpha, float Speed, float Phase, int Kind); // 0 star, 1 twinkle star, 2 glitter, 3 sparkle
    static readonly Speck[] Specks = MakeSpecks();
    static Speck[] MakeSpecks()
    {
        var r = new Random(11);
        float F() => (float)r.NextDouble();
        var list = new List<Speck>();
        for (var i = 0; i < 45; i++) list.Add(new(F(), F(), F() < .1 ? 1.8f : 1.1f, .25f + F() * .45f, 1.2f + F(), F() * 6.3f, F() < .25 ? 1 : 0));
        for (var i = 0; i < 55; i++) list.Add(new(F(), F(), F() < .15 ? 1.9f : 1f + F() * .6f, .55f + F() * .45f, 2f + F() * 2f, F() * 6.3f, 2));
        for (var i = 0; i < 6; i++) list.Add(new(.04f + F() * .92f, .05f + F() * .6f, 7, .9f, 1.6f + F(), F() * 6.3f, 3));
        return [.. list];
    }

    void Sky(Graphics g, float w, float h)
    {
        var full = Target().Height;
        var k = Math.Clamp((h - PillH) / Math.Max(1, full - PillH), 0, 1); // fade in with the opening
        if (k <= 0) return;
        if (K == Day) { DaySky(g, w, h, k); return; }
        using (var sky = new GraphicsPath())
        {
            sky.AddEllipse(w * .2f, -h * .9f, w * 1.3f, h * 1.9f); // glow from the top-right corner
            using var pb = new PathGradientBrush(sky) { CenterColor = Color.FromArgb((int)(255 * k), K.Sky), SurroundColors = [Color.FromArgb(0, K.Sky)], CenterPoint = new PointF(w * .8f, 0) };
            g.FillPath(pb, sky);
        }
        var t = Environment.TickCount64 / 1000.0;
        foreach (var sp in Specks)
        {
            var tw = sp.Kind == 0 ? 1 : .15 + .85 * (.5 + .5 * Math.Sin(t * sp.Speed + sp.Phase));
            var a = (int)(255 * sp.Alpha * tw * k);
            if (a <= 4) continue;
            var (x, y) = (sp.X * w, sp.Y * h);
            using var b = new SolidBrush(Color.FromArgb(a, sp.Kind == 2 ? K.Glitter : K.Star));
            if (sp.Kind < 3) { g.FillEllipse(b, x, y, sp.Size, sp.Size); continue; }
            var len = (float)(sp.Size * (.5 + .5 * tw));
            using var pen = new Pen(b, 1);
            g.DrawLine(pen, x - len / 2, y, x + len / 2, y);
            g.DrawLine(pen, x, y - len / 2, x, y + len / 2);
            g.FillEllipse(b, x - 1, y - 1, 2, 2);
        }
    }

    // Day skies by the clock: morning sunrise, afternoon blue, soft evening; each blends into the next over an hour.
    record struct Phase(Color Top, Color Bottom, Color Sun, float SunX, float SunY, int SunA);
    static readonly Phase Morning = new(Color.FromArgb(220, 235, 255), Color.FromArgb(255, 225, 200), Color.FromArgb(255, 196, 140), .08f, 1f, 190),
        Afternoon = new(Color.FromArgb(207, 228, 255), Color.FromArgb(244, 249, 255), Color.FromArgb(255, 226, 140), .92f, .02f, 170),
        Evening = new(Color.FromArgb(238, 241, 248), Color.FromArgb(251, 241, 234), Color.FromArgb(255, 214, 170), .98f, 1f, 190);

    static (Phase A, Phase B, float T) PhaseAt(double hour) =>
        live && hour < 10.5 ? (Morning, Morning, 0) : live && hour < 11.5 ? (Morning, Afternoon, (float)(hour - 10.5))
        : !live || hour < 15.5 ? (Afternoon, Afternoon, 0) : hour < 16.5 ? (Afternoon, Evening, (float)(hour - 15.5)) : (Evening, Evening, 0);

    static Color Mix(Color a, Color b, float t, int alpha = 255) =>
        Color.FromArgb(alpha, (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    static void DaySky(Graphics g, float w, float h, float k)
    {
        var (a, b, t) = PhaseAt(DateTime.Now.TimeOfDay.TotalHours); // Light theme (not live): afternoon all day
        var alpha = (int)(255 * k);
        using (var bg = new LinearGradientBrush(new RectangleF(0, 0, w, h + 1), Mix(a.Top, b.Top, t, alpha), Mix(a.Bottom, b.Bottom, t, alpha), 90f))
            g.FillRectangle(bg, 0, 0, w, h);
        var (sx, sy) = ((a.SunX + (b.SunX - a.SunX) * t) * w, (a.SunY + (b.SunY - a.SunY) * t) * h);
        using (var sun = new GraphicsPath())
        {
            var rr = w * .45f;
            sun.AddEllipse(sx - rr, sy - rr, rr * 2, rr * 2);
            using var pb = new PathGradientBrush(sun) { CenterColor = Mix(a.Sun, b.Sun, t, (int)((a.SunA + (b.SunA - a.SunA) * t) * k)), SurroundColors = [Color.FromArgb(0, a.Sun)] };
            g.FillPath(pb, sun);
        }
        var drift = (float)(Environment.TickCount64 / 1000.0 * 1.5 % (w + 160)); // clouds glide right, ~1.5 px/s
        foreach (var (cx, cy, cw) in new[] { (.15f, .25f, 130f), (.55f, .7f, 110f), (.85f, .3f, 90f) })
        {
            var x = (cx * w + drift) % (w + 160) - 80;
            using var cloud = new GraphicsPath();
            cloud.AddEllipse(x - cw / 2, cy * h - cw / 6, cw, cw / 3);
            using var cb = new PathGradientBrush(cloud) { CenterColor = Color.FromArgb((int)(200 * k), Color.White), SurroundColors = [Color.FromArgb(0, Color.White)] };
            g.FillPath(cb, cloud);
        }
    }

    static float DrawText(Graphics g, string text, Font f, Color c, float x, float midY)
    {
        var sz = g.MeasureString(text, f, PointF.Empty, StringFormat.GenericTypographic);
        using var b = new SolidBrush(c);
        g.DrawString(text, f, b, x, midY - sz.Height / 2, StringFormat.GenericTypographic);
        return x + sz.Width;
    }

    static void DrawIcon(Graphics g, string glyph, RectangleF r)
    {
        using var b = new SolidBrush(Text2);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(glyph, Icons, b, r, sf);
    }

    static void Bar(Graphics g, RectangleF r, double ratio, Color c)
    {
        if (r.Width <= r.Height || double.IsNaN(ratio)) return; // still growing, or a text-only row
        using (var tb = new SolidBrush(Track)) using (var tp = Round(r, r.Height / 2)) g.FillPath(tb, tp);
        if (ratio <= 0) return;
        var fill = r with { Width = Math.Max(r.Height, (float)(r.Width * Math.Min(ratio, 1))) };
        // Radium tube: two halo layers, the bar, then a bright core line along its top
        for (var (i, a) = (4f, 34); i > 0; i -= 2, a += 40)
        {
            using var gb = new SolidBrush(Color.FromArgb(a, c));
            using var gp = Round(RectangleF.Inflate(fill, i, i), r.Height / 2 + i);
            g.FillPath(gb, gp);
        }
        using (var fb = new SolidBrush(c)) using (var fp = Round(fill, r.Height / 2)) g.FillPath(fb, fp);
        using var core = new Pen(Color.FromArgb(150, 255, 255, 255), 1.2f);
        g.DrawLine(core, fill.X + r.Height / 2, fill.Y + 1.6f, fill.Right - r.Height / 2, fill.Y + 1.6f);
    }

    static GraphicsPath Round(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        var d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
        if (d <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // ---- Win32: per-pixel alpha window ----

    void Push(Bitmap bmp, Point at)
    {
        var screen = GetDC(IntPtr.Zero);
        var mem = CreateCompatibleDC(screen);
        var hb = bmp.GetHbitmap(Color.FromArgb(0));
        var old = SelectObject(mem, hb);
        try
        {
            var dst = new PT { X = at.X, Y = at.Y };
            var sz = new SZ { W = bmp.Width, H = bmp.Height };
            var src = new PT();
            var blend = new BLEND { Op = 0, Flags = 0, Alpha = (byte)(alpha * 255), Format = 1 }; // AC_SRC_OVER, AC_SRC_ALPHA
            UpdateLayeredWindow(Handle, screen, ref dst, ref sz, mem, ref src, 0, ref blend, 2); // ULW_ALPHA
        }
        finally
        {
            SelectObject(mem, old);
            DeleteObject(hb);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SZ { public int W, H; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }

    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref PT pptDst, ref SZ psize, IntPtr hdcSrc, ref PT pptSrc, int crKey, ref BLEND pblend, int dwFlags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hDC);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr hObject);

    public static void SelfTest(Action<bool, string> check)
    {
        DateTime T(int h, int m) => new(2026, 11, 30, h, m, 0);
        Status S(int worked, bool running = true)
        {
            var w = TimeSpan.FromMinutes(worked);
            var left = TimeSpan.FromMinutes(Math.Max(0, 510 - worked));
            return new Status(w, left, T(19, 58), TimeSpan.Zero, running);
        }
        var daily = TimeSpan.FromMinutes(510);
        check(Moments(S(170), S(181), 30, daily) is (true, "Hour 3 done · finish 7:58 PM"), "island hour + lap");
        check(Moments(S(200), S(212), 30, daily) is (true, null), "island lap only");
        check(Moments(S(200), S(212), 0, daily) is (false, null), "island lap off");
        check(Moments(S(200, running: false), S(212, running: false), 30, daily) is (false, null), "island no lap while stopped");
        check(Moments(S(200), S(200, running: false), 30, daily).Lap && Moments(S(200, running: false), S(200), 30, daily).Lap, "island lap on tracker off / on");
        check(Moments(S(201), S(206), 5, daily) is (true, null), "island 5 min lap");
        check(Moments(S(490), S(496), 30, daily).Say == "15 minutes left · finish 7:58 PM", "island 15 left");
        check(Moments(S(505), S(512), 30, daily) is (true, "8:30 done · you're free to go"), "island done laps");
        check(Moments(S(512), S(520), 30, daily) is (_, null), "island done once");
        check(Moments(S(400), S(0) with { Left = TimeSpan.Zero }, 30, TimeSpan.Zero) is (false, null), "island quiet when Friday turns into Saturday");
        check(Moments(S(400), S(5), 30, daily) is (false, null), "island new day quiet");
        IslandState G(int day, int week, int month, bool showMonth = true) =>
            new(S(day), daily, TimeSpan.FromMinutes(week), TimeSpan.FromMinutes(2550), TimeSpan.FromMinutes(month), TimeSpan.FromMinutes(9480),
                true, showMonth, 0, TimeSpan.Zero, null, null);
        check(Done(G(100, 1000, 1000)).Count == 0, "glow nothing done");
        check(Done(G(510, 1000, 9500)) is [var d1, var m1] && d1 == Done_ && m1 == Purple, "glow day + month");
        check(Done(G(100, 2600, 9500, showMonth: false)) is [var w1] && w1 == Cyan, "glow week, month bar off");
        Skin("PinkNight");
        check(Done(G(510, 2600, 9500)) is [var d2, var w2, var m2] && d2 == Done_ && w2 == PinkNight.Week && m2 == PinkNight.Month, "pink skin bars, done stays blue");
        Skin("Live");
        var (m8, _, t8) = PhaseAt(8);
        var (_, b11, t11) = PhaseAt(11);
        check(m8 == Morning && t8 == 0 && b11 == Afternoon && Math.Abs(t11 - .5f) < .01f && PhaseAt(17).A == Evening, "live sky phases");
        Skin("Day");
        check(PhaseAt(8).A == Afternoon && PhaseAt(17).A == Afternoon && LightSkin && LeaveCol != LeaveC, "light theme: afternoon sky, deep icons");
        Skin("Classic");
        check(Green == Color.FromArgb(57, 255, 20) && !LightSkin, "classic skin back");
    }
}
