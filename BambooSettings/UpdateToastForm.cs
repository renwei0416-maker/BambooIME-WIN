using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// Daily-update notice. It is deliberately a non-activating tool window: it must never steal focus
    /// while the user is typing, and it only offers to open the update page in Settings.
    /// </summary>
    public class UpdateToastForm : Form
    {
        private readonly UpdateCheckResult result;
        private readonly Palette p;
        private readonly Timer closeTimer = new Timer();

        public Button PrimaryButton { get; private set; }
        public Button DismissButton { get; private set; }

        public UpdateToastForm(UpdateCheckResult checkResult)
        {
            if (checkResult == null) throw new ArgumentNullException("checkResult");
            result = checkResult;
            p = LoadPalette();
            Text = "BambooIME 有可用更新";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = p.Surface;
            ClientSize = new Size(420, 198);
            KeyPreview = true;
            Font = new Font("Microsoft YaHei UI", 9f);
            Build();
            closeTimer.Interval = 20000;
            closeTimer.Tick += delegate { closeTimer.Stop(); Close(); };
            Shown += delegate
            {
                Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
                Location = new Point(area.Right - Width - 24, area.Bottom - Height - 24);
                closeTimer.Start();
            };
            FormClosed += delegate { closeTimer.Stop(); closeTimer.Dispose(); };
        }

        private static Palette LoadPalette()
        {
            try
            {
                System.Collections.Generic.Dictionary<string, object> state = DataStore.LoadState();
                return Palette.Load(DataStore.GetActiveTheme(state), MainForm.IsDarkMode(state));
            }
            catch
            {
                return Palette.Load("", false);
            }
        }

        private void Build()
        {
            string version = result.Manifest == null ? "" : result.Manifest.Version;
            Label title = UiKit.Label("发现新版本 v" + version, 11.5f, true, p.Text);
            title.Location = new Point(22, 16);
            title.AutoSize = true;
            Controls.Add(title);

            Label hint = UiKit.Label("当前版本 v" + UpdateChecker.CurrentVersion + "。先查看更新说明，再由你决定是否下载安装。", 9f, false, p.Muted);
            hint.Location = new Point(22, 52);
            hint.MaximumSize = new Size(376, 0);
            hint.AutoSize = true;
            Controls.Add(hint);

            Label privacy = UiKit.Label("自动检查只提示更新，不会在后台下载或自动安装。", 8.5f, false, p.Muted);
            privacy.Location = new Point(22, 100);
            privacy.MaximumSize = new Size(376, 0);
            privacy.AutoSize = true;
            Controls.Add(privacy);

            PrimaryButton = new AccentButton(p, "查看更新");
            PrimaryButton.Location = new Point(286, 146);
            PrimaryButton.Size = new Size(112, 34);
            PrimaryButton.Click += delegate { OpenUpdates(); };
            Controls.Add(PrimaryButton);

            DismissButton = new GhostButton(p, "稍后");
            DismissButton.Location = new Point(196, 146);
            DismissButton.Size = new Size(80, 34);
            DismissButton.Click += delegate { Close(); };
            Controls.Add(DismissButton);

            Controls.Add(UiKit.Label("BambooIME 每日更新提示", 8.5f, false, p.Text3));
            Controls[Controls.Count - 1].Location = new Point(22, 160);
        }

        private void OpenUpdates()
        {
            try
            {
                string exe = Path.Combine(DataStore.InstallDir, "BambooSettings.exe");
                if (File.Exists(exe))
                {
                    // Enter the update page through its normal visible checking flow so the user can review
                    // the release notes before choosing to download.
                    ProcessStartInfo info = new ProcessStartInfo(exe, "/check-update");
                    info.UseShellExecute = true;
                    info.WorkingDirectory = DataStore.InstallDir;
                    Process process = Process.Start(info);
                    if (process != null)
                    {
                        process.Dispose();
                        Close();
                        return;
                    }
                }
            }
            catch { }
            RimeBridge.OpenUrl(UpdateChecker.ReleasesPage);
            Close();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
                cp.ExStyle |= 0x00000008; // WS_EX_TOPMOST
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyRoundRegion();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ApplyRoundRegion();
        }

        private void ApplyRoundRegion()
        {
            if (!IsHandleCreated || Width <= 0 || Height <= 0) return;
            using (GraphicsPath path = UiKit.RoundRect(new Rectangle(0, 0, Width, Height), 10))
                Region = new Region(path);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = UiKit.RoundRect(new Rectangle(0, 0, Width - 1, Height - 1), 10))
            using (Pen pen = new Pen(p.Border, 1f))
                e.Graphics.DrawPath(pen, path);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) Close();
        }
    }
}
