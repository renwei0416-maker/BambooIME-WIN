using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>Single-line text field rendered as a calm underlined input on the current palette.</summary>
    internal sealed class SchemeInput : Panel
    {
        private readonly Palette _p;
        public readonly TextBox Box = new TextBox();

        public SchemeInput(Palette p, Font font)
        {
            _p = p;
            BackColor = p.Surface;
            Padding = new Padding(12, 7, 12, 7);
            Box.BorderStyle = BorderStyle.None;
            Box.BackColor = p.Surface;
            Box.ForeColor = p.Text;
            Box.Font = font;
            Box.Dock = DockStyle.Fill;
            Box.GotFocus += delegate { Invalidate(); };
            Box.LostFocus += delegate { Invalidate(); };
            Controls.Add(Box);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Color c = Box.Focused ? _p.Accent : _p.Border;
            using (SolidBrush b = new SolidBrush(c)) e.Graphics.FillRectangle(b, 2, Height - 2, Math.Max(0, Width - 4), Box.Focused ? 2 : 1);
        }
    }

    /// <summary>
    /// Dialog for editing an existing custom scheme source. Built-in catalog entries are never editable;
    /// adding a brand new source still goes through the shared CustomSourceDialog flow.
    /// </summary>
    internal sealed class SchemeSourceEditDialog : Form
    {
        private readonly Palette _p;
        private readonly CustomSource _source;
        private readonly Font _titleFont;
        private readonly Font _subFont;
        private readonly Font _labelFont;
        private readonly Font _inputFont;

        private readonly SchemeInput _name;
        private readonly SchemeInput _branch;
        private readonly SchemeInput _repo;
        private readonly SchemeInput _root;
        private readonly SchemeInput _note;
        private readonly SchemeRoundButton _save;
        private readonly SchemeRoundButton _cancel;
        private readonly Label _error;
        private bool _busy;

        public string SavedId;

        public SchemeSourceEditDialog(Palette p, CustomSource source)
        {
            _p = p;
            _source = source;
            Text = "编辑自定义来源";
            Font = SchemeUiKit.MakeFont(9f, false);
            BackColor = p.Surface;
            ForeColor = p.Text;
            ClientSize = new Size(600, 540);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            KeyPreview = true;
            DoubleBuffered = true;

            _titleFont = SchemeUiKit.MakeFont(14f, true);
            _subFont = SchemeUiKit.MakeFont(8.8f, false);
            _labelFont = SchemeUiKit.MakeFont(8.6f, true);
            _inputFont = SchemeUiKit.MakeFont(9.4f, false);

            _name = Field("名称", 28, 100, 250);
            _name.Box.Text = source.Name ?? "";
            _branch = Field("分支", 310, 100, 262);
            _branch.Box.Text = source.Branch ?? "";
            _repo = Field("仓库地址", 28, 170, 544);
            _repo.Box.Text = source.Repo ?? "";
            _root = Field("方案子目录（可留空）", 28, 240, 544);
            _root.Box.Text = source.Root ?? "";
            _note = Field("备注（可留空）", 28, 310, 544);
            _note.Box.Text = source.Note ?? "";

            Label hint = new Label();
            hint.Text = "只修改本地方案源记录，不会移动或删除已经安装的文件。";
            hint.AutoSize = true;
            hint.BackColor = p.Surface;
            hint.ForeColor = p.Muted;
            hint.Font = _subFont;
            hint.Location = new Point(30, 366);
            Controls.Add(hint);

            _error = new Label();
            _error.AutoSize = false;
            _error.Bounds = new Rectangle(28, 398, 544, 44);
            _error.BackColor = p.Surface;
            _error.ForeColor = SchemeUiKit.Danger(p);
            _error.Font = SchemeUiKit.MakeFont(8.8f, false);
            _error.Text = "";
            _error.Visible = false;
            Controls.Add(_error);

            _cancel = new SchemeRoundButton(p, "取消", SchemeButtonKind.Secondary, SchemeGlyph.None);
            _cancel.BackColor = p.Surface;
            _cancel.Size = new Size(96, 38);
            _cancel.Location = new Point(600 - 28 - 124 - 10 - 96, 478);
            _cancel.Click += delegate { if (!_busy) Close(); };
            Controls.Add(_cancel);

            _save = new SchemeRoundButton(p, "保存更改", SchemeButtonKind.Primary, SchemeGlyph.None);
            _save.BackColor = p.Surface;
            _save.Size = new Size(124, 38);
            _save.Location = new Point(600 - 28 - 124, 478);
            _save.Click += delegate { Save(); };
            Controls.Add(_save);

            Shown += delegate { _name.Box.Focus(); _name.Box.SelectAll(); };
        }

        private SchemeInput Field(string caption, int x, int y, int width)
        {
            Label label = new Label();
            label.Text = caption;
            label.AutoSize = true;
            label.BackColor = _p.Surface;
            label.ForeColor = _p.Muted;
            label.Font = _labelFont;
            label.Location = new Point(x + 2, y - 24);
            Controls.Add(label);

            SchemeInput input = new SchemeInput(_p, _inputFont);
            input.Location = new Point(x, y);
            input.Size = new Size(width, 38);
            input.Box.AccessibleName = caption;
            Controls.Add(input);
            return input;
        }

        private void ShowError(string message)
        {
            _error.Text = message ?? "";
            _error.Visible = !string.IsNullOrEmpty(message);
        }

        private void SetBusy(bool value)
        {
            _busy = value;
            _save.Enabled = !value;
            _cancel.Enabled = !value;
            _name.Box.Enabled = !value;
            _branch.Box.Enabled = !value;
            _repo.Box.Enabled = !value;
            _root.Box.Enabled = !value;
            _note.Box.Enabled = !value;
            UseWaitCursor = value;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_busy) return;
            if (e.KeyCode == Keys.Escape) { e.Handled = true; Close(); }
            else if (e.KeyCode == Keys.Enter) { e.Handled = true; e.SuppressKeyPress = true; Save(); }
        }

        private void Save()
        {
            if (_busy) return;
            ShowError("");
            string rawRepo = _repo.Box.Text.Trim();
            if (rawRepo.Length == 0) { ShowError("请输入仓库地址或 owner/repo。"); _repo.Box.Focus(); return; }
            string host = SchemeClient.DetectHost(rawRepo);
            string repo = SchemeClient.NormalizeRepo(rawRepo);
            if (repo == null) { ShowError("无法识别仓库地址，应为 owner/repo 或完整的 GitHub / Gitee 仓库网址。"); _repo.Box.Focus(); return; }
            if (host != "github.com" && host != "gitee.com") { ShowError("目前仅支持 GitHub 与 Gitee 仓库。"); _repo.Box.Focus(); return; }

            string branch = _branch.Box.Text.Trim();
            string root = _root.Box.Text.Trim().Replace('\\', '/').Trim('/');
            string name = _name.Box.Text.Trim();
            if (name.Length == 0) name = repo.Contains("/") ? repo.Substring(repo.LastIndexOf('/') + 1) : repo;
            string note = _note.Box.Text.Trim();

            SetBusy(true);
            try
            {
                List<CustomSource> sources = SchemeStore.ReadSources();
                int index = -1;
                for (int i = 0; i < sources.Count; i++)
                    if (string.Equals(sources[i].Id, _source.Id, StringComparison.OrdinalIgnoreCase)) { index = i; break; }
                if (index < 0)
                {
                    ShowError("这个自定义来源已不存在，可能已在其它窗口中被删除。请关闭本窗口后重新选择。");
                    return;
                }
                for (int i = 0; i < sources.Count; i++)
                {
                    if (i == index) continue;
                    CustomSource other = sources[i];
                    if (string.Equals(other.Host, host, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(other.Repo, repo, StringComparison.OrdinalIgnoreCase)
                        && string.Equals((other.Branch ?? "").Trim(), branch, StringComparison.OrdinalIgnoreCase)
                        && string.Equals((other.Root ?? "").Trim().Replace('\\', '/').Trim('/'), root, StringComparison.OrdinalIgnoreCase))
                    {
                        ShowError("已存在相同的自定义来源：" + (string.IsNullOrEmpty(other.Name) ? other.Repo : other.Name) + "。无需重复添加。");
                        return;
                    }
                }
                CustomSource target = sources[index];
                target.Name = name;
                target.Host = host;
                target.Repo = repo;
                target.Branch = branch;
                target.Root = root;
                target.Note = note;
                if (!SchemeStore.WriteSources(sources))
                {
                    ShowError("写入自定义来源列表失败，请检查数据根是否可写：" + DataStore.Root);
                    return;
                }
                SavedId = target.Id;
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                ShowError("保存失败：" + ex.Message);
            }
            finally
            {
                SetBusy(false);
            }
        }
    }
}
