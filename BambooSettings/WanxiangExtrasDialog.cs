using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// “下载词库…”模态页：列出内置词库（Base 11 份 / Pro 实际使用 10 份）、BambooIME 自有词库与 7 份可选扩展词库，
    /// 逐项显示“已是最新 / 可更新 / 未启用”。本页只读清单与本地状态；只有用户点击“更新并部署”
    /// 才由 WanxiangExtrasFiles.CommitDictUpdates 执行下载校验、停服务、备份、替换、部署与回滚。
    /// </summary>
    public class WanxiangExtrasDialog : Form
    {
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HTCAPTION = 2;

        private sealed class LoadedData
        {
            public List<WanxiangExtraEntry> Entries = new List<WanxiangExtraEntry>();
            public WanxiangExtrasState State = new WanxiangExtrasState();
            public List<WanxiangDictItemStatus> Statuses = new List<WanxiangDictItemStatus>();
            public string Source = "";
            public string Error = "";
            public string AuxCode = "";
        }

        private readonly Palette p;
        private readonly string root;
        private readonly string targetId;
        private readonly string targetDir;
        private readonly string seedOverride;
        private readonly Func<ToolResult> deploy;
        private readonly bool pro;

        private readonly Panel header;
        private readonly Panel footer;
        private readonly Panel headerLine;
        private readonly Panel footerLine;
        private readonly FlowLayoutPanel body;
        private readonly Button closeButton;
        private readonly Button refreshButton;
        private readonly Button applyButton;
        private readonly VoiceProgress progress;
        private readonly Label statusLabel;
        private readonly Label detailLabel;

        private readonly Dictionary<string, CheckBox> boxes = new Dictionary<string, CheckBox>(StringComparer.Ordinal);
        private readonly Dictionary<string, Label> boxStates = new Dictionary<string, Label>(StringComparer.Ordinal);
        private readonly Dictionary<string, Label> builtinStates = new Dictionary<string, Label>(StringComparer.Ordinal);

        private LoadedData data;
        private bool loading;
        private bool busy;
        private bool closing;
        private int cardWidth = 760;
        private int generation;
        private string resultNote;

        public bool ChangesMade { get; private set; }
        public bool Deployed { get; private set; }
        public string ResultSummary { get; private set; }

        public WanxiangExtrasDialog(Form owner, string targetId, string targetDir, Func<ToolResult> deploy, string seedOverride = null)
        {
            if (owner == null) throw new ArgumentNullException("owner");
            p = owner is MainForm ? ((MainForm)owner).P : Palette.Load("", false);
            root = DataStore.Root;
            this.targetId = targetId ?? "";
            this.targetDir = targetDir ?? "";
            this.seedOverride = seedOverride;
            this.deploy = deploy;
            pro = targetId == WanxiangCatalog.ProId;
            ResultSummary = "";

            Text = "下载词库 — BambooIME";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = p.Bg;
            Font = new Font("Microsoft YaHei UI", 9f);
            KeyPreview = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            ClientSize = new Size(880, 780);

            header = new Panel { BackColor = p.Surface, Location = new Point(0, 0), Size = new Size(880, 86) };
            headerLine = new Panel { BackColor = p.Border, Location = new Point(0, 85), Size = new Size(880, 1) };
            header.Controls.Add(headerLine);
            Panel accent = new Panel { BackColor = p.Accent, Location = new Point(28, 22), Size = new Size(4, 24) };
            header.Controls.Add(accent);
            Label title = UiKit.Label("下载词库", 15f, true, p.Text);
            title.Location = new Point(42, 18);
            header.Controls.Add(title);
            Label subtitle = UiKit.Label("内置词库、自有词库与可选扩展词库 · 仅在点击「更新并部署」时下载、替换当前在用的方案。", 9f, false, p.Muted);
            subtitle.Location = new Point(42, 52);
            header.Controls.Add(subtitle);
            closeButton = new GhostButton(p, "关闭");
            closeButton.Location = new Point(776, 22);
            closeButton.Size = new Size(78, 36);
            closeButton.Click += delegate { Close(); };
            header.Controls.Add(closeButton);
            MouseEventHandler drag = delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) BeginDrag();
            };
            header.MouseDown += drag;
            title.MouseDown += drag;
            subtitle.MouseDown += drag;

            footer = new Panel { BackColor = p.Surface, Location = new Point(0, 658), Size = new Size(880, 122) };
            footerLine = new Panel { BackColor = p.Border, Location = new Point(0, 0), Size = new Size(880, 1) };
            footer.Controls.Add(footerLine);
            statusLabel = new Label
            {
                AutoSize = false, AutoEllipsis = true, BackColor = Color.Transparent, ForeColor = p.Text,
                Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold), Location = new Point(28, 10), Size = new Size(520, 22)
            };
            detailLabel = new Label
            {
                AutoSize = false, BackColor = Color.Transparent, ForeColor = p.Muted,
                Font = new Font("Microsoft YaHei UI", 8.7f), Location = new Point(28, 32), Size = new Size(520, 44)
            };
            progress = new VoiceProgress(p) { Location = new Point(28, 92), Size = new Size(500, 10), Visible = false };
            refreshButton = new GhostButton(p, "重新检查");
            refreshButton.Location = new Point(590, 70);
            refreshButton.Size = new Size(112, 36);
            refreshButton.Visible = false;
            refreshButton.Click += delegate { BeginLoad(); };
            applyButton = new AccentButton(p, "更新并部署");
            applyButton.Location = new Point(714, 70);
            applyButton.Size = new Size(140, 36);
            applyButton.Click += delegate { Apply(); };
            footer.Controls.Add(statusLabel);
            footer.Controls.Add(detailLabel);
            footer.Controls.Add(progress);
            footer.Controls.Add(refreshButton);
            footer.Controls.Add(applyButton);

            body = new FlowLayoutPanel
            {
                Location = new Point(0, 86), Size = new Size(880, 572), FlowDirection = FlowDirection.TopDown,
                WrapContents = false, AutoScroll = true, BackColor = p.Bg,
                Padding = new Padding(24, 18, 12, 22), TabStop = false
            };
            Controls.Add(body);
            Controls.Add(header);
            Controls.Add(footer);
            body.Resize += delegate { FitCards(); };
            Shown += delegate { BeginLoad(); };
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Rectangle area = Screen.FromControl(Owner ?? this).WorkingArea;
            int width = Math.Min(880, Math.Max(700, area.Width - 48));
            int height = Math.Min(780, Math.Max(600, area.Height - 40));
            ClientSize = new Size(width, height);
            LayoutChrome();
            FitCards();
        }

        private void BeginDrag()
        {
            try
            {
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, new IntPtr(HTCAPTION), IntPtr.Zero);
            }
            catch { }
        }

        private void LayoutChrome()
        {
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            header.Width = w;
            headerLine.Width = w;
            footer.Width = w;
            footerLine.Width = w;
            footer.Top = h - footer.Height;
            body.Bounds = new Rectangle(0, header.Height, w, Math.Max(0, footer.Top - header.Height));
            closeButton.Left = Math.Max(12, w - 24 - closeButton.Width);
            applyButton.Left = Math.Max(12, w - 26 - applyButton.Width);
            refreshButton.Left = Math.Max(12, applyButton.Left - 10 - refreshButton.Width);
            int labelsRight = (refreshButton.Visible ? refreshButton.Left : applyButton.Left) - 18;
            int leftWidth = Math.Max(160, labelsRight - 28);
            statusLabel.Width = leftWidth;
            detailLabel.Width = leftWidth;
            progress.Width = Math.Max(100, leftWidth);
        }

        private int BodyWidth()
        {
            return Math.Max(320, body.ClientSize.Width - body.Padding.Horizontal - 2);
        }

        private CardPanel NewCard(int height)
        {
            CardPanel card = new CardPanel(p, 0)
            {
                Width = cardWidth, Height = height, Margin = new Padding(0, 0, 0, 10), BackColor = p.Bg
            };
            body.Controls.Add(card);
            return card;
        }

        private void FitCards()
        {
            int w = BodyWidth();
            if (w == cardWidth) return;
            cardWidth = w;
            foreach (Control c in body.Controls) if (c is CardPanel) c.Width = cardWidth;
        }

        private void FitWraps()
        {
            cardWidth = BodyWidth();
            foreach (Control c in body.Controls) if (c is CardPanel) c.Width = cardWidth;
        }

        private static Label TextBlock(Control parent, string text, float size, bool bold, Color color, int x, int y, int width)
        {
            Label label = new Label
            {
                AutoSize = false, Text = text, Font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
                ForeColor = color, BackColor = Color.Transparent, UseMnemonic = false, Location = new Point(x, y), Size = new Size(width, 20)
            };
            Size measured = TextRenderer.MeasureText(text, label.Font, new Size(Math.Max(40, width), 10000), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
            label.Height = Math.Max(label.Font.Height, measured.Height + 4);
            parent.Controls.Add(label);
            return label;
        }

        private static Label OneLine(Control parent, string text, float size, bool bold, Color color, int x, int y, int width)
        {
            Label label = new Label
            {
                AutoSize = false, AutoEllipsis = true, Text = text, Font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
                ForeColor = color, BackColor = Color.Transparent, Location = new Point(x, y), Size = new Size(width, size >= 10f ? 26 : 22)
            };
            parent.Controls.Add(label);
            return label;
        }

        private void ClearBody()
        {
            boxes.Clear();
            boxStates.Clear();
            builtinStates.Clear();
            while (body.Controls.Count > 0)
            {
                Control c = body.Controls[0];
                body.Controls.RemoveAt(0);
                c.Dispose();
            }
            body.AutoScrollPosition = new Point(0, 0);
        }

        private void SetStatus(string status, string detail)
        {
            statusLabel.Text = status ?? "";
            detailLabel.Text = detail ?? "";
        }

        private void BeginLoad()
        {
            if (loading || busy) return;
            loading = true;
            resultNote = null;
            data = null;
            refreshButton.Visible = false;
            applyButton.Visible = false;
            applyButton.Enabled = false;
            progress.Visible = false;
            SetStatus("正在获取词库清单…", "正在检查 CNB 与 GitHub 的数据发布，并读取当前在用的 " + (pro ? "Pro" : "Base") + " 方案状态；不会下载或改动任何词库。");
            ClearBody();
            CardPanel card = NewCard(106);
            OneLine(card, "正在获取清单", 11f, true, p.Text, 24, 18, cardWidth - 48);
            TextBlock(card, "清单读取失败时会自动切换另一个下载源。此步骤只读；在本窗口点击「更新并部署」之前不会下载词库、停止服务或改动方案。", 9f, false, p.Muted, 24, 50, cardWidth - 48);
            LayoutChrome();
            int token = ++generation;
            Thread thread = new Thread(delegate() { LoadInBackground(token); });
            thread.IsBackground = true;
            thread.Start();
        }

        private void LoadInBackground(int token)
        {
            LoadedData loaded = new LoadedData();
            try
            {
                try { loaded.State = WanxiangExtras.LoadState(root, targetId) ?? new WanxiangExtrasState(); }
                catch { loaded.State = new WanxiangExtrasState(); }
                if (pro)
                {
                    try
                    {
                        loaded.AuxCode = WanxiangExtras.ResolveAuxCode(root, targetId, targetDir, seedOverride);
                        if (string.IsNullOrEmpty(loaded.AuxCode)) loaded.AuxCode = loaded.State.AuxCode ?? "";
                    }
                    catch { loaded.AuxCode = loaded.State.AuxCode ?? ""; }
                }
                string error;
                string source;
                List<WanxiangExtraEntry> entries = WanxiangExtras.FetchManifest(out error, out source);
                loaded.Source = source ?? "";
                if (entries == null)
                {
                    loaded.Error = string.IsNullOrEmpty(error) ? "没有从 CNB 或 GitHub 获取到清单。" : error;
                }
                else
                {
                    loaded.Entries = entries;
                    loaded.Statuses = WanxiangExtras.Preview(root, targetId, loaded.AuxCode, entries, WanxiangMount.EnabledIds(targetDir, targetId));
                }
            }
            catch (Exception ex) { loaded.Error = ex.Message; }
            Post(delegate
            {
                if (closing || token != generation) return;
                loading = false;
                ApplyLoaded(loaded);
            });
        }

        private void ApplyLoaded(LoadedData loaded)
        {
            data = loaded;
            BuildLoadedUi();
        }

        private void BuildLoadedUi()
        {
            ClearBody();
            refreshButton.Visible = false;
            applyButton.Visible = true;
            progress.Visible = false;
            progress.Value = 0;
            if (!string.IsNullOrEmpty(data.Error))
            {
                CardPanel error = NewCard(160);
                OneLine(error, "暂时无法获取词库清单", 11.5f, true, p.Danger, 24, 18, cardWidth - 48);
                Label reason = TextBlock(error, data.Error, 9.2f, false, p.Text, 24, 52, cardWidth - 48);
                Label hint = TextBlock(error, "请检查网络连接或代理后重试。本次没有改动任何词库或输入方案，当前词库仍会继续工作。", 8.8f, false, p.Muted, 24, reason.Bottom + 10, cardWidth - 48);
                error.Height = hint.Bottom + 20;
                refreshButton.Visible = true;
                SetStatus("获取清单失败", "未改动本机文件。请点击「重新检查」。");
                applyButton.Enabled = false;
                LayoutChrome();
                return;
            }
            BuildSummaryCard();
            List<WanxiangDictItemStatus> builtins = new List<WanxiangDictItemStatus>();
            List<WanxiangDictItemStatus> bamboo = new List<WanxiangDictItemStatus>();
            List<WanxiangDictItemStatus> extras = new List<WanxiangDictItemStatus>();
            foreach (WanxiangDictItemStatus s in data.Statuses)
            {
                if (!s.Applicable || s.Entry == null) continue;
                if (s.Entry.IsBuiltin) builtins.Add(s);
                else if (s.Entry.IsBamboo) bamboo.Add(s);
                else if (s.Entry.IsExtra) extras.Add(s);
            }
            Label bHead = UiKit.Label("内置词库 · " + builtins.Count + " 项（随数据同步发布，当前方案直接使用）", 10f, true, p.Text);
            bHead.BackColor = Color.Transparent;
            bHead.Margin = new Padding(4, 4, 0, 8);
            body.Controls.Add(bHead);
            foreach (WanxiangDictItemStatus s in builtins) BuildBuiltinCard(s);
            if (bamboo.Count > 0)
            {
                Label aHead = UiKit.Label("BambooIME 自有词库 · " + bamboo.Count + " 项（BambooUpdate 默认启用、BambooPopular 默认不启用；勾选切换启用状态；Base 使用原始文件，Pro 按当前辅助码派生 .pro）", 10f, true, p.Text);
                aHead.BackColor = Color.Transparent;
                aHead.Margin = new Padding(4, 10, 0, 8);
                body.Controls.Add(aHead);
                foreach (WanxiangDictItemStatus s in bamboo) BuildExtraCard(s);
            }
            Label eHead = UiKit.Label("可选扩展词库 · " + extras.Count + " 项（勾选后随本次更新启用，取消勾选将停用）", 10f, true, p.Text);
            eHead.BackColor = Color.Transparent;
            eHead.Margin = new Padding(4, 10, 0, 8);
            body.Controls.Add(eHead);
            foreach (WanxiangDictItemStatus s in extras) BuildExtraCard(s);
            LayoutChrome();
            FitWraps();
            SetInputsEnabled(true);
            UpdateSummary();
        }

        private void BuildSummaryCard()
        {
            CardPanel summary = NewCard(pro ? 128 : 104);
            OneLine(summary, "当前在用方案：" + targetId, 11f, true, p.Text, 24, 14, cardWidth - 48);
            string source = string.IsNullOrEmpty(data.Source) ? "数据发布" : data.Source;
            Label first = TextBlock(summary, "清单来源：" + source + " · 内置 " + WanxiangExtras.BuiltinIds.Length + " 份，BambooIME 自有词库 " + WanxiangExtras.BambooIds.Length + " 份，可选扩展 " + WanxiangExtras.ExtraIds.Length + " 份。"
                + (pro ? "Pro 使用 10 份内置：abbrev / en / mixed 直接使用原始词典，其余 7 份与已启用的自有词库按当前辅助码重新生成；已启用扩展也会保留。" : "Base 使用全部 11 份内置原始词典、自有词库与已启用的可选扩展。"), 8.9f, false, p.Muted, 24, 44, cardWidth - 48);
            if (pro)
            {
                string auxText = string.IsNullOrEmpty(data.AuxCode)
                    ? "未检测到当前 Pro 辅助码：派生词库无法更新；请先在辅助码/方案设置中确认 Pro 辅助码。"
                    : "当前 Pro 辅助码：" + data.AuxCode + "（含自定义）。更新时 7 份内置派生词库与已启用的自有词库会按该辅助码重新生成，不会把无注释原始词典直接当作 Pro 词典写入。";
                TextBlock(summary, auxText, 8.9f, false, string.IsNullOrEmpty(data.AuxCode) ? p.Danger : p.Muted, 24, first.Bottom + 6, cardWidth - 48);
            }
        }

        private static string Fingerprint(WanxiangExtraEntry entry)
        {
            string fp = string.IsNullOrEmpty(entry.Sha256) ? "" : entry.Sha256;
            if (fp.Length > 12) fp = fp.Substring(0, 12);
            return "源 SHA-256 " + (fp.Length > 0 ? fp + "…" : "未提供") + " · " + DataStore.FormatBytes(entry.Size);
        }

        private static string DetailLine(WanxiangExtraEntry entry)
        {
            string purpose = string.IsNullOrEmpty(entry.Purpose) ? "" : entry.Purpose + " · ";
            return purpose + "本地：" + (string.IsNullOrEmpty(entry.Path) ? entry.TargetBase : entry.Path) + " · " + Fingerprint(entry);
        }

        private void BuildBuiltinCard(WanxiangDictItemStatus s)
        {
            WanxiangExtraEntry entry = s.Entry;
            CardPanel card = NewCard(82);
            OneLine(card, entry.Name, 10.5f, true, p.Text, 24, 14, cardWidth - 200);
            Label state = new Label
            {
                AutoSize = false, TextAlign = ContentAlignment.MiddleRight, BackColor = Color.Transparent,
                Font = new Font("Microsoft YaHei UI", 8.7f, FontStyle.Bold), Location = new Point(cardWidth - 170, 16), Size = new Size(146, 24)
            };
            card.Controls.Add(state);
            builtinStates[entry.Id] = state;
            OneLine(card, DetailLine(entry), 8.5f, false, p.Muted, 44, 46, cardWidth - 92);
            UpdateBuiltinState(s, state);
        }

        private void UpdateBuiltinState(WanxiangDictItemStatus s, Label state)
        {
            string label;
            Color color;
            if (s.Current) { label = "已是最新"; color = p.Accent; }
            else { label = s.Cached ? "可更新 · 已下载" : "可更新"; color = p.Danger; }
            state.Text = label;
            state.ForeColor = color;
            state.AccessibleName = s.Entry.Name + "：" + label;
        }

        private void BuildExtraCard(WanxiangDictItemStatus s)
        {
            WanxiangExtraEntry entry = s.Entry;
            CardPanel card = NewCard(92);
            CheckBox box = new CheckBox
            {
                AutoSize = false, BackColor = p.Surface, ForeColor = p.Text, UseVisualStyleBackColor = false,
                FlatStyle = FlatStyle.Standard, Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold),
                Text = entry.Name, Location = new Point(20, 14), Size = new Size(cardWidth - 200, 28), Checked = s.Enabled
            };
            box.AccessibleName = "启用 " + entry.Name;
            box.AccessibleDescription = DetailLine(entry);
            Label state = new Label
            {
                AutoSize = false, TextAlign = ContentAlignment.MiddleRight, BackColor = Color.Transparent,
                Font = new Font("Microsoft YaHei UI", 8.7f, FontStyle.Bold), Location = new Point(cardWidth - 170, 16), Size = new Size(146, 24)
            };
            OneLine(card, DetailLine(entry), 8.5f, false, p.Muted, 44, 48, cardWidth - 92);
            box.CheckedChanged += delegate
            {
                if (busy || loading) return;
                UpdateExtraState(s, box.Checked, state);
                resultNote = null;
                UpdateSummary();
            };
            UpdateExtraState(s, s.Enabled, state);
            card.Controls.Add(box);
            card.Controls.Add(state);
            boxes[entry.Id] = box;
            boxStates[entry.Id] = state;
        }

        private void UpdateExtraState(WanxiangDictItemStatus s, bool enabled, Label state)
        {
            string label;
            Color color;
            if (enabled)
            {
                if (s.Current) { label = "已启用 · 已是最新"; color = p.Accent; }
                else { label = "已启用 · 可更新"; color = p.Danger; }
            }
            else
            {
                label = s.Current ? "未启用 · 已下载" : "未启用";
                color = p.Muted;
            }
            state.Text = label;
            state.ForeColor = color;
            state.AccessibleName = s.Entry.Name + "：" + label;
        }

        private void SetInputsEnabled(bool enabled)
        {
            foreach (CheckBox box in boxes.Values) box.Enabled = enabled;
        }

        private List<string> EnabledIds()
        {
            List<string> ids = new List<string>();
            if (data == null) return ids;
            foreach (WanxiangDictItemStatus s in data.Statuses)
            {
                if (s.Entry == null || !(s.Entry.IsExtra || s.Entry.IsBamboo) || !s.Applicable) continue;
                CheckBox box;
                if (boxes.TryGetValue(s.Entry.Id, out box) && box.Checked) ids.Add(s.Entry.Id);
            }
            return ids;
        }

        /// <summary>与 CommitDictUpdates 的 BuildPlan 保持一致：统计本次会写入/停用的文件数与启用数。</summary>
        private void CountPending(out int builtinPending, out int bambooPending, out int extraPending, out int extraEnabled, out long bytes)
        {
            builtinPending = 0;
            bambooPending = 0;
            extraPending = 0;
            extraEnabled = 0;
            bytes = 0;
            if (data == null || data.Statuses == null) return;
            bool auxChanged = pro && !string.Equals((data.State == null ? "" : data.State.AuxCode) ?? "", data.AuxCode ?? "", StringComparison.Ordinal);
            HashSet<string> was = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in WanxiangMount.EnabledIds(targetDir, targetId)) was.Add(id);
            foreach (WanxiangDictItemStatus s in data.Statuses)
            {
                if (!s.Applicable || s.Entry == null) continue;
                if (s.Entry.IsBuiltin)
                {
                    bool derived = pro && !WanxiangExtras.TargetIsPassthrough(targetId, s.Entry);
                    if (!s.Current || (derived && auxChanged)) { builtinPending++; bytes += s.Entry.Size; }
                    continue;
                }
                if (!s.Entry.IsExtra && !s.Entry.IsBamboo) continue;
                CheckBox box;
                bool on = boxes.TryGetValue(s.Entry.Id, out box) ? box.Checked : s.Enabled;
                bool wasOn = was.Contains(s.Entry.Id);
                if (on)
                {
                    if (s.Entry.IsExtra) extraEnabled++;
                    bool derived = pro && !WanxiangExtras.TargetIsPassthrough(targetId, s.Entry);
                    if (!s.Current || !wasOn || (derived && auxChanged))
                    {
                        if (s.Entry.IsBamboo) bambooPending++; else extraPending++;
                        bytes += s.Entry.Size;
                    }
                }
                else if (wasOn)
                {
                    if (s.Entry.IsBamboo) bambooPending++; else extraPending++;
                }
            }
            // 只启用了扩展也会改变 top dictionary 的 import_tables：没有文件级待更新但启用集变化也算待更新。
            if (bambooPending == 0 && extraPending == 0 && data.State != null)
            {
                HashSet<string> now = new HashSet<string>(StringComparer.Ordinal);
                foreach (string id in EnabledIds()) now.Add(id);
                if (!was.SetEquals(now))
                {
                    bool bambooDiff = false;
                    foreach (string id in WanxiangExtras.BambooIds)
                        if (was.Contains(id) != now.Contains(id)) bambooDiff = true;
                    if (bambooDiff) bambooPending = 1; else extraPending = Math.Max(1, now.Count);
                }
            }
        }

        private bool CanApply()
        {
            if (busy || loading || data == null || !string.IsNullOrEmpty(data.Error)) return false;
            if (data.Statuses == null || data.Statuses.Count == 0) return false;
            if (pro && string.IsNullOrEmpty(data.AuxCode)) return false;
            int b, bp, e, enabled;
            long bytes;
            CountPending(out b, out bp, out e, out enabled, out bytes);
            return b > 0 || bp > 0 || e > 0;
        }

        private void UpdateSummary()
        {
            if (data == null) return;
            applyButton.Enabled = CanApply();
            if (loading || busy) return;
            if (!string.IsNullOrEmpty(resultNote))
            {
                SetStatus("操作完成", resultNote);
                return;
            }
            if (!string.IsNullOrEmpty(data.Error)) return;
            if (pro && string.IsNullOrEmpty(data.AuxCode))
            {
                SetStatus("无法确定 Pro 辅助码", "未检测到当前 Pro 方案的辅助码。请先在辅助码/方案设置中确认后重新打开本页；不会下载或改动任何文件。");
                return;
            }
            int b, bp, e, enabled;
            long bytes;
            CountPending(out b, out bp, out e, out enabled, out bytes);
            if (b == 0 && bp == 0 && e == 0)
            {
                SetStatus("全部已是最新", "当前 " + (pro ? "Pro" : "Base") + " 方案在用的词库与清单一致，无需更新。可在上方勾选或取消自有词库与可选扩展词库。");
            }
            else
            {
                SetStatus("待更新 · 内置 " + b + " 份，自有词库 " + bp + " 项，可选扩展 " + e + " 项（已启用 " + enabled + " 项）",
                    "点击「更新并部署」后才会先下载并校验，再停服务、备份、删除旧词库 → 复制新文件 → 部署；失败会自动回滚。约需下载 " + DataStore.FormatBytes(bytes) + "。");
            }
        }

        private void Post(MethodInvoker action)
        {
            if (closing || IsDisposed) return;
            try
            {
                if (!IsHandleCreated) return;
                BeginInvoke(action);
            }
            catch (InvalidOperationException) { }
        }

        private void Apply()
        {
            if (!CanApply()) return;
            List<WanxiangExtraEntry> snapshot = new List<WanxiangExtraEntry>();
            foreach (WanxiangExtraEntry entry in data.Entries) snapshot.Add(entry.Copy());
            List<string> enabledIds = EnabledIds();
            string auxCode = pro ? (data.AuxCode ?? "") : "";
            busy = true;
            resultNote = null;
            progress.Visible = true;
            progress.Value = 0;
            refreshButton.Enabled = false;
            applyButton.Enabled = false;
            closeButton.Enabled = false;
            SetInputsEnabled(false);
            SetStatus("准备下载词库…", "正在开始手动更新；请稍候，更新期间不要关闭设置程序。");
            Thread thread = new Thread(delegate() { CommitInBackground(snapshot, enabledIds, auxCode); });
            thread.IsBackground = true;
            thread.Start();
        }

        private void CommitInBackground(List<WanxiangExtraEntry> entries, List<string> enabledIds, string auxCode)
        {
            WanxiangDictOutcome outcome = null;
            try
            {
                WanxiangDictProgress callback = delegate(string phase, int index, int total, string name, long done, long totalBytes)
                {
                    Post(delegate { UpdateProgress(phase, index, total, name, done, totalBytes); });
                };
                Func<ToolResult> deployNow = deploy;
                Func<bool> running = delegate { return RimeBridge.IsServerRunning(); };
                Func<ToolResult> stop = delegate { return RimeBridge.StopInputServices(); };
                Action start = delegate { RimeBridge.StartServer(true); };
                outcome = WanxiangExtras.CommitDictUpdates(root, targetId, auxCode, entries, enabledIds, deployNow,
                    running, stop, start, seedOverride, callback);
            }
            catch (Exception ex)
            {
                outcome = new WanxiangDictOutcome();
                outcome.Error = ex.Message;
            }
            WanxiangDictOutcome captured = outcome;
            Post(delegate { Finish(captured); });
        }

        private void UpdateProgress(string phase, int index, int total, string name, long done, long totalBytes)
        {
            if (closing || !busy) return;
            switch (phase)
            {
                case "preview":
                    SetStatus("正在比较词库状态…", "只读检查，不改动任何文件。");
                    break;
                case "download":
                    SetStatus("正在下载 " + index + "/" + total + " · " + name,
                        done > 0 && totalBytes > 0
                            ? "已下载 " + DataStore.FormatBytes(done) + " / " + DataStore.FormatBytes(totalBytes) + "；完成后逐文件校验大小、SHA-256 与格式。"
                            : "正在连接下载源并校验大小、SHA-256 与格式；校验失败不会改动现有词库。");
                    int percent = total > 0 ? (int)Math.Max(0, Math.Min(100, (index - 1) * 100 / total)) : 0;
                    if (totalBytes > 0 && done > 0) percent = (int)Math.Max(0, Math.Min(100, ((index - 1) * 100 + (int)(done * 100 / totalBytes)) / total));
                    progress.Value = Math.Max(0, Math.Min(100, percent));
                    break;
                case "build":
                    SetStatus("正在校验并生成词库…", pro ? "Base 原始词典直接使用；Pro 的 7 份内置派生词库与已启用自有词库按当前辅助码重新生成，已启用扩展一并保留。" : "正在校验内置原始词库并准备替换文件。");
                    progress.Value = 100;
                    break;
                case "stop":
                    SetStatus("正在停止输入法服务…", "文件尚未改动；若无法停止服务会直接结束，不会写入半套词库。");
                    break;
                case "backup":
                    SetStatus("正在备份旧词库与方案状态…", "备份保存在本机数据根的临时目录；失败时用于完整恢复。");
                    break;
                case "apply":
                    SetStatus("正在替换词库文件…", "先删除旧词库文件，再复制新文件；随后调用输入法部署。");
                    break;
                case "deploy":
                    SetStatus("正在部署输入法方案…", "部署失败会自动恢复旧词库、旧状态并重新部署。");
                    break;
                case "start":
                    SetStatus("正在重新启动输入法服务…", "词库已替换并部署完成。");
                    break;
                case "done":
                    progress.Value = 100;
                    break;
            }
        }

        private void Finish(WanxiangDictOutcome outcome)
        {
            if (closing) return;
            busy = false;
            closeButton.Enabled = true;
            refreshButton.Enabled = true;
            SetInputsEnabled(true);
            progress.Visible = false;
            if (outcome != null && outcome.Ok)
            {
                if (outcome.Changed)
                {
                    ChangesMade = true;
                    Deployed = outcome.Deployed;
                    string summary = "已更新并部署：" + outcome.FilesWritten + " 个文件写入";
                    string detail = "";
                    if (outcome.BuiltinUpdated > 0) detail += "内置 " + outcome.BuiltinUpdated + " 份";
                    if (outcome.BambooUpdated > 0) detail += (detail.Length > 0 ? "、" : "") + "自有词库 " + outcome.BambooUpdated + " 项";
                    if (outcome.ExtrasUpdated > 0) detail += (detail.Length > 0 ? "、" : "") + "扩展 " + outcome.ExtrasUpdated + " 项";
                    if (detail.Length > 0) summary += "（" + detail + "）";
                    summary += "。";
                    if (!string.IsNullOrEmpty(outcome.Warning)) summary += " 提示：" + outcome.Warning;
                    ResultSummary = summary;
                    resultNote = summary;
                    try { data.State = WanxiangExtras.LoadState(root, targetId) ?? data.State; } catch { }
                    DialogResult = DialogResult.OK;
                    Close();
                    return;
                }
                resultNote = "当前方案在用的词库均为最新，没有下载或改动任何词库。";
                UpdateSummary();
            }
            else
            {
                string error = outcome == null || string.IsNullOrEmpty(outcome.Error) ? "更新词库时发生未知错误。" : outcome.Error;
                string restored = outcome != null && outcome.Restored
                    ? "\r\n已恢复旧词库文件与旧状态，并重新部署旧方案。"
                    : "\r\n现有词库文件尚未改动。";
                statusLabel.Text = "更新失败";
                detailLabel.Text = error + restored;
                UpdateSummary();
                statusLabel.Text = "更新失败";
                detailLabel.Text = error + restored;
            }
        }

        private void UpdateApplyOnly()
        {
            applyButton.Enabled = CanApply();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (busy)
            {
                e.Cancel = true;
                SetStatus("正在更新并部署，请稍候…", "此时关闭可能中断词库替换与部署，因此请等待本次操作完成。");
                return;
            }
            closing = true;
            base.OnFormClosing(e);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyRoundRegion();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ApplyRoundRegion();
        }

        private void ApplyRoundRegion()
        {
            if (!IsHandleCreated || Width <= 0 || Height <= 0) return;
            using (GraphicsPath path = UiKit.RoundRect(new Rectangle(0, 0, Width, Height), 12))
                Region = new Region(path);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = UiKit.RoundRect(new Rectangle(0, 0, Width - 1, Height - 1), 12))
            using (Pen pen = new Pen(p.Border, 1f))
                e.Graphics.DrawPath(pen, path);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape && !busy) Close();
        }
    }
}
