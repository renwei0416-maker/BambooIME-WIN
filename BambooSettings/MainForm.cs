using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BambooIME
{
    public class CardPanel : Panel
    {
        public readonly Palette P;
        public int Radius = 14;
        public bool DrawBorder = true;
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
            UiKit.FillRound(g, P.Surface, r, Radius);
            if (DrawBorder) UiKit.DrawRound(g, P.Border, r, Radius, 1f);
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
            FlatAppearance.MouseOverBackColor = P.AccentHover;
            FlatAppearance.MouseDownBackColor = P.AccentHover;
            BackColor = P.Accent;
            ForeColor = P.OnAccent;
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            Height = 36;
            AutoSize = false;
            Cursor = Cursors.Hand;
            UseVisualStyleBackColor = false;
            Padding = new Padding(10, 0, 10, 0);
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
            Font = new Font("Microsoft YaHei UI", 9.5f);
            Height = 36;
            AutoSize = false;
            Cursor = Cursors.Hand;
            UseVisualStyleBackColor = false;
            Padding = new Padding(8, 0, 8, 0);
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

    public class HeroPanel : Control
    {
        private readonly Palette P;
        private readonly string _title, _subtitle;
        public HeroPanel(Palette P, string title, string subtitle)
        {
            this.P = P;
            _title = title;
            _subtitle = subtitle;
            Height = 146;
            Margin = new Padding(0, 0, 0, 18);
            BackColor = P.Bg;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(P.Bg);
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = UiKit.RoundRect(r, 16))
            using (LinearGradientBrush brush = new LinearGradientBrush(r, P.SurfaceAlt, P.Surface, 18f))
                g.FillPath(brush, path);
            using (GraphicsPath path = UiKit.RoundRect(r, 16))
            using (Pen pen = new Pen(UiKit.Blend(P.Border, P.Accent, 0.25), 1f)) g.DrawPath(pen, path);
            using (Font big = new Font("Microsoft YaHei UI", 20f, FontStyle.Bold))
            using (SolidBrush b = new SolidBrush(P.Text))
                g.DrawString(_title, big, b, 30, 33);
            using (Font small = new Font("Microsoft YaHei UI", 10f))
            using (SolidBrush b = new SolidBrush(P.Muted))
                g.DrawString(_subtitle, small, b, 32, 82);
            using (SolidBrush accent = new SolidBrush(UiKit.Blend(P.SurfaceAlt, P.Accent, 0.16)))
            {
                g.FillEllipse(accent, Width - 170, -70, 260, 260);
                g.FillEllipse(new SolidBrush(UiKit.Blend(P.SurfaceAlt, P.Accent, 0.10)), Width - 290, 50, 150, 150);
            }
            using (Font decor = new Font("Microsoft YaHei UI", 30f, FontStyle.Bold))
            using (SolidBrush b = new SolidBrush(UiKit.Blend(P.SurfaceAlt, P.Accent, 0.35)))
                g.DrawString("竹", decor, b, Width - 132, 40);
        }
    }

    public class MainForm : Form
    {
        public Palette P;
        public Dictionary<string, object> State;
        public int CurrentIndex;
        private Sidebar nav;
        private Panel right, header, contentHost;
        private Label titleLbl, subtitleLbl, appearanceHint;
        private GhostButton appearanceBtn, resetBtn;
        private BambooPage currentPage;
        private bool reloadPending;

        public MainForm() : this(0)
        {
        }

        public MainForm(int initialIndex)
        {
            CurrentIndex = initialIndex >= 0 && initialIndex <= 19 && initialIndex != 7 ? initialIndex : 0;
            Text = DataStore.ProductName;
            // 打开时按主屏工作区居中；"置顶"只在打开瞬间做一次，随后解除，避免设置中心永久压住其它应用。
            StartPosition = FormStartPosition.Manual;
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

        public static bool IsDarkMode(Dictionary<string, object> state)
        {
            string mode = DataStore.GetAppearanceMode(state);
            if (mode == "dark") return true;
            if (mode == "light") return false;
            bool systemDark = SystemPrefersDark();
            // 跟随配色：设置中心跟随当前候选窗实际生效的那套配色（浅/深按实际生效的方案），而不是系统主题。
            try
            {
                ThemeScheme scheme = ThemeStudio.GetEffectiveCandidateScheme(state, null, systemDark);
                bool? schemeDark = ThemeStudio.SchemeIsDark(scheme);
                if (schemeDark.HasValue) return schemeDark.Value;
            }
            catch { }
            // 方案无法判定时退回系统深浅，保证设置中心仍可用。
            return systemDark;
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
            string themeId = DataStore.GetActiveTheme(State);
            bool dark = IsDarkMode(State);
            P = Palette.Load(themeId, dark);
            BackColor = P.Bg;
            nav = new Sidebar(P);
            nav.SetSelected(CurrentIndex);
            nav.SelectedIndexChanged += delegate(int index) { CurrentIndex = index; RebuildPage(); };
            right = new Panel { BackColor = P.Bg };
            header = new Panel { BackColor = P.Bg };
            contentHost = new Panel { BackColor = P.Bg };
            titleLbl = UiKit.Label("", 18f, true, P.Text);
            subtitleLbl = UiKit.Label("", 9.5f, false, P.Muted);
            appearanceBtn = new GhostButton(P, "");
            appearanceBtn.Font = new Font("Microsoft YaHei UI", 9f);
            appearanceBtn.Size = new Size(220, 34);
            appearanceBtn.Click += delegate
            {
                string mode = DataStore.GetAppearanceMode(State);
                string next = mode == "scheme" ? "light" : (mode == "light" ? "dark" : "scheme");
                DataStore.SetAppearanceMode(State, next);
                DataStore.SaveState(State);
                RequestReload();
            };
            resetBtn = new GhostButton(P, "恢复本页默认");
            resetBtn.Font = new Font("Microsoft YaHei UI", 9f);
            resetBtn.Size = new Size(112, 34);
            resetBtn.Visible = false;
            resetBtn.Click += delegate { ResetCurrentPage(); };
            header.Controls.Add(titleLbl);
            header.Controls.Add(subtitleLbl);
            header.Controls.Add(appearanceBtn);
            header.Controls.Add(resetBtn);
            appearanceHint = UiKit.Label("设置页外观跟随当前候选窗配色", 8f, false, P.Muted);
            header.Controls.Add(appearanceHint);
            right.Controls.Add(header);
            right.Controls.Add(contentHost);
            Controls.Add(right);
            Controls.Add(nav);
            nav.Dock = DockStyle.Left;
            right.Dock = DockStyle.Fill;
            right.Resize += delegate { LayoutRight(); };
            ResumeLayout(true);
            LayoutRight();
            // 停靠完成后侧栏才有真实高度：再按选中页把对应行滚入可见区（页 15/16/17 在矮窗口里需要滚动）。
            nav.SetSelected(CurrentIndex);
            RebuildPage();
        }

        private void LayoutRight()
        {
            if (right == null || header == null || contentHost == null) return;
            header.Bounds = new Rectangle(0, 0, right.Width, 88);
            contentHost.Bounds = new Rectangle(0, 88, right.Width, Math.Max(0, right.Height - 88));
            titleLbl.Location = new Point(30, 19);
            subtitleLbl.Location = new Point(32, 54);
            appearanceBtn.Location = new Point(Math.Max(240, header.Width - appearanceBtn.Width - 30), 26);
            resetBtn.Location = new Point(Math.Max(150, appearanceBtn.Left - resetBtn.Width - 10), 26);
            appearanceHint.Location = new Point(Math.Max(240, appearanceBtn.Right - appearanceHint.Width), appearanceBtn.Bottom + 3);
        }

        private void UpdateHeader()
        {
            titleLbl.Text = Pages.Title(CurrentIndex);
            subtitleLbl.Text = Pages.Subtitle(CurrentIndex);
            string mode = DataStore.GetAppearanceMode(State);
            string label = mode == "dark" ? "深色" : (mode == "light" ? "浅色" : "跟随配色");
            appearanceBtn.Text = "设置页外观：" + label + "  ⇄";
            if (appearanceHint != null) appearanceHint.ForeColor = P.Muted;
            titleLbl.ForeColor = P.Text;
            subtitleLbl.ForeColor = P.Muted;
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

        /// <summary>标题栏「恢复本页默认」：确认后只覆盖当前页用到的设置键，然后重新加载该页。</summary>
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
