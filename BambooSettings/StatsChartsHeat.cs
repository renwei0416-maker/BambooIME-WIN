using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>Windows physical QWERTY heat map (number row, staggered letters, wide bottom keys).</summary>
    public sealed class StatsHeatmapCard : StatsCard
    {
        private sealed class KeySlot
        {
            public RectangleF Bounds;
            public StatsKey Key;
            public string Display = "";
            public double Percent;
        }

        private readonly List<KeySlot> _slots = new List<KeySlot>();
        private int _hover = -1;
        private long _totalPresses;

        public StatsHeatmapCard(Palette palette) : base(palette)
        {
            AccessibleName = "按键热力图";
            Height = 432;
            MinimumSize = new Size(560, 432);
        }

        private static string DisplayName(StatsKey key)
        {
            switch (key.Id)
            {
                case "shift": return "Shift";
                case "backspace": return "退格";
                case "enter": return "回车";
                case "space": return "空格";
                case "comma": return "，";
                case "period": return "。";
                case "punct": return "其他标点";
                default:
                    return string.IsNullOrEmpty(key.Label) ? key.Id : StatsFormat.KeyLabel(key.Label);
            }
        }

        protected override void OnReportChanged()
        {
            _hover = -1;
            _totalPresses = Report.Metrics.KeyPresses;
            if (_totalPresses <= 0)
            {
                foreach (StatsKey key in Report.Keys) _totalPresses += key.Count;
            }
            List<StatsKey> top = new List<StatsKey>();
            foreach (StatsKey key in Report.Keys) if (key.Count > 0 && key.Row >= 0) top.Add(key);
            top.Sort(delegate(StatsKey a, StatsKey b) { return b.Count.CompareTo(a.Count); });
            string summary = "有效按键 " + StatsFormat.Number(_totalPresses) + " 次";
            if (top.Count > 0)
            {
                summary += "；最高 " + DisplayName(top[0]) + " " + StatsFormat.Number(top[0].Count) + " 次（" +
                    Percent(top[0].Count, _totalPresses) + "）";
            }
            AccessibleDescription = "按键热力，QWERTY 键盘数字行与字母区。" + summary + "。";
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int hit = -1;
            for (int i = 0; i < _slots.Count; i++)
                if (_slots[i].Bounds.Contains(e.Location)) { hit = i; break; }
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
            _slots.Clear();
            long total = Report.Metrics.KeyPresses;
            if (total <= 0) foreach (StatsKey k in Report.Keys) total += k.Count;
            long max = 0, punct = 0;
            foreach (StatsKey key in Report.Keys)
            {
                if (key.Row >= 0 && key.Count > max) max = key.Count;
                if (string.Equals(key.Id, "punct", StringComparison.OrdinalIgnoreCase)) punct = key.Count;
            }
            Color brand = StatsChartStyle.Brand(P);
            using (Font title = UiFont(12f, FontStyle.Bold))
            using (Font sub = UiFont(8.5f, FontStyle.Regular))
            using (Font keyFont = UiFont(9.5f, FontStyle.Bold))
            using (Font countFont = UiFont(8.5f, FontStyle.Regular))
            using (Font foot = UiFont(8.5f, FontStyle.Regular))
            using (Font tip = UiFont(9f, FontStyle.Regular))
            {
                DrawText(g, "按键热力", title, P.Text, new Rectangle(22, 15, 160, 26));
                string summary = "有效按键 " + StatsFormat.Number(total) + " 次 · 按占全部有效按键的比例着色";
                DrawText(g, summary, sub, P.Muted, new Rectangle(Width - 440, 20, 418, 20),
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

                float gap = 6f, keyH = 46f, rowGap = 8f, unit;
                int left = 24, right = Width - 24;
                unit = (right - left - gap * 9f) / 10f;
                if (unit < 20f) unit = 20f;
                float top = 88f;
                StatsKey[] rowKeys = new StatsKey[5];
                for (int row = 0; row <= 4; row++)
                {
                    float totalUnits = 0f;
                    foreach (StatsKey key in Report.Keys) if (key.Row == row) totalUnits += (float)key.Weight;
                    int count = 0;
                    foreach (StatsKey key in Report.Keys) if (key.Row == row) count++;
                    float rowWidth = totalUnits * unit + Math.Max(0, count - 1) * gap;
                    float x = (Width - rowWidth) / 2f;
                    float y = top + row * (keyH + rowGap);
                    foreach (StatsKey key in Report.Keys)
                    {
                        if (key.Row != row) continue;
                        float width = (float)key.Weight * unit;
                        RectangleF rect = new RectangleF(x, y, width, keyH);
                        double ratio = max > 0 ? key.Count / (double)max : 0;
                        Color back = StatsChartStyle.Heat(P, ratio);
                        Color ink = StatsChartStyle.HeatText(P, ratio);
                        UiKit.FillRound(g, back, Rectangle.Round(rect), 5);
                        string name = DisplayName(key);
                        DrawText(g, name, keyFont, ink, new Rectangle((int)Math.Round(x), (int)y + 4, (int)Math.Round(width), 20),
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                        Color countInk = key.Count > 0 ? ink : UiKit.Blend(P.Text3, back, 0.25);
                        DrawText(g, StatsFormat.Number(key.Count), countFont, countInk,
                            new Rectangle((int)Math.Round(x), (int)y + 23, (int)Math.Round(width), 18),
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                        _slots.Add(new KeySlot
                        {
                            Bounds = rect, Key = key, Display = name,
                            Percent = total > 0 ? key.Count * 100.0 / total : 0
                        });
                        x += width + gap;
                    }
                }
                int footerY = Height - 44;
                string other = "其他标点  " + StatsFormat.Number(punct) + " 次 · " + Percent(punct, total);
                DrawText(g, other, foot, P.Muted, new Rectangle(24, footerY, 330, 22));
                int legendW = 142;
                int lx = Width - 24 - legendW;
                DrawText(g, "少", foot, P.Muted, new Rectangle(lx, footerY, 18, 22));
                Rectangle gradRect = new Rectangle(lx + 22, footerY + 7, 80, 8);
                using (LinearGradientBrush grad = new LinearGradientBrush(new Rectangle(gradRect.X - 1, gradRect.Y - 1, gradRect.Width + 2, gradRect.Height + 2),
                    StatsChartStyle.Heat(P, 0), StatsChartStyle.Heat(P, 1), 0f))
                    g.FillRectangle(grad, gradRect);
                UiKit.DrawRound(g, P.Border, gradRect, 4, 1f);
                DrawText(g, "多", foot, P.Muted, new Rectangle(lr(gradRect), footerY, 24, 22));
                if (_hover >= 0 && _hover < _slots.Count)
                {
                    KeySlot slot = _slots[_hover];
                    string text = slot.Display + " · " + StatsFormat.Number(slot.Key.Count) + " 次 · " +
                        slot.Percent.ToString("0.0", CultureInfo.InvariantCulture) + "%";
                    int tw = Measure(g, text, tip) + 22;
                    int tx = (int)Math.Round(slot.Bounds.X + slot.Bounds.Width / 2f - tw / 2f);
                    tx = Math.Max(16, Math.Min(Width - tw - 16, tx));
                    int ty = (int)slot.Bounds.Top - 32;
                    if (ty < 44) ty = (int)slot.Bounds.Bottom + 6;
                    Rectangle tipRect = new Rectangle(tx, ty, tw, 26);
                    UiKit.FillRound(g, P.Text, tipRect, 6);
                    DrawText(g, text, tip, P.Bg, tipRect,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
            }
        }

        private static int lr(Rectangle r) { return r.Right + 8; }
    }

    /// <summary>All-time schema top three. Independent of the selected report range.</summary>
    public sealed class StatsSchemaCard : StatsCard
    {
        public StatsSchemaCard(Palette palette) : base(palette)
        {
            AccessibleName = "方案使用排行";
            Height = 320;
            MinimumSize = new Size(560, 140);
        }

        protected override void OnReportChanged()
        {
            int total;
            List<StatsSchema> top = StatsReportMath.TopSchemas(Report, out total);
            if (top.Count == 0)
            {
                AccessibleDescription = "方案使用：暂无方案使用记录。此排行固定为全部时间，不随所选区间变化。";
                return;
            }
            string[] names = new string[top.Count];
            for (int i = 0; i < top.Count; i++)
                names[i] = top[i].DisplayName + " " + StatsFormat.Number(top[i].Entries) + " 次";
            AccessibleDescription = "方案使用固定为全部时间，共 " + total + " 个方案；前" + top.Count + "名：" +
                string.Join("，", names) + "。";
        }

        public override void SetReport(StatsReport report)
        {
            Report = report ?? new StatsReport();
            int total;
            StatsReportMath.TopSchemas(Report, out total);
            Height = StatsReportMath.SchemaCardHeight(Report);
            OnReportChanged();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(P.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            DrawSurface(g);
            int totalWithData;
            List<StatsSchema> top = StatsReportMath.TopSchemas(Report, out totalWithData);
            Color brand = StatsChartStyle.Brand(P);
            using (Font title = UiFont(12f, FontStyle.Bold))
            using (Font sub = UiFont(8.5f, FontStyle.Regular))
            using (Font rankFont = UiFont(9.5f, FontStyle.Bold))
            using (Font nameFont = UiFont(10.5f, FontStyle.Bold))
            using (Font detail = UiFont(8.5f, FontStyle.Regular))
            using (Font pct = UiFont(10f, FontStyle.Bold))
            using (Font empty = UiFont(10f, FontStyle.Bold))
            {
                DrawText(g, "方案使用", title, P.Text, new Rectangle(22, 15, 180, 26));
                DrawText(g, "固定全部时间 · 按提交次数取前三", sub, P.Muted, new Rectangle(Width - 360, 20, 338, 20),
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                if (top.Count == 0)
                {
                    DrawText(g, "还没有方案使用记录", empty, P.Text, new Rectangle(24, 66, Width - 48, 26));
                    DrawText(g, "使用 BambooIME 的 Rime 方案上屏后，这里会显示最常用的前三个方案。", detail, P.Muted,
                        new Rectangle(24, 96, Width - 48, 22));
                    return;
                }
                long schemaTotal = 0;
                foreach (StatsSchema s in Report.Schemas) if (s.Entries > 0) schemaTotal += s.Entries;
                for (int i = 0; i < top.Count; i++)
                {
                    StatsSchema s = top[i];
                    int y = 68 + i * 68;
                    Rectangle badge = new Rectangle(24, y + 7, 28, 28);
                    UiKit.FillRound(g, StatsChartStyle.Soft(P), badge, 14);
                    DrawText(g, (i + 1).ToString(CultureInfo.InvariantCulture), rankFont, brand, badge,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    DrawText(g, s.DisplayName, nameFont, P.Text, new Rectangle(64, y + 2, Width - 64 - 24 - 112, 25));
                    DrawText(g, StatsFormat.Number(s.Entries) + " 次 · " + StatsFormat.Number(s.Chars) + " 字 · 最近使用 " +
                        StatsFormat.LastUsed(s.LastUsed, Report.Today), detail, P.Muted,
                        new Rectangle(64, y + 26, Width - 64 - 24, 20));
                    DrawText(g, Percent(s.Entries, schemaTotal), pct, brand, new Rectangle(Width - 24 - 104, y + 6, 104, 24),
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                    Rectangle track = new Rectangle(64, y + 52, Width - 64 - 24, 6);
                    UiKit.FillRound(g, StatsChartStyle.Track(P), track, 3);
                    int fill = schemaTotal > 0 ? (int)Math.Round(track.Width * Math.Min(1.0, s.Entries / (double)schemaTotal)) : 0;
                    if (fill > 0)
                        UiKit.FillRound(g, brand, new Rectangle(track.X, track.Y, Math.Max(6, fill), track.Height), 3);
                }
                if (totalWithData > 3)
                {
                    DrawText(g, "另有 " + (totalWithData - 3).ToString(CultureInfo.InvariantCulture) + " 个方案 · 仅展示使用最多的前 3 个",
                        sub, P.Muted, new Rectangle(24, 68 + top.Count * 68 + 4, Width - 48, 22));
                }
            }
        }
    }
}
