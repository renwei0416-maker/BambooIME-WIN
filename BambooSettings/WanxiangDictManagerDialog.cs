using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// “词库管理…”模态页：列出万象受管主方案的核心词库（锁定）、BambooIME 自有词库与可选扩展
    /// （由程序托管，保存在 bamboo.dict.yaml 的两个标记之间），以及用户写在托管块之外的
    /// `- X` / `#- X` 词库行。程序只重写托管块；托管块之外的行原样保留，不校验、不整理。
    /// 用户手动勾选自己的词库行时只翻转该行的 `#`。保存后重新部署；部署失败时恢复保存前的文件。
    /// </summary>
    public class WanxiangDictManagerDialog : Form
    {
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HTCAPTION = 2;

        /// <summary>程序托管的词库条目（自有词库 / 可选扩展）：勾选结果写入托管块。</summary>
        private sealed class Row
        {
            public string Id;
            public string Item;
            public string Name;
            public bool Managed;
            public bool Available;
            public bool Initial;
            public CheckBox Box;
        }

        /// <summary>用户自己写在托管块之外的词库行：勾选只翻转该行的 `#`。</summary>
        private sealed class UserEntry
        {
            public UserDictRow Row;
            public string Name;
            public bool Initial;
            public CheckBox Box;
            public Label StateLabel;
        }

        private readonly Palette p;
        private readonly string root;
        private readonly string targetId;
        private readonly string targetDir;
        private readonly bool pro;
        private readonly Func<ToolResult> deployNow;

        private readonly Panel header;
        private readonly Panel footer;
        private readonly Panel headerLine;
        private readonly Panel footerLine;
        private readonly FlowLayoutPanel body;
        private readonly Button closeButton;
        private readonly Button saveButton;
        private readonly Button cancelButton;
        private readonly Label statusLabel;
        private readonly Label detailLabel;

        private readonly List<Row> rows = new List<Row>();
        private readonly List<UserEntry> userRows = new List<UserEntry>();
        private readonly List<string> coreItems = new List<string>();
        private readonly List<string> initialLayers = new List<string>();
        private string initialText;
        private bool busy;
        private int cardWidth = 760;

        public bool ChangesMade { get; private set; }
        public bool Deployed { get; private set; }

        public WanxiangDictManagerDialog(Form owner, string targetId, string targetDir, Func<ToolResult> deploy)
        {
            if (owner == null) throw new ArgumentNullException("owner");
            p = owner is MainForm ? ((MainForm)owner).P : Palette.Load("", false);
            root = DataStore.Root;
            this.targetId = targetId ?? "";
            this.targetDir = targetDir ?? "";
            this.deployNow = deploy;
            pro = this.targetId == WanxiangCatalog.ProId;

            Text = "词库管理 — BambooIME";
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
            Panel accent = new Panel { BackColor = p.Accent, Location = new Point(28, 22), Size = new Size(4, 24) };
            header.Controls.Add(accent);
            Label title = UiKit.Label("词库管理", 15f, true, p.Text);
            title.Location = new Point(42, 18);
            header.Controls.Add(title);
            Label subtitle = UiKit.Label("核心词库随方案提供；自有词库与可选扩展由程序托管（只改 bamboo.dict.yaml 里的托管块）；你自己加的词库行可以在这里手动启停。", 9f, false, p.Muted);
            subtitle.Location = new Point(42, 52);
            header.Controls.Add(subtitle);
            closeButton = new GhostButton(p, "关闭");
            closeButton.Location = new Point(776, 22);
            closeButton.Size = new Size(78, 36);
            closeButton.Click += delegate { Close(); };
            header.Controls.Add(closeButton);
            headerLine = new Panel { BackColor = p.Border, Location = new Point(0, 85), Size = new Size(880, 1) };
            header.Controls.Add(headerLine);
            MouseEventHandler drag = delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) BeginDrag();
            };
            header.MouseDown += drag;
            title.MouseDown += drag;
            subtitle.MouseDown += drag;

            footer = new Panel { BackColor = p.Surface, Location = new Point(0, 668), Size = new Size(880, 112) };
            footerLine = new Panel { BackColor = p.Border, Location = new Point(0, 0), Size = new Size(880, 1) };
            footer.Controls.Add(footerLine);
            statusLabel = new Label
            {
                AutoSize = false, AutoEllipsis = true, BackColor = Color.Transparent, ForeColor = p.Text,
                Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold), Location = new Point(28, 12), Size = new Size(520, 22)
            };
            detailLabel = new Label
            {
                AutoSize = false, BackColor = Color.Transparent, ForeColor = p.Muted,
                Font = new Font("Microsoft YaHei UI", 8.7f), Location = new Point(28, 36), Size = new Size(520, 46)
            };
            cancelButton = new GhostButton(p, "取消");
            cancelButton.Location = new Point(596, 58);
            cancelButton.Size = new Size(96, 36);
            cancelButton.Click += delegate { if (!busy) Close(); };
            saveButton = new AccentButton(p, "保存并部署");
            saveButton.Location = new Point(702, 58);
            saveButton.Size = new Size(152, 36);
            saveButton.Enabled = false;
            saveButton.Click += delegate { SaveAndDeploy(); };
            footer.Controls.Add(statusLabel);
            footer.Controls.Add(detailLabel);
            footer.Controls.Add(cancelButton);
            footer.Controls.Add(saveButton);

            body = new FlowLayoutPanel
            {
                Location = new Point(0, 86), Size = new Size(880, 582), FlowDirection = FlowDirection.TopDown,
                WrapContents = false, AutoScroll = true, BackColor = p.Bg,
                Padding = new Padding(24, 18, 12, 22), TabStop = false
            };
            Controls.Add(body);
            Controls.Add(header);
            Controls.Add(footer);

            body.SizeChanged += delegate { FitCards(); };
            body.Resize += delegate { FitCards(); };

            statusLabel.Text = "正在读取当前词库…";
            try { BuildContent(); }
            catch (Exception ex)
            {
                statusLabel.Text = "读取词库失败";
                detailLabel.Text = ex.Message;
            }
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
            cardWidth = w;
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

        private static string ItemOfRelative(string rel)
        {
            if (string.IsNullOrEmpty(rel)) return "";
            return rel.EndsWith(".dict.yaml", StringComparison.OrdinalIgnoreCase) ? rel.Substring(0, rel.Length - ".dict.yaml".Length) : rel;
        }

        private string RelativeOfItem(string item)
        {
            return item.Replace('/', Path.DirectorySeparatorChar) + ".dict.yaml";
        }

        private bool AvailableAt(string item)
        {
            try
            {
                string rel = RelativeOfItem(item);
                if (rel.IndexOf("..", StringComparison.Ordinal) >= 0) return false;
                return File.Exists(Path.Combine(targetDir, rel.Replace('/', Path.DirectorySeparatorChar)));
            }
            catch { return false; }
        }

        /// <summary>
        /// 用户自己那条词库的显示名：读词库头部的 name: 字段（只读、尽力而为）。
        /// 文件不在、读不了或没有 name: 就显示条目路径，不报错。
        /// </summary>
        private string DictDisplayName(string item)
        {
            try
            {
                string rel = RelativeOfItem(item).Replace('/', Path.DirectorySeparatorChar);
                if (rel.IndexOf("..", StringComparison.Ordinal) >= 0) return item;
                List<string> bases = new List<string>();
                bases.Add(targetDir);
                try
                {
                    string parent = Path.GetDirectoryName((targetDir ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (!string.IsNullOrEmpty(parent)) bases.Add(parent);
                }
                catch { }
                foreach (string b in bases)
                {
                    string path = Path.Combine(b, rel);
                    if (!File.Exists(path)) continue;
                    int n = 0;
                    foreach (string line in File.ReadLines(path))
                    {
                        if (++n > 80) break;
                        Match m = Regex.Match(line, @"^name\s*:\s*(.+)$");
                        if (!m.Success) continue;
                        string value = m.Groups[1].Value.Trim();
                        int hash = value.IndexOf(" #", StringComparison.Ordinal);
                        if (hash >= 0) value = value.Substring(0, hash).Trim();
                        if (value.Length >= 2 && ((value[0] == '"' && value[value.Length - 1] == '"') || (value[0] == '\'' && value[value.Length - 1] == '\'')))
                            value = value.Substring(1, value.Length - 2).Trim();
                        if (value.Length > 0) return value;
                        break;
                    }
                }
            }
            catch { }
            return item;
        }

        private void BuildContent()
        {
            WanxiangExtrasState state = null;
            try { state = WanxiangExtras.LoadState(root, targetId); } catch { }
            if (state == null) state = new WanxiangExtrasState();
            Dictionary<string, WanxiangExtraEntry> entries = new Dictionary<string, WanxiangExtraEntry>(StringComparer.Ordinal);
            foreach (WanxiangExtraEntry entry in state.Entries)
                if (entry != null && !string.IsNullOrEmpty(entry.Id) && !entries.ContainsKey(entry.Id)) entries[entry.Id] = entry;

            string topPath = Path.Combine(targetDir, WanxiangMount.TopDictName(targetId));
            string topText = "";
            try { if (File.Exists(topPath)) topText = File.ReadAllText(topPath); } catch { }
            coreItems.Clear();
            coreItems.AddRange(WanxiangMount.CoreItems(targetId, topText));
            initialLayers.Clear();
            initialLayers.AddRange(WanxiangMount.LayerItems(targetDir, targetId));
            HashSet<string> initiallyEnabled = new HashSet<string>(EnabledIdsOf(initialLayers), StringComparer.Ordinal);
            HashSet<string> knownItems = new HashSet<string>(StringComparer.Ordinal);
            foreach (string item in coreItems) knownItems.Add(item);
            knownItems.Add(WanxiangMount.DictName);
            knownItems.Add("wanxiang");
            knownItems.Add("wanxiang_pro");

            // 概要
            CardPanel summary = NewCard(118);
            OneLine(summary, "当前方案：" + targetId + " · 主词库：bamboo.dict.yaml", 11f, true, p.Text, 24, 14, cardWidth - 48);
            Label note = TextBlock(summary, "程序只维护 bamboo.dict.yaml 里两个标记之间的托管块：核心词库（取自本方案顶层词库，不可取消）与下面的自有/扩展词库。"
                + "标记之外的行（包括你自己写的词库行、注释、空行）属于你，程序不修改、不校验、不整理。"
                + (pro ? " Pro 的派生词库按当前辅助码生成；t9 不用于 Pro。停用只会从托管块移除条目，已下载文件保留在本机，可随时重新启用。"
                       : " Base 使用原始词库文件；停用只会从托管块移除条目，已下载文件保留在本机，可随时重新启用。")
                + " 保存后会重新部署。", 8.9f, false, p.Muted, 24, 44, cardWidth - 48);
            summary.Height = note.Bottom + 16;

            // 核心词库
            CardPanel core = NewCard(90);
            OneLine(core, "核心词库（随方案提供，不能取消）", 11.5f, true, p.Text, 24, 14, cardWidth - 48);
            Label coreText = TextBlock(core, coreItems.Count == 0 ? "顶层词库没有可识别的 import_tables。" : string.Join("、", coreItems.ToArray()), 9f, false, p.Text, 24, 46, cardWidth - 48);
            core.Height = coreText.Bottom + 16;

            // 自有词库 + 扩展（程序托管）
            List<string> knownIds = new List<string>();
            knownIds.AddRange(WanxiangExtras.BambooIds);
            knownIds.AddRange(WanxiangExtras.ExtraIds);
            int managedCount = 0;
            foreach (string id in knownIds)
            {
                WanxiangExtraEntry entry;
                entries.TryGetValue(id, out entry);
                string rel;
                if (targetId == WanxiangCatalog.BaseId)
                    rel = entry != null && !string.IsNullOrEmpty(entry.TargetBase) ? entry.TargetBase : "dicts/" + id + ".dict.yaml";
                else
                    rel = entry != null && !string.IsNullOrEmpty(entry.TargetPro) ? entry.TargetPro : WanxiangExtras.ExpectedProTarget(id);
                if (string.IsNullOrEmpty(rel)) continue;
                string item = ItemOfRelative(rel);
                // Pro 升级过渡期：.pro 尚未生成时旧图层仍导入原始文件，此时勾选项也显示为原始文件，避免误报缺失。
                if (targetId == WanxiangCatalog.ProId && WanxiangExtras.IsBambooId(id))
                {
                    string rawItem = "dicts/" + id;
                    if (initialLayers.Contains(rawItem) &&
                        !File.Exists(Path.Combine(targetDir, "dicts", id + ".pro.dict.yaml")))
                        item = rawItem;
                }
                if (knownItems.Contains(item)) continue;
                knownItems.Add(item);
                string name = entry != null && !string.IsNullOrEmpty(entry.Name) ? entry.Name : id;
                Row row = new Row
                {
                    Id = id, Item = item, Name = name, Managed = true,
                    Initial = initialLayers.Contains(item) || initiallyEnabled.Contains(id),
                    Available = AvailableAt(item)
                };
                rows.Add(row);
                managedCount++;
            }

            CardPanel managed = NewCard(90);
            OneLine(managed, "BambooIME 自有词库与可选扩展（程序托管）", 11.5f, true, p.Text, 24, 14, cardWidth - 48);
            int y = 48;
            foreach (Row row in rows)
            {
                managed.Controls.Add(MakeCheckBox(row, y, managed));
                y += 30;
            }
            if (managedCount == 0) { TextBlock(managed, "没有可用的自有词库或可选扩展条目。", 9f, false, p.Muted, 24, 48, cardWidth - 48); y = 78; }
            managed.Height = y + 12;

            // 用户自己的词库行：只读展示 + 手动翻转 #
            List<UserDictRow> parsedUserRows = new List<UserDictRow>();
            initialText = null;
            try
            {
                string bambooPath = Path.Combine(targetDir, WanxiangMount.DictFile);
                if (File.Exists(bambooPath))
                {
                    initialText = File.ReadAllText(bambooPath);
                    RawYaml initialDoc = RawYaml.Parse(initialText);
                    parsedUserRows = WanxiangMount.ParseUserRows(initialDoc.Lines, targetId, coreItems);
                }
            }
            catch { parsedUserRows = new List<UserDictRow>(); }

            CardPanel own = NewCard(90);
            OneLine(own, "你配置的词库（托管块之外）", 11.5f, true, p.Text, 24, 14, cardWidth - 48);
            Label ownHint = TextBlock(own, "从 bamboo.dict.yaml 里逐行读出的你自己写的 `- X`（启用）与 `#- X`（停用）条目。勾选/取消只会把该行 `-` 前的 `#` 去掉或加上，其余内容、顺序、缩进都不动；程序不校验、不整理这些行。要新增词库请自己写进文件。", 8.9f, false, p.Muted, 24, 46, cardWidth - 48);
            y = ownHint.Bottom + 8;
            if (parsedUserRows.Count == 0)
            {
                TextBlock(own, "没有找到你自己添加的词库行。", 9f, false, p.Muted, 24, y, cardWidth - 48);
                y += 28;
            }
            foreach (UserDictRow parsed in parsedUserRows)
            {
                UserEntry ue = new UserEntry { Row = parsed, Name = DictDisplayName(parsed.Item), Initial = parsed.Enabled };
                userRows.Add(ue);
                own.Controls.Add(MakeUserCheckBox(ue, y, own));
                y += 30;
            }
            own.Height = y + 12;

            // 底部提示
            CardPanel foot = NewCard(74);
            Label footText = TextBlock(foot, "未下载的可选扩展需要先在「下载词库…」中更新入库后才能勾选；已启用的托管词库若文件缺失，请先取消勾选保存或重新下载。保存失败或部署失败时会用保存前的备份恢复 bamboo.dict.yaml。", 8.8f, false, p.Muted, 24, 16, cardWidth - 48);
            foot.Height = footText.Bottom + 16;

            statusLabel.Text = "词库设置";
            detailLabel.Text = "程序托管 " + rows.Count + " 条，你自己配置 " + userRows.Count + " 条。调整后点击「保存并部署」。";
            LayoutChrome();
            FitCards();
        }

        private CheckBox MakeCheckBox(Row row, int y, Control parent)
        {
            CheckBox box = new CheckBox
            {
                AutoSize = false, BackColor = p.Surface, ForeColor = p.Text, UseVisualStyleBackColor = false,
                FlatStyle = FlatStyle.Standard, Font = new Font("Microsoft YaHei UI", 9.8f, FontStyle.Bold),
                Text = row.Name, Location = new Point(22, y), Size = new Size(cardWidth - 150, 26), Checked = row.Initial
            };
            Label stateLabel = new Label
            {
                AutoSize = false, TextAlign = ContentAlignment.MiddleRight, BackColor = Color.Transparent,
                Font = new Font("Microsoft YaHei UI", 8.4f), ForeColor = p.Muted,
                Location = new Point(cardWidth - 130, y + 2), Size = new Size(112, 22),
                Text = row.Available ? "本地可用" : (row.Initial ? "文件缺失" : "未下载")
            };
            box.AccessibleName = "启用 " + row.Name;
            box.AccessibleDescription = "文件：" + RelativeOfItem(row.Item);
            box.Enabled = row.Available || row.Initial;
            box.CheckedChanged += delegate { UpdateState(); };
            row.Box = box;
            parent.Controls.Add(box);
            parent.Controls.Add(stateLabel);
            return box;
        }

        private CheckBox MakeUserCheckBox(UserEntry entry, int y, Control parent)
        {
            CheckBox box = new CheckBox
            {
                AutoSize = false, BackColor = p.Surface, ForeColor = p.Text, UseVisualStyleBackColor = false,
                FlatStyle = FlatStyle.Standard, Font = new Font("Microsoft YaHei UI", 9.8f, FontStyle.Bold),
                Text = entry.Name, Location = new Point(22, y), Size = new Size(cardWidth - 150, 26), Checked = entry.Initial
            };
            Label stateLabel = new Label
            {
                AutoSize = false, TextAlign = ContentAlignment.MiddleRight, BackColor = Color.Transparent,
                Font = new Font("Microsoft YaHei UI", 8.4f), ForeColor = p.Muted,
                Location = new Point(cardWidth - 130, y + 2), Size = new Size(112, 22),
                Text = entry.Initial ? "启用中" : "已停用"
            };
            box.AccessibleName = "启用 " + entry.Name;
            box.AccessibleDescription = "文件：" + RelativeOfItem(entry.Row.Item) + "；bamboo.dict.yaml 第 " + (entry.Row.LineIndex + 1) + " 行";
            box.CheckedChanged += delegate
            {
                stateLabel.Text = box.Checked ? "启用中" : "已停用";
                UpdateState();
            };
            entry.Box = box;
            entry.StateLabel = stateLabel;
            parent.Controls.Add(box);
            parent.Controls.Add(stateLabel);
            return box;
        }

        private void UpdateState()
        {
            bool changed = false;
            foreach (Row row in rows) if (row.Box != null && row.Box.Checked != row.Initial) { changed = true; break; }
            if (!changed)
                foreach (UserEntry entry in userRows) if (entry.Box != null && entry.Box.Checked != entry.Initial) { changed = true; break; }
            saveButton.Enabled = changed && !busy;
            if (changed) { statusLabel.Text = "有尚未保存的改动"; detailLabel.Text = "点击「保存并部署」：托管块会被重写，你自己那几行的 `#` 会按勾选翻转，其余内容不变。"; }
        }

        /// <summary>只合成程序托管的词库层；用户区的行永远不进托管块。</summary>
        private List<string> ComposeSelected(out string error)
        {
            error = null;
            List<string> layers = new List<string>();
            foreach (string id in WanxiangExtras.BambooIds)
            {
                foreach (Row row in rows)
                {
                    if (!row.Managed || row.Id != id || row.Box == null || !row.Box.Checked) continue;
                    if (!layers.Contains(row.Item)) layers.Add(row.Item);
                }
            }
            foreach (string id in WanxiangExtras.ExtraIds)
            {
                foreach (Row row in rows)
                    if (row.Managed && row.Id == id && row.Box != null && row.Box.Checked && !layers.Contains(row.Item)) layers.Add(row.Item);
            }
            return layers;
        }

        private static bool SameSet(List<string> a, List<string> b)
        {
            return new HashSet<string>(a, StringComparer.Ordinal).SetEquals(new HashSet<string>(b, StringComparer.Ordinal));
        }

        private bool AnyUserRowChanged()
        {
            foreach (UserEntry entry in userRows)
                if (entry.Box != null && entry.Box.Checked != entry.Initial) return true;
            return false;
        }

        /// <summary>
        /// 以打开对话框时的 bamboo 文本为底，把用户手动切换过的行逐个翻转 `#`（每行只动那一个字符），
        /// 其余行整行原样拷贝。仅当用户确实切换了用户区的行时才会生成。
        /// </summary>
        private string BuildEditedText()
        {
            if (initialText == null) return null;
            RawYaml doc = RawYaml.Parse(initialText);
            foreach (UserEntry entry in userRows)
            {
                if (entry.Box == null || entry.Box.Checked == entry.Initial) continue;
                int idx = entry.Row.LineIndex;
                if (idx < 0 || idx >= doc.Lines.Count) continue;
                doc.Lines[idx] = WanxiangMount.ToggleUserRow(doc.Lines[idx]);
            }
            return doc.ToText();
        }

        private void SaveAndDeploy()
        {
            if (busy) return;
            string error;
            List<string> newLayers = ComposeSelected(out error);
            if (newLayers == null) { statusLabel.Text = "无法保存"; detailLabel.Text = error ?? "词库设置无效。"; return; }
            foreach (string item in newLayers)
            {
                if (!AvailableAt(item))
                {
                    statusLabel.Text = "无法保存";
                    detailLabel.Text = "文件不存在：" + RelativeOfItem(item) + "\r\n请取消勾选该项，或先在「下载词库…」中更新入库。";
                    return;
                }
            }
            bool userChanged = AnyUserRowChanged();
            if (SameSet(newLayers, initialLayers) && !userChanged)
            {
                statusLabel.Text = "没有改动";
                detailLabel.Text = "词库启用项没有变化，没有写入文件或重新部署。";
                return;
            }
            busy = true;
            saveButton.Enabled = false;
            cancelButton.Enabled = false;
            closeButton.Enabled = false;
            UseWaitCursor = true;
            Cursor = Cursors.WaitCursor;
            Application.DoEvents();
            string backupPath = null;
            string saveError;
            string editedText = userChanged ? BuildEditedText() : null;
            bool saved = WanxiangMount.SaveLayers(targetDir, targetId, newLayers, editedText, out backupPath, out saveError);
            if (!saved)
            {
                EndBusy();
                statusLabel.Text = "保存失败";
                detailLabel.Text = saveError ?? "写入 bamboo.dict.yaml 失败，未改动任何词库文件。";
                return;
            }
            WanxiangExtras.SaveEnabled(root, targetId, EnabledIdsOf(newLayers));
            ChangesMade = true;
            statusLabel.Text = "正在重新部署词库…";
            detailLabel.Text = "已写入 bamboo.dict.yaml，正在重新部署，请稍候。";
            Application.DoEvents();
            ToolResult result = null;
            string deployError = null;
            try { result = deployNow == null ? null : deployNow(); }
            catch (Exception ex) { deployError = ex.Message; }
            if (result != null && result.Ok)
            {
                Deployed = true;
                EndBusy();
                statusLabel.Text = "已保存并部署";
                detailLabel.Text = "新的词库启用项已写入 bamboo.dict.yaml 并完成重新部署。";
                DialogResult = DialogResult.OK;
                Close();
                return;
            }
            string detail = deployError ?? (result == null ? "没有可用的部署入口。" : result.ToMessage());
            string rollbackProblem = "";
            try
            {
                string bambooFile = Path.Combine(targetDir, WanxiangMount.DictFile);
                if (!string.IsNullOrEmpty(backupPath) && File.Exists(backupPath)) File.Copy(backupPath, bambooFile, true);
                else if (File.Exists(bambooFile)) File.Delete(bambooFile);
                WanxiangExtras.SaveEnabled(root, targetId, EnabledIdsOf(initialLayers));
                ToolResult again = deployNow == null ? null : deployNow();
                if (again == null || !again.Ok) rollbackProblem = " 旧词库状态重新部署失败：" + (again == null ? "没有可用的部署入口。" : again.ToMessage());
            }
            catch (Exception ex) { rollbackProblem = " 恢复旧词库失败：" + ex.Message; }
            EndBusy();
            statusLabel.Text = "部署失败";
            detailLabel.Text = "重新部署失败：" + detail + "\r\n已恢复原 bamboo 词库并重新部署。" + rollbackProblem;
        }

        private void EndBusy()
        {
            busy = false;
            UseWaitCursor = false;
            Cursor = Cursors.Default;
            saveButton.Enabled = true;
            cancelButton.Enabled = true;
            closeButton.Enabled = true;
            UpdateState();
            Application.DoEvents();
        }

        private List<string> EnabledIdsOf(List<string> layers)
        {
            List<string> ids = new List<string>();
            HashSet<string> normalized = new HashSet<string>(StringComparer.Ordinal);
            foreach (string layer in layers) normalized.Add(WanxiangMount.NormalizeLayerItem(targetId, layer));
            foreach (string id in WanxiangExtras.BambooIds)
                if (normalized.Contains(WanxiangMount.BambooImportItem(targetId, id)) ||
                    normalized.Contains("dicts/" + id)) ids.Add(id);
            foreach (string id in WanxiangExtras.ExtraIds)
                if (layers.Contains(WanxiangMount.ExtraImportItem(targetId, id))) ids.Add(id);
            return ids;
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
            saveButton.Left = Math.Max(12, w - 26 - saveButton.Width);
            cancelButton.Left = Math.Max(12, saveButton.Left - 10 - cancelButton.Width);
            int labelsRight = cancelButton.Left - 18;
            int leftWidth = Math.Max(160, labelsRight - 28);
            statusLabel.Width = leftWidth;
            detailLabel.Width = leftWidth;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (busy)
            {
                e.Cancel = true;
                return;
            }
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
