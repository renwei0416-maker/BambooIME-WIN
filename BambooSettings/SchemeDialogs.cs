using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace BambooIME
{
    internal static class SchemeDialogKit
    {
        public static Form Create(string title, int width, int height)
        {
            Form form = new Form();
            form.Text = title;
            form.ClientSize = new Size(width, height);
            form.StartPosition = FormStartPosition.CenterParent;
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.MaximizeBox = false;
            form.MinimizeBox = false;
            form.ShowInTaskbar = false;
            form.Font = new Font("Microsoft YaHei UI", 9f);
            form.BackColor = SystemColors.Control;
            return form;
        }

        public static long SumBytes(IEnumerable<SchemeEntry> entries)
        {
            long total = 0;
            foreach (SchemeEntry entry in entries) total += Math.Max(0, entry.Size);
            return total;
        }

        public static string CombineRemote(string root, string relative)
        {
            string prefix = (root ?? "").Trim('/');
            return prefix.Length == 0 ? relative : prefix + "/" + relative;
        }

        public static ToolResult DeployWithWait(Form owner)
        {
            Cursor previous = owner.Cursor;
            owner.Cursor = Cursors.WaitCursor;
            try
            {
                owner.Refresh();
                Application.DoEvents();
                return RimeBridge.Deploy();
            }
            finally { owner.Cursor = previous; }
        }
    }

    /// <summary>安装前预览：列出远端与已安装副本的差异，勾选要写入的文件，下载到暂存区校验后再写入。</summary>
    public sealed class InstallPreviewDialog : Form
    {
        private readonly MainForm ownerForm;
        private readonly SchemeCatalogEntry entry;
        private readonly SchemeTreeResult tree;
        private readonly TextBox txtId = new TextBox();
        private readonly RadioButton rbIncremental = new RadioButton();
        private readonly RadioButton rbOverwrite = new RadioButton();
        private readonly ComboBox cboDisposition = new ComboBox();
        private readonly CheckBox chkMirror = new CheckBox();
        private readonly CheckBox chkDelete = new CheckBox();
        private readonly CheckedListBox list = new CheckedListBox();
        private readonly Label lblTarget = new Label();
        private readonly Label lblSummary = new Label();
        private readonly Label lblProgress = new Label();
        private readonly ProgressBar bar = new ProgressBar();
        private readonly Button btnOk = new Button();
        private readonly Button btnCancel = new Button();
        private readonly Button btnAll = new Button();
        private readonly Button btnNone = new Button();

        private List<SchemeEntry> currentWrites = new List<SchemeEntry>();
        private HashSet<string> currentAdded = new HashSet<string>(StringComparer.Ordinal);
        private HashSet<string> currentModified = new HashSet<string>(StringComparer.Ordinal);
        private SyncPlan currentPlan = new SyncPlan();
        private SyncMode currentMode = SyncMode.Incremental;
        private bool suppress;
        private bool busy;
        public bool Changed;

        public InstallPreviewDialog(MainForm form, SchemeCatalogEntry entry, SchemeTreeResult tree)
        {
            ownerForm = form;
            this.entry = entry;
            this.tree = tree;
            Text = "安装方案 · " + entry.Name;
            ClientSize = new Size(880, 656);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            Font = new Font("Microsoft YaHei UI", 9f);
            BackColor = SystemColors.Control;

            Label head = new Label
            {
                Text = entry.Name + "　·　" + entry.Host + "/" + entry.Repo + (string.IsNullOrEmpty(entry.Root) ? "" : " / " + entry.Root),
                Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold), AutoSize = false, AutoEllipsis = true,
                Location = new Point(18, 12), Size = new Size(844, 26)
            };
            Controls.Add(head);
            Label remote = new Label
            {
                Text = "远端 " + tree.Snapshot.Entries.Count + " 个文件（" + DataStore.FormatBytes(SchemeDialogKit.SumBytes(tree.Snapshot.Entries.Values)) + "）　·　下载后核对大小与 Git blob SHA-1　·　分支 " + (string.IsNullOrEmpty(entry.Branch) ? "默认" : entry.Branch),
                Location = new Point(18, 40), Size = new Size(844, 18), ForeColor = SystemColors.GrayText
            };
            Controls.Add(remote);

            GroupBox grpT = new GroupBox { Text = "目标方案目录", Location = new Point(18, 66), Size = new Size(430, 78) };
            Controls.Add(grpT);
            grpT.Controls.Add(new Label { Text = "目录名", Location = new Point(12, 26), AutoSize = true });
            txtId.Location = new Point(70, 22); txtId.Size = new Size(160, 24);
            grpT.Controls.Add(txtId);
            grpT.Controls.Add(new Label { Text = "安装到数据根下的独立文件夹", Location = new Point(240, 26), AutoSize = true, ForeColor = SystemColors.GrayText });
            lblTarget.Location = new Point(12, 52); lblTarget.Size = new Size(406, 18); lblTarget.AutoEllipsis = true; lblTarget.ForeColor = SystemColors.GrayText;
            grpT.Controls.Add(lblTarget);

            GroupBox grpM = new GroupBox { Text = "安装方式", Location = new Point(462, 66), Size = new Size(400, 108) };
            Controls.Add(grpM);
            rbIncremental.Text = "增量更新：只写新增与修改的文件，未变化的跳过"; rbIncremental.Location = new Point(12, 20); rbIncremental.AutoSize = true;
            rbOverwrite.Text = "覆盖安装：写入所选的全部远端文件"; rbOverwrite.Location = new Point(12, 42); rbOverwrite.AutoSize = true;
            grpM.Controls.Add(rbIncremental); grpM.Controls.Add(rbOverwrite);
            cboDisposition.DropDownStyle = ComboBoxStyle.DropDownList;
            cboDisposition.Location = new Point(30, 68); cboDisposition.Size = new Size(354, 24);
            cboDisposition.Items.Add("覆盖前先备份现有目录（推荐）");
            cboDisposition.Items.Add("直接覆盖同名文件（不备份）");
            cboDisposition.Items.Add("清空现有方案文件后再写入（保留备份目录）");
            cboDisposition.SelectedIndex = 0;
            grpM.Controls.Add(cboDisposition);

            chkMirror.Text = "GitHub 下载走国内镜像（失败会自动回退原始地址）";
            chkMirror.Location = new Point(18, 182); chkMirror.AutoSize = true; chkMirror.Checked = true;
            Controls.Add(chkMirror);
            chkDelete.Location = new Point(462, 182); chkDelete.Size = new Size(400, 22); chkDelete.AutoEllipsis = true; chkDelete.AutoSize = false;
            Controls.Add(chkDelete);

            list.Location = new Point(18, 212); list.Size = new Size(844, 312);
            list.CheckOnClick = true; list.IntegralHeight = false; list.HorizontalScrollbar = true;
            list.Font = new Font("Microsoft YaHei UI", 9f);
            Controls.Add(list);

            lblSummary.Location = new Point(18, 532); lblSummary.Size = new Size(844, 20); lblSummary.AutoEllipsis = true;
            Controls.Add(lblSummary);
            lblProgress.Location = new Point(18, 554); lblProgress.Size = new Size(844, 18); lblProgress.AutoEllipsis = true; lblProgress.ForeColor = SystemColors.GrayText;
            Controls.Add(lblProgress);
            bar.Location = new Point(18, 576); bar.Size = new Size(844, 16); bar.Minimum = 0; bar.Maximum = 1000;
            Controls.Add(bar);

            btnAll.Text = "全选"; btnAll.Location = new Point(18, 604); btnAll.Size = new Size(88, 32);
            btnNone.Text = "全不选"; btnNone.Location = new Point(112, 604); btnNone.Size = new Size(88, 32);
            btnOk.Text = "开始安装"; btnOk.Location = new Point(624, 604); btnOk.Size = new Size(118, 32);
            btnCancel.Text = "取消"; btnCancel.Location = new Point(752, 604); btnCancel.Size = new Size(110, 32);
            Controls.Add(btnAll); Controls.Add(btnNone); Controls.Add(btnOk); Controls.Add(btnCancel);
            CancelButton = btnCancel;

            string initialDir = Path.Combine(DataStore.Root, entry.Id);
            bool hasManifest = SchemeStore.ReadManifest(initialDir) != null;
            suppress = true;
            txtId.Text = entry.Id;
            rbIncremental.Checked = hasManifest;
            rbOverwrite.Checked = !hasManifest;
            suppress = false;

            txtId.TextChanged += delegate { if (!suppress && !busy) { UpdateTargetLabel(); RebuildList(); } };
            rbIncremental.CheckedChanged += delegate { if (!suppress && !busy) { UpdateDispositionEnabled(); RebuildList(); } };
            rbOverwrite.CheckedChanged += delegate { if (!suppress && !busy) { UpdateDispositionEnabled(); RebuildList(); } };
            chkDelete.CheckedChanged += delegate { if (!suppress) UpdateSummary(); };
            list.ItemCheck += delegate(object sender, ItemCheckEventArgs e)
            {
                if (busy || suppress || !IsHandleCreated) return;
                BeginInvoke((MethodInvoker)delegate { if (!busy) UpdateSummary(); });
            };
            btnAll.Click += delegate { SetAll(true); };
            btnNone.Click += delegate { SetAll(false); };
            btnOk.Click += delegate { if (!busy) StartInstall(); };
            btnCancel.Click += delegate { if (!busy) { DialogResult = DialogResult.Cancel; Close(); } };
            FormClosing += delegate(object sender, FormClosingEventArgs e) { if (busy) e.Cancel = true; };

            UpdateDispositionEnabled();
            UpdateTargetLabel();
            RebuildList();
        }

        private static string ValidateId(string id)
        {
            if (string.IsNullOrEmpty(id)) return "请输入目录名（字母、数字、-、_）";
            if (id.Length > 64) return "目录名最长 64 个字符";
            if (id.StartsWith(".")) return "目录名不能以 . 开头";
            foreach (char c in id)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.';
                if (!ok) return "目录名只能包含字母、数字、-、_、.";
            }
            string lower = id.ToLowerInvariant();
            if (lower == "themes" || lower == "seed" || lower == "logs" || lower == "backups") return "该目录名由 BambooIME 保留，请换一个";
            return null;
        }

        private void UpdateDispositionEnabled()
        {
            cboDisposition.Enabled = !busy && rbOverwrite.Checked;
        }

        private void UpdateTargetLabel()
        {
            string raw = txtId.Text.Trim();
            string invalid = ValidateId(raw);
            if (invalid != null) { lblTarget.Text = invalid; lblTarget.ForeColor = Color.Firebrick; }
            else { lblTarget.Text = "→ " + Path.Combine(DataStore.Root, raw); lblTarget.ForeColor = SystemColors.GrayText; }
        }

        private static bool HasPackageFiles(string dir)
        {
            if (!Directory.Exists(dir)) return false;
            Stack<string> stack = new Stack<string>();
            stack.Push(dir);
            while (stack.Count > 0)
            {
                string current = stack.Pop();
                foreach (string file in Directory.GetFiles(current))
                {
                    string name = Path.GetFileName(file);
                    if (name == ".bamboo-scheme.json" || name == ".bamboo-history.json") continue;
                    return true;
                }
                foreach (string sub in Directory.GetDirectories(current))
                {
                    string name = Path.GetFileName(sub);
                    if (name.StartsWith(".backup-") || name == ".staging") continue;
                    stack.Push(sub);
                }
            }
            return false;
        }

        private void RebuildList()
        {
            if (busy) return;
            string id = txtId.Text.Trim();
            string dir = ValidateId(id) == null ? Path.Combine(DataStore.Root, id) : null;
            SchemeManifest manifest = dir != null ? SchemeStore.ReadManifest(dir) : null;
            SchemeSnapshot local = manifest != null ? SchemeSnapshot.FromManifest(manifest) : null;
            currentPlan = SchemeSyncPlanner.Plan(tree.Snapshot, local);
            currentMode = rbOverwrite.Checked ? SyncMode.Overwrite : SyncMode.Incremental;
            currentWrites = currentPlan.WritesFor(currentMode);
            currentAdded = new HashSet<string>(StringComparer.Ordinal);
            currentModified = new HashSet<string>(StringComparer.Ordinal);
            foreach (SchemeEntry e in currentPlan.Added) currentAdded.Add(e.Path);
            foreach (SchemeEntry e in currentPlan.Modified) currentModified.Add(e.Path);

            suppress = true;
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (SchemeEntry e in currentWrites)
                {
                    string mark = currentAdded.Contains(e.Path) ? "+ " : (currentModified.Contains(e.Path) ? "~ " : "  ");
                    list.Items.Add(mark + e.Path + "    " + DataStore.FormatBytes(Math.Max(0, e.Size)), true);
                }
            }
            finally { list.EndUpdate(); }
            chkDelete.Enabled = currentPlan.Removed.Count > 0;
            if (!chkDelete.Enabled) chkDelete.Checked = false;
            chkDelete.Text = currentPlan.Removed.Count > 0
                ? "删除远端已移除的旧文件（" + currentPlan.Removed.Count + " 个）"
                : "远端没有已移除的旧文件";
            suppress = false;
            UpdateSummary();
        }

        private void SetAll(bool value)
        {
            if (busy) return;
            suppress = true;
            for (int i = 0; i < list.Items.Count; i++) list.SetItemChecked(i, value);
            suppress = false;
            UpdateSummary();
        }

        private void UpdateSummary()
        {
            int selected = 0;
            long bytes = 0;
            for (int i = 0; i < currentWrites.Count && i < list.Items.Count; i++)
            {
                if (list.GetItemChecked(i)) { selected++; bytes += Math.Max(0, currentWrites[i].Size); }
            }
            StringBuilder sb = new StringBuilder();
            sb.Append("将写入 " + selected + " 个文件（" + DataStore.FormatBytes(bytes) + "）");
            if (currentMode == SyncMode.Incremental) sb.Append("　·　跳过未变化 " + currentPlan.Unchanged.Count + " 个　·　变更 " + (currentPlan.Added.Count + currentPlan.Modified.Count) + " 个");
            else sb.Append("　·　其中与已安装副本相同 " + currentPlan.Unchanged.Count + " 个　·　新增 " + currentPlan.Added.Count + " / 修改 " + currentPlan.Modified.Count);
            if (chkDelete.Enabled && chkDelete.Checked) sb.Append("　·　删除旧文件 " + currentPlan.Removed.Count + " 个");
            sb.Append("　｜　“+ 新增 / ~ 修改 / 空格 未变化”");
            lblSummary.Text = sb.ToString();
            btnOk.Enabled = !busy && selected > 0 && ValidateId(txtId.Text.Trim()) == null;
        }

        private void SetProgress(string text)
        {
            lblProgress.Text = text ?? "";
            lblProgress.Refresh();
            Application.DoEvents();
        }

        private void SetBusyControls(bool value)
        {
            busy = value;
            txtId.Enabled = !value;
            rbIncremental.Enabled = !value;
            rbOverwrite.Enabled = !value;
            chkMirror.Enabled = !value;
            list.Enabled = !value;
            btnAll.Enabled = !value;
            btnNone.Enabled = !value;
            btnCancel.Enabled = !value;
            cboDisposition.Enabled = !value && rbOverwrite.Checked;
            chkDelete.Enabled = !value && currentPlan.Removed.Count > 0;
            if (!value) UpdateSummary(); else btnOk.Enabled = false;
        }

        private void StartInstall()
        {
            string id = txtId.Text.Trim();
            string invalid = ValidateId(id);
            if (invalid != null)
            {
                MessageBox.Show(this, invalid + "。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string dir = Path.Combine(DataStore.Root, id);
            SyncMode mode = rbOverwrite.Checked ? SyncMode.Overwrite : SyncMode.Incremental;
            SyncPlan plan = currentPlan;

            List<SchemeTransfer> transfers = new List<SchemeTransfer>();
            for (int i = 0; i < currentWrites.Count && i < list.Items.Count; i++)
            {
                if (!list.GetItemChecked(i)) continue;
                SchemeTransfer t = new SchemeTransfer();
                t.Entry = currentWrites[i];
                t.DestPath = currentWrites[i].Path;
                transfers.Add(t);
            }
            if (transfers.Count == 0)
            {
                MessageBox.Show(this, "没有勾选任何文件。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            Disposition disposition = Disposition.Backup;
            if (mode == SyncMode.Overwrite)
            {
                if (cboDisposition.SelectedIndex == 1) disposition = Disposition.Direct;
                else if (cboDisposition.SelectedIndex == 2) disposition = Disposition.Clear;
            }
            bool hasFiles = HasPackageFiles(dir);
            if (mode == SyncMode.Overwrite && disposition == Disposition.Clear && hasFiles)
            {
                DialogResult answer = MessageBox.Show(this,
                    "“清空现有方案文件”会先删除方案目录内的全部方案文件（备份目录除外），再写入所选文件。\r\n\r\n目标：" + dir + "\r\n\r\n继续？",
                    "清空后覆盖", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes) return;
            }
            if (mode == SyncMode.Overwrite && disposition == Disposition.Direct && hasFiles && SchemeStore.ReadManifest(dir) == null)
            {
                DialogResult answer = MessageBox.Show(this,
                    "目标目录已有文件，且不是由方案工具安装的；直接覆盖同名文件不会先备份。\r\n\r\n目标：" + dir + "\r\n\r\n继续？",
                    "直接覆盖", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes) return;
            }
            if (chkDelete.Enabled && chkDelete.Checked && plan.Removed.Count > 0)
            {
                DialogResult answer = MessageBox.Show(this,
                    "安装完成后还会删除 " + plan.Removed.Count + " 个远端已移除的旧文件（覆盖安装的备份中会保留它们）。\r\n\r\n继续？",
                    "删除旧文件", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes) return;
            }

            SetBusyControls(true);
            bar.Value = 0;
            SetProgress("准备中…");
            SchemeApplyResult result = null;
            string error = null;
            SchemeApplier applier = new SchemeApplier(dir);
            SchemeClient client = new SchemeClient();
            client.MirrorEnabled = chkMirror.Checked;
            try
            {
                Action<SchemeTransfer, string> materialize = delegate(SchemeTransfer t, string staged)
                {
                    string remote = SchemeDialogKit.CombineRemote(entry.Root, t.Entry.Path);
                    string name = t.Entry.Path;
                    client.DownloadRaw(entry.Host, entry.Repo, entry.Branch, remote, staged, delegate(long received, long totalBytes)
                    {
                        bar.Value = Math.Min(1000, totalBytes > 0 ? (int)(1000L * received / totalBytes) : 0);
                        SetProgress("正在下载 " + name + "（" + DataStore.FormatBytes(received) + (totalBytes > 0 ? " / " + DataStore.FormatBytes(totalBytes) : "") + "）");
                    });
                };
                Action<int, int, string> progress = delegate(int done, int count, string path)
                {
                    bar.Value = Math.Min(1000, (int)(1000L * done / Math.Max(1, count)));
                    SetProgress("已处理 " + done + " / " + count + "：" + path);
                };
                List<string> deleted = chkDelete.Enabled && chkDelete.Checked ? new List<string>(plan.Removed) : null;
                result = applier.Apply(transfers, disposition == Disposition.Clear ? 0 : plan.Unchanged.Count, tree.Snapshot.Kind, mode, disposition, materialize, progress, deleted);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                try { applier.Finish(); } catch { }
            }

            if (error != null)
            {
                SetBusyControls(false);
                BarReset();
                MessageBox.Show(this, "安装未完成：" + error, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                RebuildList();
                return;
            }

            bool changed = result.Written.Count > 0 || result.Deleted.Count > 0;
            bool cleared = mode == SyncMode.Overwrite && disposition == Disposition.Clear;
            StringBuilder summary = new StringBuilder();
            HashSet<string> written = new HashSet<string>(result.Written, StringComparer.Ordinal);
            long writtenBytes = 0;
            foreach (SchemeTransfer t in transfers) if (written.Contains(t.Entry.Path)) writtenBytes += Math.Max(0, t.Entry.Size);
            summary.AppendLine("写入 " + result.Written.Count + " 个文件（" + DataStore.FormatBytes(writtenBytes) + "）。");
            if (result.Failures.Count == 0) summary.AppendLine("全部文件均已通过大小与摘要校验。");
            else
            {
                summary.AppendLine("失败 " + result.Failures.Count + " 个文件：");
                int shown = 0;
                foreach (SchemeFailure f in result.Failures)
                {
                    if (shown++ >= 8) { summary.AppendLine("…… 其余 " + (result.Failures.Count - 8) + " 项见日志（" + Path.Combine(DataStore.LogsDir, "settings.log") + "）"); break; }
                    summary.AppendLine("· " + f.Path + "：" + f.Message);
                }
            }
            if (result.Deleted.Count > 0) summary.AppendLine("已删除远端移除的旧文件 " + result.Deleted.Count + " 个。");
            if (cleared) summary.AppendLine("覆盖安装采用“清空后写入”，清空前的状态保留在备份目录中。");
            summary.AppendLine("备份：" + (result.BackupDir == null ? "无" : Path.GetFileName(result.BackupDir)));

            if (!changed)
            {
                SetBusyControls(false);
                BarReset();
                MessageBox.Show(this, summary.ToString().Trim(), "安装结果", MessageBoxButtons.OK, result.Failures.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                RebuildList();
                return;
            }
            Changed = true;

            try
            {
                SchemeManifest manifest = SchemeStore.ReadManifest(dir);
                if (manifest == null || cleared) manifest = new SchemeManifest();
                manifest.Version = SchemeManifest.CurrentVersion;
                SchemeSourceInfo source = new SchemeSourceInfo();
                source.Type = "git"; source.Host = entry.Host; source.Repo = entry.Repo;
                source.Branch = entry.Branch; source.Root = entry.Root ?? ""; source.Tag = ""; source.Asset = "";
                manifest.Source = source;
                manifest.ShaKind = SchemeDigest.KindId(tree.Snapshot.Kind);
                manifest.LastCommit = tree.TreeSha ?? "";
                manifest.UpdatedAt = SchemeStore.UtcNow();
                foreach (string path in result.Written)
                {
                    SchemeEntry remoteEntry;
                    if (tree.Snapshot.Entries.TryGetValue(path, out remoteEntry))
                        manifest.Files[path] = new SchemeFileInfo { Size = remoteEntry.Size, Sha = remoteEntry.Sha };
                }
                foreach (string path in result.Deleted) manifest.Files.Remove(path);
                if (!SchemeStore.WriteManifest(dir, manifest)) summary.AppendLine("注意：同步清单写入失败，检查更新与增量更新可能不可用。");

                SchemeHistoryRecord record = new SchemeHistoryRecord();
                record.Time = SchemeStore.UtcNow();
                record.Host = entry.Host; record.Repo = entry.Repo; record.Branch = entry.Branch; record.Root = entry.Root ?? "";
                record.Commit = tree.TreeSha ?? "";
                record.Mode = mode == SyncMode.Incremental ? "incremental" : "overwrite";
                record.Disposition = mode == SyncMode.Overwrite ? disposition.ToString().ToLowerInvariant() : "";
                record.Written = result.Written.Count;
                record.Deleted = result.Deleted.Count;
                record.Failures = result.Failures.Count;
                int added = 0, modified = 0;
                long bytes = 0;
                foreach (SchemeTransfer t in transfers)
                {
                    if (!written.Contains(t.Entry.Path)) continue;
                    bytes += Math.Max(0, t.Entry.Size);
                    if (currentAdded.Contains(t.Entry.Path)) added++;
                    else if (currentModified.Contains(t.Entry.Path)) modified++;
                }
                record.Added = added; record.Modified = modified; record.Bytes = bytes;
                record.BackupName = result.BackupDir == null ? "" : Path.GetFileName(result.BackupDir);
                SchemeStore.AppendHistory(dir, record);
            }
            catch (Exception ex)
            {
                DataStore.Log("scheme install post-process failed: " + ex.Message);
                summary.AppendLine("收尾步骤出现错误：" + ex.Message);
            }

            BarReset();
            SetProgress("完成。");
            SetBusyControls(false);
            MessageBox.Show(this, summary.ToString().Trim(), "安装完成", MessageBoxButtons.OK, result.Failures.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);

            bool active = string.Equals(DataStore.GetActiveProfile(DataStore.LoadState()), id, StringComparison.OrdinalIgnoreCase);
            if (active)
            {
                if (MessageBox.Show(this, "当前方案包的内容已更新。是否立即重新部署，让新配置生效？", "重新部署", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    ToolResult deploy = SchemeDialogKit.DeployWithWait(this);
                    MessageBox.Show(this, deploy.Ok ? "部署完成，配置已生效。" : deploy.ToMessage(), "重新部署", MessageBoxButtons.OK, deploy.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
                }
            }
            else
            {
                if (MessageBox.Show(this, "方案包已写入数据目录。是否立即切换到「" + entry.Name + "」并重新载入输入法？", "设为当前方案", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    SetProgress("正在切换方案…");
                    ToolResult switched;
                    Cursor previous = Cursor; Cursor = Cursors.WaitCursor;
                    try { Application.DoEvents(); switched = RimeBridge.SwitchProfile(id); }
                    finally { Cursor = previous; }
                    MessageBox.Show(this, switched.Ok ? "已切换到「" + entry.Name + "」。" : switched.ToMessage(), "切换方案", MessageBoxButtons.OK, switched.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
                }
            }
            DialogResult = DialogResult.OK;
            Close();
        }

        private void BarReset()
        {
            bar.Value = 0;
        }
    }

    /// <summary>方案包体检：显示问题与修复预览，可一键修复（修复前自动备份）。</summary>
    public sealed class HealthDialog : Form
    {
        private readonly string packageDir;
        private HealthReport report;
        private RepairPlan plan;
        private readonly Label lblTitle = new Label();
        private readonly Label lblRoot = new Label();
        private readonly Label lblStats = new Label();
        private readonly TextBox txt = new TextBox();
        private readonly Button btnRepair = new Button();
        private readonly Button btnOpen = new Button();
        private readonly Button btnClose = new Button();

        public HealthDialog(MainForm form, string dir)
        {
            packageDir = dir;
            Text = "体检与修复 · " + Path.GetFileName(dir);
            ClientSize = new Size(820, 642);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            Font = new Font("Microsoft YaHei UI", 9f);

            lblTitle.Location = new Point(18, 12); lblTitle.Size = new Size(784, 28);
            lblTitle.Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold); lblTitle.AutoEllipsis = true;
            lblRoot.Location = new Point(18, 44); lblRoot.Size = new Size(784, 18); lblRoot.ForeColor = SystemColors.GrayText; lblRoot.AutoEllipsis = true;
            lblStats.Location = new Point(18, 66); lblStats.Size = new Size(784, 18);
            txt.Location = new Point(18, 92); txt.Size = new Size(784, 450);
            txt.Multiline = true; txt.ReadOnly = true; txt.ScrollBars = ScrollBars.Vertical; txt.BackColor = SystemColors.Window;
            Label note = new Label
            {
                Text = "修复前会自动备份将被改动的文件（.backup-检测修复-时间戳）。体检与修复只针对本方案目录，不会改动官方小狼毫。",
                Location = new Point(18, 550), Size = new Size(784, 18), ForeColor = SystemColors.GrayText
            };
            btnRepair.Location = new Point(18, 582); btnRepair.Size = new Size(190, 34);
            btnOpen.Text = "打开方案文件夹"; btnOpen.Location = new Point(218, 582); btnOpen.Size = new Size(150, 34);
            btnClose.Text = "关闭"; btnClose.Location = new Point(704, 582); btnClose.Size = new Size(98, 34); btnClose.DialogResult = DialogResult.Cancel;
            Controls.AddRange(new Control[] { lblTitle, lblRoot, lblStats, txt, note, btnRepair, btnOpen, btnClose });
            CancelButton = btnClose;

            btnOpen.Click += delegate { RimeBridge.OpenFolder(report != null && report.Root != null ? report.Root : packageDir); };
            btnClose.Click += delegate { Close(); };
            btnRepair.Click += delegate { RunRepair(); };
            RefreshReport();
        }

        private static string SeverityName(HealthSeverity severity)
        {
            return severity == HealthSeverity.Fatal ? "严重" : severity == HealthSeverity.Error ? "错误" : severity == HealthSeverity.Warning ? "警告" : "提示";
        }

        private void RefreshReport()
        {
            report = SchemeChecker.Check(packageDir);
            plan = report.Root != null ? SchemeRepair.Plan(report.Root, report.Fixes) : null;
            lblTitle.Text = "体检结果：" + report.StatusLabel;
            lblTitle.ForeColor = report.Status == HealthStatus.Healthy ? Color.FromArgb(0x1B, 0x7A, 0x43)
                : (report.Status == HealthStatus.Repairable ? Color.FromArgb(0xA0, 0x62, 0x00) : Color.Firebrick);
            lblRoot.Text = "方案目录：" + (report.Root ?? packageDir);
            lblStats.Text = "识别方案 " + report.Schemas.Count + " 个　·　严重 " + report.Count(HealthSeverity.Fatal) + "　·　错误 " + report.Count(HealthSeverity.Error)
                + "　·　警告 " + report.Count(HealthSeverity.Warning) + "　·　提示 " + report.Count(HealthSeverity.Info) + "　·　可修复项 " + report.Fixes.Count;

            StringBuilder sb = new StringBuilder();
            if (report.Items.Count == 0) sb.AppendLine("没有发现问题。方案包结构完整，可以启用。");
            foreach (HealthItem item in report.Items)
            {
                sb.Append("[" + SeverityName(item.Severity) + "] " + item.Message);
                if (!string.IsNullOrEmpty(item.File)) sb.Append("　（" + Path.GetFileName(item.File) + "）");
                sb.AppendLine(item.Fix != null ? "　→ 可自动修复" : "");
            }
            if (plan != null && plan.Changes.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("===== 修复预览（尚未写入） =====");
                foreach (RepairChange change in plan.Changes)
                {
                    sb.AppendLine();
                    sb.AppendLine("■ " + change.File);
                    string preview = change.Preview ?? "";
                    if (preview.Length > 2400) preview = preview.Substring(0, 2400) + "\r\n…（预览已截断）";
                    sb.AppendLine(preview);
                }
            }
            txt.Text = sb.ToString();
            txt.SelectionLength = 0;
            int count = plan == null ? 0 : plan.Changes.Count;
            btnRepair.Enabled = count > 0;
            btnRepair.Text = "一键修复（" + count + " 个文件）";
        }

        private void RunRepair()
        {
            if (plan == null || plan.Changes.Count == 0) return;
            StringBuilder names = new StringBuilder();
            int shown = 0;
            foreach (RepairChange change in plan.Changes)
            {
                if (shown++ >= 6) { names.AppendLine("……"); break; }
                names.AppendLine("· " + change.File);
            }
            DialogResult answer = MessageBox.Show(this, "将修复以下 " + plan.Changes.Count + " 个文件：\r\n\r\n" + names.ToString() + "\r\n修改前会先备份现有内容。继续？",
                "一键修复", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;

            RepairResult result = null;
            string error = null;
            Cursor previous = Cursor; Cursor = Cursors.WaitCursor;
            try { Application.DoEvents(); result = SchemeRepair.Apply(plan); }
            catch (Exception ex) { error = ex.Message; }
            finally { Cursor = previous; }
            if (error != null)
            {
                MessageBox.Show(this, "修复失败：" + error, "一键修复", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("已写入 " + result.Written.Count + " 个文件。");
            if (result.Failures.Count > 0)
            {
                sb.AppendLine("失败 " + result.Failures.Count + " 项：");
                foreach (string failure in result.Failures) sb.AppendLine("· " + failure);
            }
            sb.AppendLine("修复前备份：" + (result.BackupDir == null ? "无（新建文件不需要备份）" : Path.GetFileName(result.BackupDir)));
            MessageBox.Show(this, sb.ToString().Trim(), "修复结果", MessageBoxButtons.OK, result.Failures.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            RefreshReport();

            if (result.Written.Count > 0)
            {
                string id = Path.GetFileName(packageDir.TrimEnd('\\'));
                bool active = string.Equals(DataStore.GetActiveProfile(DataStore.LoadState()), id, StringComparison.OrdinalIgnoreCase);
                if (active && MessageBox.Show(this, "当前方案包是正在使用的方案。是否立即重新部署，让修复结果生效？", "重新部署", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    ToolResult deploy = SchemeDialogKit.DeployWithWait(this);
                    MessageBox.Show(this, deploy.Ok ? "部署完成，配置已生效。" : deploy.ToMessage(), "重新部署", MessageBoxButtons.OK, deploy.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
                }
            }
        }
    }

    /// <summary>方案包的备份、恢复与删除。</summary>
    public sealed class BackupDialog : Form
    {
        private readonly string packageDir;
        private readonly ListBox list = new ListBox();
        private readonly Label lblStatus = new Label();
        private readonly Button btnBackup = new Button();
        private readonly Button btnRestore = new Button();
        private readonly Button btnDelete = new Button();
        private readonly Button btnOpen = new Button();
        private readonly Button btnCleanup = new Button();
        private readonly Button btnClose = new Button();
        private List<SchemeBackup> backups = new List<SchemeBackup>();

        public BackupDialog(MainForm form, string dir)
        {
            packageDir = dir;
            Text = "备份与恢复 · " + Path.GetFileName(dir);
            ClientSize = new Size(820, 540);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            Font = new Font("Microsoft YaHei UI", 9f);

            Controls.Add(new Label { Text = "方案目录：" + dir, Location = new Point(18, 14), Size = new Size(784, 20), AutoEllipsis = true });
            Controls.Add(new Label
            {
                Text = "备份保存在方案目录下的 .backup-* 文件夹中。恢复前会先把当前状态自动备份一次，再以所选备份覆盖方案文件（备份目录本身不会被删除）。方案备份只保留最新 1 份（含手动备份），体检修复备份保留最新 2 份。",
                Location = new Point(18, 40), Size = new Size(784, 40), ForeColor = SystemColors.GrayText
            });
            list.Location = new Point(18, 84); list.Size = new Size(784, 310); list.IntegralHeight = false;
            list.Font = new Font("Microsoft YaHei UI", 9.5f);
            Controls.Add(list);
            lblStatus.Location = new Point(18, 402); lblStatus.Size = new Size(784, 20); lblStatus.ForeColor = SystemColors.GrayText;
            Controls.Add(lblStatus);

            btnBackup.Text = "立即备份"; btnBackup.Location = new Point(18, 440); btnBackup.Size = new Size(120, 34);
            btnRestore.Text = "恢复所选…"; btnRestore.Location = new Point(148, 440); btnRestore.Size = new Size(120, 34);
            btnDelete.Text = "删除所选…"; btnDelete.Location = new Point(278, 440); btnDelete.Size = new Size(120, 34);
            btnOpen.Text = "打开方案文件夹"; btnOpen.Location = new Point(408, 440); btnOpen.Size = new Size(150, 34);
            btnCleanup.Text = "清理备份"; btnCleanup.Location = new Point(568, 440); btnCleanup.Size = new Size(120, 34);
            btnClose.Text = "关闭"; btnClose.Location = new Point(704, 440); btnClose.Size = new Size(98, 34); btnClose.DialogResult = DialogResult.Cancel;
            Controls.AddRange(new Control[] { btnBackup, btnRestore, btnDelete, btnOpen, btnCleanup, btnClose });
            CancelButton = btnClose;

            list.SelectedIndexChanged += delegate { UpdateButtons(); };
            list.DoubleClick += delegate { RestoreSelected(); };
            btnBackup.Click += delegate { MakeBackup(); };
            btnRestore.Click += delegate { RestoreSelected(); };
            btnDelete.Click += delegate { DeleteSelected(); };
            btnOpen.Click += delegate { RimeBridge.OpenFolder(packageDir); };
            btnCleanup.Click += delegate { CleanupAllBackups(); };
            btnClose.Click += delegate { Close(); };
            RefreshList();
        }

        private void UpdateButtons()
        {
            bool has = list.SelectedIndex >= 0 && list.SelectedIndex < backups.Count;
            btnRestore.Enabled = has;
            btnDelete.Enabled = has;
            btnCleanup.Enabled = backups.Count > 0;
        }

        private void RefreshList()
        {
            backups = SchemeBackups.List(packageDir);
            list.BeginUpdate();
            list.Items.Clear();
            foreach (SchemeBackup b in backups)
            {
                string label = b.Name + "　　" + b.Time.ToString("yyyy-MM-dd HH:mm:ss") + "　　" + b.FileCount + " 个文件　" + DataStore.FormatBytes(b.Bytes);
                list.Items.Add(label);
            }
            list.EndUpdate();
            if (list.Items.Count > 0) list.SelectedIndex = 0;
            lblStatus.Text = backups.Count == 0 ? "还没有备份。点击“立即备份”可把当前方案目录完整保存一份。" : "共 " + backups.Count + " 个备份；方案备份只保留最新 1 份（含手动备份），体检修复备份保留最新 2 份。";
            UpdateButtons();
        }

        private void MakeBackup()
        {
            string made = null;
            string error = null;
            Cursor previous = Cursor; Cursor = Cursors.WaitCursor;
            try { Application.DoEvents(); made = new SchemeApplier(packageDir).Backup("manual", true); }
            catch (Exception ex) { error = ex.Message; }
            finally { Cursor = previous; }
            if (error != null) { MessageBox.Show(this, "备份失败：" + error, "立即备份", MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
            if (made == null) { MessageBox.Show(this, "方案目录里没有可备份的文件。", "立即备份", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            RefreshList();
            MessageBox.Show(this, "已备份到：" + Path.GetFileName(made), "立即备份", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private SchemeBackup Selected()
        {
            if (list.SelectedIndex < 0 || list.SelectedIndex >= backups.Count) return null;
            return backups[list.SelectedIndex];
        }

        private bool IsActive()
        {
            string id = Path.GetFileName(packageDir.TrimEnd('\\'));
            return string.Equals(DataStore.GetActiveProfile(DataStore.LoadState()), id, StringComparison.OrdinalIgnoreCase);
        }

        private void AskRedeploy()
        {
            if (!IsActive()) return;
            if (MessageBox.Show(this, "当前方案包是正在使用的方案。是否立即重新部署，让更改生效？", "重新部署", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            ToolResult deploy = SchemeDialogKit.DeployWithWait(this);
            MessageBox.Show(this, deploy.Ok ? "部署完成，配置已生效。" : deploy.ToMessage(), "重新部署", MessageBoxButtons.OK, deploy.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
        }

        private void RestoreSelected()
        {
            SchemeBackup b = Selected();
            if (b == null) return;
            DialogResult answer = MessageBox.Show(this,
                "恢复备份「" + b.Name + "」？\r\n\r\n当前状态会先自动备份一次，然后用该备份覆盖方案目录中的同名文件；备份里没有的新文件不会删除。\r\n\r\n继续？",
                "恢复备份", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
            string before = null;
            string error = null;
            Cursor previous = Cursor; Cursor = Cursors.WaitCursor;
            try { Application.DoEvents(); before = SchemeBackups.Restore(packageDir, b.Dir); }
            catch (Exception ex) { error = ex.Message; }
            finally { Cursor = previous; }
            if (error != null) { MessageBox.Show(this, "恢复失败：" + error, "恢复备份", MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
            RefreshList();
            MessageBox.Show(this, "已恢复备份「" + b.Name + "」。\r\n恢复前的自动备份：" + (before == null ? "无" : Path.GetFileName(before)), "恢复备份", MessageBoxButtons.OK, MessageBoxIcon.Information);
            AskRedeploy();
        }

        private void DeleteSelected()
        {
            SchemeBackup b = Selected();
            if (b == null) return;
            DialogResult answer = MessageBox.Show(this, "删除备份「" + b.Name + "」？此操作不可撤销。", "删除备份", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
            try { SchemeBackups.Delete(packageDir, b.Dir); }
            catch (Exception ex) { MessageBox.Show(this, "删除失败：" + ex.Message, "删除备份", MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
            RefreshList();
        }

        private void CleanupAllBackups()
        {
            if (backups.Count == 0)
            {
                MessageBox.Show(this, "没有可清理的备份。", "清理备份", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            int before = backups.Count;
            DialogResult answer = MessageBox.Show(this, "删除方案目录中的全部 " + before + " 个备份（含体检修复备份）？此操作不可撤销。",
                "清理备份", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
            int removed = 0;
            Cursor previous = Cursor; Cursor = Cursors.WaitCursor;
            try { Application.DoEvents(); removed = SchemeBackups.CleanupAll(packageDir); }
            catch (Exception ex) { Cursor = previous; MessageBox.Show(this, "清理失败：" + ex.Message, "清理备份", MessageBoxButtons.OK, MessageBoxIcon.Error); RefreshList(); return; }
            finally { Cursor = previous; }
            RefreshList();
            string text = removed == before
                ? "已删除 " + removed + " 个备份。"
                : "已删除 " + removed + " 个备份，" + (before - removed) + " 个未能删除（可能正被占用），请查看列表。";
            MessageBox.Show(this, text, "清理备份", MessageBoxButtons.OK, removed == before ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
    }

    /// <summary>方案包的同步历史记录（只读）。</summary>
    public sealed class HistoryDialog : Form
    {
        public HistoryDialog(string packageDir)
        {
            Text = "历史记录 · " + Path.GetFileName(packageDir);
            ClientSize = new Size(820, 560);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            Font = new Font("Microsoft YaHei UI", 9f);

            TextBox txt = new TextBox();
            txt.Location = new Point(18, 16); txt.Size = new Size(784, 470);
            txt.Multiline = true; txt.ReadOnly = true; txt.ScrollBars = ScrollBars.Vertical; txt.BackColor = SystemColors.Window;
            Controls.Add(txt);
            Button close = new Button();
            close.Text = "关闭"; close.Location = new Point(704, 500); close.Size = new Size(98, 34); close.DialogResult = DialogResult.Cancel;
            Controls.Add(close);
            CancelButton = close;
            close.Click += delegate { Close(); };

            List<SchemeHistoryRecord> records = SchemeStore.ReadHistory(packageDir);
            StringBuilder sb = new StringBuilder();
            if (records.Count == 0) sb.AppendLine("这个方案包还没有由方案工具写入的记录。通过「方案工具」安装或更新后会在这里留下历史。");
            foreach (SchemeHistoryRecord r in records)
            {
                sb.AppendLine(r.Time + "　" + r.Label);
                string mode = r.Mode == "incremental" ? "增量更新" : (r.Mode == "overwrite" ? "覆盖安装" : (r.Mode.Length > 0 ? r.Mode : "未知方式"));
                string disp = r.Disposition == "backup" ? "，覆盖前已备份" : (r.Disposition == "direct" ? "，直接覆盖" : (r.Disposition == "clear" ? "，清空后写入" : ""));
                sb.AppendLine("    方式：" + mode + disp + "　写入 " + r.Written + " 个（新增 " + r.Added + " / 修改 " + r.Modified + "）　删除 " + r.Deleted + "　失败 " + r.Failures);
                sb.AppendLine("    数据量：" + DataStore.FormatBytes(r.Bytes) + (string.IsNullOrEmpty(r.Commit) ? "" : "　提交：" + r.Commit) + (string.IsNullOrEmpty(r.BackupName) ? "" : "　备份：" + r.BackupName));
                sb.AppendLine();
            }
            txt.Text = sb.ToString();
            txt.SelectionLength = 0;
        }
    }

    /// <summary>添加自定义的 GitHub / Gitee 仓库作为方案源。</summary>
    public sealed class CustomSourceDialog : Form
    {
        private readonly MainForm ownerForm;
        private readonly TextBox txtRepo = new TextBox();
        private readonly TextBox txtBranch = new TextBox();
        private readonly TextBox txtRoot = new TextBox();
        private readonly TextBox txtName = new TextBox();
        private readonly Button btnOk = new Button();
        private readonly Button btnCancel = new Button();
        private bool busy;

        public CustomSourceDialog(MainForm form, object unused)
        {
            ownerForm = form;
            Text = "添加自定义来源";
            ClientSize = new Size(660, 400);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            Font = new Font("Microsoft YaHei UI", 9f);

            Controls.Add(new Label { Text = "仓库地址（owner/repo 或完整网址）", Location = new Point(18, 14), AutoSize = true });
            txtRepo.Location = new Point(18, 36); txtRepo.Size = new Size(624, 24);
            Controls.Add(txtRepo);
            Controls.Add(new Label
            {
                Text = "例如 owner/repo、https://github.com/owner/repo 或 https://gitee.com/owner/repo；会自动识别 GitHub / Gitee。",
                Location = new Point(18, 64), Size = new Size(624, 18), ForeColor = SystemColors.GrayText
            });
            Controls.Add(new Label { Text = "分支（留空自动使用默认分支）", Location = new Point(18, 92), AutoSize = true });
            txtBranch.Location = new Point(18, 114); txtBranch.Size = new Size(260, 24);
            Controls.Add(txtBranch);
            Controls.Add(new Label { Text = "子目录（留空自动探测）", Location = new Point(292, 92), AutoSize = true });
            txtRoot.Location = new Point(292, 114); txtRoot.Size = new Size(350, 24);
            Controls.Add(txtRoot);
            Controls.Add(new Label { Text = "显示名称（可选）", Location = new Point(18, 146), AutoSize = true });
            txtName.Location = new Point(18, 168); txtName.Size = new Size(260, 24);
            Controls.Add(txtName);

            Controls.Add(new Label
            {
                Text = "保存后会在「自定义来源」中列出，点击“安装…”时先读取仓库文件清单并预览；词库只在确认安装后才下载。\r\n“从旧 Rime 迁移…”可用于导入已经有配置的本地目录。",
                Location = new Point(18, 204), Size = new Size(624, 44), ForeColor = SystemColors.GrayText
            });

            btnOk.Text = "保存来源"; btnOk.Location = new Point(418, 346); btnOk.Size = new Size(110, 34);
            btnCancel.Text = "取消"; btnCancel.Location = new Point(536, 346); btnCancel.Size = new Size(106, 34); btnCancel.DialogResult = DialogResult.Cancel;
            Controls.Add(btnOk); Controls.Add(btnCancel);
            AcceptButton = btnOk; CancelButton = btnCancel;
            btnOk.Click += delegate { SaveSource(); };
            btnCancel.Click += delegate { Close(); };
            Shown += delegate { txtRepo.Focus(); };
        }

        private void SetBusy(bool value)
        {
            busy = value;
            txtRepo.Enabled = !value; txtBranch.Enabled = !value; txtRoot.Enabled = !value; txtName.Enabled = !value;
            btnOk.Enabled = !value; btnCancel.Enabled = !value;
            Cursor = value ? Cursors.WaitCursor : Cursors.Default;
        }

        private void SaveSource()
        {
            if (busy) return;
            string raw = txtRepo.Text.Trim();
            if (raw.Length == 0) { MessageBox.Show(this, "请输入仓库地址或 owner/repo。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); txtRepo.Focus(); return; }
            string host = SchemeClient.DetectHost(raw);
            string repo = SchemeClient.NormalizeRepo(raw);
            if (repo == null) { MessageBox.Show(this, "无法识别仓库地址，应为 owner/repo 形式。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); txtRepo.Focus(); return; }

            string branch = txtBranch.Text.Trim();
            string root = txtRoot.Text.Trim().Replace('\\', '/').Trim('/');
            string name = txtName.Text.Trim();
            string error = null;
            RepoProbeResult probe = null;
            string displayName = null;
            SetBusy(true);
            try
            {
                Application.DoEvents();
                SchemeClient client = new SchemeClient();
                probe = client.ProbeRepo(host, repo);
                if (branch.Length == 0) branch = probe.DefaultBranch;
                if (root.Length == 0 && probe.Candidates.Count > 0)
                {
                    RepoProbeCandidate chosen = probe.Candidates[0];
                    foreach (RepoProbeCandidate c in probe.Candidates) if (c.HasDefault) { chosen = c; break; }
                    root = chosen.Root;
                }
                RepoProbeCandidate candidate = null;
                foreach (RepoProbeCandidate c in probe.Candidates) if (string.Equals(c.Root, root, StringComparison.OrdinalIgnoreCase)) { candidate = c; break; }
                if (displayName == null) displayName = name.Length > 0 ? name : (repo.Contains("/") ? repo.Substring(repo.LastIndexOf('/') + 1) : repo);
                if (probe.Candidates.Count == 0) error = "仓库中没有找到任何 *.schema.yaml 方案定义。请确认这是 Rime 方案仓库，或在“子目录”中填写正确位置。";
                else if (candidate == null && root.Length > 0) error = "在仓库分支 " + branch + " 中没有找到子目录 " + root + " 下的 *.schema.yaml。请检查子目录或留空自动探测。";

                if (error == null)
                {
                    List<CustomSource> sources = SchemeStore.ReadSources();
                    CustomSource source = new CustomSource();
                    source.Host = host; source.Repo = repo; source.Branch = branch; source.Root = root ?? "";
                    source.Name = displayName;
                    string baseId = "custom-" + DataStore.SanitizeId(displayName).ToLowerInvariant();
                    string id = baseId;
                    int suffix = 2;
                    HashSet<string> taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (SchemeCatalogEntry builtin in SchemeCatalog.Bundled()) taken.Add(builtin.Id);
                    foreach (CustomSource s in sources) taken.Add(s.Id);
                    while (taken.Contains(id)) id = baseId + "-" + (suffix++);
                    source.Id = id;
                    source.SynthesizeDefault = candidate != null && !candidate.HasDefault && candidate.SchemaIds.Count > 0;
                    if (source.SynthesizeDefault) source.SchemaList = new List<string>(candidate.SchemaIds);
                    source.Note = SchemeClient.HostName(host) + " · " + repo + (string.IsNullOrEmpty(root) ? "" : " / " + root) + "　·　" + (probe.Candidates.Count > 1 ? "仓库内有 " + probe.Candidates.Count + " 个方案目录，已选最浅的" : "单个方案目录");
                    if (candidate != null && !candidate.HasDefault) source.Note += "　·　缺少 default.yaml，安装后需自行补充";
                    sources.Add(source);
                    if (!SchemeStore.WriteSources(sources)) error = "写入自定义来源列表失败，请检查数据根是否可写：" + DataStore.Root;
                }
            }
            catch (Exception ex) { error = ex.Message; }
            finally { SetBusy(false); }

            if (error != null)
            {
                string detail = error;
                if (probe == null) detail += "\r\n\r\n请检查网络连接，确认仓库存在且为公开仓库。";
                MessageBox.Show(this, detail, "添加自定义来源", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
