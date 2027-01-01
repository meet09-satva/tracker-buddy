using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace TrackerBuddy;

// Settings in the Windows 11 style: grouped cards, on/off switches, pill time steppers, look tiles.
// Two columns so the whole window fits a 1080p screen at 125% without scrolling.
class SettingsForm : Form
{
    static Palette P => Theme.P;
    static Color FieldBg => Theme.IsDark || Theme.IsPink ? Theme.P.Bg : Color.FromArgb(241, 242, 245);
    internal static readonly string Text1 = Has("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
    internal static readonly string Semi = Has("Segoe UI Semibold") ? "Segoe UI Semibold" : "Segoe UI";
    static bool Has(string f) => FontFamily.Families.Any(x => x.Name == f);
    internal static readonly Font Title = new(Semi, 10f), Caption = new(Text1, 8.5f), Body = new(Semi, 10f), SectionF = new(Semi, 9f),
        Head = new(Semi, 16f), Tiny = new(Text1, 8.5f), SegOff = new(Text1, 9.5f);

    readonly float sc;
    int S(float px) => (int)Math.Round(px * sc);
    Keys hotkey;

    public SettingsForm(Settings s, DateTime monday)
    {
        sc = DeviceDpi / 96f;
        Text = "Tracker Buddy — Settings";
        Icon = Widget.AppIcon;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None; // sizes below are scaled by S()
        BackColor = P.Window;
        ForeColor = P.Fg;
        Font = Body;
        hotkey = (Keys)s.Hotkey;

        static string Hm(int m) => m % 60 == 0 ? $"{m / 60} h" : $"{m / 60} h {m % 60:00} m";
        var daily = new Stepper(s.DailyMinutes, 5, 60, 16 * 60, Hm, sc);
        var week = new Stepper((int)s.WeeklyFor(monday).TotalMinutes, 15, 60, 99 * 60, Hm, sc);
        var weekShown = week.Value; // after the stepper's own 1–99 h limit
        var def = new Stepper(s.WeeklyMinutes, 15, 60, 99 * 60, Hm, sc);
        var today = DateTime.Today; // kept, so a window left open past midnight still saves to the month it shows
        var month = new Stepper(s.MonthBase(today), 60, 60, 744 * 60, Hm, sc);
        var auto = Settings.MonthAuto(today, s.DailyMinutes);
        var monthReset = new Label { Text = $"Auto {Calc.Hm(TimeSpan.FromMinutes(auto))}", AutoSize = true, Font = new Font(Semi, 8.5f), ForeColor = Theme.BrandText, Cursor = Cursors.Hand, BackColor = P.Card };
        monthReset.Click += (_, _) => month.Value = auto;
        var monthOn = new Toggle(s.ShowMonthlyBar, sc);
        var reset = new Label { Text = "Reset", AutoSize = true, Font = new Font(Semi, 8.5f), ForeColor = Theme.BrandText, Cursor = Cursors.Hand, BackColor = P.Card };
        reset.Click += (_, _) => week.Value = def.Value;
        var island = new LookTile("Top island", island: true, s.Look != "Classic", sc);
        var classic = new LookTile("Classic", island: false, s.Look == "Classic", sc);
        island.Click += (_, _) => { island.Selected = true; classic.Selected = false; };
        classic.Click += (_, _) => { classic.Selected = true; island.Selected = false; };
        var theme = new Segmented(["System", "Light", "Dark", "Pink", "Live"], s.Theme, sc);
        var idle = new Toggle(s.IdleWarning, sc);
        var off = new Toggle(s.OffAlert, sc);
        var breaks = new Segmented(["Off", "60", "90", "120"], s.BreakMinutes > 0 ? $"{s.BreakMinutes}" : "Off", sc, 48);
        var water = new Toggle(s.WaterReminder, sc);
        var weekBar = new Toggle(s.ShowWeeklyBar, sc);
        var manual = new Toggle(s.MergeManual, sc);
        var readLeave = new Toggle(s.ReadLeave, sc);
        var ahead = s.Holidays.Keys.Count(k => string.CompareOrdinal(k, Settings.Key(DateTime.Today)) >= 0);
        var keys = new KeyCaps(hotkey, sc);
        keys.Changed += k => hotkey = k;

        var cw = S(400);
        string AfterOff() => $"After days off {Calc.Hm(TimeSpan.FromMinutes(Math.Max(0, month.Value - s.WithDaily(daily.Value).MonthCut(today))))}";
        var dailyRow = (RowPanel)Row(cw, "Daily target", null, daily);
        dailyRow.Height = S(62); // the caption is set below
        void Hint()
        {
            var hint = DailyHint(daily.Value, def.Value);
            dailyRow.Alert = hint != null;
            dailyRow.CaptionText = hint ?? "Half days and flexi leave adjust it";
        }
        Hint();
        daily.Changed += Hint;
        def.Changed += Hint;
        var monthRow = (RowPanel)Row(cw, $"{today:MMMM} goal", AfterOff(), Pair(monthReset, month));
        month.Changed += () => monthRow.CaptionText = AfterOff();
        daily.Changed += () =>
        {
            var wasAuto = month.Value == auto;
            auto = Settings.MonthAuto(today, daily.Value);
            monthReset.Text = $"Auto {Calc.Hm(TimeSpan.FromMinutes(auto))}";
            month.Value = wasAuto ? auto : month.Value; // also refreshes the caption
        };
        var left = Column(cw,
            Section("Targets"),
            Card(cw, dailyRow,
                     Row(cw, "This week", $"From {monday:ddd, MMM d}", Pair(reset, week)),
                     Row(cw, "Default week", null, def),
                     monthRow),
            Section("Alerts"),
            Card(cw, Row(cw, "Idle warning", "2 minutes before the tracker stops", idle),
                     Row(cw, "Tracker is off", "When you're working but it isn't running", off),
                     Row(cw, "Break reminder", "Minutes of non-stop work", breaks),
                     Row(cw, "Water reminder", "A few sips every 30 minutes", water)));
        var right = Column(cw,
            Section("Look"),
            Card(cw, Tiles(cw, island, classic), Row(cw, "Theme", null, theme)),
            Section("More"),
            Card(cw, Row(cw, "Weekly bar", "Calendar icon always opens the week view", weekBar),
                     Row(cw, "Monthly bar", "Hours this month against the goal", monthOn),
                     Row(cw, "Portal manual logs", "Adds time you entered on the portal", manual),
                     Row(cw, "Show / hide shortcut", "Click, then press new keys", keys)),
            Section("Days off"),
            Card(cw, Row(cw, "Leave and holidays from OM", $"Lowers targets on days off · holidays ahead: {ahead}", readLeave)));

        var pad = S(20);
        var header = new Header(sc) { Location = new Point(pad, S(10)), Size = new Size(cw * 2 + S(16), S(56)) };
        left.Location = new Point(pad, header.Bottom + S(2));
        right.Location = new Point(left.Right + S(16), left.Top);
        var bodyBottom = Math.Max(left.Bottom, right.Bottom);

        var save = new Btn("Save", primary: true, sc);
        var cancel = new Btn("Cancel", primary: false, sc);
        var width = right.Right + pad;
        var footerY = bodyBottom + S(18);
        save.Location = new Point(width - pad - save.Width, footerY);
        cancel.Location = new Point(save.Left - S(10) - cancel.Width, footerY);
        var line = new Panel { BackColor = P.Line, Bounds = new Rectangle(0, bodyBottom + S(8), width, 1) };

        cancel.Click += (_, _) => DialogResult = DialogResult.Cancel;
        save.Click += (_, _) =>
        {
            s.WeeklyMinutes = def.Value;
            s.DailyMinutes = daily.Value;
            if (month.Value == auto) s.MonthOverrides.Remove(Settings.MonthKey(today));
            else s.MonthOverrides[Settings.MonthKey(today)] = month.Value;
            // Untouched week: write no override, or a leave added later would no longer lower this week.
            if (week.Value == weekShown) { }
            else if (week.Value == s.WeeklyMinutes) s.WeekOverrides.Remove(Settings.Key(monday));
            else s.WeekOverrides[Settings.Key(monday)] = week.Value;
            s.Hotkey = (int)hotkey;
            s.IdleWarning = idle.Checked;
            s.OffAlert = off.Checked;
            s.BreakMinutes = int.TryParse(breaks.Selected, out var bm) ? bm : 0;
            s.WaterReminder = water.Checked;
            s.MergeManual = manual.Checked;
            s.ReadLeave = readLeave.Checked;
            s.ShowWeeklyBar = weekBar.Checked;
            s.ShowMonthlyBar = monthOn.Checked;
            s.Theme = theme.Selected;
            s.Look = classic.Selected ? "Classic" : "Island";
            DialogResult = DialogResult.OK;
        };
        Controls.AddRange([header, left, right, line, cancel, save]);
        ClientSize = new Size(width, save.Bottom + S(16));
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.TitleBar(this); }

    // Five daily targets should make the default week; if not, one of them is probably set wrong (seen: 7:30 a day with
    // a 42:30 week, so the month goal was 18 h short). Under 15 min apart is only the steppers' rounding.
    internal static string? DailyHint(int daily, int week) => Math.Abs(daily * 5 - week) < 15 ? null
        : $"5 days = {Calc.Hm(TimeSpan.FromMinutes(daily * 5))}, default week {Calc.Hm(TimeSpan.FromMinutes(week))}";

    // Enter saves, Esc cancels (the custom buttons aren't IButtonControl); the shortcut box keeps keys while it listens.
    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (ActiveControl is KeyCaps { Listening: true }) return base.ProcessDialogKey(keyData);
        if (keyData == Keys.Escape) { DialogResult = DialogResult.Cancel; return true; }
        if (keyData == Keys.Enter) { Controls.OfType<Btn>().First(b => b.Primary).PerformClick(); return true; }
        return base.ProcessDialogKey(keyData);
    }

