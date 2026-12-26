using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>n32：设置中心“数据与迁移”页的数据根迁移流程与进度窗口。</summary>
    internal static class DataRootMigrationUi
    {
        public static void Start(MainForm owner, Palette palette)
        {
            if (DataStore.HasRootOverride)
            {
                MessageBox.Show(owner, "当前由 BAMBOOIME_ROOT 环境变量指定数据目录（隔离模式），不能迁移用户数据目录。",
                    "迁移数据目录", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string pendingError;
            PendingDataRootCleanup pending = DataRootMigration.ReadPendingCleanup(DataStore.Root, out pendingError);
            if (pending != null)
            {
                MessageBox.Show(owner, "上一次迁移已将输入法切换到新数据目录，但旧目录还没有清理完成。请先点击上方的「继续清理旧目录」，再开始新的迁移。",
                    "迁移数据目录", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!string.IsNullOrEmpty(pendingError))
            {
                MessageBox.Show(owner, pendingError, "迁移数据目录", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string source = DataStore.Root;
            string target = null;
            using (FolderBrowserDialog picker = new FolderBrowserDialog())
            {
                picker.Description = "选择用于保存 BambooIME 数据的新文件夹：请新建一个空文件夹，或选择一个已存在的空文件夹。不会沿用旧安装的数据目录。";
                picker.ShowNewFolderButton = true;
                try { picker.SelectedPath = Path.GetPathRoot(source); } catch { }
                if (picker.ShowDialog(owner) != DialogResult.OK) return;
                target = picker.SelectedPath;
            }
            if (string.IsNullOrEmpty(target)) return;

            DataRootMigrationPlan plan = DataRootMigration.CreatePlan(source, target, DataStore.InstallDir);
            if (!plan.Ok)
            {
                MessageBox.Show(owner, plan.Error ?? "无法迁移到所选文件夹。", "迁移数据目录", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string confirm =
                "将把整个 BambooIME 数据根迁移到新位置：\r\n\r\n" +
                "原目录：" + plan.Source + "\r\n" +
                "新目录：" + plan.Target + "\r\n\r\n" +
                "共 " + plan.FileCount + " 个文件、" + plan.DirectoryCount + " 个文件夹，" + DataRootMigration.FormatSize(plan.TotalBytes) + "。\r\n\r\n" +
                "迁移开始后会先停止输入法服务、语音与 WebDAV 自动同步，再整体复制并逐文件校验（SHA-256）。" +
                "校验完整并切换到新目录、成功启动输入法且重新部署之后，才会删除原目录。\r\n\r\n" +
                "迁移期间请勿关闭设置中心或使用输入法。是否继续？";
            if (MessageBox.Show(owner, confirm, "确认迁移数据目录", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            DataRootMigrationResult result = null;
            Exception unexpected = null;
            using (DataRootMigrationProgressDialog dialog = new DataRootMigrationProgressDialog(palette,
                "正在迁移 BambooIME 数据目录", "正在停止服务、复制并校验数据，请勿关闭此窗口或使用输入法。"))
            {
                dialog.Shown += delegate
                {
                    Thread worker = new Thread(delegate()
                    {
                        try
                        {
                            result = DataRootMigration.Run(plan.Source, plan.Target, new WindowsDataRootMigrationHost(),
                                dialog.Report, delegate() { return dialog.CancelRequested; });
                        }
                        catch (Exception ex) { unexpected = ex; }
                        finally { dialog.Complete(); }
                    });
                    worker.IsBackground = true;
                    worker.Name = "BambooIME-DataRootMigration";
                    worker.Start();
                };
                dialog.ShowDialog(owner);
            }

            if (unexpected != null)
            {
                MessageBox.Show(owner, "迁移过程出现未预期的错误：\r\n" + unexpected.Message, "迁移数据目录",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                owner.RequestReload();
                return;
            }
            if (result == null)
            {
                MessageBox.Show(owner, "迁移没有返回结果，请检查数据根目录后重试。", "迁移数据目录",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                owner.RequestReload();
                return;
            }
            string text = BuildResultMessage(result);
            if (result.Success)
            {
                MessageBox.Show(owner, text, result.CleanupPending || result.HasWarnings ? "迁移完成（需要处理）" : "迁移完成",
                    MessageBoxButtons.OK, result.CleanupPending || result.HasWarnings ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            }
            else if (result.Cancelled)
            {
                MessageBox.Show(owner, text, "迁移已取消", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                MessageBox.Show(owner, text, result.RollbackFailed ? "迁移失败，需要人工处理" : "迁移失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            owner.RequestReload();
        }

        public static void RetryCleanup(MainForm owner, Palette palette)
        {
            string error;
            PendingDataRootCleanup pending = DataRootMigration.ReadPendingCleanup(DataStore.Root, out error);
            if (!string.IsNullOrEmpty(error))
            {
                MessageBox.Show(owner, error, "继续清理旧目录", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (pending == null)
            {
                MessageBox.Show(owner, "当前没有需要继续清理的旧数据目录。", "继续清理旧目录", MessageBoxButtons.OK, MessageBoxIcon.Information);
                owner.RequestReload();
                return;
            }
            string confirm = "新数据目录已经生效，可以清理迁移后保留的旧目录了。\r\n\r\n" +
                "将删除：" + pending.OldRoot + "\r\n" +
                "当前数据目录：" + pending.NewRoot + "\r\n\r\n" +
                "只删除旧目录，不会改动新数据目录。如果旧目录仍被文件资源管理器或其他程序占用，清理会失败并保留下次重试的机会。是否继续？";
            if (MessageBox.Show(owner, confirm, "继续清理旧目录", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            DataRootMigrationResult result = null;
            Exception unexpected = null;
            using (DataRootMigrationProgressDialog dialog = new DataRootMigrationProgressDialog(palette,
                "正在清理迁移后的旧数据目录", "输入法已使用新目录。清理旧目录不会修改当前数据，请稍候…"))
            {
                dialog.Shown += delegate
                {
                    Thread worker = new Thread(delegate()
                    {
                        try { result = DataRootMigration.RetryCleanup(DataStore.Root, DataStore.InstallDir, dialog.Report); }
                        catch (Exception ex) { unexpected = ex; }
                        finally { dialog.Complete(); }
                    });
                    worker.IsBackground = true;
                    worker.Name = "BambooIME-DataRootCleanup";
                    worker.Start();
                };
                dialog.ShowDialog(owner);
            }
            if (unexpected != null)
                MessageBox.Show(owner, "清理旧目录时出现未预期的错误：\r\n" + unexpected.Message, "继续清理旧目录", MessageBoxButtons.OK, MessageBoxIcon.Error);
            else if (result != null && result.Success)
                MessageBox.Show(owner, result.Message, "清理完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            else
                MessageBox.Show(owner, result == null ? "清理没有返回结果。" : result.Message, "旧目录尚未清理", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            owner.RequestReload();
        }

        private static string BuildResultMessage(DataRootMigrationResult result)
        {
            StringBuilder sb = new StringBuilder(result.Message ?? "");
            if (result.Warnings != null && result.Warnings.Count > 0)
            {
                sb.Append("\r\n\r\n");
                foreach (string warning in result.Warnings) sb.Append("• ").Append(warning).Append("\r\n");
            }
            if (result.RollbackFailed)
                sb.Append("\r\n自动恢复没有完全成功。旧数据仍保留在原位置，请先不要删除任何数据目录，并检查提示中的错误。");
            return sb.ToString().TrimEnd();
        }
    }

    /// <summary>迁移/清理的进度窗口。支持在切换数据根之前的协作式取消。</summary>
    internal class DataRootMigrationProgressDialog : Form
    {
        private readonly Label _status;
        private readonly Button _cancel;
        private readonly ProgressBar _bar;
        private volatile bool _cancelRequested;
        private bool _committed;
        private bool _finished;

        public bool CancelRequested { get { return _cancelRequested; } }

        public DataRootMigrationProgressDialog(Palette p, string title, string description)
        {
            Text = title;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            BackColor = p.Surface;
            ForeColor = p.Text;
            ClientSize = new Size(628, 250);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ControlBox = false;

            Label heading = new Label
            {
                Text = title, Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold),
                ForeColor = p.Text, BackColor = p.Surface, AutoSize = true, Location = new Point(28, 24)
            };
            Label desc = new Label
            {
                Text = description, Font = new Font("Microsoft YaHei UI", 9.5f),
                ForeColor = p.Muted, BackColor = p.Surface, Location = new Point(28, 68),
                MaximumSize = new Size(572, 0), AutoSize = true
            };
            _status = new Label
            {
                Text = "正在准备迁移…", Font = new Font("Microsoft YaHei UI", 9.5f),
                ForeColor = p.Text, BackColor = p.Surface, Location = new Point(28, 120),
                Size = new Size(572, 44), AutoEllipsis = true
            };
            _bar = new ProgressBar
            {
                Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30,
                Location = new Point(28, 172), Size = new Size(572, 16)
            };
            _cancel = new GhostButton(p, "取消迁移");
            _cancel.Location = new Point(492, 200);
            _cancel.Size = new Size(108, 34);
            _cancel.Click += delegate { RequestCancel(); };

            Controls.Add(heading);
            Controls.Add(desc);
            Controls.Add(_status);
            Controls.Add(_bar);
            Controls.Add(_cancel);
        }

        private void RequestCancel()
        {
            if (_finished || _committed || _cancelRequested) return;
            _cancelRequested = true;
            _cancel.Enabled = false;
            _cancel.Text = "正在取消…";
            _status.Text = "正在取消并恢复原服务，请稍候…";
        }

        /// <summary>由迁移线程通过 BeginInvoke 投递到界面线程更新状态文字。</summary>
        public void Report(string message)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    if (IsDisposed || _finished) return;
                    if (!_committed && IsPastCancelPoint(message))
                    {
                        _committed = true;
                        _cancel.Enabled = false;
                        _cancel.Text = "正在完成…";
                    }
                    _status.Text = message ?? "";
                }));
            }
            catch { }
        }

        private bool IsPastCancelPoint(string message)
        {
            if (string.IsNullOrEmpty(message)) return false;
            if (message.StartsWith("正在切换用户数据目录", StringComparison.Ordinal)) return true;
            if (message.StartsWith("正在新数据目录启动输入法并部署", StringComparison.Ordinal)) return true;
            if (message.StartsWith("正在清理原数据目录", StringComparison.Ordinal)) return true;
            if (message.StartsWith("新目录切换或启动失败", StringComparison.Ordinal)) return true;
            if (message.StartsWith("正在清理迁移后的旧数据目录", StringComparison.Ordinal)) return true;
            return false;
        }

        public void Complete()
        {
            if (IsDisposed) return;
            try
            {
                if (InvokeRequired) { BeginInvoke(new Action(Complete)); return; }
                _finished = true;
                Close();
            }
            catch { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_finished)
            {
                e.Cancel = true;
                RequestCancel();
                return;
            }
            base.OnFormClosing(e);
        }
    }
}
