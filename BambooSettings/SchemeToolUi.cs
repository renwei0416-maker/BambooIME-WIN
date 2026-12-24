using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>Visual primitives used by the scheme tool workbench.</summary>
    internal enum SchemeButtonKind
    {
        Primary,
        Soft,
        Secondary,
        Ghost,
        Link
    }

    internal enum SchemeGlyph
    {
        None,
        Folder,
        Plus,
        Copy,
        ChevronDown,
        Edit,
        Trash,
        Check
    }

    internal static class SchemeUiKit
    {
        public const string UiFamily = "Microsoft YaHei UI";
        public const string MonoFamily = "Consolas";

        public static Color Mix(Color a, Color b, double t)
        {
            if (t < 0.0) t = 0.0;
            if (t > 1.0) t = 1.0;
            return Color.FromArgb(
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        public static bool IsDark(Palette p)
        {
            return (p.Bg.R + p.Bg.G + p.Bg.B) < 360;
        }

        public static Color Danger(Palette p)
        {
            return IsDark(p) ? Color.FromArgb(242, 154, 144) : Color.FromArgb(172, 62, 52);
        }

        public static Font MakeFont(float size, bool bold)
        {
            return new Font(UiFamily, size, bold ? FontStyle.Bold : FontStyle.Regular);
        }

        public static Font MakeMono(float size, bool bold)
        {
            return new Font(MonoFamily, size, bold ? FontStyle.Bold : FontStyle.Regular);
        }

        public static int MeasureText(Graphics g, string text, Font font)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return TextRenderer.MeasureText(g, text, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
        }

        public static int MeasureText(string text, Font font)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return TextRenderer.MeasureText(text, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
        }

        public static string EllipsizeMiddle(Graphics g, string text, Font font, int maxWidth)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (maxWidth <= 8) return "";
            if (MeasureText(g, text, font) <= maxWidth) return text;
            int n = text.Length;
            int lo = 1, hi = n - 1, best = 0;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                int head = Math.Max(1, mid / 3);
                int tail = mid - head;
                string candidate = text.Substring(0, head) + "…" + (tail > 0 ? text.Substring(n - tail) : "");
                if (MeasureText(g, candidate, font) <= maxWidth) { best = mid; lo = mid + 1; }
                else hi = mid - 1;
            }
            if (best <= 0) return "…";
            int h = Math.Max(1, best / 3);
            int t = best - h;
            if (t < 0) t = 0;
            if (h + t > n) { t = Math.Min(t, n - h); }
            while (true)
            {
                string result = text.Substring(0, h) + "…" + (t > 0 ? text.Substring(n - t) : "");
                if (MeasureText(g, result, font) <= maxWidth || (h <= 1 && t <= 0)) return result;
                if (t > 1) t--;
                else if (h > 1) h--;
                else return "…";
            }
        }

        public static List<string> WrapText(Graphics g, string text, Font font, int maxWidth, int maxLines)
        {
            List<string> lines = new List<string>();
            if (string.IsNullOrEmpty(text) || maxWidth < 24 || maxLines <= 0) return lines;
            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] paragraphs = normalized.Split('\n');
            foreach (string paragraph in paragraphs)
            {
                if (lines.Count >= maxLines) break;
                if (paragraph.Length == 0) { lines.Add(""); continue; }
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < paragraph.Length; i++)
                {
                    char ch = paragraph[i];
                    sb.Append(ch);
                    if (MeasureText(g, sb.ToString(), font) > maxWidth && sb.Length > 1)
                    {
                        sb.Length = sb.Length - 1;
                        lines.Add(sb.ToString());
                        sb.Length = 0;
                        if (lines.Count >= maxLines) break;
                        if (ch == ' ') continue;
                        sb.Append(ch);
                    }
                }
                if (lines.Count < maxLines && sb.Length > 0) lines.Add(sb.ToString());
            }
            if (lines.Count > maxLines) lines.RemoveRange(maxLines, lines.Count - maxLines);
            return lines;
        }

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
            if (d <= 1f) { path.AddRectangle(r); return path; }
            path.AddArc(r.X, r.Y, d, d, 180f, 90f);
            path.AddArc(r.Right - d, r.Y, d, d, 270f, 90f);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0f, 90f);
            path.AddArc(r.X, r.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        public static void FillRound(Graphics g, Color color, RectangleF rect, float radius)
        {
            if (rect.Width <= 0f || rect.Height <= 0f) return;
            using (GraphicsPath path = RoundRect(rect, radius))
            using (SolidBrush brush = new SolidBrush(color))
            {
                g.FillPath(brush, path);
            }
        }

        public static void DrawRound(Graphics g, Color color, RectangleF rect, float radius, float width)
        {
            if (rect.Width <= 0f || rect.Height <= 0f) return;
            RectangleF inset = RectangleF.Inflate(rect, -width / 2f, -width / 2f);
            if (inset.Width <= 0f || inset.Height <= 0f) return;
            using (GraphicsPath path = RoundRect(inset, Math.Max(0.5f, radius - width / 2f)))
            using (Pen pen = new Pen(color, width))
            {
                g.DrawPath(pen, path);
            }
        }

        private static PointF At(float ox, float oy, float s, float x, float y)
        {
            return new PointF(ox + x * s, oy + y * s);
        }

        public static void DrawGlyph(Graphics g, SchemeGlyph glyph, RectangleF box, Color color, float stroke)
        {
            if (glyph == SchemeGlyph.None) return;
            float s = Math.Min(box.Width, box.Height) / 16f;
            float ox = box.X + (box.Width - 16f * s) / 2f;
            float oy = box.Y + (box.Height - 16f * s) / 2f;
            using (Pen pen = new Pen(color, Math.Max(1f, stroke)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                switch (glyph)
                {
                    case SchemeGlyph.Folder:
                        g.DrawPolygon(pen, new PointF[]
                        {
                            At(ox, oy, s, 1.7f, 12.6f), At(ox, oy, s, 1.7f, 4.2f), At(ox, oy, s, 5.3f, 4.2f),
                            At(ox, oy, s, 7.2f, 6.1f), At(ox, oy, s, 14.3f, 6.1f), At(ox, oy, s, 14.3f, 12.6f)
                        });
                        break;
                    case SchemeGlyph.Plus:
                        g.DrawLine(pen, At(ox, oy, s, 8f, 3.9f), At(ox, oy, s, 8f, 12.1f));
                        g.DrawLine(pen, At(ox, oy, s, 3.9f, 8f), At(ox, oy, s, 12.1f, 8f));
                        break;
                    case SchemeGlyph.Copy:
                        g.DrawRectangle(pen, ox + 5.9f * s, oy + 5.7f * s, 7.4f * s, 7.4f * s);
                        g.DrawLines(pen, new PointF[] { At(ox, oy, s, 3.1f, 10.4f), At(ox, oy, s, 3.1f, 3.2f), At(ox, oy, s, 10.3f, 3.2f) });
                        break;
                    case SchemeGlyph.ChevronDown:
                        g.DrawLines(pen, new PointF[] { At(ox, oy, s, 4.2f, 6.4f), At(ox, oy, s, 8f, 10.2f), At(ox, oy, s, 11.8f, 6.4f) });
                        break;
                    case SchemeGlyph.Edit:
                        g.DrawPolygon(pen, new PointF[]
                        {
                            At(ox, oy, s, 2.8f, 13.2f), At(ox, oy, s, 4.2f, 9.4f), At(ox, oy, s, 11.0f, 2.6f),
                            At(ox, oy, s, 13.4f, 5.0f), At(ox, oy, s, 6.6f, 11.8f)
                        });
                        g.DrawLine(pen, At(ox, oy, s, 9.4f, 4.2f), At(ox, oy, s, 11.8f, 6.6f));
                        break;
                    case SchemeGlyph.Trash:
                        g.DrawLine(pen, At(ox, oy, s, 2.9f, 4.9f), At(ox, oy, s, 13.1f, 4.9f));
                        g.DrawLines(pen, new PointF[] { At(ox, oy, s, 5.9f, 4.9f), At(ox, oy, s, 5.9f, 2.8f), At(ox, oy, s, 10.1f, 2.8f), At(ox, oy, s, 10.1f, 4.9f) });
                        g.DrawLines(pen, new PointF[] { At(ox, oy, s, 4.3f, 5.1f), At(ox, oy, s, 5.1f, 13.2f), At(ox, oy, s, 10.9f, 13.2f), At(ox, oy, s, 11.7f, 5.1f) });
                        g.DrawLine(pen, At(ox, oy, s, 6.7f, 7.6f), At(ox, oy, s, 6.9f, 10.9f));
                        g.DrawLine(pen, At(ox, oy, s, 9.3f, 7.6f), At(ox, oy, s, 9.1f, 10.9f));
                        break;
                    case SchemeGlyph.Check:
                        g.DrawLines(pen, new PointF[] { At(ox, oy, s, 3.6f, 8.2f), At(ox, oy, s, 6.8f, 11.3f), At(ox, oy, s, 12.4f, 4.9f) });
                        break;
                }
            }
        }
    }

    /// <summary>A flat, owner-drawn button that follows the app palette.</summary>
    internal sealed class SchemeRoundButton : Button
    {
        private readonly Palette _p;
        private SchemeButtonKind _kind;
        private SchemeGlyph _glyph;
        private bool _hover;
        private bool _pressed;
        public ContentAlignment Align = ContentAlignment.MiddleCenter;
        public int PadX = 10;

        public SchemeRoundButton(Palette p, string text, SchemeButtonKind kind, SchemeGlyph glyph)
        {
            _p = p;
            _kind = kind;
            _glyph = glyph;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = p.Surface;
            ForeColor = p.Text;
            UseVisualStyleBackColor = false;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Text = text;
            TabStop = true;
            ApplyFont();
            Cursor = Cursors.Hand;
            Size = new Size(96, 34);
            AccessibleRole = AccessibleRole.PushButton;
        }

        private void ApplyFont()
        {
            float size = (_kind == SchemeButtonKind.Primary || _kind == SchemeButtonKind.Soft) ? 9.5f : (_kind == SchemeButtonKind.Link ? 8.6f : 9f);
            bool bold = _kind == SchemeButtonKind.Primary || _kind == SchemeButtonKind.Soft;
            Font = new Font(SchemeUiKit.UiFamily, size, bold ? FontStyle.Bold : FontStyle.Regular);
        }

        public void SetKind(SchemeButtonKind kind)
        {
            if (_kind == kind) return;
            _kind = kind;
            ApplyFont();
            FitText();
            Invalidate();
        }

        public void SetGlyph(SchemeGlyph glyph)
        {
            if (_glyph == glyph) return;
            _glyph = glyph;
            FitText();
            Invalidate();
        }

        /// <summary>
        /// 自绘按钮文字完整显示所需的最小宽度：“左右留白 + 图标(16) + 间距(6) + 文字实测宽 + 2px 绘制余量 + 4px 安全余量”。
        /// 与 OnPaint 的排版算法一一对应（MeasureText：NoPadding | SingleLine | NoPrefix）。
        /// </summary>
        public int NeededWidth()
        {
            string text = Text ?? "";
            if (text.Length == 0) return PadX * 2 + 8;
            Size ts = TextRenderer.MeasureText(text, Font, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            int content = (int)Math.Ceiling((double)ts.Width) + 2;
            if (_glyph != SchemeGlyph.None) content += 16 + 6;
            return PadX * 2 + content + 4;
        }

        private void FitText()
        {
            int need = NeededWidth();
            if (Width < need) Width = need;
        }

        protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
        {
            if ((specified & BoundsSpecified.Width) != 0)
            {
                int need = NeededWidth();
                if (width < need) width = need;
            }
            base.SetBoundsCore(x, y, width, height, specified);
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            FitText();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            FitText();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (SolidBrush bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);

            bool en = Enabled;
            bool hov = _hover && en;
            bool dn = _pressed && en;
            Color fill = Color.FromArgb(0, 0, 0, 0);
            Color border = Color.FromArgb(0, 0, 0, 0);
            Color fore;
            switch (_kind)
            {
                case SchemeButtonKind.Primary:
                    if (!en) { fill = SchemeUiKit.Mix(_p.SurfaceAlt, _p.Border, 0.4); fore = _p.Muted; }
                    else { fill = dn ? SchemeUiKit.Mix(_p.Accent, _p.Text, 0.16) : (hov ? _p.AccentHover : _p.Accent); fore = _p.OnAccent; }
                    break;
                case SchemeButtonKind.Soft:
                    if (!en)
                    {
                        fill = SchemeUiKit.Mix(_p.SurfaceAlt, _p.Surface, 0.3);
                        border = SchemeUiKit.Mix(_p.Border, _p.Surface, 0.35);
                        fore = _p.Muted;
                    }
                    else
                    {
                        fill = dn ? SchemeUiKit.Mix(_p.Selection, _p.Accent, 0.22) : (hov ? SchemeUiKit.Mix(_p.Selection, _p.Accent, 0.12) : _p.Selection);
                        border = SchemeUiKit.Mix(_p.Selection, _p.Accent, 0.30);
                        fore = _p.Accent;
                    }
                    break;
                case SchemeButtonKind.Secondary:
                    fill = (hov || dn) ? _p.SurfaceAlt : _p.Surface;
                    border = en ? ((hov || Focused) ? SchemeUiKit.Mix(_p.Border, _p.Accent, 0.55) : _p.Border) : SchemeUiKit.Mix(_p.Border, _p.Surface, 0.3);
                    fore = en ? _p.Text : _p.Muted;
                    break;
                case SchemeButtonKind.Ghost:
                    if (!en) fore = _p.Muted;
                    else
                    {
                        fore = _p.Text;
                        if (dn) fill = SchemeUiKit.Mix(_p.SurfaceAlt, _p.Border, 0.35);
                        else if (hov) fill = _p.SurfaceAlt;
                        if (Focused && ShowFocusCues) border = SchemeUiKit.Mix(_p.Border, _p.Accent, 0.55);
                    }
                    break;
                default:
                    if (!en) fore = _p.Muted;
                    else
                    {
                        fore = _p.Accent;
                        if (dn) fill = SchemeUiKit.Mix(_p.SurfaceAlt, _p.Border, 0.3);
                        else if (hov) fill = SchemeUiKit.Mix(_p.Surface, _p.SurfaceAlt, 0.7);
                    }
                    break;
            }

            float radius = _kind == SchemeButtonKind.Link ? 6f : 9f;
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            if (fill.A > 0) SchemeUiKit.FillRound(g, fill, r, radius);
            if (border.A > 0) SchemeUiKit.DrawRound(g, border, r, radius, 1f);

            if (Focused && ShowFocusCues && en && (_kind == SchemeButtonKind.Primary || _kind == SchemeButtonKind.Soft || _kind == SchemeButtonKind.Secondary))
            {
                RectangleF fr = RectangleF.Inflate(r, -2f, -2f);
                SchemeUiKit.DrawRound(g, SchemeUiKit.Mix(fore, fill.A > 0 ? fill : BackColor, 0.42), fr, Math.Max(2f, radius - 1.5f), 1f);
            }

            string text = Text ?? "";
            Size textSize = TextRenderer.MeasureText(g, text, Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            float iconW = _glyph == SchemeGlyph.None ? 0f : 16f;
            float gap = iconW > 0f ? 6f : 0f;
            float contentW = iconW + gap + textSize.Width;
            float startX;
            if (Align == ContentAlignment.MiddleLeft || Align == ContentAlignment.TopLeft || Align == ContentAlignment.BottomLeft) startX = PadX;
            else if (Align == ContentAlignment.MiddleRight || Align == ContentAlignment.TopRight || Align == ContentAlignment.BottomRight) startX = Width - PadX - contentW;
            else startX = (Width - contentW) / 2f;
            if (startX + iconW > Width - 4f && iconW > 0f) { iconW = 0f; gap = 0f; contentW = textSize.Width; startX = Math.Max(2f, (Width - contentW) / 2f); }
            if (startX < 2f) startX = 2f;

            if (iconW > 0f)
            {
                SchemeUiKit.DrawGlyph(g, _glyph, new RectangleF(startX, (Height - 16f) / 2f, 16f, 16f), fore, 1.5f);
            }
            Rectangle tr = new Rectangle((int)Math.Round(startX + iconW + gap), 0, (int)Math.Ceiling((double)textSize.Width) + 2, Height);
            TextRenderer.DrawText(g, text, Font, tr, fore, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; _pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_pressed) { _pressed = false; Invalidate(); }
        }
        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            _hover = false;
            _pressed = false;
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    }

    /// <summary>Segmented selector with per-item enablement (used for the update method).</summary>
    internal sealed class SchemeSegmented : Control
    {
        private readonly Palette _p;
        private string[] _items = new string[0];
        private bool[] _enabled = new bool[0];
        private int _selected = -1;
        private int _hover = -1;
        private readonly Font _font;
        private readonly Font _bold;

        public event EventHandler SelectedIndexChanged;

        public SchemeSegmented(Palette p)
        {
            _p = p;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = p.Surface;
            ForeColor = p.Text;
            _font = SchemeUiKit.MakeFont(9f, false);
            _bold = SchemeUiKit.MakeFont(9f, true);
            TabStop = true;
            Height = 30;
            Cursor = Cursors.Default;
            AccessibleName = "更新方式";
        }

        public void SetItems(string[] items, int selected)
        {
            _items = items ?? new string[0];
            _enabled = new bool[_items.Length];
            for (int i = 0; i < _enabled.Length; i++) _enabled[i] = true;
            _selected = (selected >= 0 && selected < _items.Length) ? selected : (_items.Length > 0 ? 0 : -1);
            _hover = -1;
            Invalidate();
        }

        public int SelectedIndex
        {
            get { return _selected; }
            set
            {
                if (value < -1 || value >= _items.Length) return;
                if (value >= 0 && !_enabled[value]) return;
                SetSelected(value, true);
            }
        }

        public bool IsItemEnabled(int index)
        {
            return index >= 0 && index < _enabled.Length && _enabled[index];
        }

        public void SetItemEnabled(int index, bool enabled)
        {
            if (index < 0 || index >= _enabled.Length || _enabled[index] == enabled) return;
            _enabled[index] = enabled;
            if (!enabled && _hover == index) _hover = -1;
            Invalidate();
        }

        public void SetSelectedIndexSilent(int index)
        {
            if (index < -1 || index >= _items.Length) return;
            if (_selected == index) return;
            _selected = index;
            Invalidate();
        }

        private void SetSelected(int index, bool raise)
        {
            if (index == _selected) return;
            _selected = index;
            Invalidate();
            if (raise && SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
        }

        private int HitTest(int x)
        {
            int n = _items.Length;
            if (n <= 0) return -1;
            int left = 3, usable = Width - 6;
            if (usable <= 0 || x < left || x >= left + usable) return -1;
            int idx = (int)((long)(x - left) * n / usable);
            if (idx < 0) idx = 0;
            if (idx >= n) idx = n - 1;
            return idx;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (SolidBrush bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);
            if (_items.Length == 0) return;

            RectangleF track = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            SchemeUiKit.FillRound(g, _p.SurfaceAlt, track, 9f);
            SchemeUiKit.DrawRound(g, SchemeUiKit.Mix(_p.SurfaceAlt, _p.Border, 0.55), track, 9f, 1f);

            int n = _items.Length;
            float left = 3f, usable = Width - 6f, segW = usable / n;
            for (int i = 0; i < n; i++)
            {
                RectangleF sr = new RectangleF(left + i * segW, 3f, segW, Height - 6f);
                bool itemOn = Enabled && _enabled[i];
                bool sel = i == _selected;
                if (sel)
                {
                    SchemeUiKit.FillRound(g, itemOn ? _p.Surface : SchemeUiKit.Mix(_p.Surface, _p.SurfaceAlt, 0.3), sr, 7f);
                    SchemeUiKit.DrawRound(g, itemOn ? SchemeUiKit.Mix(_p.Border, _p.Accent, 0.45) : _p.Border, sr, 7f, 1f);
                }
                else if (itemOn && i == _hover)
                {
                    SchemeUiKit.FillRound(g, SchemeUiKit.Mix(_p.Surface, _p.SurfaceAlt, 0.5), sr, 7f);
                }
                Color fore = !Enabled ? _p.Muted : (itemOn ? (sel ? _p.Accent : _p.Text) : _p.Muted);
                Font f = (sel && itemOn) ? _bold : _font;
                Rectangle tr = new Rectangle((int)Math.Round(sr.X) + 2, (int)Math.Round(sr.Y), (int)Math.Round(sr.Width) - 4, (int)Math.Round(sr.Height));
                TextRenderer.DrawText(g, _items[i], f, tr, fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            if (Focused && ShowFocusCues && Enabled && _selected >= 0)
            {
                RectangleF fr = new RectangleF(left + _selected * segW + 1.5f, 4.5f, segW - 3f, Height - 9f);
                SchemeUiKit.DrawRound(g, SchemeUiKit.Mix(_p.Accent, _p.Surface, 0.35), fr, 6f, 1f);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = HitTest(e.X);
            bool ok = idx >= 0 && Enabled && _enabled[idx];
            int target = ok ? idx : -1;
            if (_hover != target) { _hover = target; Invalidate(); }
            Cursor = ok ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover != -1) { _hover = -1; Invalidate(); }
            Cursor = Cursors.Default;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !Enabled) return;
            Focus();
            int idx = HitTest(e.X);
            if (idx >= 0 && _enabled[idx]) SetSelected(idx, true);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            _hover = -1;
            Cursor = Cursors.Default;
            Invalidate();
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys code = keyData & Keys.KeyCode;
            if (code == Keys.Left || code == Keys.Right || code == Keys.Up || code == Keys.Down || code == Keys.Home || code == Keys.End) return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!Enabled || _items.Length == 0) return;
            int n = _items.Length;
            int current = _selected < 0 ? 0 : _selected;
            int next = -1;
            if (e.KeyCode == Keys.Home)
            {
                for (int i = 0; i < n; i++) if (_enabled[i]) { next = i; break; }
            }
            else if (e.KeyCode == Keys.End)
            {
                for (int i = n - 1; i >= 0; i--) if (_enabled[i]) { next = i; break; }
            }
            else if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Up || e.KeyCode == Keys.Right || e.KeyCode == Keys.Down)
            {
                int dir = (e.KeyCode == Keys.Left || e.KeyCode == Keys.Up) ? -1 : 1;
                for (int step = 1; step <= n; step++)
                {
                    int idx = ((current + dir * step) % n + n) % n;
                    if (_enabled[idx]) { next = idx; break; }
                }
            }
            else return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            if (next >= 0) SetSelected(next, true);
        }
    }

    /// <summary>Small status pill (source kind, release availability, ...).</summary>
    internal sealed class SchemeBadge : Control
    {
        private readonly Palette _p;
        private Color _fore = Color.Gray;
        private Color _fill = Color.White;

        public SchemeBadge(Palette p)
        {
            _p = p;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = p.Surface;
            Font = SchemeUiKit.MakeFont(7.8f, true);
            Height = 20;
            Width = 40;
            TabStop = false;
            Visible = false;
        }

        public void Set(string text, Color fore, Color fill)
        {
            bool empty = string.IsNullOrEmpty(text);
            Text = empty ? "" : text;
            _fore = fore;
            _fill = fill;
            int w = empty ? 0 : SchemeUiKit.MeasureText(text, Font) + 16;
            if (Width != w) Width = w;
            if (Height != 20) Height = 20;
            if (Visible == empty) Visible = !empty;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);
            if (string.IsNullOrEmpty(Text)) return;
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            SchemeUiKit.FillRound(g, _fill, r, Height / 2f);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, Width, Height), _fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>Single-line label that elides long paths in the middle and paints a soft pill.</summary>
    internal sealed class SchemeElidedLabel : Control
    {
        private readonly Palette _p;
        public string Placeholder = "尚未选择文件夹";
        public Color FillColor;
        public Color OutlineColor;

        public SchemeElidedLabel(Palette p)
        {
            _p = p;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = p.Surface;
            FillColor = p.SurfaceAlt;
            OutlineColor = SchemeUiKit.Mix(p.SurfaceAlt, p.Border, 0.6);
            Font = new Font(SchemeUiKit.MonoFamily, 9f, FontStyle.Regular);
            Height = 26;
            TabStop = false;
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            SchemeUiKit.FillRound(g, FillColor, r, 7f);
            SchemeUiKit.DrawRound(g, OutlineColor, r, 7f, 1f);
            bool empty = string.IsNullOrEmpty(Text);
            string source = empty ? Placeholder : Text;
            string shown = SchemeUiKit.EllipsizeMiddle(g, source, Font, Width - 20);
            Color fore = empty ? _p.Muted : _p.Text;
            TextRenderer.DrawText(g, shown, Font, new Rectangle(10, 0, Width - 20, Height), fore, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>Status line with a leading dot (ok / idle / error), used under the target picker.</summary>
    internal sealed class SchemeStatusLine : Control
    {
        private readonly Palette _p;
        private Color _dot;
        public Color DotColor { get { return _dot; } }

        public SchemeStatusLine(Palette p)
        {
            _p = p;
            _dot = p.Muted;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = p.Surface;
            ForeColor = p.Muted;
            Font = SchemeUiKit.MakeFont(8.5f, false);
            Height = 20;
            TabStop = false;
        }

        public void Set(string text, Color dotColor, Color textColor)
        {
            _dot = dotColor;
            ForeColor = textColor;
            Text = text ?? "";
            AccessibleName = Text;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);
            using (SolidBrush dot = new SolidBrush(_dot)) g.FillEllipse(dot, 3f, (Height - 6f) / 2f, 6f, 6f);
            TextRenderer.DrawText(g, Text ?? "", Font, new Rectangle(15, 0, Math.Max(0, Width - 15), Height), ForeColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>Thin progress track: indeterminate sliding pill while busy, determinate fill otherwise.</summary>
    internal sealed class SchemeProgressBar : Control
    {
        private readonly Palette _p;
        private readonly Timer _timer;
        private double _value;
        private bool _indeterminate;
        private int _offset;

        public SchemeProgressBar(Palette p)
        {
            _p = p;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = p.Surface;
            Height = 5;
            TabStop = false;
            _timer = new Timer();
            _timer.Interval = 33;
            _timer.Tick += delegate
            {
                _offset = (_offset + 9) % 100000;
                if (Visible && _indeterminate) Invalidate();
            };
        }

        public bool Busy { get { return _indeterminate; } }

        public void SetIdle()
        {
            _timer.Stop();
            _indeterminate = false;
            _value = 0.0;
            Invalidate();
        }

        public void StartBusy()
        {
            _indeterminate = true;
            _value = 0.0;
            if (!_timer.Enabled) _timer.Start();
            Invalidate();
        }

        public void SetValue(double value)
        {
            _timer.Stop();
            _indeterminate = false;
            if (value < 0.0) value = 0.0;
            if (value > 1.0) value = 1.0;
            _value = value;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);
            if (Width < 8 || Height < 2) return;
            RectangleF track = new RectangleF(0f, (Height - 5f) / 2f, Width, 5f);
            SchemeUiKit.FillRound(g, _p.SurfaceAlt, track, 2.5f);
            if (_indeterminate)
            {
                float pill = Math.Max(26f, Width * 0.28f);
                float span = Width + pill;
                float x = -pill + ((_offset * 7) % (int)Math.Max(1f, span));
                using (GraphicsPath clip = SchemeUiKit.RoundRect(track, 2.5f))
                {
                    GraphicsState state = g.Save();
                    g.SetClip(clip, CombineMode.Intersect);
                    SchemeUiKit.FillRound(g, _p.Accent, new RectangleF(x, track.Y, pill, track.Height), 2.5f);
                    g.Restore(state);
                }
            }
            else if (_value > 0.0)
            {
                double w = Width * _value;
                if (w > 0.5) SchemeUiKit.FillRound(g, _p.Accent, new RectangleF(0f, track.Y, (float)w, track.Height), 2.5f);
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible) { _offset = 0; Invalidate(); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Stop();
                _timer.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Grouped, scrollable source list with selectable rows and inline edit/remove for custom entries.</summary>
    internal sealed class SchemeSourceList : Control
    {
        private enum RowKind { Header, Item, Note }

        private sealed class Row
        {
            public RowKind Kind;
            public WorkspaceSourceOption Source;
            public string Text;
            public int Count;
            public Rectangle Bounds;
            public Rectangle EditBounds;
            public Rectangle RemoveBounds;
        }

        private readonly Palette _p;
        private readonly List<WorkspaceSourceOption> _all = new List<WorkspaceSourceOption>();
        private readonly List<Row> _rows = new List<Row>();
        private string _selectedId = "";
        private string _hoverKey = "";
        private int _scroll;
        private int _contentHeight;
        private int _editW;
        private int _removeW;
        private const int HeaderHeight = 28;
        private const int ItemHeight = 50;
        private const int ItemAdvance = 54;
        private const int NoteHeight = 36;
        private readonly Font _nameFont;
        private readonly Font _subFont;
        private readonly Font _headerFont;
        private readonly Font _linkFont;
        private readonly Font _avatarFont;

        public ToolTip Tip;
        public event EventHandler SelectionChanged;
        public event Action<WorkspaceSourceOption> EditRequested;
        public event Action<WorkspaceSourceOption> RemoveRequested;

        public SchemeSourceList(Palette p)
        {
            _p = p;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = p.Surface;
            TabStop = true;
            Cursor = Cursors.Default;
            _nameFont = SchemeUiKit.MakeFont(9.5f, true);
            _subFont = SchemeUiKit.MakeFont(8.4f, false);
            _headerFont = SchemeUiKit.MakeFont(8.4f, true);
            _linkFont = SchemeUiKit.MakeFont(8.4f, false);
            _avatarFont = SchemeUiKit.MakeFont(9f, true);
            _editW = SchemeUiKit.MeasureText("编辑", _linkFont) + 8;
            _removeW = SchemeUiKit.MeasureText("删除", _linkFont) + 8;
            AccessibleName = "方案来源列表";
            AccessibleRole = AccessibleRole.List;
        }

        public string SelectedId { get { return _selectedId; } }

        public void SetSources(List<WorkspaceSourceOption> sources, string selectId)
        {
            _all.Clear();
            if (sources != null) _all.AddRange(sources);
            bool found = false;
            if (!string.IsNullOrEmpty(selectId))
            {
                foreach (WorkspaceSourceOption option in _all)
                    if (string.Equals(option.Id, selectId, StringComparison.OrdinalIgnoreCase)) { selectId = option.Id; found = true; break; }
            }
            if (!found) selectId = _all.Count > 0 ? _all[0].Id : "";
            _selectedId = selectId ?? "";
            _hoverKey = "";
            _scroll = 0;
            BuildLayout();
            EnsureSelectedVisible();
            Invalidate();
        }

        public void EnsureSelectedVisible()
        {
            foreach (Row row in _rows)
            {
                if (row.Kind != RowKind.Item || row.Source == null) continue;
                if (!string.Equals(row.Source.Id, _selectedId, StringComparison.OrdinalIgnoreCase)) continue;
                int viewHeight = ClientSize.Height;
                if (row.Bounds.Top - _scroll < 0) _scroll = row.Bounds.Top - 4;
                else if (row.Bounds.Bottom - _scroll > viewHeight) _scroll = row.Bounds.Bottom - viewHeight + 4;
                ClampScroll();
                return;
            }
        }

        private int MaxScroll { get { return Math.Max(0, _contentHeight - ClientSize.Height); } }

        private void ClampScroll()
        {
            if (_scroll < 0) _scroll = 0;
            int max = MaxScroll;
            if (_scroll > max) _scroll = max;
        }

        private void BuildLayout()
        {
            _rows.Clear();
            int width = ClientSize.Width;
            int contentW = Math.Max(60, width - 14);
            int y = 2;
            int builtin = 0, custom = 0;
            foreach (WorkspaceSourceOption option in _all) { if (option.IsCustom) custom++; else builtin++; }

            Row header = new Row();
            header.Kind = RowKind.Header;
            header.Text = "内置来源";
            header.Count = builtin;
            header.Bounds = new Rectangle(0, y, contentW, HeaderHeight);
            _rows.Add(header);
            y += HeaderHeight;
            foreach (WorkspaceSourceOption option in _all)
            {
                if (option.IsCustom) continue;
                AddItemRow(option, contentW, ref y);
            }

            y += 8;
            Row customHeader = new Row();
            customHeader.Kind = RowKind.Header;
            customHeader.Text = "自定义来源";
            customHeader.Count = custom;
            customHeader.Bounds = new Rectangle(0, y, contentW, HeaderHeight);
            _rows.Add(customHeader);
            y += HeaderHeight;
            if (custom == 0)
            {
                Row note = new Row();
                note.Kind = RowKind.Note;
                note.Text = "还没有自定义仓库，可通过上方「添加自定义仓库」接入 GitHub / Gitee 仓库。";
                note.Bounds = new Rectangle(0, y, contentW, NoteHeight + 14);
                _rows.Add(note);
                y += NoteHeight + 14;
            }
            else
            {
                foreach (WorkspaceSourceOption option in _all)
                {
                    if (!option.IsCustom) continue;
                    AddItemRow(option, contentW, ref y);
                }
            }
            _contentHeight = y + 4;
            ClampScroll();
        }

        private void AddItemRow(WorkspaceSourceOption option, int contentW, ref int y)
        {
            Row row = new Row();
            row.Kind = RowKind.Item;
            row.Source = option;
            row.Bounds = new Rectangle(1, y + 1, Math.Max(40, contentW - 1), ItemHeight);
            if (option.IsCustom)
            {
                int rx = row.Bounds.Right - 8;
                row.RemoveBounds = new Rectangle(rx - _removeW, row.Bounds.Y + 27, _removeW, 18);
                row.EditBounds = new Rectangle(row.RemoveBounds.X - 2 - _editW, row.Bounds.Y + 27, _editW, 18);
            }
            _rows.Add(row);
            y += ItemAdvance;
        }

        private Row RowAt(int contentY)
        {
            foreach (Row row in _rows)
                if (row.Kind == RowKind.Item && contentY >= row.Bounds.Top && contentY < row.Bounds.Bottom) return row;
            return null;
        }

        private string BadgeText(WorkspaceSourceOption option)
        {
            return option.IsCustom ? "自定义" : "内置";
        }

        private int BadgeWidth(WorkspaceSourceOption option)
        {
            return SchemeUiKit.MeasureText(BadgeText(option), _headerFont) + 14;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            BuildLayout();
            // 首次加载时控件高度尚未确定，之前的滚动偏移会让列表顶部只露出半行；
            // 尺寸稳定后从顶部重新计算，仅滚动到能完整显示当前选中项的最小偏移。
            _scroll = 0;
            EnsureSelectedVisible();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (SolidBrush bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);

            if (_all.Count == 0)
            {
                TextRenderer.DrawText(g, "暂无可用方案来源", _nameFont, ClientRectangle, _p.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                return;
            }

            int width = ClientSize.Width;
            bool needsScroll = _contentHeight > ClientSize.Height;
            int scrollSpace = needsScroll ? 8 : 0;

            foreach (Row row in _rows)
            {
                Rectangle r = row.Bounds;
                r.Y -= _scroll;
                if (r.Bottom < 0 || r.Top > ClientSize.Height) continue;

                if (row.Kind == RowKind.Header)
                {
                    int tw = SchemeUiKit.MeasureText(g, row.Text, _headerFont);
                    string countText = row.Count.ToString();
                    int cw = SchemeUiKit.MeasureText(g, countText, _headerFont);
                    int tx = 10;
                    int ty = r.Top + (r.Height - 16) / 2;
                    TextRenderer.DrawText(g, row.Text, _headerFont, new Rectangle(tx, ty, Math.Max(10, tw + 4), 16), _p.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                    SchemeUiKit.FillRound(g, SchemeUiKit.Mix(_p.SurfaceAlt, _p.Border, 0.35), new RectangleF(tx + tw + 6, ty + 1, cw + 10, 15), 7.5f);
                    TextRenderer.DrawText(g, countText, _headerFont, new Rectangle(tx + tw + 6, ty, cw + 10, 16), _p.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                    int lineX = tx + tw + 6 + cw + 10 + 8;
                    int lineEnd = width - 8 - scrollSpace;
                    if (lineEnd > lineX + 6)
                    {
                        using (Pen pen = new Pen(SchemeUiKit.Mix(_p.Border, _p.Surface, 0.35), 1f)) g.DrawLine(pen, lineX, ty + 8, lineEnd, ty + 8);
                    }
                    continue;
                }

                if (row.Kind == RowKind.Note)
                {
                    Rectangle nr = new Rectangle(10, r.Top + 2, Math.Max(30, r.Width - 12 - scrollSpace), r.Height - 4);
                    List<string> noteLines = SchemeUiKit.WrapText(g, row.Text, _subFont, nr.Width - 4, 2);
                    for (int li = 0; li < noteLines.Count; li++)
                        TextRenderer.DrawText(g, noteLines[li], _subFont, new Rectangle(nr.X, nr.Y + li * 16, nr.Width, 16), _p.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                    continue;
                }

                WorkspaceSourceOption src = row.Source;
                bool selected = string.Equals(src.Id, _selectedId, StringComparison.OrdinalIgnoreCase);
                bool rowHover = _hoverKey == src.Id;
                RectangleF rr = new RectangleF(r.X, r.Y, Math.Max(20, r.Width - scrollSpace), r.Height);
                if (selected)
                {
                    SchemeUiKit.FillRound(g, SchemeUiKit.Mix(_p.Selection, _p.Surface, 0.22), rr, 10f);
                    SchemeUiKit.DrawRound(g, SchemeUiKit.Mix(_p.Selection, _p.Accent, 0.38), rr, 10f, 1f);
                    SchemeUiKit.FillRound(g, _p.Accent, new RectangleF(rr.X + 0.5f, rr.Y + 12f, 3f, rr.Height - 24f), 1.5f);
                }
                else if (rowHover)
                {
                    SchemeUiKit.FillRound(g, SchemeUiKit.Mix(_p.Surface, _p.SurfaceAlt, 0.72), rr, 10f);
                }

                // avatar tile
                RectangleF avatar = new RectangleF(rr.X + 11f, rr.Y + 12f, 25f, 25f);
                bool isCustom = src.IsCustom;
                Color avFill = isCustom ? _p.Accent : SchemeUiKit.Mix(_p.Accent, _p.Surface, 0.86);
                Color avFore = isCustom ? _p.OnAccent : _p.Accent;
                SchemeUiKit.FillRound(g, avFill, avatar, 7f);
                string initial = string.IsNullOrEmpty(src.Name) ? "?" : src.Name.Substring(0, 1).ToUpperInvariant();
                TextRenderer.DrawText(g, initial, _avatarFont, new Rectangle((int)avatar.X, (int)avatar.Y, (int)avatar.Width, (int)avatar.Height), avFore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

                // badges on the first line
                string badgeText = BadgeText(src);
                int bw = SchemeUiKit.MeasureText(g, badgeText, _headerFont) + 14;
                Rectangle badgeRect = new Rectangle(rr.Right > 0 ? (int)rr.Right - 9 - bw : r.X, r.Y + 9, bw, 17);
                if (isCustom)
                {
                    SchemeUiKit.FillRound(g, _p.Selection, new RectangleF(badgeRect.X, badgeRect.Y, badgeRect.Width, badgeRect.Height), 8.5f);
                    TextRenderer.DrawText(g, badgeText, _headerFont, new Rectangle(badgeRect.X, badgeRect.Y - 1, badgeRect.Width, badgeRect.Height), _p.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                }
                else
                {
                    TextRenderer.DrawText(g, badgeText, _headerFont, new Rectangle(badgeRect.X, badgeRect.Y - 1, badgeRect.Width, badgeRect.Height), _p.Muted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                }

                int textX = (int)avatar.Right + 9;
                int nameRight = badgeRect.X - 6;
                if (nameRight > textX + 10)
                {
                    TextRenderer.DrawText(g, src.Name ?? "", _nameFont, new Rectangle(textX, r.Y + 6, nameRight - textX, 20), Enabled ? _p.Text : _p.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                }

                // second line: meta (+ inline links for custom rows)
                string meta = SchemeClient.HostName(src.Host) + " / " + src.Repo;
                int subRight = isCustom ? row.EditBounds.X - 6 : (int)rr.Right - 8 - scrollSpace;
                int subW = subRight - textX;
                if (subW > 12)
                {
                    TextRenderer.DrawText(g, meta, _subFont, new Rectangle(textX, r.Y + 27, subW, 17), _p.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                }
                if (isCustom)
                {
                    DrawLink(g, "编辑", row.EditBounds, _hoverKey == src.Id + "|edit");
                    DrawLink(g, "删除", row.RemoveBounds, _hoverKey == src.Id + "|remove");
                }
            }

            if (needsScroll)
            {
                int trackTop = 2, trackBottom = ClientSize.Height - 2;
                int trackH = trackBottom - trackTop;
                int thumbH = Math.Max(26, (int)((long)trackH * ClientSize.Height / Math.Max(1, _contentHeight)));
                int max = Math.Max(1, _contentHeight - ClientSize.Height);
                int thumbY = trackTop + (int)((long)(trackH - thumbH) * _scroll / max);
                SchemeUiKit.FillRound(g, SchemeUiKit.Mix(_p.SurfaceAlt, _p.Border, 0.2), new RectangleF(width - 6f, trackTop, 4f, trackH), 2f);
                SchemeUiKit.FillRound(g, SchemeUiKit.Mix(_p.Border, _p.Muted, 0.35), new RectangleF(width - 6f, thumbY, 4f, thumbH), 2f);
            }
        }

        private void DrawLink(Graphics g, string text, Rectangle bounds, bool hover)
        {
            if (bounds.Width <= 0) return;
            Color color = !Enabled ? _p.Muted : (hover ? _p.Accent : SchemeUiKit.Mix(_p.Muted, _p.Text, 0.35));
            Rectangle r = new Rectangle(bounds.X, bounds.Y, bounds.Width, bounds.Height);
            if (hover && Enabled)
            {
                SchemeUiKit.FillRound(g, SchemeUiKit.Mix(_p.Selection, _p.Surface, 0.45), new RectangleF(bounds.X + 1, bounds.Y, bounds.Width - 2, bounds.Height), 5f);
            }
            TextRenderer.DrawText(g, text, _linkFont, r, color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            if (hover && Enabled)
            {
                int tw = SchemeUiKit.MeasureText(g, text, _linkFont);
                int lx = bounds.X + (bounds.Width - tw) / 2;
                using (Pen pen = new Pen(color, 1f)) g.DrawLine(pen, lx, bounds.Y + bounds.Height - 2, lx + tw, bounds.Y + bounds.Height - 2);
            }
        }

        private string TipFor(WorkspaceSourceOption src)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(src.Name).Append("\r\n");
            sb.Append(src.IsCustom ? "自定义来源" : "内置来源").Append(" · ").Append(src.Host).Append("/").Append(src.Repo);
            if (!string.IsNullOrEmpty(src.Branch)) sb.Append("\r\n分支 ").Append(src.Branch);
            if (!string.IsNullOrEmpty(src.Root)) sb.Append(" · 目录 ").Append(src.Root);
            if (src.IsCustom) sb.Append("\r\n双击可编辑；也可用「编辑」「删除」管理此来源。");
            if (!string.IsNullOrEmpty(src.Note)) sb.Append("\r\n").Append(src.Note);
            return sb.ToString();
        }

        private string HitKey(Point p)
        {
            int contentY = p.Y + _scroll;
            Row row = RowAt(contentY);
            if (row == null) return "";
            if (row.Source.IsCustom)
            {
                if (row.RemoveBounds.Contains(p.X, contentY)) return row.Source.Id + "|remove";
                if (row.EditBounds.Contains(p.X, contentY)) return row.Source.Id + "|edit";
            }
            return row.Source.Id;
        }

        private void SetHover(string key)
        {
            if (_hoverKey == key) return;
            _hoverKey = key;
            Cursor = key.Length > 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!Enabled) { SetHover(""); return; }
            string key = HitKey(e.Location);
            SetHover(key);
            if (Tip != null)
            {
                int contentY = e.Y + _scroll;
                Row row = RowAt(contentY);
                Tip.SetToolTip(this, row != null ? TipFor(row.Source) : "");
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            SetHover("");
            if (Tip != null) Tip.SetToolTip(this, "");
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            if (!Enabled) return;
            int contentY = e.Y + _scroll;
            Row row = RowAt(contentY);
            if (row == null || row.Source == null) return;
            if (row.Source.IsCustom)
            {
                if (row.RemoveBounds.Contains(e.X, contentY))
                {
                    if (RemoveRequested != null) RemoveRequested(row.Source);
                    return;
                }
                if (row.EditBounds.Contains(e.X, contentY))
                {
                    if (EditRequested != null) EditRequested(row.Source);
                    return;
                }
            }
            SelectRow(row, true);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left || !Enabled) return;
            int contentY = e.Y + _scroll;
            Row row = RowAt(contentY);
            if (row == null || row.Source == null) return;
            if (row.Source.IsCustom && !row.EditBounds.Contains(e.X, contentY) && !row.RemoveBounds.Contains(e.X, contentY))
            {
                if (EditRequested != null) EditRequested(row.Source);
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!Enabled) return;
            if (_contentHeight <= ClientSize.Height) return;
            _scroll -= (e.Delta / 120) * 108;
            ClampScroll();
            Invalidate();
            if (e is HandledMouseEventArgs) ((HandledMouseEventArgs)e).Handled = true;
        }

        private void SelectRow(Row row, bool raise)
        {
            if (row == null || row.Source == null) return;
            if (string.Equals(row.Source.Id, _selectedId, StringComparison.OrdinalIgnoreCase)) return;
            _selectedId = row.Source.Id;
            Invalidate();
            if (raise && SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys code = keyData & Keys.KeyCode;
            if (code == Keys.Up || code == Keys.Down || code == Keys.PageUp || code == Keys.PageDown || code == Keys.Home || code == Keys.End) return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!Enabled || _all.Count == 0) return;
            int current = -1, target = -1;
            for (int i = 0; i < _rows.Count; i++)
            {
                if (_rows[i].Kind == RowKind.Item && _rows[i].Source != null && string.Equals(_rows[i].Source.Id, _selectedId, StringComparison.OrdinalIgnoreCase)) { current = i; break; }
            }
            Keys code = e.KeyCode;
            if (code == Keys.Up || code == Keys.Down)
            {
                if (current < 0) target = FirstItemIndex();
                else
                {
                    int step = code == Keys.Down ? 1 : -1;
                    for (int i = current + step; i >= 0 && i < _rows.Count; i += step)
                        if (_rows[i].Kind == RowKind.Item && _rows[i].Source != null) { target = i; break; }
                }
            }
            else if (code == Keys.Home || code == Keys.End)
            {
                if (code == Keys.Home) target = FirstItemIndex();
                else for (int i = _rows.Count - 1; i >= 0; i--) if (_rows[i].Kind == RowKind.Item && _rows[i].Source != null) { target = i; break; }
            }
            else if (code == Keys.PageDown || code == Keys.PageUp)
            {
                if (current >= 0)
                {
                    int dir = code == Keys.PageDown ? 1 : -1;
                    target = current;
                    int steps = Math.Max(1, ClientSize.Height / ItemAdvance);
                    for (int s = 0; s < steps; s++)
                    {
                        int next = target;
                        for (int i = target + dir; i >= 0 && i < _rows.Count; i += dir)
                            if (_rows[i].Kind == RowKind.Item && _rows[i].Source != null) { next = i; break; }
                        if (next == target) break;
                        target = next;
                    }
                }
            }
            else if (code == Keys.Enter || code == Keys.Space)
            {
                if (current >= 0 && code == Keys.Enter && _rows[current].Source.IsCustom)
                {
                    e.Handled = true;
                    if (EditRequested != null) EditRequested(_rows[current].Source);
                    return;
                }
            }
            else if (code == Keys.Delete)
            {
                if (current >= 0 && _rows[current].Source.IsCustom)
                {
                    e.Handled = true;
                    if (RemoveRequested != null) RemoveRequested(_rows[current].Source);
                }
                return;
            }
            else return;

            e.Handled = true;
            if (target >= 0 && target < _rows.Count)
            {
                Row row = _rows[target];
                string before = _selectedId;
                SelectRow(row, true);
                if (!string.Equals(before, _selectedId, StringComparison.OrdinalIgnoreCase))
                {
                    // selection changed: make sure the new row is fully visible
                    if (row.Bounds.Top - _scroll < 0) _scroll = row.Bounds.Top - 4;
                    else if (row.Bounds.Bottom - _scroll > ClientSize.Height) _scroll = row.Bounds.Bottom - ClientSize.Height + 4;
                    ClampScroll();
                    Invalidate();
                }
            }
        }

        private int FirstItemIndex()
        {
            for (int i = 0; i < _rows.Count; i++)
                if (_rows[i].Kind == RowKind.Item && _rows[i].Source != null) return i;
            return -1;
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    }
}
