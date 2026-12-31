using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// 「扩展功能 → 文曲星」设置页。候选窗下方显示与当前输入相关的诗词名句词条；
    /// 10 个 .bwx 词包随安装包内置，也可以导入本地 .bwx 词包（校验 BWX1 后复制到数据根目录 wenquxing）。
    /// </summary>
    public class WenquxingPage : BambooPage
    {
        private readonly ExtConfig _config;
        private readonly CheckBox _chkEnabled;
        private readonly CheckBox _chkContinuous;
        private readonly CheckBox _chkShowSource;
        private readonly NumericUpDown _numRows;
        private readonly NumericUpDown _numChars;
        private readonly NumericUpDown _numMinTitleLen;
        private readonly NumericUpDown _numMinSegLen;
        private readonly NumericUpDown _numFont;
        private readonly NumericUpDown _numMinWidth;
        private readonly NumericUpDown _numMaxWidth;
        private readonly TextBox _txtBackground;
        private readonly Label _note;
        private readonly Label _packsNote;
        private readonly Label _builtinNote;
        private readonly Panel _userList;
        private readonly Dictionary<string, CheckBox> _builtinChecks = new Dictionary<string, CheckBox>();
        private readonly Dictionary<string, CheckBox> _userChecks = new Dictionary<string, CheckBox>();
        private readonly List<string> _userPackIds = new List<string>();
        private readonly HashSet<string> _checkedIds = new HashSet<string>();
        private bool _packBusy;
        private bool _syncingRanges;
        private readonly Timer _syncTimer;
        private bool _lastPersistedEnabled;

        public WenquxingPage(MainForm form) : base(form)
        {
            _config = ExtConfig.Load();
            Color fieldBack = P.Surface;
            Font fieldFont = new Font("Microsoft YaHei UI", 9.5f);
            Font monoFont = new Font("Consolas", 9.5f);

            foreach (string id in _config.WenquxingEnabledPacks.Split(','))
            {
                string trimmed = id.Trim();
                if (trimmed.Length > 0) _checkedIds.Add(trimmed);
            }

            // ── 启用与上屏行为 ──────────────────────────────────────
            CardPanel enable = NewCard(232);
            AddLabel(enable, "启用与上屏行为", 12f, true, P.Text, 24, 18);
            _chkEnabled = MakeCheck("启用文曲星（默认关闭）", _config.WenquxingEnabled, 24, 54);
            enable.Controls.Add(_chkEnabled);
            AddWrap(enable, "开启后，拼写时在候选窗下方显示与当前输入相关的诗词名句词条。也可以输入 mj; 或使用三角菜单开关。" +
                "文曲星与「外语学习」互斥：开启其中一项会自动关闭另一项。", 9f, false, P.Muted, 24, 82, 640);
            _chkContinuous = MakeCheck("连续点击模式（默认关闭）", _config.WenquxingContinuous, 24, 128);
            _chkShowSource = MakeCheck("显示来源词包名", _config.WenquxingShowSource, 300, 128);
            enable.Controls.Add(_chkContinuous);
            enable.Controls.Add(_chkShowSource);
            AddWrap(enable, "默认点一条词条就把全文上屏并结束本次组合；打开连续点击模式后保留当前候选，可继续点击其它词条。" +
                "来源词包名显示在「展开全文」按钮右侧。", 9f, false, P.Muted, 24, 156, 640);

            // ── 重要按键提示（n46）──────────────────────────────────
            // 很多用户不知道词条显示时「，」「。」是特殊按键，放在最前面并做成强调卡片。
            CardPanel keyTips = NewCard(250);
            keyTips.FillColor = P.Selection;
            keyTips.BorderColor = P.Accent;
            keyTips.BorderWidth = 1.5f;
            AddLabel(keyTips, "重要按键提示：文曲星词条显示时，「，」「。」键的作用", 12f, true, P.Accent, 24, 18);
            AddWrap(keyTips, "当候选窗下方显示了文曲星词条时（无论中文输入状态还是英文输入状态），这两个键不再是普通标点：", 10f, true, P.Text, 24, 52, 640);
            AddWrap(keyTips, "「，」键：把当前显示的第一条词条整条上屏，长词条全文一起上屏（保留原文换行）。", 9.5f, true, P.Text, 24, 86, 640);
            AddWrap(keyTips, "「。」键：只命中 1 条时按普通句号输入；命中 2 条时上屏当前显示的第二条；命中 3 条及以上时不上屏，只把词条列表循环切换到下一条（原第二条变成第一条，依此类推）。", 9.5f, true, P.Text, 24, 116, 640);
            AddWrap(keyTips, "例外：没有显示文曲星词条，或按住 Shift / Ctrl / Alt、松开按键时不触发，仍按普通标点处理。上屏后词条区收起，回到正常输入；此行为始终生效，没有单独开关。", 9.5f, false, P.Muted, 24, 178, 640);

            // ── 内置词包 ────────────────────────────────────────────
            int builtinCount = WenquxingPacks.Builtin.Length;
            int builtinRows = (builtinCount + 1) / 2;
            CardPanel builtin = NewCard(86 + builtinRows * 40 + 44);
            AddLabel(builtin, "内置词包", 12f, true, P.Text, 24, 18);
            AddWrap(builtin, "随安装包内置 10 个 .bwx 文曲星词包。取消勾选可停用；内置词包文件随安装目录管理，不能在此删除。", 9f, false, P.Muted, 24, 50, 640);
            for (int i = 0; i < builtinCount; i++)
            {
                string id = WenquxingPacks.Builtin[i][0];
                string title = WenquxingPacks.Builtin[i][1];
                int col = i / builtinRows;
                int row = i % builtinRows;
                CheckBox cb = MakeCheck(title + "（" + id + "）", _checkedIds.Contains(id), 24 + col * 330, 92 + row * 40);
                cb.CheckedChanged += delegate { if (cb.Checked) _checkedIds.Add(id); else _checkedIds.Remove(id); };
                _builtinChecks[id] = cb;
                builtin.Controls.Add(cb);
            }
            _builtinNote = AddWrap(builtin, "", 9f, false, P.Muted, 24, 96 + builtinRows * 40, 640);

            // ── 用户词包 ────────────────────────────────────────────
            CardPanel user = NewCard(364);
            AddLabel(user, "用户词包", 12f, true, P.Text, 24, 18);
            AddWrap(user, "导入已有的 .bwx 文件，或从 .txt 文本生成新的词包：导入先校验 BWX1 格式；生成以文件名作为词包名称，编译并校验 BWX1 后保存到数据根目录 wenquxing。导入或生成后在列表里勾选并点「保存设置」启用。", 9f, false, P.Muted, 24, 50, 640);
            Button import = new Button
            {
                Text = "导入 .bwx…", Font = fieldFont, BackColor = P.Surface, ForeColor = P.Text,
                FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand
            };
            AddButton(user, import, 24, 100, 120, 32);
            import.Click += delegate { ImportPack(); };
            Button generate = new Button
            {
                Text = "生成文曲星词包…", Font = fieldFont, BackColor = P.Surface, ForeColor = P.Text,
                FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand
            };
            AddButton(user, generate, 152, 100, 150, 32);
            generate.Click += delegate { GeneratePack(); };
            _packsNote = AddWrap(user, "未导入用户词包。", 9f, false, P.Muted, 24, 140, 640);
            _userList = new Panel
            {
                Location = new Point(24, 172), Size = new Size(640, 138),
                BackColor = P.Bg, AutoScroll = true, BorderStyle = BorderStyle.FixedSingle
            };
            user.Controls.Add(_userList);
            AddWrap(user, "保存位置：" + WenquxingPacks.FolderPath + "。内置词包目录：" + WenquxingPacks.BuiltinFolderPath, 9f, false, P.Muted, 24, 318, 640);

            // ── 显示与查词 ──────────────────────────────────────────
            CardPanel display = NewCard(520);
            AddLabel(display, "显示与查词", 12f, true, P.Text, 24, 18);

            _numRows = MakeNumber(display, "最多显示词条行数", 24, 62, 200, 56, 1, 6, _config.WenquxingMaxRows);
            _numChars = MakeNumber(display, "每条摘要最多字符", 24, 100, 200, 94, 4, 100, _config.WenquxingMaxChars);
            _numMinTitleLen = MakeNumber(display, "标题类命中：最短查询词长", 24, 138, 230, 132, 1, 8, _config.WenquxingMinTitleLen);
            _numMinSegLen = MakeNumber(display, "分句类命中：最短查询词长", 24, 176, 230, 170, 1, 8, _config.WenquxingMinSegLen);
            _numFont = MakeNumber(display, "词条字号", 24, 214, 200, 208, 10, 24, _config.WenquxingFontSize);

            AddLabel(display, "最小宽度（像素）", 9.5f, true, P.Text, 24, 256);
            _numMinWidth = new WheelSafeNumber
            {
                ScrollHost = Stack,
                Minimum = 220, Maximum = 1200, Value = _config.WenquxingMinWidth,
                Location = new Point(200, 250), Size = new Size(80, 26),
                BackColor = fieldBack, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle, Font = fieldFont
            };
            display.Controls.Add(_numMinWidth);
            AddLabel(display, "最大宽度（像素）", 9.5f, true, P.Text, 330, 256);
            _numMaxWidth = new WheelSafeNumber
            {
                ScrollHost = Stack,
                Minimum = Math.Max(220, _config.WenquxingMinWidth), Maximum = 1600, Value = _config.WenquxingMaxWidth,
                Location = new Point(480, 250), Size = new Size(80, 26),
                BackColor = fieldBack, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle, Font = fieldFont
            };
            display.Controls.Add(_numMaxWidth);
            _numMinWidth.ValueChanged += delegate { SyncRangeLinks(); };

            AddLabel(display, "自定义底色（#RRGGBB）", 9.5f, true, P.Text, 24, 294);
            _txtBackground = new TextBox
            {
                Location = new Point(240, 288), Size = new Size(120, 26),
                BackColor = fieldBack, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle,
                Font = monoFont, Text = _config.WenquxingBackground
            };
            display.Controls.Add(_txtBackground);
            AddLabel(display, "留空跟随皮肤", 9f, false, P.Muted, 372, 294);

            AddWrap(display, "词条区从当前高亮候选起向上扫描：标题类（条目名）命中需要查询词长不小于「标题类最短查询词长」，分句类（原文分句）需要不小于「分句类最短查询词长」。" +
                "相同全文去重后按全文长度从长到短排列；摘要超过设定字符数时截断并显示「展开全文」按钮。", 9f, false, P.Muted, 24, 334, 640);

            Button save = new AccentButton(P, "保存设置");
            AddButton(display, save, 24, 452, 140);
            _note = AddLabel(display, "更改后点「保存设置」生效。", 9f, false, P.Muted, 180, 462);
            save.Click += delegate { SaveSettings(); };

            // ── 使用说明 ────────────────────────────────────────────
            CardPanel usage = NewCard(262);
            AddLabel(usage, "怎么用", 12f, true, P.Text, 24, 18);
            AddWrap(usage, "① 正常拼写。候选出现后，与当前输入相关的诗词名句显示在候选列表下方（与候选共用一个候选窗，不单独占屏幕）。", 9.5f, false, P.Muted, 24, 56, 640);
            AddWrap(usage, "② 点击词条正文把全文上屏（保留换行）；默认结束本次组合，「连续点击模式」打开后可继续点击其它词条。点「展开全文」在原位展开全文并高亮命中的候选词，再点「收起」折叠；同一时间只展开一条，候选或高亮变化后自动收起。", 9.5f, false, P.Muted, 24, 98, 640);
            AddWrap(usage, "③ 快捷开关：输入 mj; 切换文曲星（与 wy; 外语学习互斥，开启一项会关闭另一项）；tc; 退出 AI 模式、外语学习与文曲星。三角菜单中也有「文曲星（开/关）」。", 9.5f, false, P.Muted, 24, 152, 640);

            // 服务端（输入 mj; 或三角菜单的「文曲星」）改了 wenquxing.enabled 后，定时把外部变化同步回本页。
            _lastPersistedEnabled = _config.WenquxingEnabled;
            _syncTimer = new Timer();
            _syncTimer.Interval = 800;
            _syncTimer.Tick += delegate { SyncExternalToggle(); };

            ReloadBuiltinNote();
            ReloadUserPacks();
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

        /// <summary>把服务端改写后的 wenquxing.enabled 同步回复选框；本页尚未保存的勾选状态不受轮询影响。</summary>
        private void SyncExternalToggle()
        {
            if (IsDisposed || Disposing) return;
            bool enabled;
            try { enabled = ExtConfig.Load().WenquxingEnabled; }
            catch { return; }
            if (enabled == _lastPersistedEnabled) return;
            _lastPersistedEnabled = enabled;
            if (_chkEnabled.Checked != enabled)
            {
                _chkEnabled.Checked = enabled;
                _note.Text = enabled
                    ? "文曲星已开启（来自 mj; 或三角菜单），已同步到此页。"
                    : "文曲星已关闭（来自 mj; 或三角菜单），已同步到此页。";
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

        /// <summary>数字框获得焦点时，把滚轮转给页面滚动容器，避免滚动页面时悄悄改掉数值。</summary>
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

        /// <summary>调整「最小宽度」时，自动把「最大宽度」抬到不小于它。</summary>
        private void SyncRangeLinks()
        {
            if (_syncingRanges) return;
            _syncingRanges = true;
            try
            {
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
            cfg.RemoveSection("wenquxing.");
            cfg.Save();
        }

        /// <summary>刷新内置词包目录的可用性提示（只读文件头，不加载词条）。</summary>
        private void ReloadBuiltinNote()
        {
            if (_builtinNote == null) return;
            int valid = 0;
            List<WenquxingPackInfo> info = WenquxingPacks.InspectBuiltin();
            foreach (WenquxingPackInfo item in info) if (item.Valid) valid++;
            string dir = WenquxingPacks.BuiltinFolderPath;
            if (valid == info.Count)
                _builtinNote.Text = "内置词包就绪：" + valid + " / " + info.Count + " 个文件通过 BWX1 校验。目录：" + dir;
            else if (valid > 0)
                _builtinNote.Text = "内置词包目录：" + dir + "，当前 " + valid + " / " + info.Count + " 个可用（其余缺失或校验失败）。";
            else
                _builtinNote.Text = "未在 " + (dir.Length > 0 ? dir : "内置词包目录") + " 找到可用的内置词包文件；安装 BambooIME 后随包提供。";
        }

        /// <summary>按数据根目录 wenquxing 里的 .bwx 重建用户词包列表；勾选状态保存在 _checkedIds。</summary>
        private void ReloadUserPacks()
        {
            _userList.SuspendLayout();
            try
            {
                _userList.Controls.Clear();
                _userChecks.Clear();
                _userPackIds.Clear();
                List<WenquxingPackInfo> packs = WenquxingPacks.InspectUser();
                if (packs.Count == 0)
                {
                    Label empty = new Label
                    {
                        AutoSize = true, Text = "尚未导入用户词包。", Font = new Font("Microsoft YaHei UI", 9f), ForeColor = P.Muted,
                        BackColor = P.Bg, Location = new Point(8, 8)
                    };
                    _userList.Controls.Add(empty);
                    return;
                }
                for (int i = 0; i < packs.Count; i++)
                {
                    WenquxingPackInfo info = packs[i];
                    string id = info.Id;
                    Panel row = new Panel
                    {
                        Location = new Point(0, i * 34), Size = new Size(620, 32),
                        BackColor = P.Bg, Margin = new Padding(0)
                    };
                    CheckBox cb = MakeCheck(info.Title + "（" + id + "）", _checkedIds.Contains(id), 8, 6);
                    cb.AutoSize = false;
                    cb.Size = new Size(380, 24);
                    cb.CheckedChanged += delegate { if (cb.Checked) _checkedIds.Add(id); else _checkedIds.Remove(id); };
                    Button delete = new Button
                    {
                        Text = "删除", Font = new Font("Microsoft YaHei UI", 9f), BackColor = P.Surface, ForeColor = P.Text,
                        FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Location = new Point(500, 2), Size = new Size(76, 26)
                    };
                    delete.Click += delegate { DeleteUserPack(id); };
                    Label size = new Label
                    {
                        AutoSize = true, Text = (info.Size / 1048576.0).ToString("0.0") + " MB · " + info.Keys.ToString("N0") + " 键",
                        Font = new Font("Microsoft YaHei UI", 8.5f), ForeColor = P.Muted, BackColor = P.Bg, Location = new Point(394, 11)
                    };
                    row.Controls.Add(cb);
                    row.Controls.Add(size);
                    row.Controls.Add(delete);
                    _userList.Controls.Add(row);
                    _userChecks[id] = cb;
                    _userPackIds.Add(id);
                }
            }
            finally
            {
                _userList.ResumeLayout();
            }
        }

        private void ImportPack()
        {
            if (_packBusy) return;
            _packBusy = true;
            try
            {
                using (OpenFileDialog dialog = new OpenFileDialog())
                {
                    dialog.Title = "选择文曲星词包文件";
                    dialog.Filter = "BWX1 文曲星词包 (*.bwx)|*.bwx|所有文件 (*.*)|*.*";
                    dialog.Multiselect = false;
                    if (dialog.ShowDialog(Form) != DialogResult.OK) return;
                    string path = dialog.FileName;
                    try
                    {
                        WenquxingPackInfo info = null;
                        RunBusy(Form, delegate { info = WenquxingPacks.ImportFile(path); });
                        if (info == null) return;
                        _checkedIds.Add(info.Id);
                        ReloadUserPacks();
                        _packsNote.Text = "已导入「" + info.Title + "」并通过 BWX1 校验，点「保存设置」后启用。";
                        ReflowCards();
                    }
                    catch (Exception ex)
                    {
                        _packsNote.Text = "词包导入失败，未改动已有词包。";
                        ReflowCards();
                        Form.ShowError("导入文曲星词包失败", ex.Message);
                    }
                }
            }
            finally { _packBusy = false; }
        }

        private void GeneratePack()
        {
            if (_packBusy) return;
            _packBusy = true;
            try
            {
                using (OpenFileDialog dialog = new OpenFileDialog())
                {
                    dialog.Title = "选择要生成文曲星词包的文本文件";
                    dialog.Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*";
                    dialog.Multiselect = false;
                    if (dialog.ShowDialog(Form) != DialogResult.OK) return;
                    string path = dialog.FileName;
                    try
                    {
                        string title = System.IO.Path.GetFileNameWithoutExtension(path).Trim();
                        if (title.Length == 0)
                        {
                            _packsNote.Text = "无法从文件名得到词包名称，词包未生成。";
                            ReflowCards();
                            Form.ShowError("生成文曲星词包失败", "文件名去掉扩展名后为空，请重命名文本文件后再试。");
                            return;
                        }
                        string id = WenquxingPacks.GeneratedIdForTitle(title);
                        string target = WenquxingPacks.UserFilePath(id);
                        if (System.IO.File.Exists(target))
                        {
                            if (MessageBox.Show(Form, "已存在由同名文本生成的词包「" + title + "」（" + id + "）。\n\n继续会重新生成并替换它：先写临时文件，校验通过后才替换。是否继续？",
                                    "替换文曲星词包", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                                return;
                        }
                        WenquxingPackInfo info = null;
                        RunBusy(Form, delegate { info = WenquxingPacks.GenerateFromTxt(path); });
                        if (info == null) return;
                        _checkedIds.Add(info.Id);
                        ReloadUserPacks();
                        _packsNote.Text = "已生成「" + info.Title + "」（" + info.Id + "），点「保存设置」后启用。";
                        ReflowCards();
                    }
                    catch (Exception ex)
                    {
                        _packsNote.Text = "词包生成失败，未改动已有词包。";
                        ReflowCards();
                        Form.ShowError("生成文曲星词包失败", ex.Message);
                    }
                }
            }
            finally { _packBusy = false; }
        }

        private void DeleteUserPack(string id)
        {
            if (_packBusy) return;
            _packBusy = true;
            try
            {
                WenquxingPackInfo match = null;
                foreach (WenquxingPackInfo info in WenquxingPacks.InspectUser())
                    if (info.Id == id) { match = info; break; }
                if (match == null) { ReloadUserPacks(); return; }
                if (MessageBox.Show(Form, "确定删除已导入的词包「" + match.Title + "」吗？\n\n只删除数据根目录 wenquxing 下的 " +
                        id + ".bwx，不影响内置词包或其他设置。", "删除文曲星词包", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                    return;
                try
                {
                    RunBusy(Form, delegate { WenquxingPacks.DeleteUser(id); });
                    _checkedIds.Remove(id);
                    ReloadUserPacks();
                    _packsNote.Text = "已删除词包「" + match.Title + "」，立即停止使用。";
                    ReflowCards();
                }
                catch (Exception ex)
                {
                    _packsNote.Text = "词包删除失败。";
                    ReflowCards();
                    Form.ShowError("删除文曲星词包失败", ex.Message);
                }
            }
            finally { _packBusy = false; }
        }

        private void SaveSettings()
        {
            List<string> fixes = new List<string>();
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
            List<string> packIds = new List<string>();
            for (int i = 0; i < WenquxingPacks.Builtin.Length; i++)
            {
                string id = WenquxingPacks.Builtin[i][0];
                CheckBox cb;
                if (_builtinChecks.TryGetValue(id, out cb) && cb.Checked) packIds.Add(id);
            }
            foreach (string id in _userPackIds)
            {
                CheckBox cb;
                if (_userChecks.TryGetValue(id, out cb) && cb.Checked) packIds.Add(id);
            }
            try
            {
                _config.WenquxingEnabledPacks = string.Join(",", packIds.ToArray());
                _config.WenquxingMaxRows = (int)_numRows.Value;
                _config.WenquxingMaxChars = (int)_numChars.Value;
                _config.WenquxingMinTitleLen = (int)_numMinTitleLen.Value;
                _config.WenquxingMinSegLen = (int)_numMinSegLen.Value;
                _config.WenquxingFontSize = (int)_numFont.Value;
                _config.WenquxingMinWidth = minWidth;
                _config.WenquxingMaxWidth = maxWidth;
                _config.WenquxingBackground = bg;
                _config.WenquxingContinuous = _chkContinuous.Checked;
                _config.WenquxingShowSource = _chkShowSource.Checked;
                // 最后写启用开关：WenquxingEnabled=true 会顺带把 glossary.enabled 写回 0。
                _config.WenquxingEnabled = _chkEnabled.Checked;
                _config.Save();
                _lastPersistedEnabled = _config.WenquxingEnabled;
                _txtBackground.Text = _config.WenquxingBackground;
                string saved = "已保存（" + DateTime.Now.ToString("HH:mm:ss") + "），立即生效。";
                _note.Text = fixes.Count == 0 ? saved : saved + " 已自动修正：" + string.Join("、", fixes.ToArray()) + "。";
            }
            catch (Exception ex)
            {
                Form.ShowError("保存文曲星设置失败", ex.Message);
            }
        }
    }
}
