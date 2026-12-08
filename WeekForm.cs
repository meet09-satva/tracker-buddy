using static TrackerBuddy.SettingsForm;

namespace TrackerBuddy;

// Week / Month / Projects in the same style as Settings: header, segmented tabs, one rounded card holding a table.
class WeekForm : Form
{
    static Palette P => Theme.P;
    static Color Good => Theme.BrandText;
    static Color Bad => P.Red;

    readonly Dictionary<DateTime, Day> days;
    readonly Settings settings;
    readonly Dictionary<DateTime, TimeSpan> manual;
    readonly List<Work> work;
    readonly float sc;
    readonly Header header;
    readonly Segmented tabs;
    readonly Table table;
    int S(float px) => (int)Math.Round(px * sc);

    // ponytail: current week / month only, add prev/next buttons when older ones matter
    // manual = portal-entered minutes per day (not in history); added to worked, fills gaps like the card.
    // work = per-project time (local DB + manual rows) for the Projects tab.
    public WeekForm(Dictionary<DateTime, Day> days, Settings settings, Dictionary<DateTime, TimeSpan>? manual = null, List<Work>? work = null)
    {
        this.days = days;
        this.settings = settings;
        this.manual = manual ?? new();
        this.work = work ?? new();
        sc = DeviceDpi / 96f;
        Icon = Widget.AppIcon;
        Text = "Tracker Buddy";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = P.Window;
        KeyPreview = true;

        header = new Header(sc, "This week", "") { Location = new Point(S(20), S(10)), Size = new Size(S(360), S(56)) };
        tabs = new Segmented(["Week", "Month", "Projects"], "Week", sc) { BackColor = P.Window };
        tabs.Changed += t => { if (t == "Week") ShowWeek(); else if (t == "Month") ShowMonth(); else ShowProjects(); };
        table = new Table(sc) { Location = new Point(S(20), header.Bottom + S(10)) };
        Controls.AddRange([header, tabs, table]);
        ShowWeek();
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.TitleBar(this); }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData == Keys.Escape) { Close(); return true; }
        return base.ProcessDialogKey(keyData);
    }

    void Show(string title, string sub, (string Name, int Width, bool Right)[] cols, List<Table.Row> rows)
    {
        Text = $"Tracker Buddy — {title}";
        header.Set(title, sub);
        table.Set(cols.Select(c => (c.Name, S(c.Width), c.Right)).ToArray(), rows);
        var width = table.Right + S(20);
        tabs.Location = new Point(width - S(20) - tabs.Width, header.Top + (header.Height - tabs.Height) / 2 + S(4));
        header.Width = tabs.Left - header.Left - S(10);
        ClientSize = new Size(width, table.Bottom + S(20));
    }

    TimeSpan Worked(DateTime d) =>
        (days.TryGetValue(d, out var day) ? day.Worked : TimeSpan.Zero) + (manual.TryGetValue(d, out var m) ? m : TimeSpan.Zero);

    static Color?[] Colored(int n, int col, Color c) { var a = new Color?[n]; a[col] = c; return a; }

    // Day-off tag for the Day column: festival name, or own leave (pink), "applied" until approved.
    (string Text, Color? Color) OffTag(DateTime d)
    {
        if (DaysOff.Weekday(d) && settings.Holidays.TryGetValue(Settings.Key(d), out var name))
            return ("  " + name, Theme.IsDark ? Color.FromArgb(255, 225, 77) : Color.FromArgb(217, 119, 6));
        var share = settings.LeaveOn(d);
        if (share == 0) return ("", null);
        var approved = settings.Leave.First(x => x.From <= d.Date && d.Date <= x.To).Approved;
        return ((share < 1 ? "  ½ leave" : "  Leave") + (approved ? "" : " · applied"),
            Theme.IsDark ? Color.FromArgb(255, 79, 216) : Color.FromArgb(219, 39, 119));
    }

    void ShowWeek()
    {
        var today = DateTime.Today;
        var monday = Calc.Monday(today);
        var required = settings.WeeklyFor(monday);
        var rows = new List<Table.Row>();
        TimeSpan worked = default;
        for (var i = 0; i < 7; i++)
        {
            var d = monday.AddDays(i);
            var label = d.ToString("ddd, MMM d") + (settings.HalfDay(d) ? "  ½ day" : "")
                + (settings.FlexiOn(d) > 0 ? $"  flexi {Calc.Hm(TimeSpan.FromMinutes(settings.FlexiOn(d)))}" : "");
            var off = OffTag(d);
            label += off.Text;
            var man = manual.TryGetValue(d, out var mm) ? mm : TimeSpan.Zero;
            var has = days.TryGetValue(d, out var day);
            if (!has && man == TimeSpan.Zero)
            {
                rows.Add(new([label, "—", "—", "—", ""], off.Color is Color oc ? Colored(5, 0, oc) : null, Faint: true, Today: d == today));
                continue;
            }
            var dayWorked = Worked(d);
            var diff = dayWorked - settings.Daily(d);
            worked += dayWorked;
            var workedText = Calc.Hm(dayWorked) + (man > TimeSpan.Zero ? $"  +{(int)man.TotalMinutes}m" : "");
            var colors = Colored(5, 4, diff < TimeSpan.Zero ? Bad : Good);
            colors[0] = off.Color;
            rows.Add(new([label, has ? day!.First.ToString("h:mm tt") : "—", has ? day!.Last.ToString("h:mm tt") : "—", workedText, Calc.Signed(diff)],
                colors, Today: d == today));
        }
        rows.Add(Total("Week", "", worked, required));
        var left = required - worked;
        Show("This week", $"Week of {monday:MMM d} · {Calc.Hm(worked)} of {Calc.Hm(required)}" + (left > TimeSpan.Zero ? $" · {Calc.Hm(left)} to go" : " · done"),
            [("Day", 250, false), ("First start", 100, true), ("Last stop", 100, true), ("Worked", 110, true), ($"vs {Calc.Hm(settings.Daily())}", 90, true)], rows);
    }

    void ShowMonth()
    {
        var first = Calc.MonthStart(DateTime.Today);
        var next = first.AddMonths(1);
        var rows = new List<Table.Row>();
        TimeSpan worked = default;
        var daysWorked = 0;
        for (var monday = Calc.Monday(first); monday < next; monday = monday.AddDays(7))
        {
            var from = monday < first ? first : monday;
            var to = monday.AddDays(7) > next ? next : monday.AddDays(7);
            var inWeek = Enumerable.Range(0, (to - from).Days).Select(i => Worked(from.AddDays(i))).Where(t => t > TimeSpan.Zero).ToList();
            var w = inWeek.Aggregate(TimeSpan.Zero, (sum, t) => sum + t);
            worked += w;
            daysWorked += inWeek.Count;
            var whole = from == monday && to == monday.AddDays(7);
            var label = $"{from:MMM d} – {to.AddDays(-1):MMM d}" + (whole ? "" : "  part");
            var current = monday == Calc.Monday(DateTime.Today);
            if (inWeek.Count == 0) { rows.Add(new([label, "—", "—", "—", ""], Faint: true, Today: current)); continue; }
            // Edge weeks get the daily targets of their own weekdays (half days included) instead of the week's
            var target = whole ? settings.WeeklyFor(monday) : Enumerable.Range(0, (to - from).Days).Select(i => from.AddDays(i))
                .Where(d => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)).Aggregate(TimeSpan.Zero, (sum, d) => sum + settings.Daily(d));
            var diff = w - target;
            rows.Add(new([label, $"{inWeek.Count}", Calc.Hm(w / inWeek.Count), Calc.Hm(w), Calc.Signed(diff)], Colored(5, 4, diff < TimeSpan.Zero ? Bad : Good), Today: current));
        }
        var monthly = settings.MonthlyFor(first);
        var total = Total("Month", daysWorked > 0 ? $"{daysWorked}" : "", worked, monthly);
        // Cricket-style: current rate vs required rate. Both leave today out, so today's unfinished hours don't drag C down.
        var today = Worked(DateTime.Today);
        var pastDays = daysWorked - (today > TimeSpan.Zero ? 1 : 0);
        if (worked < monthly && Calc.NeedPerDay(monthly, worked - today, DateTime.Today, settings.Off) is TimeSpan need)
        {
            if (pastDays > 0)
            {
                var now = (worked - today) / pastDays;
                total.Cells[2] = $"C {Calc.Hm(now)} · R {Calc.Hm(need)}";
                total.Colors![2] = now >= need ? Good : Bad;
                total = total with { Tip = $"Current {Calc.Hm(now)}/day over {pastDays} days before today · Required {Calc.Hm(need)}/day (Mon–Fri, from today) to reach {Calc.Hm(monthly)}" };
            }
            else
            {
                total.Cells[2] = $"R {Calc.Hm(need)}";
                total = total with { Tip = $"Required {Calc.Hm(need)}/day (Mon–Fri, from today) to reach {Calc.Hm(monthly)}" };
            }
        }
        rows.Add(total);
        var left = monthly - worked;
        Show($"{first:MMMM yyyy}", $"{Calc.Hm(worked)} of {Calc.Hm(monthly)}" + (left > TimeSpan.Zero ? $" · {Calc.Hm(left)} to go" : " · goal reached"),
            [("Week", 200, false), ("Days", 60, true), ("Avg / day", 150, true), ("Worked", 100, true), ("vs week", 90, true)], rows);
    }

    Table.Row Total(string label, string count, TimeSpan worked, TimeSpan required)
    {
        var left = required - worked;
        return new([label, count, "", $"{Calc.Hm(worked)} / {Calc.Hm(required)}", left > TimeSpan.Zero ? $"{Calc.Hm(left)} left" : $"+{Calc.Hm(-left)} over"],
            Colored(5, 4, left > TimeSpan.Zero ? Bad : Good), Bold: true);
    }

    TimeSpan Sum(DateTime from, DateTime to) =>
        Enumerable.Range(0, (to - from).Days).Aggregate(TimeSpan.Zero, (sum, i) => sum + Worked(from.AddDays(i)));

    // Hours per project in [from, to); whatever the totals have but the DB can't attribute (logs wiped on logout) is "Other".
    Dictionary<string, TimeSpan> ByProject(DateTime from, DateTime to)
    {
        var byProject = work.Where(w => w.Date >= from && w.Date < to)
            .GroupBy(w => w.Project)
            .ToDictionary(g => g.Key, g => g.Aggregate(TimeSpan.Zero, (sum, w) => sum + w.Dur));
        var other = Sum(from, to) - byProject.Values.Aggregate(TimeSpan.Zero, (sum, t) => sum + t);
        if (other >= TimeSpan.FromMinutes(1)) byProject["Other"] = byProject.GetValueOrDefault("Other") + other;
        return byProject.Where(p => p.Value >= TimeSpan.FromMinutes(1)).ToDictionary();
    }

    void ShowProjects()
    {
        var monday = Calc.Monday(DateTime.Today);
        var first = Calc.MonthStart(DateTime.Today);
        var week = ByProject(monday, monday.AddDays(7));
        var month = ByProject(first, first.AddMonths(1));
        var weekSum = week.Values.Aggregate(TimeSpan.Zero, (sum, t) => sum + t);
        var monthSum = month.Values.Aggregate(TimeSpan.Zero, (sum, t) => sum + t);
        static string Pct(TimeSpan t, TimeSpan all) => all > TimeSpan.Zero && t > TimeSpan.Zero ? $"{t / all:P0}" : "";
        var rows = new List<Table.Row>();
        foreach (var name in week.Keys.Union(month.Keys).OrderByDescending(n => month.GetValueOrDefault(n)).ThenByDescending(n => week.GetValueOrDefault(n)))
        {
            var (w, m) = (week.GetValueOrDefault(name), month.GetValueOrDefault(name));
            var colors = new Color?[5];
            colors[2] = colors[4] = P.Sub;
            rows.Add(new([name, w > TimeSpan.Zero ? Calc.Hm(w) : "—", Pct(w, weekSum), m > TimeSpan.Zero ? Calc.Hm(m) : "—", Pct(m, monthSum)], colors, Tip: name));
        }
        if (rows.Count == 0) rows.Add(new(["No tracked time yet", "", "", "", ""], Faint: true));
        rows.Add(new(["Total", Calc.Hm(weekSum), "", Calc.Hm(monthSum), ""], Bold: true));
        Show("Projects", $"This week {Calc.Hm(weekSum)} · {first:MMMM} {Calc.Hm(monthSum)}",
            [("Project", 250, false), ("This week", 100, true), ("", 60, true), ($"{first:MMMM}", 100, true), ("", 60, true)], rows);
    }

    // A table inside a rounded card: header labels, hairlines between rows, today's row tinted, a bold total row.
    class Table : Painted
    {
        public record Row(string[] Cells, Color?[]? Colors = null, bool Bold = false, bool Faint = false, string? Tip = null, bool Today = false);

        (string Name, int Width, bool Right)[] cols = [];
        List<Row> rows = [];
        readonly ToolTip tip = new();
        int tipRow = -1;
        int Pad => S(16);
        int HeadH => S(36);
        int RowH => S(38);
        static readonly Font Cell = new(Text1, 10f), CellBold = new(SettingsForm.Semi, 10f), HeadF = new(SettingsForm.Semi, 9f);

        public Table(float sc) : base(sc) { BackColor = P.Window; }

        public void Set((string, int, bool)[] cols, List<Row> rows)
        {
            (this.cols, this.rows) = (cols, rows);
            Size = new Size(cols.Sum(c => c.Item2) + 2 * Pad, HeadH + rows.Count * RowH + S(6));
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var i = (e.Y - HeadH) / RowH;
            if (e.Y < HeadH || i >= rows.Count) i = -1;
            if (i == tipRow) return;
            tipRow = i;
            if (i >= 0 && rows[i].Tip is string t) tip.Show(t, this, e.X + S(12), e.Y + S(16), 6000);
            else tip.Hide(this);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Smooth(e.Graphics);
            g.Clear(P.Window);
            var card = new RectangleF(.5f, .5f, Width - 1, Height - 1);
            using (var path = Round(card, S(12)))
            {
                using var b = new SolidBrush(P.Card);
                g.FillPath(b, path);
                using var pen = new Pen(P.Line);
                g.DrawPath(pen, path);
            }
            using var line = new Pen(P.Line);
            var sf = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            void Text(string s, Font f, Color c, float x, float y, float w, float h, bool right)
            {
                sf.Alignment = right ? StringAlignment.Far : StringAlignment.Near;
                using var br = new SolidBrush(c);
                g.DrawString(s, f, br, new RectangleF(x, y, w, h), sf);
            }

            var x0 = Pad;
            foreach (var (name, w, right) in cols) { Text(name, HeadF, P.Sub, x0, 0, w, HeadH, right); x0 += w; }
            g.DrawLine(line, Pad, HeadH, Width - Pad, HeadH);

            for (var i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                var y = HeadH + i * RowH;
                if (r.Bold) // total: a stronger rule above
                {
                    using var strong = new Pen(P.Sub);
                    g.DrawLine(strong, Pad, y, Width - Pad, y);
                }
                else if (i > 0) g.DrawLine(line, Pad, y, Width - Pad, y);
                if (r.Today)
                {
                    using var tp = Round(new RectangleF(S(6), y + S(3), Width - S(12), RowH - S(6)), S(8));
                    using var tb = new SolidBrush(Color.FromArgb(Theme.IsDark ? 26 : 30, P.Brand));
                    g.FillPath(tb, tp);
                    using var dot = new SolidBrush(P.Brand);
                    g.FillEllipse(dot, S(7), y + RowH / 2f - S(2.5f), S(5), S(5));
                }
                var x = Pad;
                for (var c = 0; c < cols.Length && c < r.Cells.Length; c++)
                {
                    var color = r.Colors?[c] ?? (r.Faint ? P.Faint : P.Fg);
                    Text(r.Cells[c], r.Bold || r.Today && c == 0 ? CellBold : Cell, color, x, y, cols[c].Width, RowH, cols[c].Right);
                    x += cols[c].Width;
                }
            }
        }
    }
}
