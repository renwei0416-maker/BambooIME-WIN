using System;
using System.Collections.Generic;
using System.Drawing;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// 「扩展功能 → AI 助手」设置页：接口地址、模型、API Key、生成参数、触发方式、来源以及可编辑的 AI 模式。
    /// 设置写入数据根目录的 bamboo-ext.conf；API Key 用当前 Windows 用户的 DPAPI 加密后存为 dpapi:&lt;Base64&gt;。
    /// </summary>
    public class AiPage : BambooPage
    {
        private const string AiEntropy = "BambooIME.Ai.v1";
        private const int ModesHostTop = 180;
        private const int ModeRowHeight = 94;
        private const int ModeRowStep = 100;

        private sealed class ModeRow
        {
            public Panel Panel;
            public TextBox Id, Name, Code, Prompt;
            public Button Remove;
        }

        private readonly ExtConfig _config;
        private readonly CheckBox _chkEnabled;
        private readonly TextBox _txtBaseUrl;
        private readonly TextBox _txtModel;
        private readonly TextBox _txtApiKey;
        private readonly CheckBox _chkClearKey;
        private readonly Label _lblKeyState;
        private readonly NumericUpDown _numTemp;
        private readonly NumericUpDown _numMaxTokens;
        private readonly NumericUpDown _numTimeout;
        private readonly CheckBox _chkCombo;
        private readonly TextBox _txtCombo;
        private readonly CheckBox _chkClipCombo;
        private readonly TextBox _txtClipCombo;
        private readonly CheckBox _chkDoubleTap;
        private readonly TextBox _txtSendKey;
        private readonly NumericUpDown _numDoubleTapMs;
        private readonly TextBox _txtExitCode;
        private readonly TextBox _txtClipCode;
        private readonly CheckBox _chkFallback;
        private readonly CheckBox _chkDiscard;
        private readonly CheckBox _chkSentenceOnly;
        private readonly CheckBox _chkSendAfter;
        private readonly RadioButton _radAuto;
        private readonly RadioButton _radComposition;
        private readonly RadioButton _radCommitted;
        private readonly TextBox _txtMarks;
        private Label _note;

        private readonly CardPanel _modesCard;
        private readonly List<ExtConfig.AiModeConfig> _modes = new List<ExtConfig.AiModeConfig>();
        private readonly List<ModeRow> _modeRows = new List<ModeRow>();
        private FlowLayoutPanel _modesHost;
        private Label _modesNote;

        public AiPage(MainForm form) : base(form)
        {
            _config = ExtConfig.Load();
            foreach (ExtConfig.AiModeConfig m in _config.AiModes) _modes.Add(m.Clone());


            // ── 启用开关 ──────────────────────────────────────────────
            CardPanel enable = NewCard(150);
            AddLabel(enable, "启用 AI 助手", 12f, true, P.Text, 24, 18);
            _chkEnabled = MakeCheck(enable, "启用 AI 助手（默认开启）", 24, 56, _config.AiEnabled);
            AddWrap(enable, "开启后可用组合键（默认 Ctrl+;）请 AI 处理文字；关闭后所有 AI 触发码与组合键都交回普通输入。", 9f, false, P.Muted, 24, 98, 620);

            // ── 接口与 API Key ────────────────────────────────────────
            CardPanel api = NewCard(400);
            AddLabel(api, "接口与 API Key", 12f, true, P.Text, 24, 18);
            AddLabel(api, "接口地址", 10f, true, P.Text, 24, 62);
            _txtBaseUrl = MakeBox(api, _config.AiBaseUrl, 120, 56, 520);
            AddWrap(api, "任意 OpenAI 兼容的 /chat/completions 地址；留空使用默认。地址没有以 /chat/completions 结尾时，会自动补全 /v1/chat/completions。", 9f, false, P.Muted, 24, 90, 620);
            AddLabel(api, "模型", 10f, true, P.Text, 24, 150);
            _txtModel = MakeBox(api, _config.AiModel, 120, 144, 300);
            AddWrap(api, "默认 deepseek-flash。也可填该接口支持的其它模型名，例如 deepseek-chat。", 9f, false, P.Muted, 24, 176, 620);
            AddLabel(api, "API Key", 10f, true, P.Text, 24, 222);
            _txtApiKey = MakeBox(api, "", 120, 216, 520);
            _txtApiKey.PasswordChar = '●';
            AddWrap(api, "留空表示不修改已保存的 Key。Key 存在数据根目录的 bamboo-ext.conf，按当前 Windows 用户用 DPAPI 加密（dpapi: 前缀）；Key 为空时请求不带 Authorization。", 9f, false, P.Muted, 24, 248, 620);
            _chkClearKey = MakeCheck(api, "清除已保存的 API Key", 24, 300, false);
            _lblKeyState = AddLabel(api, HasStoredKey(_config.AiApiKeyRaw) ? "当前已保存 Key（已加密）。" : "当前未保存 Key。", 9f, false, P.Muted, 260, 304);
            Button save = new AccentButton(P, "保存设置");
            AddButton(api, save, 24, 340, 140);
            _note = AddLabel(api, "更改后必须点「保存设置」才生效（未保存的勾选不会生效）。", 9f, false, P.Muted, 180, 350);
            save.Click += delegate { SaveSettings(); };

            // ── 生成参数 ──────────────────────────────────────────────
            CardPanel gen = NewCard(280);
            AddLabel(gen, "生成参数", 12f, true, P.Text, 24, 18);
            AddLabel(gen, "采样温度", 10f, true, P.Text, 24, 62);
            _numTemp = MakeNum(gen, 0m, 2m, (decimal)_config.AiTemperature, 190, 56, 86, 2, 0.1m);
            AddWrap(gen, "0–2，默认 0.7：越高回答越灵活，越低越稳定。", 9f, false, P.Muted, 24, 90, 620);
            AddLabel(gen, "最大输出长度", 10f, true, P.Text, 24, 136);
            _numMaxTokens = MakeNum(gen, 1m, 32768m, _config.AiMaxTokens, 190, 130, 100, 0, 1m);
            AddWrap(gen, "1–32768，默认 1024；这是 AI 回复最多能生成的长度（单位 token）。", 9f, false, P.Muted, 24, 164, 620);
            AddLabel(gen, "请求超时（毫秒）", 10f, true, P.Text, 24, 210);
            _numTimeout = MakeNum(gen, 5000m, 300000m, _config.AiTimeoutMs, 190, 204, 110, 0, 1000m);
            AddWrap(gen, "5000–300000，默认 10000（10 秒）。网络慢或回复长时可以适当调大；超时会提示「AI 失败：…」。", 9f, false, P.Muted, 24, 238, 620);

            // ── 触发方式 ──────────────────────────────────────────────
            CardPanel trigger = NewCard(770);
            AddLabel(trigger, "触发方式", 12f, true, P.Text, 24, 18);

            _chkCombo = MakeCheck(trigger, "组合键触发", 24, 56, _config.AiComboEnabled);
            _txtCombo = MakeBox(trigger, _config.AiCombo, 200, 52, 150);
            AddWrap(trigger, "默认 Ctrl+;。需要至少一个修饰键（ctrl/alt/shift/win）加一个可打印 ASCII 主键。", 9f, false, P.Muted, 24, 86, 620);

            _chkClipCombo = MakeCheck(trigger, "剪贴板组合键", 24, 126, _config.AiClipComboEnabled);
            _txtClipCombo = MakeBox(trigger, _config.AiClipCombo, 200, 122, 150);
            AddWrap(trigger, "默认 Ctrl+Alt+;：由服务端直接读剪贴板全文发给 AI（不分句，不经过输入框）。", 9f, false, P.Muted, 24, 156, 620);

            _chkDoubleTap = MakeCheck(trigger, "双击发送键", 24, 196, _config.AiDoubleTapEnabled);
            _txtSendKey = MakeBox(trigger, _config.AiSendKey, 200, 192, 40);
            AddLabel(trigger, "双击间隔（毫秒）", 9.5f, false, P.Text, 270, 198);
            _numDoubleTapMs = MakeNum(trigger, 200m, 3000m, _config.AiDoubleTapMs, 430, 192, 86, 0, 50m);
            AddWrap(trigger, "默认发送键 /：拼写为空时连按两次即发送（未选模式时按「默认」模式，需开启「没有选择模式时用默认模式」）；拼写非空时先打一次 /，再连按两次。间隔 200–3000 毫秒。改完务必点「保存设置」。", 9f, false, P.Muted, 24, 226, 620);

            AddLabel(trigger, "退出码", 10f, true, P.Text, 24, 288);
            _txtExitCode = MakeBox(trigger, _config.AiExitCode, 200, 282, 110);
            AddWrap(trigger, "默认 tc;：AI 模式下拼写时键入，退出 AI 模式并丢弃当前拼写。", 9f, false, P.Muted, 24, 312, 620);

            AddLabel(trigger, "剪贴板码", 10f, true, P.Text, 24, 370);
            _txtClipCode = MakeBox(trigger, _config.AiClipCode, 200, 364, 110);
            AddWrap(trigger, "默认 jt;：拼写时键入，丢弃当前拼写并把剪贴板文本发给 AI。", 9f, false, P.Muted, 24, 394, 620);

            _chkFallback = MakeCheck(trigger, "没有选择模式时用「默认」模式", 24, 450, _config.AiFallbackDefault);
            AddWrap(trigger, "开启后，没有先进入 AI 模式也可以直接按组合键或双击发送键，按「默认」模式处理。", 9f, false, P.Muted, 24, 480, 620);

            _chkDiscard = MakeCheck(trigger, "发送后丢弃当前拼写", 24, 532, _config.AiDiscardComposition);
            AddWrap(trigger, "开启（默认）：拼写只发给 AI、不上屏；关闭：先把拼写上屏，再插入 AI 回复。", 9f, false, P.Muted, 24, 562, 620);

            _chkSentenceOnly = MakeCheck(trigger, "已上屏的文字只发送最后一句", 24, 614, _config.AiSentenceOnly);
            AddWrap(trigger, "开启（默认）：把已经上屏的文字从最近一条往回拼，取上一个结束标点之后的一段作为「最后一句」（一句话分几次上屏也能拼齐）；关闭：发送拼出来的整段（从最近上屏一直往前到上一个结束标点，最多 2000 字）。", 9f, false, P.Muted, 24, 644, 620);

            _chkSendAfter = MakeCheck(trigger, "发送成功后补一个空格", 24, 696, _config.AiSendAfter);
            AddWrap(trigger, "开启后，AI 回复插入光标处并追加一个空格，方便继续打字。", 9f, false, P.Muted, 24, 726, 620);

            // ── 内容来源与结束标点 ────────────────────────────────────
            CardPanel source = NewCard(316);
            AddLabel(source, "内容来源与结束标点", 12f, true, P.Text, 24, 18);
            _radAuto = MakeRadio(source, "自动：有拼写时用拼写，否则用已上屏的文字", 24, 56, _config.AiSource == "auto");
            _radComposition = MakeRadio(source, "只用拼写：没有正在拼写时提示没有内容", 24, 90, _config.AiSource == "composition");
            _radCommitted = MakeRadio(source, "只用已上屏的文字：正在拼写时也不把拼写发给 AI", 24, 124, _config.AiSource == "committed");
            AddWrap(source, "非剪贴板发送时：正在拼写且来源允许就先发拼写；否则用已经上屏的文字（只记本输入法上屏或写入的，不读输入框、不读选区）。发送前去掉首尾空白，内容为空时只在屏幕一角提示。", 9f, false, P.Muted, 24, 160, 620);
            AddLabel(source, "结束标点", 10f, true, P.Text, 24, 228);
            _txtMarks = MakeBox(source, _config.AiSentenceMarks, 200, 222, 220);
            AddWrap(source, "判断句子的标点集合，默认 。？！!?；可自行增删符号，留空恢复默认（此时不切句、也不在标点处停）。", 9f, false, P.Muted, 24, 256, 620);

            // ── AI 模式（可编辑：名称、触发码、系统提示词，可增删） ──────
            _modesCard = NewCard(304);
            _modesCard.Resize += delegate { LayoutModeRowWidths(); };
            BuildModesEditor();

            // ── 使用说明 ──────────────────────────────────────────────
            CardPanel usage = NewCard(390);
            AddLabel(usage, "怎么用", 12f, true, P.Text, 24, 18);
            AddWrap(usage, "① 刚上屏一句或几句话后按 Ctrl+;：把已经上屏的文字从最近一条往回拼（一句话分几次上屏也能拼齐），默认只发上一个结束标点之后的最后一句（含结尾标点）；回复写到当前光标处。", 9.5f, false, P.Muted, 24, 56, 620);
            AddWrap(usage, "② 或者正在拼写时按 Ctrl+;：拼写内容交给 AI，原拼写不保留，回复插入光标处（「内容来源」选「只用已上屏的文字」时不发拼写）。", 9.5f, false, P.Muted, 24, 86, 620);
            AddWrap(usage, "③ 发送的是本输入法上屏或写入过的文字：不读输入框、不读选区；在别处打的字、粘贴的字不会进入账本，上一轮 AI 回复也不会被当成你的输入。", 9.5f, false, P.Muted, 24, 116, 620);
            AddWrap(usage, "④ 想翻译、润色或扩写：先打模式码（如 eg; 英文翻译），再按 Ctrl+;；再打一次模式码退出。", 9.5f, false, P.Muted, 24, 146, 620);
            AddWrap(usage, "⑤ 剪贴板：按 Ctrl+Alt+; 或拼写时打 jt;，由服务端后台线程直接读剪贴板并把全文发给 AI（不分句）。", 9.5f, false, P.Muted, 24, 176, 620);
            AddWrap(usage, "⑥ 回复会记入回退账本，可用默认 qq/ 撤销最近一笔；AI 处理中或失败时，屏幕一角会有提示。", 9.5f, false, P.Muted, 24, 206, 620);
            AddWrap(usage, "⑦ 管理员权限窗口通常收不到输入法按键，也无法写入回复，请改用普通权限窗口。", 9.5f, false, P.Muted, 24, 236, 620);
            AddWrap(usage, "⑧ 语音输入是独立模块；AI 助手只处理文字，不会替换或朗读听写内容。", 9.5f, false, P.Muted, 24, 266, 620);
            AddWrap(usage, "⑨ 需要联网：按你的接口地址发出 HTTPS 请求，只发送上面的内容与模式提示词，不发送按键记录或剪贴板历史。", 9.5f, false, P.Muted, 24, 296, 620);
            AddWrap(usage, "⑩ 往回拼最多 2000 个字（与 rime-actions 一致），更早的文字不会发送；剪贴板被别的程序占着读不到时会在 5 秒后提示超时。", 9.5f, false, P.Muted, 24, 326, 620);

            // n16i：勾选后不点「保存设置」不会写盘（真机反馈「我开了双击 / 但还是 //」，
            // 配置里 ai.double_tap_enabled 仍是 0）。开关一有改动就把提示换成未保存提醒。
            _chkEnabled.CheckedChanged += delegate { MarkDirty(); };
            _chkCombo.CheckedChanged += delegate { MarkDirty(); };
            _chkClipCombo.CheckedChanged += delegate { MarkDirty(); };
            _chkDoubleTap.CheckedChanged += delegate { MarkDirty(); };
            _chkFallback.CheckedChanged += delegate { MarkDirty(); };
            _chkDiscard.CheckedChanged += delegate { MarkDirty(); };
            _chkSentenceOnly.CheckedChanged += delegate { MarkDirty(); };
            _chkSendAfter.CheckedChanged += delegate { MarkDirty(); };

            AutoFlowAll();
        }

        private void MarkDirty()
        {
            if (_note != null)
                _note.Text = "有未保存的更改：点上面「保存设置」后才会写入配置并生效。";
        }

        /// <summary>「恢复本页默认」：删掉 bamboo-ext.conf 里所有 ai.* 键（含自定义模式与 API Key），下次加载即回到内置默认。</summary>
        public override bool SupportsResetDefaults { get { return true; } }

        public override void ResetDefaults()
        {
            ExtConfig cfg = ExtConfig.Load();
            cfg.RemoveSection("ai.");
            cfg.Save();
        }

        // ── AI 模式编辑器 ────────────────────────────────────────────

        private void BuildModesEditor()
        {
            _modesCard.SuspendLayout();
            List<Control> old = new List<Control>();
            foreach (Control c in _modesCard.Controls) old.Add(c);
            _modesCard.Controls.Clear();
            foreach (Control c in old) c.Dispose();
            _modeRows.Clear();
            _modesHost = null;
            _modesNote = null;

            AddLabel(_modesCard, "AI 模式", 12f, true, P.Text, 24, 18);
            StringBuilder summary = new StringBuilder();
            foreach (ExtConfig.AiModeConfig m in _modes)
            {
                if (summary.Length > 0) summary.Append(" ｜ ");
                summary.Append(m.Name.Length > 0 ? m.Name : m.Id).Append(" ").Append(m.Code);
            }
            AddWrap(_modesCard, "在拼写中键入模式码即可进入对应模式，再键入一次退出。当前模式：" + summary.ToString() + "。", 9f, false, P.Muted, 24, 54, 620);
            AddWrap(_modesCard, "每个模式的名称、触发码和系统提示词都可以改，也可以新增或删除其它模式；模式码不区分大小写。切换模式码可直接换到新模式；退出码（默认 tc;）或再键入一次当前模式码则退出 AI 模式。", 9f, false, P.Muted, 24, 84, 620);
            AddWrap(_modesCard, "AI 模式只在输入法激活时有效：先打模式码，再按组合键或双击发送键即可生成。「剪贴板码」发送的是剪贴板中的文本，不需要先进入模式。", 9f, false, P.Muted, 24, 114, 620);
            AddWrap(_modesCard, "回复写入当前光标位置并记入回退账本，可用输入回退（默认 qq/）删掉；下一轮拼句不会把回复当成用户输入。失败原因会在屏幕一角提示。提示词只支持单行文本。", 9f, false, P.Muted, 24, 144, 620);

            FlowLayoutPanel host = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = false,
                Location = new Point(24, ModesHostTop), Margin = new Padding(0), Padding = new Padding(0),
                BackColor = P.Surface, Size = new Size(560, Math.Max(1, _modes.Count) * ModeRowStep)
            };
            _modesHost = host;
            _modesCard.Controls.Add(host);

            for (int i = 0; i < _modes.Count; i++)
            {
                int index = i;
                ExtConfig.AiModeConfig m = _modes[i];
                Panel row = new Panel
                {
                    Width = 560, Height = ModeRowHeight, BackColor = P.Surface,
                    Margin = new Padding(0, 0, 0, ModeRowStep - ModeRowHeight)
                };
                Label lId = UiKit.Label("标识", 8.5f, false, P.Muted);
                lId.Location = new Point(0, 8);
                row.Controls.Add(lId);
                TextBox idBox = MakeRowBox(row, m.Id, 36, 4, 90, false);
                Label lName = UiKit.Label("名称", 8.5f, false, P.Muted);
                lName.Location = new Point(138, 8);
                row.Controls.Add(lName);
                TextBox nameBox = MakeRowBox(row, m.Name, 176, 4, 150, false);
                Label lCode = UiKit.Label("触发码", 8.5f, false, P.Muted);
                lCode.Location = new Point(336, 8);
                row.Controls.Add(lCode);
                TextBox codeBox = MakeRowBox(row, m.Code, 390, 4, 80, false);
                Button remove = new GhostButton(P, "删除");
                remove.Font = new Font("Microsoft YaHei UI", 8.5f);
                remove.Size = new Size(56, 26);
                remove.Location = new Point(500, 3);
                remove.Click += delegate { RemoveMode(index); };
                row.Controls.Add(remove);
                TextBox promptBox = MakeRowBox(row, m.Prompt, 0, 36, 560, true);
                promptBox.Multiline = true;
                promptBox.AcceptsReturn = false;
                promptBox.ScrollBars = ScrollBars.Vertical;
                promptBox.WordWrap = true;
                promptBox.Height = 52;
                promptBox.Font = new Font("Microsoft YaHei UI", 9f);
                host.Controls.Add(row);
                ModeRow mr = new ModeRow();
                mr.Panel = row;
                mr.Id = idBox;
                mr.Name = nameBox;
                mr.Code = codeBox;
                mr.Prompt = promptBox;
                mr.Remove = remove;
                _modeRows.Add(mr);
            }

            int footerTop = ModesHostTop + Math.Max(1, _modes.Count) * ModeRowStep + 8;
            Button addBtn = new GhostButton(P, "＋ 添加模式");
            addBtn.Font = new Font("Microsoft YaHei UI", 9f);
            addBtn.Size = new Size(120, 32);
            addBtn.Location = new Point(24, footerTop);
            addBtn.Click += delegate { AddMode(); };
            _modesCard.Controls.Add(addBtn);
            Button saveBtn = new AccentButton(P, "保存模式");
            saveBtn.Font = new Font("Microsoft YaHei UI", 9f);
            saveBtn.Size = new Size(110, 32);
            saveBtn.Location = new Point(154, footerTop);
            saveBtn.Click += delegate { SaveModes(); };
            _modesCard.Controls.Add(saveBtn);
            _modesNote = UiKit.Label("模式改动后点「保存模式」，或点上面「保存设置」一起保存。", 9f, false, P.Muted);
            _modesNote.Location = new Point(276, footerTop + 8);
            _modesCard.Controls.Add(_modesNote);

            _modesCard.Height = footerTop + 32 + 24;
            _modesCard.ResumeLayout(true);
            LayoutModeRowWidths();
            AutoFlow(_modesCard, 22);
        }

        private TextBox MakeRowBox(Control parent, string text, int x, int y, int width, bool prompt)
        {
            TextBox box = new TextBox
            {
                Location = new Point(x, y), Size = new Size(width, 26),
                BackColor = P.Surface, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle,
                Font = prompt ? new Font("Microsoft YaHei UI", 9f) : new Font("Consolas", 10f), Text = text ?? ""
            };
            parent.Controls.Add(box);
            return box;
        }

        private void LayoutModeRowWidths()
        {
            if (_modesHost == null || _modesHost.IsDisposed) return;
            int inner = _modesCard.ClientSize.Width - 48;
            if (inner < 300) inner = 300;
            if (_modesHost.Width != inner) _modesHost.Width = inner;
            int rowW = inner;
            foreach (ModeRow r in _modeRows)
            {
                if (r.Panel.Width != rowW) r.Panel.Width = rowW;
                int pw = rowW - 2;
                if (pw < 200) pw = 200;
                if (r.Prompt.Width != pw) r.Prompt.Width = pw;
                int left = rowW - r.Remove.Width - 2;
                if (r.Remove.Left != left) r.Remove.Left = left;
            }
        }

        /// <summary>把各行输入框的当前文本写回 _modes（顺序与行一致）。</summary>
        private void SyncModesFromEditors()
        {
            for (int i = 0; i < _modeRows.Count && i < _modes.Count; i++)
            {
                ModeRow row = _modeRows[i];
                _modes[i].Id = (row.Id.Text ?? "").Trim().ToLowerInvariant();
                _modes[i].Name = (row.Name.Text ?? "").Trim();
                _modes[i].Code = (row.Code.Text ?? "").Trim();
                _modes[i].Prompt = (row.Prompt.Text ?? "").Trim();
            }
        }

        private bool ValidateModes(out string message)
        {
            message = "";
            if (_modes.Count == 0) { message = "至少保留一个 AI 模式。"; return false; }
            HashSet<string> ids = new HashSet<string>();
            HashSet<string> codes = new HashSet<string>();
            for (int i = 0; i < _modes.Count; i++)
            {
                ExtConfig.AiModeConfig m = _modes[i];
                string who = "第 " + (i + 1) + " 个模式" + (m.Name.Length > 0 ? "（" + m.Name + "）" : "");
                if (!ExtConfig.IsValidAiModeId(m.Id))
                {
                    message = who + "的标识无效：需为 1–24 个小写英文字母、数字、下划线或短横线，例如 custom。";
                    return false;
                }
                if (!ids.Add(m.Id)) { message = "模式标识重复：" + m.Id + "。每个模式的标识必须不同。"; return false; }
                if (ExtConfig.IsGlossaryReservedTrigger(m.Code))
                {
                    message = who + "的触发码 wy; 与 mj; 为保留的开关快捷码（外语学习 / 文曲星），不可配置。请改用其它触发码。";
                    return false;
                }
                if (!ExtConfig.IsValidAiTrigger(m.Code))
                {
                    message = who + "的触发码无效：需为 2–24 个可打印英文字符或符号，不能含空格，例如 rs;。";
                    return false;
                }
                if (!codes.Add(m.Code.ToLowerInvariant())) { message = "触发码重复：" + m.Code + "。每个模式的触发码必须不同（不区分大小写）。"; return false; }
                if (m.Prompt.Length == 0) { message = who + "的系统提示词不能为空。"; return false; }
            }
            return true;
        }

        private void AddMode()
        {
            SyncModesFromEditors();
            _modes.Add(new ExtConfig.AiModeConfig());
            BuildModesEditor();
            if (_modeRows.Count > 0)
            {
                ModeRow last = _modeRows[_modeRows.Count - 1];
                try { last.Id.Focus(); } catch { }
                try { _modesHost.ScrollControlIntoView(last.Panel); } catch { }
            }
        }

        private void RemoveMode(int index)
        {
            SyncModesFromEditors();
            if (_modes.Count <= 1)
            {
                Form.ShowError("不能删除", "至少保留一个 AI 模式。");
                return;
            }
            if (index < 0 || index >= _modes.Count) return;
            _modes.RemoveAt(index);
            BuildModesEditor();
        }

        private void ApplyNormalizedModes()
        {
            _modes.Clear();
            foreach (ExtConfig.AiModeConfig m in _config.AiModes) _modes.Add(m.Clone());
            BuildModesEditor();
        }

        private void SaveModes()
        {
            SyncModesFromEditors();
            string error;
            if (!ValidateModes(out error)) { Form.ShowError("AI 模式无效", error); return; }
            try
            {
                _config.AiModes = _modes;
                _config.Save();
                ApplyNormalizedModes();
                string stamp = DateTime.Now.ToString("HH:mm:ss");
                if (_modesNote != null) _modesNote.Text = "模式已保存（" + stamp + "），立即生效。";
                _note.Text = "已保存（" + stamp + "），立即生效。";
            }
            catch (Exception ex)
            {
                Form.ShowError("保存 AI 模式失败", ex.Message);
            }
        }

        private static bool HasStoredKey(string raw)
        {
            return !string.IsNullOrEmpty(raw);
        }

        private CheckBox MakeCheck(Control parent, string text, int x, int y, bool value)
        {
            CheckBox box = new CheckBox
            {
                Text = text, AutoSize = true, Location = new Point(x, y),
                Font = new Font("Microsoft YaHei UI", 9.5f), ForeColor = P.Text, BackColor = Color.Transparent,
                UseVisualStyleBackColor = false, Checked = value, Cursor = Cursors.Hand
            };
            parent.Controls.Add(box);
            return box;
        }

        private RadioButton MakeRadio(Control parent, string text, int x, int y, bool value)
        {
            RadioButton radio = new RadioButton
            {
                Text = text, AutoSize = true, Location = new Point(x, y),
                Font = new Font("Microsoft YaHei UI", 9.5f), ForeColor = P.Text, BackColor = Color.Transparent,
                UseVisualStyleBackColor = false, Checked = value, Cursor = Cursors.Hand
            };
            parent.Controls.Add(radio);
            return radio;
        }

        private TextBox MakeBox(Control parent, string text, int x, int y, int width)
        {
            TextBox box = new TextBox
            {
                Location = new Point(x, y), Size = new Size(width, 26),
                BackColor = P.Surface, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Consolas", 10f), Text = text ?? ""
            };
            parent.Controls.Add(box);
            return box;
        }

        private NumericUpDown MakeNum(Control parent, decimal min, decimal max, decimal value,
            int x, int y, int width, int decimals, decimal increment)
        {
            NumericUpDown num = new NumericUpDown
            {
                Minimum = min, Maximum = max, Value = value, DecimalPlaces = decimals, Increment = increment,
                Location = new Point(x, y), Size = new Size(width, 26),
                BackColor = P.Surface, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle
            };
            parent.Controls.Add(num);
            return num;
        }

        private static string EncryptApiKey(string plain)
        {
            byte[] data = Encoding.UTF8.GetBytes(plain);
            byte[] entropy = Encoding.UTF8.GetBytes(AiEntropy);
            byte[] cipher = ProtectedData.Protect(data, entropy, DataProtectionScope.CurrentUser);
            return "dpapi:" + Convert.ToBase64String(cipher);
        }

        private void SaveSettings()
        {
            string combo = ExtConfig.NormalizeKeyCombo(_txtCombo.Text);
            bool ctrl, alt, shift, win; char key;
            if (_chkCombo.Checked && combo.Length == 0)
            {
                Form.ShowError("组合键无效", "组合键需要至少一个修饰键（ctrl/alt/shift/win）加一个可打印 ASCII 主键，例如 ctrl+; 或 ctrl+alt+j。");
                return;
            }
            string clipCombo = ExtConfig.NormalizeKeyCombo(_txtClipCombo.Text);
            if (_chkClipCombo.Checked && clipCombo.Length == 0)
            {
                Form.ShowError("剪贴板组合键无效", "剪贴板组合键需要至少一个修饰键（ctrl/alt/shift/win）加一个可打印 ASCII 主键，例如 ctrl+alt+;。");
                return;
            }
            if (!ExtConfig.TryParseKeyCombo(_txtCombo.Text, out ctrl, out alt, out shift, out win, out key))
                combo = _config.AiCombo;
            if (!ExtConfig.TryParseKeyCombo(_txtClipCombo.Text, out ctrl, out alt, out shift, out win, out key))
                clipCombo = _config.AiClipCombo;

            string sendKey = _txtSendKey.Text ?? "";
            if (_chkDoubleTap.Checked && (sendKey.Length != 1 || sendKey[0] < 0x21 || sendKey[0] > 0x7e))
            {
                Form.ShowError("发送键无效", "发送键必须是单个可打印英文字符或符号，例如 /。");
                return;
            }

            string exitCode = (_txtExitCode.Text ?? "").Trim().ToLowerInvariant();
            if (ExtConfig.IsGlossaryReservedTrigger(exitCode))
            {
                Form.ShowError("退出码无效", "wy; 与 mj; 为保留的开关快捷码（外语学习 / 文曲星），不能用作退出码。");
                return;
            }
            if (!ExtConfig.IsValidAiTrigger(exitCode))
            {
                Form.ShowError("退出码无效", "退出码需为 2–24 个可打印英文字符或符号，例如 tc;。");
                return;
            }
            string clipCode = (_txtClipCode.Text ?? "").Trim().ToLowerInvariant();
            if (ExtConfig.IsGlossaryReservedTrigger(clipCode))
            {
                Form.ShowError("剪贴板码无效", "wy; 与 mj; 为保留的开关快捷码（外语学习 / 文曲星），不能用作剪贴板码。");
                return;
            }
            if (!ExtConfig.IsValidAiTrigger(clipCode))
            {
                Form.ShowError("剪贴板码无效", "剪贴板码需为 2–24 个可打印英文字符或符号，例如 jt;。");
                return;
            }

            string baseUrl = (_txtBaseUrl.Text ?? "").Trim();
            if (baseUrl.Length > 0 &&
                !baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                Form.ShowError("接口地址无效", "接口地址需以 http:// 或 https:// 开头；留空则使用默认地址。");
                return;
            }
            SyncModesFromEditors();
            string modeError;
            if (!ValidateModes(out modeError))
            {
                Form.ShowError("AI 模式无效", modeError);
                return;
            }
            string model = (_txtModel.Text ?? "").Trim();
            string source = _radComposition.Checked ? "composition" : (_radCommitted.Checked ? "committed" : "auto");
            string newKey = _txtApiKey.Text ?? "";
            try
            {
                _config.AiEnabled = _chkEnabled.Checked;
                _config.AiBaseUrl = baseUrl;
                _config.AiModel = model;
                _config.AiTemperature = (double)_numTemp.Value;
                _config.AiMaxTokens = (int)_numMaxTokens.Value;
                _config.AiTimeoutMs = (int)_numTimeout.Value;
                _config.AiComboEnabled = _chkCombo.Checked;
                _config.AiCombo = _chkCombo.Checked ? combo : _config.AiCombo;
                _config.AiClipComboEnabled = _chkClipCombo.Checked;
                _config.AiClipCombo = _chkClipCombo.Checked ? clipCombo : _config.AiClipCombo;
                _config.AiDoubleTapEnabled = _chkDoubleTap.Checked;
                _config.AiSendKey = sendKey;
                _config.AiDoubleTapMs = (int)_numDoubleTapMs.Value;
                _config.AiExitCode = exitCode;
                _config.AiClipCode = clipCode;
                _config.AiFallbackDefault = _chkFallback.Checked;
                _config.AiDiscardComposition = _chkDiscard.Checked;
                _config.AiSentenceOnly = _chkSentenceOnly.Checked;
                _config.AiSendAfter = _chkSendAfter.Checked;
                _config.AiSource = source;
                _config.AiSentenceMarks = _txtMarks.Text ?? "";
                _config.AiModes = _modes;
                if (_chkClearKey.Checked)
                {
                    _config.AiApiKeyRaw = "";
                }
                else if (newKey.Trim().Length > 0)
                {
                    _config.AiApiKeyRaw = EncryptApiKey(newKey.Trim());
                }
                _config.Save();

                string stored = _config.AiApiKeyRaw;
                _txtApiKey.Text = "";
                _chkClearKey.Checked = false;
                _lblKeyState.Text = HasStoredKey(stored)
                    ? (stored.StartsWith("dpapi:", StringComparison.OrdinalIgnoreCase) ? "当前已保存 Key（已加密）。" : "当前已保存 Key（明文，建议重新加密保存）。")
                    : "当前未保存 Key。";
                _txtBaseUrl.Text = _config.AiBaseUrl;
                _txtModel.Text = _config.AiModel;
                _txtCombo.Text = _config.AiCombo;
                _txtClipCombo.Text = _config.AiClipCombo;
                _txtExitCode.Text = _config.AiExitCode;
                _txtClipCode.Text = _config.AiClipCode;
                _txtMarks.Text = _config.AiSentenceMarks;
                _note.Text = "已保存（" + DateTime.Now.ToString("HH:mm:ss") + "），立即生效。";
                ApplyNormalizedModes();
            }
            catch (Exception ex)
            {
                Form.ShowError("保存 AI 助手设置失败", ex.Message);
            }
        }
    }
}
