using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>In-settings update center: check, read release notes, download, verify and launch the update helper.</summary>
    public class UpdatesPage : BambooPage
    {
        private readonly UpdateSession session;
        private UpdateProgressBar progressBar;
        private bool loaded;
        private bool subscribed;
        private string scheduleNote = "";

        public UpdatesPage(MainForm form) : base(form)
        {
            session = Form.UpdateSession;
            session.Changed += HandleSessionChanged;
            session.ProgressChanged += HandleSessionProgress;
            subscribed = true;
            Render();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (loaded) return;
            loaded = true;
            if (Form.ConsumeAutoUpdateCheck()) session.StartCheck();
            else Render();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && subscribed)
            {
                subscribed = false;
                if (session != null)
                {
                    session.Changed -= HandleSessionChanged;
                    session.ProgressChanged -= HandleSessionProgress;
                }
                progressBar = null;
            }
            base.Dispose(disposing);
        }

        private void HandleSessionChanged()
        {
            if (!IsDisposed && !Disposing) Render();
        }

        private void HandleSessionProgress()
        {
            if (IsDisposed || Disposing || progressBar == null || progressBar.IsDisposed) return;
            UpdateDownloadProgress progress = session.LastProgress;
            if (progress == null) return;
            bool waiting = progress.Stage == UpdateDownloadStage.Preparing || (progress.Total <= 0 && progress.Stage == UpdateDownloadStage.Downloading && progress.Received <= 0);
            if (progressBar.Marquee != waiting) progressBar.Marquee = waiting;
            if (!waiting) progressBar.Value = progress.Stage == UpdateDownloadStage.Downloading ? progress.Percent : 100;
            Label text = FindNamedLabel("UpdateProgressText");
            if (text != null && !text.IsDisposed) text.Text = DescribeProgress(progress);
        }

        private Label FindNamedLabel(string name)
        {
            foreach (Control c in Stack.Controls)
            {
                foreach (Control child in c.Controls)
                {
                    Label label = child as Label;
                    if (label != null && label.Name == name) return label;
                }
            }
            return null;
        }

        private int WrapWidth()
        {
            int cardWidth = Math.Max(360, Stack.ClientSize.Width - 46);
            return Math.Max(260, cardWidth - 48);
        }

        private void ClearStack()
        {
            progressBar = null;
            List<Control> old = new List<Control>();
            foreach (Control c in Stack.Controls) old.Add(c);
            Stack.SuspendLayout();
            foreach (Control c in old)
            {
                Stack.Controls.Remove(c);
                c.Dispose();
            }
            Stack.ResumeLayout(false);
        }

        private void Render()
        {
            if (IsDisposed || Disposing) return;
            int scroll = ScrollOffsetY;
            Stack.SuspendLayout();
            ClearStack();
            int wrap = WrapWidth();
            RenderStatus(wrap);
            RenderSchedule(wrap);
            if (session.LastResult != null && session.LastResult.HasUpdate) RenderReleaseNotes(wrap);
            RenderAbout(wrap);
            RenderLicense(wrap);
            Stack.ResumeLayout(false);
            AutoFlowAll();
            if (scroll > 0) RestoreScrollOffset(scroll);
        }

        private string ProgressDetail(UpdateDownloadProgress p)
        {
            if (p == null) return "正在准备下载更新…";
            if (p.Stage == UpdateDownloadStage.Preparing) return "正在准备下载更新…";
            if (p.Stage == UpdateDownloadStage.Verifying) return "下载完成，正在校验安装包大小与 SHA-256…";
            if (p.Stage == UpdateDownloadStage.Verified) return "安装包校验通过，大小与 SHA-256 均与更新清单一致。";
            string route = string.IsNullOrEmpty(p.RouteSource) ? "" : ("线路 " + p.RouteSource + (p.RouteCount > 1 ? ("（" + p.RouteIndex + "/" + p.RouteCount + "）") : "") + "　·　");
            if (p.Total > 0)
                return route + DataStore.FormatBytes(p.Received) + " / " + DataStore.FormatBytes(p.Total) + "（" + p.Percent + "%）" + (p.BytesPerSecond > 0 ? "　·　" + DataStore.FormatBytes(p.BytesPerSecond) + "/s" : "");
            return route + "已接收 " + DataStore.FormatBytes(p.Received) + (p.BytesPerSecond > 0 ? "　·　" + DataStore.FormatBytes(p.BytesPerSecond) + "/s" : "");
        }

        private string DescribeProgress(UpdateDownloadProgress p)
        {
            if (p == null) return "正在准备下载更新…";
            string detail = ProgressDetail(p);
            if (p.Stage == UpdateDownloadStage.Downloading && p.Total > 0) return (p.Percent < 10 ? "  " : "") + detail;
            return detail;
        }

        private void RenderStatusCore(int wrap)
        {
            UpdateSessionState state = session.State;
            UpdateCheckResult result = session.LastResult;
            UpdateDownloadProgress progress = session.LastProgress;
            string headline;
            string detail;
            Color tone = P.Text;
            string primaryText = null;
            Action primaryAction = null;
            bool primaryAccent = true;
            bool primaryEnabled = true;
            string secondaryText = null;
            Action secondaryAction = null;
            bool showProgress = false;
            bool marquee = false;
            int percent = 0;
            string progressText = "";
            bool showReleasePage = false;

            switch (state)
            {
                case UpdateSessionState.Idle:
                    headline = "尚未检查更新";
                    detail = "点击“检查更新”后，将同时读取 GitHub 与 CNB 的 update-win.json，比较版本并测量可用下载线路。发现新版本时先显示更新说明，不会自动下载或安装。";
                    primaryText = "检查更新";
                    primaryAction = delegate { session.StartCheck(); };
                    showReleasePage = true;
                    break;
                case UpdateSessionState.Checking:
                    headline = "正在检查更新…";
                    detail = "正在读取 GitHub 与 CNB 的更新清单，并测量可用的下载线路。请稍候。";
                    primaryText = "正在检查…";
                    primaryEnabled = false;
                    showProgress = true;
                    marquee = true;
                    progressText = "正在连接更新源并读取更新清单…";
                    showReleasePage = true;
                    break;
                case UpdateSessionState.UpToDate:
                    headline = "已是最新版本";
                    detail = result != null && !string.IsNullOrEmpty(result.Message) ? result.Message : ("当前版本 " + UpdateChecker.CurrentVersion + " 已是最新。");
                    primaryText = "重新检查";
                    primaryAction = delegate { session.StartCheck(); };
                    showReleasePage = true;
                    break;
                case UpdateSessionState.Available:
                    if (result != null && result.CanInstall)
                    {
                        headline = "发现新版本 v" + result.Manifest.Version;
                        tone = P.Accent;
                        detail = "新版本的更新说明显示在下方。确认内容后点击“下载并安装”；安装包会在设置中心内下载，校验大小与 SHA-256 通过后自动启动更新助手并关闭设置中心。";
                        primaryText = "下载并安装";
                        primaryAction = delegate { session.StartDownload(); };
                    }
                    else
                    {
                        headline = "发现新版本，但不能自动安装";
                        detail = "该版本的更新清单缺少可用的安装包大小或 SHA-256 校验值，为避免运行未经验证的文件，当前版本不提供一键下载安装。请打开发布页手动下载。";
                        primaryText = "暂不可自动安装";
                        primaryEnabled = false;
                        secondaryText = "打开发布页";
                        secondaryAction = delegate { RimeBridge.OpenUrl(UpdateChecker.ReleasesPage); };
                    }
                    break;
                case UpdateSessionState.Unavailable:
                    headline = "暂时无法检查更新";
                    detail = result != null && !string.IsNullOrEmpty(result.Message) ? result.Message : "GitHub 与 CNB 的更新源当前都无法连接，请稍后重试。";
                    primaryText = "重试";
                    primaryAction = delegate { session.StartCheck(); };
                    showReleasePage = true;
                    break;
                case UpdateSessionState.Downloading:
                    headline = "正在下载更新 v" + (result != null && result.Manifest != null ? result.Manifest.Version : "");
                    tone = P.Accent;
                    detail = "下载在设置中心内进行，不会在后台静默安装。校验通过后会自动启动更新助手并关闭设置中心。可以随时点击“取消下载”，未完成的分卷会被删除。";
                    primaryText = "取消下载";
                    primaryAction = delegate { session.CancelDownload(); };
                    primaryAccent = false;
                    if (session.CancelRequested)
                    {
                        // The cancel was requested but the worker has not finished yet; make further clicks a no-op.
                        primaryText = "正在取消…";
                        primaryAction = null;
                        primaryEnabled = false;
                    }
                    showProgress = true;
                    if (progress != null)
                    {
                        bool waiting = progress.Stage == UpdateDownloadStage.Preparing || (progress.Stage == UpdateDownloadStage.Downloading && progress.Total <= 0);
                        marquee = waiting;
                        percent = progress.Stage == UpdateDownloadStage.Downloading ? progress.Percent : 0;
                        progressText = DescribeProgress(progress);
                    }
                    else
                    {
                        marquee = true;
                        progressText = "正在准备下载更新…";
                    }
                    break;
                case UpdateSessionState.Verifying:
                    headline = "正在校验更新安装包";
                    tone = P.Accent;
                    detail = "下载完成，正在核对安装包大小与 SHA-256。校验通过后会自动启动更新助手并关闭设置中心。";
                    showProgress = true;
                    percent = 100;
                    progressText = "正在校验安装包大小与 SHA-256…";
                    primaryText = "正在校验…";
                    primaryEnabled = false;
                    break;
                case UpdateSessionState.Installing:
                    headline = "正在启动更新助手";
                    tone = P.Accent;
                    detail = "安装包已通过校验。更新助手将退出设置中心、停止输入法服务并运行安装程序；请按更新助手的提示完成安装，安装完成后会重新启动输入法服务。";
                    showProgress = true;
                    percent = 100;
                    progressText = "安装包已校验，正在启动更新助手…";
                    primaryText = "正在启动…";
                    primaryEnabled = false;
                    break;
                case UpdateSessionState.Cancelled:
                    headline = "下载已取消";
                    detail = "已删除本次未完成的下载文件，没有运行安装程序。可以重新下载，或重新检查更新。";
                    primaryText = "重新下载";
                    primaryAction = delegate { session.StartDownload(); };
                    secondaryText = "重新检查";
                    secondaryAction = delegate { session.StartCheck(); };
                    break;
                default:
                    headline = "更新未完成";
                    tone = P.Danger;
                    detail = string.IsNullOrEmpty(session.ErrorMessage) ? "操作未完成，请重试。" : session.ErrorMessage;
                    bool canRetryDownload = result != null && result.CanInstall && session.DownloadedPath != null;
                    primaryText = canRetryDownload ? "重试下载" : "重试";
                    primaryAction = canRetryDownload ? (Action)delegate { session.StartDownload(); } : delegate { session.StartCheck(); };
                    secondaryText = "重新检查";
                    secondaryAction = delegate { session.StartCheck(); };
                    break;
            }

            // Footer with version, sources and last check. Keep metadata honest: no route or source is fabricated.
            StringBuilder meta = new StringBuilder();
            meta.Append("当前版本 ").Append(UpdateChecker.CurrentVersion).Append("　·　").Append(Environment.Is64BitProcess ? "64 位" : "32 位").Append(" 设置中心");
            if (session.LastCheckedAt.HasValue) meta.Append("　·　上次检查 ").Append(session.LastCheckedAt.Value.ToString("HH:mm:ss", CultureInfo.InvariantCulture));
            if (result != null && !string.IsNullOrEmpty(result.Sources)) meta.Append("　·　更新源：").Append(result.Sources);
            if (state == UpdateSessionState.Available && result != null && result.Manifest != null && result.Manifest.Size > 0)
                meta.Append("　·　更新包 ").Append(DataStore.FormatBytes(result.Manifest.Size));

            int y = 18;
            AddLabelStack("UpdateTitle", "软件更新", 12f, true, P.Text, 24, y); y += 34;
            Label version = AddLabelStack("UpdateVersion", "当前版本 " + UpdateChecker.CurrentVersion + "　·　" + (Environment.Is64BitProcess ? "64 位" : "32 位") + " 设置中心", 9.5f, false, P.Muted, 24, y); y += 28;
            Label intro = AddWrapStack("UpdateIntro", "从 GitHub 与 CNB 两个更新源读取 update-win.json，自动选择可用且较快的线路；在设置中心内完成下载、校验和启动安装。", 9.5f, false, P.Muted, 24, y, wrap); y += intro.Height + 16;
            Label headlineLabel = AddLabelStack("UpdateHeadline", headline, 12f, true, tone, 24, y); y += 32;
            Label detailLabel = AddWrapStack("UpdateDetail", detail, 9.5f, false, P.Text, 24, y, wrap); y += detailLabel.Height + 14;

            if (showProgress)
            {
                progressBar = new UpdateProgressBar(P)
                {
                    Name = "UpdateProgress",
                    Location = new Point(24, y),
                    Size = new Size(Math.Min(Math.Max(280, wrap - 10), 660), 12),
                    Marquee = marquee,
                    Value = percent
                };
                currentCard.Controls.Add(progressBar);
                y += 22;
                Label pt = AddLabelStack("UpdateProgressText", progressText, 9f, true, P.Text, 24, y); y += 28;
            }

            int buttonY = y;
            int buttonX = 24;
            if (primaryText != null)
            {
                Button primary = primaryAccent ? (Button)new AccentButton(P, primaryText) : (Button)new GhostButton(P, primaryText);
                primary.Name = "UpdatePrimaryButton";
                primary.Enabled = primaryEnabled;
                AddButton(currentCard, primary, buttonX, buttonY, 166);
                if (primaryAction != null) primary.Click += delegate { if (primary.Enabled) primaryAction(); };
                buttonX += 178;
            }
            if (secondaryText != null)
            {
                Button secondary = new GhostButton(P, secondaryText);
                secondary.Name = "UpdateSecondaryButton";
                AddButton(currentCard, secondary, buttonX, buttonY, 140);
                if (secondaryAction != null) secondary.Click += delegate { secondaryAction(); };
                buttonX += 152;
            }
            if (showReleasePage && primaryEnabled)
            {
                Button release = new GhostButton(P, "打开发布页");
                release.Name = "UpdateReleaseButton";
                AddButton(currentCard, release, buttonX, buttonY, 122);
                release.Click += delegate { RimeBridge.OpenUrl(UpdateChecker.ReleasesPage); };
                buttonX += 134;
            }
            y += 52;

            Label metaLabel = AddWrapStack("UpdateMetaLabel", meta.ToString(), 8.5f, false, P.Muted, 24, y, wrap);
            y += Math.Max(18, metaLabel.Height + 8);

            currentCard.Height = y + 10;
        }

        private CardPanel currentCard;

        private Label AddLabelStack(string name, string text, float size, bool bold, Color color, int x, int y)
        {
            Label label = AddLabel(currentCard, text, size, bold, color, x, y);
            label.Name = name;
            return label;
        }

        private Label AddWrapStack(string name, string text, float size, bool bold, Color color, int x, int y, int width)
        {
            Label label = AddWrap(currentCard, text, size, bold, color, x, y, width);
            label.Name = name;
            return label;
        }

        private void RenderStatus(int wrap)
        {
            currentCard = NewCard(420);
            RenderStatusCore(wrap);
        }

        private void RenderSchedule(int wrap)
        {
            currentCard = NewCard(188);
            AddLabelStack("UpdateAutoCheckTitle", "自动检查更新", 12f, true, P.Text, 24, 18);
            UpdateSessionState state = session.State;
            AddWrapStack("UpdateAutoCheckIntro", "每天 " + UpdateSchedule.TaskTimeText + " 左右在 Windows 计划任务中检查一次（错过时在开机/登录后补查），只提示新版本，不下载、不安装。关闭后手动检查仍可用。", 9.5f, false, P.Muted, 24, 52, wrap);
            bool enabled = UpdatePreferences.IsAutoCheckEnabled(DataStore.LoadState());
            StatsSwitch sw = new StatsSwitch(P)
            {
                Name = "UpdateAutoCheckSwitch",
                Location = new Point(24, 118),
                Size = new Size(50, 28)
            };
            sw.SetChecked(enabled);
            currentCard.Controls.Add(sw);
            AddLabelStack("UpdateAutoCheckState", enabled ? "已开启" : "已关闭", 9.5f, true, enabled ? P.Accent : P.Muted, 86, 124);
            sw.Toggled += delegate(bool on) { OnAutoToggled(on); };

            string note = string.IsNullOrEmpty(scheduleNote) ? DefaultScheduleNote() : scheduleNote;
            AddWrapStack("UpdateAutoCheckNote", note, 8.5f, false, P.Muted, 24, 158, wrap);
            currentCard.Height = 224;
        }

        private string DefaultScheduleNote()
        {
            if (DataStore.HasRootOverride)
                return "当前为隔离测试模式（BAMBOOIME_ROOT），自动检查开关状态会保存，但不会写入 Windows 计划任务。";
            bool enabled = UpdatePreferences.IsAutoCheckEnabled(DataStore.LoadState());
            return enabled
                ? "系统任务：BambooIME Update Check　·　每天 " + UpdateSchedule.TaskTimeText + "　·　只运行更新检查和提示，不运行下载或安装。"
                : "自动检查当前已关闭；可以在上方重新开启。";
        }

        private void OnAutoToggled(bool on)
        {
            try
            {
                Dictionary<string, object> state = DataStore.LoadState();
                UpdatePreferences.SetAutoCheck(state, on);
                DataStore.SaveState(state);
            }
            catch (Exception ex)
            {
                scheduleNote = "自动检查设置保存失败：" + ex.Message;
                Render();
                return;
            }
            UpdateScheduleResult result = UpdateSchedule.Apply(on);
            if (result == null || result.Ok) scheduleNote = result != null && !string.IsNullOrEmpty(result.Message) ? result.Message : (on ? "已开启每天自动检查更新。" : "已关闭每天自动检查更新。");
            else scheduleNote = "开关已保存，但系统任务计划更新失败：" + (result.Message ?? "未知错误");
            Render();
        }

        private void RenderReleaseNotes(int wrap)
        {
            UpdateManifest manifest = session.LastResult.Manifest;
            string notes = manifest.Notes ?? "";
            if (notes.Length > 8000) notes = notes.Substring(0, 8000) + "\r\n…（说明过长，已截断）";
            if (notes.Trim().Length == 0) notes = "发布方未提供更新说明。";
            notes = notes.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");

            // Measure the wrapped notes first so the card has enough room before AutoFlow adjusts it further.
            int notesHeight = 0;
            using (Label probe = UiKit.Label(notes, 9.5f, false, P.Text))
            {
                probe.MaximumSize = new Size(wrap, 0);
                notesHeight = probe.GetPreferredSize(new Size(wrap, 0)).Height;
            }
            if (notesHeight <= 0) notesHeight = 40;
            int height = 106 + notesHeight + 46;
            currentCard = NewCard(height);
            AddLabelStack("UpdateNotesTitle", "更新说明" + (string.IsNullOrEmpty(manifest.Version) ? "" : " v" + manifest.Version), 12f, true, P.Text, 24, 18);
            List<string> facts = new List<string>();
            if (manifest.Size > 0) facts.Add("安装包大小 " + DataStore.FormatBytes(manifest.Size));
            if (!string.IsNullOrEmpty(manifest.Sha256)) facts.Add("SHA-256 " + manifest.Sha256);
            string factsText = facts.Count > 0 ? string.Join("　·　", facts.ToArray()) : "此版本的更新清单未提供安装包大小与 SHA-256 校验值。";
            Label factsLabel = AddWrapStack("UpdateNotesMeta", factsText, 8.5f, false, P.Muted, 24, 52, wrap);
            Label notesLabel = AddWrapStack("UpdateNotesBody", notes, 9.5f, false, P.Text, 24, 54 + Math.Max(28, factsLabel.Height + 8), wrap);
            currentCard.Height = notesLabel.Top + notesLabel.Height + 24;
        }

        private void RenderAbout(int wrap)
        {
            currentCard = NewCard(230);
            AddLabelStack("UpdateAboutTitle", "关于 BambooIME 苍竹输入法", 12f, true, P.Text, 24, 18);
            AddLabelStack("UpdateAboutProduct", "BambooIME 苍竹输入法 · Windows", 13f, true, P.Text, 24, 54);
            Label first = AddWrapStack("UpdateAboutBody", "以 rime/weasel 0.18.0 为 Windows 内核，预装万象拼音基础方案，采用多方案独立目录与浅色/深色成对主题，并配有独立的设置中心。", 9.5f, false, P.Muted, 24, 86, wrap);
            AddWrapStack("UpdateAboutTheme", "设置中心外观使用浅色与深色两套主题；应用名、图标与设置入口均已改为 BambooIME 品牌。", 9f, false, P.Muted, 24, 86 + first.Height + 10, wrap);
        }

        private void RenderLicense(int wrap)
        {
            currentCard = NewCard(170);
            AddLabelStack("UpdateLicenseTitle", "许可与来源", 12f, true, P.Text, 24, 18);
            AddWrapStack("UpdateLicenseBody", "Windows 内核：rime/weasel 0.18.0（GPLv3）。万象方案：安装包内置 Bamboo_wanxiang 0.3.0 快照，由输入配置向导从本机快照部署 Base、或按所选辅助码生成 Pro，不联网下载方案包。上游为 amzxyz/rime-wanxiang v18.4.3，CC BY 4.0。\r\n完整来源、版本信息与校验记录保存在项目的 README、docs 与各方案的 NOTICE 中。", 9f, false, P.Muted, 24, 54, wrap);
        }
    }
}
