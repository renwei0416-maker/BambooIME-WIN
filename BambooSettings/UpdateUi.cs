using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading;
using System.Windows.Forms;

namespace BambooIME
{
    public enum UpdateSessionState
    {
        Idle, Checking, UpToDate, Available, Unavailable, Downloading, Verifying, Installing, Cancelled, Error
    }

    /// <summary>
    /// One update workflow per settings window. The page is rebuilt when the palette or language changes,
    /// so the workflow itself lives on MainForm instead of inside the disposable UpdatesPage.
    /// </summary>
    public sealed class UpdateSession
    {
        private readonly Form owner;
        private CancellationTokenSource cts;
        private bool busyDownload;

        public UpdateCheckResult LastResult { get; private set; }
        public UpdateSessionState State { get; private set; }
        public UpdateDownloadProgress LastProgress { get; private set; }
        public string ErrorMessage { get; private set; }
        public string DownloadedPath { get; private set; }
        public DateTime? LastCheckedAt { get; private set; }
        public bool CancelRequested { get; private set; }
        public bool IsDownloadBusy { get { return State == UpdateSessionState.Downloading || State == UpdateSessionState.Verifying || State == UpdateSessionState.Installing; } }

        public event Action Changed;
        public event Action ProgressChanged;

        // Internal seams used by the synthetic UI probe so a real network or installer is never needed in tests.
        internal Func<UpdateCheckResult> CheckWorker;
        internal Func<UpdateCheckResult, string, Action<UpdateDownloadProgress>, CancellationToken, string> DownloadWorker;
        internal Action<string, UpdateCheckResult> InstallWorker;
        internal bool AutoCloseOwner;

        public UpdateSession(Form ownerForm)
        {
            owner = ownerForm;
            State = UpdateSessionState.Idle;
            AutoCloseOwner = true;
            CheckWorker = UpdateService.CheckForUpdate;
            DownloadWorker = UpdateDownloader.Download;
            InstallWorker = delegate(string installerPath, UpdateCheckResult check)
            {
                UpdateInstaller.LaunchHelper(Application.ExecutablePath, installerPath, check.Manifest, DataStore.InstallDir);
            };
        }