    // ---- layout helpers ----

    Control Column(int w, params Control[] items)
    {
        var col = new Panel { Width = w, BackColor = P.Window };
        var y = 0;
        foreach (var c in items) { c.Location = new Point(0, y); col.Controls.Add(c); y = c.Bottom + S(6); }
        col.Height = y;
        return col;
    }

    Label Section(string text) => new() { Text = text, AutoSize = true, Font = SectionF, ForeColor = P.Sub, Padding = new Padding(S(4), S(10), 0, S(2)), BackColor = P.Window };

    Control Card(int w, params Control[] rows)
    {
        var card = new CardPanel(sc) { Width = w };
        var y = 1; // rows sit inside the 1 px border
        foreach (var r in rows) { r.Bounds = new Rectangle(1, y, w - 2, r.Height); card.Controls.Add(r); y = r.Bottom; }
        card.Height = y + 1;
        return card;
    }

    Control Row(int w, string title, string? caption, Control right) =>
        new RowPanel(title, caption, right, sc) { Width = w, Height = S(caption == null ? 52 : 62) };

    Control Pair(Control a, Control b)
    {
        var p = new Panel { BackColor = P.Card, Height = Math.Max(a.Height, b.Height) };
        a.Location = new Point(0, (p.Height - a.Height) / 2);
        b.Location = new Point(a.Right + S(10), (p.Height - b.Height) / 2);
        p.Width = b.Right;
        p.Controls.AddRange([a, b]);
        return p;
    }

