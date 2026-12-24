using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>输入配置向导：输入方式（拼音）→ 编码方式（全拼/双拼）→ 辅助码（不使用/直接/间接）。</summary>
    public class WizardPage : BambooPage
    {
        private int _step;          // 0 输入方式, 1 编码方式, 2 辅助码, 3 完成
        private bool _shuangpin;
        private bool _showSchemes;
        private string _scheme = "";
        private int _aux;
        private string _lastSummary = "";

        public WizardPage(MainForm form) : base(form)
        {
            RebuildBody();
        }

        private string EncodingLabel()
        {
            if (!_shuangpin) return "全拼";
            return "双拼（" + (_scheme.Length > 0 ? _scheme : "未选择") + "）";
        }

        private void ResetAll()
        {
            _step = 0;
            _shuangpin = false;
            _showSchemes = false;
            _scheme = "";
            _aux = WanxiangCatalog.AuxNone;
            _lastSummary = "";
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

                HeroPanel hero = new HeroPanel(P, "输入配置向导", "三步完成万象拼音的编码与辅助码配置；只有在你确认应用之后才会写入文件。");
                hero.Width = 700;
                Stack.Controls.Add(hero);

                AddStepBar();

                switch (_step)
                {
                    case 0: BuildInput(); break;
                    case 1: BuildEncoding(); break;
                    case 2: BuildAux(); break;
                    default: BuildDone(); break;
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
            string[] names = { "① 输入方式", "② 编码方式", "③ 辅助码" };
            int[] xs = { 24, 190, 356 };
            for (int i = 0; i < names.Length; i++)
            {
                bool current = _step == i;
                Color color = current ? P.Accent : (i < _step ? P.Text : P.Muted);
                AddLabel(bar, names[i], 10f, current, color, xs[i], 18);
            }
            AddLabel(bar, "›", 11f, false, P.Muted, 162, 17);
            AddLabel(bar, "›", 11f, false, P.Muted, 328, 17);
        }

        private void AddStepBarHint(CardPanel bar, string text) { }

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
            AddWrap(card, "先选择要使用的输入方式。当前版本的向导支持万象拼音（内置基础版）；五笔与郑码的配置向导正在制作中。", 9.5f, false, P.Muted, 24, 58, 580);

            string[] titles = { "拼音", "五笔", "郑码" };
            string[] descs =
            {
                "万象拼音：全拼、双拼与辅助码，都可以在这里按步骤配置。",
                "敬请期待 —— 该输入方案正在制作中。",
                "敬请期待 —— 该输入方案正在制作中。"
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
                _step = 1;
                _shuangpin = false;
                _showSchemes = false;
                RebuildBody();
                return;
            }
            Form.ShowInfo("敬请期待", "该输入方案正在制作中");
        }

        // ───────────────────────── 第 2 步：编码方式 ─────────────────────────
        private void BuildEncoding()
        {
            CardPanel card = NewCard(252);
            AddLabel(card, "第 2 步 · 选择编码方式", 13f, true, P.Text, 24, 20);
            AddWrap(card, "拼音支持全拼与双拼。选择双拼时，还需要从万象基础版内置的 13 种双拼键位方案中选一个。", 9.5f, false, P.Muted, 24, 58, 580);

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
            if (!_shuangpin) statusText = "当前已选编码：全拼";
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

        // ───────────────────────── 第 3 步：辅助码 ─────────────────────────
        private void BuildAux()
        {
            CardPanel card = NewCard(380);
            AddLabel(card, "第 3 步 · 选择辅助码", 13f, true, P.Text, 24, 20);
            AddWrap(card, "辅助码可以在拼音之后追加形码来精确选字。“不使用”使用已内置的万象基础版；“直接 / 间接辅助”必须下载万象 Pro 版方案包。", 9.5f, false, P.Muted, 24, 58, 600);

            string[] titles = { "不使用辅助码", "直接辅助码", "间接辅助码" };
            string[] descs =
            {
                "使用万象基础版（wanxiang-base），无需下载。",
                "必须下载万象 Pro 版方案包：编码与辅助码同时输入（约 28–30 MB）。",
                "必须下载万象 Pro 版方案包：先输入编码，再用辅助码筛选（约 28–30 MB）。"
            };
            int[] auxValues = { WanxiangCatalog.AuxNone, WanxiangCatalog.AuxDirect, WanxiangCatalog.AuxIndirect };
            List<Panel> rows = new List<Panel>();
            List<Button> buttons = new List<Button>();
            for (int i = 0; i < titles.Length; i++)
            {
                Panel row = new Panel { BackColor = P.SurfaceAlt, Location = new Point(24, 112 + i * 78), Size = new Size(560, 66) };
                card.Controls.Add(row);
                AddLabel(row, titles[i], 10.5f, true, P.Text, 14, 8);
                AddLabel(row, descs[i], 8.5f, false, P.Muted, 14, 36);
                Button b = i == 0 ? (Button)new AccentButton(P, "使用基础版") : (Button)new GhostButton(P, "选择并下载");
                AddButton(row, b, 430, 15, 118, 34);
                int aux = auxValues[i];
                b.Click += delegate { OnAuxChosen(aux); };
                rows.Add(row);
                buttons.Add(b);
            }
            card.Resize += delegate
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    rows[i].Width = Math.Max(320, card.Width - 48);
                    buttons[i].Left = rows[i].Width - buttons[i].Width - 12;
                }
            };

            CardPanel summary = NewCard(112);
            AddLabel(summary, "当前配置", 9.5f, false, P.Muted, 24, 16);
            AddLabel(summary, "输入方式：拼音　·　编码：" + EncodingLabel() + "　·　辅助码：尚未选择", 11f, true, P.Text, 24, 46);

            Panel nav = NewNav();
            Button back = new GhostButton(P, "上一步");
            AddButton(nav, back, 0, 2, 96);
            back.Click += delegate { _step = 1; _showSchemes = false; RebuildBody(); };
            Button cancel = new GhostButton(P, "取消并清空选择");
            AddButton(nav, cancel, 112, 2, 156);
            cancel.Click += delegate { ResetAll(); };
            AddLabel(nav, "点选一种辅助码后才会写入配置；在此之前不会改动任何文件。", 9f, false, P.Muted, 288, 11);
        }

        private void OnAuxChosen(int aux)
        {
            _aux = aux;
            if (aux == WanxiangCatalog.AuxNone) ApplyBase();
            else PromptProVariant(aux);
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
                _step = 3;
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

        private void PromptProVariant(int aux)
        {
            string auxName = aux == WanxiangCatalog.AuxIndirect ? "间接辅助码" : "直接辅助码";
            DialogResult go = MessageBox.Show(Form,
                auxName + "必须下载万象 Pro 版方案包，当前内置的万象基础版不包含辅助码词库。\r\n\r\n" +
                "点击“是”查看全部 9 个 Pro 变体并选择下载（约 28–30 MB）；点击“否”返回，不会写入任何配置。",
                "必须下载万象 Pro 版方案", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (go != DialogResult.Yes) return;

            using (ProVariantDialog dialog = new ProVariantDialog(P, _shuangpin, _scheme, aux))
            {
                dialog.ShowDialog(Form);
                if (dialog.AppliedVariant != null)
                {
                    _lastSummary = "方案包：wanxiang-pro（万象 Pro · " + dialog.AppliedVariant.Title + "）\r\n" +
                        "输入方案：" + dialog.AppliedSchemaId + "\r\n" +
                        "编码：" + EncodingLabel() + "　·　辅助码：" + auxName + "\r\n" +
                        "已写入 " + dialog.AppliedSchemaId + ".custom.yaml 与 default.custom.yaml，设为当前方案并完成重新部署。";
                    _step = 3;
                    RebuildBody();
                }
            }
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

    /// <summary>万象 Pro 变体选择与下载对话框：列出全部 9 个变体，下载 → 解压 → 安装到 wanxiang-pro → 写配置并部署。</summary>
    public class ProVariantDialog : Form
    {
        private readonly Palette P;
        private readonly bool _shuangpin;
        private readonly string _scheme;
        private readonly int _aux;
        private readonly List<Button> _buttons = new List<Button>();
        private Button _cancel;
        private Label _status;
        private readonly Stopwatch _watch = new Stopwatch();
        private long _lastPaintMs = -1000;
        private bool _running;

        public WanxiangVariant AppliedVariant;
        public string AppliedSchemaId;

        public ProVariantDialog(Palette p, bool shuangpin, string scheme, int aux)
        {
            P = p;
            _shuangpin = shuangpin;
            _scheme = scheme;
            _aux = aux;

            Text = "选择万象 Pro 变体";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = P.Surface;
            ForeColor = P.Text;
            Font = new Font("Microsoft YaHei UI", 9f);
            ClientSize = new Size(760, 616);

            Label title = new Label
            {
                Text = "选择要下载的万象 Pro 变体（" + WanxiangCatalog.Tag + "）",
                Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold), ForeColor = P.Text, BackColor = P.Surface,
                AutoSize = true, Location = new Point(24, 18)
            };
            Controls.Add(title);

            Label intro = new Label
            {
                Text = "全部 9 个变体都带有辅助码。下载源会在 GitHub 与 CNB 之间自动测速，失败时换源重试。\r\n" +
                       "下载并解压到数据目录的 wanxiang-pro 后，会写入“" + AuxName(aux) + "”配置并切换部署。取消或下载失败不会写入或切换配置。",
                Font = new Font("Microsoft YaHei UI", 9f), ForeColor = P.Muted, BackColor = P.Surface,
                AutoSize = true, MaximumSize = new Size(708, 0), Location = new Point(24, 56)
            };
            Controls.Add(intro);

            FlowLayoutPanel list = new FlowLayoutPanel
            {
                Location = new Point(16, 142), Size = new Size(728, 412),
                FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
                BackColor = P.Surface, Padding = new Padding(8, 8, 8, 8)
            };
            Controls.Add(list);

            foreach (WanxiangVariant variant in WanxiangCatalog.ProVariants())
            {
                WanxiangVariant v = variant;
                Panel row = new Panel { Height = 60, Width = 680, BackColor = P.SurfaceAlt, Margin = new Padding(0, 0, 0, 8) };
                Label name = new Label
                {
                    Text = v.Title, Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold), ForeColor = P.Text,
                    BackColor = P.SurfaceAlt, AutoSize = true, Location = new Point(12, 7)
                };
                Label note = new Label
                {
                    Text = v.Note + "　·　" + DataStore.FormatBytes(v.Bytes) + "　·　" + v.File, Font = new Font("Microsoft YaHei UI", 8.5f),
                    ForeColor = P.Muted, BackColor = P.SurfaceAlt, AutoSize = true, Location = new Point(12, 33)
                };
                Button btn = new AccentButton(P, "下载并应用");
                btn.Size = new Size(108, 32);
                btn.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
                btn.Location = new Point(row.Width - btn.Width - 12, 14);
                btn.Enabled = false;
                btn.Click += delegate { RunInstall(v); };
                row.Controls.Add(name);
                row.Controls.Add(note);
                row.Controls.Add(btn);
                row.Resize += delegate { btn.Left = row.Width - btn.Width - 12; };
                _buttons.Add(btn);
                list.Controls.Add(row);
            }
            _buttons.ForEach(delegate(Button b) { b.Enabled = true; });
            list.Resize += delegate
            {
                int rowWidth = Math.Max(300, list.ClientSize.Width - list.Padding.Horizontal - 4);
                foreach (Control c in list.Controls) c.Width = rowWidth;
            };

            _status = new Label
            {
                Text = "请选择一个 Pro 变体开始下载。", Font = new Font("Microsoft YaHei UI", 9f), ForeColor = P.Muted,
                BackColor = P.Surface, AutoSize = false, AutoEllipsis = true, Location = new Point(24, 572), Size = new Size(596, 24)
            };
            Controls.Add(_status);
            _cancel = new GhostButton(P, "取消");
            _cancel.Size = new Size(100, 34);
            _cancel.Location = new Point(636, 568);
            _cancel.Click += delegate
            {
                if (_running) return;
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.Add(_cancel);
            CancelButton = _cancel;
        }

        private static string AuxName(int aux)
        {
            return aux == WanxiangCatalog.AuxIndirect ? "间接辅助码" : "直接辅助码";
        }

        private void SetButtonsEnabled(bool enabled)
        {
            foreach (Button b in _buttons) b.Enabled = enabled;
            _cancel.Enabled = enabled;
        }

        private void SetStatus(string text)
        {
            _status.Text = text;
            _status.ForeColor = P.Muted;
            Application.DoEvents();
        }

        private void ShowProgress(string prefix, long got, long total)
        {
            long ms = _watch.ElapsedMilliseconds;
            if (_lastPaintMs >= 0 && ms - _lastPaintMs < 120) return;
            _lastPaintMs = ms;
            string text = prefix + " " + DataStore.FormatBytes(got);
            if (total > 0)
            {
                int percent = (int)Math.Min(100, got * 100 / total);
                text += " / " + DataStore.FormatBytes(total) + "（" + percent + "%）";
            }
            _status.Text = text;
            Application.DoEvents();
        }

        private static void BackupExisting(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                if (Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length == 0) return;
                Directory.CreateDirectory(DataStore.BackupsDir);
                string dest = Path.Combine(DataStore.BackupsDir, Path.GetFileName(dir) + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                DataStore.CopyDirectory(dir, dest, false);
                DataStore.Log("wizard backup " + dir + " -> " + dest);
            }
            catch (Exception ex)
            {
                DataStore.Log("wizard backup failed: " + ex.Message);
            }
        }

        private void RunInstall(WanxiangVariant v)
        {
            if (_running) return;
            _running = true;
            SetButtonsEnabled(false);
            _watch.Reset();
            _watch.Start();
            _lastPaintMs = -1000;

            string failure = null;
            string schemaId = null;
            string tempDir = null;
            bool filesWritten = false;
            bool configWritten = false;
            try
            {
                string err;
                Directory.CreateDirectory(WanxiangCatalog.DefaultCacheDir);
                string zip = Path.Combine(WanxiangCatalog.DefaultCacheDir, v.File);
                long existing = File.Exists(zip) ? new FileInfo(zip).Length : -1;
                if (existing != v.Bytes)
                {
                    if (File.Exists(zip)) File.Delete(zip);
                    SetStatus("正在下载 " + v.Title + " …");
                    if (!WanxiangCatalog.Download(v.File, zip, delegate(long got, long total)
                        {
                            ShowProgress("正在下载 " + v.Title + "：", got, total);
                        }, out err))
                    {
                        failure = "下载失败：" + err;
                    }
                }

                if (failure == null)
                {
                    SetStatus("正在解压 " + v.Title + " …");
                    tempDir = Path.Combine(DataStore.StagingDir, "wanxiang-extract-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                    if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
                    int count = WanxiangCatalog.ExtractZip(zip, tempDir, delegate(long done, long total)
                    {
                        ShowProgress("正在解压 " + v.Title + "：", done, total);
                    }, out err);
                    if (count <= 0) failure = "解压失败：" + (string.IsNullOrEmpty(err) ? "压缩包里没有可解压的文件。" : err);
                }

                if (failure == null && WanxiangCatalog.DetectProSchemaId(tempDir) == null)
                    failure = "这个压缩包里没有找到 Pro 主方案（*_pro.schema.yaml），已停止安装。";

                if (failure == null)
                {
                    SetStatus("正在写入方案包 wanxiang-pro …");
                    string target = Path.Combine(DataStore.Root, WanxiangCatalog.ProId);
                    BackupExisting(target);
                    filesWritten = true;
                    WanxiangCatalog.MergeCopy(tempDir, target);
                    schemaId = WanxiangCatalog.DetectProSchemaId(target);
                    if (schemaId == null) failure = "安装后没有在 wanxiang-pro 中找到 Pro 主方案。";
                }

                if (failure == null)
                {
                    SetStatus("正在写入配置并切换到 Pro 方案包 …");
                    if (!WanxiangPatch.ApplySelection(WanxiangCatalog.ProId, schemaId, true, _shuangpin, _scheme, _aux, out err))
                    {
                        failure = "写入配置失败：" + err;
                    }
                    else
                    {
                        configWritten = true;
                        ToolResult res;
                        if (DataStore.GetActiveProfile(DataStore.LoadState()) != WanxiangCatalog.ProId)
                            res = RimeBridge.SwitchProfile(WanxiangCatalog.ProId);
                        else
                            res = RimeBridge.Deploy();
                        if (!res.Ok) failure = "部署失败：" + res.ToMessage();
                    }
                }
            }
            catch (Exception ex)
            {
                failure = ex.Message;
            }
            finally
            {
                if (tempDir != null && Directory.Exists(tempDir))
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                }
            }

            _running = false;
            if (failure == null)
            {
                AppliedVariant = v;
                AppliedSchemaId = schemaId;
                DialogResult = DialogResult.OK;
                Close();
                return;
            }

            SetButtonsEnabled(true);
            if (configWritten)
            {
                SetStatus("配置已写入，但重新部署失败：请稍后在“方案管理”重新部署。");
                MessageBox.Show(this, failure, "配置已写入，但部署失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else if (filesWritten)
            {
                SetStatus("方案包文件已写入 wanxiang-pro，但配置未写入或未切换；可重试或取消。");
                MessageBox.Show(this, failure, "方案包已复制，但配置未应用", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                SetStatus("未完成，没有写入任何方案或配置。");
                MessageBox.Show(this, failure, "下载或解压失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
