using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// 概览页（v2.1 Win11 Fluent 方向）：三列状态摘要 + 常用设置磁贴 + 服务与数据双卡 + 首次使用提示。
    /// 数值与入口全部沿用现有 DataStore / RimeBridge，不引入新的配置项或业务行为。
    /// </summary>
    public class OverviewPage : BambooPage
    {
        private CardPanel _statCard;
        private OverviewStat _stScheme, _stTheme, _stService;
        private CardPanel _quickCard;
        private OverviewTile[] _tiles;
        private Panel _bottomRow;
        private CardPanel _serviceCard, _dataCard;
        private OverviewPathBox _pathBox;

        public OverviewPage(MainForm form) : base(form)
        {
            Dictionary<string, object> state = Form.State;
            string activeId = DataStore.GetActiveProfile(state);
            ProfileInfo activeProfile = null;
            foreach (ProfileInfo p in DataStore.GetProfiles()) if (p.Id == activeId) { activeProfile = p; break; }
            ThemeInfo theme = ThemeInfo.Find(DataStore.GetActiveTheme(state));
            if (theme == null) theme = ThemeInfo.DefaultBuiltin();
            bool running = RimeBridge.IsServerRunning();

            BuildStatCard(activeProfile, activeId, theme, running);
            BuildQuickCard();
            BuildBottomRow();
            BuildHint();
        }

        private void BuildStatCard(ProfileInfo profile, string activeId, ThemeInfo theme, bool running)
        {
            _statCard = new CardPanel(P, 0);
            _statCard.Height = 160;
            _statCard.Width = 700;
            _statCard.Margin = new Padding(0, 0, 0, 14);
            _statCard.Resize += delegate { LayoutStat(); };
            Stack.Controls.Add(_statCard);

            string schemeFoot = profile != null
                ? (string.IsNullOrEmpty(profile.Description) ? "独立方案文件夹 · " + profile.SchemaCount + " 个方案定义" : profile.Description)
                : "未找到当前方案目录";
            _stScheme = new OverviewStat(P, 6, "当前输入方案", profile != null ? profile.Name : activeId, schemeFoot, "管理方案 \u203A");
            _stScheme.FolderName = FolderLeaf(profile != null ? profile.DirectoryPath : null);
            _stScheme.ShowFolder = true;
            _stScheme.DrawDivider = true;
            _stScheme.LinkClick += delegate { Form.Navigate(1); };
            _statCard.Controls.Add(_stScheme);

            Color[] swatches = new Color[4];
            string[] keys = { "accent", "surface_alt", "selection", "muted" };
            string[] lightFallback = { "#2E6A4F", "#ECF2ED", "#DDEBE1", "#5F7166" };
            for (int i = 0; i < keys.Length; i++) swatches[i] = theme.Swatch("light", keys[i], lightFallback[i]);
            _stTheme = new OverviewStat(P, 1, "当前主题", theme.Name, "主题包 · " + theme.Name, "更换主题 \u203A");
            _stTheme.DrawDivider = true;
            _stTheme.Swatches = swatches;
            _stTheme.LinkClick += delegate { Form.Navigate(3); };
            _statCard.Controls.Add(_stTheme);

            _stService = new OverviewStat(P, 7, "输入法服务", running ? "运行中" : "未启动",
                running ? "WeaselServer 已启动" : "后台服务尚未运行，重新部署或重新登录后会自动启动。", null);
            _stService.StateDot = running ? (Color?)P.Success : (Color?)P.Muted;
            _statCard.Controls.Add(_stService);
            LayoutStat();
        }

        /// <summary>取 profile 目录的最后一段作为所属目录；空路径、盘符根或取不到名称时返回“—”。</summary>
        private static string FolderLeaf(string path)
        {
            if (string.IsNullOrEmpty(path)) return "—";
            string trimmed = path.Trim().TrimEnd('\\', '/');
            if (trimmed.Length == 0) return "—";
            if (trimmed.Length == 2 && trimmed[1] == ':') return "—";
            int idx = Math.Max(trimmed.LastIndexOf('\\'), trimmed.LastIndexOf('/'));
            string leaf = idx >= 0 ? trimmed.Substring(idx + 1) : trimmed;
            if (string.IsNullOrEmpty(leaf) || leaf == "." || leaf == "..") return "—";
            return leaf;
        }

        private void LayoutStat()
        {
            if (_statCard == null) return;
            int W = _statCard.ClientSize.Width;
            int H = _statCard.ClientSize.Height;
            Control[] cols = { _stScheme, _stTheme, _stService };
            for (int i = 0; i < 3; i++)
            {
                // 三列保持原概览的等宽布局，不因新增所属文件夹占用主题列宽。
                // 所属目录只显示叶子文件夹名，一行放不下时用省略号，不显示也不提示完整路径。
                int x = i * W / 3;
                int w = i == 2 ? W - x : W / 3;
                cols[i].Bounds = new Rectangle(x, 0, Math.Max(160, w), H);
            }
        }

        private void BuildQuickCard()
        {
            _quickCard = new CardPanel(P, 0);
            _quickCard.Width = 700;
            _quickCard.Height = 196;
            _quickCard.Margin = new Padding(0, 0, 0, 14);
            _quickCard.Resize += delegate { LayoutQuick(); };
            Stack.Controls.Add(_quickCard);

            Label title = UiKit.Label("常用设置", 11f, true, P.Text);
            title.BackColor = P.Surface;
            title.Location = new Point(18, 15);
            _quickCard.Controls.Add(title);
            Label desc = UiKit.Label("从这里快速打开最常用的页面", 8.7f, false, P.Muted);
            desc.BackColor = P.Surface;
            desc.Location = new Point(18 + TextRenderer.MeasureText("常用设置", title.Font, new Size(400, 40), TextFormatFlags.NoPadding).Width + 12, 20);
            _quickCard.Controls.Add(desc);

            _tiles = new OverviewTile[]
            {
                new OverviewTile(P, 0, "输入配置向导", "拼音 / 五笔 / 郑码", delegate { Form.Navigate(2); }),
                new OverviewTile(P, 1, "主题", "主题包与浅深配色", delegate { Form.Navigate(3); }),
                new OverviewTile(P, 2, "候选样式", "字体、布局与配色", delegate { Form.Navigate(4); }),
                new OverviewTile(P, 3, "万象拼音", "编码与辅助码", delegate { Form.Navigate(5); }),
                new OverviewTile(P, 4, "语音输入", "离线语音转文字", delegate { Form.Navigate(13); }),
                new OverviewTile(P, 5, "AI 助手", "翻译、润色与扩写", delegate { Form.Navigate(15); })
            };
            foreach (OverviewTile t in _tiles) _quickCard.Controls.Add(t);
            LayoutQuick();
        }

        private void LayoutQuick()
        {
            if (_quickCard == null || _tiles == null) return;
            int W = _quickCard.ClientSize.Width;
            int pad = 16, gap = 8, top = 46, tileH = 62;
            int cols = W < 560 ? 2 : 3;
            int tileW = Math.Max(120, (W - pad * 2 - gap * (cols - 1)) / cols);
            for (int i = 0; i < _tiles.Length; i++)
            {
                int col = i % cols, row = i / cols;
                _tiles[i].Bounds = new Rectangle(pad + col * (tileW + gap), top + row * (tileH + gap), tileW, tileH);
            }
            int rows = (_tiles.Length + cols - 1) / cols;
            int h = top + rows * tileH + (rows - 1) * gap + 16;
            if (_quickCard.Height != h) _quickCard.Height = h;
        }

        private void BuildBottomRow()
        {
            _bottomRow = new Panel { Height = 128, Width = 700, BackColor = P.Bg, Margin = new Padding(0, 0, 0, 14) };
            _bottomRow.Resize += delegate { LayoutBottom(); };
            Stack.Controls.Add(_bottomRow);

            _serviceCard = new CardPanel(P, 0);
            _bottomRow.Controls.Add(_serviceCard);
            Label sTitle = UiKit.Label("服务与维护", 11f, true, P.Text);
            sTitle.BackColor = P.Surface;
            sTitle.Location = new Point(18, 14);
            _serviceCard.Controls.Add(sTitle);
            Label sDesc = UiKit.Label("修改配色、候选样式或方案后，需要重新部署才会应用到输入法。", 9f, false, P.Muted);
            sDesc.BackColor = P.Surface;
            sDesc.Location = new Point(18, 38);
            _serviceCard.Controls.Add(sDesc);

            AccentButton redeploy = new AccentButton(P, "重新部署");
            redeploy.Location = new Point(18, 72);
            redeploy.Size = new Size(104, 32);
            redeploy.Click += delegate { RunBusy(Form, delegate { DeployNow(); }); };
            _serviceCard.Controls.Add(redeploy);

            GhostButton openInstall = new GhostButton(P, "打开程序目录");
            openInstall.Location = new Point(132, 72);
            openInstall.Size = new Size(122, 32);
            openInstall.Click += delegate { RimeBridge.OpenFolder(DataStore.InstallDir); };
            _serviceCard.Controls.Add(openInstall);

            GhostButton logs = new GhostButton(P, "打开日志目录");
            logs.Location = new Point(264, 72);
            logs.Size = new Size(122, 32);
            logs.Click += delegate { RimeBridge.OpenFolder(DataStore.LogsDir); };
            _serviceCard.Controls.Add(logs);

            _dataCard = new CardPanel(P, 0);
            _bottomRow.Controls.Add(_dataCard);
            Label dTitle = UiKit.Label("数据根目录", 11f, true, P.Text);
            dTitle.BackColor = P.Surface;
            dTitle.Location = new Point(18, 14);
            _dataCard.Controls.Add(dTitle);
            _pathBox = new OverviewPathBox(P, DataStore.Root);
            _pathBox.Location = new Point(18, 42);
            _pathBox.Size = new Size(200, 26);
            _dataCard.Controls.Add(_pathBox);
            GhostButton openRoot = new GhostButton(P, "打开数据根目录");
            openRoot.Location = new Point(18, 72);
            openRoot.Size = new Size(126, 32);
            openRoot.Click += delegate { RimeBridge.OpenFolder(DataStore.Root); };
            _dataCard.Controls.Add(openRoot);
            _dataCard.Resize += delegate
            {
                int pw = Math.Max(80, _dataCard.ClientSize.Width - 36);
                if (_pathBox.Width != pw) _pathBox.Width = pw;
            };
            LayoutBottom();
        }

        private void LayoutBottom()
        {
            if (_bottomRow == null || _serviceCard == null || _dataCard == null) return;
            int W = _bottomRow.ClientSize.Width;
            int gap = 12, cardH = 128;
            if (W < 820)
            {
                _serviceCard.Bounds = new Rectangle(0, 0, W, cardH);
                _dataCard.Bounds = new Rectangle(0, cardH + gap, W, cardH);
                int rowH = cardH * 2 + gap;
                if (_bottomRow.Height != rowH) _bottomRow.Height = rowH;
            }
            else
            {
                int sw = (int)Math.Round((W - gap) * 0.58);
                _serviceCard.Bounds = new Rectangle(0, 0, sw, cardH);
                _dataCard.Bounds = new Rectangle(sw + gap, 0, W - sw - gap, cardH);
                if (_bottomRow.Height != cardH) _bottomRow.Height = cardH;
            }
        }

        private void BuildHint()
        {
            OverviewHint hint = new OverviewHint(P, "第一次使用？运行「输入配置向导」，配置万象拼音、五笔或郑码；方案确认后才解压、写入并部署。", "打开向导 \u203A");
            hint.Width = 700;
            hint.Height = 28;
            hint.Margin = new Padding(0, 2, 0, 0);
            hint.LinkClick += delegate { Form.Navigate(2); };
            Stack.Controls.Add(hint);
        }
    }

    /// <summary>概览页的一列状态摘要：标题 + 主值 + 脚注 + 可选的右侧链接。</summary>
    internal sealed class OverviewStat : Control
    {
        private readonly Palette P;
        private readonly int _glyph;
        private readonly string _caption, _value, _foot, _link;
        private readonly Font _fCap, _fVal, _fFoot, _fLink, _fFolder;
        private string _folderName = "";
        private Rectangle _linkRect = Rectangle.Empty;
        private bool _hoverLink;

        public Color[] Swatches;
        public Color? StateDot;
        public bool DrawDivider;
        public bool ShowFolder;
        public Action LinkClick;

        public OverviewStat(Palette p, int glyph, string caption, string value, string foot, string link)
        {
            P = p;
            _glyph = glyph;
            _caption = caption ?? "";
            _value = value ?? "";
            _foot = foot ?? "";
            _link = link ?? "";
            _fCap = new Font("Microsoft YaHei UI", 9.5f);
            _fVal = new Font("Microsoft YaHei UI", 15.5f, FontStyle.Bold);
            _fFoot = new Font("Microsoft YaHei UI", 8.5f);
            _fLink = new Font("Microsoft YaHei UI", 8.5f);
            _fFolder = new Font("Microsoft YaHei UI", 8.3f);
            BackColor = p.Surface;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _fCap.Dispose(); _fVal.Dispose(); _fFoot.Dispose(); _fLink.Dispose(); _fFolder.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(P.Surface);
            int pad = 20;
            if (DrawDivider)
            {
                using (Pen pen = new Pen(P.Divider, 1f)) g.DrawLine(pen, Width - 1, 18, Width - 1, Height - 18);
            }
            OverviewGlyph.Draw(g, _glyph, new RectangleF(pad, 14, 16, 16), P.Muted);
            TextRenderer.DrawText(g, _caption, _fCap, new Point(pad + 22, 13), P.Muted, TextFormatFlags.NoPadding);

            int valueX = pad;
            float valueW = Width - pad * 2;
            if (StateDot.HasValue)
            {
                using (SolidBrush b = new SolidBrush(StateDot.Value)) g.FillEllipse(b, pad, 45, 9, 9);
                valueX = pad + 16;
                valueW -= 16;
            }
            using (StringFormat sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (SolidBrush b = new SolidBrush(P.Text))
                g.DrawString(_value, _fVal, b, new RectangleF(valueX, 34, valueW, 32), sf);

            int footY = 81;
            int footX = pad;
            if (Swatches != null && Swatches.Length > 0)
            {
                for (int i = 0; i < Swatches.Length; i++)
                {
                    using (SolidBrush sb = new SolidBrush(Swatches[i])) g.FillEllipse(sb, pad + i * 14, footY + 4, 10, 10);
                    using (Pen pen = new Pen(P.Border, 1f)) g.DrawEllipse(pen, pad + i * 14, footY + 4, 10, 10);
                }
                footX = pad + Swatches.Length * 14 + 4;
            }
            _linkRect = Rectangle.Empty;
            if (!string.IsNullOrEmpty(_link))
            {
                int linkW = TextRenderer.MeasureText(_link, _fLink, new Size(1000, 100), TextFormatFlags.NoPadding).Width;
                _linkRect = new Rectangle(Width - pad - linkW, footY - 3, linkW, 20);
                TextRenderer.DrawText(g, _link, _fLink, new Point(Width - pad - linkW, footY), P.Accent, TextFormatFlags.NoPadding);
            }
            int footW = Math.Max(20, (_linkRect.IsEmpty ? Width - pad : _linkRect.Left - 8) - footX);
            using (StringFormat sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (SolidBrush b = new SolidBrush(P.Muted))
                g.DrawString(_foot, _fFoot, b, new RectangleF(footX, footY - 1, footW, 20), sf);
            if (ShowFolder) DrawFolder(g, pad);
        }

        /// <summary>所属目录只保留 profile 目录的最后一段；空路径、盘符根或取不到名称时为“—”。</summary>
        public string FolderName
        {
            get { return _folderName; }
            set { _folderName = value ?? ""; Invalidate(); }
        }

        private void DrawFolder(Graphics g, int pad)
        {
            string text = "所属目录：" + (string.IsNullOrEmpty(_folderName) ? "—" : _folderName);
            Rectangle rect = new Rectangle(pad, 107, Math.Max(60, Width - pad * 2), 18);
            TextRenderer.DrawText(g, text, _fFolder, rect, P.Muted,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool h = !_linkRect.IsEmpty && _linkRect.Contains(e.Location);
            if (h != _hoverLink) { _hoverLink = h; Cursor = h ? Cursors.Hand : Cursors.Default; }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_hoverLink) { _hoverLink = false; Cursor = Cursors.Default; }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && !_linkRect.IsEmpty && _linkRect.Contains(e.Location) && LinkClick != null) LinkClick();
            base.OnMouseDown(e);
        }
    }

    /// <summary>常用设置磁贴：图标块 + 标题 + 说明 + 右侧箭头，整块可点击。</summary>
    internal sealed class OverviewTile : Control
    {
        private readonly Palette P;
        private readonly int _glyph;
        private readonly string _title, _sub;
        private readonly Font _fTitle, _fSub;
        private bool _hover;
        public Action ClickAction;

        public OverviewTile(Palette p, int glyph, string title, string sub, Action click)
        {
            P = p;
            _glyph = glyph;
            _title = title ?? "";
            _sub = sub ?? "";
            ClickAction = click;
            _fTitle = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
            _fSub = new Font("Microsoft YaHei UI", 8.5f);
            BackColor = p.Surface;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _fTitle.Dispose(); _fSub.Dispose(); }
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(P.Surface);
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            if (Width < 10 || Height < 10) return;
            UiKit.FillRound(g, _hover ? P.Selection : P.SurfaceAlt, r, 6);
            if (!_hover) UiKit.DrawRound(g, P.Border, r, 6, 1f);

            int box = 30;
            Rectangle ir = new Rectangle(12, (Height - box) / 2, box, box);
            UiKit.FillRound(g, _hover ? P.Surface : P.IconBg, ir, 5);
            OverviewGlyph.Draw(g, _glyph, new RectangleF(ir.X + 7, ir.Y + 7, 16, 16), P.Accent);

            int tx = 52;
            int tw = Math.Max(30, Width - tx - 26);
            TextRenderer.DrawText(g, _title, _fTitle, new Rectangle(tx, 9, tw, 22), P.Text, TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, _sub, _fSub, new Rectangle(tx, 31, tw, 20), P.Muted, TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            using (Pen pen = new Pen(P.Text3, 1.5f))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                int cy = Height / 2;
                g.DrawLines(pen, new Point[] { new Point(Width - 20, cy - 5), new Point(Width - 15, cy), new Point(Width - 20, cy + 5) });
            }
        }

        protected override void OnMouseEnter(EventArgs e) { if (!_hover) { _hover = true; Invalidate(); } base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { if (_hover) { _hover = false; Invalidate(); } base.OnMouseLeave(e); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location) && ClickAction != null) ClickAction();
            base.OnMouseUp(e);
        }
    }

    /// <summary>数据根目录的只读路径框。</summary>
    internal sealed class OverviewPathBox : Control
    {
        private readonly Palette P;
        private readonly string _text;
        private readonly Font _font;
        public OverviewPathBox(Palette p, string text)
        {
            P = p;
            _text = text ?? "";
            _font = new Font("Microsoft YaHei UI", 8.5f);
            BackColor = p.Surface;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        protected override void Dispose(bool disposing) { if (disposing) _font.Dispose(); base.Dispose(disposing); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(P.Surface);
            if (Width < 6 || Height < 6) return;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            UiKit.FillRound(g, P.SurfaceAlt, r, 5);
            UiKit.DrawRound(g, P.Border, r, 5, 1f);
            using (StringFormat sf = new StringFormat { Trimming = StringTrimming.EllipsisPath, FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center })
            using (SolidBrush b = new SolidBrush(P.Text))
                g.DrawString(_text, _font, b, new RectangleF(10, 0, Width - 20, Height), sf);
        }
    }

    /// <summary>概览页底部的一行提示 + 右侧链接。</summary>
    internal sealed class OverviewHint : Control
    {
        private readonly Palette P;
        private readonly string _text, _link;
        private readonly Font _f, _fLink;
        private Rectangle _linkRect = Rectangle.Empty;
        private bool _hover;
        public Action LinkClick;

        public OverviewHint(Palette p, string text, string link)
        {
            P = p;
            _text = text ?? "";
            _link = link ?? "";
            _f = new Font("Microsoft YaHei UI", 8.8f);
            _fLink = new Font("Microsoft YaHei UI", 8.8f);
            BackColor = p.Bg;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { _f.Dispose(); _fLink.Dispose(); }
            base.Dispose(disposing);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(P.Bg);
            int cy = Height / 2;
            using (SolidBrush b = new SolidBrush(P.Accent))
            {
                OverviewGlyph.Star(g, b, 12, cy, 6.5f);
                OverviewGlyph.Star(g, b, 5, cy - 6, 3f);
            }
            int linkW = TextRenderer.MeasureText(_link, _fLink, new Size(1000, 100), TextFormatFlags.NoPadding).Width;
            _linkRect = new Rectangle(Width - linkW - 4, cy - 10, linkW + 4, 20);
            TextRenderer.DrawText(g, _link, _fLink, new Point(Width - linkW - 4, cy - 8), P.Accent, TextFormatFlags.NoPadding);
            int tw = Math.Max(40, _linkRect.Left - 8 - 32);
            TextRenderer.DrawText(g, _text, _f, new Rectangle(32, 0, tw, Height), P.Muted, TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool h = _linkRect.Contains(e.Location);
            if (h != _hover) { _hover = h; Cursor = h ? Cursors.Hand : Cursors.Default; }
            base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e) { if (_hover) { _hover = false; Cursor = Cursors.Default; } base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _linkRect.Contains(e.Location) && LinkClick != null) LinkClick();
            base.OnMouseDown(e);
        }
    }

    /// <summary>概览页自绘的小图标（GDI+ 线性，不依赖图标字体码位）。</summary>
    internal static class OverviewGlyph
    {
        public static void Star(Graphics g, SolidBrush b, float cx, float cy, float r)
        {
            PointF[] p =
            {
                new PointF(cx, cy - r), new PointF(cx + r * 0.26f, cy - r * 0.26f), new PointF(cx + r, cy),
                new PointF(cx + r * 0.26f, cy + r * 0.26f), new PointF(cx, cy + r), new PointF(cx - r * 0.26f, cy + r * 0.26f),
                new PointF(cx - r, cy), new PointF(cx - r * 0.26f, cy - r * 0.26f)
            };
            g.FillPolygon(b, p);
        }

        public static void Draw(Graphics g, int kind, RectangleF box, Color color)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float x = box.X, y = box.Y, w = box.Width, h = box.Height;
            float sw = Math.Max(1.25f, w * 0.095f);
            using (Pen pen = new Pen(color, sw))
            using (SolidBrush b = new SolidBrush(color))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                switch (kind)
                {
                    case 0: // 滑杆（输入配置向导）
                        g.DrawLine(pen, x + w * 0.12f, y + h * 0.24f, x + w * 0.88f, y + h * 0.24f);
                        g.DrawLine(pen, x + w * 0.12f, y + h * 0.5f, x + w * 0.88f, y + h * 0.5f);
                        g.DrawLine(pen, x + w * 0.12f, y + h * 0.76f, x + w * 0.88f, y + h * 0.76f);
                        g.FillEllipse(b, x + w * 0.3f - 2.8f, y + h * 0.24f - 2.8f, 5.6f, 5.6f);
                        g.FillEllipse(b, x + w * 0.66f - 2.8f, y + h * 0.5f - 2.8f, 5.6f, 5.6f);
                        g.FillEllipse(b, x + w * 0.44f - 2.8f, y + h * 0.76f - 2.8f, 5.6f, 5.6f);
                        break;
                    case 1: // 调色盘（主题）
                        g.DrawEllipse(pen, x + w * 0.1f, y + h * 0.14f, w * 0.8f, h * 0.72f);
                        g.FillEllipse(b, x + w * 0.28f, y + h * 0.32f, w * 0.14f, w * 0.14f);
                        g.FillEllipse(b, x + w * 0.5f, y + h * 0.24f, w * 0.14f, w * 0.14f);
                        g.FillEllipse(b, x + w * 0.62f, y + h * 0.44f, w * 0.14f, w * 0.14f);
                        g.FillEllipse(b, x + w * 0.38f, y + h * 0.58f, w * 0.14f, w * 0.14f);
                        break;
                    case 2: // 候选窗（候选样式）
                        UiKit.DrawRound(g, color, new Rectangle((int)Math.Round(x + w * 0.08f), (int)Math.Round(y + h * 0.18f), (int)Math.Round(w * 0.84f), (int)Math.Round(h * 0.64f)), 3, sw);
                        g.DrawLine(pen, x + w * 0.22f, y + h * 0.4f, x + w * 0.54f, y + h * 0.4f);
                        g.DrawLine(pen, x + w * 0.22f, y + h * 0.6f, x + w * 0.7f, y + h * 0.6f);
                        break;
                    case 3: // 闪电（万象拼音）
                        g.DrawPolygon(pen, new PointF[]
                        {
                            new PointF(x + w * 0.56f, y + h * 0.06f), new PointF(x + w * 0.2f, y + h * 0.56f), new PointF(x + w * 0.46f, y + h * 0.56f),
                            new PointF(x + w * 0.4f, y + h * 0.94f), new PointF(x + w * 0.8f, y + h * 0.42f), new PointF(x + w * 0.52f, y + h * 0.42f)
                        });
                        break;
                    case 4: // 麦克风（语音输入）
                        UiKit.FillRound(g, color, new Rectangle((int)Math.Round(x + w * 0.35f), (int)Math.Round(y + h * 0.04f), (int)Math.Round(w * 0.3f), (int)Math.Round(h * 0.48f)), 4);
                        g.DrawArc(pen, x + w * 0.2f, y + h * 0.36f, w * 0.6f, h * 0.44f, 0, 180);
                        g.DrawLine(pen, x + w * 0.5f, y + h * 0.8f, x + w * 0.5f, y + h * 0.96f);
                        g.DrawLine(pen, x + w * 0.34f, y + h * 0.96f, x + w * 0.66f, y + h * 0.96f);
                        break;
                    case 5: // 星芒（AI 助手 / 提示）
                        Star(g, b, x + w * 0.42f, y + h * 0.58f, w * 0.32f);
                        Star(g, b, x + w * 0.8f, y + h * 0.2f, w * 0.17f);
                        break;
                    case 6: // 图层（当前输入方案）
                        g.DrawPolygon(pen, new PointF[]
                        {
                            new PointF(x + w * 0.5f, y + h * 0.1f), new PointF(x + w * 0.92f, y + h * 0.34f),
                            new PointF(x + w * 0.5f, y + h * 0.58f), new PointF(x + w * 0.08f, y + h * 0.34f)
                        });
                        g.DrawArc(pen, x + w * 0.08f, y + h * 0.44f, w * 0.84f, h * 0.36f, 15, 150);
                        g.DrawArc(pen, x + w * 0.08f, y + h * 0.62f, w * 0.84f, h * 0.32f, 15, 150);
                        break;
                    case 7: // 盾牌勾（服务）
                        using (GraphicsPath sh = new GraphicsPath())
                        {
                            sh.AddLines(new PointF[]
                            {
                                new PointF(x + w * 0.5f, y + h * 0.06f), new PointF(x + w * 0.88f, y + h * 0.2f), new PointF(x + w * 0.84f, y + h * 0.56f),
                                new PointF(x + w * 0.5f, y + h * 0.94f), new PointF(x + w * 0.16f, y + h * 0.56f), new PointF(x + w * 0.12f, y + h * 0.2f)
                            });
                            sh.CloseFigure();
                            g.DrawPath(pen, sh);
                        }
                        g.DrawLines(pen, new PointF[]
                        {
                            new PointF(x + w * 0.33f, y + h * 0.47f), new PointF(x + w * 0.46f, y + h * 0.62f), new PointF(x + w * 0.68f, y + h * 0.36f)
                        });
                        break;
                }
            }
        }
    }
}
