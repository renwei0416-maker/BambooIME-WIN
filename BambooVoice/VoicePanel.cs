using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// Small always-on-top dictation strip. It never takes the foreground so
    /// the caret keeps blinking in the application the user is dictating to.
    /// </summary>
    public sealed class VoicePanel : Form
    {
        private string _title = "语音输入";
        private string _text = "";
        private bool _listening;
        private bool _notice;
        private bool _error;
        private bool _stopHover;
        private bool _stopPressed;
        private int _dots;
        private readonly Timer _animate = new Timer();
        private readonly Timer _hide = new Timer();

        /// <summary>用户点击悬浮文字框右侧的「停止」按钮（停止录音并收尾上屏）。</summary>
        public event EventHandler StopRequested;

        public const string StopButtonText = "停止";

        private static readonly Color Card = Color.FromArgb(0x24, 0x28, 0x2E);
        private static readonly Color Border = Color.FromArgb(0x44, 0x4C, 0x55);
        private static readonly Color Accent = Color.FromArgb(0x62, 0xC5, 0x92);
        private static readonly Color Warning = Color.FromArgb(0xE0, 0x9A, 0x55);
        private static readonly Color MainText = Color.FromArgb(0xF2, 0xF4, 0xF6);
        private static readonly Color Muted = Color.FromArgb(0x9A, 0xA5, 0xB0);

        public VoicePanel()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Width = 560;
            Height = 96;
            BackColor = Card;
            _animate.Interval = 380;
            _animate.Tick += delegate { _dots = (_dots + 1) % 4; Invalidate(); };
            _hide.Tick += delegate { _hide.Stop(); Hide(); };
        }

        /// <summary>停止按钮的命中区域（仅在聆听时显示在文字框右侧）。</summary>
        private Rectangle StopBounds
        {
            get { return new Rectangle(Width - 92, (Height - 34) / 2, 76, 34); }
        }

        public bool StopButtonVisible { get { return _listening; } }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000;  // WS_EX_NOACTIVATE
                cp.ExStyle |= 0x00000080;  // WS_EX_TOOLWINDOW
                cp.ExStyle |= 0x00000008;  // WS_EX_TOPMOST
                return cp;
            }
        }

        public void ShowLoading()
        {
            ShowState("正在加载离线模型…", "首次识别需要载入模型，请稍候。", false, false, false);
        }

        public void ShowListening(string partial)
        {
            string text = string.IsNullOrEmpty(partial) ? "请开始说话，再次按快捷键结束。" : partial;
            ShowState("正在聆听" + new string('.', _dots), text, true, false, false);
        }

        public void ShowPartial(string partial)
        {
            _text = string.IsNullOrEmpty(partial) ? "请开始说话，再次按快捷键结束。" : partial;
            if (Visible) Invalidate();
        }

        /// <summary>
        /// 直接上屏（n15c）：文字已经边识别边写进当前窗口，悬浮框只显示进度，
        /// 不再重复铺一遍全文（引擎改写前面几个字时，框里的字和已上屏的字也会不一致）。
        /// </summary>
        public void ShowDirectProgress(int typedChars)
        {
            _text = typedChars > 0
                ? "直接上屏中：已输入 " + typedChars + " 字，再次按快捷键或点「停止」结束。"
                : "直接上屏已开启：说的话会写入当前窗口，再次按快捷键或点「停止」结束。";
            if (Visible) Invalidate();
        }

        public void ShowFinalizing(string partial)
        {
            string text = string.IsNullOrEmpty(partial) ? "正在整理最后的识别结果…" : partial;
            ShowState("正在完成…", text, false, false, false);
        }

        public void ShowNotice(string title, string text, bool error, int autoHideMs)
        {
            ShowState(title, text, false, true, error);
            if (autoHideMs > 0)
            {
                _hide.Stop();
                _hide.Interval = autoHideMs;
                _hide.Start();
            }
        }

        private void ShowState(string title, string text, bool listening, bool notice, bool error)
        {
            _hide.Stop();
            _title = title ?? "";
            _text = text ?? "";
            _listening = listening;
            _notice = notice;
            _error = error;
            _animate.Stop();
            if (listening) { _dots = 0; _animate.Start(); }
            PositionCard();
            if (!Visible) Show();
            Invalidate();
        }

        public void HideNow()
        {
            _hide.Stop();
            _animate.Stop();
            if (Visible) Hide();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool hover = _listening && StopBounds.Contains(e.Location);
            if (hover != _stopHover)
            {
                _stopHover = hover;
                Cursor = hover ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_stopHover || _stopPressed)
            {
                _stopHover = false;
                _stopPressed = false;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && _listening && StopBounds.Contains(e.Location))
            {
                _stopPressed = true;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !_stopPressed) return;
            _stopPressed = false;
            Invalidate();
            if (_listening && StopBounds.Contains(e.Location))
            {
                EventHandler handler = StopRequested;
                if (handler != null) handler(this, EventArgs.Empty);
            }
        }

        private void PositionCard()
        {
            Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
            Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
            Top = area.Top + Math.Max(0, area.Height - Height - 88);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = Rounded(r, 18))
            using (SolidBrush back = new SolidBrush(Card))
            using (Pen pen = new Pen(Border, 1f))
            {
                g.FillPath(back, path);
                g.DrawPath(pen, path);
            }

            Color accent = _error ? Warning : Accent;
            if (_notice)
            {
                using (SolidBrush b = new SolidBrush(accent))
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString("语", new Font("Microsoft YaHei UI", 15f, FontStyle.Bold), b, new RectangleF(14, 16, 44, 44), sf);
                }
            }
            else
            {
                DrawMic(g, new RectangleF(20, 22, 32, 36), accent, _listening);
            }

            using (SolidBrush titleBrush = new SolidBrush(MainText))
            using (SolidBrush textBrush = new SolidBrush(_listening || _title.StartsWith("正在完成") ? MainText : Muted))
            using (Font titleFont = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold))
            using (Font textFont = new Font("Microsoft YaHei UI", _notice ? 9f : 11f))
            using (StringFormat sf = new StringFormat())
            {
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                sf.LineAlignment = StringAlignment.Center;
                float right = _listening ? Width - 104 : Width - 92;
                g.DrawString(_title, titleFont, titleBrush, new RectangleF(70, 14, right - 70, 24), sf);
                g.DrawString(_text, textFont, textBrush, new RectangleF(70, 42, right - 70, Height - 58), sf);
            }

            if (_listening)
            {
                Rectangle b = StopBounds;
                using (GraphicsPath bp = Rounded(new RectangleF(b.X, b.Y, b.Width, b.Height), 8))
                using (SolidBrush fill = new SolidBrush(_stopPressed
                    ? Color.FromArgb(255, Accent)
                    : (_stopHover ? Color.FromArgb(90, Accent) : Color.FromArgb(44, Accent))))
                using (Pen bpPen = new Pen(Accent, 1f))
                {
                    g.FillPath(fill, bp);
                    g.DrawPath(bpPen, bp);
                    using (SolidBrush sg = new SolidBrush(Accent))
                        g.FillRectangle(sg, b.X + 14, b.Y + 13, 8, 8);
                    using (SolidBrush tb = new SolidBrush(_stopPressed ? Card : Accent))
                    using (Font bf = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold))
                    using (StringFormat bsf = new StringFormat())
                    {
                        bsf.Alignment = StringAlignment.Center;
                        bsf.LineAlignment = StringAlignment.Center;
                        g.DrawString(StopButtonText, bf, tb, new RectangleF(b.X + 26, b.Y, b.Width - 34, b.Height), bsf);
                    }
                }
            }
        }

        private static void DrawMic(Graphics g, RectangleF box, Color color, bool active)
        {
            using (Pen pen = new Pen(color, 2.2f))
            using (SolidBrush brush = new SolidBrush(color))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                float cx = box.X + box.Width / 2f;
                if (active)
                {
                    using (SolidBrush halo = new SolidBrush(Color.FromArgb(40, color)))
                        g.FillEllipse(halo, box);
                }
                RectangleF capsule = new RectangleF(cx - 6, box.Y + 5, 12, 21);
                using (GraphicsPath p = Rounded(capsule, 6))
                {
                    if (active) g.FillPath(brush, p);
                    g.DrawPath(pen, p);
                }
                g.DrawArc(pen, cx - 12, box.Y + 13, 24, 21, 10, 160);
                g.DrawLine(pen, cx, box.Y + 30, cx, box.Y + 35);
                g.DrawLine(pen, cx - 8, box.Y + 35, cx + 8, box.Y + 35);
            }
        }

        private static GraphicsPath Rounded(RectangleF r, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = radius * 2f;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _animate.Dispose();
                _hide.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
