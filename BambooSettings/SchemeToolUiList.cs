using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// Virtualised, owner-drawn directory view of diff rows. Rows only scroll inside
    /// this control (never the page), checkbox state is written straight into WorkspaceDiffRow.Checked,
    /// and a calm empty state explains what to do next. The current layer shows its child folders and
    /// files; clicking a folder opens it, clicking its checkbox toggles every selectable file beneath it.
    /// Selection lives on the rows, so manual choices survive navigating between folders.
    /// </summary>
    internal sealed class SchemeDiffList : Control
    {
        private sealed class NavHit
        {
            public Rectangle R;
            public string Path = "";
            public string Label = "";
            public bool IsUp;
            public bool IsCrumb;
        }

        private readonly Palette _p;
        private readonly List<WorkspaceDiffRow> _rows = new List<WorkspaceDiffRow>();
        private readonly List<WorkspaceTreeItem> _view = new List<WorkspaceTreeItem>();
        private readonly List<NavHit> _navHits = new List<NavHit>();
        private string _curDir = "";
        private int _scrollRow;
        private int _focus = -1;
        private int _hover = -1;
        private int _navHover = -1;
        private string _emptyTitle = "尚未检查变更";
        private string _emptyHint = "";
        private string _tipText = "";
        private readonly Font _headerFont;
        private readonly Font _cellFont;
        private readonly Font _sizeFont;
        private readonly Font _stateFont;
        private readonly Font _emptyTitleFont;
        private readonly Font _emptyFont;

        public const int NavH = 26;
        public const int HeaderH = 28;
        public const int RowH = 30;
        public ToolTip Tip;
        public event EventHandler CheckedChanged;

        public SchemeDiffList(Palette p)
        {
            _p = p;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = p.Surface;
            ForeColor = p.Text;
            TabStop = true;
            _headerFont = SchemeUiKit.MakeFont(8.4f, true);
            _cellFont = new Font(SchemeUiKit.MonoFamily, 8.8f, FontStyle.Regular);
            _sizeFont = SchemeUiKit.MakeFont(8.6f, false);
            _stateFont = SchemeUiKit.MakeFont(8.6f, true);
            _emptyTitleFont = SchemeUiKit.MakeFont(10.5f, true);
            _emptyFont = SchemeUiKit.MakeFont(8.8f, false);
            AccessibleName = "方案变更预览目录树";
            AccessibleRole = AccessibleRole.List;
        }

        /// <summary>当前层显示的条目数（子文件夹 + 文件）。</summary>
        public int RowCount { get { return _view.Count; } }

        /// <summary>全部比较结果的行数（跨所有目录）。</summary>
        public int TotalRowCount { get { return _rows.Count; } }

        /// <summary>当前浏览的目录（相对路径，空字符串表示全部文件的根）。</summary>
        public string CurrentDirectory { get { return _curDir; } }

        private void RebuildView()
        {
            if (_curDir.Length > 0 && !WorkspaceTree.DirectoryExists(_rows, _curDir)) _curDir = "";
            _view.Clear();
            _view.AddRange(WorkspaceTree.Build(_rows, _curDir));
            ClampScroll();
            _focus = -1;
        }

        public void SetRows(List<WorkspaceDiffRow> rows)
        {
            _rows.Clear();
            if (rows != null) _rows.AddRange(rows);
            _curDir = "";
            _scrollRow = 0;
            _focus = -1;
            _hover = -1;
            _navHover = -1;
            _tipText = "";
            RebuildView();
            Invalidate();
        }

        public void Clear() { SetRows(null); }

        public void SetEmpty(string title, string hint)
        {
            string t = title ?? "";
            string h = hint ?? "";
            if (_emptyTitle == t && _emptyHint == h) return;
            _emptyTitle = t;
            _emptyHint = h;
            Invalidate();
        }

        /// <summary>勾选状态或结果行变化后重建当前层视图（保留当前目录与滚动位置）。</summary>
        public void RefreshView()
        {
            if (_curDir.Length > 0 && !WorkspaceTree.DirectoryExists(_rows, _curDir)) _curDir = "";
            _view.Clear();
            _view.AddRange(WorkspaceTree.Build(_rows, _curDir));
            ClampScroll();
            Invalidate();
        }

        /// <summary>进入指定相对目录；目录不存在时忽略。</summary>
        public void EnterDirectory(string dir)
        {
            string target = WorkspaceTree.Normalize(dir);
            if (!WorkspaceTree.DirectoryExists(_rows, target)) return;
            if (target == _curDir) return;
            _curDir = target;
            _scrollRow = 0;
            _focus = -1;
            _hover = -1;
            _navHover = -1;
            _tipText = "";
            RebuildView();
            Invalidate();
        }

        /// <summary>返回上一级目录（已在根时不动）。</summary>
        public void GoUp()
        {
            if (_curDir.Length == 0) return;
            EnterDirectory(WorkspaceTree.ParentOf(_curDir));
        }

        private int VisibleRows
        {
            get { return Math.Max(1, (Height - NavH - HeaderH - 1) / RowH); }
        }

        private int MaxFirstRow
        {
            get { return Math.Max(0, _view.Count - VisibleRows); }
        }

        private void ClampScroll()
        {
            if (_scrollRow < 0) _scrollRow = 0;
            int max = MaxFirstRow;
            if (_scrollRow > max) _scrollRow = max;
        }

        private void EnsureRowVisible(int index)
        {
            if (index < 0) return;
            int rows = VisibleRows;
            if (index < _scrollRow) _scrollRow = index;
            else if (index >= _scrollRow + rows) _scrollRow = index - rows + 1;
            ClampScroll();
        }

        private int RowIndexAt(int y)
        {
            int top = NavH + HeaderH + 1;
            if (y < top) return -1;
            int rel = y - top;
            int slot = rel / RowH;
            if (slot >= VisibleRows) return -1;
            int idx = _scrollRow + slot;
            if (idx < 0 || idx >= _view.Count) return -1;
            return idx;
        }

        private void LayoutNavHits()
        {
            _navHits.Clear();
            int x = 6;
            if (_curDir.Length > 0)
            {
                string up = "↑ 上一级";
                Size us = TextRenderer.MeasureText(up, _headerFont);
                int uw = us.Width + 12;
                NavHit h = new NavHit();
                h.R = new Rectangle(x, 1, uw, NavH - 2);
                h.Path = WorkspaceTree.ParentOf(_curDir);
                h.Label = up;
                h.IsUp = true;
                _navHits.Add(h);
                x += uw + 6;
            }
            List<KeyValuePair<string, string>> crumbs = WorkspaceTree.Breadcrumb(_curDir);
            for (int i = 0; i < crumbs.Count; i++)
            {
                if (i > 0) x += 12;
                Size s = TextRenderer.MeasureText(crumbs[i].Key, _headerFont);
                NavHit h = new NavHit();
                h.R = new Rectangle(x, 1, s.Width + 12, NavH - 2);
                h.Path = crumbs[i].Value;
                h.Label = crumbs[i].Key;
                h.IsCrumb = true;
                _navHits.Add(h);
                x += h.R.Width;
            }
        }

        private int NavIndexAt(int x, int y)
        {
            if (y < 0 || y >= NavH) return -1;
            LayoutNavHits();
            for (int i = 0; i < _navHits.Count; i++)
                if (_navHits[i].R.Contains(x, y)) return i;
            return -1;
        }

        private void DrawNav(Graphics g, int usableW)
        {
            LayoutNavHits();
            RectangleF bar = new RectangleF(1f, 0f, Math.Max(20, usableW - 2), NavH - 2f);
            SchemeUiKit.FillRound(g, SchemeUiKit.Mix(_p.SurfaceAlt, _p.Surface, 0.62), bar, 6f);
            for (int i = 0; i < _navHits.Count; i++)
            {
                NavHit h = _navHits[i];
                if (i == _navHover) SchemeUiKit.FillRound(g, SchemeUiKit.Mix(_p.SurfaceAlt, _p.Border, 0.32), new RectangleF(h.R.X, h.R.Y + 1, h.R.Width, h.R.Height - 2), 5f);
                bool current = h.IsCrumb && string.Equals(h.Path, _curDir, StringComparison.Ordinal);
                Color c = h.IsUp ? _p.Accent : (current ? _p.Text : _p.Muted);
                TextRenderer.DrawText(g, h.Label, _headerFont, h.R, c, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                if (h.IsCrumb && i > 0 && i < _navHits.Count && _navHits[i - 1].IsCrumb)
                {
                    NavHit prev = _navHits[i - 1];
                    int sx = prev.R.Right + 1;
                    TextRenderer.DrawText(g, "›", _headerFont, new Rectangle(sx, 1, 14, NavH - 2), _p.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                }
            }
        }

        private void LayoutColumns(int usableW, out int stateX, out int sizeX, out int shaX, out int stateW, out int sizeW, out int shaW)
        {
            stateW = usableW < 460 ? 60 : 86;
            sizeW = usableW < 460 ? 54 : 76;
            if (usableW >= 660) shaW = 108;
            else if (usableW >= 540) shaW = 88;
            else shaW = 0;
            stateX = Math.Max(120, usableW - stateW - sizeW - shaW);
            sizeX = stateX + stateW;
            shaX = sizeX + sizeW;
        }

        private Color StateColor(WorkspaceRowState state)
        {
            bool dark = SchemeUiKit.IsDark(_p);
            switch (state)
            {
                case WorkspaceRowState.Added:
                case WorkspaceRowState.ReleaseFile:
                    return _p.Accent;
                case WorkspaceRowState.Modified:
                    return dark ? Color.FromArgb(232, 186, 112) : Color.FromArgb(150, 96, 20);
                case WorkspaceRowState.RemoteDeleted:
                    return SchemeUiKit.Danger(_p);
                default:
                    return _p.Muted;
            }
        }

        private Color Fade(Color color, bool enabled, bool secondary)
        {
            if (!enabled) return SchemeUiKit.Mix(color, _p.Surface, 0.45);
            if (secondary) return _p.Muted;
            return color;
        }

        private void DrawCheckBox(Graphics g, RectangleF box, bool all, bool some, bool selectable, bool en)
        {
            if (all || some)
            {
                Color boxFill = selectable ? _p.ButtonBg : SchemeUiKit.Mix(_p.Muted, _p.Surface, 0.45);
                if (!en) boxFill = SchemeUiKit.Mix(boxFill, _p.Surface, 0.45);
                SchemeUiKit.FillRound(g, boxFill, box, 4f);
                Color ink = selectable && en ? _p.ButtonText : _p.Surface;
                if (some)
                {
                    // indeterminate: a short dash instead of the tick
                    RectangleF dash = new RectangleF(box.X + 4f, box.Y + (box.Height - 2f) / 2f, box.Width - 8f, 2f);
                    SchemeUiKit.FillRound(g, ink, dash, 1f);
                }
                else
                {
                    SchemeUiKit.DrawGlyph(g, SchemeGlyph.Check, box, ink, 1.9f);
                }
            }
            else
            {
                Color boxFill = selectable ? _p.Surface : _p.SurfaceAlt;
                Color boxBorder = selectable ? SchemeUiKit.Mix(_p.Border, _p.Muted, 0.35) : SchemeUiKit.Mix(_p.Border, _p.Surface, 0.3);
                if (!en) { boxFill = _p.Surface; boxBorder = SchemeUiKit.Mix(_p.Border, _p.Surface, 0.35); }
                else if (selectable) boxBorder = SchemeUiKit.Mix(_p.Border, _p.Muted, 0.35);
                SchemeUiKit.FillRound(g, boxFill, box, 4f);
                SchemeUiKit.DrawRound(g, boxBorder, box, 4f, 1f);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (SolidBrush bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);

            if (_rows.Count == 0)
            {
                DrawEmpty(g);
                return;
            }

            ClampScroll();
            int width = ClientSize.Width;
            int visible = VisibleRows;
            bool needsScroll = _view.Count > visible;
            int scrollSpace = needsScroll ? 9 : 0;
            int usableW = Math.Max(120, width - scrollSpace);
            int stateX, sizeX, shaX, stateW, sizeW, shaW;
            LayoutColumns(usableW, out stateX, out sizeX, out shaX, out stateW, out sizeW, out shaW);

            DrawNav(g, usableW);

            // header strip
            int headerTop = NavH + 2;
            RectangleF headBg = new RectangleF(0.5f, headerTop, usableW - 1, HeaderH - 5);
            SchemeUiKit.FillRound(g, SchemeUiKit.Mix(_p.SurfaceAlt, _p.Surface, 0.28), headBg, 6f);
            int headY = headerTop;
            TextRenderer.DrawText(g, "路径", _headerFont, new Rectangle(34, headY, Math.Max(20, stateX - 38), HeaderH - 6), _p.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, "状态", _headerFont, new Rectangle(stateX + 2, headY, stateW - 6, HeaderH - 6), _p.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, "大小", _headerFont, new Rectangle(sizeX, headY, sizeW - 10, HeaderH - 6), _p.Muted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            if (shaW > 0)
                TextRenderer.DrawText(g, "SHA-256", _headerFont, new Rectangle(shaX, headY, shaW - 4, HeaderH - 6), _p.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

            int viewTop = NavH + HeaderH + 1;
            GraphicsState state = g.Save();
            g.SetClip(new Rectangle(0, viewTop, width, Math.Max(0, Height - viewTop)));
            bool en = Enabled;
            int last = Math.Min(_view.Count - 1, _scrollRow + visible);
            for (int i = _scrollRow; i <= last; i++)
            {
                WorkspaceTreeItem item = _view[i];
                int top = viewTop + (i - _scrollRow) * RowH;
                if (top > Height) break;
                Rectangle rowRect = new Rectangle(1, top, Math.Max(20, usableW - 2), RowH);
                RectangleF rf = new RectangleF(rowRect.X, rowRect.Y + 1, rowRect.Width, rowRect.Height - 2);

                if (i == _hover && en) SchemeUiKit.FillRound(g, SchemeUiKit.Mix(_p.SurfaceAlt, _p.Surface, 0.55), rf, 6f);
                if (Focused && i == _focus && en)
                {
                    if (i != _hover) SchemeUiKit.FillRound(g, SchemeUiKit.Mix(_p.SurfaceAlt, _p.Surface, 0.7), rf, 6f);
                    SchemeUiKit.DrawRound(g, SchemeUiKit.Mix(_p.Border, _p.Accent, 0.55), rf, 6f, 1f);
                }

                // checkbox
                RectangleF box = new RectangleF(10f, top + (RowH - 15) / 2f, 15f, 15f);
                if (item.IsDir)
                {
                    DrawCheckBox(g, box, item.AllChecked, item.SomeChecked, item.SelectableCount > 0, en);
                    Color dirColor = en ? SchemeUiKit.Mix(_p.Text, _p.Accent, 0.15) : SchemeUiKit.Mix(_p.Text, _p.Surface, 0.45);
                    RectangleF glyphBox = new RectangleF(34f, top + (RowH - 15) / 2f, 15f, 15f);
                    SchemeUiKit.DrawGlyph(g, SchemeGlyph.Folder, glyphBox, en ? _p.Accent : SchemeUiKit.Mix(_p.Accent, _p.Surface, 0.45), 1.5f);
                    int pathWidth = Math.Max(20, stateX - 54 - 8);
                    TextRenderer.DrawText(g, item.Name + "/", _stateFont, new Rectangle(54, top, pathWidth, RowH), dirColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.PathEllipsis | TextFormatFlags.NoPrefix);
                }
                else
                {
                    WorkspaceDiffRow row = item.Row;
                    bool selectable = row.Selectable;
                    DrawCheckBox(g, box, row.Checked, false, selectable, en);
                    bool localOnly = row.State == WorkspaceRowState.LocalOnly;
                    bool hasMeta = row.State != WorkspaceRowState.LocalOnly;
                    Color pathColor = localOnly ? _p.Muted : _p.Text;
                    if (!en) pathColor = SchemeUiKit.Mix(pathColor, _p.Surface, 0.45);
                    int pathWidth = Math.Max(20, stateX - 34 - 8);
                    TextRenderer.DrawText(g, row.Path ?? "", _cellFont, new Rectangle(34, top, pathWidth, RowH), pathColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.PathEllipsis | TextFormatFlags.NoPrefix);

                    Color stateColor = Fade(StateColor(row.State), en, false);
                    string stateText = SchemeWorkspaceRules.StateText(row.State);
                    TextRenderer.DrawText(g, stateText, _stateFont, new Rectangle(stateX + 2, top, stateW - 8, RowH), stateColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                    string sizeText = hasMeta ? SchemeReleaseService.FormatSize(row.Size) : "—";
                    Color metaColor = Fade(_p.Muted, en, true);
                    TextRenderer.DrawText(g, sizeText, _sizeFont, new Rectangle(sizeX, top, sizeW - 10, RowH), metaColor, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

                    if (shaW > 0)
                    {
                        string shaText = (hasMeta && !string.IsNullOrEmpty(row.Sha)) ? ShortSha(row.Sha) : "—";
                        TextRenderer.DrawText(g, shaText, _cellFont, new Rectangle(shaX, top, shaW - 4, RowH), metaColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    }
                }
            }
            g.Restore(state);

            if (needsScroll)
            {
                int trackTop = viewTop, trackBottom = Height - 2;
                int trackH = Math.Max(8, trackBottom - trackTop);
                int total = _view.Count;
                int thumbH = Math.Max(24, (int)((long)trackH * visible / Math.Max(1, total)));
                int maxFirst = Math.Max(1, total - visible);
                int thumbY = trackTop + (int)((long)(trackH - thumbH) * _scrollRow / maxFirst);
                SchemeUiKit.FillRound(g, SchemeUiKit.Mix(_p.SurfaceAlt, _p.Surface, 0.2), new RectangleF(width - 6f, trackTop, 4f, trackH), 2f);
                SchemeUiKit.FillRound(g, SchemeUiKit.Mix(_p.Border, _p.Muted, 0.35), new RectangleF(width - 6f, thumbY, 4f, thumbH), 2f);
            }
        }

        private static string ShortSha(string sha)
        {
            return sha.Length > 10 ? sha.Substring(0, 10) : sha;
        }

        private void DrawEmpty(Graphics g)
        {
            int w = Math.Max(40, ClientSize.Width - 8);
            string hint = _emptyHint ?? "";
            List<string> lines = SchemeUiKit.WrapText(g, hint, _emptyFont, Math.Max(40, w - 36), 3);
            int titleH = 26;
            int lineH = 19;
            int gap = lines.Count > 0 ? 4 : 0;
            int total = titleH + gap + lines.Count * lineH;
            int y = Math.Max(6, (Height - total) / 2);
            TextRenderer.DrawText(g, _emptyTitle ?? "", _emptyTitleFont, new Rectangle(0, y, w, titleH), _p.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            int ly = y + titleH + gap;
            foreach (string line in lines)
            {
                TextRenderer.DrawText(g, line, _emptyFont, new Rectangle(0, ly, w, lineH), _p.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                ly += lineH;
            }
        }

        private string BuildRowTip(WorkspaceDiffRow row)
        {
            string text = row.Path + "\r\n" + SchemeWorkspaceRules.StateText(row.State);
            if (row.State != WorkspaceRowState.LocalOnly) text += " · " + SchemeReleaseService.FormatSize(row.Size);
            if (!string.IsNullOrEmpty(row.Sha)) text += "\r\nSHA-256：" + row.Sha;
            if (row.Selectable) text += "\r\n点击可勾选或取消。";
            else if (row.State == WorkspaceRowState.LocalOnly) text += "\r\n仅本地文件不会被自动删除，也无法在此勾选。";
            else if (row.State == WorkspaceRowState.Unchanged) text += "\r\n增量更新只写入新增与修改的文件。";
            return text;
        }

        private string BuildTip(WorkspaceTreeItem item)
        {
            if (item == null) return "";
            if (!item.IsDir) return item.Row == null ? "" : BuildRowTip(item.Row);
            string text = "文件夹：" + item.Path + "\r\n包含 " + item.SelectableCount + " 个可勾选文件，已勾选 " + item.CheckedCount + " 个。";
            if (item.SelectableCount > 0) text += "\r\n点击名称进入文件夹；点击复选框可勾选或取消其下全部可选文件。";
            else text += "\r\n此文件夹下没有可勾选的文件（仅本地文件不会被删除）。点击名称进入查看。";
            return text;
        }

        private void UpdateHover(int index)
        {
            if (_hover == index) return;
            _hover = index;
            Invalidate();
        }

        private void SyncTip(int index)
        {
            if (Tip == null) return;
            string text = "";
            if (index == -2) { /* nav hover: keep an empty tooltip */ }
            else if (index >= 0 && index < _view.Count) text = BuildTip(_view[index]);
            else if (_rows.Count == 0) text = _emptyHint ?? "";
            if (text == _tipText) return;
            _tipText = text;
            Tip.SetToolTip(this, text);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int nav = NavIndexAt(e.X, e.Y);
            if (nav != _navHover) { _navHover = nav; Invalidate(); }
            int idx = RowIndexAt(e.Y);
            UpdateHover(idx);
            bool hand = false;
            if (Enabled && nav >= 0) hand = true;
            else if (Enabled && idx >= 0)
            {
                WorkspaceTreeItem item = _view[idx];
                hand = item.IsDir || (item.Row != null && item.Row.Selectable);
            }
            Cursor = hand ? Cursors.Hand : Cursors.Default;
            SyncTip(nav >= 0 ? -2 : idx);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            bool changed = false;
            if (_hover != -1) { _hover = -1; changed = true; }
            if (_navHover != -1) { _navHover = -1; changed = true; }
            if (changed) Invalidate();
            Cursor = Cursors.Default;
            SyncTip(-1);
        }

        private void ToggleFile(WorkspaceTreeItem item)
        {
            if (item == null || item.Row == null) return;
            WorkspaceDiffRow row = item.Row;
            if (!row.Selectable) return;
            row.Checked = !row.Checked;
            RefreshView();
            if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
        }

        private void ToggleFolder(WorkspaceTreeItem item)
        {
            if (item == null || !item.IsDir || item.SelectableCount == 0) return;
            WorkspaceTree.ToggleFolder(_rows, item.Path);
            RefreshView();
            if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            int nav = NavIndexAt(e.X, e.Y);
            if (nav >= 0)
            {
                NavHit h = _navHits[nav];
                if (h.IsUp) GoUp();
                else EnterDirectory(h.Path);
                return;
            }
            int idx = RowIndexAt(e.Y);
            if (idx < 0) { SyncTip(-1); return; }
            _focus = idx;
            Invalidate();
            if (!Enabled) return;
            WorkspaceTreeItem item = _view[idx];
            if (item.IsDir)
            {
                // checkbox zone (left of the folder glyph) toggles every selectable file beneath it;
                // clicking the name or the rest of the row opens the folder.
                if (e.X < 34) ToggleFolder(item);
                else EnterDirectory(item.Path);
            }
            else if (item.Row != null && item.Row.Selectable)
            {
                ToggleFile(item);
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!Enabled || _view.Count == 0) return;
            _scrollRow -= (e.Delta / 120) * 3;
            ClampScroll();
            _hover = -1;
            _tipText = "";
            Invalidate();
            if (e is HandledMouseEventArgs) ((HandledMouseEventArgs)e).Handled = true;
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys code = keyData & Keys.KeyCode;
            if (code == Keys.Up || code == Keys.Down || code == Keys.PageUp || code == Keys.PageDown || code == Keys.Home || code == Keys.End ||
                code == Keys.Left || code == Keys.Right || code == Keys.Back) return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!Enabled || _view.Count == 0) return;
            if (e.KeyCode == Keys.Up && e.Alt)
            {
                GoUp();
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }
            int idx = _focus < 0 ? 0 : _focus;
            int rows = VisibleRows;
            switch (e.KeyCode)
            {
                case Keys.Up: idx = Math.Max(0, idx - 1); break;
                case Keys.Down: idx = Math.Min(_view.Count - 1, idx + 1); break;
                case Keys.PageUp: idx = Math.Max(0, idx - rows); break;
                case Keys.PageDown: idx = Math.Min(_view.Count - 1, idx + rows); break;
                case Keys.Home: idx = 0; break;
                case Keys.End: idx = _view.Count - 1; break;
                case Keys.Back:
                    GoUp();
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    return;
                case Keys.Left:
                    GoUp();
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    return;
                case Keys.Right:
                    if (_focus >= 0 && _view[_focus].IsDir) EnterDirectory(_view[_focus].Path);
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    return;
                case Keys.Space:
                    if (_focus >= 0)
                    {
                        if (_view[_focus].IsDir) ToggleFolder(_view[_focus]);
                        else ToggleFile(_view[_focus]);
                    }
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    return;
                case Keys.Enter:
                    if (_focus >= 0)
                    {
                        if (_view[_focus].IsDir) EnterDirectory(_view[_focus].Path);
                        else ToggleFile(_view[_focus]);
                    }
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    return;
                default:
                    base.OnKeyDown(e);
                    return;
            }
            _focus = idx;
            EnsureRowVisible(idx);
            Invalidate();
            e.Handled = true;
            e.SuppressKeyPress = true;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ClampScroll();
            Invalidate();
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            if (!Enabled) { _hover = -1; _navHover = -1; Cursor = Cursors.Default; }
            Invalidate();
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    }
}
