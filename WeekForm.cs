namespace TrackerBuddy;

class WeekForm : Form
{
    static Color Bg => Theme.P.Window; static Color Header => Theme.P.Header; static Color Fg => Theme.P.Fg;
    static Color Sub => Theme.P.Sub; static Color Good => Theme.P.Green; static Color Bad => Theme.P.Red; static Color Accent => Theme.P.Button;

    readonly ListView lv;
    readonly Dictionary<DateTime, Day> days;
    readonly Settings settings;
    readonly Dictionary<DateTime, TimeSpan> manual;
    readonly List<Work> work;
    readonly Button weekBtn, monthBtn, projectBtn;

    // ponytail: current week / month only, add prev/next buttons when older ones matter
    // manual = portal-entered minutes per day (not in history); added to worked, fills gaps like the card.
    // work = per-project time (local DB + manual rows) for the "By project" rows.
    public WeekForm(Dictionary<DateTime, Day> days, Settings settings, Dictionary<DateTime, TimeSpan>? manual = null, List<Work>? work = null)
    {
        this.days = days;
        this.settings = settings;
        this.manual = manual ?? new();
        this.work = work ?? new();
        Icon = Widget.AppIcon;
        Font = new Font("Segoe UI", 10f);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Bg;

        lv = new ListView
        {
            View = View.Details, Dock = DockStyle.Fill, FullRowSelect = true, BorderStyle = BorderStyle.None,
            BackColor = Bg, ForeColor = Fg, OwnerDraw = true, HeaderStyle = ColumnHeaderStyle.Nonclickable, ShowItemToolTips = true,
        };
        lv.DrawColumnHeader += (_, e) =>
        {
            using var b = new SolidBrush(Header);
            e.Graphics.FillRectangle(b, e.Bounds);
            TextRenderer.DrawText(e.Graphics, e.Header!.Text, Font, Rectangle.Inflate(e.Bounds, -6, 0), Sub, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        };
        lv.DrawItem += (_, e) => e.DrawDefault = true;
        lv.DrawSubItem += (_, e) => e.DrawDefault = true;

        weekBtn = Tab("Week", ShowWeek);
        monthBtn = Tab("Month", ShowMonth);
        projectBtn = Tab("Projects", ShowProjects);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36, Padding = new Padding(6, 4, 0, 0), BackColor = Bg };
        bar.Controls.AddRange([weekBtn, monthBtn, projectBtn]);
        Controls.Add(lv);
        Controls.Add(bar);
        ShowWeek();
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.TitleBar(this); }