    Control Tiles(int w, LookTile a, LookTile b)
    {
        var p = new Panel { BackColor = P.Card, Size = new Size(w - 2, a.Height + S(24)) };
        var tw = (w - S(16) * 2 - S(10)) / 2;
        a.Bounds = new Rectangle(S(16), S(14), tw, a.Height);
        b.Bounds = new Rectangle(a.Right + S(10), S(14), tw, b.Height);
        p.Controls.AddRange([a, b]);
        return p;
    }

    internal static GraphicsPath Round(RectangleF r, float rad)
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

    internal static Graphics Smooth(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        return g;
    }

    internal static void Center(Graphics g, string text, Font f, Color c, RectangleF r)
    {
        using var b = new SolidBrush(c);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, f, b, r, sf);
    }

    // ---- controls ----

    internal abstract class Painted : Control
    {
        protected readonly float sc;
        protected int S(float px) => (int)Math.Round(px * sc);
        protected Painted(float sc)
        {
            this.sc = sc;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = P.Card;
        }
    }

    // Rounded card; its rows sit inside the rounded edge and it draws the hairlines between them.
    internal class CardPanel : Painted
    {
        public CardPanel(float sc) : base(sc) { BackColor = P.Window; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Smooth(e.Graphics);
            g.Clear(P.Window);
            using var path = Round(new RectangleF(.5f, .5f, Width - 1, Height - 1), S(10));
            using (var b = new SolidBrush(P.Card)) g.FillPath(b, path);
            using var pen = new Pen(P.Line);
            g.DrawPath(pen, path);
            foreach (var c in Controls.Cast<Control>().OrderBy(c => c.Top).SkipLast(1))
                g.DrawLine(pen, S(16), c.Bottom, Width - S(16), c.Bottom);
        }
    }

    class RowPanel : Painted
    {
        readonly string title;
        string? caption;
        readonly Control right;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string? CaptionText { get => caption; set { caption = value; Invalidate(); } }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Alert { get; set; } // caption in orange
        public RowPanel(string title, string? caption, Control right, float sc) : base(sc)
        {
            (this.title, this.caption, this.right) = (title, caption, right);
            Controls.Add(right);
        }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            right.Location = new Point(Width - S(16) - right.Width, (Height - right.Height) / 2);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Smooth(e.Graphics);
            g.Clear(P.Card);
            using var t = new SolidBrush(P.Fg);
            using var c = new SolidBrush(Alert ? P.Orange : P.Sub);
            var th = g.MeasureString(title, Title).Height;
            if (caption == null) { g.DrawString(title, Title, t, S(14), (Height - th) / 2); return; }
            var ch = g.MeasureString(caption, Caption).Height;
            var top = (Height - th - ch + S(2)) / 2;
            g.DrawString(title, Title, t, S(14), top);
            g.DrawString(caption, Caption, c, S(14), top + th - S(2));
        }
    }

    internal class Header : Painted
    {
        static readonly Bitmap? AppLogo = LoadLogo();
        static Bitmap? LoadLogo()
        {
            try { return Icon.ExtractIcon(Environment.ProcessPath!, 0, 128)?.ToBitmap(); }
            catch { return null; }
        }
        string title, sub;
        public void Set(string title, string sub) { (this.title, this.sub) = (title, sub); Invalidate(); }
        public Header(float sc, string title = "Settings", string? sub = null) : base(sc) { BackColor = P.Window; (this.title, this.sub) = (title, sub ?? $"Tracker Buddy {Updater.Version}"); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Smooth(e.Graphics);
            g.Clear(P.Window);
            var logo = new RectangleF(0, S(8), S(40), S(40));
            if (AppLogo != null) // the app's own icon, same as the taskbar and title bar
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(AppLogo, logo);
            }
            else
            {
            using (var lp = Round(logo, S(12))) using (var lb = new SolidBrush(Color.FromArgb(8, 8, 10))) g.FillPath(lb, lp);
            var green = Color.FromArgb(52, 255, 160);
            var pill = new RectangleF(logo.X + S(5), logo.Y + S(13), S(30), S(14));
            using (var pp = Round(pill, S(7))) using (var pen = new Pen(Color.FromArgb(150, green))) g.DrawPath(pen, pp);
            using (var dot = new SolidBrush(green)) g.FillEllipse(dot, pill.X + S(4), pill.Y + S(5), S(4), S(4));
            using (var ring = new Pen(green, S(1.6f))) g.DrawEllipse(ring, pill.Right - S(11), pill.Y + S(3.5f), S(7), S(7));
            }
            using var t = new SolidBrush(P.Fg);
            using var c = new SolidBrush(P.Sub);
            g.DrawString(title, Head, t, logo.Right + S(12), S(4));
            g.DrawString(sub, Tiny, c, logo.Right + S(14), S(34));
        }
    }

    class Toggle : Painted
    {
        bool on;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public bool Checked { get => on; set { on = value; Invalidate(); } }
        public Toggle(bool on, float sc) : base(sc)
        {
            this.on = on;
            Size = new Size(S(42), S(22));
            Cursor = Cursors.Hand;
            TabStop = true;
            AccessibleRole = AccessibleRole.CheckButton;
        }
        protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); Checked = !on; }
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space) Checked = !on; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Smooth(e.Graphics);
            g.Clear(P.Card);
            var r = new RectangleF(1, 1, Width - 2, Height - 2);
            using (var path = Round(r, r.Height / 2))
            {
                if (on) { using var b = new SolidBrush(P.Brand); g.FillPath(b, path); }
                else { using var pen = new Pen(P.Sub, S(1.2f)); g.DrawPath(pen, path); }
            }
            var k = Height - S(10);
            var x = on ? Width - S(5) - k : S(5);
            using var kb = new SolidBrush(on ? P.BrandInk : P.Sub);
            g.FillEllipse(kb, x, (Height - k) / 2f, k, k);
        }
    }

    // Next multiple of the step, so 178:30 goes to 178:00 and an own goal of 160:00 can be reached.
    internal static int StepTo(int value, int dir, int step) =>
        dir > 0 ? (value / step + 1) * step : dir < 0 ? (value - 1) / step * step : value;

    // "−  8 h 30 m  +": click or hold the ends, or use the mouse wheel / arrow keys.
    class Stepper : Painted
    {
        int value;
        readonly int step, min, max;
        readonly Func<int, string> fmt;
        readonly System.Windows.Forms.Timer repeat = new();
        int dir;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public int Value { get => value; set { this.value = Math.Clamp(value, min, max); Invalidate(); Changed?.Invoke(); } }
        public event Action? Changed;
        public Stepper(int value, int step, int min, int max, Func<int, string> fmt, float sc) : base(sc)
        {
            (this.step, this.min, this.max, this.fmt) = (step, min, max, fmt);
            Value = value;
            Size = new Size(S(156), S(32));
            TabStop = true;
            repeat.Tick += (_, _) => { repeat.Interval = 60; Value = StepTo(Value, dir, step); };
        }
        Rectangle Minus => new(0, 0, Height, Height);
        Rectangle Plus => new(Width - Height, 0, Height, Height);
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            dir = Minus.Contains(e.Location) ? -1 : Plus.Contains(e.Location) ? 1 : 0;
            if (dir == 0) return;
            Value = StepTo(Value, dir, step);
            repeat.Interval = 400;
            repeat.Start();
        }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); repeat.Stop(); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); Cursor = Minus.Contains(e.Location) || Plus.Contains(e.Location) ? Cursors.Hand : Cursors.Default; }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Value = StepTo(Value, Math.Sign(e.Delta), step); }
        protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Down or Keys.Left or Keys.Right || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode is Keys.Up or Keys.Right) Value = StepTo(Value, 1, step);
            if (e.KeyCode is Keys.Down or Keys.Left) Value = StepTo(Value, -1, step);
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); repeat.Stop(); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Smooth(e.Graphics);
            g.Clear(P.Card);
            var r = new RectangleF(.5f, .5f, Width - 1, Height - 1);
            using (var path = Round(r, r.Height / 2))
            {
                using var b = new SolidBrush(FieldBg);
                g.FillPath(b, path);
                using var pen = new Pen(Focused ? P.Brand : P.Line);
                g.DrawPath(pen, path);
            }
            Center(g, "−", Body, value > min ? P.Fg : P.Faint, Minus);
            Center(g, "+", Body, value < max ? P.Fg : P.Faint, Plus);
            Center(g, fmt(value), Body, P.Fg, new RectangleF(Height, 0, Width - 2 * Height, Height));
        }
    }

    internal class Segmented : Painted
    {
        readonly string[] items;
        public string Selected { get; private set; }
        public event Action<string>? Changed;
        public Segmented(string[] items, string selected, float sc, int each = 72) : base(sc)
        {
            this.items = items;
            Selected = items.Contains(selected) ? selected : items[0];
            Size = new Size(S(each) * items.Length + S(6), S(32));
            Cursor = Cursors.Hand;
        }
        RectangleF Seg(int i) { var w = (Width - S(6)) / (float)items.Length; return new(S(3) + i * w, S(3), w, Height - S(6)); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            for (var i = 0; i < items.Length; i++) if (Seg(i).Contains(e.Location) && Selected != items[i]) { Selected = items[i]; Invalidate(); Changed?.Invoke(Selected); }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Smooth(e.Graphics);
            g.Clear(P.Card);
            using (var path = Round(new RectangleF(.5f, .5f, Width - 1, Height - 1), S(8)))
            {
                using var b = new SolidBrush(FieldBg);
                g.FillPath(b, path);
                using var pen = new Pen(P.Line);
                g.DrawPath(pen, path);
            }
            for (var i = 0; i < items.Length; i++)
            {
                var on = items[i] == Selected;
                if (on)
                {
                    using var sp = Round(Seg(i), S(6));
                    using var sb = new SolidBrush(P.Card);
                    g.FillPath(sb, sp);
                    using var pen = new Pen(P.Line);
                    g.DrawPath(pen, sp);
                }
                Center(g, items[i], on ? Body : SegOff, on ? P.Fg : P.Sub, Seg(i));
            }
        }
    }

    class LookTile : Painted
    {
        readonly string name;
        readonly bool island;
        bool selected;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public bool Selected { get => selected; set { selected = value; Invalidate(); } }
        public LookTile(string name, bool island, bool selected, float sc) : base(sc)
        {
            (this.name, this.island, this.selected) = (name, island, selected);
            Height = S(92);
            Cursor = Cursors.Hand;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Smooth(e.Graphics);
            g.Clear(P.Card);
            var r = new RectangleF(1, 1, Width - 2, Height - 2);
            using (var path = Round(r, S(10)))
            using (var pen = new Pen(selected ? P.Brand : P.Line, selected ? S(2) : 1))
                g.DrawPath(pen, path);
            var pv = new RectangleF(S(10), S(10), Width - S(20), S(48));
            using (var pp = Round(pv, S(8)))
            using (var bg = new LinearGradientBrush(pv, Color.FromArgb(59, 111, 214), Color.FromArgb(27, 58, 138), 45f))
                g.FillPath(bg, pp);
            var pill = new RectangleF(pv.X + pv.Width / 2 - S(56), pv.Y + pv.Height / 2 - S(9), S(112), S(18));
            using (var p = Round(pill, island ? S(9) : S(4)))
            using (var b = new SolidBrush(island ? Color.Black : Color.FromArgb(28, 28, 32)))
                g.FillPath(b, p);
            var accent = island ? Color.FromArgb(52, 255, 160) : Color.FromArgb(108, 203, 95);
            using (var d = new SolidBrush(accent)) g.FillEllipse(d, pill.X + S(7), pill.Y + S(6.5f), S(5), S(5));
            using (var w = new SolidBrush(Color.White)) g.FillRectangle(w, pill.X + S(17), pill.Y + S(6.5f), S(26), S(5));
            if (island) { using var rp = new Pen(accent, S(2)); g.DrawEllipse(rp, pill.Right - S(15), pill.Y + S(4), S(10), S(10)); }
            else { using var bb = new SolidBrush(accent); g.FillRectangle(bb, pill.X + S(50), pill.Y + S(7.5f), S(40), S(3)); }
            Center(g, name, Body, P.Fg, new RectangleF(0, pv.Bottom + S(2), Width, Height - pv.Bottom - S(4)));
        }
    }

    // Shows the shortcut as keycaps; click it, then press a new Ctrl/Alt combination.
    class KeyCaps : Painted
    {
        Keys keys;
        public bool Listening { get; private set; }
        public event Action<Keys>? Changed;
        public KeyCaps(Keys keys, float sc) : base(sc)
        {
            this.keys = keys;
            Size = new Size(S(160), S(30));
            Cursor = Cursors.Hand;
            TabStop = true;
        }
        protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); Listening = true; Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Listening = false; Invalidate(); }
        protected override bool IsInputKey(Keys k) => Listening || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!Listening) { if (e.KeyCode is Keys.Space or Keys.Enter) { Listening = true; Invalidate(); } return; }
            e.SuppressKeyPress = true;
            if (e.KeyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin) return;
            if (e.KeyCode == Keys.Escape) { Listening = false; Invalidate(); return; }
            if ((e.Modifiers & (Keys.Control | Keys.Alt)) == 0) return; // needs Ctrl or Alt
            keys = e.KeyData;
            Listening = false;
            Changed?.Invoke(keys);
            Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Smooth(e.Graphics);
            g.Clear(P.Card);
            if (Listening) { Center(g, "Press keys…", Body, P.Brand, new RectangleF(0, 0, Width, Height)); return; }
            var parts = Settings.Describe(keys).Split('+');
            var widths = parts.Select(p => g.MeasureString(p, Body).Width + S(10)).ToArray();
            var x = Width - widths.Sum() - S(4) * (parts.Length - 1) - 1;
            for (var i = 0; i < parts.Length; i++)
            {
                var cap = new RectangleF(x, S(2), widths[i], Height - S(6));
                using (var sp = Round(cap with { Height = cap.Height + S(2) }, S(5))) using (var sh = new SolidBrush(P.Line)) g.FillPath(sh, sp);
                using (var cp = Round(cap, S(5))) using (var cb = new SolidBrush(FieldBg)) using (var pen = new Pen(P.Line)) { g.FillPath(cb, cp); g.DrawPath(pen, cp); }
                Center(g, parts[i], Body, P.Fg, cap);
                x += widths[i] + S(4);
            }
        }
    }

    // Pill buttons: primary in the brand green, secondary outlined.
    class Btn : Painted
    {
        public bool Primary { get; }
        bool hot;
        public Btn(string text, bool primary, float sc) : base(sc)
        {
            Text = text;
            Primary = primary;
            Size = new Size(S(primary ? 104 : 96), S(36));
            Cursor = Cursors.Hand;
            BackColor = P.Window;
            TabStop = true;
        }
        public void PerformClick() => OnClick(EventArgs.Empty);
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = false; Invalidate(); }
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space) OnClick(EventArgs.Empty); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Smooth(e.Graphics);
            g.Clear(P.Window);
            var r = new RectangleF(.5f, .5f, Width - 1, Height - 1);
            using var path = Round(r, r.Height / 2);
            var fill = Primary ? (hot ? ControlPaint.Light(P.Brand, .15f) : P.Brand) : (hot ? P.Line : P.Card);
            using (var b = new SolidBrush(fill)) g.FillPath(b, path);
            if (!Primary) { using var pen = new Pen(P.Line); g.DrawPath(pen, path); }
            Center(g, Text, Body, Primary ? P.BrandInk : P.Fg, r);
        }
    }
}
