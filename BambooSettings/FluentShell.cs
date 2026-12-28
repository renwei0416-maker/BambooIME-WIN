using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// Win11 Fluent 外壳（v2.1 方向）：自绘无边框标题栏、分组侧栏、页内页签、浅/深外观切换。
    /// 颜色全部来自 Palette（中性灰 + Windows 强调色），不再随候选窗主题包改色。
    /// </summary>
    public class TitleBar : Control
    {
        private const int BtnWidth = 46;
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HTCAPTION = 2;
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        private readonly Form _form;
        private readonly Palette _p;
        private int _hover = -1;
        private int _pressed = -1;
        private int _lastClickTicks;
        private Point _lastClickPoint;

        public TitleBar(Form form, Palette p)
        {
            _form = form;
            _p = p;
            Height = 40;
            Dock = DockStyle.Top;
            BackColor = p.Bg;
            TabStop = false;
            AccessibleName = "窗口标题栏";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            if (_form != null) _form.Resize += delegate { Invalidate(); };
        }

        private Rectangle ButtonRect(int i) { return new Rectangle(Width - (3 - i) * BtnWidth, 0, BtnWidth, Height); }

        private int HitButton(Point pt)
        {
            for (int i = 0; i < 3; i++) if (ButtonRect(i).Contains(pt)) return i;
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            Rectangle tile = new Rectangle(14, (Height - 18) / 2, 18, 18);
            using (GraphicsPath gp = UiKit.RoundRect(tile, 4))
            using (SolidBrush b = new SolidBrush(ColorTranslator.FromHtml("#2E7D4E"))) g.FillPath(b, gp);
            using (Font f = new Font("Microsoft YaHei UI", 8f, FontStyle.Bold))
            using (SolidBrush b = new SolidBrush(Color.White))
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString("竹", f, b, tile, sf);
            using (Font tf = new Font("Microsoft YaHei UI", 9f))
            using (SolidBrush tb = new SolidBrush(_p.Muted))
                g.DrawString("BambooIME 苍竹输入法 · 设置", tf, tb, 38, (Height - tf.Height) / 2f - 1);
            for (int i = 0; i < 3; i++)
            {
                Rectangle r = ButtonRect(i);
                Color glyph = _p.Muted;
                if (i == 2 && _hover == 2) { using (SolidBrush hb = new SolidBrush(ColorTranslator.FromHtml("#C42B1C"))) g.FillRectangle(hb, r); glyph = Color.White; }
                else if (_hover == i) { using (SolidBrush hb = new SolidBrush(_p.NavActive)) g.FillRectangle(hb, r); glyph = _p.Text; }
                DrawGlyph(g, i, r, glyph, _hover == i && i != 2);
            }
        }

        private void DrawGlyph(Graphics g, int i, Rectangle r, Color color, bool hoverBg)
        {
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            using (Pen pen = new Pen(color, 1f))
            {
                if (i == 0) g.DrawLine(pen, cx - 5, cy, cx + 5, cy);
                else if (i == 1)
                {
                    if (_form != null && _form.WindowState == FormWindowState.Maximized)
                    {
                        g.DrawRectangle(pen, cx - 5, cy - 3, 8, 8);
                        g.DrawRectangle(pen, cx - 3, cy - 5, 8, 8);
                    }
                    else g.DrawRectangle(pen, cx - 5, cy - 5, 10, 10);
                }
                else
                {
                    g.DrawLine(pen, cx - 5, cy - 5, cx + 5, cy + 5);
                    g.DrawLine(pen, cx + 5, cy - 5, cx - 5, cy + 5);
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = HitButton(e.Location);
            if (h != _hover) { _hover = h; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_hover != -1) { _hover = -1; Invalidate(); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) { base.OnMouseDown(e); return; }
            int b = HitButton(e.Location);
            if (b >= 0) { _pressed = b; return; }
            int now = Environment.TickCount;
            if (unchecked(now - _lastClickTicks) <= 400 && Math.Abs(e.X - _lastClickPoint.X) < 5 && Math.Abs(e.Y - _lastClickPoint.Y) < 5)
            {
                _lastClickTicks = 0;
                ToggleMaximize();
                return;
            }
            _lastClickTicks = now;
            _lastClickPoint = e.Location;
            if (_form != null && _form.WindowState == FormWindowState.Normal)
            {
                ReleaseCapture();
                SendMessage(_form.Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_pressed >= 0)
            {
                int b = HitButton(e.Location), p = _pressed;
                _pressed = -1;
                if (b == p && _form != null) Perform(p);
                Invalidate();
            }
            base.OnMouseUp(e);
        }

        private void ToggleMaximize()
        {
            if (_form == null) return;
            _form.WindowState = _form.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
            Invalidate();
        }

        private void Perform(int b)
        {
            if (b == 0) _form.WindowState = FormWindowState.Minimized;
            else if (b == 1) ToggleMaximize();
            else _form.Close();
        }
    }

    /// <summary>六个分组入口（工作台 / 输入配置 / 外观配置 / 数据与维护 / 扩展能力 / 输入统计）的 Fluent 侧栏。</summary>
    public class Sidebar : Control
    {
        public readonly string[] Items = { "概览", "方案管理", "输入配置向导", "主题", "候选样式", "万象设置", "数据与迁移", "更新与关于", "方案工具", "词库导入", "用户词管理", "状态条指示器", "扩展功能", "语音输入", "输入回退", "AI 助手", "快捷动作", "手写板", "剪贴板", "截图", "输入报告", "统计设置", "外语学习", "文曲星", "自定义短语", "打字练习", "符号面板" };
        public static readonly string[] GroupTitles = { "工作台", "输入配置", "外观配置", "数据与维护", "扩展能力", "输入统计" };
        public static readonly int[][] GroupItems = { new[] { 0, 1, 8 }, new[] { 2, 5, 24, 26 }, new[] { 3, 4, 11 }, new[] { 6, 9, 10, 7 }, new[] { 12, 13, 14, 15, 16, 17, 18, 19, 22, 23, 25 }, new[] { 20, 21 } };
        private static readonly Color[] LightHue = { Color.FromArgb(0x0F, 0x6C, 0xBD), Color.FromArgb(0x0E, 0x7C, 0x86), Color.FromArgb(0xB1, 0x3F, 0x72), Color.FromArgb(0xB4, 0x53, 0x0A), Color.FromArgb(0x7A, 0x5A, 0xC8), Color.FromArgb(0x2A, 0x8A, 0x55) };
        private static readonly Color[] DarkHue = { Color.FromArgb(0x7C, 0xC0, 0xFF), Color.FromArgb(0x5F, 0xD4, 0xDD), Color.FromArgb(0xF0, 0x8D, 0xC0), Color.FromArgb(0xF2, 0xA7, 0x6B), Color.FromArgb(0xBD, 0xA5, 0xF5), Color.FromArgb(0x8F, 0xD3, 0xA8) };

        private const int EM_SETCUEBANNER = 0x1501;
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, string lParam);

        private readonly Dictionary<int, Rectangle> _rows = new Dictionary<int, Rectangle>();
        private readonly Palette _palette;
        private readonly bool _dark;
        private readonly TextBox _search;
        private int _selected;
        private int _hoverGroup = -1;
        private bool _hoverFooter;
        private bool _serverRunning;
        private Rectangle _footerRow = new Rectangle(10, 0, 228, 38);

        public event Action<int> SelectedIndexChanged;
        public event Action<string> SearchRequested;
        public int SelectedIndex { get { return _selected; } }
        public void SetSelected(int index) { _selected = index; Invalidate(); }

        public static int GroupOf(int pageIndex)
        {
            for (int i = 0; i < GroupItems.Length; i++) if (Array.IndexOf(GroupItems[i], pageIndex) >= 0) return i;
            return 0;
        }
        public static int FirstPageOfGroup(int group) { return GroupItems[Math.Max(0, Math.Min(GroupItems.Length - 1, group))][0]; }

        public Rectangle RowBounds(int group)
        {
            Rectangle r;
            return _rows.TryGetValue(group, out r) ? r : Rectangle.Empty;
        }

        private Color SearchFill() { return UiKit.Blend(_palette.Sidebar, _palette.Text, _dark ? 0.06 : 0.045); }

        public Sidebar(Palette palette)
        {
            _palette = palette;
            _dark = ((palette.Bg.R + palette.Bg.G + palette.Bg.B) < 360);
            Dock = DockStyle.Left;
            Width = 248;
            BackColor = palette.Sidebar;
            Font = new Font("Microsoft YaHei UI", 10f);
            DoubleBuffered = true;
            TabStop = false;
            AccessibleName = "设置分组";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            _search = new TextBox
            {
                BorderStyle = BorderStyle.None, AutoSize = false, Font = new Font("Microsoft YaHei UI", 9.5f),
                BackColor = SearchFill(), ForeColor = palette.Text, TabStop = true
            };
            _search.HandleCreated += delegate { try { SendMessage(_search.Handle, EM_SETCUEBANNER, 1, "搜索设置…"); } catch { } };
            _search.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    if (SearchRequested != null) SearchRequested((_search.Text ?? "").Trim());
                }
                else if (e.KeyCode == Keys.Escape) { _search.Text = ""; }
            };
            Controls.Add(_search);
            RefreshStatus();
        }

        public void RefreshStatus()
        {
            bool now = false;
            try { now = RimeBridge.IsServerRunning(); } catch { }
            if (now != _serverRunning) { _serverRunning = now; Invalidate(); }
        }

        private void LayoutRows()
        {
            _rows.Clear();
            // 六个分组在 620px 最小窗口内仍完整显示；更矮时压缩行距，底栏保持独立，不挤掉更新入口或运行状态。
            int count = GroupTitles.Length;
            int bottomLimit = Height - 90 - 12;
            int step = 50;
            if (count > 1 && 134 + (count - 1) * step + 46 > bottomLimit)
                step = Math.Max(34, (bottomLimit - 134 - 38) / (count - 1));
            int rowH = Math.Min(46, step - 4);
            for (int g = 0; g < count; g++) _rows[g] = new Rectangle(12, 134 + g * step, Width - 24, rowH);
            if (_search != null) _search.SetBounds(16 + 31, 66 + 8, Math.Max(40, Width - 32 - 31 - 46), 20);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutRows();
            Invalidate();
        }

        private void LayoutLeft()
        {
            LayoutRows();
            _footerRow.Y = Height - 90;
            _footerRow.X = 10;
            _footerRow.Width = Width - 20;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            LayoutLeft();
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.Clear(_palette.Sidebar);
            DrawBrand(g);
            DrawSearchFrame(g);
            using (Font f = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold))
            using (SolidBrush b = new SolidBrush(_palette.Text3))
                g.DrawString("设置", f, b, 28, 112);
            for (int g2 = 0; g2 < GroupTitles.Length; g2++) DrawGroupRow(g, g2);
            DrawFooter(g);
        }

        private void DrawBrand(Graphics g)
        {
            Rectangle tile = new Rectangle(16, 10, 38, 38);
            using (GraphicsPath path = UiKit.RoundRect(tile, 9))
            using (LinearGradientBrush brush = new LinearGradientBrush(new Rectangle(tile.X - 1, tile.Y - 1, tile.Width + 2, tile.Height + 2), ColorTranslator.FromHtml("#3A9160"), ColorTranslator.FromHtml("#236A41"), 150f))
                g.FillPath(brush, path);
            using (Font f = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold))
            using (SolidBrush b = new SolidBrush(Color.White))
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString("竹", f, b, tile, sf);
            using (Font nf = new Font("Microsoft YaHei UI", 14.5f, FontStyle.Bold))
            using (SolidBrush nb = new SolidBrush(_palette.Text))
                g.DrawString("BambooIME", nf, nb, 66, 10);
            using (Font sf2 = new Font("Microsoft YaHei UI", 8.5f))
            using (SolidBrush sb = new SolidBrush(_palette.Muted))
                g.DrawString("苍竹输入法 · 设置", sf2, sb, 67, 35);
        }

        private void DrawSearchFrame(Graphics g)
        {
            Rectangle r = new Rectangle(16, 66, Width - 32, 34);
            UiKit.FillRound(g, SearchFill(), r, 5);
            using (Pen line = new Pen(_palette.Border, 1f)) g.DrawLine(line, r.X + 2, r.Bottom - 1, r.Right - 2, r.Bottom - 1);
            using (Pen pen = new Pen(_palette.Muted, 1.4f))
            {
                g.DrawEllipse(pen, r.X + 10, r.Y + 10, 10, 10);
                g.DrawLine(pen, r.X + 18, r.Y + 19, r.X + 23, r.Y + 24);
            }
            Rectangle kbd = new Rectangle(r.Right - 45, r.Y + 8, 38, 18);
            UiKit.FillRound(g, _palette.Surface, kbd, 4);
            UiKit.DrawRound(g, _palette.Border, kbd, 4, 1f);
            using (Font kf = new Font("Microsoft YaHei UI", 7.5f))
            using (SolidBrush kb = new SolidBrush(_palette.Muted))
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString("Ctrl K", kf, kb, kbd, sf);
        }

        private void DrawGroupRow(Graphics g, int gi)
        {
            Rectangle r;
            if (!_rows.TryGetValue(gi, out r)) return;
            bool active = GroupOf(_selected) == gi;
            bool hover = _hoverGroup == gi;
            if (active) UiKit.FillRound(g, _palette.NavActive, r, 6);
            else if (hover) UiKit.FillRound(g, UiKit.Blend(_palette.Sidebar, _palette.Text, _dark ? 0.04 : 0.03), r, 6);
            if (active) UiKit.FillRound(g, _palette.Accent, new Rectangle(r.X + 2, r.Y + (r.Height - 20) / 2, 3, 20), 2);
            Rectangle tile = new Rectangle(r.X + 10, r.Y + (r.Height - 32) / 2, 32, 32);
            Color hue = _dark ? DarkHue[gi] : LightHue[gi];
            UiKit.FillRound(g, UiKit.Blend(_palette.Sidebar, hue, _dark ? 0.16 : 0.12), tile, 8);
            FluentGlyph.Group(g, gi, new RectangleF(tile.X + 5, tile.Y + 5, 22, 22), hue);
            using (Font f = new Font("Microsoft YaHei UI", 11.5f, active ? FontStyle.Bold : FontStyle.Regular))
            using (SolidBrush b = new SolidBrush(_palette.Text))
            using (StringFormat sf = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(GroupTitles[gi], f, b, new RectangleF(r.X + 52, r.Y - 1, r.Width - 60, r.Height), sf);
        }

        private void DrawFooter(Graphics g)
        {
            int lineY = _footerRow.Y - 4;
            using (Pen line = new Pen(_palette.Divider, 1f)) g.DrawLine(line, 22, lineY, Width - 14, lineY);
            if (_hoverFooter) UiKit.FillRound(g, UiKit.Blend(_palette.Sidebar, _palette.Text, _dark ? 0.05 : 0.035), _footerRow, 5);
            using (Pen ip = new Pen(_palette.Muted, 1.3f))
            {
                g.DrawEllipse(ip, 22, _footerRow.Y + 10, 17, 17);
                g.DrawLine(ip, 30.5f, _footerRow.Y + 13, 30.5f, _footerRow.Y + 19);
                using (SolidBrush dot = new SolidBrush(_palette.Muted)) g.FillEllipse(dot, 29, _footerRow.Y + 21, 3, 3);
            }
            using (Font f = new Font("Microsoft YaHei UI", 10f))
            using (SolidBrush b = new SolidBrush(_palette.Text))
            using (StringFormat sf = new StringFormat { LineAlignment = StringAlignment.Center })
                g.DrawString("更新与关于", f, b, new RectangleF(48, _footerRow.Y - 1, 140, _footerRow.Height), sf);
            string ver = "v" + UpdateChecker.CurrentVersion;
            using (Font vf = new Font("Microsoft YaHei UI", 8.5f))
            using (SolidBrush vb = new SolidBrush(_palette.Text3))
            using (StringFormat vsf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
                g.DrawString(ver, vf, vb, new RectangleF(_footerRow.Right - 90, _footerRow.Y - 1, 84, _footerRow.Height), vsf);
            int sy = Height - 48;
            using (SolidBrush dot = new SolidBrush(_serverRunning ? _palette.Success : _palette.Text3)) g.FillEllipse(dot, 24, sy + 7, 6, 6);
            using (Font sf2 = new Font("Microsoft YaHei UI", 8.7f))
            using (SolidBrush sb = new SolidBrush(_palette.Muted))
                g.DrawString(_serverRunning ? "输入法服务运行中" : "输入法服务未运行", sf2, sb, 38, sy);
        }

        private int HitGroup(Point pt)
        {
            foreach (KeyValuePair<int, Rectangle> kv in _rows) if (kv.Value.Contains(pt)) return kv.Key;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int g = HitGroup(e.Location);
            bool foot = _footerRow.Contains(e.Location);
            if (g != _hoverGroup || foot != _hoverFooter) { _hoverGroup = g; _hoverFooter = foot; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_hoverGroup != -1 || _hoverFooter) { _hoverGroup = -1; _hoverFooter = false; Invalidate(); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                int g = HitGroup(e.Location);
                if (g >= 0) Fire(FirstPageOfGroup(g));
                else if (_footerRow.Contains(e.Location)) Fire(7);
            }
            base.OnMouseDown(e);
        }

        private void Fire(int page)
        {
            if (page < 0) return;
            bool changed = page != _selected;
            _selected = page;
            Invalidate();
            if (changed && SelectedIndexChanged != null) SelectedIndexChanged(page);
        }
    }

    /// <summary>页内的子页面签（同一分组下的页面），选中项带 3px 强调色下划线。</summary>
    public class TabStrip : Control
    {
        private readonly Palette _p;
        private int[] _pages = new int[0];
        private string[] _titles = new string[0];
        private int _activePage = -1;
        private int _hover = -1;
        private readonly List<Rectangle> _rects = new List<Rectangle>();
        public event Action<int> PageSelected;

        public TabStrip(Palette p)
        {
            _p = p;
            Height = 42;
            BackColor = p.Bg;
            TabStop = false;
            AccessibleName = "页内导航";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        }

        public int ActivePage { get { return _activePage; } }
        public void SetTabs(int[] pages, string[] titles, int activePage)
        {
            _pages = pages ?? new int[0];
            _titles = titles ?? new string[0];
            _activePage = activePage;
            _hover = -1;
            LayoutTabs();
            Invalidate();
        }

        private Font FontFor(bool active) { return new Font("Microsoft YaHei UI", 10f, active ? FontStyle.Bold : FontStyle.Regular); }

        private void LayoutTabs()
        {
            _rects.Clear();
            float x = 0;
            for (int i = 0; i < _titles.Length && i < _pages.Length; i++)
            {
                bool active = _pages[i] == _activePage;
                Size sz;
                using (Font f = FontFor(active)) sz = TextRenderer.MeasureText(_titles[i], f, new Size(2000, 24), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                int w = sz.Width + (i == 0 ? 24 : 26);
                _rects.Add(new Rectangle((int)Math.Round(x), 0, w, Height));
                x += w;
            }
        }

        private int Hit(Point pt)
        {
            for (int i = 0; i < _rects.Count; i++) if (_rects[i].Contains(pt)) return i;
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            if (_rects.Count != _titles.Length) LayoutTabs();
            using (Pen line = new Pen(_p.Divider, 1f)) g.DrawLine(line, 0, Height - 1, Width, Height - 1);
            for (int i = 0; i < _rects.Count; i++)
            {
                Rectangle r = _rects[i];
                bool active = _pages[i] == _activePage;
                Color col = active ? _p.Text : (_hover == i ? _p.Text : _p.Muted);
                int textX = r.X + (i == 0 ? 0 : 10);
                using (Font f = FontFor(active))
                using (SolidBrush b = new SolidBrush(col))
                    g.DrawString(_titles[i], f, b, new PointF(textX, (Height - 4 - f.Height) / 2f));
                if (active)
                {
                    Size sz;
                    using (Font f2 = FontFor(true)) sz = TextRenderer.MeasureText(_titles[i], f2, new Size(2000, 24), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                    UiKit.FillRound(g, _p.Accent, new Rectangle(textX - 4, Height - 4, sz.Width + 8, 3), 1);
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = Hit(e.Location);
            if (h != _hover) { _hover = h; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_hover != -1) { _hover = -1; Invalidate(); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                int h = Hit(e.Location);
                if (h >= 0 && _pages[h] != _activePage && PageSelected != null) PageSelected(_pages[h]);
            }
            base.OnMouseDown(e);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutTabs();
        }
    }

    /// <summary>右上角「浅色 | 深色」分段开关：只切换设置中心自己的配色。</summary>
    public class SegmentedControl : Control
    {
        private readonly Palette _p;
        private bool _dark;
        private int _hover = -1;
        public event Action<bool> DarkChanged;

        public SegmentedControl(Palette p)
        {
            _p = p;
            BackColor = p.Bg;
            Size = new Size(150, 34);
            TabStop = false;
            AccessibleName = "设置页外观";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public bool IsDark { get { return _dark; } }
        public void SetDark(bool dark) { _dark = dark; Invalidate(); }

        private Rectangle SegRect(int i)
        {
            Rectangle all = new Rectangle(0, 1, Width - 1, Height - 2);
            int half = (all.Width - 4) / 2;
            return new Rectangle(all.X + 2 + i * half, all.Y + 2, half, all.Height - 4);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.Clear(BackColor);
            Color track = UiKit.Blend(_p.Bg, _p.Text, _dark ? 0.07 : 0.05);
            UiKit.FillRound(g, track, new Rectangle(0, 1, Width - 1, Height - 2), 6);
            for (int i = 0; i < 2; i++)
            {
                bool on = (i == 1) == _dark;
                Rectangle seg = SegRect(i);
                Color segBg = on ? (_dark ? Color.FromArgb(0x35, 0x35, 0x35) : Color.White) : track;
                if (on)
                {
                    UiKit.FillRound(g, segBg, seg, 4);
                    UiKit.DrawRound(g, _dark ? Color.FromArgb(0x4E, 0x4E, 0x4E) : Color.FromArgb(0xDD, 0xDD, 0xDD), seg, 4, 1f);
                }
                Color col = on ? _p.Text : _p.Muted;
                string label = i == 0 ? "浅色" : "深色";
                using (Font f = new Font("Microsoft YaHei UI", 9f, on ? FontStyle.Bold : FontStyle.Regular))
                {
                    Size sz = TextRenderer.MeasureText(label, f, new Size(200, 20), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                    float total = 14 + 5 + sz.Width;
                    float sx = seg.X + (seg.Width - total) / 2f;
                    float cy = seg.Y + seg.Height / 2f;
                    if (i == 0) FluentGlyph.Sun(g, new RectangleF(sx, cy - 7f, 14, 14), col);
                    else FluentGlyph.Moon(g, new RectangleF(sx, cy - 7f, 14, 14), col, segBg);
                    using (SolidBrush tb = new SolidBrush(col))
                    using (StringFormat sf = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                        g.DrawString(label, f, tb, new RectangleF(sx + 19, seg.Y - 1, seg.Width, seg.Height), sf);
                }
            }
        }

        private int Hit(Point pt)
        {
            for (int i = 0; i < 2; i++) if (SegRect(i).Contains(pt)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = Hit(e.Location);
            if (h != _hover) { _hover = h; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_hover != -1) { _hover = -1; Invalidate(); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                int h = Hit(e.Location);
                if (h >= 0 && (h == 1) != _dark)
                {
                    _dark = h == 1;
                    Invalidate();
                    if (DarkChanged != null) DarkChanged(_dark);
                }
            }
            base.OnMouseDown(e);
        }
    }

    /// <summary>Fluent 线性矢量图标（GDI+ 手绘，不依赖图标字体码位）。</summary>
    internal static class FluentGlyph
    {
        public static void Group(Graphics g, int group, RectangleF box, Color color)
        {
            float x = box.X, y = box.Y, w = box.Width, h = box.Height;
            if (group == 0)
            {
                float s = w * 0.36f, gap = w * 0.10f;
                UiKit.FillRound(g, color, new RectangleF(x + gap, y + gap, s, s).ToRectangle(), 3);
                UiKit.FillRound(g, color, new RectangleF(x + w - gap - s, y + gap, s, s).ToRectangle(), 3);
                UiKit.FillRound(g, color, new RectangleF(x + gap, y + h - gap - s, s, s).ToRectangle(), 3);
                UiKit.FillRound(g, color, new RectangleF(x + w - gap - s, y + h - gap - s, s, s).ToRectangle(), 3);
                return;
            }
            using (Pen pen = new Pen(color, 1.8f))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                if (group == 1)
                {
                    // 输入配置：键盘外框 + 两排按键 + 空格键。
                    Rectangle body = new Rectangle((int)Math.Round(x + 1.5f), (int)Math.Round(y + 4f), (int)Math.Round(w - 3f), (int)Math.Round(h - 8f));
                    using (GraphicsPath path = UiKit.RoundRect(body, 4)) g.DrawPath(pen, path);
                    using (SolidBrush b = new SolidBrush(color))
                    {
                        for (int row = 0; row < 2; row++)
                        {
                            float ky = y + 8.2f + row * 4.3f;
                            for (int col = 0; col < 3; col++)
                            {
                                float kx = x + 6.2f + col * 3.9f;
                                g.FillEllipse(b, kx, ky, 2.2f, 2.2f);
                            }
                        }
                        g.FillRectangle(b, x + 6.2f, y + 17.2f, 9.6f, 1.8f);
                    }
                }
                else if (group == 2)
                {
                    g.DrawEllipse(pen, x + 1.5f, y + 2f, w - 4f, h - 4.5f);
                    using (SolidBrush b = new SolidBrush(color))
                    {
                        g.FillEllipse(b, x + w * 0.24f, y + h * 0.30f, 3.2f, 3.2f);
                        g.FillEllipse(b, x + w * 0.46f, y + h * 0.20f, 3.2f, 3.2f);
                        g.FillEllipse(b, x + w * 0.66f, y + h * 0.32f, 3.2f, 3.2f);
                        g.FillEllipse(b, x + w * 0.38f, y + h * 0.58f, 3.6f, 3.6f);
                    }
                }
                else if (group == 3)
                {
                    g.DrawEllipse(pen, x + 2.5f, y + 1.5f, w - 5f, h * 0.28f);
                    g.DrawLine(pen, x + 2.5f, y + 1.5f + h * 0.14f, x + 2.5f, y + h - 1.5f - h * 0.14f);
                    g.DrawLine(pen, x + w - 2.5f, y + 1.5f + h * 0.14f, x + w - 2.5f, y + h - 1.5f - h * 0.14f);
                    g.DrawArc(pen, x + 2.5f, y + h * 0.40f, w - 5f, h * 0.28f, 0, 180);
                    g.DrawArc(pen, x + 2.5f, y + h - 1.5f - h * 0.28f, w - 5f, h * 0.28f, 0, 180);
                }
                else if (group == 4)
                {
                    float cx = x + w / 2f, cy = y + h / 2f, ro = w * 0.52f, ri = w * 0.18f;
                    PointF[] pts = {
                        new PointF(cx, cy - ro), new PointF(cx + ri, cy - ri), new PointF(cx + ro, cy), new PointF(cx + ri, cy + ri),
                        new PointF(cx, cy + ro), new PointF(cx - ri, cy + ri), new PointF(cx - ro, cy), new PointF(cx - ri, cy - ri)
                    };
                    using (SolidBrush b = new SolidBrush(color)) g.FillPolygon(b, pts);
                    using (SolidBrush b2 = new SolidBrush(color)) g.FillEllipse(b2, x + w * 0.72f, y + h * 0.02f, 3.6f, 3.6f);
                }
                else
                {
                    // 输入统计：三根从同一基线升起的柱子 + 一条细基线。
                    g.DrawLine(pen, x + 3f, y + h - 3.5f, x + w - 3f, y + h - 3.5f);
                    using (SolidBrush b = new SolidBrush(color))
                    {
                        float bw = w * 0.19f;
                        g.FillRectangle(b, x + 4.5f, y + h * 0.58f, bw, h * 0.34f);
                        g.FillRectangle(b, x + w * 0.42f, y + h * 0.20f, bw, h * 0.72f);
                        g.FillRectangle(b, x + w * 0.75f, y + h * 0.40f, bw, h * 0.52f);
                    }
                }
            }
        }

        public static void Sun(Graphics g, RectangleF box, Color c)
        {
            float cx = box.X + box.Width / 2f, cy = box.Y + box.Height / 2f, r = box.Width * 0.19f;
            using (Pen pen = new Pen(c, 1.3f))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                g.DrawEllipse(pen, cx - r, cy - r, r * 2, r * 2);
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4;
                    float r1 = box.Width * 0.31f, r2 = box.Width * 0.46f;
                    g.DrawLine(pen, cx + (float)Math.Cos(a) * r1, cy + (float)Math.Sin(a) * r1, cx + (float)Math.Cos(a) * r2, cy + (float)Math.Sin(a) * r2);
                }
            }
        }

        public static void Moon(Graphics g, RectangleF box, Color c, Color bg)
        {
            float cx = box.X + box.Width / 2f, cy = box.Y + box.Height / 2f, r = box.Width * 0.42f;
            using (SolidBrush b = new SolidBrush(c)) g.FillEllipse(b, cx - r, cy - r, r * 2, r * 2);
            using (SolidBrush b = new SolidBrush(bg)) g.FillEllipse(b, cx - r * 0.55f, cy - r * 1.18f, r * 1.72f, r * 1.72f);
        }
    }

    internal static class RectangleFExtensions
    {
        public static Rectangle ToRectangle(this RectangleF r)
        {
            return new Rectangle((int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Width), (int)Math.Round(r.Height));
        }
    }
}
