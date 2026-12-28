using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// 输入配置向导：拼音流程为输入方式 → 编码方式 → 辅助码 → 辅助码版本 → 完成；
    /// 五笔与郑码流程为输入方式 → 选择内置方案包 → 安装并部署 → 完成。
    /// </summary>
    public class WizardPage : BambooPage
    {
        private enum WizardInput { Pinyin, Wubi, Zhengma }

        private WizardInput _input = WizardInput.Pinyin;
        private int _step;          // 0 输入方式；拼音 1→4；五笔/郑码 1 方案确认、4 完成
        private bool _shuangpin;
        private bool _showSchemes;
        private string _scheme = "";
        private int _aux;
        private string _selectedProFile = "";
        private bool _redeployOnly;
        private bool _updateMode;
        private string _lastSummary = "";
        private string _selectedShapeKey = "";

        public WizardPage(MainForm form) : base(form)
        {
            _aux = WanxiangCatalog.AuxNone;
            if (form.WanxiangProUpdateRequested)
            {
                form.WanxiangProUpdateRequested = false;
                OpenProUpdate();
            }
            else RebuildBody();
        }

        /// <summary>从版本提醒进入 Pro 更新；有可信的历史选择时直接到第 4 步，否则从第 1 步重新确认。</summary>
        private void OpenProUpdate()
        {
            WanxiangSelection saved = WanxiangUpdates.LoadSelection();
            bool valid = saved != null && FindProVariant(saved.VariantFile) != null &&
                (saved.Aux == WanxiangCatalog.AuxDirect || saved.Aux == WanxiangCatalog.AuxIndirect);
            ResetAll();
            _updateMode = true;
            if (valid)
            {
                _input = WizardInput.Pinyin;
                _shuangpin = saved.Shuangpin;
                _scheme = saved.Scheme ?? "";
                _aux = saved.Aux;
                _selectedProFile = saved.VariantFile;
                _step = 4;
            }
            RebuildBody();
        }

        private string EncodingLabel()
        {
            if (!_shuangpin) return "全拼";
            return "双拼（" + (_scheme.Length > 0 ? _scheme : "未选择") + "）";
        }

        private static string AuxName(int aux)
        {
            if (aux == WanxiangCatalog.AuxDirect) return "直接辅助码";
            if (aux == WanxiangCatalog.AuxIndirect) return "间接辅助码";
            return "不使用";
        }

        private static string AuxNextText(int aux)
        {
            return aux == WanxiangCatalog.AuxNone ? "开始部署Base版双拼" : "选择辅助码版本";
        }

        private void ResetAll()
        {
            _input = WizardInput.Pinyin;
            _step = 0;
            _shuangpin = false;
            _showSchemes = false;
            _scheme = "";
            _aux = WanxiangCatalog.AuxNone;
            _selectedProFile = "";
            _redeployOnly = false;
            _updateMode = false;
            _lastSummary = "";
            _selectedShapeKey = "";
            RebuildBody();
        }

        private void RebuildBody()
        {
            Stack.SuspendLayout();
            try
            {
                List<Control> old = new List<Control>();
                foreach (Control c in Stack.Controls) old.Add(c);
                Stack.Controls.Clear();
                foreach (Control c in old) c.Dispose();

                AddStepBar();

                if (_step == 0)
                {
                    BuildInput();
                }
                else if (_step >= 4)
                {
                    BuildDone();
                }
                else if (_input == WizardInput.Pinyin)
                {
                    switch (_step)
                    {
                        case 1: BuildEncoding(); break;
                        case 2: BuildAux(); break;
                        default: BuildPro(); break;
                    }
                }
                else
                {
                    BuildShape();
                }
            }
            finally
            {
                Stack.ResumeLayout(true);
            }
            FitChildren();
        }

        private void AddStepBar()
        {
            CardPanel bar = NewCard(66, 16);
            string[] names;
            int[] xs;
            int[] arrows;
            int currentStep;
            if (_input == WizardInput.Pinyin)
            {
                names = new string[] { "① 输入方式", "② 编码方式", "③ 辅助码", "④ 辅助码版本" };
                xs = new int[] { 24, 186, 340, 474 };
                arrows = new int[] { 156, 312, 446 };
                currentStep = _step < 4 ? _step : -1;
            }
            else if (_input == WizardInput.Wubi)
            {
                names = new string[] { "① 输入方式", "② 五笔版本", "③ 安装并部署", "④ 完成" };
                xs = new int[] { 24, 186, 354, 474 };
                arrows = new int[] { 156, 318, 458 };
                currentStep = _step >= 4 ? 3 : (_step == 1 ? 1 : 0);
            }
            else
            {
                names = new string[] { "① 输入方式", "② 确认郑码", "③ 安装并部署", "④ 完成" };
                xs = new int[] { 24, 186, 354, 474 };
                arrows = new int[] { 156, 318, 458 };
                currentStep = _step >= 4 ? 3 : (_step == 1 ? 1 : 0);
            }
            for (int i = 0; i < names.Length; i++)
            {
                bool current = i == currentStep;
                Color color = current ? P.Accent : (i < currentStep ? P.Text : P.Muted);
                AddLabel(bar, names[i], 10f, current, color, xs[i], 18);
            }
            for (int i = 0; i < arrows.Length; i++)
                AddLabel(bar, "›", 11f, false, P.Muted, arrows[i], 17);
        }

        private Panel NewNav()
        {
            Panel nav = new Panel { BackColor = P.Bg, Height = 44, Width = 640, Margin = new Padding(0, 0, 0, 16) };
            Stack.Controls.Add(nav);
            return nav;
        }

        // ───────────────────────── 第 1 步：输入方式 ─────────────────────────
        private void BuildInput()
        {
            CardPanel card = NewCard(360);
            AddLabel(card, "第 1 步 · 选择输入方式", 13f, true, P.Text, 24, 20);
            AddWrap(card, "选择要使用的输入方式。拼音使用内置万象基础版；五笔与郑码使用安装目录中的内置压缩包，确认后才解压到数据目录并部署。", 9.5f, false, P.Muted, 24, 58, 580);

            string[] titles = { "拼音", "五笔", "郑码" };
            string[] descs =
            {
                "万象拼音：全拼、双拼与辅助码，都可以在这里按步骤配置。",
                "五笔：选择 86 版或 98 版，确认后从内置压缩包解压并部署。",
                "郑码：使用内置郑码方案包，确认后解压并部署。"
            };
            List<Panel> rows = new List<Panel>();
            List<Button> buttons = new List<Button>();
            for (int i = 0; i < titles.Length; i++)
            {
                Panel row = new Panel { BackColor = P.SurfaceAlt, Location = new Point(24, 112 + i * 76), Size = new Size(560, 64) };
                card.Controls.Add(row);
                AddLabel(row, titles[i], 10.5f, true, P.Text, 14, 8);
                AddLabel(row, descs[i], 8.5f, false, P.Muted, 14, 36);
                Button b = i == 0 ? (Button)new AccentButton(P, "选择") : (Button)new GhostButton(P, "选择");
                AddButton(row, b, 448, 14, 92, 34);
                int index = i;
                b.Click += delegate { OnInputChosen(index); };
                rows.Add(row);
                buttons.Add(b);
            }
            card.Resize += delegate
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    rows[i].Width = Math.Max(300, card.Width - 48);
                    buttons[i].Left = rows[i].Width - buttons[i].Width - 12;
                }
            };
        }

        private void OnInputChosen(int index)
        {
            if (index == 0)
            {
                _input = WizardInput.Pinyin;
                _step = 1;
                _shuangpin = false;
                _showSchemes = false;
                _selectedShapeKey = "";
                RebuildBody();
                return;
            }
            if (index == 1)
            {
                _input = WizardInput.Wubi;
                _step = 1;
                _selectedShapeKey = "";
                RebuildBody();
                return;
            }
            if (index == 2)
            {
                _input = WizardInput.Zhengma;
                _step = 1;
                _selectedShapeKey = "zhengma";
                RebuildBody();
            }
        }

        // ───────────────────────── 第 2 步：编码方式 ─────────────────────────
        private void BuildEncoding()
        {
            CardPanel card = NewCard(252);
            AddLabel(card, "第 2 步 · 选择编码方式", 13f, true, P.Text, 24, 20);
            AddWrap(card, "拼音支持全拼与双拼。全拼可直接部署万象基础版；双拼还需从基础版内置的 13 种键位方案中选一个，再继续选择辅助码。", 9.5f, false, P.Muted, 24, 58, 580);

            Panel full = new Panel { BackColor = P.SurfaceAlt, Location = new Point(24, 102), Size = new Size(272, 96) };
            Panel dual = new Panel { BackColor = P.SurfaceAlt, Location = new Point(312, 102), Size = new Size(272, 96) };
            card.Controls.Add(full);
            card.Controls.Add(dual);

            AddLabel(full, "全拼", 11.5f, true, P.Text, 14, 8);
            AddLabel(full, "标准拼音输入：声母与韵母全部打出来。", 8.5f, false, P.Muted, 14, 34);
            Button fullBtn = !_shuangpin ? (Button)new AccentButton(P, "已选择") : (Button)new GhostButton(P, "选择全拼");
            fullBtn.Size = new Size(104, 32);
            fullBtn.Location = new Point(14, 58);
            full.Controls.Add(fullBtn);
            fullBtn.Click += delegate { _shuangpin = false; _showSchemes = false; RebuildBody(); };

            AddLabel(dual, "双拼", 11.5f, true, P.Text, 14, 8);
            AddLabel(dual, "声母与韵母各用一个字母表示，重码更少。", 8.5f, false, P.Muted, 14, 34);
            Button dualBtn = _shuangpin ? (Button)new AccentButton(P, _showSchemes ? "双拼 · 选择中" : "双拼 · 更换方案") : (Button)new GhostButton(P, "选择双拼");
            dualBtn.Size = new Size(122, 32);
            dualBtn.Location = new Point(14, 58);
            dual.Controls.Add(dualBtn);
            dualBtn.Click += delegate { _shuangpin = true; _showSchemes = true; RebuildBody(); };

            Label status = AddWrap(card, "", 9.5f, false, P.Muted, 24, 210, 580);
            string statusText;
            Color statusColor = P.Muted;
            if (!_shuangpin) statusText = "当前已选编码：全拼。点击下方“开始部署Base版”会先确认，再写入配置并部署万象基础版。";
            else if (_showSchemes) statusText = "请从下面的列表点选一个双拼方案。";
            else if (_scheme.Length > 0) { statusText = "当前已选编码：双拼（" + _scheme + "）。需要更换时，点击上方“双拼”重新点选即可。"; statusColor = P.Text; }
            else statusText = "你选择了双拼，还需要在下面的列表中点选一个双拼方案。";
            status.Text = statusText;
            status.ForeColor = statusColor;
            card.Resize += delegate
            {
                int area = Math.Max(320, card.Width - 48);
                int w = Math.Max(140, (area - 12) / 2);
                full.Width = w;
                dual.Width = w;
                dual.Left = 24 + w + 12;
                status.MaximumSize = new Size(Math.Max(200, area - 32), 0);
            };

            if (_shuangpin && _showSchemes)
            {
                CardPanel sc = NewCard(324);
                AddLabel(sc, "选择双拼方案（万象基础版内置 13 种）", 12f, true, P.Text, 24, 18);
                AddWrap(sc, "点选一个即可采用；采用后列表会收起。之后点“双拼”可以再次打开更换。", 9f, false, P.Muted, 24, 52, 580);
                string[] schemes = WanxiangPatch.Schemes;
                for (int i = 0; i < schemes.Length; i++)
                {
                    int col = i % 3;
                    int rowIndex = i / 3;
                    string name = schemes[i];
                    Button b = _scheme == name ? (Button)new AccentButton(P, name) : (Button)new GhostButton(P, name);
                    AddButton(sc, b, 24 + col * 196, 92 + rowIndex * 44, 184, 34);
                    b.Click += delegate { _scheme = name; _showSchemes = false; RebuildBody(); };
                }
            }

            Panel nav = NewNav();
            Button back = new GhostButton(P, "上一步");
            AddButton(nav, back, 0, 2, 96);
            back.Click += delegate { _step = 0; RebuildBody(); };
            Button next = _shuangpin ? (Button)new AccentButton(P, "下一步：选择辅助码") : (Button)new AccentButton(P, "开始部署Base版");
            AddButton(nav, next, 108, 2, 190);
            next.Click += delegate
            {
                if (!_shuangpin)
                {
                    ApplyBase();
                    return;
                }
                if (_scheme.Length == 0)
                {
                    Form.ShowInfo("请选择双拼方案", "你选择了双拼，还需要从列表中点选一个双拼方案，才能继续。");
                    return;
                }
                _step = 2;
                RebuildBody();
            };
            AddLabel(nav, "随时可以返回修改；现在还没有写入任何文件。", 9f, false, P.Muted, 318, 11);
        }

        // ───────────────────────── 五笔 / 郑码：内置方案包 ─────────────────────────
        private void BuildShape()
        {
            bool zhengma = _input == WizardInput.Zhengma;
            List<BuiltInShapeScheme> variants = BuiltInShapeCatalog.ForGroup(
                zhengma ? BuiltInShapeCatalog.GroupZhengma : BuiltInShapeCatalog.GroupWubi);
            CardPanel card = NewCard(zhengma ? 208 : 284);
            AddLabel(card, zhengma ? "第 2 步 · 确认郑码方案" : "第 2 步 · 选择五笔版本", 13f, true, P.Text, 24, 20);
            AddWrap(card, zhengma
                ? "郑码使用内置方案包 rime-zhengma-master.zip，主方案为 zhengma。确认后从内置压缩包解压到数据目录，并切换为该方案包后重新部署。"
                : "五笔提供 86 版与 98 版两种方案，分别使用内置的 rime-wubi-master.zip 与 rime-wubi98-master.zip。选择版本并确认后解压到数据目录，再切换并部署。",
                9.5f, false, P.Muted, 24, 58, 600);

            List<Panel> rows = new List<Panel>();
            List<Label> details = new List<Label>();
            List<RadioButton> radios = new List<RadioButton>();
            for (int i = 0; i < variants.Count; i++)
            {
                BuiltInShapeScheme v = variants[i];
                Panel row = new Panel { BackColor = P.SurfaceAlt, Location = new Point(24, 116 + i * 78), Size = new Size(560, 66) };
                card.Controls.Add(row);
                RadioButton rb = new RadioButton
                {
                    Text = v.Title,
                    Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold),
                    ForeColor = P.Text,
                    BackColor = P.SurfaceAlt,
                    UseVisualStyleBackColor = false,
                    AutoSize = true,
                    Location = new Point(12, 6)
                };
                row.Controls.Add(rb);
                radios.Add(rb);
                rb.Checked = string.Equals(_selectedShapeKey, v.Key, StringComparison.Ordinal);
                string key = v.Key;
                rb.CheckedChanged += delegate
                {
                    if (!rb.Checked) return;
                    _selectedShapeKey = key;
                    SelectOnly(radios, rb);
                };
                Label detail = new Label
                {
                    Text = "压缩包：" + v.ArchiveFileName + "　·　方案包：" + v.ProfileId + "　·　主方案：" + v.SchemaId,
                    Font = new Font("Microsoft YaHei UI", 8.5f),
                    ForeColor = P.Muted, BackColor = P.SurfaceAlt,
                    AutoSize = false, AutoEllipsis = true,
                    Location = new Point(36, 38), Size = new Size(row.Width - 48, 20)
                };
                row.Controls.Add(detail);
                row.Click += delegate { rb.Checked = true; };
                detail.Click += delegate { rb.Checked = true; };
                rows.Add(row);
                details.Add(detail);
            }
            card.Resize += delegate
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    rows[i].Width = Math.Max(320, card.Width - 48);
                    details[i].Width = Math.Max(220, rows[i].Width - 48);
                }
            };

            Panel nav = NewNav();
            Button back = new GhostButton(P, "上一步");
            AddButton(nav, back, 0, 2, 96);
            back.Click += delegate
            {
                _step = 0;
                if (_input == WizardInput.Wubi) _selectedShapeKey = "";
                RebuildBody();
            };
            Button next = new AccentButton(P, "开始安装并部署");
            AddButton(nav, next, 108, 2, 190);
            next.Click += delegate { OnShapeConfirm(); };
            Button cancel = new GhostButton(P, "取消并清空选择");
            AddButton(nav, cancel, 306, 2, 150);
            cancel.Click += delegate { ResetAll(); };
            AddLabel(nav, "确认后才解压并部署", 9f, false, P.Muted, 468, 11);
        }

        private void OnShapeConfirm()
        {
            BuiltInShapeScheme scheme = BuiltInShapeCatalog.Find(_selectedShapeKey);
            if (scheme == null)
            {
                Form.ShowInfo("请选择五笔版本", "需要先从列表中点选 86 版或 98 版五笔，才能继续安装并部署。");
                return;
            }

            bool redeployOnly = false;
            bool overwrite = false;
            if (BuiltInShapeFlow.PackageExists(scheme))
            {
                BuiltInShapeOverwriteChoice choice = BuiltInShapeOverwriteDialog.Ask(Form, P, scheme);
                if (choice == BuiltInShapeOverwriteChoice.RedeployExisting) redeployOnly = true;
                else if (choice == BuiltInShapeOverwriteChoice.Overwrite) overwrite = true;
                else return;
            }

            BuiltInShapeOutcome outcome;
            using (BuiltInShapeInstallDialog dialog = new BuiltInShapeInstallDialog(P, scheme, overwrite, redeployOnly))
            {
                dialog.ShowDialog(Form);
                outcome = dialog.Outcome;
            }
            if (outcome == null || !outcome.Ok) return;

            string action = redeployOnly ? "使用现有方案包（未改动方案包文件）"
                : (overwrite ? "停止服务并备份原方案包后重新安装" : "从内置压缩包解压安装");
            _lastSummary = "方案包：" + outcome.ProfileId + "（" + scheme.Title + "）\r\n" +
                "输入方案：" + outcome.SchemaId + "\r\n" +
                "已" + action + "，写入 default.custom.yaml 与 user.yaml，设为当前方案并完成重新部署。\r\n" +
                "方案包目录：" + outcome.PackageDir +
                (string.IsNullOrEmpty(outcome.BackupDir) ? "" : "\r\n原方案包备份：" + outcome.BackupDir);
            _step = 4;
            RebuildBody();
        }

        // ───────────────────────── 第 3 步：辅助码 ─────────────────────────
        private void BuildAux()
        {
            CardPanel card = NewCard(380);
            AddLabel(card, "第 3 步 · 选择辅助码", 13f, true, P.Text, 24, 20);
            AddWrap(card, "辅助码可以在拼音之后追加形码来精确选字。“不使用”使用已内置的万象基础版；“直接 / 间接辅助”需要下载万象 Pro 版方案包。", 9.5f, false, P.Muted, 24, 58, 600);

            string[] titles = { "不使用辅助码", "直接辅助码", "间接辅助码" };
            string[] descs =
            {
                "使用万象基础版（wanxiang-base），无需下载；双拼直接部署基础版。",
                "需要万象 Pro 版方案包：编码与辅助码同时输入（约 28–30 MB）。",
                "需要万象 Pro 版方案包：先输入编码，再用辅助码筛选（约 28–30 MB）。"
            };
            int[] auxValues = { WanxiangCatalog.AuxNone, WanxiangCatalog.AuxDirect, WanxiangCatalog.AuxIndirect };
            List<Panel> rows = new List<Panel>();
            List<RadioButton> radios = new List<RadioButton>();
            Button next = null;
            Label summaryValue = null;
            for (int i = 0; i < titles.Length; i++)
            {
                Panel row = new Panel { BackColor = P.SurfaceAlt, Location = new Point(24, 112 + i * 78), Size = new Size(560, 66) };
                card.Controls.Add(row);
                RadioButton rb = new RadioButton
                {
                    Text = titles[i],
                    Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold),
                    ForeColor = P.Text,
                    BackColor = P.SurfaceAlt,
                    UseVisualStyleBackColor = false,
                    AutoSize = true,
                    Location = new Point(10, 6)
                };
                row.Controls.Add(rb);
                int aux = auxValues[i];
                rb.Checked = (_aux == aux);
                rb.CheckedChanged += delegate
                {
                    if (!rb.Checked) return;
                    _aux = aux;
                    SelectOnly(radios, rb);
                    if (next != null) next.Text = AuxNextText(_aux);
                    if (summaryValue != null) summaryValue.Text = AuxSummaryText();
                };
                AddLabel(row, descs[i], 8.5f, false, P.Muted, 36, 38);
                rows.Add(row);
                radios.Add(rb);
            }
            card.Resize += delegate
            {
                for (int i = 0; i < rows.Count; i++) rows[i].Width = Math.Max(320, card.Width - 48);
            };

            CardPanel summary = NewCard(112);
            AddLabel(summary, "当前配置", 9.5f, false, P.Muted, 24, 16);
            summaryValue = AddLabel(summary, AuxSummaryText(), 11f, true, P.Text, 24, 46);

            Panel nav = NewNav();
            Button back = new GhostButton(P, "上一步");
            AddButton(nav, back, 0, 2, 96);
            back.Click += delegate { _step = 1; _showSchemes = false; RebuildBody(); };
            next = new AccentButton(P, AuxNextText(_aux));
            AddButton(nav, next, 108, 2, 190);
            next.Click += delegate
            {
                if (_aux == WanxiangCatalog.AuxNone)
                {
                    ApplyBase();
                    return;
                }
                _step = 3;
                _selectedProFile = "";
                RebuildBody();
            };
            Button cancel = new GhostButton(P, "取消并清空选择");
            AddButton(nav, cancel, 306, 2, 150);
            cancel.Click += delegate { ResetAll(); };
            AddLabel(nav, "选择后才写入配置", 9f, false, P.Muted, 470, 11);
        }

        private string AuxSummaryText()
        {
            return "输入方式：拼音　·　编码：" + EncodingLabel() + "　·　辅助码：" + AuxName(_aux);
        }

        private static string PickBaseSchema(string dir)
        {
            if (YamlStore.SchemaExists(dir, "wanxiang")) return "wanxiang";
            string current = YamlStore.CurrentSchemaId(dir);
            if (current != null) return current;
            List<string> ids = YamlStore.ListSchemaIds(dir);
            return ids.Count > 0 ? ids[0] : null;
        }

        private void ApplyBase()
        {
            _aux = WanxiangCatalog.AuxNone;
            string baseDir = Path.Combine(DataStore.Root, WanxiangCatalog.BaseId);
            if (!Directory.Exists(baseDir))
            {
                Form.ShowError("找不到万象基础版方案包",
                    "数据目录中缺少 wanxiang-base 方案包：\r\n" + baseDir +
                    "\r\n\r\n请先到“方案管理”导入或恢复基础版方案包，再回来使用向导。");
                return;
            }
            string schemaId = PickBaseSchema(baseDir);
            if (schemaId == null)
            {
                Form.ShowError("基础版方案包不完整", "在 " + baseDir + " 中找不到任何 *.schema.yaml 方案定义，无法应用配置。");
                return;
            }
            DialogResult confirm = MessageBox.Show(Form,
                "即将应用以下配置：\r\n\r\n输入方式：拼音（万象基础版 wanxiang-base）\r\n编码：" + EncodingLabel() + "\r\n辅助码：不使用\r\n\r\n" +
                "会写入 " + schemaId + ".custom.yaml 与 default.custom.yaml，把 wanxiang-base 设为当前方案包并重新部署。期间输入法会短暂不可用。\r\n\r\n继续吗？",
                "确认应用配置", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (confirm != DialogResult.OK) return;

            bool wrote = false;
            bool deployed = false;
            string writeError = null;
            string deployError = null;
            RunBusy(Form, delegate
            {
                string err;
                if (!WanxiangPatch.ApplySelection(WanxiangCatalog.BaseId, schemaId, false, _shuangpin, _scheme, WanxiangCatalog.AuxNone, out err))
                {
                    writeError = err;
                    return;
                }
                wrote = true;
                ToolResult res;
                if (DataStore.GetActiveProfile(DataStore.LoadState()) != WanxiangCatalog.BaseId)
                    res = RimeBridge.SwitchProfile(WanxiangCatalog.BaseId);
                else
                    res = RimeBridge.Deploy();
                deployed = res.Ok;
                if (!res.Ok) deployError = res.ToMessage();
            });

            if (deployed)
            {
                _lastSummary = "方案包：wanxiang-base（万象基础版）\r\n" +
                    "输入方案：" + schemaId + "\r\n" +
                    "编码：" + EncodingLabel() + "　·　辅助码：不使用\r\n" +
                    "已写入 " + schemaId + ".custom.yaml 与 default.custom.yaml，设为当前方案并完成重新部署。";
                _step = 4;
                RebuildBody();
            }
            else if (wrote)
            {
                Form.ShowError("配置已写入，但应用失败",
                    "已写入 wanxiang-base 的方案与配置，但在切换当前方案包或重新部署时失败：\r\n\r\n" + (deployError ?? "未知错误") +
                    "\r\n\r\n请到“方案管理”检查当前使用的方案包，稍后重新部署。");
            }
            else
            {
                Form.ShowError("应用配置失败", writeError ?? "未知错误");
            }
        }

        // ───────────────────────── 第 4 步：辅助码版本（万象 Pro） ─────────────────────────
        private string ProNextText()
        {
            if (_updateMode) return "下载并更新所选包";
            if (_redeployOnly) return "开始重新部署";
            return WizardProFlow.InstalledProSchemaId() != null ? "下载并覆盖所选包" : "下载并安装所选包";
        }

        private static WanxiangVariant FindProVariant(string fileName)
        {
            foreach (WanxiangVariant v in WanxiangCatalog.ProVariants())
                if (v.File == fileName) return v;
            return null;
        }

        private void BuildPro()
        {
            List<WanxiangVariant> variants = WanxiangCatalog.ProVariants();
            CardPanel card = NewCard(124 + variants.Count * 72 + 18);
            AddLabel(card, "第 4 步 · 选择辅助码版本", 13f, true, P.Text, 24, 20);
            AddWrap(card, (_updateMode ? "正在更新万象 Pro。请确认辅助码包；" : "") +
                "直接或间接辅助码需要万象 Pro 版方案包。以下为 " + WanxiangCatalog.Tag + " 的 " + variants.Count +
                " 个 Pro 辅助码包，点选一个后点击底部按钮。", 9.5f, false, P.Muted, 24, 58, 600);
            AddLabel(card, "当前选择：编码 " + EncodingLabel() + "　·　辅助码 " + AuxName(_aux), 10f, true, P.Text, 24, 98);

            List<Panel> rows = new List<Panel>();
            List<RadioButton> radios = new List<RadioButton>();
            for (int i = 0; i < variants.Count; i++)
            {
                WanxiangVariant v = variants[i];
                Panel row = new Panel { BackColor = P.SurfaceAlt, Location = new Point(24, 132 + i * 72), Size = new Size(560, 64) };
                card.Controls.Add(row);
                RadioButton rb = new RadioButton
                {
                    Text = v.Title,
                    Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold),
                    ForeColor = P.Text,
                    BackColor = P.SurfaceAlt,
                    UseVisualStyleBackColor = false,
                    AutoSize = true,
                    Location = new Point(12, 6)
                };
                row.Controls.Add(rb);
                radios.Add(rb);
                rb.Checked = (_selectedProFile == v.File);
                string fileName = v.File;
                rb.CheckedChanged += delegate
                {
                    if (!rb.Checked) return;
                    _selectedProFile = fileName;
                    SelectOnly(radios, rb);
                };
                AddLabel(row, v.Note + "　·　" + v.File, 8.5f, false, P.Muted, 36, 30);
                AddLabel(row, "来源大小：" + WanxiangCatalog.SourceSizes(v), 8.5f, false, P.Muted, 36, 45);
                rows.Add(row);
            }
            card.Resize += delegate
            {
                for (int i = 0; i < rows.Count; i++) rows[i].Width = Math.Max(320, card.Width - 48);
            };

            CardPanel tips = NewCard(150);
            AddLabel(tips, "安装说明", 10f, true, P.Text, 24, 16);
            AddWrap(tips, "wanxiang-pro 下尚无 Pro 方案时：下载并解压后直接写入 wanxiang-pro，不停止输入法服务，随后切换为当前方案并部署。\r\n" +
                "wanxiang-pro 下已有 Pro 方案时：点击按钮会先询问——“继续下载并覆盖”将停止服务、备份整个 wanxiang-pro、清空 build 目录后再写入；“取消下载只重新部署”不下载、不改动方案包文件，只按当前选择写配置并部署。\r\n" +
                "方案包内的 custom/ 与 *.custom.yaml 不参与解压，已有自定义配置与用户词库不会被覆盖。", 9f, false, P.Muted, 24, 44, 600);

            Panel nav = NewNav();
            Button back = new GhostButton(P, "上一步");
            AddButton(nav, back, 0, 2, 96);
            back.Click += delegate { _step = 2; RebuildBody(); };
            Button next = new AccentButton(P, ProNextText());
            AddButton(nav, next, 108, 2, 210);
            next.Click += delegate { OnProNext(); };
            Button cancel = new GhostButton(P, "取消并清空选择");
            AddButton(nav, cancel, 330, 2, 150);
            cancel.Click += delegate { ResetAll(); };
            AddLabel(nav, "点按钮后才会改动文件", 9f, false, P.Muted, 490, 11);
        }

        private void OnProNext()
        {
            if (_redeployOnly)
            {
                RunProFlow(null, false);
                return;
            }
            WanxiangVariant v = FindProVariant(_selectedProFile);
            if (v == null)
            {
                Form.ShowInfo("请选择辅助码包", "请先在列表中点选要下载的 Pro 辅助码包，再点击底部按钮。");
                return;
            }
            if (WizardProFlow.InstalledProSchemaId() != null)
            {
                if (_updateMode)
                {
                    DialogResult confirm = MessageBox.Show(Form,
                        "将从 " + WanxiangCatalog.SourceSizes(v) + " 的实际来源核对下载 v" + WanxiangCatalog.Tag.TrimStart('v') + " 的「" + v.Title + "」，替换 wanxiang-pro 的内置方案文件。\r\n\r\n" +
                        "写入前会停止竹韵 WeaselServer 与 BambooVoice、完整备份并校验整个 wanxiang-pro、清空 build；随后写入新版、恢复服务并重新部署。用户词库与已有自定义配置会保留。\r\n\r\n是否继续？",
                        "更新万象 Pro", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (confirm == DialogResult.Yes) RunProFlow(v, true);
                    return;
                }
                ProOverwriteChoice choice = ProOverwriteDialog.Ask(Form, P);
                if (choice == ProOverwriteChoice.Continue)
                {
                    RunProFlow(v, true);
                }
                else if (choice == ProOverwriteChoice.RedeployOnly)
                {
                    _redeployOnly = true;
                    RebuildBody();
                }
                return;
            }
            RunProFlow(v, false);
        }

        private void RunProFlow(WanxiangVariant variant, bool overwrite)
        {
            WizardProOutcome outcome;
            using (ProInstallDialog dialog = new ProInstallDialog(P, variant, _shuangpin, _scheme, _aux, overwrite))
            {
                dialog.ShowDialog(Form);
                outcome = dialog.Outcome;
            }
            if (outcome == null || !outcome.Ok) return;

            if (variant == null)
            {
                _lastSummary = "方案包：wanxiang-pro（万象 Pro，保留现有方案包文件）\r\n" +
                    "输入方案：" + outcome.SchemaId + "\r\n" +
                    "编码：" + EncodingLabel() + "　·　辅助码：" + AuxName(_aux) + "\r\n" +
                    "未下载、未改动方案包文件；已重写 " + outcome.SchemaId + ".custom.yaml 与 default.custom.yaml，设为当前方案并完成重新部署。";
            }
            else
            {
                _lastSummary = "方案包：wanxiang-pro（万象 Pro · " + variant.Title + "）\r\n" +
                    "输入方案：" + outcome.SchemaId + "\r\n" +
                    "编码：" + EncodingLabel() + "　·　辅助码：" + AuxName(_aux) + "\r\n" +
                    (overwrite ? "已下载并覆盖 wanxiang-pro（覆盖前已备份原方案包并清空 build），" : "已下载并写入 wanxiang-pro，") +
                    "写入 " + outcome.SchemaId + ".custom.yaml 与 default.custom.yaml，设为当前方案并完成重新部署。" +
                    (string.IsNullOrEmpty(outcome.BackupDir) ? "" : "\r\n原方案包备份：" + outcome.BackupDir);
            }
            _step = 4;
            RebuildBody();
        }

        // WinForms 按父容器分组 RadioButton；向导每一行分别放在独立 Panel 里，
        // 因此需要显式维持组内互斥，避免上一项仍保持 Checked。
        private static void SelectOnly(List<RadioButton> group, RadioButton selected)
        {
            for (int i = 0; i < group.Count; i++)
                if (!ReferenceEquals(group[i], selected) && group[i].Checked) group[i].Checked = false;
        }

        // ───────────────────────── 完成页 ─────────────────────────
        private void BuildDone()
        {
            CardPanel card = NewCard(300);
            AddLabel(card, "配置已应用", 15f, true, P.Accent, 24, 22);
            Label body = AddWrap(card, _lastSummary, 10f, false, P.Text, 24, 68, 600);
            card.Resize += delegate { body.MaximumSize = new Size(Math.Max(220, card.Width - 48), 0); };

            Button back = new AccentButton(P, "返回方案管理");
            AddButton(card, back, 24, 240, 144);
            back.Click += delegate { Form.Navigate(1); };
            Button again = new GhostButton(P, "重新配置");
            AddButton(card, again, 180, 240, 108);
            again.Click += delegate { ResetAll(); };
            Button open = new GhostButton(P, "打开数据目录");
            AddButton(card, open, 300, 240, 132);
            open.Click += delegate { RimeBridge.OpenFolder(DataStore.Root); };
        }
    }
}
