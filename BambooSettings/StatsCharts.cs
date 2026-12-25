using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace BambooIME
{
    public sealed class StatsTrendPoint
    {
        public string Label = "";
        public string FullLabel = "";
        public long Value;
        public long Entries;
    }

    public sealed class StatsTrendData
    {
        public readonly List<StatsTrendPoint> Points = new List<StatsTrendPoint>();
        public string Granularity = "日";
    }

    /// <summary>Presentation math only. All collection and accounting live in WeaselServer.</summary>
    public static class StatsReportMath
    {
        private static DateTime ParseDay(string value)
        {
            DateTime date;
            return DateTime.TryParseExact(value ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out date) ? date : DateTime.MinValue;
        }

        public static StatsTrendData BuildTrend(StatsReport report)
        {
            StatsTrendData result = new StatsTrendData();
            if (report == null) return result;
            DateTime first = DateTime.MinValue, last = DateTime.MinValue;
            foreach (StatsDay day in report.Days)
            {
                DateTime date = ParseDay(day.Day);
                if (date == DateTime.MinValue) continue;
                if (first == DateTime.MinValue || date < first) first = date;
                if (last == DateTime.MinValue || date > last) last = date;
            }
            if (first == DateTime.MinValue) return result;
            double span = (last - first).TotalDays;
            bool aggregate = report.RangeDays == 0 && span > 31;
            bool yearly = aggregate && span > 731;
            if (!aggregate)
            {
                foreach (StatsDay day in report.Days)
                {
                    DateTime date = ParseDay(day.Day);
                    if (date == DateTime.MinValue) continue;
                    result.Points.Add(new StatsTrendPoint
                    {
                        Label = date.ToString("M/d", CultureInfo.InvariantCulture),
                        FullLabel = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        Value = day.Chars, Entries = day.Entries
                    });
                }
                result.Granularity = "日";
                return result;
            }
            Dictionary<string, StatsTrendPoint> index = new Dictionary<string, StatsTrendPoint>();
            foreach (StatsDay day in report.Days)
            {
                DateTime date = ParseDay(day.Day);
                if (date == DateTime.MinValue) continue;
                string key = yearly ? date.ToString("yyyy", CultureInfo.InvariantCulture)
                    : date.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                StatsTrendPoint point;
                if (!index.TryGetValue(key, out point))
                {
                    point = new StatsTrendPoint();
                    if (yearly)
                    {
                        point.Label = key;
                        point.FullLabel = key + "年";
                    }
                    else
                    {
                        point.Label = first.Year == last.Year
                            ? date.ToString("M月", CultureInfo.InvariantCulture)
                            : date.ToString("yy/M", CultureInfo.InvariantCulture);
                        point.FullLabel = date.ToString("yyyy年M月", CultureInfo.InvariantCulture);
                    }
                    index[key] = point;
                    result.Points.Add(point);
                }
                point.Value += day.Chars;
                point.Entries += day.Entries;
            }
            result.Granularity = yearly ? "年" : "月";
            return result;
        }

        public static long NiceCeiling(long max)
        {
            if (max <= 0) return 0;
            double magnitude = Math.Pow(10, Math.Floor(Math.Log10((double)max)));
            double fraction = max / magnitude;
            double nice = fraction <= 1 ? 1 : fraction <= 2 ? 2 : fraction <= 5 ? 5 : 10;
            return (long)Math.Ceiling(nice * magnitude);
        }

        public static List<StatsSchema> TopSchemas(StatsReport report, out int totalWithData)
        {
            List<StatsSchema> list = new List<StatsSchema>();
            totalWithData = 0;
            if (report == null) return list;
            foreach (StatsSchema schema in report.Schemas)
            {
                if (schema.Entries <= 0 && schema.Chars <= 0) continue;
                list.Add(schema);
                totalWithData++;
            }
            list.Sort(delegate(StatsSchema a, StatsSchema b)
            {
                int byEntries = b.Entries.CompareTo(a.Entries);
                if (byEntries != 0) return byEntries;
                int byChars = b.Chars.CompareTo(a.Chars);
                if (byChars != 0) return byChars;
                int byUsed = b.LastUsed.CompareTo(a.LastUsed);
                if (byUsed != 0) return byUsed;
                return string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCulture);
            });
            if (list.Count > 3) list.RemoveRange(3, list.Count - 3);
            return list;
        }

        public static int SchemaCardHeight(StatsReport report)
        {
            int total;
            List<StatsSchema> top = TopSchemas(report, out total);
            if (top.Count == 0) return 140;
            return 70 + top.Count * 68 + (total > 3 ? 32 : 8);
        }
    }

    public static class StatsChartStyle
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static bool IsDark(Palette p)
        {
            return p.Bg.GetBrightness() < 0.5f;
        }

        /// <summary>Brand bamboo green used for charts in both light and dark palettes.</summary>
        public static Color Brand(Palette p)
        {
            return ColorTranslator.FromHtml(IsDark(p) ? "#7ACD9C" : "#236A41");
        }

        public static Color Soft(Palette p)
        {
            return UiKit.Blend(Brand(p), p.Surface, IsDark(p) ? 0.82 : 0.89);
        }

        public static Color Track(Palette p)
        {
            return UiKit.Blend(p.Border, p.Surface, IsDark(p) ? 0.42 : 0.28);
        }

        public static Color Grid(Palette p)
        {
            return UiKit.Blend(p.Border, p.Surface, 0.45);
        }

        public static Color Donut(Palette p, int index)
        {
            if (IsDark(p))
            {
                switch (index)
                {
                    case 0: return ColorTranslator.FromHtml("#7ACD9C");
                    case 1: return ColorTranslator.FromHtml("#55B5A2");
                    case 2: return ColorTranslator.FromHtml("#8FB9A5");
                    case 3: return ColorTranslator.FromHtml("#5F8778");
                    default: return ColorTranslator.FromHtml("#3E5D52");
                }
            }
            switch (index)
            {
                case 0: return ColorTranslator.FromHtml("#236A41");
                case 1: return ColorTranslator.FromHtml("#2A9585");
                case 2: return ColorTranslator.FromHtml("#5E9F87");
                case 3: return ColorTranslator.FromHtml("#557F6D");
                default: return ColorTranslator.FromHtml("#94AA9F");
            }
        }

        public static Color Heat(Palette p, double ratio)
        {
            ratio = Math.Max(0, Math.Min(1, ratio));
            if (IsDark(p))
            {
                Color low = ColorTranslator.FromHtml("#20382B");
                Color high = ColorTranslator.FromHtml("#7ACD9C");
                return UiKit.Blend(low, high, Math.Pow(ratio, 0.85));
            }
            else
            {
                Color low = ColorTranslator.FromHtml("#E7F2EB");
                Color high = ColorTranslator.FromHtml("#236A41");
                return UiKit.Blend(low, high, Math.Pow(ratio, 0.85));
            }
        }

        public static Color HeatText(Palette p, double ratio)
        {
            if (IsDark(p)) return ratio >= 0.52 ? ColorTranslator.FromHtml("#0B2418") : p.Text;
            return ratio >= 0.46 ? Color.White : p.Text;
        }

        public static GraphicsPath RoundTop(RectangleF r, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            radius = Math.Max(0, Math.Min(radius, Math.Min(r.Width, r.Height) / 2f));
            if (radius < 0.5f) { path.AddRectangle(r); return path; }
            float d = radius * 2f;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddLine(r.Right, r.Bottom, r.X, r.Bottom);
            path.CloseFigure();
            return path;
        }
    }

    /// <summary>Common card shell for the GDI+ charts (no external chart dependency).</summary>
    public abstract class StatsCard : Control
    {
        protected readonly Palette P;
        protected StatsReport Report = new StatsReport();

        protected StatsCard(Palette palette)
        {
            P = palette;
            BackColor = P.Bg;
            DoubleBuffered = true;
            ResizeRedraw = true;
            TabStop = false;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        public virtual void SetReport(StatsReport report)
        {
            Report = report ?? new StatsReport();
            OnReportChanged();
            Invalidate();
        }

        protected virtual void OnReportChanged() { }

        protected static Font UiFont(float size, FontStyle style)
        {
            return new Font("Microsoft YaHei UI", size, style, GraphicsUnit.Point);
        }

        protected static void DrawText(Graphics g, string text, Font font, Color color, Rectangle bounds)
        {
            DrawText(g, text, font, color, bounds, TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected static void DrawText(Graphics g, string text, Font font, Color color, Rectangle bounds,
            TextFormatFlags flags)
        {
            TextRenderer.DrawText(g, text ?? "", font, bounds, color, flags | TextFormatFlags.NoPrefix);
        }

        protected static int Measure(Graphics g, string text, Font font)
        {
            return TextRenderer.MeasureText(g, text ?? "", font, new Size(4096, 256),
                TextFormatFlags.NoPrefix).Width;
        }

        protected void DrawSurface(Graphics g)
        {
            Rectangle bounds = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
            UiKit.FillRound(g, P.Surface, bounds, 8);
            UiKit.DrawRound(g, P.Border, bounds, 8, 1f);
        }

        protected static string Percent(long part, long total)
        {
            if (total <= 0) return "0.0%";
            return (part * 100.0 / total).ToString("0.0", CultureInfo.InvariantCulture) + "%";
        }
    }

    /// <summary>Top overview card: range totals, today, keyboard and voice.</summary>
    public sealed class StatsHeroCard : StatsCard
    {
        public StatsHeroCard(Palette palette) : base(palette)
        {
            AccessibleName = "输入总览";
            MinimumSize = new Size(560, 164);
            Height = 168;
        }

        protected override void OnReportChanged()
        {
            AccessibleDescription = string.Format(CultureInfo.InvariantCulture,
                "{0}输入 {1} 字，{2} 次；键盘 {3} 字，语音 {4} 字，今日 {5} 字。",
                Report.RangeLabel, StatsFormat.Number(Report.Totals.Chars), StatsFormat.Number(Report.Totals.Entries),
                StatsFormat.Number(Report.Keyboard.Chars), StatsFormat.Number(Report.Voice.Chars),
                StatsFormat.Number(Report.TodayChars));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(P.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = Width, h = Height;
            Rectangle bounds = new Rectangle(0, 0, Math.Max(1, w - 1), Math.Max(1, h - 1));
            Color brand = StatsChartStyle.Brand(P);
            Color start = UiKit.Blend(brand, P.Surface, StatsChartStyle.IsDark(P) ? 0.86 : 0.90);
            using (GraphicsPath path = UiKit.RoundRect(bounds, 8))
            using (LinearGradientBrush brush = new LinearGradientBrush(new Rectangle(bounds.X, bounds.Y, bounds.Width + 1, bounds.Height + 1),
                start, P.Surface, 0f))
            {
                g.FillPath(brush, path);
            }
            UiKit.DrawRound(g, P.Border, bounds, 8, 1f);
            using (Font title = UiFont(10f, FontStyle.Bold))
            using (Font badge = UiFont(8f, FontStyle.Bold))
            using (Font big = UiFont(30f, FontStyle.Bold))
            using (Font unit = UiFont(10f, FontStyle.Bold))
            using (Font label = UiFont(9f, FontStyle.Regular))
            using (Font colTitle = UiFont(9f, FontStyle.Regular))
            using (Font colValue = UiFont(17f, FontStyle.Bold))
            {
                DrawText(g, "区间输入总览", title, P.Text, new Rectangle(22, 15, 280, 24));
                string badgeText = "仅本机统计";
                int bw = Math.Max(82, Measure(g, badgeText, badge) + 20);
                Rectangle badgeRect = new Rectangle(w - 22 - bw, 15, bw, 24);
                UiKit.FillRound(g, brand, badgeRect, 12);
                DrawText(g, badgeText, badge,
                    StatsChartStyle.IsDark(P) ? ColorTranslator.FromHtml("#0B2418") : Color.White,
                    badgeRect, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

                string number = StatsFormat.Number(Report.Totals.Chars);
                int numberW = Measure(g, number, big);
                DrawText(g, number, big, P.Text, new Rectangle(20, 46, numberW + 8, 54));
                DrawText(g, "字", unit, brand, new Rectangle(24 + numberW, 72, 40, 24));
                DrawText(g, "区间输入字数", label, P.Muted, new Rectangle(24, 105, 220, 20));
                DrawText(g, "今日 " + StatsFormat.Number(Report.TodayChars) + " 字  ·  " +
                    StatsFormat.Number(Report.TodayEntries) + " 次输入", label, P.Muted, new Rectangle(24, 128, 330, 20));

                int rw = Math.Min(344, Math.Max(220, (int)(w * 0.38)));
                int rx = w - 22 - rw;
                using (Pen divider = new Pen(StatsChartStyle.Grid(P), 1f))
                    g.DrawLine(divider, rx - 18, 42, rx - 18, h - 26);
                int colW = rw / 2;
                DrawSource(g, rx, 45, colW, "键盘输入", Report.Keyboard, brand, colTitle, colValue, label, unit);
                DrawSource(g, rx + colW, 45, colW, "语音输入", Report.Voice, brand, colTitle, colValue, label, unit);
            }
        }

        private void DrawSource(Graphics g, int x, int y, int width, string title, StatsTotals totals,
            Color brand, Font titleFont, Font valueFont, Font labelFont, Font unitFont)
        {
            DrawText(g, title, titleFont, P.Muted, new Rectangle(x, y, width - 8, 20));
            string value = StatsFormat.Number(totals.Chars);
            int textW = Measure(g, value, valueFont);
            DrawText(g, value, valueFont, P.Text, new Rectangle(x, y + 20, textW + 4, 30));
            DrawText(g, "字", unitFont, brand, new Rectangle(x + textW + 7, y + 30, 26, 18));
            DrawText(g, StatsFormat.Number(totals.Entries) + " 次输入", labelFont, P.Muted,
                new Rectangle(x, y + 53, width - 8, 20));
        }
    }

    /// <summary>Six metric tiles. Null metrics stay visible as an em dash, never as a fake zero.</summary>
    public sealed class StatsMetricGrid : StatsCard
    {
        public StatsMetricGrid(Palette palette) : base(palette)
        {
            AccessibleName = "六项输入指标";
            Height = 220;
            MinimumSize = new Size(560, 220);
        }

        protected override void OnReportChanged()
        {
            StatsMetrics m = Report.Metrics;
            AccessibleDescription = string.Format(CultureInfo.InvariantCulture,
                "平均速度 {0} 字每分钟，最高速度 {1} 字每分钟，击键速度 {2} 次每秒，平均码长 {3} 键每字，按键 {4} 次，活跃 {5} 天。",
                StatsFormat.Metric(m.AverageSpeed, "0.0"), StatsFormat.Metric(m.PeakSpeed, "N0"),
                StatsFormat.Metric(m.KeystrokeRate, "0.00"), StatsFormat.Metric(m.CodeLength, "0.00"),
                StatsFormat.Number(m.KeyPresses), Report.ActiveDays);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(P.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int gap = 12;
            int tileW = Math.Max(120, (Width - gap * 2) / 3);
            int tileH = 104;
            StatsMetrics m = Report.Metrics;
            string[] names = { "平均速度", "最高速度", "击键速度", "平均码长", "按键次数", "活跃天数" };
            string[] values = {
                StatsFormat.Metric(m.AverageSpeed, "0.0"), StatsFormat.Metric(m.PeakSpeed, "N0"),
                StatsFormat.Metric(m.KeystrokeRate, "0.00"), StatsFormat.Metric(m.CodeLength, "0.00"),
                StatsFormat.Number(m.KeyPresses), StatsFormat.Number(Report.ActiveDays)
            };
            string[] units = {
                m.AverageSpeed.HasValue ? "字/分钟" : "", m.PeakSpeed.HasValue ? "字/分钟" : "",
                m.KeystrokeRate.HasValue ? "次/秒" : "", m.CodeLength.HasValue ? "键/字" : "",
                "次", "天"
            };
            string[] hints = {
                "参与速度窗口的键盘汉字 ÷ 活跃提交时间", "10 秒滑动窗口峰值 · 至少 5 字",
                "有效击键 ÷ 活跃秒数 · 不含语音", "编码按键 ÷ 编码产出的汉字",
                "区间内有效键盘按键次数", "区间内确有输入记录的自然日数"
            };
            using (Font label = UiFont(9.5f, FontStyle.Regular))
            using (Font big = UiFont(20f, FontStyle.Bold))
            using (Font unit = UiFont(8.5f, FontStyle.Regular))
            using (Font hint = UiFont(8.5f, FontStyle.Regular))
            using (SolidBrush dot = new SolidBrush(StatsChartStyle.Brand(P)))
            {
                for (int i = 0; i < 6; i++)
                {
                    int col = i % 3, row = i / 3;
                    Rectangle r = new Rectangle(col * (tileW + gap), row * (tileH + gap), tileW, tileH);
                    UiKit.FillRound(g, P.Surface, r, 8);
                    UiKit.DrawRound(g, P.Border, r, 8, 1f);
                    g.FillEllipse(dot, r.X + 16, r.Y + 18, 5, 5);
                    DrawText(g, names[i], label, P.Muted, new Rectangle(r.X + 27, r.Y + 10, r.Width - 42, 22));
                    string value = values[i];
                    int valueW = Measure(g, value, big);
                    DrawText(g, value, big, P.Text, new Rectangle(r.X + 15, r.Y + 33, valueW + 4, 34));
                    if (units[i].Length > 0)
                        DrawText(g, units[i], unit, P.Muted, new Rectangle(r.X + 21 + valueW, r.Y + 43, r.Width - valueW - 30, 20));
                    DrawText(g, hints[i], hint, P.Text3, new Rectangle(r.X + 16, r.Y + 76, r.Width - 30, 20),
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                }
            }
        }
    }

    /// <summary>Bar chart of committed Han characters. Hover reveals exact day/month/year values.</summary>
    public sealed class StatsTrendCard : StatsCard
    {
        private struct BarSlot
        {
            public RectangleF Column;
            public RectangleF Bar;
            public StatsTrendPoint Point;
        }

        private readonly List<BarSlot> _slots = new List<BarSlot>();
        private int _hover = -1;
        private int _plotLeft, _plotRight;

        public StatsTrendCard(Palette palette) : base(palette)
        {
            AccessibleName = "输入趋势柱状图";
            Height = 300;
            MinimumSize = new Size(560, 280);
        }

        protected override void OnReportChanged()
        {
            _hover = -1;
            StatsTrendData data = StatsReportMath.BuildTrend(Report);
            long max = 0, total = 0;
            foreach (StatsTrendPoint p in data.Points) { if (p.Value > max) max = p.Value; total += p.Value; }
            AccessibleDescription = data.Points.Count == 0 || max == 0
                ? Report.RangeLabel + "输入趋势：暂无输入记录。"
                : string.Format(CultureInfo.InvariantCulture, "{0}输入趋势，按{1}汇总，共 {2} 字，单{1}最高 {3} 字。",
                    Report.RangeLabel, data.Granularity, StatsFormat.Number(total), StatsFormat.Number(max));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int hit = -1;
            foreach (BarSlot s in _slots)
                if (s.Column.Contains(e.Location)) { hit = _slots.IndexOf(s); break; }
            if (hit != _hover) { _hover = hit; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover != -1) { _hover = -1; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(P.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            DrawSurface(g);
            StatsTrendData data = StatsReportMath.BuildTrend(Report);
            long max = 0, total = 0;
            foreach (StatsTrendPoint p in data.Points) { if (p.Value > max) max = p.Value; total += p.Value; }
            Color brand = StatsChartStyle.Brand(P);
            Color grid = StatsChartStyle.Grid(P);
            using (Font title = UiFont(12f, FontStyle.Bold))
            using (Font sub = UiFont(8.5f, FontStyle.Regular))
            using (Font tick = UiFont(8f, FontStyle.Regular))
            using (Font empty = UiFont(10f, FontStyle.Bold))
            using (Font emptyHint = UiFont(8.5f, FontStyle.Regular))
            using (Font tip = UiFont(9f, FontStyle.Regular))
            {
                DrawText(g, "输入趋势", title, P.Text, new Rectangle(22, 15, 180, 26));
                string summary = "按" + data.Granularity + "汇总 · 共 " + StatsFormat.Number(total) + " 字";
                DrawText(g, summary, sub, P.Muted, new Rectangle(Width - 330, 20, 308, 20),
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                int left = 64, right = Width - 24, top = 88, bottom = Height - 48;
                _plotLeft = left; _plotRight = right;
                int plotW = Math.Max(20, right - left), plotH = Math.Max(20, bottom - top);
                _slots.Clear();
                using (Pen gridPen = new Pen(grid, 1f))
                {
                    g.DrawLine(gridPen, left, bottom, right, bottom);
                }
                if (data.Points.Count == 0 || max == 0)
                {
                    DrawText(g, "还没有输入记录", empty, P.Text, new Rectangle(left, top + plotH / 2 - 26, plotW, 26),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    DrawText(g, "开始用 BambooIME 打字后，这里会出现每天的输入节奏。", emptyHint, P.Muted,
                        new Rectangle(left, top + plotH / 2 + 2, plotW, 22),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    return;
                }
                long niceMax = StatsReportMath.NiceCeiling(max);
                using (Pen gridPen = new Pen(grid, 1f))
                {
                    for (int i = 1; i <= 2; i++)
                    {
                        double val = niceMax * i / 2.0;
                        int y = (int)Math.Round(bottom - plotH * (val / niceMax));
                        g.DrawLine(gridPen, left, y, right, y);
                        string text = val >= 10 ? val.ToString("N0", CultureInfo.InvariantCulture)
                            : val.ToString("0.#", CultureInfo.InvariantCulture);
                        DrawText(g, text, tick, P.Muted, new Rectangle(2, y - 9, left - 10, 18),
                            TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                    }
                }
                DrawText(g, "0", tick, P.Muted, new Rectangle(2, bottom - 9, left - 10, 18),
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                int n = data.Points.Count;
                float slotW = plotW / (float)n;
                float barW = Math.Max(2f, Math.Min(46f, slotW * 0.62f));
                for (int i = 0; i < n; i++)
                {
                    StatsTrendPoint point = data.Points[i];
                    float columnX = left + i * slotW;
                    float barX = columnX + (slotW - barW) / 2f;
                    float bh = point.Value <= 0 ? 0 : Math.Max(2f, (float)(plotH * (point.Value / (double)niceMax)));
                    RectangleF barRect = new RectangleF(barX, bottom - bh, barW, bh);
                    if (bh > 0)
                    {
                        using (GraphicsPath path = StatsChartStyle.RoundTop(barRect, Math.Min(4f, barW / 2f)))
                        using (LinearGradientBrush brush = new LinearGradientBrush(new RectangleF(barX, bottom - Math.Max(bh, 2f), barW, Math.Max(bh, 2f)),
                            brand, UiKit.Blend(brand, P.Surface, StatsChartStyle.IsDark(P) ? 0.48 : 0.28), 90f))
                            g.FillPath(brush, path);
                    }
                    _slots.Add(new BarSlot
                    {
                        Column = new RectangleF(columnX, top - 8, slotW, plotH + 24),
                        Bar = barRect, Point = point
                    });
                }
                int step = Math.Max(1, (int)Math.Ceiling(n / 7.0));
                List<int> labelIndices = new List<int>();
                for (int i = 0; i < n; i += step) labelIndices.Add(i);
                if (labelIndices[labelIndices.Count - 1] != n - 1) labelIndices.Add(n - 1);
                foreach (int i in labelIndices)
                {
                    float cx = left + i * slotW + slotW / 2f;
                    int lw = 68;
                    DrawText(g, data.Points[i].Label, tick, P.Muted,
                        new Rectangle((int)Math.Round(cx) - lw / 2, bottom + 7, lw, 20),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                }
                if (_hover >= 0 && _hover < _slots.Count)
                {
                    BarSlot s = _slots[_hover];
                    using (Pen guide = new Pen(UiKit.Blend(brand, P.Surface, StatsChartStyle.IsDark(P) ? 0.62 : 0.72), 1f))
                        g.DrawLine(guide, s.Column.X + s.Column.Width / 2f, top - 4, s.Column.X + s.Column.Width / 2f, bottom);
                    string text = s.Point.FullLabel + " · " + StatsFormat.Number(s.Point.Value) + " 字 · " +
                        StatsFormat.Number(s.Point.Entries) + " 次提交";
                    int tw = Measure(g, text, tip) + 22;
                    int tx = (int)Math.Round(s.Column.X + s.Column.Width / 2f - tw / 2f);
                    tx = Math.Max(16, Math.Min(Width - tw - 16, tx));
                    Rectangle tipRect = new Rectangle(tx, top - 31, tw, 26);
                    UiKit.FillRound(g, P.Text, tipRect, 6);
                    DrawText(g, text, tip, P.Bg, tipRect,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
            }
        }
    }

    /// <summary>Donut of Han characters per committed segment (one through five-plus).</summary>
    public sealed class StatsDonutCard : StatsCard
    {
        private readonly float[] _cx = new float[5];
        private readonly double[] _sweep = new double[5];
        private readonly long[] _entries = new long[5];
        private readonly long[] _chars = new long[5];
        private readonly long[] _entriesByBucket = new long[5];
        private readonly long[] _charsByBucket = new long[5];
        private float _centerX, _centerY, _radius, _thickness;
        private int _hover = -1;
        private Point _lastMouse;

        public StatsDonutCard(Palette palette) : base(palette)
        {
            AccessibleName = "输入分布环形图";
            Height = 300;
            MinimumSize = new Size(580, 280);
        }

        protected override void OnReportChanged()
        {
            _hover = -1;
            for (int i = 0; i < 5; i++) { _entriesByBucket[i] = 0; _charsByBucket[i] = 0; }
            foreach (StatsBucket b in Report.Buckets)
            {
                int index = Math.Max(1, Math.Min(5, b.Bucket)) - 1;
                _entriesByBucket[index] += b.Entries;
                _charsByBucket[index] += b.Chars;
            }
            long total = 0;
            for (int i = 0; i < 5; i++) total += _entriesByBucket[i];
            string[] parts = new string[5];
            for (int i = 0; i < 5; i++)
                parts[i] = StatsFormat.BucketLabel(i + 1) + " " + Percent(_entriesByBucket[i], total) + "， " +
                    StatsFormat.Number(_entriesByBucket[i]) + " 次";
            AccessibleDescription = "输入分布，共 " + StatsFormat.Number(total) + " 次提交：" + string.Join("；", parts) + "。";
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _lastMouse = e.Location;
            int hit = HitTest(e.Location);
            if (hit != _hover) { _hover = hit; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover != -1) { _hover = -1; Invalidate(); }
        }

        private int HitTest(Point p)
        {
            float dx = p.X - _centerX, dy = p.Y - _centerY;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            float inner = _radius - _thickness / 2f, outer = _radius + _thickness / 2f;
            if (dist < inner - 2 || dist > outer + 2) return -1;
            double angle = Math.Atan2(dy, dx) * 180.0 / Math.PI + 90.0;
            while (angle < 0) angle += 360.0;
            double cursor = 0;
            for (int i = 0; i < 5; i++)
            {
                cursor += _sweep[i];
                if (angle <= cursor) return _sweep[i] > 0 ? i : -1;
            }
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(P.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            DrawSurface(g);
            long total = 0;
            for (int i = 0; i < 5; i++) total += _entriesByBucket[i];
            const int areaW = 260;
            _centerX = 24 + areaW / 2f;
            _centerY = 178f;
            _radius = 79f;
            _thickness = 25f;
            float outer = _radius + _thickness / 2f;
            RectangleF outerRect = new RectangleF(_centerX - outer, _centerY - outer, outer * 2f, outer * 2f);
            Color brand = StatsChartStyle.Brand(P);
            using (Font title = UiFont(12f, FontStyle.Bold))
            using (Font sub = UiFont(8.5f, FontStyle.Regular))
            using (Font centerBig = UiFont(20f, FontStyle.Bold))
            using (Font centerSmall = UiFont(8.5f, FontStyle.Regular))
            using (Font legend = UiFont(9.5f, FontStyle.Regular))
            using (Font legendSub = UiFont(8.5f, FontStyle.Regular))
            using (Font tip = UiFont(9f, FontStyle.Regular))
            {
                DrawText(g, "输入分布", title, P.Text, new Rectangle(22, 15, 180, 26));
                DrawText(g, "按提交次数 · 每段汉字数", sub, P.Muted, new Rectangle(Width - 300, 20, 278, 20),
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                using (Pen trackPen = new Pen(StatsChartStyle.Track(P), _thickness))
                    g.DrawEllipse(trackPen, outerRect);
                double start = -90.0;
                for (int i = 0; i < 5; i++)
                {
                    _cx[i] = (float)start;
                    _sweep[i] = total > 0 ? 360.0 * _entriesByBucket[i] / total : 0;
                    if (_sweep[i] > 0)
                    {
                        using (Pen pen = new Pen(StatsChartStyle.Donut(P, i), _thickness))
                        {
                            if (_sweep[i] >= 359.999) g.DrawEllipse(pen, outerRect);
                            else g.DrawArc(pen, outerRect, (float)start, (float)_sweep[i]);
                        }
                    }
                    start += _sweep[i];
                }
                if (total > 0)
                {
                    string n = StatsFormat.Number(total);
                    DrawText(g, n, centerBig, P.Text, new Rectangle((int)_centerX - 86, (int)_centerY - 25, 172, 34),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    DrawText(g, "次提交", centerSmall, P.Muted, new Rectangle((int)_centerX - 60, (int)_centerY + 10, 120, 20),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
                else
                {
                    DrawText(g, "暂无数据", centerBig, P.Text3, new Rectangle((int)_centerX - 86, (int)_centerY - 22, 172, 30),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    DrawText(g, "还没有提交记录", centerSmall, P.Muted, new Rectangle((int)_centerX - 86, (int)_centerY + 9, 172, 20),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
                for (int i = 0; i < 5; i++)
                {
                    int lx = 304, ly = 88 + i * 36;
                    using (SolidBrush dot = new SolidBrush(StatsChartStyle.Donut(P, i)))
                        g.FillEllipse(dot, lx, ly + 6, 10, 10);
                    DrawText(g, StatsFormat.BucketLabel(i + 1), legend, P.Text, new Rectangle(lx + 19, ly, 140, 21));
                    string detail = Percent(_entriesByBucket[i], total) + " · " +
                        StatsFormat.Number(_entriesByBucket[i]) + " 次 · " + StatsFormat.Number(_charsByBucket[i]) + " 字";
                    DrawText(g, detail, legendSub, P.Muted, new Rectangle(lx + 19, ly + 18, Width - lx - 38, 18));
                }
                if (_hover >= 0 && _hover < 5)
                {
                    string text = StatsFormat.BucketLabel(_hover + 1) + " · " + Percent(_entriesByBucket[_hover], total) +
                        " · " + StatsFormat.Number(_entriesByBucket[_hover]) + " 次 · " +
                        StatsFormat.Number(_charsByBucket[_hover]) + " 字";
                    int tw = Measure(g, text, tip) + 22;
                    int tx = Math.Max(16, Math.Min(Width - tw - 16, _lastMouse.X + 14));
                    int ty = _lastMouse.Y - 34;
                    if (ty < 12) ty = _lastMouse.Y + 14;
                    Rectangle tipRect = new Rectangle(tx, ty, tw, 26);
                    UiKit.FillRound(g, P.Text, tipRect, 6);
                    DrawText(g, text, tip, P.Bg, tipRect,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
            }
        }
    }
}
