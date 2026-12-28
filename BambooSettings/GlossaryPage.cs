using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// 「扩展功能 → 外语学习」设置页。外语词条显示在候选窗下方；英语、日语词库均不内置，
    /// 由本页下载到数据根目录 glossary，或从本地 .bge 文件导入。
    /// </summary>
    public class GlossaryPage : BambooPage
    {
        private readonly ExtConfig _config;
        private readonly CheckBox _chkEnabled;
        private readonly CheckBox _chkContinuous;
        private readonly CheckBox _chkPos;
        private readonly CheckBox _chkStyle;
        private readonly CheckBox _chkDomain;
        private readonly CheckBox _chkCl;
        private readonly ComboBox _cmbLanguage;
        private readonly ComboBox _cmbMode;
        private readonly NumericUpDown _numRows;
        private readonly NumericUpDown _numScan;
        private readonly NumericUpDown _numSense;
        private readonly NumericUpDown _numChars;
        private readonly NumericUpDown _numFont;
        private readonly NumericUpDown _numMinWidth;
        private readonly NumericUpDown _numMaxWidth;
        private readonly TextBox _txtBackground;
        private readonly Label _note;
        private readonly Label _downloadNote;
        private readonly Label[] _packStatus = new Label[2];
        private bool _packBusy;
        private bool _syncingRanges;
        private readonly Timer _syncTimer;
        private bool _lastPersistedEnabled;
        private static readonly string[] Languages = new string[] { "en", "ja" };

        public GlossaryPage(MainForm form) : base(form)
        {
            _config = ExtConfig.Load();
            Color fieldBack = P.Surface;
            Font fieldFont = new Font("Microsoft YaHei UI", 9.5f);
            Font monoFont = new Font("Consolas", 9.5f);

            // ── 启用与上屏行为 ──────────────────────────────────────
            CardPanel enable = NewCard(208);
            AddLabel(enable, "启用与上屏行为", 12f, true, P.Text, 24, 18);
            _chkEnabled = MakeCheck("启用外语学习（默认关闭）", _config.GlossaryEnabled, 24, 54);
            enable.Controls.Add(_chkEnabled);
            AddWrap(enable, "开启后，拼写时在候选窗下方显示与该输入相关的外语词条。关闭时完全不查词，也不增加候选窗高度。", 9f, false, P.Muted, 24, 82, 640);
            _chkContinuous = MakeCheck("连续点击模式（默认关闭）", _config.GlossaryContinuous, 24, 118);
            enable.Controls.Add(_chkContinuous);
            AddWrap(enable, "默认点一个词就把该词上屏并结束本次组合；打开此项后保留当前候选，可继续点击其他词条。", 9f, false, P.Muted, 24, 146, 640);

            // ── 词库下载、导入与删除 ────────────────────────────────
            CardPanel packs = NewCard(312);
            AddLabel(packs, "外语词库", 12f, true, P.Text, 24, 18);
            AddWrap(packs, "英语、日语词库都不随安装包内置。下载会校验文件大小、BGE1 格式与语言；也可以导入已有的 .bge 文件。重启后仍保留，服务端自动识别新装词库。", 9f, false, P.Muted, 24, 50, 640);
            for (int i = 0; i < 2; i++)
            {
                string lang = Languages[i];
                string name = GlossaryPacks.LanguageDisplayName(lang);
                int y = 108 + i * 46;
                _packStatus[i] = AddLabel(packs, name + "词库：检查中…", 9.5f, true, P.Text, 24, y + 6);
                Button download = new Button
                {
                    Text = "下载", Font = fieldFont, BackColor = P.Surface, ForeColor = P.Text,
                    FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand
                };
                Button import = new Button
                {
                    Text = "导入…", Font = fieldFont, BackColor = P.Surface, ForeColor = P.Text,
                    FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand
                };
                Button delete = new Button
                {
                    Text = "删除", Font = fieldFont, BackColor = P.Surface, ForeColor = P.Text,
                    FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand
                };
                AddButton(packs, download, 344, y, 76, 31);
                AddButton(packs, import, 426, y, 76, 31);
                AddButton(packs, delete, 508, y, 76, 31);
                download.Click += delegate { DownloadPack(lang); };
                import.Click += delegate { ImportPack(lang); };
                delete.Click += delegate { DeletePack(lang); };
            }
            _downloadNote = AddWrap(packs, "官方词库：英语约 8.1 MB，日语约 15.7 MB。下载源依次为 GitHub 镜像、GitHub 原始地址、CNB。", 9f, false, P.Muted, 24, 208, 640);
            AddWrap(packs, "保存位置：" + GlossaryPacks.FolderPath + "（en.bge / ja.bge）。下载过程中请保持设置窗口打开。", 9f, false, P.Muted, 24, 248, 640);

            // ── 显示与查词 ──────────────────────────────────────────
            CardPanel display = NewCard(558);
            AddLabel(display, "显示与查词", 12f, true, P.Text, 24, 18);

            AddLabel(display, "查词语言", 9.5f, true, P.Text, 24, 64);
            _cmbLanguage = MakeCombo(180, 58, 230, fieldFont);
            _cmbLanguage.Items.Add("英语（en）");
            _cmbLanguage.Items.Add("日语（ja）");
            _cmbLanguage.SelectedIndex = _config.GlossaryLanguage == "ja" ? 1 : 0;
            display.Controls.Add(_cmbLanguage);

            AddLabel(display, "候选显示模式", 9.5f, true, P.Text, 24, 102);
            _cmbMode = MakeCombo(180, 96, 300, fieldFont);
            _cmbMode.Items.Add("只显示命中的词条（默认）");
            _cmbMode.Items.Add("始终显示候选项");
            _cmbMode.SelectedIndex = _config.GlossaryDisplayMode == 1 ? 0 : 1;
            display.Controls.Add(_cmbMode);

            _numRows = MakeNumber(display, "最多显示词条行数", 24, 140, 180, 134, 1, 6, _config.GlossaryMaxRows);
            _numScan = MakeNumber(display, "最多扫描高亮候选数", 24, 178, 180, 172, 1, 16, _config.GlossaryScanCount);
            _numSense = MakeNumber(display, "每个词条最多义项", 24, 216, 180, 210, 1, 8, _config.GlossarySenseCount);
            _numChars = MakeNumber(display, "每条释义最多字符", 24, 254, 180, 248, 12, 200, _config.GlossaryMaxChars);
            _numFont = MakeNumber(display, "词条字号", 24, 292, 180, 286, 10, 24, _config.GlossaryFontSize);

            AddLabel(display, "最小宽度（像素）", 9.5f, true, P.Text, 24, 330);
            _numMinWidth = new WheelSafeNumber
            {
                ScrollHost = Stack,
                Minimum = 220, Maximum = 1200, Value = _config.GlossaryMinWidth,
                Location = new Point(180, 324), Size = new Size(80, 26),
                BackColor = fieldBack, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle, Font = fieldFont
            };
            display.Controls.Add(_numMinWidth);
            AddLabel(display, "最大宽度（像素）", 9.5f, true, P.Text, 330, 330);
            _numMaxWidth = new WheelSafeNumber
            {
                ScrollHost = Stack,
                Minimum = 220, Maximum = 1600, Value = _config.GlossaryMaxWidth,
                Location = new Point(460, 324), Size = new Size(80, 26),
                BackColor = fieldBack, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle, Font = fieldFont
            };
            display.Controls.Add(_numMaxWidth);
            // 数字框联动：行数托住扫描数下限、最小宽度托住最大宽度下限，从源头避免出现不合法的组合。
            _numRows.ValueChanged += delegate { SyncRangeLinks(); };
            _numMinWidth.ValueChanged += delegate { SyncRangeLinks(); };
            SyncRangeLinks();

            AddLabel(display, "自定义底色（#RRGGBB）", 9.5f, true, P.Text, 24, 368);
            _txtBackground = new TextBox
            {
                Location = new Point(220, 362), Size = new Size(120, 26),
                BackColor = fieldBack, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle,
                Font = monoFont, Text = _config.GlossaryBackground
            };
            display.Controls.Add(_txtBackground);
            AddLabel(display, "留空跟随皮肤", 9f, false, P.Muted, 352, 368);

            _chkPos = MakeCheck("显示词性", _config.GlossaryShowPos, 24, 408);
            _chkStyle = MakeCheck("显示语体", _config.GlossaryShowStyle, 144, 408);
            _chkDomain = MakeCheck("显示领域", _config.GlossaryShowDomain, 264, 408);
            _chkCl = MakeCheck("显示中文释义", _config.GlossaryShowCl, 384, 408);
            display.Controls.Add(_chkPos);
            display.Controls.Add(_chkStyle);
            display.Controls.Add(_chkDomain);
            display.Controls.Add(_chkCl);

            AddWrap(display, "「只显示命中的词条」会从当前高亮候选起，最多扫描若干候选项，仅保留能在词库中查到完整词的词条；「始终显示候选项」则把扫描范围内的每个词都显示出来，没有释义的词也可点击上屏。", 9f, false, P.Muted, 24, 448, 640);

            Button save = new AccentButton(P, "保存设置");
            AddButton(display, save, 24, 504, 140);
            _note = AddLabel(display, "更改后点「保存设置」生效。", 9f, false, P.Muted, 180, 514);
            save.Click += delegate { SaveSettings(); };

            // ── 使用说明 ────────────────────────────────────────────
            CardPanel usage = NewCard(238);
            AddLabel(usage, "怎么用", 12f, true, P.Text, 24, 18);
            AddWrap(usage, "① 正常拼写。候选出现后，外语词条显示在候选列表下方（与候选共用一个候选窗，不单独占屏幕）。候选较多时可调大「最多扫描高亮候选数」。", 9.5f, false, P.Muted, 24, 56, 640);
            AddWrap(usage, "② 单词可以点击：点中某个词只把该词上屏，不会把整行词条或释义写入输入框。默认结束本次组合；设置里的「连续点击模式」打开后，可继续点其他词。", 9.5f, false, P.Muted, 24, 98, 640);
            AddWrap(usage, "③ 词库不随安装包内置。在本页下载或导入后立即生效；一个词库同时只使用设置中所选的查词语言。可随时删除已安装词库，不会影响输入法本身。", 9.5f, false, P.Muted, 24, 140, 640);

            // 服务端（输入 wy; 或三角菜单的「外语学习」）改了 glossary.enabled 后，定时把外部变化同步回本页。
            _lastPersistedEnabled = _config.GlossaryEnabled;
            _syncTimer = new Timer();
            _syncTimer.Interval = 800;
            _syncTimer.Tick += delegate { SyncExternalToggle(); };

            RefreshPackStatuses();
            AutoFlowAll();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (_syncTimer == null) return;
            if (Visible) _syncTimer.Start();
            else _syncTimer.Stop();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _syncTimer != null)
            {
                _syncTimer.Stop();
                _syncTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        /// <summary>把服务端改写后的 glossary.enabled 同步回复选框；本页尚未保存的勾选状态不受轮询影响。</summary>
        private void SyncExternalToggle()
        {
            if (IsDisposed || Disposing) return;
            bool enabled;
            try { enabled = ExtConfig.Load().GlossaryEnabled; }
            catch { return; }
            if (enabled == _lastPersistedEnabled) return;
            _lastPersistedEnabled = enabled;
            if (_chkEnabled.Checked != enabled)
            {
                _chkEnabled.Checked = enabled;
                _note.Text = enabled
                    ? "外语学习已开启（来自 wy; 或三角菜单），已同步到此页。"
                    : "外语学习已关闭（来自 wy; 或三角菜单），已同步到此页。";
            }
        }

        private CheckBox MakeCheck(string text, bool value, int x, int y)
        {
            return new CheckBox
            {
                Text = text, AutoSize = true, Location = new Point(x, y),
                Font = new Font("Microsoft YaHei UI", 9.5f), ForeColor = P.Text, BackColor = Color.Transparent,
                UseVisualStyleBackColor = false, Checked = value, Cursor = Cursors.Hand
            };
        }

        private ComboBox MakeCombo(int x, int y, int width, Font font)
        {
            return new ComboBox
            {
                Location = new Point(x, y), Size = new Size(width, 28), DropDownStyle = ComboBoxStyle.DropDownList,
                Font = font, BackColor = P.Surface, ForeColor = P.Text, FlatStyle = FlatStyle.Flat
            };
        }

        private NumericUpDown MakeNumber(CardPanel parent, string label, int labelX, int labelY,
            int boxX, int boxY, int min, int max, int value)
        {
            AddLabel(parent, label, 9.5f, true, P.Text, labelX, labelY);
            NumericUpDown box = new WheelSafeNumber
            {
                ScrollHost = Stack,
                Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, value)),
                Location = new Point(boxX, boxY), Size = new Size(80, 26),
                BackColor = P.Surface, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Microsoft YaHei UI", 9.5f)
            };
            parent.Controls.Add(box);
            return box;
        }

        /// <summary>
        /// 数字框获得焦点后，在页面上滚动滚轮会悄悄改掉数值（WinForms 的 NumericUpDown 默认会吃滚轮），
        /// 很容易把行数、扫描数和宽度滚成不合法的组合。这里把滚轮转给页面的滚动容器，
        /// 数字框只接受键盘输入或右侧上下箭头。
        /// </summary>
        private sealed class WheelSafeNumber : NumericUpDown
        {
            public ScrollableControl ScrollHost;
            private const int WmMouseWheel = 0x020A;

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WmMouseWheel && ScrollHost != null && !ScrollHost.IsDisposed)
                {
                    int delta = (short)((long)m.WParam >> 16);
                    int lines = SystemInformation.MouseWheelScrollLines;
                    if (delta != 0 && lines != 0)
                    {
                        int step = lines < 0 ? Math.Max(48, ScrollHost.ClientSize.Height - 48) : lines * 20;
                        int current = -ScrollHost.AutoScrollPosition.Y;
                        int target = current - (delta / 120) * step;
                        if (target < 0) target = 0;
                        ScrollHost.AutoScrollPosition = new Point(0, target);
                    }
                    return;
                }
                base.WndProc(ref m);
            }
        }

        /// <summary>调整「行数」「最小宽度」时，自动把「扫描数」「最大宽度」抬到不小于它们。</summary>
        private void SyncRangeLinks()
        {
            if (_syncingRanges) return;
            _syncingRanges = true;
            try
            {
                int rows = (int)_numRows.Value;
                if (_numScan.Minimum != rows) _numScan.Minimum = rows;
                if (_numScan.Value < rows) _numScan.Value = rows;
                int minWidth = (int)_numMinWidth.Value;
                if (_numMaxWidth.Minimum != minWidth) _numMaxWidth.Minimum = minWidth;
                if (_numMaxWidth.Value < minWidth) _numMaxWidth.Value = minWidth;
            }
            finally { _syncingRanges = false; }
        }

        /// <summary>
        /// 宽容整理自定义底色：去空白、全角 #/数字/A-F 转半角、缺 # 自动补上、3 位缩写展开为 6 位、0x 前缀也认。
        /// 留空返回空串（跟随皮肤）；实在无法识别返回 null。
        /// </summary>
        private static string NormalizeBackgroundText(string raw)
        {
            string s = (raw ?? "").Trim();
            if (s.Length == 0) return "";
            StringBuilder hex = new StringBuilder(s.Length);
            foreach (char ch in s)
            {
                if (ch == '#' || ch == '\uFF03' || ch == ' ' || ch == '\t') continue;
                char c = ch;
                if (c >= '\uFF10' && c <= '\uFF19') c = (char)('0' + (c - '\uFF10'));
                else if (c >= '\uFF21' && c <= '\uFF3A') c = (char)('A' + (c - '\uFF21'));
                else if (c >= '\uFF41' && c <= '\uFF5A') c = (char)('A' + (c - '\uFF41'));
                hex.Append(c);
            }
            string h = hex.ToString();
            if (h.StartsWith("0X", StringComparison.OrdinalIgnoreCase)) h = h.Substring(2);
            if (h.Length == 3)
                h = new string(new char[] { h[0], h[0], h[1], h[1], h[2], h[2] });
            if (h.Length != 6) return null;
            string candidate = "#" + h.ToUpperInvariant();
            return ExtConfig.IsValidGlossaryBackground(candidate) ? candidate : null;
        }

        public override bool SupportsResetDefaults { get { return true; } }

        public override void ResetDefaults()
        {
            ExtConfig cfg = ExtConfig.Load();
            cfg.RemoveSection("glossary.");
            cfg.Save();
        }

        private void RefreshPackStatuses()
        {
            for (int i = 0; i < Languages.Length; i++)
            {
                string lang = Languages[i];
                string name = GlossaryPacks.LanguageDisplayName(lang);
                GlossaryPackInfo info = GlossaryPacks.Inspect(lang);
                if (info.Valid)
                {
                    _packStatus[i].Text = name + "词库：已安装 · " + info.Entries.ToString("N0") +
                        " 词 · " + (info.Size / 1048576.0).ToString("0.0") + " MB";
                    _packStatus[i].ForeColor = P.Text;
                }
                else if (info.Exists)
                {
                    _packStatus[i].Text = name + "词库：文件不可用（" + info.Error + "）";
                    _packStatus[i].ForeColor = P.Muted;
                }
                else
                {
                    _packStatus[i].Text = name + "词库：未安装 · 官方大小约 " +
                        (GlossaryPacks.OfficialSize(lang) / 1048576.0).ToString("0.0") + " MB";
                    _packStatus[i].ForeColor = P.Muted;
                }
            }
        }

        private void DownloadPack(string lang)
        {
            // 下载过程中进度回调会 DoEvents；防止再次点击「下载 / 导入 / 删除」重入，互相踩同一个临时文件。
            if (_packBusy) return;
            _packBusy = true;
            try { DownloadPackCore(lang); }
            finally { _packBusy = false; }
        }

        private void DownloadPackCore(string lang)
        {
            string name = GlossaryPacks.LanguageDisplayName(lang);
            long lastShown = -1;
            Action<long, long> progress = delegate(long done, long total)
            {
                if (done - lastShown < 262144 && (total <= 0 || done < total)) return;
                lastShown = done;
                string pct = total > 0 ? ((int)Math.Min(100, done * 100 / total)).ToString() + "%" : (done / 1048576.0).ToString("0.0") + " MB";
                _downloadNote.Text = "正在下载" + name + "词库… " + pct;
                _downloadNote.Refresh();
                Application.DoEvents();
            };
            try
            {
                _downloadNote.Text = "准备下载" + name + "词库…";
                RunBusy(Form, delegate { GlossaryPacks.Download(lang, progress); });
                RefreshPackStatuses();
                _downloadNote.Text = name + "词库已下载并通过校验，立即生效。";
            }
            catch (Exception ex)
            {
                _downloadNote.Text = name + "词库下载失败，尚未替换原来的词库。";
                Form.ShowError("下载" + name + "词库失败", ex.Message);
            }
        }

        private void ImportPack(string lang)
        {
            if (_packBusy) return;
            _packBusy = true;
            try { ImportPackCore(lang); }
            finally { _packBusy = false; }
        }

        private void ImportPackCore(string lang)
        {
            string name = GlossaryPacks.LanguageDisplayName(lang);
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = "选择" + name + "词库文件";
                dialog.Filter = "BGE1 外语词库 (*.bge)|*.bge|所有文件 (*.*)|*.*";
                dialog.Multiselect = false;
                if (dialog.ShowDialog(Form) != DialogResult.OK) return;
                string path = dialog.FileName;
                try
                {
                    RunBusy(Form, delegate { GlossaryPacks.ImportFile(lang, path); });
                    RefreshPackStatuses();
                    _downloadNote.Text = "已导入" + name + "词库并通过校验，立即生效。";
                }
                catch (Exception ex)
                {
                    _downloadNote.Text = name + "词库导入失败，尚未替换原来的词库。";
                    Form.ShowError("导入" + name + "词库失败", ex.Message);
                }
            }
        }

        private void DeletePack(string lang)
        {
            if (_packBusy) return;
            _packBusy = true;
            try { DeletePackCore(lang); }
            finally { _packBusy = false; }
        }

        private void DeletePackCore(string lang)
        {
            string name = GlossaryPacks.LanguageDisplayName(lang);
            GlossaryPackInfo info = GlossaryPacks.Inspect(lang);
            if (!info.Exists) { RefreshPackStatuses(); _downloadNote.Text = name + "词库尚未安装。"; return; }
            if (MessageBox.Show(Form, "确定删除已安装的" + name + "词库吗？\n\n只删除词库文件，不影响输入法或其他设置。需要时可重新下载或导入。",
                    "删除" + name + "词库", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;
            try
            {
                RunBusy(Form, delegate { GlossaryPacks.Delete(lang); });
                RefreshPackStatuses();
                _downloadNote.Text = name + "词库已删除，立即停止显示该语言词条。";
            }
            catch (Exception ex)
            {
                _downloadNote.Text = name + "词库删除失败。";
                Form.ShowError("删除" + name + "词库失败", ex.Message);
            }
        }

        private void SaveSettings()
        {
            List<string> fixes = new List<string>();
            int rows = (int)_numRows.Value;
            int scan = (int)_numScan.Value;
            if (scan < rows)
            {
                // 兜底：界面上数字框已联动，正常操作不会走到这里；万一 combo 被程序或旧配置改成非法，就自动抬高而不是弹窗拦住。
                scan = rows;
                _numScan.Value = scan;
                fixes.Add("扫描数 " + scan);
            }
            int minWidth = (int)_numMinWidth.Value;
            int maxWidth = (int)_numMaxWidth.Value;
            if (maxWidth < minWidth)
            {
                maxWidth = minWidth;
                _numMaxWidth.Value = maxWidth;
                fixes.Add("最大宽度 " + maxWidth);
            }
            string rawBackground = (_txtBackground.Text ?? "").Trim();
            string bg = NormalizeBackgroundText(rawBackground);
            if (bg == null)
            {
                // 不弹模态框打断保存：认不出的底色回退为跟随皮肤，并在保存提示里说明。
                bg = "";
                fixes.Add("底色改为跟随皮肤");
            }
            else if (bg != rawBackground)
            {
                fixes.Add("底色 " + bg);
            }
            try
            {
                _config.GlossaryEnabled = _chkEnabled.Checked;
                _config.GlossaryContinuous = _chkContinuous.Checked;
                _config.GlossaryLanguage = _cmbLanguage.SelectedIndex == 1 ? "ja" : "en";
                _config.GlossaryDisplayMode = _cmbMode.SelectedIndex == 0 ? 1 : 0;
                _config.GlossaryMaxRows = rows;
                _config.GlossaryScanCount = scan;
                _config.GlossarySenseCount = (int)_numSense.Value;
                _config.GlossaryMaxChars = (int)_numChars.Value;
                _config.GlossaryShowPos = _chkPos.Checked;
                _config.GlossaryShowStyle = _chkStyle.Checked;
                _config.GlossaryShowDomain = _chkDomain.Checked;
                _config.GlossaryShowCl = _chkCl.Checked;
                _config.GlossaryFontSize = (int)_numFont.Value;
                _config.GlossaryMinWidth = minWidth;
                _config.GlossaryMaxWidth = maxWidth;
                _config.GlossaryBackground = bg;
                _config.Save();
                _lastPersistedEnabled = _config.GlossaryEnabled;
                _txtBackground.Text = _config.GlossaryBackground;
                string saved = "已保存（" + DateTime.Now.ToString("HH:mm:ss") + "），立即生效。";
                _note.Text = fixes.Count == 0 ? saved : saved + " 已自动修正：" + string.Join("、", fixes.ToArray()) + "。";
            }
            catch (Exception ex)
            {
                Form.ShowError("保存外语学习设置失败", ex.Message);
            }
        }
    }
}
