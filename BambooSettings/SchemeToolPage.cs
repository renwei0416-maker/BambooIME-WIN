using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// 方案工具工作台：左侧是来源库（内置 / 自定义分组，可添加、编辑、移除来源）与当前目标的维护入口，
    /// 右侧是工作目录（从 BambooIME 数据根出发选择安装目标）、更新方式与变更预览。所有业务（差异检查、
    /// 暂存校验写入、Release ZIP、备份、体检、历史）沿用原有的 SchemeWorkspaceRules / SchemeApplier 流程。
    /// 页面自身不出现整页纵向滚动，滚动只发生在来源列表与差异列表中。
    /// </summary>
    public sealed class SchemeToolPage : BambooPage
    {
        private const int MaxContentWidth = 1280;
        private const string DefaultEmptyHint = "确认来源、安装目标与更新方式后，点击「检查变更」预览文件差异。";

        // ---- left column
        private readonly CardPanel cardSources;
        private readonly CardPanel cardMaintenance;
        private readonly Label lblSourcesTitle;
        private readonly Label lblSourceCount;
        private readonly SchemeRoundButton btnAddRepo;
        private readonly SchemeSourceList sourceList;
        private readonly SchemeRoundButton btnImport;
        private readonly SchemeRoundButton btnManageSources;
        private readonly Label lblMaintTitle;
        private readonly SchemeStatusLine lblMaintenanceStatus;
        private readonly SchemeRoundButton btnHealth;
        private readonly SchemeRoundButton btnBackup;
        private readonly SchemeRoundButton btnHistory;

        // ---- right column: work directory
        private readonly CardPanel cardWork;
        private readonly Label lblWorkTitle;
        private readonly SchemeRoundButton btnSelectFolder;
        private readonly SchemeElidedLabel lblTargetPath;
        private readonly SchemeRoundButton btnCopyPath;
        private readonly SchemeRoundButton btnRecent;
        private readonly SchemeRoundButton btnOpen;
        private readonly Label lblRoot;
        private readonly SchemeStatusLine lblTargetStatus;

        // ---- right column: run card
        private readonly CardPanel cardRun;
        private readonly Label lblSourceTitle;
        private readonly Label lblSourceInfo;
        private readonly SchemeBadge badgeKind;
        private readonly SchemeBadge badgeRelease;
        private readonly SchemeSegmented segMethod;
        private readonly ComboBox cboDisposition;
        private readonly SchemeRoundButton btnAction;
        private readonly Label lblMethodHint;
        private readonly Label lblDispositionHint;
        private readonly Label lblProgress;
        private readonly SchemeProgressBar bar;

        // ---- right column: results card
        private readonly CardPanel cardResults;
        private readonly Label lblResultsTitle;
        private readonly SchemeRoundButton btnSelectAll;
        private readonly SchemeRoundButton btnSelectEvery;
        private readonly SchemeRoundButton btnSelectNone;
        private readonly SchemeRoundButton btnInvert;
        private readonly Label lblResultSummary;
        private readonly Label lblResultHint;
        private readonly SchemeDiffList listRows;
        private readonly SchemeRoundButton btnRecheck;
        private readonly Label lblResultFooter;

        private readonly ToolTip tips = new ToolTip();

        private List<WorkspaceSourceOption> sources = new List<WorkspaceSourceOption>();
        private List<WorkspaceDiffRow> rows = new List<WorkspaceDiffRow>();
        private string target = "";
        private WorkspaceMethod method = WorkspaceMethod.Full;
        private bool suppress;
        private bool busy;
        private bool hasResults;

        private SchemeTreeResult checkedTree;
        private SyncPlan checkedPlan;
        private WorkspaceSourceOption checkedSource;
        private WorkspaceMethod checkedMethod;
        private string checkedTarget = "";
        private RemoteRelease checkedRelease;
        private RemoteReleaseAsset checkedAsset;
        private SchemeReleaseService.DownloadedRelease downloaded;
        private string emptyResultHint;

        public SchemeToolPage(MainForm form) : base(form)
        {
            Stack.Visible = false;
            AutoScroll = false;
            BackColor = P.Bg;
            ForeColor = P.Text;
            Font = new Font("Microsoft YaHei UI", 9f);
            DoubleBuffered = true;

            Font titleFont = SchemeUiKit.MakeFont(11.5f, true);
            Font subTitleFont = SchemeUiKit.MakeFont(10.5f, true);
            Font sourceTitleFont = SchemeUiKit.MakeFont(12.5f, true);

            // ---------------- left: sources card
            cardSources = NewCard();
            lblSourcesTitle = MakeLabel("方案来源", titleFont, P.Text);
            lblSourceCount = MakeLabel("", SchemeUiKit.MakeFont(8.4f, false), P.Muted);
            lblSourceCount.TextAlign = ContentAlignment.MiddleRight;
            btnAddRepo = MakeButton("添加自定义仓库", SchemeButtonKind.Soft, SchemeGlyph.Plus);
            btnAddRepo.Height = 36;
            btnAddRepo.Click += delegate { AddCustomSource(); };
            tips.SetToolTip(btnAddRepo, "添加 GitHub / Gitee 自定义方案仓库；保存后会自动刷新并选中新来源。");
            sourceList = new SchemeSourceList(P);
            sourceList.Tip = tips;
            sourceList.SelectionChanged += SourceSelectionChanged;
            sourceList.EditRequested += EditCustomSource;
            sourceList.RemoveRequested += RemoveCustomSource;
            btnImport = MakeLink("导入 / 迁移…");
            btnImport.Align = ContentAlignment.MiddleLeft;
            btnImport.PadX = 6;
            btnImport.Click += delegate { ManageSources(); };
            tips.SetToolTip(btnImport, "导入本地 zip / 文件夹，或从旧 Rime 迁移配置（打开来源管理）。");
            btnManageSources = MakeLink("管理来源…");
            btnManageSources.Align = ContentAlignment.MiddleLeft;
            btnManageSources.PadX = 6;
            btnManageSources.Click += delegate { ManageSources(); };
            tips.SetToolTip(btnManageSources, "管理来源：添加自定义 GitHub / Gitee 仓库、导入、迁移，或打开数据根目录。");
            Add(cardSources, lblSourcesTitle, lblSourceCount, btnAddRepo, sourceList, btnImport, btnManageSources);
            Controls.Add(cardSources);

            // ---------------- left: maintenance card
            cardMaintenance = NewCard();
            lblMaintTitle = MakeLabel("维护当前目标", subTitleFont, P.Text);
            lblMaintenanceStatus = new SchemeStatusLine(P);
            lblMaintenanceStatus.Set("当前安装目标尚未确定。", P.Muted, P.Muted);
            btnHealth = MakeButton("体检修复", SchemeButtonKind.Ghost, SchemeGlyph.None);
            btnHealth.PadX = 4;
            btnBackup = MakeButton("备份恢复", SchemeButtonKind.Ghost, SchemeGlyph.None);
            btnBackup.PadX = 4;
            btnHistory = MakeButton("历史记录", SchemeButtonKind.Ghost, SchemeGlyph.None);
            btnHistory.PadX = 4;
            btnHealth.Click += delegate { RunHealth(); };
            btnBackup.Click += delegate { RunBackup(); };
            btnHistory.Click += delegate { RunHistory(); };
            tips.SetToolTip(btnHealth, "打开体检与修复：检查当前安装目标中的方案配置。");
            tips.SetToolTip(btnBackup, "打开备份与恢复：查看或恢复当前安装目标的备份。");
            tips.SetToolTip(btnHistory, "打开历史记录：查看当前安装目标的方案同步历史。");
            Add(cardMaintenance, lblMaintTitle, lblMaintenanceStatus, btnHealth, btnBackup, btnHistory);
            Controls.Add(cardMaintenance);

            // ---------------- right: work directory card
            cardWork = NewCard();
            lblWorkTitle = MakeLabel("工作目录", titleFont, P.Text);
            btnSelectFolder = MakeButton("选择文件夹…", SchemeButtonKind.Primary, SchemeGlyph.Folder);
            btnSelectFolder.Height = 44;
            btnSelectFolder.Click += delegate { BrowseTarget(); };
            tips.SetToolTip(btnSelectFolder, "选择安装目标文件夹。从 BambooIME 数据根出发，只能选择数据根下的独立方案目录；\r\n默认安装目标是「数据根 / 方案 id」，不会直接写入数据根本身。");
            lblTargetPath = new SchemeElidedLabel(P);
            lblTargetPath.Placeholder = "尚未选择安装目标";
            lblTargetPath.Height = 30;
            lblTargetPath.Click += delegate { CopyTargetPath(); };
            btnCopyPath = MakeLink("复制路径");
            btnCopyPath.Click += delegate { CopyTargetPath(); };
            tips.SetToolTip(btnCopyPath, "复制安装目标的完整路径。");
            btnRecent = MakeLink("最近目录");
            btnRecent.Click += delegate { ShowRecentMenu(); };
            tips.SetToolTip(btnRecent, "选择最近使用过的安装目标目录。");
            btnOpen = MakeLink("打开目录");
            btnOpen.Click += delegate { OpenTargetFolder(); };
            tips.SetToolTip(btnOpen, "在资源管理器中打开安装目标目录。");
            lblRoot = MakeLabel("", SchemeUiKit.MakeFont(8.4f, false), P.Muted);
            lblRoot.Font = new Font(SchemeUiKit.MonoFamily, 8.4f, FontStyle.Regular);
            lblTargetStatus = new SchemeStatusLine(P);
            lblTargetStatus.Set("安装目标尚未确定。", P.Muted, P.Muted);
            Add(cardWork, lblWorkTitle, btnSelectFolder, lblTargetPath, btnCopyPath, btnRecent, btnOpen, lblRoot, lblTargetStatus);
            Controls.Add(cardWork);

            // ---------------- right: run card
            cardRun = NewCard();
            lblSourceTitle = MakeLabel("未选择方案来源", sourceTitleFont, P.Text);
            lblSourceInfo = MakeLabel("", SchemeUiKit.MakeFont(8.5f, false), P.Muted);
            badgeKind = new SchemeBadge(P);
            badgeRelease = new SchemeBadge(P);
            segMethod = new SchemeSegmented(P);
            segMethod.SetItems(new string[] { "全量", "增量", "Release" }, 0);
            segMethod.SelectedIndexChanged += MethodChanged;
            tips.SetToolTip(segMethod, "更新方式：全量比较远端与本地目录；增量基于同步清单只处理变化；Release 下载并校验 ZIP 资产后挑选文件。");
            cboDisposition = new ComboBox();
            cboDisposition.DropDownStyle = ComboBoxStyle.DropDownList;
            cboDisposition.DrawMode = DrawMode.OwnerDrawFixed;
            cboDisposition.FlatStyle = FlatStyle.Flat;
            cboDisposition.BackColor = P.Surface;
            cboDisposition.ForeColor = P.Text;
            cboDisposition.Font = SchemeUiKit.MakeFont(9f, false);
            cboDisposition.ItemHeight = 26;
            cboDisposition.IntegralHeight = false;
            cboDisposition.MaxDropDownItems = 3;
            cboDisposition.Items.Add("备份后覆盖（默认）");
            cboDisposition.Items.Add("直接覆盖");
            cboDisposition.Items.Add("清空后写入");
            cboDisposition.SelectedIndex = 0;
            cboDisposition.DrawItem += cboDisposition_DrawItem;
            cboDisposition.EnabledChanged += delegate { cboDisposition.Invalidate(); };
            tips.SetToolTip(cboDisposition, "非空目录的写入方式：备份后覆盖（默认）、直接覆盖或清空后写入；增量方式只写入所选改动。");
            btnAction = MakeButton("检查变更", SchemeButtonKind.Primary, SchemeGlyph.None);
            btnAction.Height = 36;
            btnAction.Click += delegate { PrimaryAction(); };
            tips.SetToolTip(btnAction, "检查远端与本地差异；检查完成后此按钮变为「开始拉取」。");
            lblMethodHint = MakeLabel("", SchemeUiKit.MakeFont(8.5f, false), P.Muted);
            lblDispositionHint = MakeLabel("", SchemeUiKit.MakeFont(8.5f, false), P.Muted);
            lblProgress = MakeLabel("", SchemeUiKit.MakeFont(8.6f, false), P.Muted);
            bar = new SchemeProgressBar(P);
            Add(cardRun, lblSourceTitle, lblSourceInfo, badgeKind, badgeRelease, segMethod, btnAction, cboDisposition, lblDispositionHint, lblMethodHint, lblProgress, bar);
            Controls.Add(cardRun);

            // ---------------- right: results card
            cardResults = NewCard();
            lblResultsTitle = MakeLabel("变更预览", titleFont, P.Text);
            btnSelectAll = MakeLink("推荐选择");
            btnSelectAll.Click += delegate { ApplyRecommendedSelection(); };
            btnSelectEvery = MakeLink("全选");
            btnSelectEvery.Click += delegate { SetAllChecks(delegate(WorkspaceDiffRow row) { return true; }); };
            btnSelectNone = MakeLink("全不选");
            btnSelectNone.Click += delegate { SetAllChecks(delegate(WorkspaceDiffRow row) { return false; }); };
            btnInvert = MakeLink("反选");
            btnInvert.Click += delegate { InvertSelection(); };
            tips.SetToolTip(btnSelectAll, "按推荐规则重新勾选：只勾选新增和修改的文件（跨所有目录）；未变化默认不选，仅本地不选。");
            tips.SetToolTip(btnSelectEvery, "勾选当前结果中所有可勾选的文件（包括未变化项和远端已删除项，跨所有目录）。");
            tips.SetToolTip(btnSelectNone, "取消勾选所有可选项。");
            tips.SetToolTip(btnInvert, "反选所有可勾选的文件。");
            lblResultSummary = MakeLabel("", SchemeUiKit.MakeFont(8.6f, true), P.Text);
            lblResultHint = MakeLabel("", SchemeUiKit.MakeFont(8.5f, false), P.Muted);
            listRows = new SchemeDiffList(P);
            listRows.Tip = tips;
            listRows.CheckedChanged += delegate { UpdateResultUi(); };
            btnRecheck = MakeButton("重新检查", SchemeButtonKind.Ghost, SchemeGlyph.None);
            btnRecheck.PadX = 6;
            btnRecheck.Click += delegate
            {
                if (busy) return;
                if (method == WorkspaceMethod.Release) LoadReleaseChoiceAndDownload();
                else InspectTree();
            };
            tips.SetToolTip(btnRecheck, "重新获取远端文件列表并比较（Release 会重新选择版本与资产）。");
            lblResultFooter = MakeLabel("写入前先暂存并逐文件校验；检查只读取本地目录，不会改动文件。", SchemeUiKit.MakeFont(8.2f, false), P.Muted);
            Add(cardResults, lblResultsTitle, btnSelectAll, btnSelectEvery, btnSelectNone, btnInvert, lblResultSummary, lblResultHint, listRows, btnRecheck, lblResultFooter);
            Controls.Add(cardResults);

            lblProgress.Text = "就绪：确认方案来源、安装目标与更新方式。";
            UpdateResultUi();
            RefreshSources();
        }

        // ================================================================== construction helpers

        private CardPanel NewCard()
        {
            CardPanel card = new CardPanel(P, 0);
            card.Radius = 12;
            card.BackColor = P.Bg;
            return card;
        }

        private static void Add(Control parent, params Control[] children)
        {
            foreach (Control child in children) parent.Controls.Add(child);
        }

        private Label MakeLabel(string text, Font font, Color color)
        {
            Label label = new Label();
            label.Text = text;
            label.AutoSize = false;
            label.AutoEllipsis = true;
            label.UseMnemonic = false;
            label.BackColor = P.Surface;
            label.ForeColor = color;
            label.Font = font;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.TabStop = false;
            return label;
        }

        private SchemeRoundButton MakeButton(string text, SchemeButtonKind kind, SchemeGlyph glyph)
        {
            SchemeRoundButton button = new SchemeRoundButton(P, text, kind, glyph);
            button.BackColor = P.Surface;
            button.Cursor = Cursors.Hand;
            return button;
        }

        private SchemeRoundButton MakeLink(string text)
        {
            SchemeRoundButton button = MakeButton(text, SchemeButtonKind.Link, SchemeGlyph.None);
            button.PadX = 7;
            button.Height = 26;
            return button;
        }

        private int LinkWidth(SchemeRoundButton button, int minimum)
        {
            int width = Math.Max(SchemeUiKit.MeasureText(button.Text ?? "", button.Font) + button.PadX * 2 + 4, button.NeededWidth());
            return Math.Max(minimum, width);
        }

        // ================================================================== layout

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutWorkbench();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            LayoutWorkbench();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) LayoutWorkbench();
        }

        private void LayoutWorkbench()
        {
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            if (w <= 0 || h <= 0) return;
            // OnResize 可能在构造函数字段赋值完成之前触发（例如设置 Font 时），此时直接跳过布局。
            if (cardSources == null || cardMaintenance == null || cardWork == null || cardRun == null || cardResults == null ||
                sourceList == null || listRows == null || segMethod == null || cboDisposition == null || bar == null ||
                lblTargetPath == null || lblTargetStatus == null || lblMaintenanceStatus == null ||
                lblSourcesTitle == null || lblSourceCount == null || btnAddRepo == null || btnImport == null || btnManageSources == null ||
                lblMaintTitle == null || btnHealth == null || btnBackup == null || btnHistory == null ||
                lblWorkTitle == null || btnSelectFolder == null || btnCopyPath == null || btnRecent == null || btnOpen == null ||
                lblRoot == null || lblSourceTitle == null || lblSourceInfo == null || badgeKind == null || badgeRelease == null ||
                cboDisposition == null || btnAction == null || lblMethodHint == null || lblDispositionHint == null || lblProgress == null ||
                lblResultsTitle == null || btnSelectAll == null || btnSelectEvery == null || btnSelectNone == null || btnInvert == null ||
                lblResultSummary == null || lblResultHint == null || btnRecheck == null || lblResultFooter == null) return;

            int pad = w < 760 ? 12 : 18;
            int contentW = Math.Min(MaxContentWidth, Math.Max(320, w - pad * 2));
            int x = Math.Max(pad, (w - contentW) / 2);
            int top = 12, bottom = 12, gap = 10;

            int leftW = (int)Math.Round(contentW * 0.32);
            if (leftW < 238) leftW = 238;
            if (leftW > 324) leftW = 324;
            int rightW = contentW - leftW - gap;
            if (rightW < 360)
            {
                rightW = 360;
                leftW = Math.Max(210, contentW - gap - rightW);
                rightW = Math.Max(260, contentW - leftW - gap);
            }
            int colH = Math.Max(300, h - top - bottom);
            int rightX = x + leftW + gap;
            int innerL = Math.Max(120, leftW - 32);
            int innerR = Math.Max(120, rightW - 36);

            // ---------------- left: sources
            int maintH = 110;
            int srcH = colH - maintH - gap;
            if (srcH < 190)
            {
                maintH = Math.Max(96, colH - gap - 190);
                srcH = colH - maintH - gap;
            }
            cardSources.SetBounds(x, top, leftW, srcH);
            lblSourcesTitle.SetBounds(16, 10, 96, 24);
            lblSourceCount.SetBounds(16 + 92, 11, Math.Max(30, innerL - 92), 22);
            btnAddRepo.SetBounds(16, 42, innerL, 36);
            int linksY = srcH - 38;
            int listTop = 86;
            sourceList.SetBounds(8, listTop, leftW - 16, Math.Max(40, linksY - listTop - 4));
            int wImport = Math.Max(80, Math.Max(SchemeUiKit.MeasureText(btnImport.Text, btnImport.Font) + btnImport.PadX * 2 + 4, btnImport.NeededWidth()));
            int wManage = Math.Max(80, Math.Max(SchemeUiKit.MeasureText(btnManageSources.Text, btnManageSources.Font) + btnManageSources.PadX * 2 + 4, btnManageSources.NeededWidth()));
            btnImport.SetBounds(11, linksY + 3, wImport, 28);
            btnManageSources.SetBounds(Math.Max(11 + wImport + 2, leftW - 11 - wManage), linksY + 3, wManage, 28);

            // ---------------- left: maintenance
            cardMaintenance.SetBounds(x, top + colH - maintH, leftW, maintH);
            lblMaintTitle.SetBounds(16, 10, innerL, 22);
            lblMaintenanceStatus.SetBounds(15, 34, innerL + 2, 20);
            int bw = Math.Max(48, (innerL - 12) / 3);
            int btTop = maintH - 48;
            btnHealth.SetBounds(16, btTop, bw, 34);
            btnBackup.SetBounds(16 + bw + 6, btTop, bw, 34);
            btnHistory.SetBounds(16 + 2 * (bw + 6), btTop, bw, 34);

            // ---------------- right: work directory
            int workH = 134;
            cardWork.SetBounds(rightX, top, rightW, workH);
            lblWorkTitle.SetBounds(18, 10, 120, 24);
            int rx = rightW - 14;
            int wOpen = LinkWidth(btnOpen, 48);
            int wRecent = LinkWidth(btnRecent, 48);
            int wCopy = LinkWidth(btnCopyPath, 48);
            btnOpen.SetBounds(rx - wOpen, 9, wOpen, 26);
            rx -= wOpen + 2;
            btnRecent.SetBounds(rx - wRecent, 9, wRecent, 26);
            rx -= wRecent + 2;
            btnCopyPath.SetBounds(rx - wCopy, 9, wCopy, 26);
            btnSelectFolder.SetBounds(18, 40, 156, 44);
            lblTargetPath.SetBounds(184, 47, Math.Max(80, rightW - 184 - 18), 30);
            lblRoot.SetBounds(18, 90, Math.Max(80, rightW - 36), 18);
            lblTargetStatus.SetBounds(17, 108, Math.Max(80, rightW - 34), 20);

            // ---------------- right: run card
            int runH = 178;
            int runY = top + workH + gap;
            cardRun.SetBounds(rightX, runY, rightW, runH);
            int segW = Math.Min(236, Math.Max(186, (int)(innerR * 0.46)));
            segMethod.SetBounds(18, 62, segW, 32);
            btnAction.SetBounds(rightW - 18 - 124, 60, 124, 36);
            cboDisposition.SetBounds(18, 102, 168, 28);
            lblDispositionHint.SetBounds(196, 103, Math.Max(60, rightW - 196 - 18), 26);
            lblMethodHint.SetBounds(18, 134, innerR, 18);
            lblProgress.SetBounds(18, 153, innerR, 18);
            bar.SetBounds(18, 172, innerR, 4);
            PlaceBadges();

            // ---------------- right: results
            int resY = runY + runH + gap;
            int resH = Math.Max(140, h - bottom - resY);
            cardResults.SetBounds(rightX, resY, rightW, resH);
            lblResultsTitle.SetBounds(18, 8, 140, 26);
            int lx = rightW - 14;
            int wInv = LinkWidth(btnInvert, 40);
            int wNone = LinkWidth(btnSelectNone, 44);
            int wEvery = LinkWidth(btnSelectEvery, 32);
            int wAll = LinkWidth(btnSelectAll, 56);
            btnInvert.SetBounds(lx - wInv, 7, wInv, 26);
            lx -= wInv + 2;
            btnSelectNone.SetBounds(lx - wNone, 7, wNone, 26);
            lx -= wNone + 2;
            btnSelectEvery.SetBounds(lx - wEvery, 7, wEvery, 26);
            lx -= wEvery + 2;
            btnSelectAll.SetBounds(lx - wAll, 7, wAll, 26);
            lblResultSummary.SetBounds(18, 36, innerR, 22);
            lblResultHint.SetBounds(18, 58, innerR, 18);
            int resListTop = 82;
            int footerH = 36;
            int resListH = Math.Max(28, resH - resListTop - footerH);
            listRows.SetBounds(8, resListTop, rightW - 16, resListH);
            btnRecheck.SetBounds(18, resH - 32, 92, 28);
            lblResultFooter.SetBounds(18 + 92 + 10, resH - 31, Math.Max(60, rightW - 124 - 18), 26);
        }

        private void PlaceBadges()
        {
            if (cardRun == null) return;
            int right = cardRun.ClientSize.Width - 18;
            int y = 14;
            if (badgeRelease.Visible)
            {
                badgeRelease.Location = new Point(right - badgeRelease.Width, y);
                right = badgeRelease.Left - 6;
            }
            if (badgeKind.Visible)
            {
                badgeKind.Location = new Point(right - badgeKind.Width, y);
                right = badgeKind.Left - 8;
            }
            int titleW = Math.Max(60, right - 18);
            lblSourceTitle.SetBounds(18, 10, titleW, 26);
            lblSourceInfo.SetBounds(18, 38, Math.Max(60, cardRun.ClientSize.Width - 36), 18);
        }

        // ================================================================== source / target / mode

        private WorkspaceSourceOption SelectedSource
        {
            get
            {
                string id = sourceList != null ? sourceList.SelectedId : null;
                if (string.IsNullOrEmpty(id)) return null;
                foreach (WorkspaceSourceOption option in sources)
                    if (string.Equals(option.Id, id, StringComparison.OrdinalIgnoreCase)) return option;
                return null;
            }
        }

        private void UpdateSourceCount()
        {
            int builtin = 0, custom = 0;
            foreach (WorkspaceSourceOption option in sources)
            {
                if (option.IsCustom) custom++;
                else builtin++;
            }
            lblSourceCount.Text = "内置 " + builtin + " · 自定义 " + custom;
            tips.SetToolTip(lblSourceCount, "内置来源 " + builtin + " 个，自定义来源 " + custom + " 个。");
        }

        /// <summary>
        /// Reloads the persisted source list. <paramref name="preferId"/> selects a specific source (used after
        /// adding / editing); <paramref name="selectDefaultTarget"/> forces the install target to the source's
        /// default directory under the data root (used only when a brand new source was added).
        /// </summary>
        private void RefreshSources(string preferId = null, bool selectDefaultTarget = false)
        {
            string previousId = SelectedSource != null ? SelectedSource.Id : null;
            ClearResultsAndRelease(null);
            sources = SchemeSourceManagerDialog.LoadSources();
            suppress = true;
            sourceList.SetSources(sources, preferId ?? previousId);
            suppress = false;

            WorkspaceSourceOption chosen = SelectedSource;
            if (chosen != null)
            {
                bool same = !selectDefaultTarget && previousId != null &&
                            string.Equals(chosen.Id, previousId, StringComparison.OrdinalIgnoreCase);
                if (!same || string.IsNullOrEmpty(target)) ApplyTargetValue(SchemeWorkspaceRules.DefaultTarget(chosen.Id));
                else ApplyTargetValue(target);
            }
            else if (string.IsNullOrEmpty(target))
            {
                ApplyTargetValue(DataStore.Root);
            }

            UpdateSourceCount();
            UpdateTargetSummary();
            UpdateAvailability();
            UpdateResultUi();
        }

        private void ApplyTargetValue(string path)
        {
            string normalized = (path ?? "").Trim();
            if (normalized.Length > 0)
            {
                try { normalized = Path.GetFullPath(normalized); } catch { }
            }
            target = normalized;
            lblTargetPath.Text = target;
            lblTargetPath.Invalidate();
            tips.SetToolTip(lblTargetPath, string.IsNullOrEmpty(target) ? "尚未选择安装目标" : target);
        }

        private void SetTarget(string path)
        {
            ClearResultsAndRelease(null);
            ApplyTargetValue(path);
            UpdateTargetSummary();
            UpdateAvailability();
            UpdateResultUi();
        }

        private void SourceSelectionChanged(object sender, EventArgs e)
        {
            if (suppress || busy) return;
            WorkspaceSourceOption src = SelectedSource;
            string newTarget = src == null ? DataStore.Root : SchemeWorkspaceRules.DefaultTarget(src.Id);
            ClearResultsAndRelease(null);
            ApplyTargetValue(newTarget);
            UpdateTargetSummary();
            UpdateAvailability();
            UpdateResultUi();
            SetProgress(src == null ? "未选择方案来源。" : "就绪：已选择「" + src.Name + "」，安装目标已切换到数据根下对应目录。");
        }

        private void MethodChanged(object sender, EventArgs e)
        {
            if (suppress || busy) return;
            int index = segMethod.SelectedIndex;
            if (index < 0) return;
            WorkspaceMethod candidate = index == 1 ? WorkspaceMethod.Incremental : (index == 2 ? WorkspaceMethod.Release : WorkspaceMethod.Full);
            if (method == candidate) return;
            method = candidate;
            ClearResultsAndRelease(null);
            UpdateAvailability();
            UpdateResultUi();
        }

        private void AddCustomSource()
        {
            if (busy) return;
            HashSet<string> before = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (CustomSource source in SchemeStore.ReadSources()) before.Add(source.Id);
            }
            catch { }
            using (CustomSourceDialog dialog = new CustomSourceDialog(Form, null))
            {
                if (dialog.ShowDialog(Form) != DialogResult.OK) return;
            }
            if (IsDisposed) return;
            string addedId = null;
            try
            {
                foreach (CustomSource source in SchemeStore.ReadSources())
                    if (!before.Contains(source.Id)) { addedId = source.Id; break; }
            }
            catch (Exception ex) { ShowWarning("读取来源列表失败", ex.Message); return; }
            if (addedId != null)
            {
                RefreshSources(addedId, true);
                WorkspaceSourceOption chosen = SelectedSource;
                SetProgress("已添加自定义仓库" + (chosen != null ? "「" + chosen.Name + "」" : "") + "；安装目标默认为数据根下的对应目录。");
            }
            else
            {
                RefreshSources();
                SetProgress("来源列表已刷新。");
            }
        }

        private void EditCustomSource(WorkspaceSourceOption option)
        {
            if (busy || option == null) return;
            CustomSource current = null;
            try
            {
                foreach (CustomSource source in SchemeStore.ReadSources())
                    if (string.Equals(source.Id, option.Id, StringComparison.OrdinalIgnoreCase)) { current = source; break; }
            }
            catch (Exception ex) { ShowWarning("读取来源列表失败", ex.Message); return; }
            if (current == null)
            {
                ShowWarning("来源已不存在", "这个自定义来源已不在列表中，来源列表将刷新。");
                RefreshSources();
                return;
            }
            string saved;
            using (SchemeSourceEditDialog dialog = new SchemeSourceEditDialog(P, current))
            {
                if (dialog.ShowDialog(Form) != DialogResult.OK) return;
                saved = dialog.SavedId;
            }
            if (IsDisposed) return;
            RefreshSources(string.IsNullOrEmpty(saved) ? current.Id : saved);
            WorkspaceSourceOption chosen = SelectedSource;
            SetProgress("已保存自定义来源" + (chosen != null ? "「" + chosen.Name + "」" : "") + "。");
        }

        private void RemoveCustomSource(WorkspaceSourceOption option)
        {
            if (busy || option == null) return;
            if (!Confirm("移除自定义来源",
                "将从自定义来源列表移除「" + option.Name + "」：\r\n" + option.Host + "/" + option.Repo +
                "\r\n\r\n只会移除来源记录，不会删除数据根下已经安装的方案文件。是否继续？")) return;
            try
            {
                List<CustomSource> list = SchemeStore.ReadSources();
                int removed = list.RemoveAll(delegate(CustomSource source) { return string.Equals(source.Id, option.Id, StringComparison.OrdinalIgnoreCase); });
                if (removed == 0) { RefreshSources(); return; }
                if (!SchemeStore.WriteSources(list))
                {
                    ShowWarning("无法移除来源", "写入自定义来源列表失败，请检查数据根是否可写：" + DataStore.Root);
                    return;
                }
            }
            catch (Exception ex) { ShowWarning("无法移除来源", ex.Message); return; }
            RefreshSources();
            SetProgress("已移除自定义来源「" + option.Name + "」。");
        }

        private void ManageSources()
        {
            if (busy) return;
            using (SchemeSourceManagerDialog dialog = new SchemeSourceManagerDialog(Form))
            {
                dialog.ShowDialog(Form);
            }
            if (IsDisposed) return;
            // 导入 / 旧 Rime 迁移成功后 ImportActions 已经调用了 RequestReload；若当前页已被替换，
            // 上面的 IsDisposed 会直接返回。仅在页面仍存活时刷新来源列表与目标状态。
            RefreshSources();
            SetProgress("来源列表已刷新。");
        }

        private void BrowseTarget()
        {
            if (busy) return;
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = "选择方案安装目标文件夹（从 BambooIME 数据根出发，写入数据根下的独立方案目录）";
                dialog.ShowNewFolderButton = true;
                dialog.SelectedPath = Directory.Exists(target) ? target : DataStore.Root;
                if (dialog.ShowDialog(Form) != DialogResult.OK) return;
                string chosen = dialog.SelectedPath;
                string error = SchemeWorkspaceRules.ValidateTarget(chosen);
                if (error != null)
                {
                    ShowWarning("不能使用该目标目录", error);
                    return;
                }
                SetTarget(chosen);
                SchemeWorkspacePrefs.RememberTarget(target);
                SetProgress("已选择安装目标；后续预览、拉取与维护都使用该文件夹。");
            }
        }

        private void CopyTargetPath()
        {
            if (busy) return;
            if (string.IsNullOrEmpty(target))
            {
                ShowWarning("没有可复制的路径", "请先选择方案来源或安装目标文件夹。");
                return;
            }
            try
            {
                Clipboard.SetText(target);
                SetProgress("已复制安装目标路径。");
            }
            catch (Exception ex) { ShowWarning("无法复制路径", ex.Message); }
        }

        private void ShowRecentMenu()
        {
            if (busy) return;
            List<string> recent = SchemeWorkspacePrefs.LoadRecentTargets();
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.BackColor = P.Surface;
            menu.ForeColor = P.Text;
            menu.ShowImageMargin = false;
            if (recent.Count == 0)
            {
                menu.Items.Add(new ToolStripMenuItem("暂无最近目录") { Enabled = false });
            }
            else
            {
                foreach (string dir in recent)
                {
                    string captured = dir;
                    ToolStripMenuItem item = new ToolStripMenuItem(Shorten(dir, 76).Replace("&", "&&"));
                    item.ToolTipText = dir;
                    item.Click += delegate
                    {
                        if (busy) return;
                        SetTarget(captured);
                        SetProgress("已切换到最近目录。");
                    };
                    menu.Items.Add(item);
                }
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("打开数据根目录", null, delegate { RimeBridge.OpenFolder(DataStore.Root); });
            }
            menu.Closed += delegate { menu.Dispose(); };
            menu.Show(btnRecent, new Point(0, btnRecent.Height));
        }

        private void OpenTargetFolder()
        {
            if (busy) return;
            string error = string.IsNullOrEmpty(target) ? "请选择安装目标目录。" : SchemeWorkspaceRules.ValidateTarget(target);
            if (error != null) { ShowWarning("无法打开目标目录", error); return; }
            if (!Directory.Exists(target))
            {
                if (!Confirm("目录尚不存在", "安装目标目录尚不存在：\r\n" + target + "\r\n\r\n是否现在创建并打开？"))
                    return;
                try { Directory.CreateDirectory(target); }
                catch (Exception ex) { ShowWarning("无法创建目录", ex.Message); return; }
            }
            try { RimeBridge.OpenFolder(target); }
            catch (Exception ex) { ShowWarning("无法打开目录", ex.Message); }
        }

        private void UpdateTargetSummary()
        {
            string rootText = "数据根  " + DataStore.Root;
            if (lblRoot.Text != rootText) lblRoot.Text = rootText;
            tips.SetToolTip(lblRoot, "BambooIME 数据根目录（来源记录、同步清单等都位于此目录之下）：\r\n" + DataStore.Root);

            string error = string.IsNullOrEmpty(target)
                ? "请先选择方案来源，或通过「选择文件夹…」选择安装目标。"
                : SchemeWorkspaceRules.ValidateTarget(target);
            if (error != null)
            {
                lblTargetStatus.Set("安装目标不可用：" + error, SchemeUiKit.Danger(P), SchemeUiKit.Danger(P));
                tips.SetToolTip(lblTargetStatus, error);
            }
            else
            {
                WorkspaceSourceOption src = SelectedSource;
                bool isDefault = src != null && string.Equals(target.TrimEnd('\\'), SchemeWorkspaceRules.DefaultTarget(src.Id).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
                string kind = isDefault ? "安装目标 · 默认（数据根 / 方案 id）" : "安装目标 · 自定义目录";
                string state;
                if (!Directory.Exists(target))
                    state = "目录尚不存在，首次拉取时创建。";
                else
                {
                    int files = SchemeWorkspaceRules.CountUserFiles(target);
                    if (files == 0) state = "目录为空，可直接写入。";
                    else
                    {
                        SchemeManifest manifest = SchemeStore.ReadManifest(target);
                        if (manifest == null) state = "已有 " + files + " 个文件，尚无同步清单；增量已禁用，请先全量拉取。";
                        else state = "已有 " + files + " 个文件；" + (string.IsNullOrEmpty(manifest.UpdatedAt) ? "已有同步清单。" : "上次同步 " + manifest.UpdatedAt + "。");
                    }
                }
                string text = kind + " · " + state;
                lblTargetStatus.Set(text, P.Accent, P.Text);
                tips.SetToolTip(lblTargetStatus, target + "\r\n" + text);
            }
            UpdateMaintenanceStatus();
        }

        private string IncrementalReason(WorkspaceSourceOption src, string targetError)
        {
            if (src == null) return "未选择方案来源。";
            if (targetError != null) return "安装目标不可用：" + targetError;
            return SchemeWorkspaceRules.IncrementalBlockReason(target);
        }

        private string ReleaseReason(WorkspaceSourceOption src)
        {
            return src == null ? "未选择方案来源。" : SchemeReleaseService.UnsupportedReason(src);
        }

        private void UpdateSourceInfo()
        {
            WorkspaceSourceOption src = SelectedSource;
            if (src == null)
            {
                lblSourceTitle.Text = "未选择方案来源";
                tips.SetToolTip(lblSourceTitle, lblSourceTitle.Text);
                badgeKind.Set("", P.Muted, P.SurfaceAlt);
                badgeRelease.Set("", P.Muted, P.SurfaceAlt);
                lblSourceInfo.Text = "暂无可用方案来源。点击「添加自定义仓库」或「管理来源…」添加 / 导入来源。";
                tips.SetToolTip(lblSourceInfo, lblSourceInfo.Text);
                PlaceBadges();
                return;
            }
            lblSourceTitle.Text = string.IsNullOrEmpty(src.Name) ? src.Id : src.Name;
            tips.SetToolTip(lblSourceTitle, lblSourceTitle.Text);
            badgeKind.Set(src.IsCustom ? "自定义" : "内置", P.Text, SchemeUiKit.Mix(P.SurfaceAlt, P.Border, 0.35));
            if (src.ReleaseSupported) badgeRelease.Set("Release 可用", P.Accent, SchemeUiKit.Mix(P.Selection, P.Accent, 0.10));
            else badgeRelease.Set("Release 不可用", P.Muted, P.SurfaceAlt);

            string text = (src.IsCustom ? "自定义来源" : "内置来源") + " · " + src.Host + "/" + src.Repo +
                          " · 分支 " + (string.IsNullOrEmpty(src.Branch) ? "（默认）" : src.Branch);
            string tip = text + "\r\n" + (src.ReleaseSupported ? "Release 可用（GitHub / Gitee ZIP 资产）" : "Release 不可用：" + SchemeReleaseService.UnsupportedReason(src));
            if (!string.IsNullOrEmpty(src.Note)) tip += "\r\n" + src.Note;
            lblSourceInfo.Text = text;
            tips.SetToolTip(lblSourceInfo, tip);
            tips.SetToolTip(badgeRelease, src.ReleaseSupported ? "可以从 Release 选择 ZIP 资产安装。" : "Release 不可用：" + SchemeReleaseService.UnsupportedReason(src));
            PlaceBadges();
        }

        private void UpdateAvailability()
        {
            WorkspaceSourceOption src = SelectedSource;
            string targetError = string.IsNullOrEmpty(target) ? "请选择安装目标目录。" : SchemeWorkspaceRules.ValidateTarget(target);
            string incReason = IncrementalReason(src, targetError);
            string relReason = ReleaseReason(src);

            if ((method == WorkspaceMethod.Incremental && incReason != null) || (method == WorkspaceMethod.Release && relReason != null))
            {
                method = WorkspaceMethod.Full;
                suppress = true;
                segMethod.SetSelectedIndexSilent(0);
                suppress = false;
                ClearResultsAndRelease(null);
            }
            else if (segMethod.SelectedIndex != (int)method)
            {
                suppress = true;
                segMethod.SetSelectedIndexSilent((int)method);
                suppress = false;
            }

            bool hasUserFiles = targetError == null && SchemeWorkspaceRules.HasUserFiles(target);

            sourceList.Enabled = !busy;
            btnAddRepo.Enabled = !busy;
            btnImport.Enabled = !busy;
            btnManageSources.Enabled = !busy;
            btnSelectFolder.Enabled = !busy;
            btnCopyPath.Enabled = !busy && !string.IsNullOrEmpty(target);
            btnRecent.Enabled = !busy;
            btnOpen.Enabled = !busy && targetError == null;

            segMethod.SetItemEnabled(0, src != null);
            segMethod.SetItemEnabled(1, src != null && incReason == null);
            segMethod.SetItemEnabled(2, src != null && relReason == null);
            segMethod.Enabled = !busy && src != null;
            cboDisposition.Enabled = !busy && src != null && targetError == null && hasUserFiles &&
                                     (method == WorkspaceMethod.Full || method == WorkspaceMethod.Release);

            UpdateSourceInfo();

            if (src == null)
                lblMethodHint.Text = "暂无可用来源：请添加自定义仓库或打开「管理来源…」导入。";
            else if (method == WorkspaceMethod.Incremental)
                lblMethodHint.Text = "增量：基于已有同步清单比较，只写入所选变化；仅本地文件不会被自动删除。";
            else if (method == WorkspaceMethod.Release)
                lblMethodHint.Text = "Release：从 GitHub / Gitee 选择 ZIP 资产，下载并校验后再挑选文件写入。";
            else if (targetError != null)
                lblMethodHint.Text = "安装目标不可用：" + targetError;
            else if (incReason != null)
                lblMethodHint.Text = "增量已禁用：安装目标尚无同步清单，请先执行一次全量拉取。";
            else
                lblMethodHint.Text = "全量：比较远端文件清单与本地目录；写入前按「写入方式」处理非空目录。";
            tips.SetToolTip(lblMethodHint, lblMethodHint.Text);
            tips.SetToolTip(lblSourceInfo, lblSourceInfo.Text + Environment.NewLine + lblMethodHint.Text);
            tips.SetToolTip(segMethod,
                (incReason == null ? "增量可用：按同步清单只处理变化。" : "增量不可用：" + incReason) + "\r\n" +
                (relReason == null ? "Release 可用：下载并校验 ZIP 资产后挑选文件。" : "Release 不可用：" + relReason) + "\r\n" +
                "全量：比较远端与本地目录全部文件。");

            if (method == WorkspaceMethod.Incremental)
                lblDispositionHint.Text = "增量只写入所选的新增 / 修改，不改变其他文件。";
            else if (targetError != null)
                lblDispositionHint.Text = "选择可用安装目标后设置。";
            else if (!Directory.Exists(target))
                lblDispositionHint.Text = "新目录：首次拉取时自动创建，无需覆盖。";
            else if (!hasUserFiles)
                lblDispositionHint.Text = "目录为空：将直接写入。";
            else
                lblDispositionHint.Text = "非空目录：默认先整目录备份，再覆盖写入。";
            tips.SetToolTip(lblDispositionHint, lblDispositionHint.Text);

            listRows.Enabled = !busy && hasResults;
            btnSelectAll.Enabled = btnSelectEvery.Enabled = btnSelectNone.Enabled = btnInvert.Enabled = btnRecheck.Enabled = !busy && hasResults;
            UpdateMaintenanceStatus();
            UpdateActionButton();
        }

        private void UpdateMaintenanceStatus()
        {
            string error = string.IsNullOrEmpty(target)
                ? "请选择安装目标目录。"
                : SchemeWorkspaceRules.ValidateTarget(target);
            if (error != null)
            {
                btnHealth.Enabled = btnBackup.Enabled = btnHistory.Enabled = false;
                lblMaintenanceStatus.Set("当前安装目标不可用。", P.Muted, P.Muted);
                tips.SetToolTip(lblMaintenanceStatus, error);
                return;
            }
            bool exists = Directory.Exists(target);
            int files = exists ? SchemeWorkspaceRules.CountUserFiles(target) : 0;
            int backups = exists ? SchemeBackups.List(target).Count : 0;
            int history = exists ? SchemeStore.ReadHistory(target).Count : 0;
            btnHealth.Enabled = !busy && exists && files > 0;
            btnBackup.Enabled = !busy && exists;
            btnHistory.Enabled = !busy && exists && history > 0;
            string text;
            if (!exists)
            {
                text = "尚未创建 · 首次拉取后可体检或备份";
                lblMaintenanceStatus.Set(text, P.Muted, P.Muted);
                tips.SetToolTip(lblMaintenanceStatus, "安装目标目录尚未创建；完成首次拉取后可体检修复、备份恢复或查看历史。" + Environment.NewLine + target);
                return;
            }
            SchemeManifest manifest = SchemeStore.ReadManifest(target);
            text = files + " 个文件 · 备份 " + backups + " · 历史 " + history + (manifest == null ? " · 未同步" : " · 已同步");
            lblMaintenanceStatus.Set(text, files > 0 ? P.Accent : P.Muted, P.Muted);
            string tip = "当前目录：" + files + " 个文件 · 备份 " + backups + " 份 · 历史 " + history + " 条 · " +
                         (manifest == null ? "尚无同步清单" : "已有同步清单") + Environment.NewLine + target;
            if (!busy && files == 0) tip += Environment.NewLine + "目录为空，体检暂不可用。";
            tips.SetToolTip(lblMaintenanceStatus, tip);
        }

        // ================================================================== primary action / results

        private void PrimaryAction()
        {
            if (busy) return;
            if (hasResults) ApplyCurrentResults();
            else if (method == WorkspaceMethod.Release) LoadReleaseChoiceAndDownload();
            else InspectTree();
        }

        private bool CanStartMethod(WorkspaceSourceOption src, string targetError)
        {
            if (src == null || targetError != null) return false;
            if (method == WorkspaceMethod.Full) return true;
            if (method == WorkspaceMethod.Incremental) return SchemeWorkspaceRules.IncrementalBlockReason(target) == null;
            if (method == WorkspaceMethod.Release) return SchemeReleaseService.UnsupportedReason(src) == null;
            return false;
        }

        private void UpdateActionButton()
        {
            if (btnAction == null) return;
            if (busy) { btnAction.Enabled = false; return; }
            WorkspaceSourceOption src = SelectedSource;
            string targetError = string.IsNullOrEmpty(target) ? "请选择安装目标目录。" : SchemeWorkspaceRules.ValidateTarget(target);
            if (hasResults)
            {
                bool release = method == WorkspaceMethod.Release;
                btnAction.Text = release ? "开始写入" : "开始拉取";
                tips.SetToolTip(btnAction, release
                    ? "将已勾选的 Release 文件写入安装目标（先暂存并逐文件校验）。"
                    : "将已勾选的文件拉取并写入安装目标（先暂存并逐文件校验）。");
                bool canApply = SchemeWorkspaceRules.CanApply(method, rows);
                if (method == WorkspaceMethod.Release) canApply = canApply && downloaded != null;
                btnAction.Enabled = targetError == null && canApply;
            }
            else
            {
                btnAction.Text = method == WorkspaceMethod.Release ? "加载版本" : "检查变更";
                tips.SetToolTip(btnAction, method == WorkspaceMethod.Release
                    ? "选择 Release 版本与 ZIP 资产；下载并校验后会与目标目录逐文件比较差异，确认勾选后点击「开始写入」。"
                    : "检查远端与本地差异；检查完成后此按钮变为「开始拉取」。");
                btnAction.Enabled = CanStartMethod(src, targetError);
            }
        }

        private void ClearResultsAndRelease(string hint)
        {
            hasResults = false;
            rows = new List<WorkspaceDiffRow>();
            if (listRows != null)
            {
                listRows.Clear();
                listRows.SetEmpty("尚未检查变更", hint ?? DefaultEmptyHint);
            }
            checkedTree = null;
            checkedPlan = null;
            checkedSource = null;
            checkedRelease = null;
            checkedAsset = null;
            checkedTarget = "";
            if (downloaded != null)
            {
                SchemeReleaseService.CleanupRunDirectory(downloaded.RunDir);
                downloaded = null;
            }
            emptyResultHint = hint;
        }

        private void UpdateResultUi()
        {
            if (!hasResults)
            {
                lblResultSummary.Text = "尚未检查变更";
                tips.SetToolTip(lblResultSummary, lblResultSummary.Text);
                string hint = string.IsNullOrEmpty(emptyResultHint) ? DefaultEmptyHint : emptyResultHint;
                SetResultHint(hint);
                listRows.SetEmpty("尚未检查变更", hint);
            }
            else
            {
                WorkspaceSummary s = SchemeWorkspaceRules.Summarize(rows);

                lblResultSummary.Text = "新增 " + s.Added + " · 修改 " + s.Modified + " · 未变化 " + s.Unchanged + " · 仅本地 " + s.LocalOnly +
                                        " · 远端删除 " + s.RemoteDeleted + "   |   已选 " + s.Selected + "（写入 " + s.SelectedWrites + "，删除 " + s.SelectedDeletes +
                                        "，" + SchemeReleaseService.FormatSize(s.SelectedBytes) + "）";
                if (checkedMethod == WorkspaceMethod.Incremental)
                    SetResultHint(s.SelectedWrites > 0 ? "默认只选新增与修改；仅本地文件显示为灰色且永不自动删除。勾选远端已删除项可清理这些旧文件。" : "没有新增或修改：增量无需拉取。可切换到「全量」查看全部差异。");
                else if (checkedMethod == WorkspaceMethod.Release)
                    SetResultHint(s.SelectedWrites > 0 ? "已校验 ZIP 并暂存，且已与目标目录逐文件比较；可勾选未变化项强制重写，确认后点击「开始写入」。仅本地文件不会被删除。" : "未选择文件：请至少勾选一个要安装的项，或点击「推荐选择」只选新增与修改。");
                else
                    SetResultHint(s.SelectedWrites + s.SelectedDeletes > 0 ? "全量：可勾选未变化项重装；按需勾选远端已删除项清理；仅本地文件永不自动删除。" : "没有勾选可写入或可删除的项目。");
                tips.SetToolTip(lblResultSummary, lblResultSummary.Text);
                listRows.RefreshView();
            }
            UpdateActionButton();
        }

        private void SetResultHint(string text)
        {
            lblResultHint.Text = text ?? "";
            tips.SetToolTip(lblResultHint, lblResultHint.Text);
        }

        private void FillList()
        {
            listRows.SetRows(rows);
        }

        private void ApplyRecommendedSelection()
        {
            if (!hasResults || busy) return;
            SetAllChecks(delegate(WorkspaceDiffRow row) { return SchemeWorkspaceRules.DefaultChecked(method, row.State); });
        }

        private void SetAllChecks(Func<WorkspaceDiffRow, bool> choose)
        {
            if (!hasResults || busy) return;
            foreach (WorkspaceDiffRow row in rows)
                row.Checked = row.Selectable && choose(row);
            listRows.RefreshView();
            UpdateResultUi();
        }

        private void InvertSelection()
        {
            if (!hasResults || busy) return;
            foreach (WorkspaceDiffRow row in rows)
                row.Checked = row.Selectable && !row.Checked;
            listRows.RefreshView();
            UpdateResultUi();
        }

        private void SetBusy(bool value, string message)
        {
            busy = value;
            if (value)
            {
                bar.StartBusy();
                if (!string.IsNullOrEmpty(message)) SetProgress(message);
            }
            else
            {
                bar.SetIdle();
            }
            UpdateAvailability();
        }

        private void RunWait(Action action)
        {
            if (Form != null) RunBusy(Form, action);
            else action();
        }

        private void SetProgress(string message)
        {
            if (lblProgress == null) return;
            string text = message ?? "";
            if (lblProgress.Text != text) lblProgress.Text = text;
            lblProgress.ForeColor = busy ? P.Text : P.Muted;
            tips.SetToolTip(lblProgress, text);
        }

        private void SetProgressText(string message)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke((Action)delegate { if (!IsDisposed) SetProgressText(message); }); } catch { }
                return;
            }
            SetProgress(Shorten(message ?? "", 160));
        }

        private void InspectTree()
        {
            if (busy) return;
            WorkspaceSourceOption src = SelectedSource;
            if (src == null) { ShowWarning("未选择方案来源", "请先选择方案来源，或打开「管理来源…」添加来源。"); return; }
            string dir = target;
            string targetError = string.IsNullOrEmpty(dir) ? "请选择安装目标目录。" : SchemeWorkspaceRules.ValidateTarget(dir);
            if (targetError != null) { ShowWarning("无法检查目标目录", targetError); return; }
            WorkspaceMethod chosenMethod = method;

            ClearResultsAndRelease(null);
            UpdateResultUi();
            SchemeClient client = new SchemeClient();
            SchemeTreeResult tree = null;
            SyncPlan plan = null;
            List<WorkspaceDiffRow> built = null;
            string error = null;
            SetBusy(true, "正在连接 " + src.Host + "，读取远端文件列表…");
            try
            {
                RunWait(delegate
                {
                    try
                    {
                        tree = client.FetchTree(src.Host, src.Repo, src.Branch, src.Root, src.BuildFilter());
                        if (tree == null || tree.Snapshot == null || tree.Snapshot.Entries.Count == 0)
                        {
                            error = "远端仓库中没有找到符合方案包规则的文件（例如 *.yaml、*.txt、*.md）。请检查分支、子目录和过滤设置。";
                            return;
                        }
                        SchemeManifest prior = SchemeStore.ReadManifest(dir);
                        SchemeSnapshot local;
                        if (chosenMethod == WorkspaceMethod.Incremental)
                        {
                            if (prior == null) { error = SchemeWorkspaceRules.IncrementalNeedsFull; return; }
                            local = SchemeSnapshot.FromManifest(prior);
                        }
                        else
                        {
                            local = SchemeSnapshot.FromDirectory(dir, tree.Snapshot.Kind, src.BuildFilter(), null);
                        }
                        plan = SchemeSyncPlanner.Plan(tree.Snapshot, local);
                        built = SchemeWorkspaceRules.BuildRows(chosenMethod, tree, plan, prior, true);
                    }
                    catch (Exception ex)
                    {
                        error = ex.Message;
                    }
                });
            }
            catch (Exception ex) { error = ex.Message; }

            if (error != null)
            {
                SetBusy(false, null);
                SetProgress("检查未完成：" + Shorten(error, 100));
                ShowWarning("获取方案文件列表失败", error + "\r\n\r\n请检查网络连接与目标目录。GitHub 仓库可开启镜像加速后重试；Gitee 仓库请确认仓库地址与分支。");
                return;
            }
            if (built == null || built.Count == 0)
            {
                SetBusy(false, null);
                SetProgress("检查完成：没有可显示的文件。");
                ShowWarning("没有可比较的文件", "比较结果为空。请确认远端方案文件与本地目录的状态。");
                return;
            }

            checkedTree = tree;
            checkedPlan = plan;
            checkedSource = src;
            checkedMethod = chosenMethod;
            checkedTarget = dir;
            checkedRelease = null;
            checkedAsset = null;
            downloaded = null;
            rows = built;
            hasResults = true;
            emptyResultHint = null;
            FillList();
            SchemeWorkspacePrefs.RememberTarget(dir);
            SetBusy(false, null);
            WorkspaceSummary s = SchemeWorkspaceRules.Summarize(rows);
            SetProgress(chosenMethod == WorkspaceMethod.Incremental
                ? "检查完成：新增 " + s.Added + "，修改 " + s.Modified + "。"
                : "检查完成：新增 " + s.Added + "，修改 " + s.Modified + "，未变化 " + s.Unchanged + "，仅本地 " + s.LocalOnly + "，远端删除 " + s.RemoteDeleted + "。");
            UpdateTargetSummary();
            UpdateResultUi();
        }

        private void LoadReleaseChoiceAndDownload()
        {
            if (busy) return;
            WorkspaceSourceOption src = SelectedSource;
            string reason = ReleaseReason(src);
            if (reason != null) { ShowWarning("Release 暂不可用", reason); return; }
            string targetError = string.IsNullOrEmpty(target) ? "请选择安装目标目录。" : SchemeWorkspaceRules.ValidateTarget(target);
            if (targetError != null) { ShowWarning("无法使用目标目录", targetError); return; }

            RemoteRelease release = null;
            RemoteReleaseAsset asset = null;
            using (SchemeReleaseBrowserDialog dialog = new SchemeReleaseBrowserDialog(src))
            {
                if (dialog.ShowDialog(Form) != DialogResult.OK) return;
                release = dialog.SelectedRelease;
                asset = dialog.SelectedAsset;
            }
            if (release == null || asset == null) return;
            if (IsDisposed || busy) return;

            ClearResultsAndRelease(null);
            UpdateResultUi();
            SchemeClient client = new SchemeClient();
            SchemeReleaseService.DownloadedRelease result = null;
            List<WorkspaceDiffRow> built = null;
            string error = null;
            SetBusy(true, "正在下载 " + asset.Name + "（" + SchemeReleaseService.FormatSize(asset.Size) + "）…");
            try
            {
                RunWait(delegate
                {
                    try
                    {
                        result = SchemeReleaseService.DownloadRelease(client, src, release, asset,
                            delegate(string status) { SetProgressText(status); },
                            delegate(long received, long total) { SetProgressText("正在下载 " + asset.Name + "：" + SchemeReleaseService.FormatSize(received) + (total > 0 ? " / " + SchemeReleaseService.FormatSize(total) : "")); });
                        // 下载并校验通过后，与目标目录现有文件逐文件比较（新增 / 修改 / 未变化 / 仅本地）。
                        SchemeSnapshot local = SchemeSnapshot.FromDirectory(target, ShaKind.Sha256, result.Filter, null);
                        built = SchemeWorkspaceRules.BuildReleaseRows(result.Entries, local);
                    }
                    catch (Exception ex) { error = ex.Message; }
                });
            }
            catch (Exception ex) { error = ex.Message; }

            if (error != null || result == null || built == null)
            {
                if (result != null)
                {
                    try { SchemeReleaseService.CleanupRunDirectory(result.RunDir); } catch { }
                }
                SetBusy(false, null);
                SetProgress("Release 获取或比较失败：" + Shorten(error ?? "未知错误", 100));
                ShowWarning("Release 下载、校验或比较失败", (error ?? "未知错误") + "\r\n\r\n可以重新打开版本列表换一个 ZIP 资产；失败详情保存在：" + SchemeReleaseService.LogFilePath);
                return;
            }
            downloaded = result;
            checkedRelease = release;
            checkedAsset = asset;
            checkedSource = src;
            checkedMethod = WorkspaceMethod.Release;
            checkedTarget = target;
            checkedTree = null;
            checkedPlan = null;
            rows = built;
            hasResults = true;
            emptyResultHint = null;
            FillList();
            SetBusy(false, null);
            SetProgress("Release 已下载并校验，暂存于受保护的临时目录，并已与目标目录比较；确认勾选后点击「开始写入」。");
            UpdateResultUi();
        }

        private Disposition SelectedDisposition()
        {
            if (method == WorkspaceMethod.Incremental) return Disposition.Direct;
            if (cboDisposition.SelectedIndex == 1) return Disposition.Direct;
            if (cboDisposition.SelectedIndex == 2) return Disposition.Clear;
            return Disposition.Backup;
        }

        private void ApplyCurrentResults()
        {
            if (busy || !hasResults) return;
            if (checkedSource == null || !ReferenceEquals(checkedSource, SelectedSource) ||
                !string.Equals(checkedTarget, target, StringComparison.OrdinalIgnoreCase) || checkedMethod != method)
            {
                ClearResultsAndRelease(null);
                UpdateResultUi();
                UpdateAvailability();
                ShowWarning("检查结果已过期", "方案来源、安装目标或更新方式已变化，请重新检查或加载版本。");
                return;
            }
            if (method == WorkspaceMethod.Release) ApplyRelease();
            else ApplyTree();
        }

        private bool ConfirmDisposition(WorkspaceMethod chosenMethod, string dir, Disposition disposition, List<WorkspaceDiffRow> selectedDeletes, out bool hasUserFiles)
        {
            hasUserFiles = SchemeWorkspaceRules.HasUserFiles(dir);
            StringBuilder text = new StringBuilder();
            bool dangerous = false;
            Disposition effective = hasUserFiles ? disposition : Disposition.Direct;
            if (chosenMethod == WorkspaceMethod.Incremental)
            {
                if (selectedDeletes.Count == 0) return true;
                dangerous = true;
                text.AppendLine("增量拉取还会删除 " + selectedDeletes.Count + " 个勾选的「远端已删除」旧文件。");
                if (hasUserFiles) text.AppendLine("删除前会自动备份整个目标目录，备份保存在目标目录的 .backup-* 文件夹中。");
            }
            else if (hasUserFiles && effective == Disposition.Clear)
            {
                dangerous = true;
                text.AppendLine("将先清空目标目录中的所有普通文件（工具自己的备份、历史与同步清单位于受保护目录/文件中，会保留）。");
                text.AppendLine("清空前会自动备份整个目标目录，备份保存在目标目录的 .backup-* 文件夹中。");
            }
            else if (hasUserFiles && effective == Disposition.Direct)
            {
                dangerous = true;
                text.AppendLine("将直接覆盖目标目录中的同名文件，不做整目录备份。");
                if (SchemeStore.ReadManifest(dir) == null)
                    text.AppendLine("该目录尚无同步清单，无法确认其中是否只有方案工具管理的文件。");
            }
            if (selectedDeletes.Count > 0)
            {
                dangerous = true;
                text.AppendLine("还会删除 " + selectedDeletes.Count + " 个勾选的「远端已删除」旧文件。");
            }
            if (!dangerous) return true;
            text.AppendLine();
            text.AppendLine("目标目录：" + dir);
            if (effective == Disposition.Backup) text.AppendLine("其余被覆盖的文件会先自动备份。");
            text.AppendLine("确定继续吗？");
            return Confirm("确认覆盖 / 删除", text.ToString());
        }

        private void ApplyTree()
        {
            WorkspaceSourceOption src = checkedSource;
            SchemeTreeResult tree = checkedTree;
            string dir = target;
            WorkspaceMethod chosenMethod = method;
            if (src == null || tree == null) { ShowWarning("缺少检查结果", "请重新检查变更。"); return; }
            string targetError = SchemeWorkspaceRules.ValidateTarget(dir);
            if (targetError != null) { ShowWarning("无法写入目标目录", targetError); return; }
            if (chosenMethod == WorkspaceMethod.Incremental && SchemeWorkspaceRules.IncrementalBlockReason(dir) != null)
            {
                ShowWarning("增量不可用", SchemeWorkspaceRules.IncrementalNeedsFull);
                ClearResultsAndRelease(null);
                UpdateAvailability();
                UpdateResultUi();
                return;
            }

            List<WorkspaceDiffRow> writes = SchemeWorkspaceRules.SelectedWrites(chosenMethod, rows);
            List<WorkspaceDiffRow> deletes = SchemeWorkspaceRules.SelectedDeletes(chosenMethod, rows);
            if (writes.Count == 0 && deletes.Count == 0)
            {
                ShowWarning("没有可拉取的项目", "请至少勾选一个可写入或可删除的项目。");
                return;
            }
            Disposition disposition = SelectedDisposition();
            bool hasUserFiles;
            if (!ConfirmDisposition(chosenMethod, dir, disposition, deletes, out hasUserFiles)) return;

            List<SchemeTransfer> transfers = new List<SchemeTransfer>();
            foreach (WorkspaceDiffRow row in writes)
            {
                SchemeEntry entry;
                if (!tree.Snapshot.Entries.TryGetValue(row.Path, out entry))
                {
                    ShowWarning("检查结果不完整", "远端清单中找不到缓存项：" + row.Path + "。请重新检查变更。");
                    return;
                }
                transfers.Add(new SchemeTransfer { Entry = entry, DestPath = row.Path });
            }
            List<string> deletePaths = new List<string>();
            foreach (WorkspaceDiffRow row in deletes) deletePaths.Add(row.Path);

            SchemeClient client = new SchemeClient();
            SchemeApplier applier = new SchemeApplier(dir);
            Disposition effective = hasUserFiles ? disposition : Disposition.Direct;
            SyncMode mode = chosenMethod == WorkspaceMethod.Incremental ? SyncMode.Incremental : SyncMode.Overwrite;
            bool backupForDeletes = chosenMethod == WorkspaceMethod.Incremental && hasUserFiles && deletePaths.Count > 0;
            bool clearTarget = hasUserFiles && effective == Disposition.Clear;
            // SchemeApplier 的 Clear 会连同根部的历史和清单一起删除；这里先显式备份，再按
            // SchemeWorkspaceRules.ClearUserFilesKeepingMetadata 清空普通文件，最后用 Direct
            // 让 SchemeApplier 只做暂存、校验和替换，从而保留用户的历史记录与已有备份。
            Disposition applyDisposition = clearTarget ? Disposition.Direct : effective;
            SchemeApplyResult result = null;
            string error = null;
            SetBusy(true, "正在写入方案文件（先暂存并校验，再逐项替换）…");
            try
            {
                RunWait(delegate
                {
                    try
                    {
                        if (clearTarget || backupForDeletes) applier.Backup();
                        if (clearTarget) SchemeWorkspaceRules.ClearUserFilesKeepingMetadata(dir);
                        result = applier.Apply(transfers, 0, tree.Snapshot.Kind, mode, applyDisposition,
                            delegate(SchemeTransfer t, string staged)
                            {
                                string remote = SchemeDialogKit.CombineRemote(src.Root, t.Entry.Path);
                                client.DownloadRaw(src.Host, src.Repo, src.Branch, remote, staged,
                                    delegate(long received, long total)
                                    {
                                        SetProgressText("下载 " + t.DestPath + "：" + SchemeReleaseService.FormatSize(received) + (total > 0 ? " / " + SchemeReleaseService.FormatSize(total) : ""));
                                    });
                            },
                            delegate(int index, int total, string path) { SetProgressText("已校验 " + index + " / " + total + "：" + path); },
                            deletePaths);
                    }
                    catch (Exception ex) { error = ex.Message; try { applier.Finish(); } catch { } }
                });
            }
            catch (Exception ex) { error = ex.Message; try { applier.Finish(); } catch { } }

            if (result == null || error != null)
            {
                SetBusy(false, null);
                SetProgress("写入未完成。");
                ShowWarning("拉取失败", (error ?? "未知错误") + "\r\n\r\n已写入的文件保持原样；单个文件的校验失败会列在结果中，不会覆盖已有文件。");
                UpdateTargetSummary();
                UpdateAvailability();
                return;
            }

            int actualDeletes = result.Deleted.Count;
            int failedDeletes = 0;
            foreach (SchemeFailure failure in result.Failures)
                foreach (string path in deletePaths)
                    if (string.Equals(path, failure.Path, StringComparison.Ordinal)) { failedDeletes++; break; }
            int removedAbsent = Math.Max(0, deletePaths.Count - actualDeletes - failedDeletes);
            bool changed = result.Written.Count > 0 || actualDeletes > 0 || removedAbsent > 0;

            StringBuilder summary = new StringBuilder();
            summary.AppendLine("写入 " + result.Written.Count + " 个文件，删除 " + actualDeletes + " 个文件。");
            if (removedAbsent > 0) summary.AppendLine("另有 " + removedAbsent + " 个已不存在的远端删除项已从同步清单移除。");
            summary.AppendLine("备份：" + (string.IsNullOrEmpty(result.BackupDir) ? "无" : Path.GetFileName(result.BackupDir)));
            if (result.Failures.Count > 0)
            {
                summary.AppendLine("失败 " + result.Failures.Count + " 项：");
                for (int i = 0; i < result.Failures.Count && i < 6; i++)
                    summary.AppendLine("  · " + result.Failures[i].Path + "：" + result.Failures[i].Message);
                if (result.Failures.Count > 6) summary.AppendLine("  · 其余失败项请查看同步结果日志。");
            }
            if (changed) PostProcessManifest(dir, result, tree, chosenMethod, effective, summary, src, deletePaths, null, null);
            else summary.AppendLine("没有文件发生变化。");

            SetBusy(false, null);
            SetProgress(changed ? "拉取完成。" : "没有文件发生变化。");
            ShowResult(result.Failures.Count == 0, changed ? "拉取完成" : "拉取结果", summary.ToString().Trim());
            if (changed)
            {
                SchemeWorkspacePrefs.RememberTarget(dir);
                Form.RequestReload();
            }
            else
            {
                UpdateTargetSummary();
                UpdateAvailability();
            }
        }

        private void ApplyRelease()
        {
            RemoteRelease release = checkedRelease;
            RemoteReleaseAsset asset = checkedAsset;
            WorkspaceSourceOption src = checkedSource;
            SchemeReleaseService.DownloadedRelease run = downloaded;
            string dir = target;
            if (release == null || asset == null || src == null || run == null)
            {
                ShowWarning("Release 暂存不可用", "请重新点击「加载版本」选择 ZIP 资产。");
                return;
            }
            string targetError = SchemeWorkspaceRules.ValidateTarget(dir);
            if (targetError != null) { ShowWarning("无法写入目标目录", targetError); return; }
            List<WorkspaceDiffRow> writes = SchemeWorkspaceRules.SelectedWrites(WorkspaceMethod.Release, rows);
            List<WorkspaceDiffRow> deletes = new List<WorkspaceDiffRow>();
            if (writes.Count == 0)
            {
                ShowWarning("没有可写入的项目", "请至少勾选一个要安装的 Release 文件。");
                return;
            }
            Disposition disposition = SelectedDisposition();
            bool hasUserFiles;
            if (!ConfirmDisposition(WorkspaceMethod.Release, dir, disposition, deletes, out hasUserFiles)) return;
            Disposition effective = hasUserFiles ? disposition : Disposition.Direct;
            bool clearTarget = hasUserFiles && effective == Disposition.Clear;
            Disposition applyDisposition = clearTarget ? Disposition.Direct : effective;

            string extractDir = Path.Combine(run.RunDir, "extract");
            List<SchemeTransfer> transfers = new List<SchemeTransfer>();
            foreach (WorkspaceDiffRow row in writes)
            {
                transfers.Add(new SchemeTransfer
                {
                    Entry = new SchemeEntry(row.Path, row.Size, row.Sha ?? ""),
                    SourcePath = SchemeApplier.SafeCombine(extractDir, row.Path),
                    DestPath = row.Path
                });
            }

            SchemeApplier applier = new SchemeApplier(dir);
            SchemeApplyResult result = null;
            string error = null;
            SetBusy(true, "正在解压所选 Release 文件到暂存区…");
            try
            {
                RunWait(delegate
                {
                    try
                    {
                        List<string> selectedPaths = new List<string>();
                        foreach (WorkspaceDiffRow row in writes) selectedPaths.Add(row.Path);
                        SchemeReleaseService.ExtractForInstall(run, selectedPaths, extractDir,
                            delegate(long done, long total) { SetProgressText("正在解压 Release：" + SchemeReleaseService.FormatSize(done) + (total > 0 ? " / " + SchemeReleaseService.FormatSize(total) : "")); });
                        SetProgressText("正在写入方案文件（先暂存并校验，再逐项替换）…");
                        if (clearTarget) applier.Backup();
                        if (clearTarget) SchemeWorkspaceRules.ClearUserFilesKeepingMetadata(dir);
                        result = applier.Apply(transfers, 0, ShaKind.Sha256, SyncMode.Overwrite, applyDisposition,
                            delegate(SchemeTransfer t, string staged) { File.Copy(t.SourcePath, staged, true); },
                            delegate(int index, int total, string path) { SetProgressText("已校验 " + index + " / " + total + "：" + path); },
                            null);
                    }
                    catch (Exception ex) { error = ex.Message; try { applier.Finish(); } catch { } }
                });
            }
            catch (Exception ex) { error = ex.Message; try { applier.Finish(); } catch { } }

            bool changed = false;
            if (result == null || error != null)
            {
                SetBusy(false, null);
                SetProgress("Release 安装未完成。");
                ShowWarning("Release 安装失败", (error ?? "未知错误") + "\r\n\r\n已写入的文件保持原样；本次临时压缩包将清理，失败详情保存在：" + SchemeReleaseService.LogFilePath);
            }
            else
            {
                changed = result.Written.Count > 0;
                StringBuilder summary = new StringBuilder();
                summary.AppendLine("版本：" + SchemeReleaseService.VersionLabel(release));
                summary.AppendLine("资产：" + asset.Name + "（" + SchemeReleaseService.FormatSize(asset.Size) + "）");
                summary.AppendLine("写入 " + result.Written.Count + " 个文件。");
                summary.AppendLine("备份：" + (string.IsNullOrEmpty(result.BackupDir) ? "无" : Path.GetFileName(result.BackupDir)));
                if (result.Failures.Count > 0)
                {
                    summary.AppendLine("失败 " + result.Failures.Count + " 项：");
                    for (int i = 0; i < result.Failures.Count && i < 6; i++)
                        summary.AppendLine("  · " + result.Failures[i].Path + "：" + result.Failures[i].Message);
                    if (result.Failures.Count > 6) summary.AppendLine("  · 其余失败项请查看同步结果日志。");
                }
                if (changed) PostProcessManifest(dir, result, null, WorkspaceMethod.Release, effective, summary, src, null, release, asset);
                else summary.AppendLine("没有文件发生变化。");
                SetBusy(false, null);
                SetProgress(changed ? "Release 写入完成。" : "Release 没有写入任何文件。");
                ShowResult(result.Failures.Count == 0, changed ? "Release 写入完成" : "Release 写入结果", summary.ToString().Trim());
            }

            // 临时压缩包只服务于本次安装；无论成功与否都不留在暂存区。失败诊断日志由 SchemeReleaseService 保留。
            if (downloaded != null)
            {
                SchemeReleaseService.CleanupRunDirectory(downloaded.RunDir);
                downloaded = null;
            }
            if (changed)
            {
                SchemeWorkspacePrefs.RememberTarget(dir);
                Form.RequestReload();
            }
            else if (!IsDisposed)
            {
                ClearResultsAndRelease("Release 临时文件已清理；请重新点击「加载版本」选择 ZIP 资产。");
                UpdateTargetSummary();
                UpdateAvailability();
                UpdateResultUi();
            }
        }

        private void PostProcessManifest(string dir, SchemeApplyResult result, SchemeTreeResult tree, WorkspaceMethod chosenMethod,
            Disposition disposition, StringBuilder summary, WorkspaceSourceOption src, List<string> deletePaths, RemoteRelease release, RemoteReleaseAsset asset)
        {
            try
            {
                SchemeManifest manifest = SchemeStore.ReadManifest(dir);
                if (manifest == null || disposition == Disposition.Clear) manifest = new SchemeManifest();
                manifest.Version = SchemeManifest.CurrentVersion;
                SchemeSourceInfo source = new SchemeSourceInfo();
                source.Type = release != null ? "release" : "git";
                source.Host = src.Host; source.Repo = src.Repo; source.Branch = src.Branch; source.Root = src.Root ?? "";
                if (release != null)
                {
                    source.Tag = release.Tag ?? release.Name ?? "";
                    source.Asset = asset != null ? asset.Name ?? "" : "";
                }
                else { source.Tag = ""; source.Asset = ""; }
                manifest.Source = source;

                if (tree != null)
                {
                    manifest.ShaKind = SchemeDigest.KindId(tree.Snapshot.Kind);
                    manifest.LastCommit = tree.TreeSha ?? "";
                    foreach (string path in result.Written)
                    {
                        SchemeEntry remoteEntry;
                        if (tree.Snapshot.Entries.TryGetValue(path, out remoteEntry))
                            manifest.Files[path] = new SchemeFileInfo { Size = remoteEntry.Size, Sha = remoteEntry.Sha };
                    }
                }
                else
                {
                    manifest.ShaKind = SchemeDigest.KindId(ShaKind.Sha256);
                    manifest.LastCommit = "";
                    foreach (string path in result.Written)
                    {
                        WorkspaceDiffRow row = null;
                        foreach (WorkspaceDiffRow candidate in rows)
                            if (string.Equals(candidate.Path, path, StringComparison.Ordinal)) { row = candidate; break; }
                        if (row != null) manifest.Files[path] = new SchemeFileInfo { Size = row.Size, Sha = row.Sha };
                    }
                }
                foreach (string path in result.Deleted) manifest.Files.Remove(path);
                if (deletePaths != null)
                {
                    HashSet<string> failed = new HashSet<string>(StringComparer.Ordinal);
                    foreach (SchemeFailure failure in result.Failures) failed.Add(failure.Path ?? "");
                    foreach (string path in deletePaths) if (!failed.Contains(path)) manifest.Files.Remove(path);
                }
                manifest.UpdatedAt = SchemeStore.UtcNow();
                if (!SchemeStore.WriteManifest(dir, manifest)) summary.AppendLine("注意：同步清单写入失败，检查更新与增量更新可能不可用。");

                if (!File.Exists(Path.Combine(dir, "default.yaml")))
                {
                    List<string> ids = new List<string>();
                    foreach (string sid in src.SchemaList)
                        if (File.Exists(Path.Combine(dir, sid + ".schema.yaml")) && !ids.Contains(sid)) ids.Add(sid);
                    if (ids.Count == 0)
                        foreach (SchemaOption option in YamlStore.ListSchemas(dir)) if (!ids.Contains(option.Id)) ids.Add(option.Id);
                    if (ids.Count > 0)
                    {
                        try
                        {
                            File.WriteAllText(Path.Combine(dir, "default.yaml"), SchemeRepair.BuildDefaultYaml(ids), new UTF8Encoding(false));
                            summary.AppendLine("已按方案目录生成 default.yaml（" + ids.Count + " 个方案）。");
                        }
                        catch (Exception ex) { summary.AppendLine("生成 default.yaml 失败：" + ex.Message); }
                    }
                }

                if (result.Written.Count > 0 || result.Deleted.Count > 0)
                {
                    HashSet<string> written = new HashSet<string>(result.Written, StringComparer.Ordinal);
                    SchemeHistoryRecord record = new SchemeHistoryRecord();
                    record.Time = SchemeStore.UtcNow();
                    record.Host = src.Host; record.Repo = src.Repo; record.Branch = src.Branch; record.Root = src.Root ?? "";
                    record.Tag = release != null ? (release.Tag ?? "") : "";
                    record.Asset = asset != null ? (asset.Name ?? "") : "";
                    record.Commit = tree != null ? (tree.TreeSha ?? "") : "";
                    record.Mode = release != null ? "release" : (chosenMethod == WorkspaceMethod.Incremental ? "incremental" : "overwrite");
                    record.Disposition = release != null || chosenMethod != WorkspaceMethod.Incremental ? disposition.ToString().ToLowerInvariant() : "";
                    record.Written = result.Written.Count;
                    record.Deleted = result.Deleted.Count;
                    record.Failures = result.Failures.Count;
                    int added = 0, modified = 0;
                    long bytes = 0;
                    foreach (WorkspaceDiffRow row in rows)
                    {
                        if (!written.Contains(row.Path)) continue;
                        bytes += Math.Max(0, row.Size);
                        if (row.State == WorkspaceRowState.Added || row.State == WorkspaceRowState.ReleaseFile) added++;
                        else if (row.State == WorkspaceRowState.Modified) modified++;
                    }
                    record.Added = added; record.Modified = modified; record.Bytes = bytes;
                    record.BackupName = string.IsNullOrEmpty(result.BackupDir) ? "" : Path.GetFileName(result.BackupDir);
                    SchemeStore.AppendHistory(dir, record);
                }
            }
            catch (Exception ex)
            {
                DataStore.Log("scheme workspace post-process failed: " + ex.Message);
                summary.AppendLine("收尾步骤出现错误：" + ex.Message);
            }
        }

        // ================================================================== maintenance

        private void RunHealth()
        {
            if (busy) return;
            string dir = target;
            string error = string.IsNullOrEmpty(dir) ? "请选择安装目标目录。" : SchemeWorkspaceRules.ValidateTarget(dir);
            if (error != null) { ShowWarning("无法体检", error); return; }
            if (!Directory.Exists(dir) || !SchemeWorkspaceRules.HasUserFiles(dir))
            {
                ShowWarning("暂无可体检的方案", "当前安装目标目录不存在或没有方案文件。请先完成一次全量拉取。");
                return;
            }
            using (HealthDialog dialog = new HealthDialog(Form, dir))
            {
                dialog.ShowDialog(Form);
            }
            if (IsDisposed) return;
            Form.RequestReload();
        }

        private void RunBackup()
        {
            if (busy) return;
            string dir = target;
            string error = string.IsNullOrEmpty(dir) ? "请选择安装目标目录。" : SchemeWorkspaceRules.ValidateTarget(dir);
            if (error != null) { ShowWarning("无法打开备份", error); return; }
            if (!Directory.Exists(dir)) { ShowWarning("当前目录尚无备份", "安装目标目录尚不存在，请先完成首次拉取。"); return; }
            using (BackupDialog dialog = new BackupDialog(Form, dir))
            {
                dialog.ShowDialog(Form);
            }
            if (IsDisposed) return;
            Form.RequestReload();
        }

        private void RunHistory()
        {
            if (busy) return;
            string dir = target;
            string error = string.IsNullOrEmpty(dir) ? "请选择安装目标目录。" : SchemeWorkspaceRules.ValidateTarget(dir);
            if (error != null) { ShowWarning("无法查看历史", error); return; }
            using (HistoryDialog dialog = new HistoryDialog(dir))
            {
                dialog.ShowDialog(Form);
            }
            if (IsDisposed) return;
            Form.RequestReload();
        }

        // ================================================================== helpers / lifecycle

        private void cboDisposition_DrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= cboDisposition.Items.Count) return;
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            bool edit = (e.State & DrawItemState.ComboBoxEdit) == DrawItemState.ComboBoxEdit;
            Color bg = !cboDisposition.Enabled
                ? P.Surface
                : (selected && !edit ? SchemeUiKit.Mix(P.Surface, P.Selection, 0.9) : P.Surface);
            using (SolidBrush brush = new SolidBrush(bg)) e.Graphics.FillRectangle(brush, e.Bounds);
            Color fore = cboDisposition.Enabled ? P.Text : P.Muted;
            Rectangle textRect = new Rectangle(e.Bounds.X + 9, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 12), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, Convert.ToString(cboDisposition.Items[e.Index]), cboDisposition.Font, textRect, fore,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (downloaded != null)
                {
                    SchemeReleaseService.CleanupRunDirectory(downloaded.RunDir);
                    downloaded = null;
                }
                try { tips.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }

        private void ShowWarning(string title, string message)
        {
            if (IsDisposed) return;
            if (Form != null) Form.ShowError(title, message);
            else MessageBox.Show(message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void ShowResult(bool success, string title, string message)
        {
            if (IsDisposed) return;
            if (Form != null)
                MessageBox.Show(Form, message, title, MessageBoxButtons.OK, success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            else
                MessageBox.Show(message, title, MessageBoxButtons.OK, success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }

        private bool Confirm(string title, string message)
        {
            if (IsDisposed) return false;
            DialogResult answer = Form != null
                ? MessageBox.Show(Form, message, title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
                : MessageBox.Show(message, title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            return answer == DialogResult.Yes;
        }

        private static string Shorten(string text, int max)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (text.Length <= max) return text;
            if (max < 4) return text.Substring(0, Math.Max(0, max));
            int head = (max - 1) / 2;
            int tail = max - 1 - head;
            return text.Substring(0, head) + "…" + text.Substring(text.Length - tail);
        }
    }
}
