using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace BambooIME
{
    public enum VoiceDownloadStage { Idle, Downloading, Verifying, Extracting, Ready, Failed }

    /// <summary>
    /// 离线语音模型的下载 / 校验 / 解压安装。整个过程在后台线程执行，设置页通过定时器轮询进度。
    /// 任何一步失败都不会污染 ModelsDir；半成品只会留在 DownloadsDir 中并在失败后清理。
    /// </summary>
    public sealed class VoiceModelDownloader
    {
        public static readonly VoiceModelDownloader Current = new VoiceModelDownloader();

        private readonly object _gate = new object();
        private Thread _thread;
        private volatile bool _cancel;
        private VoiceDownloadStage _stage = VoiceDownloadStage.Idle;
        private long _bytes;
        private long _total;
        private string _message = "";
        private string _source = "";
        private DateTime _finishedAt = DateTime.MinValue;

        private VoiceModelDownloader() { }

        public VoiceDownloadStage Stage { get { lock (_gate) return _stage; } }
        public long Bytes { get { return _bytes; } }
        public long Total { get { return _total; } }
        public string Message { get { lock (_gate) return _message; } }
        public string Source { get { lock (_gate) return _source; } }
        public bool IsBusy { get { VoiceDownloadStage s = Stage; return s == VoiceDownloadStage.Downloading || s == VoiceDownloadStage.Verifying || s == VoiceDownloadStage.Extracting; } }
        public double Progress { get { long t = _total; return t > 0 ? Math.Min(1.0, (double)_bytes / t) : 0; } }

        public void Start()
        {
            lock (_gate)
            {
                if (_stage == VoiceDownloadStage.Downloading || _stage == VoiceDownloadStage.Verifying || _stage == VoiceDownloadStage.Extracting) return;
                _cancel = false;
                _bytes = 0;
                _total = VoiceInfo.ModelArchiveSize;
                _stage = VoiceDownloadStage.Downloading;
                _message = "准备下载语音模型…";
                _source = "";
                _thread = new Thread(Run);
                _thread.IsBackground = true;
                _thread.Name = "BambooVoiceModelDownload";
                _thread.Start();
            }
        }

        public void Cancel()
        {
            _cancel = true;
        }

        /// <summary>等待后台线程结束（退出设置中心时调用，最多等 3 秒）。</summary>
        public void Shutdown()
        {
            Cancel();
            Thread t;
            lock (_gate) t = _thread;
            if (t != null && t.IsAlive) t.Join(3000);
        }

        /// <summary>删除已安装的离线模型与缓存的压缩包；正在下载时先取消。</summary>
        public static void DeleteInstalled()
        {
            Current.Cancel();
            Thread.Sleep(80);
            try { if (Directory.Exists(VoicePaths.ModelDir)) Directory.Delete(VoicePaths.ModelDir, true); } catch { }
            try
            {
                if (Directory.Exists(VoicePaths.DownloadsDir))
                {
                    foreach (string f in Directory.GetFiles(VoicePaths.DownloadsDir, "sherpa-480ms.tar.bz2*")) { try { File.Delete(f); } catch { } }
                }
            }
            catch { }
        }

        private void SetStage(VoiceDownloadStage stage, string message)
        {
            lock (_gate) { _stage = stage; _message = message; if (stage == VoiceDownloadStage.Ready || stage == VoiceDownloadStage.Failed) _finishedAt = DateTime.UtcNow; }
        }

        private void Run()
        {
            string archive = null;
            try
            {
                Directory.CreateDirectory(VoicePaths.DownloadsDir);
                Directory.CreateDirectory(VoicePaths.LogsDir);
                // 下载线程是独立入口：先启用 TLS 1.2，再记录真正生效的协议（n15a3）。
                EnableModernTls();
                Log("voice model download requested; security protocol=" + ServicePointManager.SecurityProtocol);
                string part = Path.Combine(VoicePaths.DownloadsDir, VoiceInfo.ModelArchiveName + ".part");
                archive = Path.Combine(VoicePaths.DownloadsDir, VoiceInfo.ModelArchiveName);
                string lastError = "下载失败";
                StringBuilder errors = new StringBuilder();
                bool downloaded = false;
                string[] urls = VoiceInfo.DownloadUrls;
                for (int i = 0; i < urls.Length && !downloaded; i++)
                {
                    if (_cancel) throw new OperationCanceledException();
                    string label = i == 0 ? "CNB 镜像" : "GitHub";
                    try
                    {
                        lock (_gate) { _source = label; _message = "正在连接 " + label + "…"; }
                        DownloadOne(urls[i], label, part);
                        downloaded = true;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        // 两个来源都失败时把两边的错误一起带给用户，方便判断是网络还是镜像问题。
                        if (errors.Length > 0) errors.Append("；");
                        errors.Append(label + " 下载失败：" + ex.Message);
                        lastError = errors.ToString();
                        Log("download " + urls[i] + " failed: " + ex);
                        try { if (File.Exists(part)) File.Delete(part); } catch { }
                    }
                }
                if (!downloaded) throw new IOException(lastError);
                if (_cancel) throw new OperationCanceledException();

                // 校验大小与 SHA-256
                SetStage(VoiceDownloadStage.Verifying, "正在校验模型完整性（SHA-256）…");
                FileInfo fi = new FileInfo(part);
                if (fi.Length != VoiceInfo.ModelArchiveSize)
                    throw new IOException("模型大小不符（期望 " + VoiceInfo.ModelArchiveSize + " 字节，实际 " + fi.Length + " 字节）。");
                string hash;
                using (FileStream fs = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
                using (SHA256 sha = SHA256.Create())
                {
                    byte[] buffer = new byte[1 << 20];
                    int n;
                    while ((n = fs.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (_cancel) throw new OperationCanceledException();
                        sha.TransformBlock(buffer, 0, n, null, 0);
                    }
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    hash = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                }
                if (!string.Equals(hash, VoiceInfo.ModelArchiveSha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("模型 SHA-256 校验不通过，已拒绝安装。");
                if (_cancel) throw new OperationCanceledException();
                if (File.Exists(archive)) File.Delete(archive);
                File.Move(part, archive);

                // 解压到临时目录
                SetStage(VoiceDownloadStage.Extracting, "正在解压模型（约 588 MB，请稍候）…");
                string tempDir = Path.Combine(VoicePaths.DownloadsDir, "extract-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                try
                {
                    ExtractArchive(archive, tempDir);
                    if (_cancel) throw new OperationCanceledException();
                    string srcDir = VoiceModels.FindCompleteDirectory(tempDir);
                    if (srcDir == null) throw new IOException("压缩包中未找到完整的 Sherpa 模型文件（encoder / decoder / joiner / tokens.txt）。");
                    string[] files = VoiceModels.FilesToInstall(srcDir);
                    string staging = Path.Combine(VoicePaths.VoiceDir, "models", "sherpa-480ms.installing");
                    if (Directory.Exists(staging)) Directory.Delete(staging, true);
                    Directory.CreateDirectory(staging);
                    foreach (string name in files)
                    {
                        if (_cancel) throw new OperationCanceledException();
                        File.Copy(Path.Combine(srcDir, name), Path.Combine(staging, name), true);
                    }
                    // 写 manifest（标记安装时间与来源，便于诊断）
                    StringBuilder sb = new StringBuilder();
                    sb.Append("{\n  \"id\": \"").Append(VoiceInfo.ModelId).Append("\",\n");
                    sb.Append("  \"archive\": \"").Append(VoiceInfo.ModelArchiveName).Append("\",\n");
                    sb.Append("  \"archive_sha256\": \"").Append(hash).Append("\",\n");
                    sb.Append("  \"archive_size\": ").Append(VoiceInfo.ModelArchiveSize).Append(",\n");
                    sb.Append("  \"source\": \"").Append(JsonEscape(Source)).Append("\",\n");
                    sb.Append("  \"installed_at\": \"").Append(DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")).Append("\",\n");
                    sb.Append("  \"files\": [");
                    for (int i = 0; i < files.Length; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        sb.Append("\"").Append(JsonEscape(files[i])).Append("\"");
                    }
                    sb.Append("]\n}\n");
                    File.WriteAllText(Path.Combine(staging, "model.json"), sb.ToString(), new UTF8Encoding(false));
                    if (_cancel) throw new OperationCanceledException();
                    if (Directory.Exists(VoicePaths.ModelDir)) Directory.Delete(VoicePaths.ModelDir, true);
                    Directory.Move(staging, VoicePaths.ModelDir);
                }
                finally
                {
                    try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
                }
                try { File.Delete(archive); } catch { }
                SetStage(VoiceDownloadStage.Ready, "离线语音模型已就绪");
                Log("voice model installed: " + VoiceInfo.ModelId + " (" + filesCountText() + ")");
            }
            catch (Exception ex)
            {
                bool cancelled = _cancel || ex is ThreadAbortException;
                if (cancelled) SetStage(VoiceDownloadStage.Failed, "已取消下载。");
                else
                {
                    SetStage(VoiceDownloadStage.Failed, ex is IOException ? ex.Message : "安装失败：" + ex.Message);
                    Log("install failed: " + ex);
                }
                try
                {
                    string part = Path.Combine(VoicePaths.DownloadsDir, VoiceInfo.ModelArchiveName + ".part");
                    if (File.Exists(part)) File.Delete(part);
                }
                catch { }
            }
        }

        private string filesCountText() { return "ok"; }

        /// <summary>
        /// 启用现代 TLS。.NET Framework 4.x 的 ServicePointManager.SecurityProtocol 默认只有
        /// Ssl3 | Tls，而 CNB 镜像与 GitHub 的下载地址都要求 TLS 1.2 及以上，直接用
        /// HttpWebRequest 会握手失败（“请求被中止: 未能创建 SSL/TLS 安全通道”）。设置中心的
        /// 其它联网模块各自启用过 TLS，模型下载线程是独立入口，必须在这里也显式打开（n15a3）。
        /// </summary>
        internal static void EnableModernTls()
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; }
            catch (NotSupportedException) { }
            catch (Exception) { }
        }

        private void DownloadOne(string url, string label, string partPath)
        {
            EnableModernTls();
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "BambooIME-Win";
            req.Timeout = 30000;
            req.ReadWriteTimeout = 60000;
            req.AllowAutoRedirect = true;
            req.Accept = "*/*";
            req.AutomaticDecompression = DecompressionMethods.None;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            {
                if (resp.StatusCode != HttpStatusCode.OK)
                    throw new IOException("HTTP " + (int)resp.StatusCode);
                long total = resp.ContentLength;
                if (total > 0) _total = total;
                using (Stream input = resp.GetResponseStream())
                using (FileStream output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 17))
                {
                    byte[] buffer = new byte[1 << 17];
                    int n;
                    while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (_cancel) throw new OperationCanceledException();
                        output.Write(buffer, 0, n);
                        _bytes += n;
                        lock (_gate)
                        {
                            _stage = VoiceDownloadStage.Downloading;
                            _message = "正在从 " + label + " 下载模型…";
                        }
                    }
                }
            }
        }

        /// <summary>
        /// 解压 .tar.bz2 模型包。.tar.bz2 是两层格式；Windows 自带的 bsdtar 3.3.2 处理 bzip2 时
        /// 需要外部 bzip2.exe（系统并不自带），会报 “Can't initialize filter; unable to run program
        /// "bzip2 -d"”。安装包与输出目录随附 7z.exe / 7z.dll，改由 7z 先把 .bz2 还原成 .tar，
        /// 再把 .tar 解到目标目录（n15a3）。
        /// </summary>
        private static void ExtractArchive(string archive, string targetDir)
        {
            string sevenZip = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "7z.exe");
            if (File.Exists(sevenZip))
            {
                Run7zExtract(sevenZip, archive, targetDir);
                return;
            }
            RunTar(archive, targetDir);
        }

        private static void Run7zExtract(string sevenZip, string archive, string targetDir)
        {
            string tempDir = Path.Combine(Path.GetDirectoryName(targetDir), "unbz-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                Run7z(sevenZip, "x \"" + archive + "\" -o\"" + tempDir + "\" -y -bd", "解压模型（.bz2 → .tar）");
                string inner = null;
                foreach (string f in Directory.GetFiles(tempDir, "*.tar")) { inner = f; break; }
                if (inner == null) throw new IOException("解压 .bz2 后未找到 .tar 中间文件。");
                Run7z(sevenZip, "x \"" + inner + "\" -o\"" + targetDir + "\" -y -bd", "解压模型（.tar）");
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void Run7z(string sevenZip, string arguments, string stage)
        {
            ProcessStartInfo psi = new ProcessStartInfo(sevenZip, arguments);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardError = true;
            psi.RedirectStandardOutput = true;
            using (Process p = Process.Start(psi))
            {
                if (p == null) throw new IOException("无法启动 7z.exe");
                StringBuilder err = new StringBuilder();
                StringBuilder output = new StringBuilder();
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) err.AppendLine(e.Data); };
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null && output.Length < 4096) output.AppendLine(e.Data); };
                p.BeginErrorReadLine();
                p.BeginOutputReadLine();
                while (!p.WaitForExit(500))
                {
                    if (VoiceModelDownloader.Current._cancel)
                    {
                        try { p.Kill(); } catch { }
                        throw new OperationCanceledException();
                    }
                }
                p.WaitForExit();
                if (p.ExitCode > 1)
                {
                    string detail = err.ToString().Trim();
                    if (detail.Length == 0) detail = output.ToString().Trim();
                    throw new IOException(stage + "失败（7z 退出码 " + p.ExitCode + "）：" + detail);
                }
            }
        }

        private static void RunTar(string archive, string targetDir)
        {
            string tar = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
            if (!File.Exists(tar)) throw new IOException("系统缺少 tar.exe（需要 Windows 10 1803 或更高版本）。");
            ProcessStartInfo psi = new ProcessStartInfo(tar, "-xjf \"" + archive + "\" -C \"" + targetDir + "\"");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardError = true;
            psi.RedirectStandardOutput = true;
            psi.WorkingDirectory = targetDir;
            using (Process p = Process.Start(psi))
            {
                if (p == null) throw new IOException("无法启动 tar.exe");
                StringBuilder err = new StringBuilder();
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) err.AppendLine(e.Data); };
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) { };
                p.BeginErrorReadLine();
                p.BeginOutputReadLine();
                while (!p.WaitForExit(500))
                {
                    if (VoiceModelDownloader.Current._cancel)
                    {
                        try { p.Kill(); } catch { }
                        throw new OperationCanceledException();
                    }
                }
                p.WaitForExit();
                if (p.ExitCode != 0) throw new IOException("解压失败（tar 退出码 " + p.ExitCode + "）：" + err.ToString().Trim());
            }
        }

        private static string JsonEscape(string s)
        {
            if (s == null) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static void Log(string line)
        {
            try
            {
                Directory.CreateDirectory(VoicePaths.LogsDir);
                string file = Path.Combine(VoicePaths.LogsDir, "voice-download.log");
                DataRetention.RotateLog(file);
                File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + line + Environment.NewLine, new UTF8Encoding(false));
            }
            catch { }
        }
    }
}