        private void Post(Action action)
        {
            if (owner == null) { action(); return; }
            try
            {
                if (owner.IsDisposed) return;
                if (owner.InvokeRequired) owner.BeginInvoke(action);
                else action();
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private void RaiseChanged()
        {
            Action handler = Changed;
            if (handler != null) handler();
        }

        private void RaiseProgress()
        {
            Action handler = ProgressChanged;
            if (handler != null) handler();
        }

        public void StartCheck()
        {
            if (State == UpdateSessionState.Checking || IsDownloadBusy) return;
            State = UpdateSessionState.Checking;
            ErrorMessage = "";
            RaiseChanged();
            Thread thread = new Thread(delegate()
            {
                UpdateCheckResult result = null;
                string error = null;
                try { result = CheckWorker(); }
                catch (Exception ex) { error = ex.Message; }
                Post(delegate
                {
                    LastCheckedAt = DateTime.Now;
                    if (result == null)
                    {
                        LastResult = null;
                        ErrorMessage = string.IsNullOrEmpty(error) ? "检查更新时发生未知错误。" : ("检查更新失败：" + error);
                        State = UpdateSessionState.Error;
                    }
                    else
                    {
                        LastResult = result;
                        ErrorMessage = "";
                        if (result.Kind == UpdateCheckKind.Available) State = UpdateSessionState.Available;
                        else if (result.Kind == UpdateCheckKind.UpToDate) State = UpdateSessionState.UpToDate;
                        else State = UpdateSessionState.Unavailable;
                    }
                    RaiseChanged();
                });
            });
            thread.IsBackground = true;
            thread.Name = "BambooIME update check";
            thread.Start();
        }

        public void StartDownload()
        {
            if (IsDownloadBusy || busyDownload) return;
            if (LastResult == null || !LastResult.CanInstall) return;
            UpdateCheckResult check = LastResult;
            CancellationTokenSource local = new CancellationTokenSource();
            cts = local;
            busyDownload = true;
            CancelRequested = false;
            DownloadedPath = null;
            LastProgress = null;
            ErrorMessage = "";
            State = UpdateSessionState.Downloading;
            RaiseChanged();
            Thread thread = new Thread(delegate()
            {
                string path = null;
                string error = null;
                try
                {
                    path = DownloadWorker(check, UpdatePaths.DownloadsDir, delegate(UpdateDownloadProgress progress)
                    {
                        Post(delegate
                        {
                            if (cts != local) return;
                            LastProgress = progress;
                            if (progress.Stage == UpdateDownloadStage.Verifying && State == UpdateSessionState.Downloading)
                            {
                                State = UpdateSessionState.Verifying;
                                RaiseChanged();
                            }
                            else
                            {
                                RaiseProgress();
                            }
                        });
                    }, local.Token);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { error = ex.Message; }
                Post(delegate
                {
                    if (cts != local) return;
                    cts = null;
                    busyDownload = false;
                    bool cancelled = local.IsCancellationRequested || CancelRequested;
                    try { local.Dispose(); } catch { }
                    if (cancelled)
                    {
                        LastProgress = null;
                        CancelRequested = false;
                        ErrorMessage = "";
                        State = UpdateSessionState.Cancelled;
                        RaiseChanged();
                        return;
                    }
                    if (!string.IsNullOrEmpty(error) || string.IsNullOrEmpty(path))
                    {
                        ErrorMessage = string.IsNullOrEmpty(error) ? "下载未完成，未取得安装包。" : error;
                        State = UpdateSessionState.Error;
                        RaiseChanged();
                        return;
                    }
                    DownloadedPath = path;
                    LastProgress = new UpdateDownloadProgress
                    {
                        Stage = UpdateDownloadStage.Verified, RouteSource = check.DownloadRoutes != null && check.DownloadRoutes.Count > 0 ? check.DownloadRoutes[0].Source : "",
                        RouteIndex = 1, RouteCount = check.DownloadRoutes == null ? 0 : check.DownloadRoutes.Count, Received = check.Manifest.Size, Total = check.Manifest.Size
                    };
                    State = UpdateSessionState.Installing;
                    RaiseChanged();
                    LaunchInstall();
                });
            });
            thread.IsBackground = true;
            thread.Name = "BambooIME update download";
            thread.Start();
        }

        public void CancelDownload()
        {
            if (State != UpdateSessionState.Downloading || cts == null || CancelRequested) return;
            CancelRequested = true;
            try { cts.Cancel(); } catch { }
            RaiseChanged();
        }

        private void LaunchInstall()
        {
            try
            {
                InstallWorker(DownloadedPath, LastResult);
                if (AutoCloseOwner && owner != null && !owner.IsDisposed)
                {
                    try { owner.BeginInvoke(new Action(delegate { if (!owner.IsDisposed) owner.Close(); })); }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                ErrorMessage = "无法启动更新助手：" + ex.Message;
                State = UpdateSessionState.Error;
                RaiseChanged();
            }
        }
    }

    /// <summary>Owner-drawn progress bar with a determinate download mode and an indeterminate checking mode.</summary>
    public sealed class UpdateProgressBar : Control
    {
        private readonly Palette p;
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        private int value;
        private bool marquee;
        private float marqueePosition;

        public int Value
        {
            get { return value; }
            set
            {
                int clamped = Math.Max(0, Math.Min(100, value));
                if (this.value == clamped) return;
                this.value = clamped;
                Invalidate();
            }
        }

        public bool Marquee
        {
            get { return marquee; }
            set
            {
                if (marquee == value) return;
                marquee = value;
                timer.Enabled = marquee && Visible && !IsDisposed;
                Invalidate();
            }
        }

        public UpdateProgressBar(Palette palette)
        {
            p = palette;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Size = new Size(320, 10);
            timer.Interval = 30;
            timer.Tick += delegate
            {
                if (!marquee) return;
                marqueePosition += 0.012f;
                if (marqueePosition > 1f) marqueePosition = 0f;
                Invalidate();
            };
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            timer.Enabled = marquee && Visible && !IsDisposed;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle track = new Rectangle(0, Math.Max(0, (Height - 8) / 2), Math.Max(1, Width - 1), Math.Min(8, Height));
            UiKit.FillRound(g, UiKit.Blend(p.SurfaceAlt, p.Border, 0.55), track, track.Height / 2);
            g.SetClip(UiKit.RoundRect(track, track.Height / 2));
            int fillWidth;
            if (marquee)
            {
                int segment = Math.Max(36, track.Width / 5);
                int travel = Math.Max(0, track.Width - segment);
                float phase = (float)(marqueePosition * (1.0 + 1.0 * segment / Math.Max(1, travel)));
                int x = (int)(-segment + Math.Min(1f, phase) * (track.Width + segment));
                using (SolidBrush brush = new SolidBrush(UiKit.Blend(p.Accent, p.Surface, 0.25)))
                    g.FillRectangle(brush, track.X + x, track.Y, segment, track.Height);
            }
            else if (value > 0)
            {
                fillWidth = Math.Max(1, (int)Math.Round(track.Width * (value / 100.0)));
                using (SolidBrush brush = new SolidBrush(p.Accent))
                    g.FillRectangle(brush, track.X, track.Y, fillWidth, track.Height);
            }
            g.ResetClip();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
