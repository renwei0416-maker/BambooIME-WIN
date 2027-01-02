using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// 输入配置向导：拼音流程为输入方式 → 编码方式 → 辅助码 → 辅助码版本 → 完成；
    /// 万象 Base / Pro 都从安装包内置的本仓库方案快照在本地部署，不再联网下载。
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
        private string _selectedAux = "";
        private string _lastSummary = "";
        private string _selectedShapeKey = "";

        public WizardPage(MainForm form) : base(form)
        {
            _aux = WanxiangCatalog.AuxNone;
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
            return aux == WanxiangCatalog.AuxNone ? "开始部署 Base 版" : "选择辅助码版本";
        }

        private void ResetAll()
        {
            _input = WizardInput.Pinyin;
            _step = 0;
            _shuangpin = false;
            _showSchemes = false;
            _scheme = "";
            _aux = WanxiangCatalog.AuxNone;
            _selectedAux = "";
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
            AddWrap(card, "选择要使用的输入方式。万象拼音由安装包内置的竹韵万象方案快照在本地部署（Base，或按辅助码生成的 Pro）；五笔与郑码使用安装目录中的内置压缩包，确认后才解压并部署。", 9.5f, false, P.Muted, 24, 58, 580);

            string[] titles = { "拼音", "五笔", "郑码" };
            string[] descs =
            {
                "万象拼音：全拼、双拼与辅助码都可配置，Base 与 Pro 都在本地部署。",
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
            AddWrap(card, "拼音支持全拼与 13 种双拼键位。选好编码后继续选择辅助码：不使用辅助码部署 Base；直接或间接辅助码会生成本地 Pro。", 9.5f, false, P.Muted, 24, 58, 580);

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
            if (!_shuangpin) statusText = "当前已选编码：全拼。点击下一步选择是否使用辅助码；不使用将部署 Base，使用则生成 Pro。";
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
            Button next = new AccentButton(P, "下一步：选择辅助码");
            AddButton(nav, next, 108, 2, 190);
            next.Click += delegate
            {
                if (_shuangpin && _scheme.Length == 0)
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
                (string.IsNullOrEmpty(outcome.BackupDir) ? "" : "\r\n临时备份未能自动清理，仍保留在：" + outcome.BackupDir);
            // 部署会把数据根里的当前方案与配置改成新值。主窗体保存的 State 是进入
            // 设置中心时读取的快照；若只更新向导文字，之后打开概览仍显示旧方案。
            // 在完成页保留部署结果的同时重读快照，其他页面重建时就会立即看到新当前方案。
            Form.State = DataStore.LoadState();
            _step = 4;
            RebuildBody();
        }

        // ───────────────────────── 第 3 步：辅助码 ─────────────────────────
        private void BuildAux()
        {
            CardPanel card = NewCard(380);
            AddLabel(card, "第 3 步 · 选择辅助码", 13f, true, P.Text, 24, 20);
            AddWrap(card, "辅助码可以在拼音之后追加形码来精确选字。“不使用”部署内置的万象 Base；“直接 / 间接辅助”会把所选辅助码写入内置词库，在本地生成万象 Pro 后部署，不会下载方案包。", 9.5f, false, P.Muted, 24, 58, 600);

            string[] titles = { "不使用辅助码", "直接辅助码", "间接辅助码" };
            string[] descs =
            {
                "部署 wanxiang-base：使用基础版词库，全拼与双拼都可用。",
                "生成 wanxiang-pro：编码与辅助码同时输入，词库按所选辅助码写入。",
                "生成 wanxiang-pro：先输入编码，再用辅助码筛选，词库按所选辅助码写入。"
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
                _selectedAux = "";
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

        private void ApplyBase()
        {
            _aux = WanxiangCatalog.AuxNone;
            string baseDir = Path.Combine(DataStore.Root, WanxiangCatalog.BaseId);
            bool exists = Directory.Exists(baseDir) && Directory.GetFileSystemEntries(baseDir).Length > 0;
            DialogResult confirm = MessageBox.Show(Form,
                "即将从安装包内置的竹韵万象方案快照在本地部署：\r\n\r\n" +
                "方案包：wanxiang-base（万象 Base）\r\n" +
                "编码：" + EncodingLabel() + "\r\n辅助码：不使用\r\n\r\n" +
                (exists
                    ? "将重新部署，会覆盖方案，如有需要请先自行备份，非方案文件不会覆盖。\r\n\r\n" +
                      "覆盖前会自动完整备份并校验原方案（含你添加的 custom/ 文件与用户词库），清空 build 缓存后用内置文件覆盖方案文件；部署成功后自动删除这份临时备份，部署失败时会用它自动恢复。\r\n\r\n"
                    : "会在数据目录中新建 wanxiang-base。\r\n\r\n") +
                "随后写入配置，把 wanxiang-base 设为当前方案并重新部署。全程不联网，期间输入法会短暂不可用。\r\n\r\n继续吗？",
                "确认部署万象 Base", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (confirm != DialogResult.OK) return;
            RunLocalInstall(WanxiangCatalog.BaseId, WanxiangCatalog.AuxNone, "", "Base", "不使用", exists);
        }

        private void RunLocalInstall(string targetId, int aux, string auxCode, string kind, string auxLabel, bool existing)
        {
            WanxiangInstallOutcome result = null;
            string unexpected = null;
            RunBusy(Form, delegate
            {
                try
                {
                    WanxiangLocalFlow flow = new WanxiangLocalFlow();
                    result = flow.Install(targetId, aux, _shuangpin, _scheme, auxCode);
                }
                catch (Exception ex) { unexpected = ex.Message; }
            });
            if (result == null || !result.Ok)
            {
                string detail = unexpected ?? (result == null ? "本地部署没有返回结果。" : result.Error);
                string recovery = "";
                if (result != null)
                {
                    if (result.Restored && !string.IsNullOrEmpty(result.BackupDir))
                        recovery = "\r\n\r\n已自动恢复部署前的方案目录；备份仍保留在：\r\n" + result.BackupDir;
                    else if (result.Restored)
                        recovery = "\r\n\r\n已自动清理本次新建的未完成方案目录。";
                    else if (!string.IsNullOrEmpty(result.BackupDir))
                        recovery = "\r\n\r\n自动恢复未完成；原方案备份仍在：\r\n" + result.BackupDir;
                }
                Form.ShowError("部署万象方案失败",
                    (result != null && !string.IsNullOrEmpty(result.Stage) ? "阶段：" + result.Stage + "\r\n\r\n" : "") +
                    detail + recovery + "\r\n\r\n没有完成部署。请查看提示后重试，或先到“方案管理”确认当前方案。");
                return;
            }
            string auxText = aux == WanxiangCatalog.AuxNone ? "不使用" : (AuxName(aux) + " · " + auxLabel);
            _lastSummary = "方案包：" + targetId + "（万象 " + kind + "）\r\n" +
                "方案版本：" + result.Version + "（内置词库快照 " + result.SnapshotId.Substring(0, 12) + "…）\r\n" +
                "输入方案：" + result.SchemaId + "\r\n" +
                "编码：" + EncodingLabel() + "　·　辅助码：" + auxText + "\r\n" +
                "已从安装包内置快照在本地" + (kind == "Pro" ? "生成" : "渲染") + "并写入 " + result.TargetDir +
                "（共 " + result.FilesWritten + " 个文件），写入 " + result.SchemaId + ".custom.yaml 与 default.custom.yaml，设为当前方案并完成重新部署。\r\n" +
                (string.IsNullOrEmpty(result.BackupDir) ? "全程未联网。" : "临时备份未能自动清理，仍保留在：" + result.BackupDir);
            Form.State = DataStore.LoadState();
            _step = 4;
            RebuildBody();
        }

        // ───────────────────────── 第 4 步：辅助码版本（万象 Pro） ─────────────────────────
        private void BuildPro()
        {
            List<WanxiangAuxOption> variants;
            string version;
            string seedError = null;
            string customError = null;
            int builtInCount = 0;
            try
            {
                using (WanxiangSeed seed = WanxiangSeed.Open())
                {
                    List<WanxiangAuxOption> builtIn = seed.Index.Auxiliary;
                    builtInCount = builtIn.Count;
                    variants = new List<WanxiangAuxOption>(builtIn);
                    version = seed.Index.Version;
                    try
                    {
                        variants.AddRange(WanxiangAuxLibrary.LoadCustom(seed));
                    }
                    catch (Exception ex)
                    {
                        // 一份损坏的导入文件不应连内置辅助码也挡住。仍显示内置版本，
                        // 并在下方明确提示用户重新导入或清理自定义目录。
                        customError = ex.Message;
                    }
                }
            }
            catch (Exception ex)
            {
                variants = new List<WanxiangAuxOption>();
                version = "";
                seedError = ex.Message;
            }
            if (seedError != null)
            {
                CardPanel error = NewCard(180);
                AddLabel(error, "无法读取内置万象方案", 13f, true, P.Text, 24, 20);
                AddWrap(error, seedError + "\r\n\r\n请重新安装完整的竹韵输入法后再试。", 9.5f, false, P.Muted, 24, 58, 600);
                Panel errorNav = NewNav();
                Button errorBack = new GhostButton(P, "上一步");
                AddButton(errorNav, errorBack, 0, 2, 96);
                errorBack.Click += delegate { _step = 2; RebuildBody(); };
                return;
            }

            const int rowsTop = 212;
            CardPanel card = NewCard(rowsTop + variants.Count * 72 + 10);
            AddLabel(card, "第 4 步 · 选择辅助码版本", 13f, true, P.Text, 24, 20);
            AddWrap(card, "直接或间接辅助码使用万象 Pro。安装包内置了本仓库方案版本 " + version + " 与 " +
                builtInCount + " 套内置辅助码；也可以在这里导入自定义辅助码，随后点选生成的 Pro 版本并在本地部署。全程不联网下载。", 9.5f, false, P.Muted, 24, 58, 600);
            AddLabel(card, "当前选择：编码 " + EncodingLabel() + "　·　辅助码 " + AuxName(_aux), 10f, true, P.Text, 24, 98);

            Button import = new AccentButton(P, "导入自定义辅助码…");
            AddButton(card, import, 24, 130, 196, 34);
            import.Click += delegate { ImportCustomAux(); };
            Button openCustom = new GhostButton(P, "打开自定义辅助码目录");
            AddButton(card, openCustom, 232, 130, 208, 34);
            openCustom.Click += delegate { RimeBridge.OpenFolder(WanxiangAuxLibrary.StorageDirectory); };
            if (customError != null)
                AddWrap(card, "自定义辅助码目录中有文件无法读取，请重新导入或自行清理后再试；内置版本仍可使用。", 8.5f, false, P.Danger, 24, 176, 600);
            else
                AddLabel(card, "支持万象辅助码格式的 YAML（.yaml/.yml）；导入成功后会立即出现在下面的列表中。", 8.5f, false, P.Muted, 24, 176);

            List<Panel> rows = new List<Panel>();
            List<RadioButton> radios = new List<RadioButton>();
            for (int i = 0; i < variants.Count; i++)
            {
                WanxiangAuxOption v = variants[i];
                Panel row = new Panel { BackColor = P.SurfaceAlt, Location = new Point(24, rowsTop + i * 72), Size = new Size(560, 64) };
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
                rb.Checked = (_selectedAux == v.Code);
                string code = v.Code;
                rb.CheckedChanged += delegate
                {
                    if (!rb.Checked) return;
                    _selectedAux = code;
                    SelectOnly(radios, rb);
                };
                AddLabel(row, (v.IsCustom ? "自定义　·　" : "") + "辅助码 " + v.Code + "　·　规范列：" + v.SourceColumn, 8.5f, false, P.Muted, 36, 36);
                rows.Add(row);
            }
            card.Resize += delegate
            {
                for (int i = 0; i < rows.Count; i++) rows[i].Width = Math.Max(320, card.Width - 48);
            };

            CardPanel tips = NewCard(174);
            AddLabel(tips, "本地生成说明", 10f, true, P.Text, 24, 16);
            AddWrap(tips, "点击按钮后会按所选编码与辅助码，从内置快照生成 7 份内置词库与 BambooUpdate 的 Pro 辅助码词库（.pro）和对应的拆分表，再写入 wanxiang-pro，随后切换并部署。\r\n" +
                "wanxiang-pro 已存在时，会先停止输入法服务、完整备份、清空 build，再用生成结果覆盖方案文件；部署成功后自动删除临时备份，失败时自动恢复；你添加的 custom/ 文件、*.custom.yaml 与用户词库会保留。\r\n" +
                "自定义辅助码使用导入 YAML 中的字→读法注入词库；没有部件拆分源，因此拆分表只填读法，不伪造部件。导入副本单独保存在数据根 .bamboo/aux-codes，不会随 Pro 重建或升级被覆盖。\r\n" +
                "辅助码版本已写入词库，之后要换版本需要重新运行本向导生成；编码与直接/间接方式由配置控制。", 9f, false, P.Muted, 24, 40, 600);

            Panel nav = NewNav();
            Button back = new GhostButton(P, "上一步");
            AddButton(nav, back, 0, 2, 96);
            back.Click += delegate { _step = 2; RebuildBody(); };
            Button next = new AccentButton(P, "生成并部署 Pro");
            AddButton(nav, next, 108, 2, 210);
            next.Click += delegate { OnProNext(); };
            Button cancel = new GhostButton(P, "取消并清空选择");
            AddButton(nav, cancel, 330, 2, 150);
            cancel.Click += delegate { ResetAll(); };
            AddLabel(nav, "点按钮并确认后才会改动文件", 9f, false, P.Muted, 490, 11);
        }

        private void OnProNext()
        {
            if (_aux != WanxiangCatalog.AuxDirect && _aux != WanxiangCatalog.AuxIndirect)
            {
                Form.ShowInfo("请选择辅助码类型", "Pro 需要直接或间接辅助码。请返回上一步选择辅助码类型。");
                return;
            }
            WanxiangAuxOption chosen = null;
            string error = null;
            if (string.IsNullOrEmpty(_selectedAux))
            {
                Form.ShowInfo("请选择辅助码版本", "请先在列表中点选要生成的 Pro 辅助码版本，再点击底部按钮。");
                return;
            }
            try
            {
                using (WanxiangSeed seed = WanxiangSeed.Open())
                    chosen = WanxiangAuxLibrary.Find(seed, _selectedAux);
            }
            catch (Exception ex) { error = ex.Message; }
            if (chosen == null)
            {
                Form.ShowError("无法读取所选的辅助码", error);
                return;
            }

            string proDir = Path.Combine(DataStore.Root, WanxiangCatalog.ProId);
            bool exists = Directory.Exists(proDir) && Directory.GetFileSystemEntries(proDir).Length > 0;
            DialogResult confirm = MessageBox.Show(Form,
                "即将从安装包内置快照在本地生成万象 Pro：\r\n\r\n" +
                "方案包：wanxiang-pro（万象 Pro）\r\n" +
                "编码：" + EncodingLabel() + "\r\n" +
                "辅助码：" + AuxName(_aux) + " · " + chosen.Name + "\r\n\r\n" +
                (exists
                    ? "将重新部署，会覆盖方案，如有需要请先自行备份，非方案文件不会覆盖。\r\n\r\n" +
                      "生成前会停止输入法服务，完整备份并校验原方案（含你添加的 custom/ 文件、*.custom.yaml 与用户词库），清空 build 后用生成结果覆盖方案文件；部署成功后自动删除这份临时备份，部署失败时会用它自动恢复。\r\n\r\n"
                    : "会在数据目录中新建 wanxiang-pro。\r\n\r\n") +
                "随后写入配置，把 wanxiang-pro 设为当前方案并重新部署。全程不联网，期间输入法会短暂不可用。\r\n\r\n继续吗？",
                "确认生成并部署万象 Pro", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (confirm != DialogResult.OK) return;
            RunLocalInstall(WanxiangCatalog.ProId, _aux, chosen.Code, "Pro", chosen.Name, exists);
        }

        private void ImportCustomAux()
        {
            string selectedPath;
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = "导入自定义辅助码";
                dialog.Filter = "万象辅助码 YAML (*.yaml;*.yml)|*.yaml;*.yml|所有文件 (*.*)|*.*";
                dialog.CheckFileExists = true;
                dialog.Multiselect = false;
                if (dialog.ShowDialog(Form) != DialogResult.OK) return;
                selectedPath = dialog.FileName;
            }

            WanxiangAuxOption imported = null;
            bool replaced = false;
            string error = null;
            try
            {
                using (WanxiangSeed seed = WanxiangSeed.Open())
                    imported = WanxiangAuxLibrary.Import(selectedPath, seed, out replaced);
            }
            catch (Exception ex) { error = ex.Message; }
            if (imported == null)
            {
                Form.ShowError("导入自定义辅助码失败", error ?? "没有返回导入结果。");
                return;
            }
            _selectedAux = imported.Code;
            RebuildBody();
            Form.ShowInfo("自定义辅助码已导入",
                (replaced ? "已更新" : "已新增") + "辅助码 " + imported.Code + "（" + imported.Name + "）。\r\n\r\n" +
                "它已立即出现在辅助码版本列表中并被选中。点击“生成并部署 Pro”并确认后，才会用它生成和部署方案。");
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
