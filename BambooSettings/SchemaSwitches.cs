using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// schema 顶层 switches 列表中的一项。name 形式是二态开关；options 形式是多选开关组。
    /// Reset 是当前生效的默认状态（schema 的 reset 被 &lt;schema&gt;.custom.yaml 的
    /// switches/@N/reset 覆盖后的结果，和 Rime 部署时读取的一致）。
    /// </summary>
    public class SchemaSwitchDef
    {
        public int Index;
        public string Name = "";
        public List<string> Options = new List<string>();
        public List<string> States = new List<string>();
        public int BaseReset;
        public int Reset;
        public bool Overridden;

        public bool IsBool { get { return Options.Count == 0; } }
        public int MaxReset { get { return IsBool ? 1 : Math.Max(0, Options.Count - 1); } }
        public string Title { get { return string.IsNullOrEmpty(Name) ? "开关组 #" + (Index + 1).ToString(CultureInfo.InvariantCulture) : Name; } }

        /// <summary>某个状态值对应的显示文本（优先 states，其次 options，最后开/关）。</summary>
        public string LabelFor(int value)
        {
            int v = Math.Max(0, Math.Min(MaxReset, value));
            if (States.Count > 0) return States[Math.Min(v, States.Count - 1)];
            if (Options.Count > 0) return Options[Math.Min(v, Options.Count - 1)];
            return v == 0 ? "关" : "开";
        }

        public string Label { get { return LabelFor(Reset); } }

        public string Detail
        {
            get
            {
                string text = IsBool ? "二态开关" : "多选开关组（" + Options.Count.ToString(CultureInfo.InvariantCulture) + " 个选项）";
                text += "　·　默认：" + LabelFor(BaseReset);
                if (Overridden) text += "　·　" + "已被 custom 补丁覆盖";
                return text;
            }
        }
    }

    public static class SchemaSwitches
    {
        /// <summary>读取 profileDir 下 &lt;schemaId&gt;.schema.yaml 顶层的 switches，并叠加同名 custom 补丁的 switches/@N/reset。</summary>
        public static List<SchemaSwitchDef> Read(string profileDir, string schemaId)
        {
            List<SchemaSwitchDef> list = new List<SchemaSwitchDef>();
            if (string.IsNullOrEmpty(profileDir) || string.IsNullOrEmpty(schemaId)) return list;
            string file = Path.Combine(profileDir, schemaId + ".schema.yaml");
            if (!File.Exists(file)) return list;
            string[] lines;
            try { lines = YamlStore.ReadAllLines(file); } catch { return list; }
            int header = FindKeyAt(lines, 0, 0, "switches");
            if (header < 0) return list;

            int listIndent = -1;
            SchemaSwitchDef cur = null;
            int counter = 0;
            string blockKey = null;
            int blockKeyIndent = -1;
            for (int i = header + 1; i < lines.Length; i++)
            {
                string raw = lines[i];
                string trimmedRaw = raw.Trim();
                if (trimmedRaw.Length == 0 || trimmedRaw.StartsWith("#")) continue;
                int indent = YamlStore.Indent(raw);
                if (indent == 0) break;
                string text = TrimComment(raw).Trim();
                if (text.Length == 0) continue;
                if (blockKey != null)
                {
                    bool isItem = text == "-" || text.StartsWith("- ");
                    if (indent > blockKeyIndent && isItem)
                    {
                        string value = text.Length > 1 ? Unquote(text.Substring(1).Trim()) : "";
                        if (value.Length > 0)
                        {
                            if (cur != null && blockKey == "options") cur.Options.Add(value);
                            else if (cur != null && blockKey == "states") cur.States.Add(value);
                        }
                        continue;
                    }
                    blockKey = null;
                }
                if (text == "-" || text.StartsWith("- "))
                {
                    if (listIndent < 0) listIndent = indent;
                    if (indent != listIndent) continue;
                    cur = new SchemaSwitchDef { Index = counter++ };
                    list.Add(cur);
                    string content = text.Length > 1 ? text.Substring(1).Trim() : "";
                    if (content.Length > 0) ParseField(cur, content, indent, out blockKey, out blockKeyIndent);
                    continue;
                }
                if (cur != null) ParseField(cur, text, indent, out blockKey, out blockKeyIndent);
            }

            Dictionary<int, int> overrides = ReadCustomOverrides(profileDir, schemaId);
            foreach (SchemaSwitchDef def in list)
            {
                def.BaseReset = Math.Max(0, Math.Min(def.MaxReset, def.BaseReset));
                def.Reset = def.BaseReset;
                int custom;
                if (overrides.TryGetValue(def.Index, out custom))
                {
                    def.Reset = Math.Max(0, Math.Min(def.MaxReset, custom));
                    def.Overridden = true;
                }
            }
            return list;
        }

        private static void ParseField(SchemaSwitchDef cur, string text, int fieldIndent, out string blockKey, out int blockKeyIndent)
        {
            blockKey = null;
            blockKeyIndent = -1;
            if (cur == null || string.IsNullOrEmpty(text)) return;
            Match m = Regex.Match(text, @"^(?:[""'])?([A-Za-z_][A-Za-z0-9_]*)(?:[""'])?\s*:\s*(.*)$");
            if (!m.Success) return;
            string key = m.Groups[1].Value.ToLowerInvariant();
            string value = TrimComment(m.Groups[2].Value).Trim();
            if (key == "name")
            {
                cur.Name = Unquote(value);
                return;
            }
            if (key == "reset")
            {
                Match num = Regex.Match(value, @"^[""']?(-?\d+)");
                int parsed;
                if (num.Success && int.TryParse(num.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)) cur.BaseReset = parsed;
                return;
            }
            if (key == "options" || key == "states")
            {
                List<string> target = key == "options" ? cur.Options : cur.States;
                target.Clear();
                if (value.Length == 0)
                {
                    blockKey = key;
                    blockKeyIndent = fieldIndent;
                    return;
                }
                foreach (string part in FlowList(value)) target.Add(part);
            }
        }

        private static List<string> FlowList(string value)
        {
            List<string> result = new List<string>();
            string s = (value ?? "").Trim();
            if (s.Length == 0) return result;
            if (s.StartsWith("["))
            {
                int close = s.LastIndexOf(']');
                string inner = close > 0 ? s.Substring(1, close - 1) : s.Substring(1);
                foreach (string raw in SplitFlowItems(inner))
                {
                    string part = Unquote(raw.Trim());
                    if (part.Length > 0) result.Add(part);
                }
                return result;
            }
            string single = Unquote(s);
            if (single.Length > 0) result.Add(single);
            return result;
        }

        private static List<string> SplitFlowItems(string inner)
        {
            List<string> parts = new List<string>();
            if (string.IsNullOrEmpty(inner)) return parts;
            int depth = 0, start = 0;
            bool single = false, dbl = false;
            for (int i = 0; i < inner.Length; i++)
            {
                char c = inner[i];
                if (c == '\'' && !dbl) { single = !single; continue; }
                if (c == '"' && !single) { dbl = !dbl; continue; }
                if (single || dbl) continue;
                if (c == '[' || c == '{') depth++;
                else if (c == ']' || c == '}') depth--;
                else if (c == ',' && depth == 0)
                {
                    parts.Add(inner.Substring(start, i - start));
                    start = i + 1;
                }
            }
            parts.Add(inner.Substring(start));
            return parts;
        }

        private static string TrimComment(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            bool single = false, dbl = false, escaped = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (escaped) { escaped = false; continue; }
                if (dbl && c == '\\') { escaped = true; continue; }
                if (c == '\'' && !dbl) single = !single;
                else if (c == '"' && !single) dbl = !dbl;
                else if (c == '#' && !single && !dbl && (i == 0 || char.IsWhiteSpace(text[i - 1]))) return text.Substring(0, i);
            }
            return text;
        }

        private static string Unquote(string text)
        {
            string s = (text ?? "").Trim();
            if (s.Length >= 2 && s[0] == '\'' && s[s.Length - 1] == '\'') return s.Substring(1, s.Length - 2).Replace("''", "'");
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"')
            {
                string inner = s.Substring(1, s.Length - 2);
                return inner.Replace("\\\"", "\"").Replace("\\\\", "\\");
            }
            return s;
        }

        /// <summary>在 lines 中从 start 到 end 找缩进为 indent 且键为 key 的行。</summary>
        private static int FindKeyAt(IList<string> lines, int start, int end, string key)
        {
            if (lines == null) return -1;
            if (end <= 0 || end > lines.Count) end = lines.Count;
            Regex rx = new Regex(@"^[""']?" + Regex.Escape(key) + @"[""']?\s*:\s*(?:#.*)?$");
            for (int i = start; i < end; i++)
            {
                string line = lines[i] ?? "";
                if (line.Length == 0 || char.IsWhiteSpace(line[0])) continue;
                if (rx.IsMatch(line.TrimEnd())) return i;
            }
            return -1;
        }

        /// <summary>读出 &lt;schemaId&gt;.custom.yaml 顶层 patch 块内的 switches/@N/reset 覆盖。</summary>
        public static Dictionary<int, int> ReadCustomOverrides(string profileDir, string schemaId)
        {
            Dictionary<int, int> result = new Dictionary<int, int>();
            if (string.IsNullOrEmpty(profileDir) || string.IsNullOrEmpty(schemaId)) return result;
            string file = Path.Combine(profileDir, schemaId + ".custom.yaml");
            if (!File.Exists(file)) return result;
            string[] lines;
            try { lines = YamlStore.ReadAllLines(file); } catch { return result; }
            int patch = FindKeyAt(lines, 0, lines.Length, "patch");
            if (patch < 0) return result;
            int end = YamlStore.SectionEnd(lines, patch, 0);
            Regex rx = new Regex(@"^\s*(?:[""'])?switches/@(\d+)/reset[""']?\s*:\s*[""']?(-?\d+)");
            for (int i = patch + 1; i < end; i++)
            {
                Match m = rx.Match(lines[i] ?? "");
                if (!m.Success) continue;
                int idx, val;
                if (!int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out idx)) continue;
                if (!int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out val)) continue;
                result[idx] = val;
            }
            return result;
        }

        /// <summary>
        /// 把某个开关的默认状态写入 &lt;schemaId&gt;.custom.yaml 的 patch: 块（switches/@N/reset: value）。
        /// 保留文件中其它补丁与注释，修改前把原文件备份为 .bak-时间戳；成功时返回 true 并再读一次核对。
        /// </summary>
        public static bool SaveReset(string profileDir, string schemaId, int index, int newReset, out string backupPath, out string error)
        {
            backupPath = null;
            error = null;
            if (string.IsNullOrEmpty(profileDir) || string.IsNullOrEmpty(schemaId)) { error = "未指定方案目录或方案 id"; return false; }
            if (!YamlStore.SchemaExists(profileDir, schemaId)) { error = "找不到方案 " + schemaId + " 的 schema 文件"; return false; }
            SchemaSwitchDef target = null;
            foreach (SchemaSwitchDef def in Read(profileDir, schemaId)) if (def.Index == index) { target = def; break; }
            if (target == null) { error = "在 " + schemaId + ".schema.yaml 的 switches 中找不到第 " + (index + 1) + " 项开关"; return false; }
            if (newReset < 0 || newReset > target.MaxReset)
            {
                error = "状态值 " + newReset + " 超出开关 " + target.Title + " 的范围（0–" + target.MaxReset + "）";
                return false;
            }
            string file = Path.Combine(profileDir, schemaId + ".custom.yaml");
            List<string> lines = new List<string>();
            try { if (File.Exists(file)) lines = new List<string>(YamlStore.ReadAllLines(file)); }
            catch (Exception ex) { error = "读取 " + file + " 失败：" + ex.Message; return false; }

            int patch = FindPatchLine(lines);
            if (patch < 0)
            {
                if (lines.Count > 0 && lines[lines.Count - 1].Trim().Length > 0) lines.Add("");
                lines.Add("patch:");
                patch = lines.Count - 1;
            }
            else
            {
                string after = TrimComment(lines[patch].Substring(lines[patch].IndexOf(':') + 1)).Trim();
                if (after.Length > 0)
                {
                    if (after == "{}") lines[patch] = "patch:";
                    else { error = "现有 " + schemaId + ".custom.yaml 的 patch 使用了行内写法，无法安全插入；请改成块写法后再试"; return false; }
                }
            }
            int patchEnd = YamlStore.SectionEnd(lines, patch, 0);
            int childIndent = -1;
            for (int i = patch + 1; i < patchEnd; i++)
            {
                string t = (lines[i] ?? "").Trim();
                if (t.Length == 0 || t.StartsWith("#")) continue;
                childIndent = YamlStore.Indent(lines[i]);
                break;
            }
            if (childIndent <= 0) childIndent = 2;

            Regex key = new Regex(@"^(\s*)(?:[""'])?switches/@(\d+)/reset[""']?\s*:\s*(.*)$");
            int found = -1;
            List<int> duplicates = new List<int>();
            for (int i = patch + 1; i < patchEnd; i++)
            {
                Match m = key.Match(lines[i] ?? "");
                if (!m.Success) continue;
                int idx;
                if (!int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out idx) || idx != index) continue;
                if (found < 0) found = i; else duplicates.Add(i);
            }
            string newLine = new string(' ', childIndent) + "switches/@" + index.ToString(CultureInfo.InvariantCulture) + "/reset: " + newReset.ToString(CultureInfo.InvariantCulture);
            if (found >= 0) lines[found] = newLine;
            else
            {
                int insertAt = patchEnd;
                while (insertAt - 1 > patch && (lines[insertAt - 1] ?? "").Trim().Length == 0) insertAt--;
                lines.Insert(insertAt, newLine);
                for (int i = 0; i < duplicates.Count; i++) duplicates[i]++; // 插入点在重复项之后时位置后移
            }
            for (int i = duplicates.Count - 1; i >= 0; i--) lines.RemoveAt(duplicates[i]);

            try
            {
                if (File.Exists(file))
                {
                    string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                    string baseName = file + ".bak-" + stamp;
                    backupPath = baseName;
                    int n = 1;
                    while (File.Exists(backupPath)) backupPath = baseName + "-" + (n++).ToString(CultureInfo.InvariantCulture);
                    File.Copy(file, backupPath, false);
                }
                YamlStore.WriteLines(file, lines);
            }
            catch (Exception ex) { error = "写入 " + file + " 失败：" + ex.Message; return false; }

            SchemaSwitchDef check = null;
            foreach (SchemaSwitchDef def in Read(profileDir, schemaId)) if (def.Index == index) { check = def; break; }
            if (check == null || check.Reset != newReset)
            {
                error = "已写入 " + schemaId + ".custom.yaml，但重新读取时 switches/@" + index + "/reset 不是 " + newReset + "（可能已有其它同名键或补丁未被识别）";
                return false;
            }
            return true;
        }

        /// <summary>在顶层（无缩进）找 patch: 行；也接受 patch: # 注释、patch: {}。</summary>
        private static int FindPatchLine(IList<string> lines)
        {
            Regex rx = new Regex(@"^[""']?patch[""']?\s*:\s*(?:#.*)?$");
            Regex rxEmpty = new Regex(@"^[""']?patch[""']?\s*:\s*\{\s*\}\s*(?:#.*)?$");
            for (int i = 0; i < lines.Count; i++)
            {
                string line = (lines[i] ?? "").TrimEnd();
                if (line.Length == 0 || char.IsWhiteSpace(line[0])) continue;
                if (rx.IsMatch(line) || rxEmpty.IsMatch(line)) return i;
            }
            return -1;
        }

        /// <summary>写入开关默认状态并调用 WeaselDeployer 重新部署；error 非空表示写入阶段就失败。</summary>
        public static ToolResult Apply(string profileDir, string schemaId, int index, int newReset, out string backupPath, out string error)
        {
            backupPath = null;
            error = null;
            string backup;
            if (!SaveReset(profileDir, schemaId, index, newReset, out backup, out error))
                return new ToolResult { Ok = false, Error = error ?? "方案开关保存失败" };
            backupPath = backup;
            return RimeBridge.Deploy();
        }
    }

    /// <summary>
    /// "管理当前方案开关"对话框：按当前生效方案的 schema switches 自动列出全部开关，
    /// 点状态按钮切换；保存写入 &lt;schema&gt;.custom.yaml 的 switches/@N/reset 并立即重新部署。
    /// </summary>
    public sealed class SchemaSwitchDialog : Form
    {
        private readonly MainForm _main;
        private readonly ProfileInfo _info;
        private readonly string _schemaId;
        private readonly Palette _p;
        private readonly FlowLayoutPanel _stack;
        private readonly Label _status;
        private readonly List<SchemaSwitchDef> _defs = new List<SchemaSwitchDef>();

        public SchemaSwitchDialog(MainForm main, ProfileInfo info, string schemaId)
        {
            _main = main;
            _info = info;
            _schemaId = schemaId;
            _p = main.P;
            Text = "管理当前方案开关 — " + schemaId;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Microsoft YaHei UI", 9f);
            BackColor = _p.Bg;
            ForeColor = _p.Text;
            ClientSize = new Size(700, 580);
            string display = YamlStore.SchemaDisplayName(_info.DirectoryPath, schemaId);
            AddLabel("当前方案：" + display + "（" + schemaId + "）", 12f, true, _p.Text, 20, 16, 660);
            AddLabel("自动识别 " + _schemaId + ".schema.yaml 顶层 switches 中可切换的开关。点击状态按钮切换；" +
                     "更改写入 " + _schemaId + ".custom.yaml 的 switches/@序号/reset 并重新部署。", 8.5f, false, _p.Muted, 20, 48, 660);
            _stack = new FlowLayoutPanel
            {
                Location = new Point(14, 100), Size = new Size(672, 404),
                FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
                BackColor = _p.Bg
            };
            Controls.Add(_stack);
            _status = AddLabel("", 8.5f, false, _p.Muted, 20, 512, 480);
            Button close = new AccentButton(_p, "关闭");
            close.Location = new Point(560, 530);
            close.Size = new Size(120, 34);
            close.Click += delegate { Close(); };
            Controls.Add(close);
            CancelButton = close;
            BuildRows();
        }

        private Label AddLabel(string text, float size, bool bold, Color color, int x, int y, int width)
        {
            Label label = UiKit.Label(text, size, bold, color);
            label.Location = new Point(x, y);
            label.MaximumSize = new Size(Math.Max(80, width), 0);
            label.UseMnemonic = false;
            Controls.Add(label);
            return label;
        }

        private void BuildRows()
        {
            _stack.SuspendLayout();
            Control[] existing = new Control[_stack.Controls.Count];
            _stack.Controls.CopyTo(existing, 0);
            foreach (Control c in existing) c.Dispose();
            _stack.Controls.Clear();
            _defs.Clear();
            _defs.AddRange(SchemaSwitches.Read(_info.DirectoryPath, _schemaId));
            if (_defs.Count == 0)
            {
                Label none = UiKit.Label("当前方案（" + _schemaId + "）没有在顶层 schema 中声明可切换的 switches。", 9.5f, false, _p.Muted);
                none.MaximumSize = new Size(600, 0);
                none.Margin = new Padding(10, 10, 0, 0);
                _stack.Controls.Add(none);
                _stack.ResumeLayout();
                return;
            }
            foreach (SchemaSwitchDef def in _defs)
            {
                SchemaSwitchDef item = def;
                CardPanel card = new CardPanel(_p, 14) { Width = 630, Height = 70, Margin = new Padding(0, 0, 0, 10) };
                Label title = UiKit.Label(item.Title, 9.5f, true, _p.Text);
                title.Location = new Point(16, 12);
                title.AutoSize = true;
                card.Controls.Add(title);
                Label detail = UiKit.Label(item.Detail, 8.5f, false, _p.Muted);
                detail.Location = new Point(16, 34);
                detail.AutoSize = true;
                card.Controls.Add(detail);
                Button button = new GhostButton(_p, "状态：" + item.Label);
                button.Location = new Point(card.Width - button.Width - 16, 17);
                button.Size = new Size(176, 34);
                card.Controls.Add(button);
                card.Resize += delegate { button.Left = Math.Max(240, card.Width - button.Width - 16); };
                button.Click += delegate { OnClicked(button, item); };
                _stack.Controls.Add(card);
            }
            _stack.ResumeLayout();
        }

        private void OnClicked(Button anchor, SchemaSwitchDef def)
        {
            if (def.IsBool)
            {
                ApplyValue(def, def.Reset == 0 ? 1 : 0);
                return;
            }
            ContextMenuStrip menu = new ContextMenuStrip();
            for (int i = 0; i < def.Options.Count; i++)
            {
                int opt = i;
                ToolStripMenuItem item = new ToolStripMenuItem(def.LabelFor(i));
                item.Checked = i == def.Reset;
                item.Click += delegate { ApplyValue(def, opt); };
                menu.Items.Add(item);
            }
            menu.Show(anchor, new Point(0, anchor.Height));
        }

        private void ApplyValue(SchemaSwitchDef def, int value)
        {
            string backup = null, error = null;
            ToolResult result = new ToolResult();
            Cursor old = Cursor;
            Cursor = Cursors.WaitCursor;
            UseWaitCursor = true;
            Application.DoEvents();
            try { result = SchemaSwitches.Apply(_info.DirectoryPath, _schemaId, def.Index, value, out backup, out error); }
            finally { UseWaitCursor = false; Cursor = old; Application.DoEvents(); }
            if (!string.IsNullOrEmpty(error))
            {
                MessageBox.Show(this, "写入 " + _schemaId + ".custom.yaml 失败：\r\n" + error, "方案开关", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _main.RequestReload();
            BuildRows();
            if (!result.Ok)
            {
                MessageBox.Show(this, "开关已写入 " + _schemaId + ".custom.yaml，但重新部署失败：\r\n" + result.ToMessage() +
                    (backup != null ? "\r\n原补丁备份：" + backup : ""), "方案开关", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _status.Text = "已写入，但重新部署失败：" + def.Title;
                return;
            }
            _status.Text = "已更新 " + def.Title + " → " + def.LabelFor(value) + "，并完成重新部署";
        }
    }
}
