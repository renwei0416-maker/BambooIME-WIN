using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BambooIME
{
    public class Palette
    {
        public Color Accent, AccentHover, Sidebar, Bg, Surface, SurfaceAlt, Text, Muted, Border, Selection, OnAccent;

        public static Palette Load(string themeId, bool dark)
        {
            ThemeInfo theme = ThemeInfo.Find(themeId);
            if (theme == null) theme = ThemeInfo.DefaultBuiltin();
            Dictionary<string, object> ui = JsonUtil.Obj(theme.Raw, "ui");
            Dictionary<string, object> section = ui == null ? null : JsonUtil.Obj(ui, dark ? "dark" : "light");
            if (section == null && ui != null) section = JsonUtil.Obj(ui, dark ? "light" : "dark");
            Func<string, string, Color> pick = (key, fallback) =>
            {
                string value = JsonUtil.Str(section, key, "");
                try { return ColorTranslator.FromHtml(string.IsNullOrEmpty(value) ? fallback : value); }
                catch { return ColorTranslator.FromHtml(fallback); }
            };
            if (dark)
            {
                return new Palette
                {
                    Accent = pick("accent", "#7BC49A"), AccentHover = pick("accent_hover", "#96D4B0"),
                    Sidebar = pick("sidebar", "#121E18"), Bg = pick("bg", "#0F1814"), Surface = pick("surface", "#17251E"),
                    SurfaceAlt = pick("surface_alt", "#1D2E26"), Text = pick("text", "#E6F0E9"), Muted = pick("muted", "#98AC9F"),
                    Border = pick("border", "#2A3E33"), Selection = pick("selection", "#223B2E"), OnAccent = pick("on_accent", "#08140D")
                };
            }
            return new Palette
            {
                Accent = pick("accent", "#2E6A4F"), AccentHover = pick("accent_hover", "#245642"),
                Sidebar = pick("sidebar", "#E7EFE9"), Bg = pick("bg", "#F4F7F4"), Surface = pick("surface", "#FFFFFF"),
                SurfaceAlt = pick("surface_alt", "#ECF2ED"), Text = pick("text", "#17261E"), Muted = pick("muted", "#5F7166"),
                Border = pick("border", "#D9E3DC"), Selection = pick("selection", "#DDEBE1"), OnAccent = pick("on_accent", "#FFFFFF")
            };
        }
    }

    public class ThemeInfo
    {
        public string Id, Name, Description, Author, Version, DirectoryPath;
        public Dictionary<string, object> Raw;

        public Color Swatch(string mode, string key, string fallback)
        {
            Dictionary<string, object> ui = JsonUtil.Obj(Raw, "ui");
            Dictionary<string, object> section = ui == null ? null : JsonUtil.Obj(ui, mode);
            string value = JsonUtil.Str(section, key, "");
            try { return ColorTranslator.FromHtml(string.IsNullOrEmpty(value) ? fallback : value); }
            catch { return ColorTranslator.FromHtml(fallback); }
        }

        public string RimeName(string variant)
        {
            Dictionary<string, object> rime = JsonUtil.Obj(Raw, "rime");
            Dictionary<string, object> sec = rime == null ? null : JsonUtil.Obj(rime, variant);
            return JsonUtil.Str(sec, "name", Name + (variant == "dark" ? "（深）" : "（浅）"));
        }

        public static ThemeInfo DefaultBuiltin()
        {
            return new ThemeInfo { Id = "bamboo-jade", Name = "苍竹·晨露", Description = "", Author = "BambooIME", Version = "1.0.0", Raw = new Dictionary<string, object>() };
        }

        public static ThemeInfo Find(string id)
        {
            foreach (ThemeInfo t in LoadAll()) if (string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) return t;
            return null;
        }

        private static object NodeToObject(TYNode node)
        {
            if (node == null) return null;
            if (node.IsMap)
            {
                Dictionary<string, object> d = new Dictionary<string, object>();
                foreach (KeyValuePair<string, TYNode> kv in node.Items) d[kv.Key] = NodeToObject(kv.Value);
                return d;
            }
            if (node.IsList)
            {
                List<object> l = new List<object>();
                foreach (TYNode v in node.Seq) l.Add(NodeToObject(v));
                return l;
            }
            return node.Value ?? "";
        }

        private static Dictionary<string, object> NodeToDict(TYNode node)
        {
            return NodeToObject(node) as Dictionary<string, object> ?? new Dictionary<string, object>();
        }

        private static ThemeInfo FromPackageNode(string id, string file, TYNode node)
        {
            Dictionary<string, object> raw = NodeToDict(node);
            return new ThemeInfo
            {
                Id = id, DirectoryPath = Path.GetDirectoryName(file), Raw = raw,
                Name = JsonUtil.Str(raw, "name", id), Description = JsonUtil.Str(raw, "description", ""),
                Author = JsonUtil.Str(raw, "author", "BambooIME"), Version = JsonUtil.Str(raw, "version", "1.0.0")
            };
        }

        /// <summary>
        /// 读取设置中心界面调色板来源（Palette / Overview / Data 使用）：
        /// 1) 旧式 &lt;themes&gt;/&lt;id&gt;/theme.json（迁移后旧目录仍保留可读）；
        /// 2) 新式 themes 根目录平铺 YAML 主题包（优先 build\&lt;stem&gt;.yaml 编译产物，缺失时读 base + companion custom 合并结果）；
        /// 3) 默认包内 bamboo_themes 元数据的每个来源主题（bamboo-celadon / ink / jade / paper，旧 active_theme 仍可直接命中）。
        /// 注意：额外平铺主题的 preset_color_schemes 是配色方案，不作为独立 ThemeInfo 列出（主题包才是单位）。
        /// </summary>
        public static List<ThemeInfo> LoadAll()
        {
            List<ThemeInfo> list = new List<ThemeInfo>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!Directory.Exists(DataStore.ThemesDir)) Directory.CreateDirectory(DataStore.ThemesDir);
                foreach (string dir in Directory.GetDirectories(DataStore.ThemesDir))
                {
                    DirectoryInfo di = new DirectoryInfo(dir);
                    if (di.Name.StartsWith(".") || string.Equals(di.Name, "build", StringComparison.OrdinalIgnoreCase) || (di.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    string file = Path.Combine(dir, "theme.json");
                    if (!File.Exists(file)) continue;
                    try
                    {
                        Dictionary<string, object> raw = JsonUtil.Parse(File.ReadAllText(file));
                        ThemeInfo t = new ThemeInfo
                        {
                            Id = di.Name, DirectoryPath = dir, Raw = raw,
                            Name = JsonUtil.Str(raw, "name", di.Name), Description = JsonUtil.Str(raw, "description", ""),
                            Author = JsonUtil.Str(raw, "author", "未知作者"), Version = JsonUtil.Str(raw, "version", "1.0.0")
                        };
                        if (seen.Add(t.Id)) list.Add(t);
                    }
                    catch { }
                }
                foreach (string file in Directory.GetFiles(DataStore.ThemesDir))
                {
                    string name = Path.GetFileName(file);
                    if (name.StartsWith(".")) continue;
                    if (name.EndsWith(".custom.yaml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".custom.yml", StringComparison.OrdinalIgnoreCase)) continue;
                    bool yaml = name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".yml", StringComparison.OrdinalIgnoreCase);
                    if (!yaml) continue;
                    string stem = Path.GetFileNameWithoutExtension(name);
                    try
                    {
                        string build = Path.Combine(DataStore.ThemesDir, "build", stem + ".yaml");
                        string text = null;
                        if (File.Exists(build)) text = File.ReadAllText(build, System.Text.Encoding.UTF8);
                        else
                        {
                            ThemeSource src = new ThemeSource
                            {
                                FullPath = file, RelativePath = name, FileName = name,
                                CustomPath = Path.Combine(DataStore.ThemesDir, stem + ".custom.yaml"),
                                CustomRelativePath = stem + ".custom.yaml"
                            };
                            ThemeStudio.LoadSource(src);
                            if (src.Effective == null) continue;
                            text = TYaml.Emit(src.Effective);
                        }
                        TYNode node; string err;
                        if (!TYaml.TryParse(text, out node, out err) || node == null || !node.IsMap) continue;
                        ThemeInfo pkg = FromPackageNode(stem, file, node);
                        if (seen.Add(pkg.Id)) list.Add(pkg);
                        TYNode meta = node.Get("bamboo_themes");
                        if (meta != null && meta.IsMap)
                        {
                            foreach (KeyValuePair<string, TYNode> kv in meta.Items)
                            {
                                if (kv.Value == null || !kv.Value.IsMap || !seen.Add(kv.Key)) continue;
                                TYNode synth = kv.Value.Clone();
                                if (synth.Get("ui") == null)
                                {
                                    TYNode pui = node.Get("ui");
                                    if (pui != null && pui.IsMap) synth.Set("ui", pui.Clone());
                                }
                                Dictionary<string, object> raw = NodeToDict(synth);
                                list.Add(new ThemeInfo
                                {
                                    Id = kv.Key, DirectoryPath = Path.GetDirectoryName(file), Raw = raw,
                                    Name = JsonUtil.Str(raw, "name", kv.Key), Description = JsonUtil.Str(raw, "description", ""),
                                    Author = JsonUtil.Str(raw, "author", "BambooIME"), Version = JsonUtil.Str(raw, "version", "1.0.0")
                                });
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCulture));
            return list;
        }
    }

    public static class UiKit
    {
        public static Color Blend(Color a, Color b, double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = Math.Max(1, radius * 2);
            if (r.Width <= d || r.Height <= d) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, Color color, Rectangle r, int radius)
        {
            using (GraphicsPath p = RoundRect(r, radius)) using (SolidBrush b = new SolidBrush(color)) g.FillPath(b, p);
        }

        public static void DrawRound(Graphics g, Color color, Rectangle r, int radius, float width)
        {
            using (GraphicsPath p = RoundRect(r, radius)) using (Pen pen = new Pen(color, width)) g.DrawPath(pen, p);
        }

        public static Label Label(string text, float size, bool bold, Color color)
        {
            return new Label
            {
                Text = text, AutoSize = true, Font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
                ForeColor = color, BackColor = Color.Transparent, Margin = new Padding(0)
            };
        }
    }

    /// <summary>
    /// 设置中心侧栏：分区导航、Fluent 线性图标、主题色选中态。索引仍直接对应 MainForm 的页面。
    /// </summary>
    public class Sidebar : Control
    {
        public readonly string[] Items = { "概览", "方案管理", "输入配置向导", "主题", "候选样式", "万象设置", "数据与迁移", "更新与关于", "方案工具", "词库导入", "用户词管理", "状态条指示器", "扩展功能", "语音输入", "输入回退", "AI 助手", "快捷动作", "手写板", "剪贴板", "截图" };
        // Segoe MDL2 Assets：主页、列表、键盘、调色板、候选卡片、分支设置、数据库、同步、下载。
        // 每一项都必须有对应图标：数量少于 Items 会在 OnPaint 抛 IndexOutOfRangeException，整个侧栏画不出来。
        private static readonly string[] Glyphs = { "\uE80F", "\uE8FD", "\uE765", "\uE790", "\uE8A9", "\uE713", "\uE8F1", "\uE895", "\uE896", "\uE8A5", "\uE77B", "\uE8AB", "\uE71D", "\uE720", "\uE7A7", "\uE99A", "\uE945", "\uE70F", "\uE77F", "\uE722" };
        private static readonly string[] GroupTitles = { "工作台", "配置与外观", "数据与维护", "扩展功能" };
        // 词库导入（9）与用户词管理（10）是“数据与迁移”下的二级项；语音输入（13）、输入回退（14）、AI 助手（15）、快捷动作（16）、手写板（17）、剪贴板（18）、截图（19）是“扩展功能”下的二级项。
        private static readonly int[][] GroupItems = { new[] { 0, 1, 8 }, new[] { 2, 3, 4, 5, 11 }, new[] { 6, 9, 10, 7 }, new[] { 12, 13, 14, 15, 16, 17, 18, 19 } };
        private readonly Dictionary<int, Rectangle> _rows = new Dictionary<int, Rectangle>();
        private int _selected;
        private int _hover = -1;
        private readonly Palette _palette;
        private readonly bool _dark;
        private int _scrollY;
        private int _contentHeight;
        private bool _draggingThumb;
        private int _dragOffset;
        private bool _suppressClick;
        private static bool _wheelFilterInstalled;

        public event Action<int> SelectedIndexChanged;
        public int SelectedIndex { get { return _selected; } }
        public void SetSelected(int index) { _selected = index; EnsureVisible(index); Invalidate(); }

        private bool Compact { get { return Height < 750; } }
        private int RowHeight = 44;
        private int RowStep = 48;
        private int RowHeightCompact = 38;
        private int RowStepCompact = 42;
        private int GroupBarHeight = 32;
        private int GroupTitleStep = 40;
        private int GroupGap = 8;
        private int PillInset = 12;
        private int RowIconWidth = 42;
        private int RowTextOffset = 60;
        private const float SidebarFontParent = 11f;
        private const float SidebarFontChild = 10.5f;
        private const float SidebarFontGroup = 11f;
        private const float SidebarIconParent = 15.5f;
        private const float SidebarIconChild = 14.5f;
        private static bool IsChild(int index) { return index == 9 || index == 10 || index == 13 || index == 14 || index == 15 || index == 16 || index == 17 || index == 18 || index == 19; }
        // 导航区（可滚动部分）的上下边界：品牌区下方 98 起，底部版本信息上方 4px 止。
        private int NavTop { get { return 98; } }
        private int NavBottom { get { return Math.Max(NavTop, Height - 57 - 4); } }
        private int NavHeight { get { return Math.Max(1, NavBottom - NavTop); } }
        private int MaxScroll { get { return Math.Max(0, _contentHeight - NavHeight); } }

        /// <summary>
        /// 行高固定（矮窗口用紧凑行高），不再为了塞下所有分组而把行距压到看不清：
        /// 分组总高度超出导航区时由右侧细滚动条承载（滚轮 / 拖动滑块 / 点击轨道）。
        /// </summary>
        private void ComputeMetrics()
        {
            bool compact = Compact;
            RowHeight = compact ? RowHeightCompact : 44;
            RowStep = compact ? RowStepCompact : 48;
            GroupBarHeight = compact ? 30 : 32;
            GroupTitleStep = GroupBarHeight + (compact ? 6 : 8);
            GroupGap = compact ? 4 : 8;
            PillInset = compact ? 10 : 12;
            int sum = 0;
            for (int g = 0; g < GroupItems.Length; g++)
            {
                sum += GroupTitleStep + GroupItems[g].Length * RowStep + GroupGap;
            }
            _contentHeight = 8 + sum;
            if (_scrollY > MaxScroll) _scrollY = MaxScroll;
            if (_scrollY < 0) _scrollY = 0;
        }

        private Rectangle ScrollTrack()
        {
            return new Rectangle(Width - 12, NavTop + 2, 6, Math.Max(10, NavHeight - 4));
        }

        private Rectangle ScrollThumb()
        {
            Rectangle track = ScrollTrack();
            int thumbH = (int)Math.Round(track.Height * (double)NavHeight / Math.Max(1, _contentHeight));
            if (thumbH < 30) thumbH = 30;
            if (thumbH > track.Height) thumbH = track.Height;
            int span = Math.Max(0, track.Height - thumbH);
            int y = track.Y + (MaxScroll <= 0 ? 0 : (int)Math.Round(span * (double)_scrollY / MaxScroll));
            return new Rectangle(track.X, y, track.Width, thumbH);
        }

        /// <summary>调用方保证已 ComputeMetrics()（或先 LayoutRows()）。</summary>
        public bool ScrollByWheel(int delta)
        {
            if (delta == 0) return false;
            ComputeMetrics();
            if (MaxScroll <= 0) return false;
            int step = Math.Max(24, RowStep * 2);
            int lines = delta / 120;
            if (lines == 0) lines = delta > 0 ? 1 : -1;
            int next = _scrollY - lines * step;
            if (next < 0) next = 0;
            if (next > MaxScroll) next = MaxScroll;
            if (next != _scrollY)
            {
                _scrollY = next;
                _hover = -1;
                Cursor = Cursors.Default;
                Invalidate();
            }
            return true;
        }

        /// <summary>让当前选中项始终处在可见的导航区内（打开页 13–19 时自动滚到对应位置）。</summary>
        private void EnsureVisible(int index)
        {
            if (Height <= 0) return;
            LayoutRows();
            Rectangle r;
            if (!_rows.TryGetValue(index, out r)) return;
            int top = NavTop + 4;
            int bottom = Math.Max(top, NavBottom - 4);
            int target = _scrollY;
            if (r.Y < top) target = Math.Max(0, _scrollY - (top - r.Y));
            else if (r.Bottom > bottom) target = Math.Min(MaxScroll, _scrollY + (r.Bottom - bottom));
            if (target != _scrollY)
            {
                _scrollY = target;
                LayoutRows();
            }
        }

        public Sidebar(Palette palette)
        {
            _palette = palette;
            _dark = (palette.Bg.R + palette.Bg.G + palette.Bg.B) < 360;
            DoubleBuffered = true;
            Dock = DockStyle.Left;
            Width = 264;
            BackColor = palette.Sidebar;
            Font = new Font("Microsoft YaHei UI", 10f);
            Cursor = Cursors.Default;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            WheelFilter.Current = this;
            if (!_wheelFilterInstalled)
            {
                try { Application.AddMessageFilter(new WheelFilter()); _wheelFilterInstalled = true; }
                catch { }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (WheelFilter.Current == this) WheelFilter.Current = null;
            base.Dispose(disposing);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            EnsureVisible(_selected);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ComputeMetrics();
            if (_scrollY > MaxScroll) _scrollY = MaxScroll;
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (ScrollByWheel(e.Delta)) return;
            base.OnMouseWheel(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            ComputeMetrics();
            if (MaxScroll <= 0) return;
            Rectangle track = ScrollTrack();
            Rectangle thumb = ScrollThumb();
            if (thumb.Contains(e.Location))
            {
                _draggingThumb = true;
                _dragOffset = e.Y - thumb.Y;
                _suppressClick = true;
                Capture = true;
                return;
            }
            if (track.Contains(e.Location) && e.X >= track.X - 4)
            {
                int page = Math.Max(24, NavHeight - 40);
                int next = _scrollY + (e.Y < thumb.Y ? -page : page);
                if (next < 0) next = 0;
                if (next > MaxScroll) next = MaxScroll;
                if (next != _scrollY) { _scrollY = next; _hover = -1; Invalidate(); }
                _suppressClick = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_draggingThumb)
            {
                ComputeMetrics();
                Rectangle track = ScrollTrack();
                Rectangle thumb = ScrollThumb();
                int span = Math.Max(1, track.Height - thumb.Height);
                int y = e.Y - _dragOffset - track.Y;
                if (y < 0) y = 0;
                if (y > span) y = span;
                int next = MaxScroll <= 0 ? 0 : (int)Math.Round(span == 0 ? 0 : (double)y * MaxScroll / span);
                if (next != _scrollY) { _scrollY = next; Invalidate(); }
                return;
            }
            int h = Hit(e.X, e.Y);
            if (h != _hover) { _hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_draggingThumb)
            {
                _draggingThumb = false;
                Capture = false;
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = -1;
            if (!_draggingThumb) Cursor = Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (_suppressClick) { _suppressClick = false; return; }
            int h = Hit(e.X, e.Y);
            if (h >= 0)
            {
                _selected = h;
                Invalidate();
                if (SelectedIndexChanged != null) SelectedIndexChanged(h);
            }
        }

        /// <summary>鼠标在侧栏上滚轮即可滚动导航（焦点在右侧输入框里同样生效，不抢焦点）。</summary>
        private sealed class WheelFilter : IMessageFilter
        {
            public static Sidebar Current;
            private const int WM_MOUSEWHEEL = 0x020A;
            public bool PreFilterMessage(ref Message m)
            {
                if (m.Msg != WM_MOUSEWHEEL) return false;
                Sidebar bar = Current;
                if (bar == null || bar.IsDisposed || !bar.IsHandleCreated || !bar.Visible) return false;
                try
                {
                    Form form = bar.FindForm();
                    if (form == null || !form.Visible) return false;
                    Point pt = bar.PointToClient(Cursor.Position);
                    if (!bar.ClientRectangle.Contains(pt)) return false;
                    int delta = (short)((long)m.WParam >> 16);
                    bar.ScrollByWheel(delta);
                    return delta != 0;
                }
                catch { return false; }
            }
        }

        private void LayoutRows()
        {
            _rows.Clear();
            ComputeMetrics();
            int y = 106 - _scrollY;
            for (int g = 0; g < GroupItems.Length; g++)
            {
                y += GroupTitleStep;
                foreach (int i in GroupItems[g])
                {
                    _rows[i] = new Rectangle(14, y, Width - 28, RowHeight);
                    y += RowStep;
                }
                y += GroupGap;
            }
        }

        private int Hit(int x, int y)
        {
            if (x < 8 || x > Width - 8) return -1;
            if (y < NavTop || y >= NavBottom) return -1;
            foreach (KeyValuePair<int, Rectangle> kv in _rows)
                if (kv.Value.Contains(x, y)) return kv.Key;
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            LayoutRows();

            Color accent = _palette.Accent;
            Color ink = _palette.Text;
            Color muted = _palette.Muted;
            Color top = _palette.Sidebar;
            Color bottom = UiKit.Blend(_palette.Sidebar, _dark ? Color.Black : _palette.Accent, _dark ? 0.22 : 0.07);
            using (LinearGradientBrush bg = new LinearGradientBrush(new Rectangle(0, 0, Width + 1, Math.Max(2, Height + 1)), top, bottom, 72f)) g.FillRectangle(bg, ClientRectangle);

            // 柔和的竹色光晕，只在侧栏顶部形成层次，不干扰文字。
            using (SolidBrush halo = new SolidBrush(Color.FromArgb(_dark ? 24 : 16, accent))) g.FillEllipse(halo, Width - 108, -72, 190, 190);
            using (SolidBrush halo2 = new SolidBrush(Color.FromArgb(_dark ? 12 : 8, accent))) g.FillEllipse(halo2, -68, Height - 154, 186, 186);

            DrawBrand(g, accent, ink, muted);

            // 导航区单独裁剪：滚动时行不会盖住顶部品牌区和底部版本信息。
            Region oldClip = g.Clip;
            g.SetClip(new Rectangle(0, NavTop, Width, NavHeight), CombineMode.Replace);
            int y = 106 - _scrollY;
            for (int gi = 0; gi < GroupItems.Length; gi++)
            {
                // 分组标题：与顶级条目同字号，并加一条圆角底色带，便于快速分区定位。
                Color barFill = UiKit.Blend(top, accent, _dark ? 0.16 : 0.12);
                Color barLine = UiKit.Blend(barFill, accent, _dark ? 0.28 : 0.22);
                Rectangle bar = new Rectangle(14, y, Width - 28, GroupBarHeight);
                UiKit.FillRound(g, barFill, bar, 8);
                UiKit.DrawRound(g, barLine, bar, 8, 1f);
                using (Font gf = new Font("Microsoft YaHei UI", SidebarFontGroup, FontStyle.Bold))
                using (SolidBrush gb = new SolidBrush(UiKit.Blend(muted, ink, _dark ? 0.45 : 0.55)))
                using (StringFormat gs = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                {
                    g.DrawString(GroupTitles[gi], gf, gb, new RectangleF(bar.X + 10, bar.Y - 1, bar.Width - 20, bar.Height), gs);
                }
                y += GroupTitleStep;
                foreach (int i in GroupItems[gi])
                {
                    Rectangle r;
                    if (_rows.TryGetValue(i, out r)) DrawRow(g, r, i, accent, ink, muted, top);
                    y += RowStep;
                }
                y += GroupGap;
            }
            g.Clip = oldClip;

            DrawFooter(g, accent, muted);
            DrawScrollbar(g, accent, muted);
            using (Pen edge = new Pen(UiKit.Blend(top, _palette.Border, _dark ? 0.8 : 0.55))) g.DrawLine(edge, Width - 1, 0, Width - 1, Height);
        }

        private void DrawBrand(Graphics g, Color accent, Color ink, Color muted)
        {
            Rectangle tile = new Rectangle(22, 26, 44, 44);
            UiKit.FillRound(g, UiKit.Blend(_palette.Sidebar, accent, _dark ? 0.22 : 0.13), tile, 13);
            UiKit.DrawRound(g, UiKit.Blend(_palette.Sidebar, accent, _dark ? 0.32 : 0.22), tile, 13, 1f);
            bool drewIcon = false;
            try
            {
                string iconPath = Path.Combine(Application.StartupPath, "bamboo.ico");
                if (File.Exists(iconPath))
                {
                    using (Icon icon = new Icon(iconPath, 30, 30)) g.DrawIcon(icon, new Rectangle(29, 33, 30, 30));
                    drewIcon = true;
                }
            }
            catch { }
            if (!drewIcon)
            {
                using (Font bf = new Font("Microsoft YaHei UI", 17f, FontStyle.Bold))
                using (SolidBrush bb = new SolidBrush(accent))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("竹", bf, bb, tile, sf);
            }
            using (Font title = new Font("Microsoft YaHei UI", 16.5f, FontStyle.Bold))
            using (SolidBrush tb = new SolidBrush(ink)) g.DrawString("BambooIME", title, tb, 77, 24);
            using (Font sub = new Font("Microsoft YaHei UI", 8.7f))
            using (SolidBrush sb = new SolidBrush(muted)) g.DrawString("苍竹输入法", sub, sb, 79, 55);
            using (Pen line = new Pen(UiKit.Blend(_palette.Sidebar, accent, _dark ? 0.20 : 0.13), 1f)) g.DrawLine(line, 22, 92, Width - 22, 92);
        }

        private void DrawRow(Graphics g, Rectangle r, int index, Color accent, Color ink, Color muted, Color sidebar)
        {
            bool selected = index == _selected;
            bool hover = index == _hover && !selected;
            bool child = IsChild(index);
            Rectangle rr = child ? new Rectangle(r.X + 22, r.Y, r.Width - 22, r.Height) : r;
            if (selected)
            {
                UiKit.FillRound(g, UiKit.Blend(sidebar, accent, _dark ? 0.25 : 0.17), rr, 10);
                using (Pen border = new Pen(Color.FromArgb(_dark ? 90 : 66, accent), 1f)) UiKit.DrawRound(g, border.Color, new Rectangle(rr.X + 1, rr.Y + 1, rr.Width - 2, rr.Height - 2), 9, 1f);
                Rectangle pill = new Rectangle(rr.X, rr.Y + PillInset, 3, rr.Height - PillInset * 2);
                UiKit.FillRound(g, accent, pill, 2);
            }
            else if (hover) UiKit.FillRound(g, UiKit.Blend(sidebar, ink, _dark ? 0.08 : 0.06), rr, 10);

            Color iconColor = selected ? accent : UiKit.Blend(muted, ink, hover ? 0.45 : 0.12);
            using (Font iconFont = new Font("Segoe MDL2 Assets", child ? SidebarIconChild : SidebarIconParent))
            using (SolidBrush ib = new SolidBrush(iconColor))
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                Rectangle ir = new Rectangle(rr.X + 9, rr.Y, RowIconWidth, rr.Height);
                g.DrawString(Glyphs[index], iconFont, ib, ir, sf);
            }
            using (Font tf = new Font("Microsoft YaHei UI", child ? SidebarFontChild : SidebarFontParent, selected ? FontStyle.Bold : FontStyle.Regular))
            using (SolidBrush tb = new SolidBrush(selected ? ink : UiKit.Blend(muted, ink, 0.72)))
            using (StringFormat sf = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(Items[index], tf, tb, new RectangleF(rr.X + RowTextOffset, rr.Y - 1, rr.Width - RowTextOffset - 22, rr.Height), sf);
            if (selected)
                using (SolidBrush dot = new SolidBrush(accent)) g.FillEllipse(dot, rr.Right - 19, rr.Y + rr.Height / 2 - 3, 6, 6);
        }

        private void DrawFooter(Graphics g, Color accent, Color muted)
        {
            int y = Height - 57;
            using (Pen line = new Pen(UiKit.Blend(_palette.Sidebar, accent, _dark ? 0.2 : 0.14), 1f)) g.DrawLine(line, 22, y, Width - 22, y);
            using (SolidBrush dot = new SolidBrush(Color.FromArgb(_dark ? 200 : 160, accent))) g.FillEllipse(dot, 24, y + 20, 7, 7);
            using (Font f = new Font("Microsoft YaHei UI", 8.3f, FontStyle.Bold))
            using (SolidBrush b = new SolidBrush(UiKit.Blend(muted, _palette.Text, 0.35))) g.DrawString("BambooIME  0.0.2", f, b, 38, y + 13);
            using (Font f2 = new Font("Microsoft YaHei UI", 7.8f))
            using (SolidBrush b2 = new SolidBrush(muted)) g.DrawString("Windows 原生输入体验", f2, b2, 38, y + 31);
        }

        private void DrawScrollbar(Graphics g, Color accent, Color muted)
        {
            if (MaxScroll <= 0) return;
            Rectangle track = ScrollTrack();
            Rectangle thumb = ScrollThumb();
            using (SolidBrush tb = new SolidBrush(UiKit.Blend(_palette.Sidebar, _palette.Text, _dark ? 0.10 : 0.08)))
                UiKit.FillRound(g, tb.Color, track, 3);
            Color thumbColor = _draggingThumb ? accent : UiKit.Blend(muted, accent, 0.35);
            using (SolidBrush hb = new SolidBrush(thumbColor))
                UiKit.FillRound(g, hb.Color, thumb, 3);
        }
    }
}
