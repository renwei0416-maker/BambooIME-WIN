using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// 模态的“管理来源”页。只在这里添加/移出/导入；主工作区不再平铺所有来源卡片。
    /// </summary>
    public sealed class SchemeSourceManagerDialog : Form
    {
        private readonly MainForm ownerForm;
        private readonly Palette p;
        private readonly ListView list = new ListView();
        private readonly Label lblStatus = new Label();
        private readonly Button btnAdd = new Button();
        private readonly Button btnRemove = new Button();
        private readonly Button btnImport = new Button();
        private readonly Button btnLegacy = new Button();
        private readonly Button btnOpenRoot = new Button();
        private readonly Button btnClose = new Button();
        private readonly List<WorkspaceSourceOption> options = new List<WorkspaceSourceOption>();
        public bool Changed;

        public SchemeSourceManagerDialog(MainForm form)
        {
            ownerForm = form;
            p = form != null && form.P != null ? form.P : Palette.Load("", false);
            Text = "管理方案来源";
            ClientSize = new Size(780, 552);
            MinimumSize = new Size(660, 440);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            Font = new Font("Microsoft YaHei UI", 9f);
            BackColor = p.Bg;
            ForeColor = p.Text;

            Label title = new Label { Text = "方案来源", Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold), ForeColor = p.Text, AutoSize = true, Location = new Point(18, 16) };
            Controls.Add(title);
            Label sub = new Label
            {
                Text = "内置来源始终可用；自定义来源可在此添加或移除。导入的本地方案请在顶部「选择方案」中选用。",
                ForeColor = p.Muted, AutoEllipsis = true, Location = new Point(18, 48), Size = new Size(740, 20), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            Controls.Add(sub);

            list.View = View.Details; list.FullRowSelect = true; list.HeaderStyle = ColumnHeaderStyle.Nonclickable; list.MultiSelect = false;
            list.HideSelection = false; list.Location = new Point(18, 78); list.Size = new Size(744, 346);
            list.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            list.BackColor = p.Surface; list.ForeColor = p.Text; list.BorderStyle = BorderStyle.FixedSingle;
            list.Columns.Add("名称", 190); list.Columns.Add("来源", 68); list.Columns.Add("站点 / 仓库", 310); list.Columns.Add("Release", 90);
            list.SelectedIndexChanged += delegate { UpdateButtons(); };
            Controls.Add(list);

            lblStatus.AutoEllipsis = true; lblStatus.ForeColor = p.Muted; lblStatus.Location = new Point(18, 432); lblStatus.Size = new Size(744, 20);
            lblStatus.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(lblStatus);

            int left = 18;
            SetupButton(btnAdd, "添加自定义来源…", 150); btnAdd.Location = new Point(left, 464); left += 160;
            SetupButton(btnRemove, "移出自定义来源", 138); btnRemove.Location = new Point(left, 464); left += 148;
            SetupButton(btnImport, "导入方案 zip / 文件夹…", 185); btnImport.Location = new Point(left, 464); left += 194;
            SetupButton(btnLegacy, "从旧 Rime 迁移…", 130); btnLegacy.Location = new Point(left, 464); left += 139;
            SetupButton(btnOpenRoot, "打开数据根目录", 96); btnOpenRoot.Location = new Point(left, 464);
            SetupButton(btnClose, "完成", 88); btnClose.Location = new Point(674, 504); btnClose.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            btnClose.BackColor = p.ButtonBg; btnClose.ForeColor = p.ButtonText; btnClose.FlatAppearance.BorderSize = 0;
            btnClose.FlatAppearance.MouseOverBackColor = p.ButtonHover; btnClose.FlatAppearance.MouseDownBackColor = p.ButtonPressed;
            foreach (Button b in new Button[] { btnAdd, btnRemove, btnImport, btnLegacy, btnOpenRoot })
            { b.Anchor = AnchorStyles.Bottom | AnchorStyles.Left; Controls.Add(b); }
            Controls.Add(btnClose);
            AcceptButton = btnClose; CancelButton = btnClose;

            btnAdd.Click += delegate { AddCustom(); };
            btnRemove.Click += delegate { RemoveCustom(); };
            btnImport.Click += delegate { RunImport(false); };
            btnLegacy.Click += delegate { RunImport(true); };
            btnOpenRoot.Click += delegate { OpenRoot(); };
            btnClose.Click += delegate { Close(); };
            RefreshSources(null);
        }

        private void SetupButton(Button b, string text, int width)
        {
            b.Text = text; b.Size = new Size(width, 32); b.FlatStyle = FlatStyle.Flat; b.BackColor = p.Surface; b.ForeColor = p.Text;
            b.FlatAppearance.BorderColor = p.Border; b.UseVisualStyleBackColor = false; b.Cursor = Cursors.Hand;
        }

        public static List<WorkspaceSourceOption> LoadSources()
        {
            List<WorkspaceSourceOption> result = new List<WorkspaceSourceOption>();
            try
            {
                foreach (SchemeCatalogEntry e in SchemeCatalog.Bundled())
                    if (e != null && !string.IsNullOrEmpty(e.Id)) result.Add(WorkspaceSourceOption.FromCatalog(e));
            }
            catch { }
            try
            {
                foreach (CustomSource s in SchemeStore.ReadSources())
                {
                    if (s == null || string.IsNullOrEmpty(s.Id)) continue;
                    WorkspaceSourceOption option = WorkspaceSourceOption.FromCustom(s);
                    bool duplicate = false;
                    foreach (WorkspaceSourceOption existing in result)
                        if (string.Equals(existing.Id, option.Id, StringComparison.OrdinalIgnoreCase)) { duplicate = true; break; }
                    if (!duplicate) result.Add(option);
                }
            }
            catch { }
            return result;
        }

        public void RefreshSources(string selectId)
        {
            options.Clear(); options.AddRange(LoadSources());
            list.BeginUpdate(); list.Items.Clear();
            int selectIndex = -1;
            for (int i = 0; i < options.Count; i++)
            {
                WorkspaceSourceOption o = options[i];
                ListViewItem item = new ListViewItem(string.IsNullOrEmpty(o.Name) ? o.Id : o.Name);
                item.SubItems.Add(o.IsCustom ? "自定义" : "内置");
                item.SubItems.Add((string.IsNullOrEmpty(o.Host) ? "?" : o.Host) + " / " + o.Repo);
                item.SubItems.Add(o.ReleaseSupported ? "可用" : "不支持");
                item.Tag = o;
                list.Items.Add(item);
                if (!string.IsNullOrEmpty(selectId) && string.Equals(o.Id, selectId, StringComparison.OrdinalIgnoreCase)) selectIndex = i;
            }
            list.EndUpdate();
            if (selectIndex >= 0) { list.Items[selectIndex].Selected = true; list.Items[selectIndex].Focused = true; list.EnsureVisible(selectIndex); }
            lblStatus.Text = "共 " + options.Count + " 个来源；自定义 " + CountCustom() + " 个。双击自定义来源不会编辑它，请移除后重新添加。";
            UpdateButtons();
        }

        private int CountCustom()
        {
            int count = 0;
            foreach (WorkspaceSourceOption o in options) if (o.IsCustom) count++;
            return count;
        }

        private WorkspaceSourceOption Selected
        {
            get { return list.SelectedItems.Count == 1 ? list.SelectedItems[0].Tag as WorkspaceSourceOption : null; }
        }

        private void UpdateButtons()
        {
            WorkspaceSourceOption s = Selected;
            btnRemove.Enabled = s != null && s.IsCustom;
            btnRemove.ForeColor = btnRemove.Enabled ? p.Text : p.Muted;
        }

        private void AddCustom()
        {
            using (CustomSourceDialog dialog = new CustomSourceDialog(ownerForm, null))
            {
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    Changed = true;
                    RefreshSources(null);
                }
            }
        }

        private void RemoveCustom()
        {
            WorkspaceSourceOption s = Selected;
            if (s == null || !s.IsCustom) return;
            if (MessageBox.Show(this, "移出自定义来源「" + s.Name + "」？\r\n\r\n只会删除来源记录，不会删除已安装到目录里的方案文件。", "移出方案来源",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            List<CustomSource> sources = SchemeStore.ReadSources();
            List<CustomSource> kept = new List<CustomSource>();
            bool removed = false;
            foreach (CustomSource item in sources)
            {
                if (string.Equals(item.Id, s.Id, StringComparison.OrdinalIgnoreCase)) { removed = true; continue; }
                kept.Add(item);
            }
            if (!removed) { RefreshSources(null); return; }
            if (!SchemeStore.WriteSources(kept))
            {
                MessageBox.Show(this, "写入自定义来源列表失败，请检查数据根是否可写：\r\n" + DataStore.Root, "移出失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Changed = true;
            RefreshSources(null);
        }

        private void RunImport(bool legacy)
        {
            try { ImportActions.ImportFromDialog(ownerForm, legacy); Changed = true; }
            catch (Exception ex) { MessageBox.Show(this, "导入失败：" + ex.Message, "导入方案", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            RefreshSources(null);
        }

        private void OpenRoot()
        {
            try
            {
                Directory.CreateDirectory(DataStore.Root);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + DataStore.Root + "\"") { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(this, "无法打开数据根目录：" + ex.Message, "打开数据根目录", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
    }

    /// <summary>模态的 Release 版本/资产选择器：先列出并筛选，可在下方查看说明；不在此下载。</summary>
    public sealed class SchemeReleaseBrowserDialog : Form
    {
        private readonly WorkspaceSourceOption source;
        private readonly Palette p;
        private readonly ComboBox cboVersion = new ComboBox();
        private readonly CheckBox chkOnlyUsable = new CheckBox();
        private readonly CheckBox chkZipOnly = new CheckBox();
        private readonly TextBox txtBody = new TextBox();
        private readonly ListView assetList = new ListView();
        private readonly Label lblStatus = new Label();
        private readonly Label lblAssetHint = new Label();
        private readonly Button btnOk = new Button();
        private readonly Button btnReload = new Button();
        private readonly Button btnCancel = new Button();
        private List<RemoteRelease> allReleases = new List<RemoteRelease>();
        private List<RemoteRelease> visibleReleases = new List<RemoteRelease>();
        private bool loading;
        private bool suppress;
        public RemoteRelease SelectedRelease;
        public RemoteReleaseAsset SelectedAsset;

        public SchemeReleaseBrowserDialog(WorkspaceSourceOption source)
        {
            this.source = source;
            Palette ownerPalette = null;
            Form owner = Form.ActiveForm;
            MainForm main = owner as MainForm;
            if (main != null) ownerPalette = main.P;
            p = ownerPalette ?? Palette.Load("", false);
            Text = "从 Release 加载版本";
            ClientSize = new Size(760, 590);
            MinimumSize = new Size(660, 480);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            Font = new Font("Microsoft YaHei UI", 9f);
            BackColor = p.Bg; ForeColor = p.Text;

            Label title = new Label
            {
                Text = "Release 版本  ·  " + (source == null ? "" : source.Name),
                Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold), ForeColor = p.Text, AutoEllipsis = true,
                Location = new Point(18, 16), Size = new Size(724, 28), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            Controls.Add(title);
            Label repo = new Label
            {
                Text = source == null ? "" : source.Host + " / " + source.Repo + "  ·  下载后先校验大小和 ZIP 结构，再挑取文件；不会直接覆盖目标目录。",
                ForeColor = p.Muted, AutoEllipsis = true, Location = new Point(18, 48), Size = new Size(724, 20), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            Controls.Add(repo);

            Label lv = new Label { Text = "版本", AutoSize = true, ForeColor = p.Muted, Location = new Point(18, 80) };
            Controls.Add(lv);
            cboVersion.DropDownStyle = ComboBoxStyle.DropDownList; cboVersion.Location = new Point(18, 104); cboVersion.Size = new Size(568, 26);
            cboVersion.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            cboVersion.SelectedIndexChanged += delegate { if (!suppress) PopulateSelectedRelease(); };
            Controls.Add(cboVersion);
            btnReload.Text = "刷新列表"; btnReload.Location = new Point(598, 101); btnReload.Size = new Size(144, 30);
            btnReload.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnReload.FlatStyle = FlatStyle.Flat; btnReload.BackColor = p.Surface; btnReload.ForeColor = p.Text; btnReload.FlatAppearance.BorderColor = p.Border; btnReload.UseVisualStyleBackColor = false;
            btnReload.Click += delegate { if (!loading) _ = LoadReleasesAsync(); };
            Controls.Add(btnReload);

            chkOnlyUsable.Text = "只显示含可用 ZIP 的版本"; chkOnlyUsable.AutoSize = true; chkOnlyUsable.ForeColor = p.Text;
            chkOnlyUsable.Location = new Point(18, 136); chkOnlyUsable.Checked = true;
            chkOnlyUsable.CheckedChanged += delegate { if (!suppress) ApplyVersionFilter(); };
            Controls.Add(chkOnlyUsable);
            chkZipOnly.Text = "资产只显示可用 ZIP"; chkZipOnly.AutoSize = true; chkZipOnly.ForeColor = p.Text;
            chkZipOnly.Location = new Point(240, 136); chkZipOnly.Checked = true;
            chkZipOnly.CheckedChanged += delegate { if (!suppress) PopulateAssets(); };
            Controls.Add(chkZipOnly);

            Label lb = new Label { Text = "版本说明", AutoSize = true, ForeColor = p.Muted, Location = new Point(18, 168) };
            Controls.Add(lb);
            txtBody.Multiline = true; txtBody.ReadOnly = true; txtBody.ScrollBars = ScrollBars.Vertical; txtBody.BackColor = p.Surface; txtBody.ForeColor = p.Text;
            txtBody.BorderStyle = BorderStyle.FixedSingle; txtBody.Location = new Point(18, 192); txtBody.Size = new Size(724, 136);
            txtBody.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(txtBody);

            Label la = new Label { Text = "版本资产（仅 ZIP 可被选择）", AutoSize = true, ForeColor = p.Muted, Location = new Point(18, 340) };
            Controls.Add(la);
            assetList.View = View.Details; assetList.FullRowSelect = true; assetList.MultiSelect = false; assetList.HideSelection = false;
            assetList.HeaderStyle = ColumnHeaderStyle.Nonclickable; assetList.Location = new Point(18, 364); assetList.Size = new Size(724, 132);
            assetList.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            assetList.BackColor = p.Surface; assetList.ForeColor = p.Text; assetList.BorderStyle = BorderStyle.FixedSingle;
            assetList.Columns.Add("资产名称", 390); assetList.Columns.Add("大小", 110); assetList.Columns.Add("是否可用", 180);
            assetList.SelectedIndexChanged += delegate { AssetSelectionChanged(); };
            assetList.DoubleClick += delegate { TryAccept(); };
            Controls.Add(assetList);

            lblAssetHint.AutoEllipsis = true; lblAssetHint.ForeColor = p.Muted; lblAssetHint.Location = new Point(18, 502);
            lblAssetHint.Size = new Size(724, 20); lblAssetHint.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            lblAssetHint.Text = "请选择版本和可用 ZIP 资产。";
            Controls.Add(lblAssetHint);

            lblStatus.AutoEllipsis = true; lblStatus.ForeColor = p.Text; lblStatus.Location = new Point(18, 524);
            lblStatus.Size = new Size(724, 20); lblStatus.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            lblStatus.Text = "尚未加载版本。";
            Controls.Add(lblStatus);

            StyleButton(btnCancel, "取消", 94); btnCancel.Location = new Point(648, 550); btnCancel.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            StyleButton(btnOk, "选择并下载…", 146); btnOk.Location = new Point(490, 550); btnOk.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            btnOk.BackColor = p.ButtonBg; btnOk.ForeColor = p.ButtonText; btnOk.FlatAppearance.BorderSize = 0;
            btnOk.FlatAppearance.MouseOverBackColor = p.ButtonHover; btnOk.FlatAppearance.MouseDownBackColor = p.ButtonPressed;
            btnOk.Click += delegate { TryAccept(); };
            btnCancel.DialogResult = DialogResult.Cancel;
            btnCancel.Click += delegate { Close(); };
            Controls.Add(btnCancel); Controls.Add(btnOk);
            AcceptButton = btnOk; CancelButton = btnCancel;

            string reason = SchemeReleaseService.UnsupportedReason(source);
            if (reason != null)
            {
                lblStatus.Text = reason;
                btnOk.Enabled = false; btnReload.Enabled = false; chkOnlyUsable.Enabled = false; chkZipOnly.Enabled = false;
            }
            Shown += delegate { if (reason == null) _ = LoadReleasesAsync(); else assetList.Enabled = false; };
        }

        private void StyleButton(Button b, string text, int width)
        {
            b.Text = text; b.Size = new Size(width, 30); b.FlatStyle = FlatStyle.Flat; b.BackColor = p.Surface; b.ForeColor = p.Text;
            b.FlatAppearance.BorderColor = p.Border; b.UseVisualStyleBackColor = false;
        }

        private async Task LoadReleasesAsync()
        {
            if (loading) return;
            loading = true; btnOk.Enabled = false; btnReload.Enabled = false; cboVersion.Enabled = false;
            lblStatus.Text = "正在读取 " + source.Host + " / " + source.Repo + " 的 Release 列表…";
            Cursor = Cursors.WaitCursor;
            try
            {
                List<RemoteRelease> loaded = await Task.Run(delegate { return SchemeReleaseService.LoadReleases(null, source, SchemeReleaseService.DefaultPerPage); });
                if (IsDisposed) return;
                allReleases = loaded ?? new List<RemoteRelease>();
                ApplyVersionFilter();
                int usableVersions = 0, usableAssets = 0;
                foreach (RemoteRelease r in allReleases)
                {
                    int n = SchemeReleaseService.UsableAssets(r).Count;
                    if (n > 0) usableVersions++;
                    usableAssets += n;
                }
                if (allReleases.Count == 0) lblStatus.Text = "该仓库没有已发布的 Release，请改用全量或增量拉取。";
                else if (usableAssets == 0) lblStatus.Text = "共 " + allReleases.Count + " 个版本，但没有大小已知且地址有效的 ZIP 资产，请改用全量或增量。";
                else lblStatus.Text = "已加载 " + allReleases.Count + " 个版本，" + usableVersions + " 个版本含可用 ZIP，共 " + usableAssets + " 个可用资产。";
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                allReleases = new List<RemoteRelease>(); ApplyVersionFilter();
                lblStatus.Text = "读取 Release 失败：" + FirstLine(ex.Message) + "  可点击「刷新列表」重试。";
            }
            finally
            {
                if (!IsDisposed)
                {
                    loading = false; Cursor = Cursors.Default; btnReload.Enabled = true; cboVersion.Enabled = true;
                    PopulateSelectedRelease();
                }
            }
        }

        private static string FirstLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string t = text.Replace("\r\n", "\n").Replace('\r', '\n');
            int index = t.IndexOf('\n');
            if (index > 0) t = t.Substring(0, index);
            return t.Length > 190 ? t.Substring(0, 190) + "…" : t;
        }

        private void ApplyVersionFilter()
        {
            RemoteRelease previous = cboVersion.SelectedItem as RemoteRelease;
            suppress = true;
            cboVersion.Items.Clear();
            visibleReleases = new List<RemoteRelease>();
            foreach (RemoteRelease r in allReleases)
            {
                if (chkOnlyUsable.Checked && SchemeReleaseService.UsableAssets(r).Count == 0) continue;
                visibleReleases.Add(r);
                cboVersion.Items.Add(new ReleaseItem(r));
            }
            cboVersion.Enabled = true;
            suppress = false;
            int select = visibleReleases.IndexOf(previous);
            if (select < 0 && visibleReleases.Count > 0) select = 0;
            if (select >= 0) cboVersion.SelectedIndex = select; else PopulateSelectedRelease();
        }

        private sealed class ReleaseItem
        {
            public readonly RemoteRelease Release;
            public ReleaseItem(RemoteRelease r) { Release = r; }
            public override string ToString() { return SchemeReleaseService.VersionLabel(Release); }
        }

        private RemoteRelease CurrentRelease
        {
            get
            {
                if (cboVersion.SelectedIndex < 0 || cboVersion.SelectedIndex >= visibleReleases.Count) return null;
                return visibleReleases[cboVersion.SelectedIndex];
            }
        }

        private void PopulateSelectedRelease()
        {
            RemoteRelease r = CurrentRelease;
            txtBody.Text = r == null ? (allReleases.Count == 0 && !loading ? "没有可显示的版本说明。" : "") : SchemeReleaseService.BodyOrPlaceholder(r);
            PopulateAssets();
        }

        private void PopulateAssets()
        {
            RemoteRelease r = CurrentRelease;
            suppress = true;
            assetList.BeginUpdate(); assetList.Items.Clear();
            if (r != null)
            {
                foreach (RemoteReleaseAsset a in r.Assets ?? new List<RemoteReleaseAsset>())
                {
                    bool ok = SchemeReleaseService.IsZipAsset(a);
                    if (chkZipOnly.Checked && !ok) continue;
                    string why;
                    if (ok) why = "可用 ZIP";
                    else if (!a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) why = "非 ZIP 资产";
                    else if (a.Size <= 0) why = "大小未知或为 0";
                    else why = "下载地址无效";
                    ListViewItem item = new ListViewItem(string.IsNullOrEmpty(a.Name) ? "（未命名资产）" : a.Name);
                    item.SubItems.Add(SchemeReleaseService.FormatSize(a.Size)); item.SubItems.Add(why);
                    item.Tag = a; item.ForeColor = ok ? p.Text : p.Muted;
                    assetList.Items.Add(item);
                }
            }
            assetList.EndUpdate();
            suppress = false;
            AssetSelectionChanged();
        }

        private RemoteReleaseAsset CurrentAsset
        {
            get { return assetList.SelectedItems.Count == 1 ? assetList.SelectedItems[0].Tag as RemoteReleaseAsset : null; }
        }

        private void AssetSelectionChanged()
        {
            RemoteReleaseAsset a = CurrentAsset;
            RemoteRelease r = CurrentRelease;
            bool ok = r != null && a != null && SchemeReleaseService.IsZipAsset(a);
            btnOk.Enabled = !loading && ok && SchemeReleaseService.UnsupportedReason(source) == null;
            if (r == null) lblAssetHint.Text = loading ? "正在加载…" : "没有可选版本；可调整筛选或点击「刷新列表」。";
            else if (assetList.Items.Count == 0) lblAssetHint.Text = chkZipOnly.Checked ? "该版本没有大小已知、地址有效的 ZIP 资产；取消勾选筛选可查看全部资产。" : "该版本没有列出任何资产。";
            else if (a == null) lblAssetHint.Text = "请在下表选择一个可用 ZIP 资产。";
            else if (ok) lblAssetHint.Text = "已选择 " + a.Name + "（" + SchemeReleaseService.FormatSize(a.Size) + "）。下载后还要校验大小和 ZIP 结构。";
            else lblAssetHint.Text = "该资产不可用：需要 .zip 文件名、http/https 下载地址及大于 0 的大小。";
        }

        private void TryAccept()
        {
            RemoteRelease r = CurrentRelease;
            RemoteReleaseAsset a = CurrentAsset;
            if (loading || r == null || a == null || !SchemeReleaseService.IsZipAsset(a)) return;
            if (SchemeReleaseService.UnsupportedReason(source) != null) return;
            SelectedRelease = r; SelectedAsset = a;
            DialogResult = DialogResult.OK; Close();
        }
    }
}
