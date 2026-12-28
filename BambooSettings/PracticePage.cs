using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// 「输入配置 → 打字练习」：与 Android 版同一份练习思路（双拼方案 / 辅码方案两种模式、字频或随机出题），
    /// 面板由输入法托盘下方的小三角唤出，可拖动、可隐藏。
    /// 配置写入数据根目录的 practice.ini（UTF-8 无 BOM、LF），WeaselServer 的练习面板每次显示都会重新读取。
    /// </summary>
    public class PracticePage : BambooPage
    {
        private readonly CheckBox _chkEnabled;
        private readonly Label _lblState;
        private readonly ComboBox _cboScheme;
        private readonly ComboBox _cboAux;
        private readonly CheckBox _chkHint;
        private readonly ComboBox _cboOrder;
        private readonly Label _note;
        private readonly Label _lblPath;

        public PracticePage(MainForm form) : base(form)
        {
            PracticeConfig _config = PracticeConfig.LoadFrom(ConfigPath);

            // ── 启用 ──────────────────────────────────────────────────
            CardPanel enableCard = NewCard(160);
            AddLabel(enableCard, "打字练习", 12f, true, P.Text, 24, 18);
            _chkEnabled = new CheckBox
            {
                Text = "启用打字练习", AutoSize = true, Location = new Point(24, 56),
                Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold), ForeColor = P.Text,
                BackColor = Color.Transparent, UseVisualStyleBackColor = false,
                Checked = _config.Enabled, Cursor = Cursors.Hand
            };
            enableCard.Controls.Add(_chkEnabled);
            _lblState = AddLabel(enableCard, _config.Enabled ? "已开启：三角菜单会显示「打字练习」" : "已关闭：三角菜单不显示入口", 9f, false,
                _config.Enabled ? P.Success : P.Muted, 200, 59);
            AddWrap(enableCard, "开启后，输入法托盘下方的小三角菜单里会出现「打字练习」。练习面板独立悬浮、可拖动、可移出屏幕上方；练习时字母和退格由面板接收，不会进入候选窗。关闭后立即恢复普通输入，已经开始的练习不会保存。", 9f, false, P.Muted, 24, 92, 660);

            // ── 练习内容 ──────────────────────────────────────────────
            CardPanel contentCard = NewCard(372);
            AddLabel(contentCard, "练习内容", 12f, true, P.Text, 24, 18);

            AddLabel(contentCard, "双拼方案", 10f, true, P.Text, 24, 62);
            _cboScheme = MakeCombo(200, 57, 260);
            for (int i = 0; i < PracticeConfig.DpOrder.Length; i++) _cboScheme.Items.Add(PracticeConfig.SchemeLabel(i));
            _cboScheme.SelectedIndex = PracticeConfig.SchemeIndexOf(_config.Scheme);
            contentCard.Controls.Add(_cboScheme);
            AddWrap(contentCard, "双拼模式下每题给出一个汉字的双拼编码（两码）。默认小鹤双拼，自然码已校验；搜狗、微软、智能ABC、紫光、国标、首道来自与 Android 版相同的码表，标记为「未校验」，个别字可能与对应输入法的码略有出入。", 9f, false, P.Muted, 24, 94, 660);

            AddLabel(contentCard, "辅码方案", 10f, true, P.Text, 24, 162);
            _cboAux = MakeCombo(200, 157, 260);
            for (int i = 0; i < PracticeConfig.AuxOrder.Length; i++) _cboAux.Items.Add(PracticeConfig.AuxLabel(i));
            _cboAux.SelectedIndex = PracticeConfig.AuxIndexOf(_config.AuxVariant);
            contentCard.Controls.Add(_cboAux);
            AddWrap(contentCard, "辅码模式下每题作答的是辅码（两码，例如小鹤辅助的「bu」），与双拼方案互不影响，可各自选择；练习过程中点面板上的模式标签也能临时切换。", 9f, false, P.Muted, 24, 194, 660);

            _chkHint = new CheckBox
            {
                Text = "显示提示（默认关闭）", AutoSize = true, Location = new Point(24, 254),
                Font = new Font("Microsoft YaHei UI", 10f), ForeColor = P.Text, BackColor = Color.Transparent,
                UseVisualStyleBackColor = false, Checked = _config.ShowHint, Cursor = Cursors.Hand
            };
            contentCard.Controls.Add(_chkHint);
            AddWrap(contentCard, "开启后题目下方会直接显示答案提示：双拼编码（及可选的另一码）或全部辅码，以及汉字的拆分；关闭时可在练习中随时点「提示」查看，不会计错。", 9f, false, P.Muted, 24, 286, 660);

            AddLabel(contentCard, "出题顺序", 10f, true, P.Text, 24, 336);
            _cboOrder = MakeCombo(200, 331, 260);
            _cboOrder.Items.Add("按字频（默认顺序）");
            _cboOrder.Items.Add("随机抽取");
            _cboOrder.SelectedIndex = _config.Order == PracticeConfig.OrderRandom ? 1 : 0;
            contentCard.Controls.Add(_cboOrder);

            // ── 保存与说明 ────────────────────────────────────────────
            CardPanel saveCard = NewCard(292);
            AddLabel(saveCard, "保存与说明", 12f, true, P.Text, 24, 18);
            Button save = new AccentButton(P, "保存设置");
            AddButton(saveCard, save, 24, 56, 140);
            _note = AddLabel(saveCard, "更改后点「保存设置」生效。", 9f, false, P.Muted, 180, 66);
            save.Click += delegate { SaveSettings(); };
            AddWrap(saveCard, "保存后写入下面的 practice.ini；下次打开三角菜单或练习面板时会重新读取，无需重启输入法。练习中切换模式或出题顺序也会即时写回本文件。", 9f, false, P.Muted, 24, 108, 660);
            _lblPath = AddWrap(saveCard, "配置文件：" + ConfigPath, 9f, false, P.Muted, 24, 144, 660);
            AddWrap(saveCard, "练习面板：题面显示汉字与拼音、进度和两个编码格；答对一题自动进入下一题，答错可用退格修改；可点「提示」「下一个」「随机抽 / 按字频」「退出」，按住标题区域可拖动。按 Esc 或再次点三角菜单可隐藏面板。", 9f, false, P.Muted, 24, 174, 660);
            AddWrap(saveCard, "「恢复本页默认」会把开关、方案、提示和顺序恢复为初始状态并立即写入 practice.ini。", 9f, false, P.Muted, 24, 226, 660);

            AutoFlowAll();
        }

        private static string ConfigPath { get { return Path.Combine(DataStore.Root, PracticeConfig.FileName); } }

        private ComboBox MakeCombo(int x, int y, int width)
        {
            return new ComboBox
            {
                Location = new Point(x, y), Size = new Size(width, 28), DropDownStyle = ComboBoxStyle.DropDownList,
                Font = new Font("Microsoft YaHei UI", 9.5f), BackColor = P.Surface, ForeColor = P.Text, FlatStyle = FlatStyle.Flat
            };
        }

        public override bool SupportsResetDefaults { get { return true; } }

        public override void ResetDefaults()
        {
            PracticeConfig cfg = PracticeConfig.Defaults();
            string error;
            if (!cfg.TrySave(DataStore.Root, out error))
                throw new InvalidOperationException(error ?? "无法写入打字练习配置文件。");
            ApplyToUi(cfg);
        }

        private void ApplyToUi(PracticeConfig cfg)
        {
            _chkEnabled.Checked = cfg.Enabled;
            _cboScheme.SelectedIndex = PracticeConfig.SchemeIndexOf(cfg.Scheme);
            _cboAux.SelectedIndex = PracticeConfig.AuxIndexOf(cfg.AuxVariant);
            _chkHint.Checked = cfg.ShowHint;
            _cboOrder.SelectedIndex = cfg.Order == PracticeConfig.OrderRandom ? 1 : 0;
            UpdateEnabledText();
        }

        private void UpdateEnabledText()
        {
            _lblState.Text = _chkEnabled.Checked ? "已开启：三角菜单会显示「打字练习」" : "已关闭：三角菜单不显示入口";
            _lblState.ForeColor = _chkEnabled.Checked ? P.Success : P.Muted;
        }

        private void SaveSettings()
        {
            // 当前练习模式（双拼/辅码）由面板顶部的模式标签切换并写回本文件；设置页不提供模式选项，保存时保留原值。
            PracticeConfig cfg = PracticeConfig.LoadFrom(ConfigPath);
            cfg.Enabled = _chkEnabled.Checked;
            cfg.Scheme = PracticeConfig.DpOrder[Math.Max(0, _cboScheme.SelectedIndex)];
            cfg.AuxVariant = PracticeConfig.AuxOrder[Math.Max(0, _cboAux.SelectedIndex)];
            cfg.ShowHint = _chkHint.Checked;
            cfg.Order = _cboOrder.SelectedIndex == 1 ? PracticeConfig.OrderRandom : PracticeConfig.OrderFreq;
            cfg.Normalize();
            string error;
            if (!cfg.TrySave(DataStore.Root, out error))
            {
                _note.ForeColor = ThemeUi.ErrorColor(P);
                _note.Text = "保存失败，原配置未改动。";
                Form.ShowError("保存打字练习设置失败", (error ?? "未知错误") + "\r\n\r\n配置文件：" + ConfigPath);
                return;
            }
            ApplyToUi(cfg);
            if (_chkEnabled.Checked)
            {
                // 面板每次打开都会重新读取；这里只刷新状态文字。
                UpdateEnabledText();
            }
            _note.ForeColor = P.Muted;
            _note.Text = "已保存（" + DateTime.Now.ToString("HH:mm:ss") + "）。";
        }
    }
}
