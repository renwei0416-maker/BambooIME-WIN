using System;
using System.Drawing;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// 「扩展功能 → 快捷动作」设置页：开关、26 项内置动作、自定义动作表、
    /// 按键间隔、符号表、搜索地址与使用说明。设置写入数据根目录的 bamboo-ext.conf。
    /// </summary>
    public class ActionsPage : BambooPage
    {
        private readonly ExtConfig _config;
        private readonly CheckBox _chkEnabled;
        private readonly CheckBox _chkDefaults;
        private readonly TextBox _txtShortcuts;
        private readonly NumericUpDown _numGap;
        private readonly NumericUpDown _numMax;
        private readonly TextBox _txtSymbols;
        private readonly TextBox _txtSearchUrl;
        private Label _note;

        public ActionsPage(MainForm form) : base(form)
        {
            _config = ExtConfig.Load();


            // ── 启用开关 ──────────────────────────────────────────────
            CardPanel enable = NewCard(140);
            AddLabel(enable, "启用快捷动作", 12f, true, P.Text, 24, 18);
            _chkEnabled = MakeCheck(enable, "启用快捷动作（默认关闭）", 24, 56, _config.ActionsEnabled);
            AddWrap(enable, "开启后，在拼写中键入触发码（例如 c; 代表 Ctrl+C）即可触发；关闭时所有触发码都按普通输入处理。", 9f, false, P.Muted, 24, 92, 620);

            // ── 预置与自定义动作 ──────────────────────────────────────
            CardPanel list = NewCard(500);
            AddLabel(list, "预置与自定义动作", 12f, true, P.Text, 24, 18);
            _chkDefaults = MakeCheck(list, "使用内置的 26 项快捷动作（默认勾选）", 24, 56, _config.ActionsDefaults);
            AddWrap(list, "内置动作：z; 撤销、y; 重做、a; 全选、c; 复制、v; 粘贴、xx; 剪切；s;/x; 上/下移、g;/t; 行尾/行首；w; 选前一个词、b; 删前一个词、r; 删后一个词、kk; 删整行、hh; 复制整行；aa; 全选并复制、ww; 选中前一个词并复制、tt; 选中上方全部并复制、gg; 选中下方全部并复制、dd; 删整行、h;/e;/d; 行首/行尾/向后删除、ss; 选中到行首；ff; 删到前一个符号、f; 搜索最后上屏的文字。", 9f, false, P.Muted, 24, 90, 620);
            AddLabel(list, "自定义动作（每行一条，也可用空格分隔）", 10f, true, P.Text, 24, 196);
            _txtShortcuts = MakeMulti(list, _config.ActionsShortcuts, 24, 222, 620, 140);
            AddWrap(list, "格式：触发码=动作。动作可以是按键序列（多步用 - 连接，如 ctrl+a-ctrl+c），或 @to-symbol / @to-symbol-include / @delete / @ai / @ai:模式码 / @search。触发码 2–24 个英文字符或符号（中文标点会自动转成英文半角）；与内置相同的触发码以自定义为准；自定义里重复的触发码、与回退触发码相同的动作会被忽略。", 9f, false, P.Muted, 24, 370, 620);
            Button save = new AccentButton(P, "保存设置");
            AddButton(list, save, 24, 440, 120);
            Button fill = new GhostButton(P, "填入默认 26 项");
            AddButton(list, fill, 160, 440, 160);
            Button clear = new GhostButton(P, "清空自定义");
            AddButton(list, clear, 336, 440, 130);
            _note = AddLabel(list, "更改后点「保存设置」生效。", 9f, false, P.Muted, 486, 450);
            save.Click += delegate { SaveSettings(); };
            fill.Click += delegate { _txtShortcuts.Text = ExtConfig.DefaultActionShortcutsText; };
            clear.Click += delegate { _txtShortcuts.Text = ""; };

            // ── 按键与符号 ────────────────────────────────────────────
            CardPanel option = NewCard(380);
            AddLabel(option, "按键与符号", 12f, true, P.Text, 24, 18);
            AddLabel(option, "按键间隔（毫秒）", 10f, true, P.Text, 24, 62);
            _numGap = MakeNum(option, ExtConfig.MinActionsKeyGapMs, ExtConfig.MaxActionsKeyGapMs,
                _config.ActionsKeyGapMs, 200, 56, 86, 0, 5m);
            AddWrap(option, "相邻两步之间等待多久（0–500，默认 30）。终端等程序对按键间隔敏感，可适当调大。", 9f, false, P.Muted, 24, 90, 620);
            AddLabel(option, "单次最多处理字数", 10f, true, P.Text, 24, 136);
            _numMax = MakeNum(option, ExtConfig.MinActionsMaxCodePoints, ExtConfig.MaxActionsMaxCodePoints,
                _config.ActionsMaxCodePoints, 200, 130, 100, 0, 10m);
            AddWrap(option, "ff; 等按符号删除时最多回头处理的字符数（1–2000，默认 500），与回退的上限无关。", 9f, false, P.Muted, 24, 164, 620);
            AddLabel(option, "符号表", 10f, true, P.Text, 24, 210);
            _txtSymbols = MakeBox(option, _config.ActionsSymbols, 200, 204, 440);
            AddWrap(option, "供 @to-symbol 使用，默认收录常见中英文标点；可用 \\n 表示换行、\\t 表示制表、\\\\ 表示反斜杠。", 9f, false, P.Muted, 24, 234, 620);
            AddLabel(option, "搜索地址", 10f, true, P.Text, 24, 280);
            _txtSearchUrl = MakeBox(option, _config.ActionsSearchUrl, 200, 274, 440);
            AddWrap(option, "供 @search 使用；%s 会替换为编码后的搜索词（没有 %s 就接在末尾），留空恢复百度搜索。", 9f, false, P.Muted, 24, 304, 620);

            // ── 使用说明 ──────────────────────────────────────────────
            CardPanel usage = NewCard(400);
            AddLabel(usage, "怎么用", 12f, true, P.Text, 24, 18);
            AddWrap(usage, "① 在任意输入框里刚上屏一段文字后，想撤销就键入 z;：先打 z，再打 ;（不用先打拼音也可以）。触发码完整时输入法会清掉这两个字母并发送 Ctrl+Z。", 9.5f, false, P.Muted, 24, 56, 620);
            AddWrap(usage, "② 常用：c; 复制、v; 粘贴、a; 全选、xx; 剪切、s;/x; 光标上/下移、g;/t; 行尾/行首、d; 向后删除、b; 删前一个词、kk; 删整行。", 9.5f, false, P.Muted, 24, 88, 620);
            AddWrap(usage, "③ 批量：aa; 全选后复制、ww; 选中前一个词并复制、hh; 选中到行首并复制、tt;/gg; 选中光标上方/下方全部并复制。", 9.5f, false, P.Muted, 24, 120, 620);
            AddWrap(usage, "④ 删除类：ff; 从光标处删到前一个符号（保留符号）；@to-symbol-include 连符号一起删；删除范围由「符号表」决定。", 9.5f, false, P.Muted, 24, 152, 620);
            AddWrap(usage, "⑤ @delete 与输入回退（默认 qq/）共用账本，删掉最近一笔上屏内容；@ai 进入或退出 AI 默认模式，@ai:eg 进入英文翻译模式（模式码见 AI 助手设置页）；@search 用最后上屏的文字打开搜索。", 9.5f, false, P.Muted, 24, 184, 620);
            AddWrap(usage, "⑥ 快捷动作用 SendInput 向当前窗口合成按键，不注入其它进程：以管理员身份运行的窗口（UIPI）收不到；终端里 Ctrl+字母 的含义由终端程序自己决定。", 9.5f, false, P.Muted, 24, 216, 620);
            AddWrap(usage, "⑦ 触发条件：之前已输入的拼写以触发码的前缀结尾，且本次键入的字符正好是触发码最后一个字符（前面没有拼音时直接打触发码也可以）；触发后当前拼写会被清掉。", 9.5f, false, P.Muted, 24, 248, 620);
            AddWrap(usage, "⑧ 启用后内置动作默认参与；与内置相同的触发码以自定义为准（内置那一项被取代）。自定义里自己重复的触发码、或与回退触发码冲突的动作会被忽略。", 9.5f, false, P.Muted, 24, 280, 620);

            AutoFlowAll();
        }

        public override bool SupportsResetDefaults { get { return true; } }

        public override void ResetDefaults()
        {
            ExtConfig cfg = ExtConfig.Load();
            cfg.RemoveSection("actions.");
            cfg.Save();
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

        private TextBox MakeMulti(Control parent, string text, int x, int y, int width, int height)
        {
            TextBox box = new TextBox
            {
                Location = new Point(x, y), Size = new Size(width, height),
                Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, WordWrap = false,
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

        private void SaveSettings()
        {
            string url = (_txtSearchUrl.Text ?? "").Trim();
            if (url.Length > 0 &&
                !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                Form.ShowError("搜索地址无效", "搜索地址需以 http:// 或 https:// 开头；留空则使用默认的百度搜索。");
                return;
            }
            char[] shortcutSeparators = new char[] { ' ', '\t', '\r', '\n' };
            foreach (string piece in (_txtShortcuts.Text ?? "").Split(shortcutSeparators, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = piece.IndexOf('=');
                if (eq <= 0 || eq + 1 >= piece.Length) continue;
                if (ExtConfig.IsGlossaryReservedTrigger(piece.Substring(0, eq)))
                {
                    Form.ShowError("快捷动作无效", "wy; 与 mj; 为保留的开关快捷码（外语学习 / 文曲星），不能配置为快捷动作。");
                    return;
                }
            }
            try
            {
                _config.ActionsEnabled = _chkEnabled.Checked;
                _config.ActionsDefaults = _chkDefaults.Checked;
                _config.ActionsShortcuts = _txtShortcuts.Text ?? "";
                _config.ActionsKeyGapMs = (int)_numGap.Value;
                _config.ActionsMaxCodePoints = (int)_numMax.Value;
                _config.ActionsSymbols = _txtSymbols.Text ?? "";
                _config.ActionsSearchUrl = url;
                _config.Save();

                _txtShortcuts.Text = _config.ActionsShortcuts;
                _txtSymbols.Text = _config.ActionsSymbols;
                _txtSearchUrl.Text = _config.ActionsSearchUrl;
                _note.Text = "已保存（" + DateTime.Now.ToString("HH:mm:ss") + "），立即生效。";
            }
            catch (Exception ex)
            {
                Form.ShowError("保存快捷动作设置失败", ex.Message);
            }
        }
    }
}
