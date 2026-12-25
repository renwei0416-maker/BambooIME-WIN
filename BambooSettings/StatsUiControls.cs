using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>n27 输入报告顶部：仅本机统计徽标 + 7 / 30 / 全部区间选择 + 刷新。</summary>
    public sealed class StatsRangeToolbar : Control
    {
        private readonly Palette _p;
        private readonly Rectangle[] _segments = new Rectangle[3];
        private Rectangle _refresh;
        private int _days = StatsClient.RangeWeek;
        private int _hover = -1;
        private bool _hoverRefresh;

        public event Action<int> RangeChanged;
        public event Action RefreshRequested;
        public int SelectedDays { get { return _days; } }

        public StatsRangeToolbar(Palette palette)
        {
            _p = palette;
            Height = 40;
            BackColor = palette.Bg;
            TabStop = true;
            AccessibleName = "输入报告时间范围";
            AccessibleDescription = "近 7 天、近 30 天或全部时间。";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        }

        public void SetDays(int days)
        {
            if (days != 7 && days != 30 && days != 0) days = 7;
            if (_days == days) return;
            _days = days;
            Invalidate();
        }

        private void LayoutParts()
        {
            int x = Math.Max(0, Width - 58 - 228);
            _segments[0] = new Rectangle(x + 2, 5, 70, 30);
            _segments[1] = new Rectangle(x + 72, 5, 74, 30);
            _segments[2] = new Rectangle(x + 146, 5, 80, 30);
            _refresh = new Rectangle(Math.Max(0, Width - 50), 5, 48, 30);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutParts(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            LayoutParts();
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.Clear(_p.Bg);
            using (Font badgeFont = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold))
            using (Font segFont = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold))
            {
                string badge = "●  仅本机统计";
                int bw = Math.Max(108, TextRenderer.MeasureText(g, badge, badgeFont, new Size(400, 40), TextFormatFlags.NoPadding).Width + 24);
                Rectangle br = new Rectangle(0, 4, Math.Min(bw, Math.Max(80, Width - 300)), 32);
                UiKit.FillRound(g, UiKit.Blend(_p.Surface, _p.Accent, 0.11), br, 16);
                UiKit.DrawRound(g, UiKit.Blend(_p.Border, _p.Accent, 0.28), br, 16, 1f);
                TextRenderer.DrawText(g, badge, badgeFont, br, _p.Accent,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

                Rectangle track = new Rectangle(_segments[0].X - 2, 3, 230, 34);
                UiKit.FillRound(g, _p.Surface, track, 17);
                UiKit.DrawRound(g, _p.Border, track, 17, 1f);
                string[] labels = { "近 7 天", "近 30 天", "全部" };
                int[] values = { 7, 30, 0 };
                for (int i = 0; i < 3; i++)
                {
                    bool on = _days == values[i];
                    if (on) UiKit.FillRound(g, _p.ButtonBg, _segments[i], 15);
                    else if (_hover == i) UiKit.FillRound(g, _p.Selection, _segments[i], 15);
                    TextRenderer.DrawText(g, labels[i], segFont, _segments[i], on ? _p.ButtonText : _p.Muted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                }
                Color refreshColor = _hoverRefresh ? _p.Accent : _p.Muted;
                TextRenderer.DrawText(g, "刷新", segFont, _refresh, refreshColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }
            if (Focused)
            {
                Rectangle focus = new Rectangle(0, 1, Math.Max(1, Width - 1), Math.Max(1, Height - 3));
                using (Pen pen = new Pen(UiKit.Blend(_p.Border, _p.Accent, 0.55f), 1f))
                using (GraphicsPath path = UiKit.RoundRect(focus, 8))
                    g.DrawPath(pen, path);
            }
        }

        private bool Hit(Rectangle r) { return r.Contains(PointToClient(Cursor.Position)); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int hover = -1;
            for (int i = 0; i < _segments.Length; i++) if (_segments[i].Contains(e.Location)) hover = i;
            bool refresh = _refresh.Contains(e.Location);
            if (hover != _hover || refresh != _hoverRefresh)
            {
                _hover = hover; _hoverRefresh = refresh;
                Cursor = hover >= 0 || refresh ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_hover != -1 || _hoverRefresh) { _hover = -1; _hoverRefresh = false; Cursor = Cursors.Default; Invalidate(); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                Focus();
                int[] values = { 7, 30, 0 };
                for (int i = 0; i < 3; i++)
                {
                    if (_segments[i].Contains(e.Location))
                    {
                        if (_days != values[i])
                        {
                            _days = values[i];
                            Invalidate();
                            if (RangeChanged != null) RangeChanged(_days);
                        }
                        break;
                    }
                }
                if (_refresh.Contains(e.Location) && RefreshRequested != null) RefreshRequested();
            }
            base.OnMouseDown(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right)
            {
                int[] values = { 7, 30, 0 };
                int idx = Array.IndexOf(values, _days);
                if (idx < 0) idx = 0;
                idx = e.KeyCode == Keys.Left ? Math.Max(0, idx - 1) : Math.Min(2, idx + 1);
                if (_days != values[idx])
                {
                    _days = values[idx]; Invalidate();
                    if (RangeChanged != null) RangeChanged(_days);
                }
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.F5 && RefreshRequested != null)
            {
                RefreshRequested(); e.Handled = true;
            }
            base.OnKeyDown(e);
        }
    }

    /// <summary>页面内联提示条；错误用危险色，其余用品牌色。</summary>
    public sealed class StatsNoticeBar : Control
    {
        private readonly Palette _p;
        private string _message = "";
        private bool _danger;

        public string Message { get { return _message; } }
        public StatsNoticeBar(Palette palette)
        {
            _p = palette;
            Height = 42;
            BackColor = palette.Bg;
            TabStop = false;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void SetMessage(string message, bool danger)
        {
            _message = message ?? "";
            _danger = danger;
            Visible = _message.Length > 0;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(_p.Bg);
            if (_message.Length == 0) return;
            Color point = _danger ? _p.Danger : _p.Accent;
            Rectangle r = new Rectangle(0, 2, Width - 1, Height - 5);
            UiKit.FillRound(g, UiKit.Blend(_p.Surface, point, 0.13), r, 7);
            UiKit.DrawRound(g, UiKit.Blend(_p.Border, point, 0.38), r, 7, 1f);
            using (Font f = new Font("Microsoft YaHei UI", 9f))
            using (SolidBrush dot = new SolidBrush(point))
                g.FillEllipse(dot, 15, r.Y + r.Height / 2 - 3, 6, 6);
            using (Font f = new Font("Microsoft YaHei UI", 9f))
                TextRenderer.DrawText(g, _message, f, new Rectangle(30, r.Y, r.Width - 42, r.Height),
                    _p.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>可键盘操作的自绘开关（橙色/蓝色系统 CheckBox 不参与主题）。</summary>
    public sealed class StatsSwitch : Control
    {
        private readonly Palette _p;
        private bool _checked;
        private bool _hover;

        public event Action<bool> Toggled;
        public bool Checked { get { return _checked; } }

        public StatsSwitch(Palette palette)
        {
            _p = palette;
            Size = new Size(50, 28);
            TabStop = true;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.CheckButton;
            AccessibleName = "记录输入统计";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public void SetChecked(bool value) { _checked = value; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(_p.Surface);
            Rectangle track = new Rectangle(1, 1, Width - 3, Height - 3);
            Color fill = !Enabled ? UiKit.Blend(_p.SurfaceAlt, _p.Border, 0.35) : (_checked ? (_hover ? _p.ButtonHover : _p.ButtonBg) : (_hover ? UiKit.Blend(_p.ControlBg, _p.Accent, 0.22) : _p.ControlBg));
            UiKit.FillRound(g, fill, track, track.Height / 2);
            UiKit.DrawRound(g, _checked && Enabled ? _p.ButtonBg : _p.ControlBorder, track, track.Height / 2, 1f);
            int d = Height - 10;
            int x = _checked ? Width - d - 4 : 4;
            Rectangle knob = new Rectangle(x, 5, d, d);
            using (SolidBrush kb = new SolidBrush(_checked && Enabled ? _p.ButtonText : _p.Muted))
                g.FillEllipse(kb, knob);
            if (Focused && ShowFocusCues)
            {
                Rectangle fr = new Rectangle(0, 0, Width - 1, Height - 1);
                using (Pen pen = new Pen(_p.Accent, 1.5f)) g.DrawRectangle(pen, fr);
            }
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled) { Focus(); Toggle(); }
            base.OnMouseDown(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)) { Toggle(); e.Handled = true; }
            base.OnKeyDown(e);
        }

        private void Toggle()
        {
            _checked = !_checked;
            Invalidate();
            if (Toggled != null) Toggled(_checked);
        }
    }

    /// <summary>导出快照的标题区（不是页面可见控件）。</summary>
    internal sealed class StatsPosterHeader : StatsCard
    {
        private readonly StatsReport _report;
        public StatsPosterHeader(Palette palette, StatsReport report) : base(palette)
        {
            _report = report;
            Height = 112;
            BackColor = palette.Bg;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.Clear(P.Bg);
            using (Font title = UiFont(22f, FontStyle.Bold))
            using (Font small = UiFont(9.5f, FontStyle.Regular))
            using (Font badge = UiFont(9f, FontStyle.Bold))
            {
                Color mark = P.Accent;
                UiKit.FillRound(g, mark, new Rectangle(0, 12, 4, 36), 2);
                DrawText(g, "BambooIME 输入报告", title, P.Text, new Rectangle(16, 4, Width - 280, 46));
                string range = _report == null ? "输入报告" : _report.RangeLabel;
                string dates = _report != null && !string.IsNullOrEmpty(_report.FirstDay) && _report.Ok
                    ? range + "  ·  " + StatsFormat.DateLong(_report.FirstDay) + " — " + StatsFormat.DateLong(_report.LastDay)
                    : range;
                DrawText(g, dates + "  ·  仅本机统计，不保存输入原文", small, P.Muted, new Rectangle(16, 50, Width - 200, 28));
                string tag = "●  仅本机统计";
                int tw = Measure(g, tag, badge) + 26;
                Rectangle tagRect = new Rectangle(Width - tw, 14, tw, 30);
                UiKit.FillRound(g, UiKit.Blend(P.Surface, P.Accent, 0.12), tagRect, 15);
                UiKit.DrawRound(g, UiKit.Blend(P.Border, P.Accent, 0.28), tagRect, 15, 1f);
                TextRenderer.DrawText(g, tag, badge, tagRect, P.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                using (Pen line = new Pen(P.Border, 1f)) g.DrawLine(line, 0, Height - 8, Width, Height - 8);
            }
        }
    }

    /// <summary>把当前报告快照绘制成高分辨率 PNG；只读报告对象，不改动任何统计文件。</summary>
    public static class StatsReportExporter
    {
        public static Bitmap Render(Palette p, StatsReport report, int width = 1600)
        {
            report = report ?? new StatsReport();
            width = Math.Max(960, Math.Min(2400, width));
            int pad = 32, gap = 14, inner = width - pad * 2;
            List<Control> stack = new List<Control>();
            StatsPosterHeader header = new StatsPosterHeader(p, report) { Width = inner, Left = pad, Top = pad };
            stack.Add(header);
            StatsHeroCard hero = new StatsHeroCard(p) { Width = inner };
            StatsMetricGrid metrics = new StatsMetricGrid(p) { Width = inner };
            StatsTrendCard trend = new StatsTrendCard(p) { Width = inner };
            StatsDonutCard donut = new StatsDonutCard(p) { Width = inner };
            StatsHeatmapCard heat = new StatsHeatmapCard(p) { Width = inner };
            StatsSchemaCard schema = new StatsSchemaCard(p) { Width = inner };
            StatsCard[] cards = { hero, metrics, trend, donut, heat, schema };
            foreach (StatsCard card in cards) { card.SetReport(report); stack.Add(card); }
            int y = pad + header.Height + gap;
            foreach (Control c in stack)
            {
                if (c == header) continue;
                c.Left = pad; c.Top = y; c.Width = inner;
                y += c.Height + gap;
            }
            int footerH = 38;
            int totalH = y + footerH + pad - 8;
            // 子控件只有在所属窗口真正显示并创建句柄后才会被 DrawToBitmap 绘制。
            // 宿主放到屏幕外、禁止激活且不进任务栏，导出完成后立即释放。
            using (RenderHost host = new RenderHost())
            {
                host.FormBorderStyle = FormBorderStyle.None;
                host.ShowInTaskbar = false;
                host.StartPosition = FormStartPosition.Manual;
                host.Location = new Point(-32000, -32000);
                host.ClientSize = new Size(width, totalH);
                host.BackColor = p.Bg;
                Panel canvas = new Panel { Location = new Point(0, 0), Size = new Size(width, totalH), BackColor = p.Bg };
                host.Controls.Add(canvas);
                for (int i = stack.Count - 1; i >= 0; i--) canvas.Controls.Add(stack[i]);
                host.Show();
                Application.DoEvents();
                host.PerformLayout();
                canvas.PerformLayout();
                canvas.Refresh();
                Application.DoEvents();
                // 调用方拥有返回的位图：不能放在 using 里返回，否则释放后再 Save 会得到「参数无效」。
                Bitmap bmp = new Bitmap(width, totalH, PixelFormat.Format32bppArgb);
                try
                {
                    bmp.SetResolution(96, 96);
                    canvas.DrawToBitmap(bmp, new Rectangle(0, 0, width, totalH));
                    using (Graphics g = Graphics.FromImage(bmp))
                    using (Font foot = new Font("Microsoft YaHei UI", 9f))
                    {
                        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                        using (Pen line = new Pen(p.Border, 1f)) g.DrawLine(line, pad, y - 2, width - pad, y - 2);
                        TextRenderer.DrawText(g, "BambooIME 输入报告  ·  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"), foot, new Rectangle(pad, y + 4, width / 2, 28), p.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                        TextRenderer.DrawText(g, "仅本机统计  ·  不记录原文  ·  导出快照不是实时数据", foot, new Rectangle(width - pad - 560, y + 4, 560, 28), p.Muted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    }
                    // DrawToBitmap 之后补画页脚与分隔线；返回的位图独立于临时窗口。
                    return bmp;
                }
                catch
                {
                    bmp.Dispose();
                    throw;
                }
            }
        }

        private sealed class RenderHost : Form
        {
            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                    cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
                    return cp;
                }
            }
        }
    }
}
