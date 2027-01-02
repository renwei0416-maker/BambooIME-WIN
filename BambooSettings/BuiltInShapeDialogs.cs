using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>已存在同名五笔或郑码方案包时的处理选择。</summary>
    public enum BuiltInShapeOverwriteChoice
    {
        Cancel,
        RedeployExisting,
        Overwrite
    }

    /// <summary>提醒对话框：使用现有方案包并重新部署，或停止服务、备份后重新安装/覆盖。</summary>
    public sealed class BuiltInShapeOverwriteDialog : Form
    {
        public BuiltInShapeOverwriteChoice Choice = BuiltInShapeOverwriteChoice.Cancel;

        public BuiltInShapeOverwriteDialog(Palette p, BuiltInShapeScheme scheme)
        {
            Text = scheme.Title + "方案包已存在";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = p.Surface;
            ForeColor = p.Text;
            Font = new Font("Microsoft YaHei UI", 9f);
            ClientSize = new Size(700, 390);

            Label title = new Label
            {
                Text = "已有“" + scheme.ProfileId + "”方案包，请选择后续操作。",
                Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold),
                ForeColor = p.Text, BackColor = p.Surface, AutoSize = true, Location = new Point(24, 20)
            };
            Controls.Add(title);

            Label body = new Label
            {
                Text = "方案包目录：" + System.IO.Path.Combine(DataStore.Root, scheme.ProfileId) + "\r\n\r\n" +
                       "将重新部署，会覆盖方案，如有需要请先自行备份，非方案文件不会覆盖。\r\n\r\n" +
                       "覆盖前会自动完整备份并校验原方案（含你添加的 custom/ 文件与用户词库），部署失败时用它自动恢复；" +
                       "部署成功后自动删除这份临时备份。服务未能退出时不会改动方案包。\r\n\r\n" +
                       "关闭此窗口则不执行任何操作。",
                ForeColor = p.Text, BackColor = p.Surface, AutoSize = true, MaximumSize = new Size(652, 0), Location = new Point(24, 60)
            };
            Controls.Add(body);

            Button overwriteButton = new AccentButton(p, "继续部署（覆盖方案）");
            overwriteButton.Size = new Size(230, 36);
            overwriteButton.Location = new Point(24, 286);
            overwriteButton.Click += delegate
            {
                Choice = BuiltInShapeOverwriteChoice.Overwrite;
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(overwriteButton);

            Button existingButton = new GhostButton(p, "取消");
            existingButton.Size = new Size(120, 36);
            existingButton.Location = new Point(246, 286);
            existingButton.Click += delegate
            {
                Choice = BuiltInShapeOverwriteChoice.Cancel;
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.Add(existingButton);

            Label hint = new Label
            {
                Text = "覆盖流程：停止服务并确认退出 → 完整备份并校验 → 清空 build → 写入 → 写入配置 → 部署 → 成功后删除临时备份；失败时自动恢复。",
                Font = new Font("Microsoft YaHei UI", 8.5f),
                ForeColor = p.Muted, BackColor = p.Surface, AutoSize = true, MaximumSize = new Size(652, 0), Location = new Point(24, 338)
            };
            Controls.Add(hint);
        }

        public static BuiltInShapeOverwriteChoice Ask(Form owner, Palette p, BuiltInShapeScheme scheme)
        {
            using (BuiltInShapeOverwriteDialog dialog = new BuiltInShapeOverwriteDialog(p, scheme))
            {
                dialog.ShowDialog(owner);
                return dialog.Choice;
            }
        }
    }

    /// <summary>五笔或郑码内置方案包的解压、安装、覆盖与部署进度对话框。</summary>
    public sealed class BuiltInShapeInstallDialog : Form
    {
        private readonly Palette P;
        private readonly BuiltInShapeScheme _scheme;
        private readonly bool _overwrite;
        private readonly bool _redeployOnly;
        private Label _status;
        private Button _close;
        private readonly Stopwatch _watch = new Stopwatch();
        private long _lastPaintMs = -1000;
        private string _lastStatus = "准备中";
        private bool _running;
        private bool _started;
        private bool _cancelled;

        public BuiltInShapeOutcome Outcome;

        public BuiltInShapeInstallDialog(Palette p, BuiltInShapeScheme scheme, bool overwrite, bool redeployOnly)
        {
            P = p;
            _scheme = scheme;
            _overwrite = overwrite;
            _redeployOnly = redeployOnly;

            Text = _redeployOnly ? "重新部署 " + scheme.Title
                : (_overwrite ? "覆盖并重新部署 " + scheme.Title : "安装并部署 " + scheme.Title);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = P.Surface;
            ForeColor = P.Text;
            Font = new Font("Microsoft YaHei UI", 9f);
            ClientSize = new Size(680, 320);

            Label title = new Label
            {
                Text = "正在准备 " + scheme.Title,
                Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold),
                ForeColor = P.Text, BackColor = P.Surface, AutoSize = true, Location = new Point(24, 18)
            };
            Controls.Add(title);

            string description;
            if (_redeployOnly)
            {
                description = "不改动方案包文件。将把 " + scheme.SchemaId + " 写入方案包 " + scheme.ProfileId +
                              " 的启用列表并设为当前方案，然后切换方案包并重新部署。";
            }
            else if (_overwrite)
            {
                description = "数据目录已有方案包 " + scheme.ProfileId + "。将停止输入法服务并确认退出，先完整备份原方案包并校验、清空 build；" +
                              "随后从内置压缩包 " + scheme.ArchiveFileName + " 覆盖方案文件并重新部署。部署成功后自动删除本次临时备份，失败时自动用备份恢复原方案。";
            }
            else
            {
                description = "将从安装目录的内置压缩包 " + scheme.ArchiveFileName + " 解压 " + scheme.Title +
                              " 到数据目录的 " + scheme.ProfileId + "，随后写入配置、设为当前方案并重新部署。";
            }
            Label desc = new Label
            {
                Text = description,
                ForeColor = P.Muted, BackColor = P.Surface, AutoSize = true, MaximumSize = new Size(632, 0), Location = new Point(24, 58)
            };
            Controls.Add(desc);

            _status = new Label
            {
                Text = "准备中 …",
                Font = new Font("Microsoft YaHei UI", 9f),
                ForeColor = P.Muted, BackColor = P.Surface,
                AutoSize = false, AutoEllipsis = true, Location = new Point(24, 180), Size = new Size(632, 48)
            };
            Controls.Add(_status);

            _close = new GhostButton(P, "关闭");
            _close.Size = new Size(100, 34);
            _close.Location = new Point(556, 264);
            _close.Enabled = false;
            _close.Click += delegate { Close(); };
            Controls.Add(_close);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_started) return;
            _started = true;
            BeginInvoke(new Action(delegate { Run(); }));
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_running)
            {
                e.Cancel = true;
                return;
            }
            _cancelled = true;
            base.OnFormClosing(e);
        }

        private void SetStatus(string text)
        {
            if (IsDisposed) return;
            _lastStatus = text;
            _status.Text = text;
            _status.ForeColor = P.Muted;
            Application.DoEvents();
        }

        private void ShowProgress(long got, long total)
        {
            if (IsDisposed) return;
            long ms = _watch.ElapsedMilliseconds;
            if (_lastPaintMs >= 0 && ms - _lastPaintMs < 120) return;
            _lastPaintMs = ms;
            string prefix = _lastStatus ?? "处理中";
            prefix = prefix.TrimEnd('…', ' ');
            string text = prefix + " " + DataStore.FormatBytes(got);
            if (total > 0)
            {
                int percent = (int)Math.Min(100, got * 100 / total);
                text += " / " + DataStore.FormatBytes(total) + "（" + percent + "%）";
            }
            _status.Text = text;
            Application.DoEvents();
        }

        private void Run()
        {
            if (_running || _cancelled || IsDisposed) return;
            _running = true;
            _close.Enabled = false;
            _watch.Reset();
            _watch.Start();
            _lastPaintMs = -1000;

            BuiltInShapeFlow flow = new BuiltInShapeFlow();
            flow.Status = delegate(string label) { SetStatus(label); };
            flow.Progress = delegate(long got, long total) { ShowProgress(got, total); };

            BuiltInShapeOutcome outcome;
            try
            {
                outcome = _redeployOnly
                    ? flow.RedeployExisting(_scheme)
                    : flow.Install(_scheme, _overwrite);
            }
            catch (Exception ex)
            {
                outcome = new BuiltInShapeOutcome { Stage = "未知", Error = ex.Message, Scheme = _scheme };
            }
            Outcome = outcome;
            _running = false;

            if (outcome.Ok)
            {
                DialogResult = DialogResult.OK;
                Close();
                return;
            }

            _close.Enabled = true;
            _status.ForeColor = P.Text;
            _status.Text = "未完成（" + outcome.Stage + "）。可关闭窗口后重试。";

            string text = string.IsNullOrEmpty(outcome.Error) ? "未知错误" : outcome.Error;
            string title = "无法完成：" + outcome.Stage;
            if (outcome.Restored)
            {
                title = "未完成：" + outcome.Stage + "（已自动恢复原方案）";
                text += "\r\n\r\n已用覆盖前的备份自动恢复原方案文件；备份仍保留在：" + outcome.BackupDir;
            }
            else
            {
                if (outcome.ConfigWritten)
                {
                    title = "配置已写入，但切换或部署失败";
                    text += "\r\n\r\n配置已写入，但切换当前方案包或重新部署失败。可关闭后重试，或到“方案管理”检查当前方案包，稍后重新部署。";
                }
                else if (outcome.FilesWritten)
                {
                    title = "方案包已写入，但配置或部署未完成";
                    text += "\r\n\r\n" + _scheme.ProfileId + " 的方案包文件已更新，但写入配置或切换部署未成功。可关闭后重试，或到“方案管理”检查当前方案包。";
                }
                if (!string.IsNullOrEmpty(outcome.BackupDir))
                    text += "\r\n\r\n覆盖前的备份：" + outcome.BackupDir;
            }
            MessageBox.Show(this, text, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
