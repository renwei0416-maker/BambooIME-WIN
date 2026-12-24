using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// 「扩展功能 → 输入回退」设置页：启用开关、触发码与单次最多回退字数。
    /// 设置写入数据根目录的 bamboo-ext.conf，服务端在文件变化后自动重读，
    /// 不需要重新部署。
    /// </summary>
    public class RevertPage : BambooPage
    {
        private readonly ExtConfig _config;
        private readonly CheckBox _chkEnabled;
        private readonly TextBox _txtTriggers;
        private readonly NumericUpDown _numMax;
        private readonly Label _note;

        public RevertPage(MainForm form) : base(form)
        {
            _config = ExtConfig.Load();

            HeroPanel hero = new HeroPanel(P, "输入回退", "打个触发码，把刚上屏的文字删掉重来，不必反复按退格。");
            hero.Width = 700;
            Stack.Controls.Add(hero);

            // ── 启用开关 ──────────────────────────────────────────────
            CardPanel enable = NewCard(150);
            AddLabel(enable, "启用输入回退", 12f, true, P.Text, 24, 18);
            _chkEnabled = new CheckBox
            {
                Text = "启用输入回退（默认开启）", AutoSize = true, Location = new Point(24, 56),
                Font = new Font("Microsoft YaHei UI", 10f), ForeColor = P.Text, BackColor = Color.Transparent,
                UseVisualStyleBackColor = false, Checked = _config.RevertEnabled, Cursor = Cursors.Hand
            };
            enable.Controls.Add(_chkEnabled);
            AddWrap(enable, "开启后，在拼写过程中直接键入触发码（默认 qq/；先打了拼音再接着打触发码也可以）即触发回退；关闭后这些按键按普通输入处理。", 9f, false, P.Muted, 24, 98, 620);

            // ── 触发码与回退范围 ──────────────────────────────────────
            CardPanel rules = NewCard(392);
            AddLabel(rules, "触发码与回退范围", 12f, true, P.Text, 24, 18);
            AddLabel(rules, "触发码", 10f, true, P.Text, 24, 62);
            _txtTriggers = new TextBox
            {
                Location = new Point(100, 56), Size = new Size(300, 26),
                BackColor = P.Surface, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Consolas", 10f), Text = string.Join(" ", _config.RevertTriggers.ToArray())
            };
            rules.Controls.Add(_txtTriggers);
            AddWrap(rules, "默认 qq/：拼写以 qq 结尾时键入 / 触发回退（先打拼音再接着打 qq/ 也可以）。多个触发码用空格或 | 分隔；每个 2–24 个英文字符或符号（不能含 | # =），不区分大小写；中文标点（如 ，；！）会自动转成对应英文半角符号。", 9f, false, P.Muted, 24, 96, 620);

            AddLabel(rules, "单次最多回退字数", 10f, true, P.Text, 24, 160);
            _numMax = new NumericUpDown
            {
                Minimum = ExtConfig.MinMaxCodePoints, Maximum = ExtConfig.MaxMaxCodePoints,
                Value = _config.RevertMaxCodePoints,
                Location = new Point(190, 154), Size = new Size(86, 26),
                BackColor = P.Surface, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle
            };
            rules.Controls.Add(_numMax);
            AddWrap(rules, "按 Unicode 字符计：一个汉字或一个表情算 1 个字。默认 500，范围 1–2000。只回退最近一笔上屏内容的末尾，不会跨到上一笔。", 9f, false, P.Muted, 24, 194, 620);

            Button save = new AccentButton(P, "保存设置");
            AddButton(rules, save, 24, 252, 140);
            _note = AddLabel(rules, "更改后点「保存设置」生效。", 9f, false, P.Muted, 180, 262);
            save.Click += delegate { SaveSettings(); };
            _txtTriggers.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    SaveSettings();
                }
            };

            AddWrap(rules, "设置保存在数据根目录的 bamboo-ext.conf（UTF-8）。保存后服务端自动重读，不需要重新部署。", 9f, false, P.Muted, 24, 308, 620);
            AddWrap(rules, "如果文件被手工改坏，无法识别的触发码会被忽略；全部无效时回到默认的 qq/。", 9f, false, P.Muted, 24, 336, 620);

            // ── 使用说明 ──────────────────────────────────────────────
            CardPanel usage = NewCard(280);
            AddLabel(usage, "怎么用", 12f, true, P.Text, 24, 18);
            AddWrap(usage, "① 正常打字，出现候选后不要按空格或回车，直接接着键入触发码（默认先打 qq、再打 /；一开始直接打 qq/ 也可以）。", 9.5f, false, P.Muted, 24, 56, 620);
            AddWrap(usage, "② 触发后不会上屏编码：未上屏的拼写先被取消，然后删除最近一次上屏内容的末尾（最多 N 个字）。", 9.5f, false, P.Muted, 24, 84, 620);
            AddWrap(usage, "③ 想继续往前回退，再键入一次触发码即可。候选上屏、语音整段上屏和语音直接上屏的文字，都会记入回退账本。", 9.5f, false, P.Muted, 24, 112, 620);
            AddWrap(usage, "④ 回退由输入法合成退格键（Backspace）删除光标前的文字，不再逐字核对；管理员权限窗口（UIPI）通常收不到。", 9.5f, false, P.Muted, 24, 140, 620);
            AddWrap(usage, "⑤ 回退删的是当前光标前的内容：光标挪到别处再敲触发码，删掉的会是新位置前的文字；@delete、@to-symbol 同理。", 9.5f, false, P.Muted, 24, 168, 620);
            AddWrap(usage, "⑥ 回退账本只保留最近 50 笔上屏记录，重启输入法服务后清空。删掉的文字不会进入剪贴板，也不会被恢复。", 9.5f, false, P.Muted, 24, 196, 620);

            AutoFlowAll();
        }

        public override bool SupportsResetDefaults { get { return true; } }

        public override void ResetDefaults()
        {
            ExtConfig cfg = ExtConfig.Load();
            cfg.RemoveSection("revert.");
            cfg.Save();
        }

        private void SaveSettings()
        {
            List<string> tokens = ExtConfig.TokenizeTriggerInput(_txtTriggers.Text);
            List<string> valid = new List<string>();
            List<string> invalid = new List<string>();
            foreach (string raw in tokens)
            {
                string t = ExtConfig.NormalizeTriggerText(raw.Trim()).ToLowerInvariant();
                if (t.Length == 0) continue;
                if (!ExtConfig.IsValidTrigger(t)) { invalid.Add(raw); continue; }
                if (!valid.Contains(t)) valid.Add(t);
            }
            if (invalid.Count > 0)
            {
                Form.ShowError("触发码无效", "这些触发码不符合要求：" + string.Join("、", invalid.ToArray()) +
                    "\r\n每个触发码需为 2–24 个英文字符或符号（中文标点会自动转成英文半角），且不能包含 | # =。");
                return;
            }
            if (valid.Count == 0)
            {
                Form.ShowError("缺少触发码", "请至少填写一个触发码，例如 qq/。");
                return;
            }
            try
            {
                _config.RevertEnabled = _chkEnabled.Checked;
                _config.RevertTriggers = valid;
                _config.RevertMaxCodePoints = (int)_numMax.Value;
                _config.Save();
                _txtTriggers.Text = string.Join(" ", valid.ToArray());
                _note.Text = "已保存（" + DateTime.Now.ToString("HH:mm:ss") + "），立即生效。";
            }
            catch (Exception ex)
            {
                Form.ShowError("保存输入回退设置失败", ex.Message);
            }
        }
    }
}
