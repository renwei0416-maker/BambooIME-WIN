using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BambooIME
{
    public class CardPanel : Panel
    {
        public readonly Palette P;
        public int Radius = 8;
        public bool DrawBorder = true;
        // n46：可选的自定义卡片底色/描边。留空沿用 Palette.Surface/Border，
        // 供文曲星页的「重要按键提示」卡片做成强调样式。
        public System.Drawing.Color? FillColor;
        public System.Drawing.Color? BorderColor;
        public float BorderWidth = 1f;
        public CardPanel(Palette palette, int padding)
        {
            P = palette;
            Padding = new Padding(padding);
            BackColor = P.Bg;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(P.Bg);
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            UiKit.FillRound(g, FillColor ?? P.Surface, r, Radius);
            if (DrawBorder) UiKit.DrawRound(g, BorderColor ?? P.Border, r, Radius, BorderWidth);
            base.OnPaint(e);
        }
    }

    /// <summary>
    /// 设置中心按钮的统一宽度计算。ButtonBase 的可用文字区约为
    /// Width - Padding.Horizontal - 12（左右各 3px 内缩、2px 边框与余量），
    /// 小于 TextRenderer 的 NoPadding 单行宽时系统会截断文字。
    /// 这里按“文字实测宽 + Padding + 12”给出最小宽度，供 GhostButton /
    /// AccentButton 在 SetBoundsCore 与 Text/Font/Padding 变化时兜底加宽。
    /// </summary>
    public static class ButtonTextFit
    {
        public const int Chrome = 12;
        public const int MeasureBound = 100000;

        public static int NeededWidth(ButtonBase b)
        {
            if (b == null) return 0;
            string text = b.Text ?? string.Empty;
            if (text.Length == 0) return b.Padding.Horizontal + Chrome;
            Size m = TextRenderer.MeasureText(text, b.Font, new Size(MeasureBound, MeasureBound),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            return m.Width + b.Padding.Horizontal + Chrome;
        }

        public static int Clamp(ButtonBase b, int width)
        {
            int need = NeededWidth(b);
            return width < need ? need : width;
        }

        public static void Fit(ButtonBase b)
        {
            if (b == null) return;
            int need = NeededWidth(b);
            if (b.Width < need) b.Width = need;
        }
    }

    public class AccentButton : Button
    {
        public AccentButton(Palette P, string text)
        {
            Text = text;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            FlatAppearance.MouseOverBackColor = P.ButtonHover;
            FlatAppearance.MouseDownBackColor = P.ButtonPressed;
            BackColor = P.ButtonBg;
            ForeColor = P.ButtonText;
            Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            Height = 36;
            AutoSize = false;
            Cursor = Cursors.Hand;
            UseVisualStyleBackColor = false;
            Padding = new Padding(10, 0, 10, 0);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (Width > 0 && Height > 0)
            {
                try
                {
                    using (GraphicsPath gp = UiKit.RoundRect(new Rectangle(0, 0, Width, Height), 5))
                    {
                        Region old = Region;
                        Region = new Region(gp);
                        if (old != null) old.Dispose();
                    }
                }
                catch { }
            }
        }

        protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
        {
            if ((specified & BoundsSpecified.Width) != 0) width = ButtonTextFit.Clamp(this, width);
            base.SetBoundsCore(x, y, width, height, specified);
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            ButtonTextFit.Fit(this);
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            ButtonTextFit.Fit(this);
        }

        protected override void OnPaddingChanged(EventArgs e)
        {
            base.OnPaddingChanged(e);
            ButtonTextFit.Fit(this);
        }
    }

    public class GhostButton : Button
    {
        public GhostButton(Palette P, string text)
        {
            Text = text;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 1;
            FlatAppearance.BorderColor = P.Border;
            FlatAppearance.MouseOverBackColor = P.Selection;
            FlatAppearance.MouseDownBackColor = P.Selection;
            BackColor = P.Surface;
            ForeColor = P.Text;
            Font = new Font("Microsoft YaHei UI", 9f);
            Height = 36;
            AutoSize = false;
            Cursor = Cursors.Hand;
            UseVisualStyleBackColor = false;
            Padding = new Padding(8, 0, 8, 0);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (Width > 0 && Height > 0)
            {
                try
                {
                    using (GraphicsPath gp = UiKit.RoundRect(new Rectangle(0, 0, Width, Height), 5))
                    {
                        Region old = Region;
                        Region = new Region(gp);
                        if (old != null) old.Dispose();
                    }
                }
                catch { }
            }
        }

        protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
        {
            if ((specified & BoundsSpecified.Width) != 0) width = ButtonTextFit.Clamp(this, width);
            base.SetBoundsCore(x, y, width, height, specified);
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            ButtonTextFit.Fit(this);
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            ButtonTextFit.Fit(this);
        }

        protected override void OnPaddingChanged(EventArgs e)
        {
            base.OnPaddingChanged(e);
            ButtonTextFit.Fit(this);
        }
    }

    public class Pill : Control
    {
        private readonly Palette P;
        private readonly Color _back;
        public string TextValue;
        public Pill(Palette P, string text, Color back, Color fore)
        {
            this.P = P;
            _back = back;
            TextValue = text;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            ForeColor = fore;
            Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold);
            Size = TextRenderer.MeasureText(text, Font);
            Width = Size.Width + 18;
            Height = Size.Height + 8;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath p = UiKit.RoundRect(r, r.Height / 2))
            using (SolidBrush b = new SolidBrush(_back))
                g.FillPath(b, p);
            using (SolidBrush b = new SolidBrush(ForeColor))
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(TextValue, Font, b, new RectangleF(0, 0, Width, Height), sf);
        }
    }

    public class MainForm : Form
    {
        private const int WM_NCHITTEST = 0x0084;
        private const int HTCLIENT = 1, HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
        private const int FrameBand = 6;
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public Palette P;
        public Dictionary<string, object> State;
        public int CurrentIndex;
        private Sidebar nav;
        private Panel right, header, contentHost;
        private TitleBar titleBar;
        private TabStrip tabStrip;
        private SegmentedControl appearanceSeg;
        private Label titleLbl, subtitleLbl;
        private GhostButton resetBtn;
        private BambooPage currentPage;
        private bool reloadPending;
        private bool autoStartUpdateCheck;
        public UpdateSession UpdateSession { get; private set; }

        public MainForm() : this(0, false)
        {
        }

        public MainForm(int initialIndex) : this(initialIndex, false)
        {
        }

        public MainForm(int initialIndex, bool autoCheckUpdate)
        {
            autoStartUpdateCheck = autoCheckUpdate;
            CurrentIndex = initialIndex >= 0 && initialIndex <= Pages.LastIndex ? initialIndex : 0;
            UpdateSession = new UpdateSession(this);
            FormClosing += delegate { UpdateSession.CancelDownload(); };
            Text = DataStore.ProductName;
            // 打开时按主屏工作区居中；"置顶"只在打开瞬间做一次，随后解除，避免设置中心永久压住其它应用。
            StartPosition = FormStartPosition.Manual;
            // 无边框（自绘标题栏）+ 6px 透明边用于原生拖拽缩放。
            FormBorderStyle = FormBorderStyle.None;
            Padding = new Padding(FrameBand);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            // 默认窗口较旧版 1120×760 放大 15%，并限制在当前屏幕工作区内，避免小屏溢出。
            Size want = new Size(1288, 874);
            try
            {
                Rectangle work = Screen.FromControl(this).WorkingArea;
                if (work.Width > 0 && work.Height > 0)
                {
                    want.Width = Math.Min(want.Width, Math.Max(940, work.Width - 32));
                    want.Height = Math.Min(want.Height, Math.Max(620, work.Height - 48));
                }
                MaximizedBounds = work;
            }
            catch { }
            ClientSize = want;
            MinimumSize = new Size(940, 620);
            CenterOnPrimaryScreen();
            Shown += delegate
            {
                CenterOnPrimaryScreen();
                Activate();
                BringToFront();
                // 打开瞬间临时置顶一次，把窗口提到当前其它窗口之上；下一个消息循环立即取消 TopMost，
                // 之后用户切换应用时设置中心回到普通窗口层级，不再一直处于最上层。
                TopMost = true;
                BeginInvoke((MethodInvoker)delegate
                {
                    try { TopMost = false; } catch { }
                });
            };
            Font = new Font("Microsoft YaHei UI", 9f);
            AutoScaleMode = AutoScaleMode.None;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            State = DataStore.LoadState();
            RebuildUi();
        }

        /// <summary>UpdatesPage consumes this once on load so a rebuild for theme or language never re-runs /check-update.</summary>
        public bool ConsumeAutoUpdateCheck()
        {
            if (!autoStartUpdateCheck) return false;
            autoStartUpdateCheck = false;
            return true;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW：无边框窗口保留一点系统阴影
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int pref = 2; DwmSetWindowAttribute(Handle, 33, ref pref, 4); } catch { } // DWMWA_WINDOW_CORNER_PREFERENCE = ROUND
        }

        /// <summary>无边框窗口：四边 6px 归窗体自己，命中时交回系统做原生缩放；其余区域仍由子控件处理。</summary>
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == WM_NCHITTEST && (int)m.Result == HTCLIENT && WindowState == FormWindowState.Normal && FrameBand > 0)
            {
                int sx = (short)((long)m.LParam & 0xFFFF);
                int sy = (short)(((long)m.LParam >> 16) & 0xFFFF);
                Point pt = PointToClient(new Point(sx, sy));
                bool left = pt.X < FrameBand, rightEdge = pt.X >= ClientSize.Width - FrameBand;
                bool top = pt.Y < FrameBand, bottom = pt.Y >= ClientSize.Height - FrameBand;
                if (left || rightEdge || top || bottom)
                {
                    int code;
                    if (top && left) code = HTTOPLEFT;
                    else if (top && rightEdge) code = HTTOPRIGHT;
                    else if (bottom && left) code = HTBOTTOMLEFT;
                    else if (bottom && rightEdge) code = HTBOTTOMRIGHT;
                    else if (left) code = HTLEFT;
                    else if (rightEdge) code = HTRIGHT;
                    else if (top) code = HTTOP;
                    else code = HTBOTTOM;
                    m.Result = (IntPtr)code;
                }
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState == FormWindowState.Normal)
            {
                try { MaximizedBounds = Screen.FromControl(this).WorkingArea; } catch { }
                if (Padding.All != FrameBand) Padding = new Padding(FrameBand);
            }
            else if (Padding.All != 0) Padding = new Padding(0);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (WindowState == FormWindowState.Maximized || P == null) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = UiKit.RoundRect(new Rectangle(0, 0, Width - 1, Height - 1), 10))
            using (Pen pen = new Pen(P.Border, 1f))
                g.DrawPath(pen, path);
        }

        /// <summary>把整个窗口（含边框）放到主屏工作区正中央。</summary>
        private void CenterOnPrimaryScreen()
        {
            try
            {
                Rectangle work = Screen.PrimaryScreen.WorkingArea;
                int x = work.Left + Math.Max(0, (work.Width - Width) / 2);
                int y = work.Top + Math.Max(0, (work.Height - Height) / 2);
                Location = new Point(x, y);
            }
            catch { }
        }

        /// <summary>
        /// 设置中心自己的外观：只取 appearance.ui_theme（"light" / "dark"），不再跟随候选窗配色。
        /// 没写过时沿用旧的 appearance.mode 的 light/dark；system/scheme 或全新配置按 Windows 系统深浅首次决定。
        /// </summary>
        public static bool IsDarkMode(Dictionary<string, object> state)
        {
            string ui = DataStore.GetSettingsTheme(state);
            if (ui == "dark") return true;
            if (ui == "light") return false;
            return SystemPrefersDark();
        }

        private static bool SystemPrefersDark()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        object value = key.GetValue("AppsUseLightTheme");
                        if (value is int) return (int)value == 0;
                    }
                }
            }
            catch { }
            return false;
        }

        public void RequestReload()
        {
            if (reloadPending) return;
            reloadPending = true;
            try { BeginInvoke(new Action(delegate { reloadPending = false; State = DataStore.LoadState(); RebuildUi(); })); }
            catch { reloadPending = false; }
        }

        /// <summary>由方案页发起的一次性请求：打开向导并进入万象 Pro 的显式更新流程。</summary>
        public bool WanxiangProUpdateRequested;

        /// <summary>重载当前页面后恢复同一页面的纵向滚动位置，用于只改变页内展开状态的刷新。</summary>
        public void RequestReloadKeepScroll()
        {
            if (reloadPending) return;
            reloadPending = true;
            int scrollY = currentPage != null ? currentPage.ScrollOffsetY : 0;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    reloadPending = false;
                    State = DataStore.LoadState();
                    RebuildUi();
                    if (currentPage != null) currentPage.RestoreScrollOffset(scrollY);
                }));
            }
            catch { reloadPending = false; }
        }

        public void Navigate(int index)
        {
            CurrentIndex = index;
            if (nav != null) nav.SetSelected(index);
            RebuildPage();
        }

        private void RebuildUi()
        {
            SuspendLayout();
            foreach (Control c in new List<Control>(Controls.Cast<Control>())) c.Dispose();
            Controls.Clear();
            bool dark = IsDarkMode(State);
            P = Palette.Load(DataStore.GetActiveTheme(State), dark);
            BackColor = P.Bg;
            Padding = WindowState == FormWindowState.Normal ? new Padding(FrameBand) : new Padding(0);
            titleBar = new TitleBar(this, P);
            nav = new Sidebar(P);
            nav.SetSelected(CurrentIndex);
            nav.SelectedIndexChanged += delegate(int index) { CurrentIndex = index; RebuildPage(); };
            nav.SearchRequested += HandleSearch;
            right = new Panel { BackColor = P.Bg };
            header = new Panel { BackColor = P.Bg };
            contentHost = new Panel { BackColor = P.Bg };
            titleLbl = UiKit.Label("", 21.5f, true, P.Text);
            subtitleLbl = UiKit.Label("", 9.5f, false, P.Muted);
            appearanceSeg = new SegmentedControl(P);
            appearanceSeg.SetDark(dark);
            appearanceSeg.DarkChanged += delegate(bool nowDark)
            {
                DataStore.SetSettingsTheme(State, nowDark ? "dark" : "light");
                DataStore.SaveState(State);
                RequestReload();
            };
            tabStrip = new TabStrip(P);
            tabStrip.PageSelected += delegate(int index) { if (index != CurrentIndex) Navigate(index); };
            resetBtn = new GhostButton(P, "恢复本页默认");
            resetBtn.Font = new Font("Microsoft YaHei UI", 9f);
            resetBtn.Size = new Size(112, 34);
            resetBtn.Visible = false;
            resetBtn.Click += delegate { ResetCurrentPage(); };
            header.Controls.Add(titleLbl);
            header.Controls.Add(subtitleLbl);
            header.Controls.Add(tabStrip);
            header.Controls.Add(appearanceSeg);
            header.Controls.Add(resetBtn);
            right.Controls.Add(header);
            right.Controls.Add(contentHost);
            // 添加顺序决定停靠顺序：先 Fill，再 Left，最后 Top（标题栏横跨整个窗口）。
            Controls.Add(right);
            Controls.Add(nav);
            Controls.Add(titleBar);
            right.Dock = DockStyle.Fill;
            nav.Dock = DockStyle.Left;
            titleBar.Dock = DockStyle.Top;
            right.Resize += delegate { LayoutRight(); };
            ResumeLayout(true);
            LayoutRight();
            RebuildPage();
        }

        private void LayoutRight()
        {
            if (right == null || header == null || contentHost == null) return;
            const int headerHeight = 118;
            header.Bounds = new Rectangle(0, 0, right.Width, headerHeight);
            contentHost.Bounds = new Rectangle(0, headerHeight, right.Width, Math.Max(0, right.Height - headerHeight));
            if (titleLbl != null) titleLbl.Location = new Point(28, 8);
            if (subtitleLbl != null) subtitleLbl.Location = new Point(30, 51);
            if (appearanceSeg != null) appearanceSeg.Location = new Point(Math.Max(240, header.Width - appearanceSeg.Width - 28), 14);
            if (resetBtn != null && appearanceSeg != null) resetBtn.Location = new Point(Math.Max(150, appearanceSeg.Left - resetBtn.Width - 10), 14);
            if (tabStrip != null) tabStrip.Bounds = new Rectangle(28, 80, Math.Max(120, header.Width - 56), 38);
        }

        private void UpdateHeader()
        {
            if (titleLbl != null) { titleLbl.Text = Pages.Title(CurrentIndex); titleLbl.ForeColor = P.Text; }
            if (subtitleLbl != null) { subtitleLbl.Text = Pages.Subtitle(CurrentIndex); subtitleLbl.ForeColor = P.Muted; }
            if (tabStrip != null)
            {
                int[] pages = Pages.GroupPages(Pages.GroupOf(CurrentIndex));
                string[] titles = new string[pages.Length];
                for (int i = 0; i < pages.Length; i++) titles[i] = Pages.Title(pages[i]);
                tabStrip.SetTabs(pages, titles, CurrentIndex);
            }
            if (appearanceSeg != null) appearanceSeg.SetDark(IsDarkMode(State));
        }

        private void RebuildPage()
        {
            if (contentHost == null) return;
            UpdateHeader();
            foreach (Control c in new List<Control>(contentHost.Controls.Cast<Control>())) c.Dispose();
            contentHost.Controls.Clear();
            currentPage = null;
            resetBtn.Visible = false;
            try
            {
                BambooPage page = Pages.Build(CurrentIndex, this);
                page.Dock = DockStyle.Fill;
                contentHost.Controls.Add(page);
                currentPage = page;
                bool canReset = page.SupportsResetDefaults;
                resetBtn.Visible = canReset;
                if (canReset) LayoutRight();
            }
            catch (Exception ex)
            {
                Label error = UiKit.Label("页面加载失败：" + ex.Message, 10f, false, P.Text);
                error.Location = new Point(30, 30);
                contentHost.Controls.Add(error);
                DataStore.Log("page build error: " + ex);
            }
        }

        /// <summary>侧栏搜索框：按页面标题匹配并跳转（只做页面级搜索，不改任何设置）。</summary>
        private void HandleSearch(string query)
        {
            if (query == null) return;
            string q = query.Trim();
            if (q.Length == 0) return;
            List<int> matches = new List<int>();
            for (int i = 0; i <= Pages.LastIndex; i++)
                if (Pages.Title(i).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) matches.Add(i);
            if (matches.Count == 0)
            {
                ShowInfo("搜索设置", "没有找到与「" + q + "」匹配的设置页。\n\n可以尝试输入：主题、候选、方案、语音、AI、词库、热键。");
                return;
            }
            foreach (int m in matches) if (string.Equals(Pages.Title(m), q, StringComparison.OrdinalIgnoreCase)) { Navigate(m); return; }
            Navigate(matches[0]);
        }

        /// <summary>页头「恢复本页默认」：确认后只覆盖当前页用到的设置键，然后重新加载该页。</summary>
        private void ResetCurrentPage()
        {
            if (currentPage == null || !currentPage.SupportsResetDefaults) return;
            string title = Pages.Title(CurrentIndex);
            DialogResult answer = MessageBox.Show(this,
                "将把「" + title + "」页的设置恢复为出厂默认值，并覆盖当前已保存的设置。\n\n确定恢复吗？",
                "恢复本页默认设置", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (answer != DialogResult.OK) return;
            try
            {
                currentPage.ResetDefaults();
                RequestReload();
            }
            catch (Exception ex)
            {
                ShowError("恢复默认设置失败", ex.Message);
                DataStore.Log("page reset error: " + ex);
            }
        }

        public void ShowError(string title, string message)
        {
            MessageBox.Show(this, message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        public void ShowInfo(string title, string message)
        {
            MessageBox.Show(this, message, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
