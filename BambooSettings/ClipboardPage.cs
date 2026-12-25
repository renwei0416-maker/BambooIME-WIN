using System;
using System.Drawing;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// 「扩展功能 → 剪贴板」设置页：记录开关、历史上限、敏感内容隐藏、敏感关键词、
    /// 单行粘贴与三类自动识别。读写全部经由 ClipboardSettings（clipboard.ini）。
    /// 剪贴板历史由 WeaselServer 在托盘下方小三角的「剪贴板」入口里展示与粘贴。
    /// </summary>
    public class ClipboardPage : BambooPage
    {
        private readonly ClipboardSettings _settings;
        private readonly CheckBox _chkEnabled;
        private readonly NumericUpDown _numMaxItems;
        private readonly CheckBox _chkMask;
        private readonly TextBox _txtWords;
        private readonly CheckBox _chkSingleLine;
        private readonly CheckBox _chkLinks;
        private readonly CheckBox _chkContacts;
        private readonly CheckBox _chkAddress;
        private readonly Label _note;

        public ClipboardPage(MainForm form) : base(form)
        {
            _settings = ClipboardSettings.Load();

            HeroPanel hero = new HeroPanel(P, "剪贴板", "托盘小三角唤出，记录文本、链接、电话、地址与图片；敏感条目脱敏显示。");
            hero.Width = 700;
            Stack.Controls.Add(hero);

            // ── 记录与显示 ────────────────────────────────────────────
            CardPanel record = NewCard(340);
            AddLabel(record, "记录与显示", 12f, true, P.Text, 24, 18);

            _chkEnabled = MakeCheck(record, "启用剪贴板历史监听（默认开启）", 24, 62, _settings.Enabled);
            AddWrap(record, "开启后，复制文本、链接、电话、邮箱、地址与图片都会记入本机历史；关闭后不再记录新内容，已有历史仍可在面板里查看与粘贴。", 9f, false, P.Muted, 24, 96, 660);

            AddLabel(record, "历史上限（条）", 10f, true, P.Text, 24, 152);
            _numMaxItems = MakeNum(record, ClipboardInfo.MinMaxItems, ClipboardInfo.MaxMaxItems,
                _settings.MaxItems, 200, 146, 100, ClipboardInfo.MaxItemsStep);
            AddWrap(record, "最多保留的记录条数，范围 20–500，默认 100。超出上限时先清理最早的未收藏条目，收藏的条目始终保留。", 9f, false, P.Muted, 24, 180, 660);

            _chkMask = MakeCheck(record, "隐藏敏感内容（面板列表中脱敏显示，粘贴时仍为原文）", 24, 232, _settings.MaskSensitive);
            AddWrap(record, "开启后，包含任一关键词的文本条目在面板里显示为「已隐藏敏感内容」，只能按类型筛选，不支持按内容搜索；选中粘贴时写回完整原文。图片条目不参与关键词脱敏。", 9f, false, P.Muted, 24, 264, 660);

            AddLabel(record, "敏感关键词", 10f, true, P.Text, 24, 316);
            _txtWords = new TextBox
            {
                Location = new Point(128, 310), Size = new Size(360, 26),
                BackColor = P.Surface, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Microsoft YaHei UI", 10f), Text = _settings.SensitiveWords ?? ""
            };
            record.Controls.Add(_txtWords);

            // ── 粘贴与识别 ────────────────────────────────────────────
            CardPanel paste = NewCard(392);
            AddLabel(paste, "粘贴与识别", 12f, true, P.Text, 24, 18);

            _chkSingleLine = MakeCheck(paste, "单行粘贴（把换行转成空格，适合地址栏与搜索框）", 24, 62, _settings.SingleLine);
            AddWrap(paste, "只影响粘贴文本时的换行：多行内容会合并成一行，连续空行合并为一个空格。", 9f, false, P.Muted, 24, 96, 660);

            AddLabel(paste, "自动识别类型", 10f, true, P.Text, 24, 144);
            _chkLinks = MakeCheck(paste, "链接", 24, 176, _settings.DetectLinks);
            _chkContacts = MakeCheck(paste, "电话与邮箱", 160, 176, _settings.DetectContacts);
            _chkAddress = MakeCheck(paste, "地址", 330, 176, _settings.DetectAddress);
            AddWrap(paste, "按内容自动归类，用于面板顶部的类型筛选与条目标签；识别全部在本机完成，不会修改或上传剪贴板内容。关闭某一类后，该类型不再被单独识别，仍可归入文本。", 9f, false, P.Muted, 24, 210, 660);

            Button save = new AccentButton(P, "保存设置");
            AddButton(paste, save, 24, 264, 140);
            _note = AddLabel(paste, "更改后点「保存设置」生效。", 9f, false, P.Muted, 180, 274);
            save.Click += delegate { SaveSettings(); };
            _txtWords.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    SaveSettings();
                }
            };

            AddWrap(paste, "设置写入当前方案数据目录下的 clipboard.ini（UTF-8 无 BOM），供 WeaselServer 读取，保存后下次唤出面板即生效。", 9f, false, P.Muted, 24, 316, 660);
            AddWrap(paste, "剪贴板历史保存在同目录的 bamboo-clipboard.dat，粘贴过的图片在 bamboo-clipboard-images。历史只在本机保存，不提供云同步；本版也不提供候选建议、来源过滤与分词。", 9f, false, P.Muted, 24, 352, 660);

            AutoFlowAll();
        }

        /// <summary>「恢复本页默认」：把 clipboard.ini 写回八项出厂默认值。</summary>
        public override bool SupportsResetDefaults { get { return true; } }

        public override void ResetDefaults()
        {
            string error;
            if (!ClipboardSettings.Defaults().TrySave(out error))
                throw new InvalidOperationException(error ?? "无法写入剪贴板配置文件。");
        }

        private CheckBox MakeCheck(Control parent, string text, int x, int y, bool isChecked)
        {
            CheckBox box = new CheckBox
            {
                Text = text, AutoSize = true, Location = new Point(x, y),
                Font = new Font("Microsoft YaHei UI", 10f), ForeColor = P.Text, BackColor = Color.Transparent,
                UseVisualStyleBackColor = false, Checked = isChecked, Cursor = Cursors.Hand
            };
            parent.Controls.Add(box);
            return box;
        }

        private NumericUpDown MakeNum(Control parent, int min, int max, int value, int x, int y, int width, int increment)
        {
            NumericUpDown num = new NumericUpDown
            {
                Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, value)),
                Increment = increment, DecimalPlaces = 0,
                Location = new Point(x, y), Size = new Size(width, 26),
                BackColor = P.Surface, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle
            };
            parent.Controls.Add(num);
            return num;
        }

        private void SaveSettings()
        {
            _settings.Enabled = _chkEnabled.Checked;
            _settings.MaxItems = (int)_numMaxItems.Value;
            _settings.MaskSensitive = _chkMask.Checked;
            _settings.SensitiveWords = _txtWords.Text;
            _settings.SingleLine = _chkSingleLine.Checked;
            _settings.DetectLinks = _chkLinks.Checked;
            _settings.DetectContacts = _chkContacts.Checked;
            _settings.DetectAddress = _chkAddress.Checked;
            _settings.Normalize();

            string error;
            if (!_settings.TrySave(out error))
            {
                _note.ForeColor = ThemeUi.ErrorColor(P);
                _note.Text = "保存失败，原配置未改动。";
                Form.ShowError("保存剪贴板设置失败", (error ?? "未知错误") + "\r\n\r\n配置文件：" + ClipboardInfo.ConfigPath);
                return;
            }

            // 回写归一后的值，让界面与写入 INI 的内容一致。
            SetValue(_numMaxItems, _settings.MaxItems);
            _txtWords.Text = _settings.SensitiveWords;

            _note.ForeColor = P.Muted;
            _note.Text = "已保存（" + DateTime.Now.ToString("HH:mm:ss") + "）。";
        }

        private static void SetValue(NumericUpDown num, int value)
        {
            decimal v = value;
            if (v < num.Minimum) v = num.Minimum;
            if (v > num.Maximum) v = num.Maximum;
            num.Value = v;
        }
    }
}
