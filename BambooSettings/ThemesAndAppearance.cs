using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// 候选窗预览：直接调用 WeaselUI 的原生布局、DirectWrite 文字与 Direct2D 绘制，
    /// 再把真实候选窗位图等比放入控件。设置中心不模拟颜色、字体、圆角或间距。
    /// </summary>
    public class ThemePreview : Control
    {
        private readonly Palette _p;
        private ThemeView _view;
        private bool _dark, _vertical;

        public ThemePreview(Palette p)
        {
            _p = p ?? Palette.Load("", false);
            BackColor = _p.Surface;
            TabStop = false;
            AccessibleName = "候选窗原生预览";
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public ThemeView View { get { return _view; } }
        public bool IsDarkPreview { get { return _dark; } }
        public bool IsVertical { get { return _vertical; } }

        public void SetView(ThemeView view, bool dark, bool vertical)
        {
            _view = view;
            _dark = dark;
            _vertical = vertical;
            Invalidate();
        }

        /// <summary>与 ThemeStudio 编辑器共用的 ARGB/RRGGBB 颜色解析。</summary>
        public static Color ParseHex(string value, Color fallback)
        {
            try
            {
                if (value == null) return fallback;
                string v = value.Trim();
                if (v.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) v = v.Substring(2);
                else if (v.StartsWith("#", StringComparison.Ordinal)) v = v.Substring(1);
                if (v.Length == 6) return Color.FromArgb(255, Convert.ToInt32(v.Substring(0, 2), 16), Convert.ToInt32(v.Substring(2, 2), 16), Convert.ToInt32(v.Substring(4, 2), 16));
                if (v.Length == 8) return Color.FromArgb(Convert.ToInt32(v.Substring(0, 2), 16), Convert.ToInt32(v.Substring(2, 2), 16), Convert.ToInt32(v.Substring(4, 2), 16), Convert.ToInt32(v.Substring(6, 2), 16));
            }
            catch { }
            return fallback;
        }

        private int PreviewCount()
        {
            // 横向候选在卡片宽度内以较少候选保持接近实际字号；竖排可完整容纳四行。
            if (_vertical)
            {
                if (ClientSize.Height >= 320) return 6;
                return ClientSize.Height >= 280 ? 4 : 2;
            }
            if (ClientSize.Width >= 1160) return 6;
            if (ClientSize.Width >= 700) return 4;
            if (ClientSize.Width >= 440) return 3;
            return 2;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            ThemeView view = _view;
            if (view == null)
            {
                DrawMessage(g, "选择配色后显示真实候选窗预览");
                return;
            }
            Bitmap bitmap = NativeThemeRenderer.Get(view, PreviewCount());
            if (bitmap == null)
            {
                DrawMessage(g, string.IsNullOrEmpty(NativeThemeRenderer.LastError) ? "原生预览暂不可用" : NativeThemeRenderer.LastError);
                return;
            }
            RectangleF area = ClientRectangle;
            area.Inflate(-8f, -8f);
            if (area.Width <= 1f || area.Height <= 1f) return;
            float scale = Math.Min(area.Width / bitmap.Width, area.Height / bitmap.Height);
            if (scale > 1f) scale = 1f;
            if (scale <= 0f) return;
            float width = bitmap.Width * scale;
            float height = bitmap.Height * scale;
            float left = area.X + (area.Width - width) / 2f;
            float top = area.Y + (area.Height - height) / 2f;
            InterpolationMode oldInterpolation = g.InterpolationMode;
            PixelOffsetMode oldPixelOffset = g.PixelOffsetMode;
            CompositingQuality oldCompositing = g.CompositingQuality;
            try
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.DrawImage(bitmap, new RectangleF(left, top, width, height));
            }
            finally
            {
                g.InterpolationMode = oldInterpolation;
                g.PixelOffsetMode = oldPixelOffset;
                g.CompositingQuality = oldCompositing;
            }
        }

        private void DrawMessage(Graphics g, string text)
        {
            Color color = ((BackColor.R + BackColor.G + BackColor.B) < 360) ? Color.FromArgb(218, 218, 218) : Color.FromArgb(86, 86, 86);
            using (StringFormat format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
            using (SolidBrush brush = new SolidBrush(color))
            {
                Rectangle area = ClientRectangle;
                area.Inflate(-14, -14);
                g.DrawString(text ?? "", Font, brush, area, format);
            }
        }
    }

    // ============================================================================================
    // 主题工作台通用小工具（提示框 / 输入框 / 列表选择 / 原文编辑）
    // ============================================================================================
    internal static class ThemeUi
    {
        public static Color ErrorColor(Palette p)
        {
            Color s = p.Surface;
            bool dark = (s.R + s.G + s.B) < 380;
            return dark ? Color.FromArgb(255, 146, 134) : Color.FromArgb(176, 42, 32);
        }

        public static bool Confirm(Form owner, string title, string text)
        {
            return MessageBox.Show(owner, text, title, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK;
        }

        public static string Prompt(Form owner, Palette p, string title, string caption, string initial)
        {
            using (Form dlg = new Form())
            {
                dlg.Text = title;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.MinimizeBox = false;
                dlg.MaximizeBox = false;
                dlg.ShowInTaskbar = false;
                dlg.ClientSize = new Size(460, 154);
                dlg.BackColor = p.Surface;
                dlg.ForeColor = p.Text;
                dlg.Font = new Font("Microsoft YaHei UI", 9.5f);
                Label lbl = new Label { Text = caption, AutoSize = false, Location = new Point(20, 18), Size = new Size(420, 22), ForeColor = p.Text, BackColor = p.Surface };
                TextBox tb = new TextBox { Text = initial ?? "", Location = new Point(20, 48), Size = new Size(420, 26), BackColor = p.SurfaceAlt, ForeColor = p.Text, BorderStyle = BorderStyle.FixedSingle };
                Button ok = new AccentButton(p, "确定") { Location = new Point(252, 100), Size = new Size(88, 34), DialogResult = DialogResult.OK };
                Button cancel = new GhostButton(p, "取消") { Location = new Point(352, 100), Size = new Size(88, 34), DialogResult = DialogResult.Cancel };
                dlg.Controls.Add(lbl); dlg.Controls.Add(tb); dlg.Controls.Add(ok); dlg.Controls.Add(cancel);
                dlg.AcceptButton = ok; dlg.CancelButton = cancel;
                tb.SelectAll();
                return dlg.ShowDialog(owner) == DialogResult.OK ? tb.Text.Trim() : null;
            }
        }

        public static int Pick(Form owner, Palette p, string title, string caption, List<string> items)
        {
            using (Form dlg = new Form())
            {
                dlg.Text = title;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.MinimizeBox = false;
                dlg.MaximizeBox = false;
                dlg.ShowInTaskbar = false;
                dlg.ClientSize = new Size(600, 420);
                dlg.BackColor = p.Surface;
                dlg.ForeColor = p.Text;
                dlg.Font = new Font("Microsoft YaHei UI", 9.5f);
                Label lbl = new Label { Text = caption, AutoSize = false, Location = new Point(20, 16), Size = new Size(560, 38), ForeColor = p.Muted, BackColor = p.Surface };
                ListBox lb = new ListBox
                {
                    Location = new Point(20, 60), Size = new Size(560, 290), BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false,
                    Font = new Font("Microsoft YaHei UI", 9.5f), BackColor = p.SurfaceAlt, ForeColor = p.Text
                };
                if (items != null) foreach (string s in items) lb.Items.Add(s);
                if (lb.Items.Count > 0) lb.SelectedIndex = 0;
                Button ok = new AccentButton(p, "复制到默认包") { Location = new Point(392, 366), Size = new Size(188, 34), DialogResult = DialogResult.OK, Enabled = lb.Items.Count > 0 };
                Button cancel = new GhostButton(p, "取消") { Location = new Point(292, 366), Size = new Size(88, 34), DialogResult = DialogResult.Cancel };
                dlg.Controls.Add(lbl); dlg.Controls.Add(lb); dlg.Controls.Add(ok); dlg.Controls.Add(cancel);
                dlg.AcceptButton = ok; dlg.CancelButton = cancel;
                return dlg.ShowDialog(owner) == DialogResult.OK ? lb.SelectedIndex : -1;
            }
        }

        /// <summary>多行原文编辑对话框：OK 前调用 validate，返回 null 表示通过；返回文本或 null（取消）。</summary>
        public static string EditText(Form owner, Palette p, string title, string caption, string initial, Func<string, string> validate)
        {
            using (Form dlg = new Form())
            {
                dlg.Text = title;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.FormBorderStyle = FormBorderStyle.Sizable;
                dlg.MinimumSize = new Size(640, 460);
                dlg.ClientSize = new Size(760, 580);
                dlg.ShowInTaskbar = false;
                dlg.BackColor = p.Surface;
                dlg.ForeColor = p.Text;
                dlg.Font = new Font("Microsoft YaHei UI", 9.5f);
                Label lbl = new Label { Text = caption, AutoSize = false, Location = new Point(20, 14), Size = new Size(720, 40), ForeColor = p.Muted, BackColor = p.Surface, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
                TextBox tb = new TextBox
                {
                    Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false, AcceptsReturn = true, AcceptsTab = true,
                    Font = new Font("Consolas", 9.5f), BackColor = p.SurfaceAlt, ForeColor = p.Text, BorderStyle = BorderStyle.FixedSingle,
                    Location = new Point(20, 62), Size = new Size(720, 440), Text = initial ?? "", Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
                };
                Label errLbl = new Label { Text = "", AutoSize = false, Location = new Point(20, 512), Size = new Size(540, 44), ForeColor = ErrorColor(p), BackColor = p.Surface, Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
                Button ok = new AccentButton(p, "校验并保存") { Location = new Point(548, 530), Size = new Size(120, 34), Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
                Button cancel = new GhostButton(p, "取消") { Location = new Point(676, 530), Size = new Size(64, 34), Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
                ok.Click += delegate
                {
                    string err = null;
                    try { err = validate != null ? validate(tb.Text) : null; }
                    catch (Exception ex) { err = ex.Message; }
                    if (!string.IsNullOrEmpty(err)) { errLbl.Text = err; tb.Focus(); return; }
                    dlg.DialogResult = DialogResult.OK;
                };
                cancel.Click += delegate { dlg.DialogResult = DialogResult.Cancel; };
                dlg.Controls.Add(lbl); dlg.Controls.Add(tb); dlg.Controls.Add(errLbl); dlg.Controls.Add(ok); dlg.Controls.Add(cancel);
                dlg.CancelButton = cancel;
                dlg.AcceptButton = ok;
                return dlg.ShowDialog(owner) == DialogResult.OK ? tb.Text : null;
            }
        }
    }

    // ============================================================================================
    // 配色卡片 + 响应式网格（主题工作台）
    // ============================================================================================
    internal sealed class SchemeCard : CardPanel
    {
        // n25 两列配色卡：迷你候选预览 + 名称/ID/状态 + “根据系统配色自动切换深浅”勾选（仅成对配色可见）+ “启用配色/⋯”按钮行。
        public const int CardHeight = 270;
        public const int PreviewHeight = 124;

        public readonly string SchemeId;
        public readonly ThemePreview Preview;
        public readonly CheckBox AutoCheck;
        private readonly Palette _p;
        private readonly Label _name, _id, _badge, _state;
        private readonly FlowLayoutPanel _buttons;
        private readonly GhostButton _btnEnable, _btnMore;
        private readonly ContextMenuStrip _moreMenu;
        private readonly Action<string> _onSelect;
        private readonly Action<string, bool> _onEnable;
        private readonly string _role;
        private readonly string _displayName;
        private bool _pairAvailable;

        public SchemeCard(Palette p, string schemeId, string displayName, string author, string role,
            Action<string> onSelect, Action<string, bool> onEnable, EventHandler onEdit, EventHandler onCopy, EventHandler onDelete)
            : base(p, 0)
        {
            _p = p;
            SchemeId = schemeId ?? "";
            _role = role ?? "";
            _displayName = string.IsNullOrEmpty(displayName) ? SchemeId : displayName;
            _onSelect = onSelect;
            _onEnable = onEnable;
            Radius = 8;
            Margin = new Padding(0);
            DoubleBuffered = true;

            _name = new Label
            {
                Text = _displayName, AutoSize = false, AutoEllipsis = true,
                Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold), ForeColor = p.Text, BackColor = p.Surface,
                TextAlign = ContentAlignment.MiddleLeft
            };
            _badge = new Label
            {
                Text = _role == "light" ? "浅色" : (_role == "dark" ? "深色" : "通用"), AutoSize = false, TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Microsoft YaHei UI", 7.5f, FontStyle.Bold), ForeColor = p.Accent,
                BackColor = UiKit.Blend(p.Surface, p.Accent, 0.14), Size = new Size(40, 18)
            };
            _id = new Label
            {
                Text = SchemeId + (string.IsNullOrEmpty(author) ? "" : "  ·  " + author), AutoSize = false, AutoEllipsis = true,
                Font = new Font("Consolas", 7.5f), ForeColor = p.Muted, BackColor = p.Surface, TextAlign = ContentAlignment.MiddleLeft
            };
            Preview = new ThemePreview(p) { Location = new Point(12, 12), Size = new Size(320, PreviewHeight), BackColor = p.SurfaceAlt };
            Preview.Click += delegate { if (_onSelect != null) _onSelect(SchemeId); };
            _state = new Label
            {
                Text = "", AutoSize = false, AutoEllipsis = true, Font = new Font("Microsoft YaHei UI", 8.3f),
                ForeColor = p.Accent, BackColor = p.Surface, TextAlign = ContentAlignment.MiddleLeft
            };
            AutoCheck = new CheckBox
            {
                Text = "根据系统配色自动切换深浅", AutoSize = false, Visible = false, FlatStyle = FlatStyle.Flat,
                Font = new Font("Microsoft YaHei UI", 8.4f), ForeColor = p.Text, BackColor = p.Surface,
                TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0), Padding = new Padding(0), TabStop = false,
                AccessibleName = "根据系统配色自动切换深浅 " + _displayName
            };
            AutoCheck.FlatAppearance.BorderColor = p.Border;
            _buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = p.Surface, Margin = new Padding(0), Padding = new Padding(0) };
            _btnEnable = ActionButton("启用配色");
            _btnEnable.AccessibleName = "启用配色 " + _displayName;
            _btnEnable.Click += delegate { if (_onEnable != null) _onEnable(SchemeId, _pairAvailable && AutoCheck.Checked); };
            _btnMore = ActionButton("⋯");
            _btnMore.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            _btnMore.Padding = new Padding(2, 0, 2, 0);
            _btnMore.Size = new Size(28, 28);
            _btnMore.TabStop = false;
            _btnMore.AccessibleName = "更多操作 " + _displayName;
            _moreMenu = new ContextMenuStrip();
            _moreMenu.Items.Add("编辑配色…", null, delegate { if (onEdit != null) onEdit(_btnMore, EventArgs.Empty); });
            _moreMenu.Items.Add("复制配色…", null, delegate { if (onCopy != null) onCopy(_btnMore, EventArgs.Empty); });
            _moreMenu.Items.Add(new ToolStripSeparator());
            _moreMenu.Items.Add("删除配色…", null, delegate { if (onDelete != null) onDelete(_btnMore, EventArgs.Empty); });
            _btnMore.Click += delegate
            {
                try { _moreMenu.Show(_btnMore, new Point(0, _btnMore.Height)); } catch { }
            };
            _buttons.Controls.Add(_btnEnable);
            _buttons.Controls.Add(_btnMore);

            Controls.Add(_name); Controls.Add(_badge); Controls.Add(_id); Controls.Add(Preview); Controls.Add(_state); Controls.Add(AutoCheck); Controls.Add(_buttons);
            LayoutChildren();
        }

        private GhostButton ActionButton(string text)
        {
            GhostButton b = new GhostButton(_p, text);
            b.Font = new Font("Microsoft YaHei UI", 8.2f);
            b.Height = 28;
            b.Width = 96;
            b.Padding = new Padding(5, 0, 5, 0);
            b.Margin = new Padding(0, 0, 4, 0);
            b.TabStop = false;
            return b;
        }

        public void SetSelected(bool selected)
        {
            if (Selected == selected) return;
            Selected = selected;
            Invalidate();
        }

        public bool Selected;

        public void SetRoleState(ThemeRoles applied, bool auto, string file, bool pairAvailable)
        {
            bool appliedLight = applied != null && applied.Light != null && string.Equals(applied.Light.File, file, StringComparison.OrdinalIgnoreCase) && string.Equals(applied.Light.Scheme, SchemeId, StringComparison.Ordinal);
            bool appliedDark = applied != null && applied.Dark != null && string.Equals(applied.Dark.File, file, StringComparison.OrdinalIgnoreCase) && string.Equals(applied.Dark.Scheme, SchemeId, StringComparison.Ordinal);
            bool appliedAny = appliedLight || appliedDark;
            _pairAvailable = pairAvailable;
            if (appliedAny) _state.Text = auto ? "当前启用 · 随系统配色自动切换深浅" : "当前启用 · 固定使用此配色";
            else _state.Text = "";
            _state.ForeColor = _p.Accent;

            StyleRoleButton(_btnEnable, appliedAny, "✓ 已启用", "启用配色");

            // 只有存在浅/深配对的配色才显示勾选框；未启用的配对卡默认不勾选（启用时直接使用该配色）。
            AutoCheck.Visible = pairAvailable;
            bool wantCheck = pairAvailable && appliedAny && auto;
            if (AutoCheck.Checked != wantCheck) AutoCheck.Checked = wantCheck;
            LayoutChildren();
        }

        private void StyleRoleButton(GhostButton b, bool applied, string appliedText, string normalText)
        {
            b.Text = applied ? appliedText : normalText;
            if (applied)
            {
                b.BackColor = _p.ButtonBg;
                b.ForeColor = _p.ButtonText;
                b.FlatAppearance.BorderColor = _p.ButtonBg;
                b.FlatAppearance.MouseOverBackColor = _p.ButtonHover;
                b.FlatAppearance.MouseDownBackColor = _p.ButtonPressed;
            }
            else
            {
                b.BackColor = _p.Surface;
                b.ForeColor = _p.Text;
                b.FlatAppearance.BorderColor = _p.Border;
                b.FlatAppearance.MouseOverBackColor = _p.Selection;
                b.FlatAppearance.MouseDownBackColor = _p.Selection;
            }
        }

        public void SetStateNote(string note)
        {
            _state.Text = note ?? "";
            _state.ForeColor = _p.Muted;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutChildren();
        }

        private void LayoutChildren()
        {
            int pad = 12;
            int inner = Math.Max(120, Width - pad * 2);
            Preview.Location = new Point(pad, pad);
            Preview.Size = new Size(inner, PreviewHeight);
            int y = pad + PreviewHeight + 8;
            _name.Location = new Point(pad, y);
            _name.Size = new Size(Math.Max(80, inner - 48), 22);
            _badge.Location = new Point(Width - pad - 40, y + 2);
            _id.Location = new Point(pad, y + 23);
            _id.Size = new Size(inner, 16);
            _state.Location = new Point(pad, y + 40);
            _state.Size = new Size(inner, 16);
            AutoCheck.Location = new Point(pad, y + 58);
            AutoCheck.Size = new Size(inner, 22);
            _buttons.Location = new Point(pad, y + 84);
            _buttons.Size = new Size(inner, 30);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Selected)
            {
                UiKit.DrawRound(e.Graphics, _p.Accent, new Rectangle(1, 1, Width - 3, Height - 3), Radius, 2f);
            }
        }
    }

    internal sealed class SchemeGridPanel : Panel
    {
        private readonly Palette _p;
        private readonly List<SchemeCard> _cards = new List<SchemeCard>();
        public const int Gap = 12;

        public SchemeGridPanel(Palette p)
        {
            _p = p;
            BackColor = p.Bg;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public List<SchemeCard> Cards { get { return _cards; } }

        public void SetCards(List<SchemeCard> cards)
        {
            SuspendLayout();
            Controls.Clear();
            _cards.Clear();
            if (cards != null)
            {
                foreach (SchemeCard c in cards) { _cards.Add(c); Controls.Add(c); }
            }
            ResumeLayout(false);
            Relayout();
        }

        public void Relayout()
        {
            int width = Width;
            if (width <= 0 && Parent != null) width = Parent.ClientSize.Width;
            if (width < 320) width = 320;
            // 配色卡固定最多两列（用户要求一行只显示两个配色）。
            int cols = width >= 458 ? 2 : 1;
            int cardW = Math.Max(220, (width - Gap * (cols - 1)) / cols);
            for (int i = 0; i < _cards.Count; i++)
            {
                int col = i % cols, row = i / cols;
                _cards[i].SetBounds(col * (cardW + Gap), row * (SchemeCard.CardHeight + Gap), cardW, SchemeCard.CardHeight);
            }
            int rows = _cards.Count == 0 ? 0 : (_cards.Count + cols - 1) / cols;
            int h = rows == 0 ? 0 : rows * SchemeCard.CardHeight + (rows - 1) * Gap;
            if (Height != h) Height = h;
        }
    }

    // ============================================================================================
    // 配色工作台：主题包 → 配色卡片网格 / 草稿编辑 / 浅深角色 / 保存（编译）与显式部署
    // ============================================================================================
    public class ThemesPage : BambooPage
    {
        private readonly List<ThemeSource> _sources = new List<ThemeSource>();
        private readonly List<ThemeSource> _allSources = new List<ThemeSource>();

        private CardPanel _pkgCard, _rolesCard, _editorCard;
        private Label _hint, _pkgLabel, _pkgInfo, _status;
        private Label _rolesDesc, _roleLightLabel, _roleDarkLabel, _appliedLabel;
        private ComboBox _pkgCombo;
        private FlowLayoutPanel _pkgButtons, _roleButtons, _editorButtons;
        private SchemeGridPanel _grid;

        private ThemePreview _editorPreview;
        private Label _editorTitle, _editorHint, _editorError, _editorInfo, _edId, _edRoleLabel;
        private TextBox _edName, _edAuthor, _newColorKey, _newColorValue;
        private Panel _colorsHost;
        private Button _btnAddColor;
        private readonly List<ColorRow> _colorRows = new List<ColorRow>();
        private readonly List<SchemeCard> _cards = new List<SchemeCard>();

        private ThemeSource _src;
        private TYNode _baseRoot, _patch, _effective;
        private string _loadedBaseHash = "", _loadedCustomHash = "";
        private ThemeRoles _roles = new ThemeRoles();
        private ThemeRoles _appliedRoles = new ThemeRoles();
        private string _selectedSchemeId = "";
        private string _editSchemeId = "";
        private string _editSchemeName = "";
        private bool _editing, _loading, _busy, _dirty;
        private bool _appliedAuto;
        private bool _pvDark, _pvVertical;

        internal sealed class ColorRow
        {
            public string Key = "";
            public bool InBase;
            public TextBox Box;
            public Button Swatch;
            public Button Remove;
            public bool Valid = true;
        }

        public ThemesPage(MainForm form) : base(form)
        {
            BuildPackageCard();
            BuildRolesCard();
            BuildEditorCard();
            _grid = new SchemeGridPanel(P) { Margin = new Padding(0, 0, 0, 10), BackColor = P.Bg };
            _grid.Resize += delegate { _grid.Relayout(); };
            Stack.Controls.Add(_grid);
            ReloadAll(null, null);
        }

        private void RunBusySafe(Action action)
        {
            if (_busy) return;
            _busy = true;
            try { RunBusy(Form, action); }
            finally { _busy = false; }
        }
        // ============================================================ 构建界面

        private Button MakeButton(string text, int width, bool accent, EventHandler click)
        {
            Button b = accent ? (Button)new AccentButton(P, text) : new GhostButton(P, text);
            b.Size = new Size(width, 34);
            b.Margin = new Padding(0, 0, 6, 6);
            if (click != null) b.Click += click;
            return b;
        }

        private void BuildPackageCard()
        {
            _pkgCard = NewCard(270);
            AddLabel(_pkgCard, "主题工作台 · 主题包", 13f, true, P.Text, 24, 18);
            _hint = AddWrap(_pkgCard, "一个主题文件就是一个主题包：themes\\Bamboo.yaml（基础文件，只读真相）+ 可选同目录 Bamboo.custom.yaml（标准 Rime patch，改动写这里）→ 编译为 themes\\build\\Bamboo.yaml。额外自定义主题是 themes 根目录下平铺的 <名称>.yaml（+ 可选 <名称>.custom.yaml）。保存只写补丁并编译；在配色卡片上点“启用配色”会立即写入 weasel.custom.yaml 并部署生效。", 9f, false, P.Muted, 24, 46, 600);
            _pkgLabel = AddLabel(_pkgCard, "主题包", 9.5f, false, P.Text, 24, 150);
            _pkgCombo = new ComboBox
            {
                Location = new Point(88, 146), Size = new Size(360, 28), DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat,
                BackColor = P.SurfaceAlt, ForeColor = P.Text, Font = new Font("Microsoft YaHei UI", 9.5f)
            };
            _pkgCombo.SelectedIndexChanged += delegate { if (!_loading && !_busy) OnPackageChanged(); };
            _pkgCard.Controls.Add(_pkgCombo);
            _pkgInfo = AddWrap(_pkgCard, "", 8.5f, false, P.Muted, 24, 184, 600);
            _pkgButtons = new FlowLayoutPanel { Location = new Point(24, 220), Size = new Size(600, 40), WrapContents = true, BackColor = P.Surface, Margin = new Padding(0) };
            _pkgButtons.Controls.Add(MakeButton("新建主题包…", 104, false, OnNewPackage));
            _pkgButtons.Controls.Add(MakeButton("删除当前主题包", 112, false, OnDeletePackage));
            _pkgButtons.Controls.Add(MakeButton("刷新", 60, false, OnRefresh));
            _pkgButtons.Controls.Add(MakeButton("打开主题目录", 100, false, OnOpenDir));
            _pkgButtons.Controls.Add(MakeButton("混搭：从其它主题包复制配色到 Bamboo", 236, false, OnMixCopy));
            _pkgButtons.Controls.Add(MakeButton("编辑补丁原文…", 112, false, OnEditRaw));
            _pkgCard.Controls.Add(_pkgButtons);
            _status = AddWrap(_pkgCard, "", 8.8f, false, P.Muted, 24, 270, 600);
            _pkgCard.Resize += delegate { LayoutPackageCard(); };
        }

        private void LayoutPackageCard()
        {
            if (_pkgCard == null) return;
            int inner = Math.Max(300, _pkgCard.Width - 48);
            _hint.MaximumSize = new Size(inner, 0);
            int y = 46 + _hint.PreferredSize.Height + 10;
            _pkgLabel.Location = new Point(24, y + 5);
            _pkgCombo.Location = new Point(88, y);
            _pkgCombo.Width = Math.Min(420, Math.Max(200, inner - 64));
            y += 34;
            _pkgInfo.Location = new Point(24, y);
            _pkgInfo.MaximumSize = new Size(inner, 0);
            y += _pkgInfo.PreferredSize.Height + 10;
            _pkgButtons.Location = new Point(24, y);
            _pkgButtons.Width = inner;
            Size pref = _pkgButtons.GetPreferredSize(new Size(inner, 0));
            _pkgButtons.Height = Math.Max(34, pref.Height);
            y += _pkgButtons.Height + 4;
            _status.Location = new Point(24, y);
            _status.MaximumSize = new Size(inner, 0);
            int h = y + Math.Max(18, _status.PreferredSize.Height) + 16;
            if (_pkgCard.Height != h) _pkgCard.Height = h;
        }

        private void BuildRolesCard()
        {
            _rolesCard = NewCard(230);
            AddLabel(_rolesCard, "当前候选窗配色", 13f, true, P.Text, 24, 18);
        _rolesDesc = AddWrap(_rolesCard, "在配色卡片上点“启用配色”会立即写入当前 profile 的 weasel.custom.yaml 并部署生效（写入或部署失败会自动回滚）。若卡片上方有“根据系统配色自动切换深浅”复选框并已勾选，启用后 Windows 为浅色时用浅色配色、为深色时用深色配色；不勾选则固定使用该配色。没有浅/深配对的配色不显示该复选框，只能固定使用。卡片上的“✓ 已启用”标出当前已部署的配色。右上角“设置页外观”只改变设置中心自身，不影响候选窗。", 9f, false, P.Muted, 24, 46, 600);
            _roleLightLabel = AddWrap(_rolesCard, "", 9.2f, false, P.Text, 24, 110, 600);
            _roleDarkLabel = AddWrap(_rolesCard, "", 9.2f, false, P.Text, 24, 136, 600);
            _appliedLabel = AddWrap(_rolesCard, "", 8.5f, false, P.Muted, 24, 164, 600);
            _roleButtons = new FlowLayoutPanel { Location = new Point(24, 190), Size = new Size(600, 40), WrapContents = true, BackColor = P.Surface, Margin = new Padding(0) };
            _roleButtons.Controls.Add(MakeButton("保存主题修改并部署", 160, true, OnSaveAndDeploy));
            _roleButtons.Controls.Add(MakeButton("仅保存主题文件并编译（不部署）", 220, false, OnSaveOnly));
            _roleButtons.Controls.Add(MakeButton("还原草稿", 88, false, OnRevertDraft));
            _rolesCard.Controls.Add(_roleButtons);
            _rolesCard.Resize += delegate { LayoutRolesCard(); };
        }

        private void LayoutRolesCard()
        {
            if (_rolesCard == null) return;
            int inner = Math.Max(300, _rolesCard.Width - 48);
            _rolesDesc.MaximumSize = new Size(inner, 0);
            int y = 46 + _rolesDesc.PreferredSize.Height + 8;
            _roleLightLabel.Location = new Point(24, y);
            _roleLightLabel.MaximumSize = new Size(inner, 0);
            y += _roleLightLabel.PreferredSize.Height + 2;
            _roleDarkLabel.Location = new Point(24, y);
            _roleDarkLabel.MaximumSize = new Size(inner, 0);
            y += _roleDarkLabel.PreferredSize.Height + 4;
            _appliedLabel.Location = new Point(24, y);
            _appliedLabel.MaximumSize = new Size(inner, 0);
            y += _appliedLabel.PreferredSize.Height + 8;
            _roleButtons.Location = new Point(24, y);
            _roleButtons.Width = inner;
            Size pref = _roleButtons.GetPreferredSize(new Size(inner, 0));
            _roleButtons.Height = Math.Max(34, pref.Height);
            y += _roleButtons.Height + 8;
            if (_rolesCard.Height != y) _rolesCard.Height = y;
        }

        private void BuildEditorCard()
        {
            _editorCard = NewCard(790);
            _editorCard.Visible = false;
            _editorTitle = AddLabel(_editorCard, "编辑配色", 13f, true, P.Text, 24, 18);
            _editorHint = AddWrap(_editorCard, "这里只修改草稿：颜色/名称改动立即反映到下方卡片预览和右侧预览；点击“保存到补丁并编译”才写入 companion patch 并重新编译（不部署）。基础主题文件不会被改写；基础方案里已有的颜色键不能在补丁里删除，只能改值。颜色按 color_format: argb 书写（0xAARRGGBB 或 0xRRGGBB）。", 8.8f, false, P.Muted, 24, 44, 600);
            AddLabel(_editorCard, "方案 ID", 9f, false, P.Muted, 24, 104);
            _edId = AddLabel(_editorCard, "", 9.2f, true, P.Text, 92, 104);
            AddLabel(_editorCard, "显示名", 9f, false, P.Muted, 268, 104);
            _edName = new TextBox { Location = new Point(330, 100), Size = new Size(220, 26), BackColor = P.SurfaceAlt, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Microsoft YaHei UI", 9.2f) };
            _edName.TextChanged += delegate { if (!_loading && _editing) OnEditorTextChanged(); };
            _editorCard.Controls.Add(_edName);
            AddLabel(_editorCard, "作者", 9f, false, P.Muted, 24, 138);
            _edAuthor = new TextBox { Location = new Point(92, 134), Size = new Size(200, 26), BackColor = P.SurfaceAlt, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Microsoft YaHei UI", 9.2f) };
            _edAuthor.TextChanged += delegate { if (!_loading && _editing) OnEditorTextChanged(); };
            _editorCard.Controls.Add(_edAuthor);
            _edRoleLabel = AddLabel(_editorCard, "", 8.8f, false, P.Muted, 308, 139);
            _editorError = AddWrap(_editorCard, "", 8.8f, false, ThemeUi.ErrorColor(P), 24, 168, 600);

            _editorPreview = new ThemePreview(P) { Location = new Point(24, 198), Size = new Size(600, 300) };
            _editorCard.Controls.Add(_editorPreview);
            _editorInfo = AddWrap(_editorCard, "", 8.5f, false, P.Muted, 24, 504, 600);

            AddLabel(_editorCard, "配色字段（*_color）", 9.5f, true, P.Text, 24, 532);
            _colorsHost = new Panel { Location = new Point(20, 558), Size = new Size(600, 196), BackColor = P.Surface, AutoScroll = true };
            _editorCard.Controls.Add(_colorsHost);
            FlowLayoutPanel addRow = new FlowLayoutPanel { Location = new Point(24, 760), Size = new Size(600, 34), WrapContents = false, BackColor = P.Surface, Margin = new Padding(0) };
            Label addLbl = new Label { Text = "添加字段", AutoSize = false, Size = new Size(70, 24), ForeColor = P.Muted, BackColor = P.Surface, TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Microsoft YaHei UI", 8.8f) };
            _newColorKey = new TextBox { Size = new Size(180, 26), BackColor = P.SurfaceAlt, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 9f) };
            _newColorValue = new TextBox { Size = new Size(110, 26), BackColor = P.SurfaceAlt, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 9f), Text = "0x000000" };
            _btnAddColor = new GhostButton(P, "＋ 添加") { Size = new Size(78, 28), Font = new Font("Microsoft YaHei UI", 8.8f), Margin = new Padding(4, 0, 0, 0) };
            _btnAddColor.Click += OnEditorAddColor;
            addRow.Controls.Add(addLbl); addRow.Controls.Add(_newColorKey); addRow.Controls.Add(_newColorValue); addRow.Controls.Add(_btnAddColor);
            _editorCard.Controls.Add(addRow);

            _editorButtons = new FlowLayoutPanel { Location = new Point(24, 802), Size = new Size(600, 40), WrapContents = true, BackColor = P.Surface, Margin = new Padding(0) };
            _editorButtons.Controls.Add(MakeButton("保存到补丁并编译", 150, true, delegate { SaveDraftNow(true); }));
            _editorButtons.Controls.Add(MakeButton("放弃草稿并还原", 130, false, OnRevertDraft));
            _editorButtons.Controls.Add(MakeButton("收起编辑器（草稿保留）", 170, false, delegate { HideEditor(); UpdateStatus("编辑器已收起；草稿仍保留在内存中（尚未写入磁盘）。点击“保存主题文件并编译”可写入。", false); }));
            _editorCard.Controls.Add(_editorButtons);
            _editorCard.Resize += delegate { LayoutEditorCard(); };
        }

        private void LayoutEditorCard()
        {
            if (_editorCard == null) return;
            int inner = Math.Max(300, _editorCard.Width - 48);
            _editorHint.MaximumSize = new Size(inner, 0);
            _editorError.MaximumSize = new Size(inner, 0);
            // 预览宽度：尽量用满内部宽度；高度保持 300 以完整显示真实候选窗
            int previewW = Math.Min(inner, 760);
            _editorPreview.Location = new Point(24, 198);
            _editorPreview.Size = new Size(previewW, 300);
            _editorInfo.Location = new Point(24, 504);
            _editorInfo.MaximumSize = new Size(inner, 0);
            _colorsHost.Location = new Point(20, 558);
            _colorsHost.Size = new Size(inner + 8, 196);
            _edName.Width = Math.Max(120, Math.Min(320, inner - 330 - 24));
            _editorButtons.Location = new Point(24, 802);
            _editorButtons.Width = inner;
            _editorCard.Height = 802 + 40 + 16;
            // 重新排列添加字段行与按钮（保持固定 y 与配色列表滚动区）
            foreach (Control c in _editorCard.Controls)
            {
                if (c is FlowLayoutPanel)
                {
                    FlowLayoutPanel fl = (FlowLayoutPanel)c;
                    if (fl.Controls.Count > 0 && fl.Controls[0] is Button) { fl.Location = new Point(24, 802); fl.Width = inner; }
                    else { fl.Location = new Point(24, 760); fl.Width = inner; }
                }
            }
        }

        // ============================================================ 数据载入

        private void ReloadAll(string preferFile, string preferScheme)
        {
            if (_busy) return;
            bool prev = _loading; _loading = true;
            int sel = -1;
            try
            {
                List<ThemeSource> list = ThemeStudio.LoadAll();
                if (list.Count == 0)
                {
                    try { ThemeStudio.EnsureStudioSeeds(new List<string>()); } catch { }
                    list = ThemeStudio.LoadAll();
                }
                _allSources.Clear(); _allSources.AddRange(list);
                _sources.Clear(); _sources.AddRange(list);
                _pkgCombo.Items.Clear();
                for (int i = 0; i < _sources.Count; i++)
                {
                    ThemeSource s = _sources[i];
                    string label = (s.IsDefault ? "★ " : "") + s.Title + "  ·  " + s.FileName + "  [" + s.Schemes.Count + " 套" + (s.HasCustom ? " · 有补丁" : "") + (s.Ok ? "" : " · 有错误") + "]";
                    _pkgCombo.Items.Add(label);
                    if (preferFile != null && string.Equals(_sources[i].RelativePath, preferFile, StringComparison.OrdinalIgnoreCase)) sel = i;
                    if (preferFile == null && _src != null && string.Equals(_sources[i].RelativePath, _src.RelativePath, StringComparison.OrdinalIgnoreCase)) sel = i;
                }
                if (sel < 0 && _sources.Count > 0) sel = 0;
                if (sel >= 0) _pkgCombo.SelectedIndex = sel;
            }
            finally { _loading = prev; }

            // 角色：已保存（已部署）角色规范化；无有效角色时回退解析
            RecomputeRolesFromState();

            if (sel < 0)
            {
                _src = null; _baseRoot = null; _patch = TYNode.NewMap(); _effective = null;
                BuildGrid(null); HideEditor(); UpdatePackageInfo(); UpdateRolesUi();
                UpdateStatus("themes 目录下没有可用的 YAML 主题文件。点击“刷新”重试，或检查安装目录 seed\\themes\\Bamboo.yaml。", true);
                return;
            }
            LoadPackage(_sources[sel], preferScheme);
        }

        private void RecomputeRolesFromState()
        {
            _appliedRoles = ThemeStudio.NormalizeRoles(ThemeStudio.GetRoles(Form.State), _allSources);
            if (_appliedRoles.IsComplete && ThemeStudio.ValidateRoles(_appliedRoles, _allSources) != null) _appliedRoles = new ThemeRoles();
            _roles = _appliedRoles.Clone();
            if (!_roles.IsComplete) _roles = ThemeStudio.ResolveRoles(Form.State, _allSources);
            _appliedAuto = ThemeStudio.GetCandidateAuto(Form.State);
        }

        private void LoadPackage(ThemeSource src, string wantScheme)
        {
            bool prev = _loading; _loading = true;
            try
            {
                _src = src;
                _dirty = false;
                _editing = false; _editSchemeId = ""; _editSchemeName = "";
                _editorCard.Visible = false;
                _baseRoot = src.Base != null ? src.Base.Clone() : null;
                _patch = src.CustomPatch != null ? src.CustomPatch.Clone() : TYNode.NewMap();
                if (!_patch.IsMap) _patch = TYNode.NewMap();
                _loadedBaseHash = src.BaseHash ?? "";
                _loadedCustomHash = src.CustomHash ?? "";
                _pvDark = false; _pvVertical = false;
                RebuildEffective();
                BuildGrid(wantScheme);
            }
            finally { _loading = prev; }
            UpdatePackageInfo(); UpdateRolesUi();
            if (!src.Ok)
            {
                string err = src.Errors.Count > 0 ? src.Errors[0].ToString() : "";
                UpdateStatus("主题源有错误：" + err + "。可修复补丁原文（“编辑补丁原文…”）或还原后刷新。", true);
            }
            else UpdateStatus("", false);
        }

        private void RebuildEffective()
        {
            _effective = _baseRoot != null && _baseRoot.IsMap ? ThemeStudio.DeepMerge(_baseRoot, _patch != null && _patch.IsMap ? _patch : TYNode.NewMap()) : null;
        }

        private void SetComboSilently(string file)
        {
            bool prev = _loading; _loading = true;
            try
            {
                for (int i = 0; i < _sources.Count; i++)
                    if (string.Equals(_sources[i].RelativePath, file, StringComparison.OrdinalIgnoreCase)) { _pkgCombo.SelectedIndex = i; break; }
            }
            finally { _loading = prev; }
        }

        // ============================================================ 卡片网格

        private TYNode Presets() { return _effective != null && _effective.IsMap ? _effective.Get("preset_color_schemes") : null; }

        private void BuildGrid(string wantScheme)
        {
            List<SchemeCard> cards = new List<SchemeCard>();
            TYNode presets = Presets();
            string file = _src != null ? _src.RelativePath : "";
            if (presets != null && presets.IsMap)
            {
                foreach (KeyValuePair<string, TYNode> kv in presets.Items)
                {
                    string id = kv.Key;
                    TYNode sc = kv.Value;
                    if (sc == null || !sc.IsMap) continue;
                    string name = ScalarOf(sc.Get("name"), id);
                    string author = ScalarOf(sc.Get("author"), "");
                    ThemeScheme meta = new ThemeScheme { Id = id, Node = sc, Name = name, Author = author };
                    string role = meta.Role;
                    SchemeCard card = new SchemeCard(P, id, name, author, role,
                        delegate(string sid) { SelectScheme(sid); },
                        delegate(string sid, bool autoMode) { OnEnableScheme(sid, autoMode); },
                        delegate { StartEdit(id); },
                        delegate { OnDuplicateScheme(id); },
                        delegate { OnDeleteScheme(id); });
                    cards.Add(card);
                }
            }
            _cards.Clear(); _cards.AddRange(cards);
            if (wantScheme != null && FindCard(wantScheme) != null) _selectedSchemeId = wantScheme;
            else if (FindCard(_selectedSchemeId) == null) _selectedSchemeId = _cards.Count > 0 ? _cards[0].SchemeId : "";
            _grid.SetCards(cards);
            RefreshAllCardViews();
            ApplySelectionStyles();
            UpdateCardStates();
        }

        private SchemeCard FindCard(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (SchemeCard c in _cards) if (string.Equals(c.SchemeId, id, StringComparison.Ordinal)) return c;
            return null;
        }

        private void SelectScheme(string id)
        {
            _selectedSchemeId = id ?? "";
            ApplySelectionStyles();
        }

        private void ApplySelectionStyles()
        {
            foreach (SchemeCard c in _cards) c.SetSelected(string.Equals(c.SchemeId, _selectedSchemeId, StringComparison.Ordinal));
        }

        private void RefreshAllCardViews()
        {
            if (_effective == null || _src == null) return;
            foreach (SchemeCard c in _cards)
            {
                TYNode sc = _effective.GetPath("preset_color_schemes/" + c.SchemeId);
                if (sc == null || !sc.IsMap) continue;
                ThemeScheme meta = new ThemeScheme { Id = c.SchemeId, Node = sc };
                ThemeView view = ThemeView.FromRoot(_effective, c.SchemeId, _src.RelativePath, false);
                c.Preview.SetView(view, meta.Role == "dark", false);
            }
        }

        private void RefreshCardView(string id)
        {
            SchemeCard c = FindCard(id);
            if (c == null || _effective == null || _src == null) return;
            TYNode sc = _effective.GetPath("preset_color_schemes/" + id);
            if (sc == null || !sc.IsMap) return;
            ThemeScheme meta = new ThemeScheme { Id = id, Node = sc };
            c.Preview.SetView(ThemeView.FromRoot(_effective, id, _src.RelativePath, false), meta.Role == "dark", false);
        }

        // ============================================================ 包信息 / 角色 UI

        private static string ScalarOf(TYNode n, string fallback)
        {
            if (n == null || !n.IsScalar) return fallback;
            string v = n.Value;
            return string.IsNullOrEmpty(v) ? fallback : v;
        }

        private string SchemeNameIn(TYNode root, string id)
        {
            TYNode sc = root != null && root.IsMap ? root.GetPath("preset_color_schemes/" + id) : null;
            return ScalarOf(sc != null ? sc.Get("name") : null, id);
        }

        private string RoleDisplay(ThemeRole r)
        {
            if (r == null || r.IsEmpty) return "（未选择）";
            string name = "";
            if (_src != null && string.Equals(_src.RelativePath, r.File, StringComparison.OrdinalIgnoreCase)) name = SchemeNameIn(_effective, r.Scheme);
            if (string.IsNullOrEmpty(name) || name == r.Scheme)
            {
                ThemeSource s = ThemeStudio.FindSourceByFile(_allSources, r.File);
                if (s != null && s.Effective != null) name = SchemeNameIn(s.Effective, r.Scheme);
            }
            if (string.IsNullOrEmpty(name) || name == r.Scheme) name = r.Scheme;
            return name + "  [" + r.Scheme + " · " + r.File + "]";
        }

        private static bool SameRole(ThemeRole a, ThemeRole b)
        {
            bool ae = a == null || a.IsEmpty, be = b == null || b.IsEmpty;
            if (ae && be) return true;
            if (ae != be) return false;
            return string.Equals(a.File, b.File, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Scheme, b.Scheme, StringComparison.Ordinal);
        }

        private static bool SameRoles(ThemeRoles a, ThemeRoles b)
        {
            return SameRole(a == null ? null : a.Light, b == null ? null : b.Light) && SameRole(a == null ? null : a.Dark, b == null ? null : b.Dark);
        }

        private void UpdateRolesUi()
        {
            if (_roles == null) _roles = new ThemeRoles();
            if (_appliedRoles == null) _appliedRoles = new ThemeRoles();
            _roleLightLabel.Text = "浅色角色：" + RoleDisplay(_appliedRoles.Light);
            _roleDarkLabel.Text = "深色角色：" + RoleDisplay(_appliedRoles.Dark);
            _appliedLabel.Text = _appliedRoles.IsComplete
                ? (_appliedAuto
                    ? "候选窗配色：已启用 · 勾选了“根据系统配色自动切换深浅”，随 Windows 深浅色在浅色/深色配色之间自动切换。"
                    : "候选窗配色：已启用 · 固定使用 " + (SameRole(_appliedRoles.Light, _appliedRoles.Dark) ? "“" + SchemeNameOfRole(_appliedRoles.Light) + "”" : "当前配色") + "（不随 Windows 深浅色切换）。")
                : "尚未启用候选窗配色；点击卡片上的“启用配色”即可写入并生效。";
            UpdateCardStates();
            LayoutRolesCard();
        }

        private string SchemeNameOfRole(ThemeRole r)
        {
            if (r == null || r.IsEmpty) return "";
            string name = "";
            if (_src != null && string.Equals(_src.RelativePath, r.File, StringComparison.OrdinalIgnoreCase)) name = SchemeNameIn(_effective, r.Scheme);
            if (string.IsNullOrEmpty(name) || name == r.Scheme)
            {
                ThemeSource s = ThemeStudio.FindSourceByFile(_allSources, r.File);
                if (s != null && s.Effective != null) name = SchemeNameIn(s.Effective, r.Scheme);
            }
            return string.IsNullOrEmpty(name) || name == r.Scheme ? r.Scheme : name;
        }

        /// <summary>按已部署的浅/深角色刷新每张卡的状态文字、“启用配色”按钮与自动切换复选框（仅成对配色可见）。</summary>
        private void UpdateCardStates()
        {
            string file = _src != null ? _src.RelativePath : "";
            foreach (SchemeCard c in _cards)
            {
                bool paired = PairSchemeId(c.SchemeId) != null;
                c.SetRoleState(_appliedRoles, _appliedAuto, file, paired);
            }
        }

        private void UpdatePackageInfo()
        {
            if (_src == null) { _pkgInfo.Text = "themes 目录下没有可用的 YAML 主题文件。"; LayoutPackageCard(); return; }
            string stem = Path.GetFileNameWithoutExtension(_src.FileName);
            bool customExists = _src.CustomPath != null && File.Exists(_src.CustomPath);
            bool built = _src.BuildPath != null && File.Exists(_src.BuildPath);
            TYNode presets = Presets();
            int count = presets != null && presets.IsMap ? presets.Items.Count : 0;
            _pkgInfo.Text = "基础：themes\\" + _src.FileName + (_src.IsDefault ? "（默认包）" : "") + "   ·   补丁：" + (customExists ? "themes\\" + _src.CustomRelativePath : "尚未创建（保存时生成）") + (BuiltIsNewer() ? "" : "")
                + "\r\n产物：themes\\build\\" + stem + ".yaml（" + (built ? "已编译" : "待编译") + "）   ·   " + count + " 套配色   ·   " + (_src.Ok ? "源有效" : "源有错误")
                + (_dirty ? "   ·   ● 草稿有未保存修改" : "");
            LayoutPackageCard();
        }

        private bool BuiltIsNewer() { return _src != null && _src.BuildPath != null && File.Exists(_src.BuildPath); }

        private void UpdateStatus(string text, bool error)
        {
            if (_status == null) return;
            _status.Text = text ?? "";
            _status.ForeColor = error ? ThemeUi.ErrorColor(P) : P.Muted;
            LayoutPackageCard();
        }

        // ============================================================ 事件：主题包切换 / 新建 / 删除 / 刷新 / 原文 / 混搭

        private void OnPackageChanged()
        {
            int idx = _pkgCombo.SelectedIndex;
            if (idx < 0 || idx >= _sources.Count) return;
            if (_src != null && string.Equals(_sources[idx].RelativePath, _src.RelativePath, StringComparison.OrdinalIgnoreCase)) return;
            if ((_dirty || _editing) && !ThemeUi.Confirm(Form, "未保存的修改", "当前主题包有未保存的草稿修改，切换主题包会丢弃这些修改（已部署的候选窗配色保持不变）。继续？"))
            {
                SetComboSilently(_src != null ? _src.RelativePath : null);
                return;
            }
            _selectedSchemeId = "";
            LoadPackage(_sources[idx], null);
        }

        private void OnRefresh(object sender, EventArgs e)
        {
            if (_busy) return;
            if (_dirty && !ThemeUi.Confirm(Form, "未保存的修改", "刷新会从磁盘重新载入，丢弃当前主题包的草稿修改（已部署的候选窗配色保持不变）。继续？")) return;
            string file = _src != null ? _src.RelativePath : null;
            ReloadAll(file, null);
        }

        private void OnOpenDir(object sender, EventArgs e)
        {
            try { RimeBridge.OpenFolder(DataStore.ThemesDir); } catch (Exception ex) { UpdateStatus("打开目录失败：" + ex.Message, true); }
        }

        private void OnNewPackage(object sender, EventArgs e)
        {
            if (_busy) return;
            string name = ThemeUi.Prompt(Form, P, "新建主题包", "输入主题包显示名（会据此生成 themes 根目录下的文件名）。将创建一个新的平铺主题文件，不会覆盖已有文件。", "我的主题");
            if (name == null) return;
            if (name.Trim().Length == 0) { Form.ShowError("新建主题包", "名称不能为空。"); return; }
            string id = ThemeStudio.SanitizeThemeId(name);
            string path = Path.Combine(DataStore.ThemesDir, id + ".yaml");
            if (string.Equals(id, "Bamboo", StringComparison.OrdinalIgnoreCase)) { Form.ShowError("新建主题包", "Bamboo 是默认主题包名，请换一个名称。"); return; }
            if (File.Exists(path)) { Form.ShowError("新建主题包", "已存在同名主题包文件：" + id + ".yaml，请换一个名称。"); return; }
            ThemeScheme template = null;
            if (_effective != null && !string.IsNullOrEmpty(_selectedSchemeId))
            {
                TYNode sc = _effective.GetPath("preset_color_schemes/" + _selectedSchemeId);
                if (sc != null && sc.IsMap) template = new ThemeScheme { Id = _selectedSchemeId, Node = sc };
            }
            try
            {
                string yaml = ThemeStudio.NewThemeYaml(id, name.Trim(), template);
                ThemeCompileReport report = null;
                RunBusySafe(delegate
                {
                    ThemeStudio.WriteAtomic(path, yaml);
                    report = ThemeStudio.CompileAll();
                });
                ReloadAll(id + ".yaml", id);
                UpdateStatus("已创建主题包 themes\\" + id + ".yaml（单套配色 " + id + "，role 通用；可再新建/复制配色）。" + (report != null && !report.Ok ? " 编译问题：" + report.FirstError : " 已编译到 themes\\build\\" + id + ".yaml。"), report != null && !report.Ok);
            }
            catch (Exception ex) { Form.ShowError("新建主题包失败", ex.Message); }
        }

        private void OnDeletePackage(object sender, EventArgs e)
        {
            if (_busy || _src == null) return;
            if (_src.IsDefault) { Form.ShowInfo("删除主题包", "默认主题包 themes\\Bamboo.yaml 不能删除（可删除其中不想用的配色方案）。"); return; }
            if (!ThemeUi.Confirm(Form, "删除主题包", "确定删除主题包 " + _src.FileName + " 吗？\r\n\r\n基础文件" + (_src.CustomPath != null && File.Exists(_src.CustomPath) ? "、companion 补丁" : "") + "与编译产物会被移动到 backups\\themes\\deleted-*（可手动恢复）。引用它的浅/深角色会被清空。")) return;
            string file = _src.RelativePath; string stem = Path.GetFileNameWithoutExtension(_src.FileName);
            try
            {
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
                string dir = Path.Combine(DataStore.BackupsDir, "themes", "deleted-" + stamp + "-" + stem);
                Directory.CreateDirectory(dir);
                RunBusySafe(delegate
                {
                    if (File.Exists(_src.FullPath)) { File.Copy(_src.FullPath, Path.Combine(dir, _src.FileName), true); File.Delete(_src.FullPath); }
                    if (_src.CustomPath != null && File.Exists(_src.CustomPath)) { File.Copy(_src.CustomPath, Path.Combine(dir, _src.CustomRelativePath), true); File.Delete(_src.CustomPath); }
                    if (_src.BuildPath != null && File.Exists(_src.BuildPath)) { File.Copy(_src.BuildPath, Path.Combine(dir, stem + ".yaml"), true); File.Delete(_src.BuildPath); }
                });
                try { DataRetention.PruneBackups(DataStore.BackupsDir); } catch { }
                Dictionary<string, object> state = DataStore.LoadState();
                ThemeRoles applied = ThemeStudio.GetRoles(state);
                bool changed = false;
                if (applied.Light != null && string.Equals(applied.Light.File, file, StringComparison.OrdinalIgnoreCase)) { applied.Light = new ThemeRole(); changed = true; }
                if (applied.Dark != null && string.Equals(applied.Dark.File, file, StringComparison.OrdinalIgnoreCase)) { applied.Dark = new ThemeRole(); changed = true; }
                if (changed) { ThemeStudio.SetRoles(state, applied); DataStore.SaveState(state); Form.State = state; }
                ReloadAll(null, null);
                UpdateStatus("已删除主题包 " + file + "（备份：" + dir + "）。" + (changed ? "失效的浅/深角色已清空，请重新选择并应用配色。" : ""), false);
            }
            catch (Exception ex) { Form.ShowError("删除主题包失败", ex.Message); }
        }

        private void OnEditRaw(object sender, EventArgs e)
        {
            if (_busy || _src == null) return;
            if (_dirty && !ThemeUi.Confirm(Form, "未保存的修改", "编辑补丁原文会从磁盘载入当前补丁文本；未保存的草稿修改会被丢弃。继续？")) return;
            ThemeSource src = _src;
            string initial;
            try { initial = src.CustomPath != null && File.Exists(src.CustomPath) ? File.ReadAllText(src.CustomPath, Encoding.UTF8) : "patch:\n  # 这里写标准 Rime patch（只写相对基础文件的差异）。\n"; }
            catch (Exception ex) { Form.ShowError("读取补丁失败", ex.Message); return; }
            string caption = "直接编辑 themes\\" + src.CustomRelativePath + " 的完整文本（顶层 patch: 映射；customization 等其它顶层键与原注释会原样保留）。保存前会解析并与基础文件 themes\\" + src.RelativePath + " 合并校验；只会写 companion 补丁，不改写基础文件。";
            string result = ThemeUi.EditText(Form, P, "编辑补丁原文 · " + src.CustomRelativePath, caption, initial, delegate(string text)
            {
                return ThemeStudio.ValidateCustomText(src, text);
            });
            if (result == null) return;
            string error = null; bool ok = false; ThemeCompileReport report = null;
            RunBusySafe(delegate
            {
                ok = ThemeStudio.SaveCustomText(src, result, src.BaseHash ?? "", src.CustomHash ?? "", out error);
                if (ok) report = ThemeStudio.CompileAll();
            });
            if (!ok) { Form.ShowError("补丁保存失败（未写入任何内容）", error); return; }
            ReloadAll(src.RelativePath, _selectedSchemeId);
            UpdateStatus("补丁原文已保存 themes\\" + src.CustomRelativePath + " 并编译（未部署）。" + (report != null && !report.Ok ? " 编译问题：" + report.FirstError : ""), report != null && !report.Ok);
        }

        private void OnMixCopy(object sender, EventArgs e)
        {
            if (_busy) return;
            if (_dirty && !ThemeUi.Confirm(Form, "未保存的修改", "复制配色会写入默认主题包 Bamboo 的补丁；当前主题包未保存的草稿修改会被丢弃。继续？")) return;
            List<ThemeSource> list = ThemeStudio.LoadAll();
            if (list.Count == 0) { Form.ShowInfo("复制配色", "没有可用的主题源。"); return; }
            ThemeSource bamboo = ThemeStudio.FindDefaultSource(list);
            if (bamboo == null) { Form.ShowError("复制配色", "找不到默认主题包 themes\\Bamboo.yaml。"); return; }
            if (!bamboo.Ok) { Form.ShowError("复制配色", "默认主题包当前有错误，无法写入：" + (bamboo.Errors.Count > 0 ? bamboo.Errors[0].ToString() : bamboo.RelativePath)); return; }
            List<string> labels = new List<string>();
            List<ThemeSource> owners = new List<ThemeSource>();
            List<ThemeScheme> picks = new List<ThemeScheme>();
            foreach (ThemeSource s in list)
            {
                if (s.IsDefault || !s.Ok || s.Effective == null) continue;
                TYNode presets = s.Effective.Get("preset_color_schemes");
                if (presets == null || !presets.IsMap) continue;
                foreach (KeyValuePair<string, TYNode> kv in presets.Items)
                {
                    if (kv.Value == null || !kv.Value.IsMap) continue;
                    ThemeScheme sc = new ThemeScheme { Id = kv.Key, Node = kv.Value, Name = ScalarOf(kv.Value.Get("name"), kv.Key), Author = ScalarOf(kv.Value.Get("author"), "") };
                    labels.Add(s.Title + " · " + sc.DisplayName + "（" + sc.RoleLabel + "）   [" + s.FileName + " › " + sc.Id + "]");
                    owners.Add(s); picks.Add(sc);
                }
            }
            if (labels.Count == 0) { Form.ShowInfo("复制配色", "除默认主题包 Bamboo 外没有其它带配色方案的主题包。\r\n可通过“新建主题包…”创建自定义主题，或把额外的 <名称>.yaml / <名称>.custom.yaml 放到 themes 根目录后刷新。"); return; }
            int pick = ThemeUi.Pick(Form, P, "混搭：从其它主题包复制配色", "选择一套配色复制到默认主题包 Bamboo（写入 themes\\Bamboo.custom.yaml 的标准 patch，保留基础文件与其它补丁内容）。若 ID 冲突会自动加后缀。", labels);
            if (pick < 0 || pick >= picks.Count) return;
            ThemeScheme source = picks[pick];
            TYNode sourceNode = source.Node.Clone();
            TYNode basePresets = bamboo.Effective.Get("preset_color_schemes");
            string targetId = source.Id; int n = 2;
            while (basePresets != null && basePresets.IsMap && basePresets.Get(targetId) != null) { targetId = source.Id + "-copy" + (n == 2 ? "" : n.ToString(CultureInfo.InvariantCulture)); n++; }
            if (!sourceNode.Has("color_format")) sourceNode.Set("color_format", TYNode.Scalar("argb"));
            string targetName = targetId == source.Id ? source.DisplayName : source.DisplayName + "（混搭）";
            sourceNode.Set("name", TYNode.Str(targetName));
            TYNode patch = bamboo.CustomPatch != null ? bamboo.CustomPatch.Clone() : TYNode.NewMap();
            patch.EnsureMap("preset_color_schemes").Set(targetId, sourceNode);
            string error = null; bool ok = false; ThemeCompileReport report = null;
            RunBusySafe(delegate
            {
                ok = ThemeStudio.SaveCustom(bamboo, patch, bamboo.BaseHash ?? "", bamboo.CustomHash ?? "", out error);
                if (ok) report = ThemeStudio.CompileAll();
            });
            if (!ok) { Form.ShowError("复制配色失败（未写入任何内容）", error); return; }
            ReloadAll("Bamboo.yaml", targetId);
            UpdateStatus("已把 “" + source.DisplayName + "”（" + owners[pick].FileName + "）复制到 themes\\Bamboo.custom.yaml，方案 ID " + targetId + "；已编译到 themes\\build\\Bamboo.yaml（未部署）。" + (report != null && !report.Ok ? " 编译问题：" + report.FirstError : ""), report != null && !report.Ok);
        }

        // ============================================================ 启用配色（“启用配色”点击即应用；成对配色可勾选随系统深浅色自动切换）

        private string RoleOf(string id)
        {
            TYNode sc = _effective != null && _effective.IsMap ? _effective.GetPath("preset_color_schemes/" + id) : null;
            if (sc == null || !sc.IsMap) return "";
            return new ThemeScheme { Id = id, Name = SchemeNameIn(_effective, id), Node = sc }.Role ?? "";
        }

        /// <summary>ID 去掉尾部 -light/-dark（也接受 _light/_dark）后作为配对基名；非浅/深命名返回 null。</summary>
        private static string PairBaseId(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (string suffix in new[] { "-light", "-dark", "_light", "_dark" })
            {
                if (id.Length > suffix.Length && id.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    return id.Substring(0, id.Length - suffix.Length);
            }
            return null;
        }

        /// <summary>
        /// 同一主题包内与 id 配对的另一张卡：自身须为浅色或深色卡，ID 基名相同且另一张卡角色相反。
        /// 找不到配对（含通用配色）返回 null。
        /// </summary>
        private string PairSchemeId(string id)
        {
            string role = RoleOf(id);
            if (role != "light" && role != "dark") return null;
            string baseId = PairBaseId(id);
            if (baseId == null) return null;
            string want = role == "light" ? "dark" : "light";
            foreach (SchemeCard c in _cards)
            {
                if (string.Equals(c.SchemeId, id, StringComparison.Ordinal)) continue;
                string b = PairBaseId(c.SchemeId);
                if (b == null || !string.Equals(b, baseId, StringComparison.OrdinalIgnoreCase)) continue;
                if (RoleOf(c.SchemeId) == want) return c.SchemeId;
            }
            return null;
        }

        /// <summary>当前已部署的候选窗配色是否正是“本主题包内该浅/深配对的自动跟随”状态。</summary>
        private bool IsAutoPairActive(string id)
        {
            if (!_appliedAuto || _src == null) return false;
            string partner = PairSchemeId(id);
            if (partner == null) return false;
            bool selfLight = RoleOf(id) == "light";
            string lightId = selfLight ? id : partner;
            string darkId = selfLight ? partner : id;
            string file = _src.RelativePath;
            return SameRole(_appliedRoles.Light, new ThemeRole { File = file, Scheme = lightId })
                && SameRole(_appliedRoles.Dark, new ThemeRole { File = file, Scheme = darkId });
        }

        /// <summary>
        /// “启用配色”：立即写入 weasel.custom.yaml 并部署生效。
        /// 勾选了“根据系统配色自动切换深浅”（且存在同主题包内的浅/深配对）→ 浅色用浅色配色、深色用深色配色，随系统深浅色切换；
        /// 未勾选（或没有配对）→ 固定使用这张卡的配色（浅/深角色都指向它，不随系统深浅色切换）。
        /// </summary>
        private void OnEnableScheme(string id, bool autoMode)
        {
            if (_busy || _src == null) return;
            string partner = PairSchemeId(id);
            if (autoMode && partner != null)
            {
                bool selfLight = RoleOf(id) == "light";
                string lightId = selfLight ? id : partner;
                string darkId = selfLight ? partner : id;
                ApplyCandidateRoles(lightId, darkId, true, "已启用配色：浅色 “" + SchemeNameIn(_effective, lightId) + "” / 深色 “" + SchemeNameIn(_effective, darkId) + "”（根据系统配色自动切换深浅）。");
            }
            else
            {
                ApplyCandidateRoles(id, id, false, "已启用配色：“" + SchemeNameIn(_effective, id) + "”（固定使用此配色，不随系统深浅色切换）。");
            }
        }

        /// <summary>把选定的浅/深角色与 auto 标志交给 ThemeStudio 应用；成功才写状态，失败回滚并刷新卡片状态。</summary>
        private void ApplyCandidateRoles(string lightId, string darkId, bool auto, string okText)
        {
            if (_busy || _src == null) return;
            if (_dirty && !SaveDraftNow(false))
            {
                UpdateRolesUi();
                return;
            }
            if (_src == null) return;
            string file = _src.RelativePath;
            ThemeRole light = new ThemeRole { File = file, Scheme = lightId };
            ThemeRole dark = new ThemeRole { File = file, Scheme = darkId };
            string oldActive = DataStore.GetActiveTheme(Form.State);
            ToolResult result = null;
            RunBusySafe(delegate { result = ThemeStudio.ApplyRoles(Form.State, light, dark, auto); });
            if (result == null || !result.Ok)
            {
                string msg = result == null ? "未知错误" : (result.Error ?? result.ToMessage());
                UpdateStatus("应用配色失败：" + msg, true);
                UpdateRolesUi();
                Form.ShowError("应用配色失败", msg + "\r\n\r\nweasel.custom.yaml 已按安全逻辑回滚/保持原样。");
                return;
            }
            RecomputeRolesFromState();
            UpdateRolesUi();
            UpdatePackageInfo();
            UpdateStatus(okText + " " + result.Output, false);
            // 设置中心调色板跟随 active_theme：只有来源变化时才整页重绘（否则保留滚动位置与状态文字）。
            if (!string.Equals(oldActive, DataStore.GetActiveTheme(Form.State), StringComparison.OrdinalIgnoreCase))
            {
                try { Form.RequestReload(); } catch { }
            }
        }

        private void OnRevertDraft(object sender, EventArgs e)
        {
            if (_busy) return;
            if ((_dirty || _editing) && !ThemeUi.Confirm(Form, "还原草稿", "确定放弃当前主题包的未保存草稿修改吗？（已部署的候选窗配色不受影响）")) return;
            string file = _src != null ? _src.RelativePath : null;
            ReloadAll(file, _selectedSchemeId);
            UpdateStatus("已还原草稿：未保存的主题修改已丢弃（已部署的候选窗配色不受影响）。", false);
        }

        private void OnSaveOnly(object sender, EventArgs e)
        {
            if (_busy) return;
            if (_editing && HasInvalidColorRows()) { UpdateStatus("无法保存：配色输入里有非法颜色值（必须 0xRRGGBB 或 0xAARRGGBB）。", true); return; }
            if (_src != null && _dirty) { SaveDraftNow(true); return; }
            ThemeCompileReport report = null;
            RunBusySafe(delegate { report = ThemeStudio.CompileAll(); });
            UpdateStatus(report != null && report.Ok
                ? "已编译 " + report.Built.Count + " 个主题文件到 themes\\build（未部署；当前没有未保存的草稿修改）。"
                : "编译完成但有 " + (report != null ? report.Issues.Count : 0) + " 个问题：" + (report != null ? report.FirstError : ""), report == null || !report.Ok);
            if (report != null && !report.Ok) Form.ShowError("编译完成但存在问题", report.FirstError);
            UpdatePackageInfo(); UpdateRolesUi();
        }

        private void OnSaveAndDeploy(object sender, EventArgs e)
        {
            if (_busy) return;
            if (_src == null) { Form.ShowError("保存并部署", "没有可用的主题包。"); return; }
            if (_editing && HasInvalidColorRows()) { UpdateStatus("无法保存并部署：配色输入里有非法颜色值（必须 0xRRGGBB 或 0xAARRGGBB）。", true); return; }
            if (_dirty)
            {
                if (!SaveDraftNow(false)) { Form.ShowError("保存并部署", "主题补丁保存失败，未进行部署。请查看状态栏信息。"); return; }
            }
            if (_appliedRoles == null || !_appliedRoles.IsComplete)
            {
                Form.ShowError("保存并部署", "尚未启用候选窗配色。请在配色卡片上点击“启用配色”选择配色。");
                return;
            }
            ThemeRoles roles = _appliedRoles.Clone();
            ToolResult result = new ToolResult();
            RunBusySafe(delegate
            {
                // 保留当前已启用的模式：勾选了自动切换的按浅/深角色应用；固定使用的保持固定，不被“保存并部署”改写。
                result = ThemeStudio.ApplyRoles(Form.State, roles.Light, roles.Dark, _appliedAuto);
            });
            if (!result.Ok)
            {
                UpdateStatus("保存并部署失败：" + (result.Error ?? result.ToMessage()), true);
                Form.ShowError("保存并部署失败", (result.Error ?? result.ToMessage()) + "\r\n\r\nweasel.custom.yaml 已按安全逻辑回滚/保持原样；主题补丁与 themes\\build 已保存但尚未生效。");
                return;
            }
            try { Form.ShowInfo("保存并部署完成", result.Output); } catch { }
            Form.RequestReload();
        }

        // ============================================================ 保存补丁（写 companion + 编译，不部署）

        private bool SaveDraftNow(bool interactive)
        {
            if (_busy || _src == null) return false;
            if (HasInvalidColorRows())
            {
                string msg = "配色输入里有非法颜色值（必须 0xRRGGBB 或 0xAARRGGBB），请先修正。";
                UpdateStatus("无法保存：" + msg, true);
                if (interactive) Form.ShowError("无法保存", msg);
                return false;
            }
            ThemeSource src = _src;
            string customRel = src.CustomRelativePath;
            string error = null; bool ok = false; ThemeCompileReport report = null;
            RunBusySafe(delegate
            {
                ok = ThemeStudio.SaveCustom(src, _patch, _loadedBaseHash, _loadedCustomHash, out error);
                if (ok) report = ThemeStudio.CompileAll();
            });
            if (!ok)
            {
                UpdateStatus("保存失败（未写入任何内容）：" + error, true);
                if (interactive) Form.ShowError("保存失败", error + "\r\n\r\n如果主题文件被外部修改，请点击“刷新”重新载入后再保存。");
                return false;
            }
            ThemeSource refreshed = ThemeStudio.FindSourceByFile(ThemeStudio.LoadAll(), src.RelativePath);
            if (refreshed != null)
            {
                _src = refreshed;
                _baseRoot = refreshed.Base != null ? refreshed.Base.Clone() : null;
                _patch = refreshed.CustomPatch != null ? refreshed.CustomPatch.Clone() : TYNode.NewMap();
                if (!_patch.IsMap) _patch = TYNode.NewMap();
                _loadedBaseHash = refreshed.BaseHash ?? "";
                _loadedCustomHash = refreshed.CustomHash ?? "";
            }
            RebuildEffective();
            _dirty = false;
            RefreshAllCardViews();
            if (_editing)
            {
                FillEditorColors();
                UpdateEditorPreview();
            }
            UpdatePackageInfo(); UpdateRolesUi();
            if (report != null && !report.Ok)
            {
                UpdateStatus("补丁已保存到 themes\\" + customRel + "，但编译出现问题：" + report.FirstError + "（themes\\build 中对应产物可能仍是旧内容）", true);
                if (interactive) Form.ShowError("编译出现问题", report.FirstError + "\r\n\r\n补丁已写入磁盘；修正后点击“刷新”再保存。");
            }
            else UpdateStatus("已保存 themes\\" + customRel + " 并编译 " + (report != null ? report.Built.Count : 0) + " 个主题到 themes\\build（未部署）。在配色卡片上点击“启用配色”即可写入 Weasel 并部署生效。", false);
            return true;
        }

        private void ClearRoleReferences(string file, string schemeId)
        {
            try
            {
                Dictionary<string, object> state = DataStore.LoadState();
                ThemeRoles applied = ThemeStudio.GetRoles(state);
                bool changed = false;
                if (applied.Light != null && string.Equals(applied.Light.File, file, StringComparison.OrdinalIgnoreCase) && string.Equals(applied.Light.Scheme, schemeId, StringComparison.Ordinal)) { applied.Light = new ThemeRole(); changed = true; }
                if (applied.Dark != null && string.Equals(applied.Dark.File, file, StringComparison.OrdinalIgnoreCase) && string.Equals(applied.Dark.Scheme, schemeId, StringComparison.Ordinal)) { applied.Dark = new ThemeRole(); changed = true; }
                if (changed) { ThemeStudio.SetRoles(state, applied); DataStore.SaveState(state); Form.State = state; }
                _appliedRoles = applied.IsComplete ? applied : new ThemeRoles();
                if (_roles.Light != null && string.Equals(_roles.Light.File, file, StringComparison.OrdinalIgnoreCase) && string.Equals(_roles.Light.Scheme, schemeId, StringComparison.Ordinal)) _roles.Light = new ThemeRole();
                if (_roles.Dark != null && string.Equals(_roles.Dark.File, file, StringComparison.OrdinalIgnoreCase) && string.Equals(_roles.Dark.Scheme, schemeId, StringComparison.Ordinal)) _roles.Dark = new ThemeRole();
            }
            catch { }
        }

        // ============================================================ 配色：新建 / 复制 / 删除

        private string UniqueSchemeId(string baseId)
        {
            string safe = ThemeStudio.SanitizeThemeId(baseId);
            TYNode presets = Presets();
            string cand = safe; int n = 2;
            while (presets != null && presets.IsMap && presets.Get(cand) != null) { cand = safe + "-" + n.ToString(CultureInfo.InvariantCulture); n++; }
            return cand;
        }

        private void OnNewScheme(object sender, EventArgs e)
        {
            if (_busy || _src == null) return;
            string id = UniqueSchemeId("custom-1");
            // 让默认名称递增：custom-1 / custom-2 ...
            int number = 1;
            TYNode presets = Presets();
            while (presets != null && presets.IsMap && presets.Get("custom-" + number.ToString(CultureInfo.InvariantCulture)) != null) number++;
            id = "custom-" + number.ToString(CultureInfo.InvariantCulture);
            TYNode template = null;
            if (_effective != null)
            {
                TYNode ts = !string.IsNullOrEmpty(_selectedSchemeId) ? _effective.GetPath("preset_color_schemes/" + _selectedSchemeId) : null;
                if (ts == null || !ts.IsMap) { presets = Presets(); if (presets != null && presets.IsMap && presets.Items.Count > 0) ts = presets.Items[0].Value; }
                if (ts != null && ts.IsMap) template = ts.Clone();
            }
            if (template == null) template = TYNode.NewMap();
            template.Remove("name"); template.Remove("author");
            if (!template.Has("color_format")) template.Set("color_format", TYNode.Scalar("argb"));
            template.Set("name", TYNode.Str("新配色 " + number.ToString(CultureInfo.InvariantCulture)));
            template.Set("author", TYNode.Str("我"));
            _patch.EnsureMap("preset_color_schemes").Set(id, template);
            _dirty = true;
            RebuildEffective();
            _selectedSchemeId = id;
            BuildGrid(id);
            UpdatePackageInfo();
            UpdateStatus("已新建配色草稿 “" + id + "”（尚未写入磁盘）。请编辑并点击“保存到补丁并编译”。", false);
            StartEdit(id);
        }

        private void OnDuplicateScheme(string id)
        {
            if (_busy || _src == null) return;
            TYNode source = _effective != null ? _effective.GetPath("preset_color_schemes/" + id) : null;
            if (source == null || !source.IsMap) return;
            string name = ScalarOf(source.Get("name"), id) + " 副本";
            string newId = UniqueSchemeId(id + "-copy");
            TYNode copy = source.Clone();
            if (!copy.Has("color_format")) copy.Set("color_format", TYNode.Scalar("argb"));
            copy.Set("name", TYNode.Str(name));
            copy.Set("author", TYNode.Str("我"));
            _patch.EnsureMap("preset_color_schemes").Set(newId, copy);
            _dirty = true;
            RebuildEffective();
            _selectedSchemeId = newId;
            BuildGrid(newId);
            UpdatePackageInfo();
            UpdateStatus("已复制为草稿 “" + newId + "”（“" + name + "”，尚未写入磁盘）。可继续编辑后保存到补丁并编译。", false);
            StartEdit(newId);
        }

        private void OnDeleteScheme(string id)
        {
            if (_busy || _src == null) return;
            TYNode basePresets = _baseRoot != null ? _baseRoot.Get("preset_color_schemes") : null;
            bool inBase = basePresets != null && basePresets.IsMap && basePresets.Get(id) != null;
            TYNode patchPresets = _patch.Get("preset_color_schemes");
            bool inPatch = patchPresets != null && patchPresets.IsMap && patchPresets.Get(id) != null;
            string name = SchemeNameIn(_effective, id);
            if (!inBase)
            {
                if (!inPatch) return;
                if (!ThemeUi.Confirm(Form, "删除配色", "确定删除配色 “" + name + "”（" + id + "）吗？\r\n它只存在于补丁中；将立即从补丁移除并重新编译，基础文件不会被修改。")) return;
                _patch.RemovePath("preset_color_schemes/" + id);
                TYNode pp = _patch.Get("preset_color_schemes");
                if (pp != null && pp.IsMap && pp.Items.Count == 0) _patch.Remove("preset_color_schemes");
                _dirty = true;
                if (_editing && _editSchemeId == id) HideEditor();
                if (!SaveDraftNow(true)) return;
                string file = _src.RelativePath;
                if ((_roles.Light != null && _roles.Light.File == file && _roles.Light.Scheme == id) || (_roles.Dark != null && _roles.Dark.File == file && _roles.Dark.Scheme == id) || (_appliedRoles.Light != null && _appliedRoles.Light.File == file && _appliedRoles.Light.Scheme == id) || (_appliedRoles.Dark != null && _appliedRoles.Dark.File == file && _appliedRoles.Dark.Scheme == id))
                    ClearRoleReferences(file, id);
                ReloadAll(file, null);
                UpdateStatus("已从补丁删除配色 " + id + " 并重新编译（未部署）。", false);
                return;
            }
            if (!ThemeUi.Confirm(Form, "从基础文件删除配色", "配色 “" + name + "”（" + id + "）定义在基础文件 themes\\" + _src.FileName + " 中；companion 补丁不能删除基础键。\r\n确定从基础文件删除它吗？删除前基础文件与补丁会备份到 backups\\themes，然后重写基础文件并重新编译（不会自动部署）。"))
                return;
            string err = null; bool ok = false; ThemeCompileReport report = null;
            ThemeSource src = _src; string rel = _src.RelativePath;
            RunBusySafe(delegate
            {
                ok = ThemeStudio.RemoveScheme(src, id, out err);
                if (ok) report = ThemeStudio.CompileAll();
            });
            if (!ok) { Form.ShowError("删除配色失败（未写入任何内容）", err); return; }
            if (_editing && _editSchemeId == id) HideEditor();
            ClearRoleReferences(rel, id);
            ReloadAll(rel, null);
            UpdateStatus("已从基础文件 themes\\" + rel + " 删除配色 " + id + "（已备份）并重新编译；补丁中对该配色的覆盖也已移除。未部署。", report != null && !report.Ok);
        }

        // ============================================================ 配色编辑器（草稿实时预览）

        private bool HasInvalidColorRows()
        {
            if (!_editing) return false;
            foreach (ColorRow r in _colorRows) if (!r.Valid) return true;
            return false;
        }

        private void ShowEditorError(string text)
        {
            if (_editorError == null) return;
            _editorError.Text = text ?? "";
            _editorError.ForeColor = ThemeUi.ErrorColor(P);
        }

        private TYNode EnsureDraftSchemeNode(string id)
        {
            TYNode presets = _patch.EnsureMap("preset_color_schemes");
            TYNode sc = presets.Get(id);
            if (sc == null || !sc.IsMap) { sc = TYNode.NewMap(); presets.Set(id, sc); }
            return sc;
        }

        private void StartEdit(string id)
        {
            if (_src == null || _effective == null) return;
            TYNode sc = _effective.GetPath("preset_color_schemes/" + id);
            if (sc == null || !sc.IsMap) return;
            _editSchemeId = id;
            _editSchemeName = ScalarOf(sc.Get("name"), id);
            _editing = true;
            _editorCard.Visible = true;
            TYNode baseSc = _baseRoot != null ? _baseRoot.GetPath("preset_color_schemes/" + id) : null;
            ThemeScheme meta = new ThemeScheme { Id = id, Node = sc, Name = _editSchemeName };
            _pvDark = meta.Role == "dark";
            _pvVertical = LayoutIsVertical(ScalarOf(_effective.GetPath("style/layout/type"), "horizontal"));
            bool prev = _loading; _loading = true;
            try
            {
                _edId.Text = id + (baseSc != null ? "  （基础方案）" : "  （补丁新增）");
                _edName.Text = _editSchemeName;
                _edAuthor.Text = ScalarOf(sc.Get("author"), "");
                _edRoleLabel.Text = "角色徽标：" + meta.RoleLabel + "（由方案 ID/名称推断）   ·   字节序 " + meta.ColorFormat;
                _editorTitle.Text = "编辑配色 · " + _editSchemeName;
                _editorError.Text = "";
                _editorHint.MaximumSize = new Size(Math.Max(200, _editorCard.Width - 48), 0);
            }
            finally { _loading = prev; }
            FillEditorColors();
            UpdateEditorPreview();
            FitChildren();
            Stack.PerformLayout();
            try { _editorCard.BringToFront(); } catch { }
        }

        private void HideEditor()
        {
            _editing = false; _editSchemeId = ""; _editSchemeName = "";
            if (_editorCard != null) _editorCard.Visible = false;
            FitChildren();
            Stack.PerformLayout();
        }

        private void UpdateEditorPreview()
        {
            if (_editorPreview == null || !_editing || _effective == null || _src == null) return;
            TYNode sc = _effective.GetPath("preset_color_schemes/" + _editSchemeId);
            if (sc == null || !sc.IsMap) return;
            ThemeView view = ThemeView.FromRoot(_effective, _editSchemeId, _src.RelativePath, false);
            _editorPreview.SetView(view, _pvDark, _pvVertical);
            _editorInfo.Text = "草稿实时预览（未写入磁盘）：themes\\" + _src.RelativePath + " › " + _editSchemeId + "   ·   " + (_pvDark ? "深色" : "浅色") + " / " + (_pvVertical ? "竖排" : "横排")
                + "   ·   颜色字节序 " + new ThemeScheme { Id = _editSchemeId, Node = sc }.ColorFormat
                + (_dirty ? "   ·   ● 草稿未保存" : "   ·   与已保存补丁一致");
        }

        private static bool LayoutIsVertical(string layoutType)
        {
            string t = (layoutType ?? "").ToLowerInvariant();
            return t.StartsWith("vertical", StringComparison.Ordinal);
        }

        private void FillEditorColors()
        {
            if (_colorsHost == null) return;
            _colorsHost.SuspendLayout();
            while (_colorsHost.Controls.Count > 0) { Control c = _colorsHost.Controls[0]; _colorsHost.Controls.RemoveAt(0); c.Dispose(); }
            _colorRows.Clear();
            try
            {
                TYNode sc = _effective != null ? _effective.GetPath("preset_color_schemes/" + _editSchemeId) : null;
                if (sc == null || !sc.IsMap) return;
                TYNode baseSc = _baseRoot != null ? _baseRoot.GetPath("preset_color_schemes/" + _editSchemeId) : null;
                int y = 2;
                foreach (KeyValuePair<string, TYNode> kv in sc.Items)
                {
                    if (kv.Value == null || !kv.Value.IsScalar || !ThemeStudio.IsColorKey(kv.Key)) continue;
                    ColorRow row = new ColorRow();
                    row.Key = kv.Key;
                    row.InBase = baseSc != null && baseSc.IsMap && baseSc.Get(kv.Key) != null;
                    Label l = new Label { Text = kv.Key, Location = new Point(4, y + 2), Size = new Size(206, 20), ForeColor = P.Text, BackColor = P.Surface, Font = new Font("Consolas", 9f), AutoEllipsis = true, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
                    TextBox tb = new TextBox { Text = kv.Value.Value ?? "", Location = new Point(214, y), Size = new Size(112, 24), BackColor = P.SurfaceAlt, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 9f) };
                    Button sw = new Button { Location = new Point(332, y), Size = new Size(28, 24), FlatStyle = FlatStyle.Flat, BackColor = ThemePreview.ParseHex(kv.Value.Value, P.SurfaceAlt), TabStop = false };
                    sw.FlatAppearance.BorderColor = P.Border; sw.FlatAppearance.BorderSize = 1;
                    Button rm = new Button { Text = "×", Location = new Point(364, y), Size = new Size(24, 24), FlatStyle = FlatStyle.Flat, BackColor = P.Surface, ForeColor = P.Muted, Font = new Font("Microsoft YaHei UI", 9f), TabStop = false };
                    rm.FlatAppearance.BorderSize = 0; rm.FlatAppearance.MouseOverBackColor = P.Selection;
                    rm.Enabled = !row.InBase;
                    rm.Visible = !row.InBase;
                    row.Box = tb; row.Swatch = sw; row.Remove = rm;
                    ColorRow captured = row;
                    tb.TextChanged += delegate { if (!_loading) OnEditorColorChanged(captured); };
                    sw.Click += delegate
                    {
                        if (_loading) return;
                        using (ColorDialog cd = new ColorDialog { FullOpen = true, Color = ThemePreview.ParseHex(captured.Box.Text, P.SurfaceAlt) })
                        {
                            if (cd.ShowDialog(Form) != DialogResult.OK) return;
                            captured.Box.Text = FormatColorArgb(cd.Color);
                        }
                    };
                    rm.Click += delegate { if (_loading || captured.InBase) return; OnEditorRemoveColor(captured); };
                    _colorsHost.Controls.Add(l); _colorsHost.Controls.Add(tb); _colorsHost.Controls.Add(sw); _colorsHost.Controls.Add(rm);
                    _colorRows.Add(row);
                    y += 30;
                }
                _colorsHost.AutoScrollMinSize = new Size(400, y + 4);
            }
            finally { _colorsHost.ResumeLayout(); }
        }

        private static string FormatColorArgb(Color c)
        {
            string rgb = c.R.ToString("x2", CultureInfo.InvariantCulture) + c.G.ToString("x2", CultureInfo.InvariantCulture) + c.B.ToString("x2", CultureInfo.InvariantCulture);
            if (c.A == 255) return "0x" + rgb;
            return "0x" + c.A.ToString("x2", CultureInfo.InvariantCulture) + rgb;
        }

        private void OnEditorColorChanged(ColorRow row)
        {
            if (_loading || !_editing || row == null) return;
            string val = (row.Box.Text ?? "").Trim();
            bool valid = ThemeStudio.IsValidColor(val);
            row.Valid = valid;
            Color okBack = P.SurfaceAlt;
            Color errBack = UiKit.Blend(P.SurfaceAlt, Color.FromArgb(255, 80, 70), 0.22);
            row.Box.BackColor = valid ? okBack : errBack;
            row.Swatch.BackColor = valid ? ThemePreview.ParseHex(val, P.SurfaceAlt) : P.SurfaceAlt;
            if (!valid)
            {
                ShowEditorError("颜色 “" + row.Key + "” 的值非法：" + val + "。必须是 0xRRGGBB 或 0xAARRGGBB，修正前无法保存。");
                return;
            }
            ShowEditorError("");
            TYNode sc = EnsureDraftSchemeNode(_editSchemeId);
            sc.Set(row.Key, TYNode.Scalar(val));
            _dirty = true;
            RebuildEffective();
            RefreshAllCardViews();
            UpdateEditorPreview();
            UpdatePackageInfo();
            UpdateStatus("草稿已修改（尚未写入磁盘）：" + row.Key + " = " + val + "。点击“保存到补丁并编译”或“保存并部署”。", false);
        }

        private void OnEditorRemoveColor(ColorRow row)
        {
            if (_loading || !_editing || row == null || row.InBase) return;
            TYNode sc = EnsureDraftSchemeNode(_editSchemeId);
            sc.Remove(row.Key);
            _dirty = true;
            RebuildEffective();
            FillEditorColors();
            RefreshAllCardViews();
            UpdateEditorPreview();
            UpdatePackageInfo();
            UpdateStatus("已从草稿移除配色字段 “" + row.Key + "”（基础方案未定义该键，可以移除）。", false);
        }

        private void OnEditorTextChanged()
        {
            if (_loading || !_editing) return;
            string name = (_edName.Text ?? "").Trim();
            string author = (_edAuthor.Text ?? "").Trim();
            if (name.Length == 0) name = _editSchemeId;
            TYNode sc = EnsureDraftSchemeNode(_editSchemeId);
            sc.Set("name", TYNode.Str(name));
            sc.Set("author", TYNode.Str(author));
            _editSchemeName = name;
            _editorTitle.Text = "编辑配色 · " + name;
            _dirty = true;
            RebuildEffective();
            RefreshAllCardViews();
            UpdateEditorPreview();
            UpdatePackageInfo();
            UpdateStatus("草稿已修改（尚未写入磁盘）：方案名称/作者已变。点击“保存到补丁并编译”或“保存并部署”。", false);
        }

        private void OnEditorAddColor(object sender, EventArgs e)
        {
            if (_loading || !_editing) return;
            string key = (_newColorKey.Text ?? "").Trim();
            string val = (_newColorValue.Text ?? "").Trim();
            if (key.Length == 0 || !ThemeStudio.IsColorKey(key) || !IsIdentKey(key))
            {
                ShowEditorError("颜色字段名必须以 _color 结尾，且只能包含字母、数字、下划线（例如 selection_color）。");
                return;
            }
            TYNode sc = _effective != null ? _effective.GetPath("preset_color_schemes/" + _editSchemeId) : null;
            if (sc != null && sc.IsMap && sc.Has(key)) { ShowEditorError("配色里已存在字段 " + key + "，直接编辑它的值即可。"); return; }
            if (!ThemeStudio.IsValidColor(val)) { ShowEditorError("颜色值非法：" + val + "。必须是 0xRRGGBB 或 0xAARRGGBB。"); return; }
            TYNode draft = EnsureDraftSchemeNode(_editSchemeId);
            draft.Set(key, TYNode.Scalar(val));
            ShowEditorError("");
            _newColorKey.Text = ""; _newColorValue.Text = "0x000000";
            _dirty = true;
            RebuildEffective();
            FillEditorColors();
            RefreshAllCardViews();
            UpdateEditorPreview();
            UpdatePackageInfo();
            UpdateStatus("已向草稿配色添加字段 " + key + " = " + val + "（尚未写入磁盘）。", false);
        }

        private static bool IsIdentKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            foreach (char c in key)
            {
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_')) return false;
            }
            return true;
        }
    }

    // ============================================================================================
    // 候选样式：真实 Weasel style 字段草稿 → 实时预览 → 写 companion patch → 显式部署
    // ============================================================================================
    internal sealed class NamedChoice
    {
        public string Value = "";
        public string Label = "";
        public override string ToString() { return Label; }
    }

    internal sealed class FieldSpec
    {
        public string Key = "";
        public string Label = "";
        public Control Editor;
        public Label TextLabel;
        public bool IsCheck;
    }

    internal sealed class FieldGroup
    {
        public CardPanel Card;
        public Label Subtitle;
        public List<FieldSpec> Fields = new List<FieldSpec>();
        public void Relayout()
        {
            if (Card == null) return;
            int inner = Math.Max(300, Card.Width - 48);
            if (Subtitle != null) Subtitle.MaximumSize = new Size(inner, 0);
            int y0 = 44 + (Subtitle != null ? Subtitle.PreferredSize.Height : 0) + 12;
            int cols = inner >= 700 ? 2 : 1;
            int colW = inner / cols;
            int rows = (Fields.Count + cols - 1) / cols;
            for (int i = 0; i < Fields.Count; i++)
            {
                int col = i % cols, row = i / cols;
                int x0 = 24 + col * colW;
                int y = y0 + row * 38;
                FieldSpec f = Fields[i];
                // 标签列宽按本组最长标签实际需要的宽度计算（原先固定上限 176px，会把
            // “注释字号 comment_font_point (pt)” 等真实 style 键截成省略号），同时给编辑器留空间。
            int needLabelW = 0;
            foreach (FieldSpec fs in Fields)
            {
                if (fs.TextLabel == null || string.IsNullOrEmpty(fs.TextLabel.Text)) continue;
                int w = TextRenderer.MeasureText(fs.TextLabel.Text, fs.TextLabel.Font, new Size(100000, 100000),
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width + 4;
                if (w > needLabelW) needLabelW = w;
            }
            int labelW = Math.Max(96, Math.Min(needLabelW, Math.Max(96, colW - 128)));
                if (f.TextLabel != null)
                {
                    f.TextLabel.Location = new Point(x0, y + 5);
                    f.TextLabel.Size = new Size(labelW, 22);
                }
                if (f.Editor != null)
                {
                    f.Editor.Location = new Point(x0 + labelW + 8, y);
                    if (!f.IsCheck) f.Editor.Size = new Size(Math.Max(64, colW - labelW - 16), 26);
                }
            }
            int h = y0 + rows * 38 + 12;
            if (Card.Height != h) Card.Height = h;
        }
    }

    public class AppearancePage : BambooPage
    {
        private CardPanel _previewCard, _saveCard;
        private Label _targetLabel, _previewInfo, _previewTitle, _previewSchemeLabel;
        private Label _saveDesc, _saveStatus;
        private ThemePreview _preview;
        private ComboBox _previewSchemeCombo;
        private FlowLayoutPanel _saveButtons;

        private ThemeSource _src;
        private List<ThemeSource> _allSources = new List<ThemeSource>();
        private TYNode _baseRoot, _patch, _draftStyle;
        private ThemeRoles _roles = new ThemeRoles();
        private string _loadedBaseHash = "", _loadedCustomHash = "";
        private string _previewSchemeId = "";
        private readonly List<string> _schemeIds = new List<string>();
        private readonly List<FieldGroup> _groups = new List<FieldGroup>();
        private bool _loading, _busy, _dirty;

        // 字体/字号
        private ComboBox _fontFace, _labelFontFace, _commentFontFace;
        private NumericUpDown _fontPoint, _labelFontPoint, _commentFontPoint;
        // 布局/渲染
        private ComboBox _layoutType, _alignType, _preeditType, _hoverType, _antialias;
        private CheckBox _inlinePreedit;
        // 几何
        private NumericUpDown _cornerRadius, _hilitedCornerRadius, _border, _shadowRadius, _shadowOffsetX, _shadowOffsetY;
        // 间距
        private NumericUpDown _marginX, _marginY, _spacing, _candidateSpacing, _hiliteSpacing, _hilitePaddingX, _hilitePaddingY;
        private NumericUpDown _maxWidth, _maxHeight, _minWidth, _minHeight, _linespacing, _baseline;

        public AppearancePage(MainForm form) : base(form)
        {
            _loading = true;
            try
            {
                BuildPreviewCard();
                BuildStyleCards();
                BuildSaveCard();
            }
            finally { _loading = false; }
            LoadTarget();
        }

        private void RunBusySafe(Action action)
        {
            if (_busy) return;
            _busy = true;
            try { RunBusy(Form, action); }
            finally { _busy = false; }
        }
        // ============================================================ 构建界面

        private Button MakeButton(string text, int width, bool accent, EventHandler click)
        {
            Button b = accent ? (Button)new AccentButton(P, text) : new GhostButton(P, text);
            b.Size = new Size(width, 34);
            b.Margin = new Padding(0, 0, 6, 6);
            if (click != null) b.Click += click;
            return b;
        }

        private void BuildPreviewCard()
        {
            _previewCard = NewCard(494);
            _previewTitle = AddLabel(_previewCard, "候选窗实时预览（真实 Weasel 样式草稿，不落盘）", 13f, true, P.Text, 24, 18);
            _targetLabel = AddWrap(_previewCard, "", 8.8f, false, P.Muted, 24, 44, 600);
            _preview = new ThemePreview(P) { Location = new Point(24, 96), Size = new Size(600, 320) };
            _previewCard.Controls.Add(_preview);
            _previewInfo = AddWrap(_previewCard, "", 8.5f, false, P.Muted, 24, 426, 600);
            _previewSchemeLabel = AddLabel(_previewCard, "预览配色", 9f, false, P.Text, 24, 474);
            _previewSchemeCombo = new ComboBox
            {
                Location = new Point(96, 470), Size = new Size(360, 28), DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat,
                BackColor = P.SurfaceAlt, ForeColor = P.Text, Font = new Font("Microsoft YaHei UI", 9.2f)
            };
            _previewSchemeCombo.SelectedIndexChanged += delegate
            {
                if (_loading) return;
                int i = _previewSchemeCombo.SelectedIndex;
                if (i >= 0 && i < _schemeIds.Count) { _previewSchemeId = _schemeIds[i]; UpdatePreview(); }
            };
            _previewCard.Controls.Add(_previewSchemeCombo);
            _previewCard.Resize += delegate { LayoutPreviewCard(); };
        }

        private void LayoutPreviewCard()
        {
            if (_previewCard == null) return;
            int inner = Math.Max(300, _previewCard.Width - 48);
            _targetLabel.MaximumSize = new Size(inner, 0);
            int y = 44 + _targetLabel.PreferredSize.Height + 12;
            _preview.Location = new Point(24, y);
            _preview.Size = new Size(inner, 320);
            y += 320 + 10;
            _previewInfo.Location = new Point(24, y);
            _previewInfo.MaximumSize = new Size(inner, 0);
            y += _previewInfo.PreferredSize.Height + 10;
            _previewSchemeLabel.Location = new Point(24, y + 4);
            _previewSchemeCombo.Location = new Point(96, y);
            _previewSchemeCombo.Width = Math.Min(460, Math.Max(180, inner - 80));
            y += 36;
            if (_previewCard.Height != y) _previewCard.Height = y;
        }

        private static string[] FontNames()
        {
            List<string> names = new List<string>();
            try { foreach (FontFamily f in FontFamily.Families) names.Add(f.Name); } catch { }
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names.ToArray();
        }

        private ComboBox FontCombo(string path)
        {
            ComboBox cb = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDown, FlatStyle = FlatStyle.Flat, BackColor = P.SurfaceAlt, ForeColor = P.Text,
                Font = new Font("Microsoft YaHei UI", 9.2f), Size = new Size(180, 26), MaxDropDownItems = 18, DropDownHeight = 280
            };
            try { cb.Items.AddRange(FontNames()); } catch { }
            cb.TextChanged += delegate
            {
                if (_loading || _src == null) return;
                string t = (cb.Text ?? "").Trim();
                if (t.Length > 0) OnStyleChanged(path, TYNode.Str(t));
            };
            return cb;
        }

        private NumericUpDown MakeNud(decimal min, decimal max, decimal decimals, decimal inc, string path)
        {
            NumericUpDown n = new NumericUpDown
            {
                Minimum = min, Maximum = max, DecimalPlaces = (int)decimals, Increment = inc, Size = new Size(120, 26),
                BackColor = P.SurfaceAlt, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Microsoft YaHei UI", 9.2f),
                TextAlign = HorizontalAlignment.Left
            };
            bool isInt = decimals == 0m;
            n.ValueChanged += delegate
            {
                if (_loading || _src == null) return;
                string v = isInt ? ((int)n.Value).ToString(CultureInfo.InvariantCulture) : n.Value.ToString("0.###", CultureInfo.InvariantCulture);
                OnStyleChanged(path, TYNode.Scalar(v));
            };
            return n;
        }

        private ComboBox MakeChoiceCombo(string path, params NamedChoice[] choices)
        {
            ComboBox cb = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = P.SurfaceAlt, ForeColor = P.Text,
                Font = new Font("Microsoft YaHei UI", 9.2f), Size = new Size(170, 26)
            };
            foreach (NamedChoice c in choices) cb.Items.Add(c);
            cb.SelectedIndexChanged += delegate
            {
                if (_loading || _src == null) return;
                NamedChoice c = cb.SelectedItem as NamedChoice;
                if (c != null) OnStyleChanged(path, TYNode.Scalar(c.Value));
            };
            return cb;
        }

        private static NamedChoice Choice(string value, string label) { return new NamedChoice { Value = value, Label = label }; }

        private static void SelectChoice(ComboBox cb, string value)
        {
            if (cb == null) return;
            for (int i = 0; i < cb.Items.Count; i++)
            {
                NamedChoice c = cb.Items[i] as NamedChoice;
                if (c != null && string.Equals(c.Value, value, StringComparison.OrdinalIgnoreCase))
                {
                    if (cb.SelectedIndex != i) cb.SelectedIndex = i;
                    return;
                }
            }
            NamedChoice extra = new NamedChoice { Value = value ?? "", Label = (value ?? "") + "（当前值）" };
            cb.Items.Add(extra);
            cb.SelectedIndex = cb.Items.Count - 1;
        }

        private static void SetNud(NumericUpDown n, decimal value)
        {
            if (n == null) return;
            if (value < n.Minimum) value = n.Minimum;
            if (value > n.Maximum) value = n.Maximum;
            if (n.Value != value) n.Value = value;
        }

        private FieldSpec F(string label, Control editor) { return new FieldSpec { Label = label, Editor = editor }; }
        private FieldSpec FC(string label, Control editor) { return new FieldSpec { Label = label, Editor = editor, IsCheck = true }; }

        private void AddGroup(string title, string subtitle, params FieldSpec[] specs)
        {
            CardPanel card = NewCard(120);
            AddLabel(card, title, 12.5f, true, P.Text, 24, 18);
            Label sub = AddWrap(card, subtitle, 8.8f, false, P.Muted, 24, 44, 600);
            FieldGroup g = new FieldGroup { Card = card, Subtitle = sub };
            foreach (FieldSpec spec in specs)
            {
                spec.TextLabel = new Label
                {
                    Text = spec.Label, AutoSize = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
                    ForeColor = P.Text, BackColor = P.Surface, Font = new Font("Microsoft YaHei UI", 9.2f)
                };
                card.Controls.Add(spec.TextLabel);
                if (spec.Editor != null)
                {
                    spec.Editor.BackColor = spec.IsCheck ? P.Surface : P.SurfaceAlt;
                    card.Controls.Add(spec.Editor);
                }
                g.Fields.Add(spec);
            }
            _groups.Add(g);
            card.Resize += delegate { g.Relayout(); };
            g.Relayout();
        }

        private void BuildStyleCards()
        {
            // ---- 字体与字号
            _fontFace = FontCombo("font_face");
            _labelFontFace = FontCombo("label_font_face");
            _commentFontFace = FontCombo("comment_font_face");
            _fontPoint = MakeNud(4m, 96m, 1m, 0.5m, "font_point");
            _labelFontPoint = MakeNud(0m, 96m, 1m, 0.5m, "label_font_point");
            _commentFontPoint = MakeNud(0m, 96m, 1m, 0.5m, "comment_font_point");
            AddGroup("字体与字号",
                "真实 style 键：font_face / label_font_face / comment_font_face 与 font_point / label_font_point / comment_font_point。注释字体与字号同时决定候选注释（注音、标点提示）的显示；留空或 0 时 Weasel 回退到主字体/主字号。",
                F("主字体 font_face", _fontFace), F("主字号 font_point (pt)", _fontPoint),
                F("序号字体 label_font_face", _labelFontFace), F("序号字号 label_font_point (pt)", _labelFontPoint),
                F("注释字体 comment_font_face", _commentFontFace), F("注释字号 comment_font_point (pt)", _commentFontPoint));

            // ---- 布局与渲染
            _layoutType = MakeChoiceCombo("layout/type",
                Choice("horizontal", "横排（候选水平排列）"),
                Choice("vertical", "竖排（候选纵向排列）"),
                Choice("vertical_text", "竖排 + 文字竖排"),
                Choice("horizontal+fullscreen", "横排 + 全屏"),
                Choice("vertical+fullscreen", "竖排 + 全屏"),
                Choice("vertical_text+fullscreen", "竖排 + 文字竖排 + 全屏"));
            _alignType = MakeChoiceCombo("layout/align_type",
                Choice("top", "顶部对齐 top"), Choice("center", "居中 center"), Choice("bottom", "底部对齐 bottom"));
            _preeditType = MakeChoiceCombo("preedit_type",
                Choice("composition", "编码 composition"), Choice("preview", "预览 preview"), Choice("preview_all", "预览全部 preview_all"));
            _hoverType = MakeChoiceCombo("hover_type",
                Choice("none", "无 none"), Choice("semi_hilite", "半高亮 semi_hilite"), Choice("hilite", "高亮 hilite"));
            _antialias = MakeChoiceCombo("antialias_mode",
                Choice("default", "默认 default"), Choice("cleartype", "ClearType"), Choice("grayscale", "灰度 grayscale"),
                Choice("aliased", "无抗锯齿 aliased"), Choice("force_dword", "强制 DWORD 对齐 force_dword"));
            _inlinePreedit = new CheckBox
            {
                Text = "启用内嵌预编辑（inline_preedit）", AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = P.Surface, ForeColor = P.Text,
                Font = new Font("Microsoft YaHei UI", 9.2f), Cursor = Cursors.Hand,
                // WinForms 的 AutoSize 对“全角括号 + 英文后缀”的复选框宽度估算偏紧，右侧留 10px 余量避免尾字被裁。
                Padding = new Padding(0, 0, 10, 0)
            };
            _inlinePreedit.CheckedChanged += delegate { if (_loading || _src == null) return; OnStyleChanged("inline_preedit", TYNode.Scalar(_inlinePreedit.Checked ? "true" : "false")); };
            AddGroup("布局、预编辑与渲染",
                "style/layout/type 控制横竖排（真实 Weasel UIStyle 枚举），align_type 控制候选对齐；preedit_type 控制编码显示方式，inline_preedit 为内嵌预编辑开关；hover_type 与 antialias_mode 为真实候选窗交互/字体渲染设置。",
                F("布局方向 layout/type", _layoutType), F("对齐方式 layout/align_type", _alignType),
                F("编码显示 preedit_type", _preeditType), FC("", _inlinePreedit),
                F("悬停效果 hover_type", _hoverType), F("字体渲染 antialias_mode", _antialias));

            // ---- 几何
            _cornerRadius = MakeNud(0m, 80m, 0m, 1m, "layout/corner_radius");
            _hilitedCornerRadius = MakeNud(0m, 80m, 0m, 1m, "layout/hilited_corner_radius");
            _border = MakeNud(0m, 24m, 0m, 1m, "layout/border");
            _shadowRadius = MakeNud(0m, 80m, 0m, 1m, "layout/shadow_radius");
            _shadowOffsetX = MakeNud(-60m, 60m, 0m, 1m, "layout/shadow_offset_x");
            _shadowOffsetY = MakeNud(-60m, 60m, 0m, 1m, "layout/shadow_offset_y");
            AddGroup("圆角、边框与阴影",
                "style/layout/corner_radius 为候选窗圆角，hilited_corner_radius 为高亮块圆角；border 为边框宽度，shadow_radius 为阴影模糊半径，shadow_offset_x / shadow_offset_y 为阴影偏移。",
                F("窗口圆角 corner_radius", _cornerRadius), F("高亮圆角 hilited_corner_radius", _hilitedCornerRadius),
                F("边框宽度 border", _border), F("阴影半径 shadow_radius", _shadowRadius),
                F("阴影水平偏移 shadow_offset_x", _shadowOffsetX), F("阴影垂直偏移 shadow_offset_y", _shadowOffsetY));

            // ---- 间距与边距
            _marginX = MakeNud(0m, 160m, 0m, 1m, "layout/margin_x");
            _marginY = MakeNud(0m, 160m, 0m, 1m, "layout/margin_y");
            _spacing = MakeNud(0m, 80m, 0m, 1m, "layout/spacing");
            _candidateSpacing = MakeNud(0m, 80m, 0m, 1m, "layout/candidate_spacing");
            _hiliteSpacing = MakeNud(0m, 80m, 0m, 1m, "layout/hilite_spacing");
            _hilitePaddingX = MakeNud(0m, 60m, 0m, 1m, "layout/hilite_padding_x");
            _hilitePaddingY = MakeNud(0m, 60m, 0m, 1m, "layout/hilite_padding_y");
            _maxWidth = MakeNud(0m, 4000m, 0m, 10m, "layout/max_width");
            _maxHeight = MakeNud(0m, 4000m, 0m, 10m, "layout/max_height");
            _minWidth = MakeNud(0m, 4000m, 0m, 10m, "layout/min_width");
            _minHeight = MakeNud(0m, 4000m, 0m, 10m, "layout/min_height");
            _linespacing = MakeNud(0m, 300m, 0m, 1m, "layout/linespacing");
            _baseline = MakeNud(-100m, 100m, 0m, 1m, "layout/baseline");
            AddGroup("间距与边距",
                "style/layout：margin_x / margin_y 为窗口内边距，spacing 为预编辑与候选行间距，candidate_spacing 为候选间距，hilite_spacing 为高亮块与文字间距，hilite_padding_x / hilite_padding_y 为高亮块内边距。max_width / max_height 为 0 表示不限制（可用于横排换行或竖排页高）；min_* 为最小尺寸；linespacing 为行距百分比，baseline 为基线偏移百分比。",
                F("左右边距 margin_x", _marginX), F("上下边距 margin_y", _marginY),
                F("预编辑/行间距 spacing", _spacing), F("候选间距 candidate_spacing", _candidateSpacing),
                F("高亮间距 hilite_spacing", _hiliteSpacing), F("高亮水平内边距 hilite_padding_x", _hilitePaddingX),
                F("高亮垂直内边距 hilite_padding_y", _hilitePaddingY), F("最大宽度 max_width", _maxWidth),
                F("最大高度 max_height", _maxHeight), F("最小宽度 min_width", _minWidth),
                F("最小高度 min_height", _minHeight), F("行距 % linespacing", _linespacing),
                F("基线偏移 % baseline", _baseline));
        }

        private void BuildSaveCard()
        {
            _saveCard = NewCard(200);
            AddLabel(_saveCard, "保存与应用", 13f, true, P.Text, 24, 18);
            _saveDesc = AddWrap(_saveCard, "保存只把 style 相对基础文件的差异写入目标主题的 companion 补丁（默认 themes\\Bamboo.custom.yaml），保留基础文件、未知字段、其它顶层键与其它 patch 内容，并编译到 themes\\build（不部署）。只有“保存并部署”才把当前浅/深角色投影到 Weave 配置（weasel.custom.yaml）并调用 WeaselDeployer；写入或部署校验失败会回滚 weasel.custom.yaml。", 9f, false, P.Muted, 24, 46, 600);
            _saveStatus = AddWrap(_saveCard, "", 8.8f, false, P.Muted, 24, 100, 600);
            _saveButtons = new FlowLayoutPanel { Location = new Point(24, 130), Size = new Size(600, 40), WrapContents = true, BackColor = P.Surface, Margin = new Padding(0) };
            _saveButtons.Controls.Add(MakeButton("保存到补丁并编译（不部署）", 210, false, OnSaveOnly));
            _saveButtons.Controls.Add(MakeButton("保存并部署", 118, true, OnSaveAndDeploy));
            _saveButtons.Controls.Add(MakeButton("还原草稿", 88, false, OnRevert));
            _saveButtons.Controls.Add(MakeButton("重新载入", 88, false, OnReload));
            _saveButtons.Controls.Add(MakeButton("还原默认值", 104, false, OnRestoreDefaults));
            _saveCard.Controls.Add(_saveButtons);
            _saveCard.Resize += delegate { LayoutSaveCard(); };
        }

        private void LayoutSaveCard()
        {
            if (_saveCard == null) return;
            int inner = Math.Max(300, _saveCard.Width - 48);
            _saveDesc.MaximumSize = new Size(inner, 0);
            int y = 46 + _saveDesc.PreferredSize.Height + 8;
            _saveStatus.Location = new Point(24, y);
            _saveStatus.MaximumSize = new Size(inner, 0);
            y += _saveStatus.PreferredSize.Height + 8;
            _saveButtons.Location = new Point(24, y);
            _saveButtons.Width = inner;
            Size pref = _saveButtons.GetPreferredSize(new Size(inner, 0));
            _saveButtons.Height = Math.Max(34, pref.Height);
            y += _saveButtons.Height + 10;
            if (_saveCard.Height != y) _saveCard.Height = y;
        }

        // ============================================================ 草稿字段读取 / 写入

        private static string ScalarOf(TYNode n, string fallback)
        {
            if (n == null || !n.IsScalar) return fallback;
            string v = n.Value;
            return string.IsNullOrEmpty(v) ? fallback : v;
        }

        private TYNode StyleNodeAt(string path) { return _draftStyle == null ? null : _draftStyle.GetPath(path); }
        private string DText(string path, string fallback) { return ScalarOf(StyleNodeAt(path), fallback); }
        private bool DBool(string path, bool fallback)
        {
            TYNode n = StyleNodeAt(path);
            if (n == null || !n.IsScalar) return fallback;
            return string.Equals(n.Value, "true", StringComparison.OrdinalIgnoreCase) || n.Value == "1";
        }
        private int DInt(string path, int fallback)
        {
            TYNode n = StyleNodeAt(path);
            int v;
            return n != null && n.IsScalar && int.TryParse(n.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }
        private decimal DDec(string path, decimal fallback)
        {
            TYNode n = StyleNodeAt(path);
            decimal v;
            return n != null && n.IsScalar && decimal.TryParse(n.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        private void FillControlsFromDraft()
        {
            bool prev = _loading; _loading = true;
            try
            {
                _fontFace.Text = DText("font_face", "Microsoft YaHei UI");
                _labelFontFace.Text = DText("label_font_face", "");
                _commentFontFace.Text = DText("comment_font_face", "");
                decimal mainPoint = DDec("font_point", 15m);
                SetNud(_fontPoint, mainPoint);
                SetNud(_labelFontPoint, DDec("label_font_point", mainPoint));
                SetNud(_commentFontPoint, DDec("comment_font_point", mainPoint));
                SelectChoice(_layoutType, DText("layout/type", "horizontal"));
                SelectChoice(_alignType, DText("layout/align_type", "top"));
                SelectChoice(_preeditType, DText("preedit_type", "composition"));
                SelectChoice(_hoverType, DText("hover_type", "semi_hilite"));
                SelectChoice(_antialias, DText("antialias_mode", "default"));
                _inlinePreedit.Checked = DBool("inline_preedit", false);
                SetNud(_cornerRadius, DInt("layout/corner_radius", 0));
                SetNud(_hilitedCornerRadius, DInt("layout/hilited_corner_radius", 0));
                SetNud(_border, DInt("layout/border", 0));
                SetNud(_shadowRadius, DInt("layout/shadow_radius", 0));
                SetNud(_shadowOffsetX, DInt("layout/shadow_offset_x", 0));
                SetNud(_shadowOffsetY, DInt("layout/shadow_offset_y", 0));
                SetNud(_marginX, DInt("layout/margin_x", 0));
                SetNud(_marginY, DInt("layout/margin_y", 0));
                SetNud(_spacing, DInt("layout/spacing", 0));
                SetNud(_candidateSpacing, DInt("layout/candidate_spacing", 0));
                SetNud(_hiliteSpacing, DInt("layout/hilite_spacing", 0));
                SetNud(_hilitePaddingX, DInt("layout/hilite_padding_x", 0));
                SetNud(_hilitePaddingY, DInt("layout/hilite_padding_y", 0));
                SetNud(_maxWidth, DInt("layout/max_width", 0));
                SetNud(_maxHeight, DInt("layout/max_height", 0));
                SetNud(_minWidth, DInt("layout/min_width", 0));
                SetNud(_minHeight, DInt("layout/min_height", 0));
                SetNud(_linespacing, DInt("layout/linespacing", 0));
                SetNud(_baseline, DInt("layout/baseline", 0));
            }
            finally { _loading = prev; }
        }

        private void OnStyleChanged(string path, TYNode value)
        {
            if (_loading || _src == null) return;
            if (_draftStyle == null) _draftStyle = TYNode.NewMap();
            _draftStyle.SetPath(path, value ?? TYNode.Scalar(""));
            _dirty = true;
            UpdatePreview();
            UpdateSaveStatus("草稿已修改（尚未写入磁盘）：style/" + path + " = " + (value != null ? value.Value : "") + "。保存只写补丁并编译；要生效需点击“保存并部署”。", false);
        }

        // ============================================================ 载入 / 定位目标

        private void LoadTarget()
        {
            bool prev = _loading; _loading = true;
            try
            {
                List<ThemeSource> list = ThemeStudio.LoadAll();
                if (list.Count == 0) { try { ThemeStudio.EnsureStudioSeeds(new List<string>()); } catch { } list = ThemeStudio.LoadAll(); }
                _allSources = list;
                ThemeRoles saved = ThemeStudio.NormalizeRoles(ThemeStudio.GetRoles(Form.State), _allSources);
                if (!(saved.IsComplete && ThemeStudio.ValidateRoles(saved, _allSources) == null)) saved = ThemeStudio.ResolveRoles(Form.State, _allSources);
                _roles = saved ?? new ThemeRoles();

                ThemeSource target = null;
                if (_roles.Light != null && !_roles.Light.IsEmpty) target = ThemeStudio.FindSourceByFile(_allSources, _roles.Light.File);
                if (target == null || !target.Ok) target = ThemeStudio.FindDefaultSource(_allSources);
                if (target == null || !target.Ok) { foreach (ThemeSource s in _allSources) if (s.Ok) { target = s; break; } }
                ApplySource(target, false);
                _dirty = false;
                FillControlsFromDraft();
                FillSchemeCombo();
                UpdateTargetLabel();
                UpdatePreview();
                UpdateSaveStatus(target == null ? "没有可用的主题包：请检查 themes\\Bamboo.yaml 是否存在且有效。" : "", target == null);
            }
            finally { _loading = prev; }
        }

        private void ApplySource(ThemeSource src, bool refillControls)
        {
            _src = src;
            if (src == null) { _baseRoot = null; _patch = null; _draftStyle = null; return; }
            _baseRoot = src.Base != null ? src.Base.Clone() : null;
            _patch = src.CustomPatch != null ? src.CustomPatch.Clone() : TYNode.NewMap();
            if (_patch == null || !_patch.IsMap) _patch = TYNode.NewMap();
            _loadedBaseHash = src.BaseHash ?? "";
            _loadedCustomHash = src.CustomHash ?? "";
            TYNode effective = _baseRoot != null ? ThemeStudio.DeepMerge(_baseRoot, _patch) : TYNode.NewMap();
            TYNode style = effective.Get("style");
            _draftStyle = style != null && style.IsMap ? style.Clone() : TYNode.NewMap();
            if (refillControls) FillControlsFromDraft();
        }

        private void FillSchemeCombo()
        {
            bool prev = _loading; _loading = true;
            try
            {
                _schemeIds.Clear(); _previewSchemeCombo.Items.Clear();
                TYNode presets = null;
                if (_src != null && _src.Effective != null) presets = _src.Effective.Get("preset_color_schemes");
                if (presets != null && presets.IsMap)
                {
                    foreach (KeyValuePair<string, TYNode> kv in presets.Items)
                    {
                        if (kv.Value == null || !kv.Value.IsMap) continue;
                        ThemeScheme s = new ThemeScheme { Id = kv.Key, Node = kv.Value, Name = ScalarOf(kv.Value.Get("name"), kv.Key) };
                        _schemeIds.Add(kv.Key);
                        _previewSchemeCombo.Items.Add(s.DisplayName + "（" + s.RoleLabel + "）  ·  " + kv.Key);
                    }
                }
                bool darkMode = MainForm.IsDarkMode(Form.State);
                string want = null;
                if (_src != null && _roles != null)
                {
                    ThemeRole a = darkMode ? _roles.Dark : _roles.Light;
                    ThemeRole b = darkMode ? _roles.Light : _roles.Dark;
                    if (a != null && string.Equals(a.File, _src.RelativePath, StringComparison.OrdinalIgnoreCase)) want = a.Scheme;
                    else if (b != null && string.Equals(b.File, _src.RelativePath, StringComparison.OrdinalIgnoreCase)) want = b.Scheme;
                }
                int idx = want != null ? _schemeIds.IndexOf(want) : -1;
                if (idx < 0 && _previewSchemeId != null) idx = _schemeIds.IndexOf(_previewSchemeId);
                if (idx < 0 && _schemeIds.Count > 0) idx = 0;
                if (idx >= 0) _previewSchemeCombo.SelectedIndex = idx;
                _previewSchemeId = idx >= 0 ? _schemeIds[idx] : "";
            }
            finally { _loading = prev; }
        }

        private void UpdateTargetLabel()
        {
            if (_src == null) { _targetLabel.Text = "没有可用的主题包。"; LayoutPreviewCard(); return; }
            string roleNote;
            if (_roles != null && _roles.Light != null && string.Equals(_roles.Light.File, _src.RelativePath, StringComparison.OrdinalIgnoreCase))
                roleNote = " 它正是当前浅色角色（" + _roles.Light.Scheme + "）所在的主题包；部署时 style 取自浅色角色主题包，因此这里的修改会真实生效。";
            else
                roleNote = " 注意：当前浅色角色不在这个主题包里——这里编辑的 style 只有在它成为浅色角色所在主题包并重新部署后才会生效。";
            _targetLabel.Text = "编辑目标：themes\\" + _src.RelativePath + " 的 style（整个主题包共享的候选窗样式）。保存只写 companion 补丁 themes\\" + _src.CustomRelativePath + "（保留基础文件与未知字段），不改写基础文件。" + roleNote;
            LayoutPreviewCard();
        }

        private void UpdatePreview()
        {
            if (_preview == null || _src == null || _baseRoot == null) return;
            TYNode root = ThemeStudio.DeepMerge(_baseRoot, _patch);
            if (_draftStyle != null) root.Set("style", _draftStyle.Clone());
            string sid = _previewSchemeId ?? "";
            TYNode sc = root.GetPath("preset_color_schemes/" + sid);
            bool dark = false; string display = sid;
            if (sc != null && sc.IsMap)
            {
                ThemeScheme s = new ThemeScheme { Id = sid, Node = sc, Name = ScalarOf(sc.Get("name"), sid) };
                dark = s.Role == "dark"; display = s.DisplayName;
            }
            string layoutType = ScalarOf(_draftStyle != null ? _draftStyle.GetPath("layout/type") : null, "horizontal");
            bool vertical = layoutType.StartsWith("vertical", StringComparison.OrdinalIgnoreCase);
            int fontOverride = DataStore.GetFontOverride(Form.State);
            TYNode viewRoot = root;
            if (fontOverride > 0)
            {
                viewRoot = root.Clone();
                viewRoot.EnsureMap("style").Set("font_point", TYNode.Scalar(fontOverride.ToString(CultureInfo.InvariantCulture)));
            }
            ThemeView view = ThemeView.FromRoot(viewRoot, sid, _src.RelativePath, false);
            _preview.SetView(view, dark, vertical);
            _previewInfo.Text = "预览：themes\\" + _src.RelativePath + " › " + display + "（" + (dark ? "深色" : "浅色") + " / " + (vertical ? "竖排" : "横排") + "）"
                + "   ·   style " + (_dirty ? "草稿（未写入磁盘）" : "与已保存内容一致")
                + (fontOverride > 0 ? "   ·   字号覆盖 " + fontOverride + " pt（来自当前设置，部署时覆盖 font_point）" : "");
            LayoutPreviewCard();
        }

        private void UpdateSaveStatus(string text, bool error)
        {
            if (_saveStatus == null) return;
            _saveStatus.Text = text ?? "";
            _saveStatus.ForeColor = error ? ThemeUi.ErrorColor(P) : P.Muted;
            LayoutSaveCard();
        }

        // ============================================================ 保存 / 部署

        private static bool NodeValueEquals(TYNode a, TYNode b)
        {
            if (a == null || b == null) return a == b;
            if (a.IsScalar && b.IsScalar) return string.Equals(a.Value, b.Value, StringComparison.Ordinal);
            try { return string.Equals(TYaml.Emit(a), TYaml.Emit(b), StringComparison.Ordinal); } catch { return false; }
        }

        private static void DiffStyle(TYNode baseNode, TYNode draftNode, TYNode outRoot, string prefix)
        {
            if (draftNode == null || !draftNode.IsMap) return;
            foreach (KeyValuePair<string, TYNode> kv in draftNode.Items)
            {
                TYNode bv = baseNode != null && baseNode.IsMap ? baseNode.Get(kv.Key) : null;
                TYNode dv = kv.Value ?? TYNode.Scalar("");
                string path = prefix.Length == 0 ? kv.Key : prefix + "/" + kv.Key;
                if (dv.IsMap)
                {
                    if (bv != null && bv.IsMap) DiffStyle(bv, dv, outRoot, path);
                    else outRoot.SetPath(path, dv.Clone());
                }
                else
                {
                    if (bv == null || !NodeValueEquals(bv, dv)) outRoot.SetPath(path, dv.Clone());
                }
            }
        }

        private bool SaveDraftNow(bool interactive)
        {
            if (_busy || _src == null) return false;
            TYNode baseStyle = _baseRoot != null ? _baseRoot.Get("style") : null;
            TYNode diff = TYNode.NewMap();
            DiffStyle(baseStyle, _draftStyle, diff, "");
            TYNode newPatch = _patch != null && _patch.IsMap ? _patch.Clone() : TYNode.NewMap();
            newPatch.Remove("style");
            if (diff.Items.Count > 0) newPatch.Set("style", diff);
            ThemeSource src = _src;
            string customRel = src.CustomRelativePath;
            string error = null; bool ok = false; ThemeCompileReport report = null;
            RunBusySafe(delegate
            {
                ok = ThemeStudio.SaveCustom(src, newPatch, _loadedBaseHash, _loadedCustomHash, out error);
                if (ok) report = ThemeStudio.CompileAll();
            });
            if (!ok)
            {
                UpdateSaveStatus("保存失败（未写入任何内容）：" + error, true);
                if (interactive) Form.ShowError("保存失败", error + "\r\n\r\n若主题文件被外部修改，请点击“重新载入”后再保存。");
                return false;
            }
            List<ThemeSource> refreshedList = ThemeStudio.LoadAll();
            ThemeSource refreshed = ThemeStudio.FindSourceByFile(refreshedList, src.RelativePath);
            if (refreshed != null)
            {
                _allSources = refreshedList;
                bool prev = _loading; _loading = true;
                try { ApplySource(refreshed, false); }
                finally { _loading = prev; }
                _dirty = false;
                bool prev2 = _loading; _loading = true;
                try { FillControlsFromDraft(); FillSchemeCombo(); }
                finally { _loading = prev2; }
                UpdateTargetLabel();
                UpdatePreview();
            }
            _dirty = false;
            if (report != null && !report.Ok)
            {
                UpdateSaveStatus("补丁已保存到 themes\\" + customRel + "，但编译出现问题：" + report.FirstError + "（themes\\build 中对应产物可能仍是旧内容）", true);
                if (interactive) Form.ShowError("编译出现问题", report.FirstError + "\r\n\r\n补丁已写入磁盘；修正后点击“重新载入”再保存。");
            }
            else UpdateSaveStatus("已保存 themes\\" + customRel + " 并编译 " + (report != null ? report.Built.Count : 0) + " 个主题到 themes\\build（尚未部署）。点击“保存并部署”才会应用到 Weasel。", false);
            return true;
        }

        private void OnSaveOnly(object sender, EventArgs e)
        {
            if (_busy) return;
            if (_src == null) { Form.ShowError("保存", "没有可用的主题包。"); return; }
            if (_dirty) { SaveDraftNow(true); return; }
            ThemeCompileReport report = null;
            RunBusySafe(delegate { report = ThemeStudio.CompileAll(); });
            UpdateSaveStatus(report != null && report.Ok
                ? "已编译 " + report.Built.Count + " 个主题文件到 themes\\build（未部署；当前没有未保存的草稿修改）。"
                : "编译完成但有 " + (report != null ? report.Issues.Count : 0) + " 个问题：" + (report != null ? report.FirstError : ""), report == null || !report.Ok);
            if (report != null && !report.Ok) Form.ShowError("编译完成但存在问题", report.FirstError);
        }

        private void OnSaveAndDeploy(object sender, EventArgs e)
        {
            if (_busy) return;
            if (_src == null) { Form.ShowError("保存并部署", "没有可用的主题包。"); return; }
            if (_dirty && !SaveDraftNow(false)) { Form.ShowError("保存并部署", "保存候选样式草稿失败，未进行部署。请查看状态信息。"); return; }
            List<ThemeSource> sources = ThemeStudio.LoadAll();
            ThemeRoles roles = ThemeStudio.NormalizeRoles(ThemeStudio.GetRoles(Form.State), sources);
            if (!(roles.IsComplete && ThemeStudio.ValidateRoles(roles, sources) == null)) roles = ThemeStudio.ResolveRoles(Form.State, sources);
            if (roles == null || !roles.IsComplete) { Form.ShowError("保存并部署", "尚未选定浅色/深色角色，无法部署。请先到主题工作台选择并保存角色。"); return; }
            ToolResult result = new ToolResult();
            RunBusySafe(delegate { result = ThemeStudio.ApplyRoles(Form.State, roles.Light, roles.Dark); });
            if (!result.Ok)
            {
                UpdateSaveStatus("保存并部署失败：" + (result.Error ?? result.ToMessage()), true);
                Form.ShowError("保存并部署失败", (result.Error ?? result.ToMessage()) + "\r\n\r\nweasel.custom.yaml 已按安全逻辑回滚/保持原样；补丁与 themes\\build 已保存但尚未生效。");
                return;
            }
            try { Form.ShowInfo("保存并部署完成", result.Output); } catch { }
            Form.RequestReload();
        }

        private void OnRevert(object sender, EventArgs e)
        {
            if (_busy) return;
            if (_dirty && !ThemeUi.Confirm(Form, "还原草稿", "确定放弃当前候选样式的未保存草稿修改、恢复为已保存的内容吗？")) return;
            LoadTarget();
            UpdateSaveStatus("已还原为磁盘上已保存的候选样式。", false);
        }

        /// <summary>
        /// 还原默认值：把候选样式的所有改动（草稿 + companion 补丁里的 style 改动）还原为主题包基础文件中的原有 style，
        /// 即 Bamboo.yaml 的默认值（上下边距 margin_y = 8）。只改草稿，保存/部署后生效。
        /// </summary>
        private void OnRestoreDefaults(object sender, EventArgs e)
        {
            if (_busy || _src == null) return;
            TYNode baseStyle = _baseRoot != null ? _baseRoot.Get("style") : null;
            TYNode draft = baseStyle != null && baseStyle.IsMap ? baseStyle.Clone() : TYNode.NewMap();
            _draftStyle = draft;
            TYNode saved = ThemeStudio.DeepMerge(_baseRoot, _patch);
            TYNode savedStyle = saved != null ? saved.Get("style") : null;
            TYNode savedDraft = draft.Items.Count == 0 ? null : draft;
            _dirty = !NodeValueEquals(savedStyle, savedDraft);
            bool prev = _loading; _loading = true;
            try { FillControlsFromDraft(); }
            finally { _loading = prev; }
            UpdatePreview();
            UpdateSaveStatus(_dirty
                ? "已还原为主题默认值（尚未保存）：候选样式全部恢复为主文件中的原有值（上下边距 margin_y = " + DInt("layout/margin_y", 0) + "）。点击“保存并部署”使其生效。"
                : "已还原为主题默认值：当前候选样式与主题原有值一致，无需保存。", false);
        }

        private void OnReload(object sender, EventArgs e)
        {
            if (_busy) return;
            if (_dirty && !ThemeUi.Confirm(Form, "重新载入", "重新载入会丢弃当前候选样式的未保存草稿修改。继续？")) return;
            LoadTarget();
            UpdateSaveStatus("已从磁盘重新载入当前主题包的 style。", false);
        }
    }
}