    Button Tab(string text, Action show)
    {
        var b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, ForeColor = Fg, Margin = new Padding(0, 0, 6, 0) };
        b.BackColorChanged += (_, _) => b.ForeColor = b.BackColor == Accent ? Color.White : Fg; // white on the active tab
        b.FlatAppearance.BorderSize = 0;
        b.Click += (_, _) => show();
        return b;
    }

    void Begin(string title, Button active, params (string Name, int Width)[] cols)
    {
        Text = title;
        weekBtn.BackColor = active == weekBtn ? Accent : Header;
        monthBtn.BackColor = active == monthBtn ? Accent : Header;
        projectBtn.BackColor = active == projectBtn ? Accent : Header;
        lv.BeginUpdate();
        lv.Items.Clear();
        lv.Columns.Clear();
        foreach (var (name, width) in cols) lv.Columns.Add(name, width);
    }

    void End()
    {
        lv.EndUpdate();
        var rowH = lv.Items.Count > 0 ? lv.GetItemRect(0).Height : 24;
        ClientSize = new Size(640, 36 + 30 + lv.Items.Count * rowH + 4);
    }

    TimeSpan Worked(DateTime d) =>
        (days.TryGetValue(d, out var day) ? day.Worked : TimeSpan.Zero) + (manual.TryGetValue(d, out var m) ? m : TimeSpan.Zero);

    void ShowWeek()
    {
        var today = DateTime.Today;
        var monday = Calc.Monday(today);
        var required = settings.WeeklyFor(monday);
        Begin($"Tracker Buddy — week of {monday:MMM d}", weekBtn,
            ("Day", 160), ("First start", 95), ("Last stop", 95), ("Worked", 120), ($"vs {Calc.Hm(settings.Daily())}", 110));

        TimeSpan worked = default;
        for (var i = 0; i < 7; i++)
        {
            var d = monday.AddDays(i);
            var label = d.ToString("ddd, MMM d") + (d == today ? " (today)" : "") + (settings.HalfDay(d) ? " ½" : "")
                + (settings.FlexiOn(d) > 0 ? $" · flexi {Calc.Hm(TimeSpan.FromMinutes(settings.FlexiOn(d)))}" : "");
            var man = manual.TryGetValue(d, out var mm) ? mm : TimeSpan.Zero;
            var has = days.TryGetValue(d, out var day);
            if (!has && man == TimeSpan.Zero)
            {
                lv.Items.Add(new ListViewItem(new[] { label, "—", "—", "—", "" }) { ForeColor = Sub });
                continue;
            }
            var dayWorked = Worked(d);
            var diff = dayWorked - settings.Daily(d);
            worked += dayWorked;
            var workedText = Calc.Hm(dayWorked) + (man > TimeSpan.Zero ? $" (+{(int)man.TotalMinutes}m)" : "");
            var item = new ListViewItem(new[] { label, has ? day!.First.ToString("h:mm tt") : "—", has ? day!.Last.ToString("h:mm tt") : "—", workedText, Calc.Signed(diff) })
            { UseItemStyleForSubItems = false };
            item.SubItems[4].ForeColor = diff < TimeSpan.Zero ? Bad : Good;
            lv.Items.Add(item);
        }
        Total("Week", "", worked, required);
        End();
    }

    void ShowMonth()
    {
        var first = Calc.MonthStart(DateTime.Today);
        var next = first.AddMonths(1);
        Begin($"Tracker Buddy — {first:MMMM yyyy}", monthBtn, ("Week", 185), ("Days", 55), ("Avg / day", 145), ("Worked", 145), ("vs week", 100));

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
            var label = $"{from:MMM d} – {to.AddDays(-1):MMM d}" + (whole ? "" : " (part)") + (monday == Calc.Monday(DateTime.Today) ? " ◂" : "");
            if (inWeek.Count == 0)
            {
                lv.Items.Add(new ListViewItem(new[] { label, "—", "—", "—", "" }) { ForeColor = Sub });
                continue;
            }
            // Edge weeks get the daily targets of their own weekdays (half days included) instead of the week's
            var target = whole ? settings.WeeklyFor(monday) : Enumerable.Range(0, (to - from).Days).Select(i => from.AddDays(i))
                .Where(d => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)).Aggregate(TimeSpan.Zero, (sum, d) => sum + settings.Daily(d));
            var diff = w - target;
            var item = new ListViewItem(new[] { label, $"{inWeek.Count}", Calc.Hm(w / inWeek.Count), Calc.Hm(w), Calc.Signed(diff) })
            { UseItemStyleForSubItems = false };
            item.SubItems[4].ForeColor = diff < TimeSpan.Zero ? Bad : Good;
            lv.Items.Add(item);
        }
        var monthly = settings.MonthlyFor(first);
        var total = Total("Month", daysWorked > 0 ? $"{daysWorked}" : "", worked, monthly);
        // Cricket-style: current rate vs required rate. Both leave today out, so today's unfinished hours don't drag C down.
        var today = Worked(DateTime.Today);
        var pastDays = daysWorked - (today > TimeSpan.Zero ? 1 : 0);
        if (worked < monthly && Calc.NeedPerDay(monthly, worked - today, DateTime.Today) is TimeSpan need)
        {
            if (pastDays > 0)
            {
                var now = (worked - today) / pastDays;
                total.SubItems[2].Text = $"C {Calc.Hm(now)} · R {Calc.Hm(need)}";
                total.SubItems[2].ForeColor = now >= need ? Good : Bad;
                total.ToolTipText = $"Current {Calc.Hm(now)}/day over {pastDays} days before today · Required {Calc.Hm(need)}/day (Mon–Fri, from today) to reach {Calc.Hm(monthly)}";
            }
            else
            {
                total.SubItems[2].Text = $"R {Calc.Hm(need)}";
                total.ToolTipText = $"Required {Calc.Hm(need)}/day (Mon–Fri, from today) to reach {Calc.Hm(monthly)}";
            }
        }
        End();
    }

    ListViewItem Total(string label, string days, TimeSpan worked, TimeSpan required)
    {
        var left = required - worked;
        var total = new ListViewItem(new[] { label, days, "", $"{Calc.Hm(worked)} / {Calc.Hm(required)}", left > TimeSpan.Zero ? $"{Calc.Hm(left)} left" : $"+{Calc.Hm(-left)} over" })
        { Font = new Font(Font, FontStyle.Bold), UseItemStyleForSubItems = false };
        foreach (ListViewItem.ListViewSubItem sub in total.SubItems) sub.Font = total.Font;
        total.SubItems[4].ForeColor = left > TimeSpan.Zero ? Bad : Good;
        lv.Items.Add(total);
        return total;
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
        Begin($"Tracker Buddy — projects", projectBtn, ("Project", 230), ("This week", 100), ("", 55), ($"{first:MMMM}", 100), ("", 55));
        var weekSum = week.Values.Aggregate(TimeSpan.Zero, (sum, t) => sum + t);
        var monthSum = month.Values.Aggregate(TimeSpan.Zero, (sum, t) => sum + t);
        static string Pct(TimeSpan t, TimeSpan all) => all > TimeSpan.Zero && t > TimeSpan.Zero ? $"{t / all:P0}" : "";
        foreach (var name in week.Keys.Union(month.Keys).OrderByDescending(n => month.GetValueOrDefault(n)).ThenByDescending(n => week.GetValueOrDefault(n)))
        {
            var (w, m) = (week.GetValueOrDefault(name), month.GetValueOrDefault(name));
            var item = new ListViewItem(new[] { name, w > TimeSpan.Zero ? Calc.Hm(w) : "—", Pct(w, weekSum), m > TimeSpan.Zero ? Calc.Hm(m) : "—", Pct(m, monthSum) })
            { UseItemStyleForSubItems = false, ToolTipText = name };
            item.SubItems[2].ForeColor = item.SubItems[4].ForeColor = Sub;
            lv.Items.Add(item);
        }
        if (lv.Items.Count == 0) lv.Items.Add(new ListViewItem("No tracked time yet") { ForeColor = Sub });
        var total = new ListViewItem(new[] { "Total", Calc.Hm(weekSum), "", Calc.Hm(monthSum), "" }) { Font = new Font(Font, FontStyle.Bold) };
        lv.Items.Add(total);
        End();
    }
}
