using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// 「输入配置 → 自定义短语」：短语独立于输入方案，输入编码命中后直接出现在候选第一位。
    /// 数据、添加/修改/权重规则、导入合并和导出格式与 Android 版保持一致。
    /// </summary>
    public class CustomPhrasePage : BambooPage
    {
        private readonly ExtConfig _config;
        private readonly CheckBox _chkEnabled;
        private readonly Label _lblEnabledState;
        private readonly Label _lblCount;
        private readonly ListView _list;
        private readonly Button _btnEdit;
        private readonly Button _btnDelete;
        private readonly Button _btnClear;
        private readonly Label _lblNote;
        private readonly Label _lblLocation;
        private List<PhraseEntry> _entries = new List<PhraseEntry>();
        private bool _loading;

        public CustomPhrasePage(MainForm form) : base(form)
        {
            _config = ExtConfig.Load();

            // ── 开关 ──────────────────────────────────────────────────
            CardPanel enabledCard = NewCard(158);
            AddLabel(enabledCard, "自定义短语", 12f, true, P.Text, 24, 18);
            _chkEnabled = new CheckBox
            {
                Text = "启用自定义短语", AutoSize = true, Location = new Point(24, 56),
                Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold), ForeColor = P.Text,
                BackColor = Color.Transparent, UseVisualStyleBackColor = false,
                Checked = _config.PhraseEnabled, Cursor = Cursors.Hand
            };
            enabledCard.Controls.Add(_chkEnabled);
            _lblEnabledState = AddLabel(enabledCard, "", 9f, false, P.Muted, 236, 59);
            AddWrap(enabledCard, "开启后，不论当前使用哪个输入方案，只要编码匹配，短语都会排在候选第一位，再次按候选键即可上屏。关闭后候选与按键恢复原样。", 9f, false, P.Muted, 24, 92, 620);
            _chkEnabled.CheckedChanged += delegate { SaveEnabled(); };

            // ── 已添加的短语 ─────────────────────────────────────────
            CardPanel listCard = NewCard(396);
            _lblCount = AddLabel(listCard, "已添加 0 条", 12f, true, P.Text, 24, 18);
            AddWrap(listCard, "点任意一条可以修改或删除；编码重复时按权重从大到小排。权重只影响同一编码下的先后。", 9f, false, P.Muted, 24, 48, 620);
            _list = new ListView
            {
                View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
                HeaderStyle = ColumnHeaderStyle.Nonclickable, Location = new Point(24, 78), Size = new Size(620, 190),
                BackColor = P.Surface, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Microsoft YaHei UI", 9f)
            };
            _list.Columns.Add("内容", 360);
            _list.Columns.Add("编码", 136);
            _list.Columns.Add("权重", 92);
            _list.SelectedIndexChanged += delegate { UpdateButtons(); };
            _list.ItemActivate += delegate { EditSelected(); };
            listCard.Controls.Add(_list);

            Button add = new AccentButton(P, "添加一条短语");
            AddButton(listCard, add, 24, 282, 148);
            add.Click += delegate { AddPhrase(); };
            _btnEdit = new GhostButton(P, "修改");
            AddButton(listCard, _btnEdit, 182, 282, 86);
            _btnEdit.Click += delegate { EditSelected(); };
            _btnDelete = new GhostButton(P, "删除");
            AddButton(listCard, _btnDelete, 278, 282, 86);
            _btnDelete.Click += delegate { DeleteSelected(); };
            _btnClear = new GhostButton(P, "清除全部短语");
            AddButton(listCard, _btnClear, 374, 282, 132);
            _btnClear.Click += delegate { ClearAll(); };
            _lblNote = AddLabel(listCard, "", 9f, false, P.Muted, 24, 334);

            // ── 导入导出 ──────────────────────────────────────────────
            CardPanel ioCard = NewCard(222);
            AddLabel(ioCard, "导入导出", 12f, true, P.Text, 24, 18);
            AddWrap(ioCard, "TSV 文本：内容<TAB>编码[<TAB>权重]，一行一条。导入会与已有条目合并，同内容同编码保留较大权重；其余追加。", 9f, false, P.Muted, 24, 50, 620);
            Button import = new GhostButton(P, "导入…");
            AddButton(ioCard, import, 24, 94, 104);
            import.Click += delegate { ImportPhrases(); };
            Button export = new GhostButton(P, "导出…");
            AddButton(ioCard, export, 140, 94, 104);
            export.Click += delegate { ExportPhrases(); };
            _lblLocation = AddWrap(ioCard, "文件位置：" + PhraseStore.FilePath, 9f, false, P.Muted, 260, 102, 384);
            AddWrap(ioCard, "导入支持 UTF-8 的 TSV/TXT 文件。导出固定使用 UTF-8（无 BOM）和 LF 换行，权重为 0 时省略第三列，可直接在电脑与安卓版之间迁移。", 9f, false, P.Muted, 24, 142, 620);

            // ── 使用说明 ──────────────────────────────────────────────
            CardPanel usage = NewCard(242);
            AddLabel(usage, "怎么用", 12f, true, P.Text, 24, 18);
            AddWrap(usage, "① 点「添加一条短语」，分别填写内容、编码和权重（可留空，默认 0），保存后立即生效，无需重新部署方案，也无需重启输入法。", 9.5f, false, P.Muted, 24, 54, 620);
            AddWrap(usage, "② 例：内容「苍竹输入法」、编码「cangzhu」，在任意方案中输入 cangzhu，命中的短语会排在候选第一位；编码输入完整时也可用空格等选字键上屏。", 9.5f, false, P.Muted, 24, 88, 620);
            AddWrap(usage, "③ 编码不区分大小写并忽略空白，支持字母、数字和符号；同一内容与编码重复添加时保留较大权重。权重范围 0–9999，越大越靠前。", 9.5f, false, P.Muted, 24, 122, 620);
            AddWrap(usage, "④ 「恢复本页默认」只把开关恢复为开启，不会删除已经添加的短语；要批量备份请使用「导出…」，清除全部短语前建议先导出一份。", 9.5f, false, P.Muted, 24, 156, 620);

            AutoFlowAll();
            _loading = false;
            ReloadList();
        }

        public override bool SupportsResetDefaults { get { return true; } }

        public override void ResetDefaults()
        {
            ExtConfig cfg = ExtConfig.Load();
            cfg.PhraseEnabled = true;
            cfg.Save();
        }

        private void SaveEnabled()
        {
            if (_loading) return;
            try
            {
                _config.PhraseEnabled = _chkEnabled.Checked;
                _config.Save();
                _lblEnabledState.Text = _chkEnabled.Checked ? "已开启，立即生效" : "已关闭，立即生效";
                _lblEnabledState.ForeColor = _chkEnabled.Checked ? P.Success : P.Muted;
            }
            catch (Exception ex)
            {
                _chkEnabled.Checked = !_chkEnabled.Checked;
                Form.ShowError("保存自定义短语设置失败", ex.Message);
            }
        }

        private void ReloadList(string note = null)
        {
            try
            {
                _entries = PhraseStore.Load();
                _list.BeginUpdate();
                _list.Items.Clear();
                foreach (PhraseEntry entry in _entries)
                {
                    ListViewItem item = new ListViewItem(entry.Text ?? "");
                    item.SubItems.Add(entry.Code ?? "");
                    item.SubItems.Add(entry.Weight.ToString(CultureInfo.InvariantCulture));
                    _list.Items.Add(item);
                }
                _list.EndUpdate();
                _lblCount.Text = "已添加 " + _entries.Count + " 条";
                _lblNote.Text = string.IsNullOrEmpty(note)
                    ? (_entries.Count == 0 ? "还没有短语，点「添加一条短语」开始。" : "共 " + _entries.Count + " 条；双击一条可修改。")
                    : note;
                _lblLocation.Text = "文件位置：" + PhraseStore.FilePath;
                _lblEnabledState.Text = _chkEnabled.Checked ? "已开启，立即生效" : "已关闭，立即生效";
                _lblEnabledState.ForeColor = _chkEnabled.Checked ? P.Success : P.Muted;
                UpdateButtons();
            }
            catch (Exception ex)
            {
                Form.ShowError("读取自定义短语失败", ex.Message);
            }
        }

        private void UpdateButtons()
        {
            bool selected = _entries != null && _list.SelectedIndices.Count == 1 &&
                            _list.SelectedIndices[0] >= 0 && _list.SelectedIndices[0] < _entries.Count;
            if (_btnEdit != null) _btnEdit.Enabled = selected;
            if (_btnDelete != null) _btnDelete.Enabled = selected;
            if (_btnClear != null) _btnClear.Enabled = _entries != null && _entries.Count > 0;
        }

        private void AddPhrase()
        {
            using (PhraseEditDialog dialog = new PhraseEditDialog(P, "添加一条短语", null))
            {
                if (dialog.ShowDialog(Form) != DialogResult.OK) return;
                try
                {
                    PhraseStore.Add(dialog.PhraseText, dialog.PhraseCode, dialog.PhraseWeight);
                    ReloadList("已添加：" + dialog.PhraseText);
                }
                catch (Exception ex)
                {
                    Form.ShowError("添加短语失败", ex.Message);
                }
            }
        }

        private void EditSelected()
        {
            if (_list.SelectedIndices.Count != 1) return;
            int index = _list.SelectedIndices[0];
            if (index < 0 || index >= _entries.Count) return;
            PhraseEntry old = _entries[index];
            using (PhraseEditDialog dialog = new PhraseEditDialog(P, "修改短语", old))
            {
                if (dialog.ShowDialog(Form) != DialogResult.OK) return;
                try
                {
                    if (!PhraseStore.UpdateAt(index, new PhraseEntry(dialog.PhraseText, dialog.PhraseCode, dialog.PhraseWeight)))
                    {
                        Form.ShowError("修改短语失败", "这条短语已经不存在了。");
                        ReloadList();
                        return;
                    }
                    ReloadList("已保存：" + dialog.PhraseText);
                }
                catch (Exception ex)
                {
                    Form.ShowError("修改短语失败", ex.Message);
                }
            }
        }

        private void DeleteSelected()
        {
            if (_list.SelectedIndices.Count != 1) return;
            int index = _list.SelectedIndices[0];
            if (index < 0 || index >= _entries.Count) return;
            PhraseEntry entry = _entries[index];
            if (MessageBox.Show(Form, "确定删除「" + entry.Text + "」（" + entry.Code + "）吗？", "删除短语",
                                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            try
            {
                PhraseStore.RemoveAt(index);
                ReloadList("已删除：" + entry.Text);
            }
            catch (Exception ex)
            {
                Form.ShowError("删除短语失败", ex.Message);
            }
        }

        private void ClearAll()
        {
            int count = _entries.Count;
            if (count == 0) { Form.ShowInfo("清除全部短语", "还没有短语。"); return; }
            if (MessageBox.Show(Form, "建议先导出保存，清除后所有短语将无法寻回。\n\n确定清除全部 " + count + " 条短语吗？",
                                "清除全部短语（" + count + " 条）", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            try
            {
                PhraseStore.RemoveAll();
                ReloadList("已清除 " + count + " 条短语。");
            }
            catch (Exception ex)
            {
                Form.ShowError("清除短语失败", ex.Message);
            }
        }

        private void ImportPhrases()
        {
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = "导入自定义短语";
                dialog.Filter = "TSV / 文本文件 (*.tsv;*.txt)|*.tsv;*.txt|所有文件 (*.*)|*.*";
                dialog.CheckFileExists = true;
                if (dialog.ShowDialog(Form) != DialogResult.OK) return;
                try
                {
                    string text = File.ReadAllText(dialog.FileName, Encoding.UTF8);
                    int[] result = PhraseStore.Merge(PhraseStore.Parse(text));
                    ReloadList("导入完成：新增 " + result[0] + " 条，更新 " + result[1] + " 条。");
                    Form.ShowInfo("导入完成", "新增 " + result[0] + " 条，更新 " + result[1] + " 条。");
                }
                catch (Exception ex)
                {
                    Form.ShowError("导入失败", ex.Message);
                }
            }
        }

        private void ExportPhrases()
        {
            using (SaveFileDialog dialog = new SaveFileDialog())
            {
                dialog.Title = "导出自定义短语";
                dialog.Filter = "TSV 文本文件 (*.tsv;*.txt)|*.tsv;*.txt|所有文件 (*.*)|*.*";
                dialog.AddExtension = true;
                dialog.DefaultExt = "txt";
                dialog.OverwritePrompt = true;
                dialog.FileName = "custom_phrase_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".txt";
                if (dialog.ShowDialog(Form) != DialogResult.OK) return;
                try
                {
                    List<PhraseEntry> entries = PhraseStore.Load();
                    PhraseStore.ExportTo(dialog.FileName);
                    Form.ShowInfo("导出完成", "已导出 " + entries.Count + " 条短语（UTF-8 无 BOM，LF 换行）。");
                }
                catch (Exception ex)
                {
                    Form.ShowError("导出失败", ex.Message);
                }
            }
        }
    }

    /// <summary>添加/修改一条自定义短语的模态窗口。</summary>
    internal sealed class PhraseEditDialog : Form
    {
        private readonly Palette _p;
        private readonly TextBox _txtText;
        private readonly TextBox _txtCode;
        private readonly TextBox _txtWeight;
        private readonly Label _lblError;
        private readonly bool _editing;

        public string PhraseText { get { return _txtText.Text.Trim(); } }
        public string PhraseCode { get { return PhraseStore.NormalizeCode(_txtCode.Text); } }
        public int PhraseWeight { get; private set; }

        public PhraseEditDialog(Palette palette, string title, PhraseEntry existing)
        {
            _p = palette;
            _editing = existing != null;
            Text = title;
            ClientSize = new Size(500, 312);
            MinimumSize = new Size(500, 312);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            BackColor = _p.Bg;
            ForeColor = _p.Text;

            AddPrompt("内容", "短语要上屏的文字，最多 2000 个字符。", 20, 18);
            _txtText = AddInput(20, 62, 460, existing != null ? existing.Text : "");
            _txtText.MaxLength = 2000;

            AddPrompt("编码", "不区分大小写并忽略空白；内容与编码都不能为空。", 20, 104);
            _txtCode = AddInput(20, 148, 460, existing != null ? existing.Code : "");
            _txtCode.MaxLength = 512;

            AddPrompt("权重（可留空，默认 0，范围 0–9999）", "同一编码下权重越大越靠前。", 20, 190);
            _txtWeight = AddInput(20, 234, 160, existing != null && existing.Weight != 0 ? existing.Weight.ToString(CultureInfo.InvariantCulture) : "");
            _txtWeight.MaxLength = 5;

            _lblError = new Label
            {
                AutoSize = true, Location = new Point(196, 240), ForeColor = Color.FromArgb(220, 90, 100),
                BackColor = Color.Transparent, Font = new Font("Microsoft YaHei UI", 8.5f)
            };
            Controls.Add(_lblError);

            AccentButton ok = new AccentButton(_p, "保存");
            ok.Location = new Point(278, 266); ok.Size = new Size(90, 34);
            ok.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            Controls.Add(ok);
            GhostButton cancel = new GhostButton(_p, "取消");
            cancel.Location = new Point(380, 266); cancel.Size = new Size(100, 34);
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            ok.Click += delegate { TrySave(); };
            _txtText.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _txtCode.Focus(); }
            };
            _txtCode.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _txtWeight.Focus(); }
            };
            _txtWeight.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ok.PerformClick(); }
            };
            Shown += delegate { _txtText.Focus(); _txtText.SelectAll(); };
        }

        private void AddPrompt(string caption, string hint, int x, int y)
        {
            Label label = new Label
            {
                Text = caption, AutoSize = true, Location = new Point(x, y),
                ForeColor = _p.Text, BackColor = Color.Transparent,
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold)
            };
            Controls.Add(label);
            Label sub = new Label
            {
                Text = hint, AutoSize = true, Location = new Point(x + 0, y + 22),
                ForeColor = _p.Muted, BackColor = Color.Transparent, Font = new Font("Microsoft YaHei UI", 8f)
            };
            Controls.Add(sub);
        }

        private TextBox AddInput(int x, int y, int width, string value)
        {
            TextBox box = new TextBox
            {
                Location = new Point(x, y), Size = new Size(width, 28),
                BackColor = _p.Surface, ForeColor = _p.Text, BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Microsoft YaHei UI", 10f), Text = value ?? ""
            };
            Controls.Add(box);
            return box;
        }

        private void TrySave()
        {
            string text = (_txtText.Text ?? "").Trim();
            string code = PhraseStore.NormalizeCode(_txtCode.Text);
            if (text.Length == 0) { _lblError.Text = "内容不能为空"; _txtText.Focus(); return; }
            if (code.Length == 0) { _lblError.Text = "编码不能为空"; _txtCode.Focus(); return; }
            string rawWeight = (_txtWeight.Text ?? "").Trim();
            int weight = 0;
            if (rawWeight.Length > 0)
                int.TryParse(rawWeight, NumberStyles.Integer, CultureInfo.InvariantCulture, out weight);
            PhraseWeight = PhraseStore.ClampWeight(weight);
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
