using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Threading;

namespace BambooIME
{
    public enum EmojiFontStage { Idle, Probing, Downloading, Verifying, Done, Failed }

    /// <summary>
    /// 符号面板表情字体（Noto Color Emoji，n52）的后台下载。
    /// 流程：探测 CNB 与 GitHub 的字体直链 → 先试更快的一端 → 任一端失败或校验不通过自动换另一端
    /// → 大小与 SHA-256 都匹配才替换正式文件（先写 .download 半成品，校验通过后改名）。
    /// 线程不碰任何界面控件；设置页用 Timer 轮询 Stage / Bytes / Total / Speed / Message。
    /// </summary>
    public sealed class EmojiFontDownloader
    {
        public static readonly EmojiFontDownloader Current = new EmojiFontDownloader();

        private readonly object _gate = new object();
        private Thread _thread;
        private volatile bool _cancel;
        private EmojiFontStage _stage = EmojiFontStage.Idle;
        private long _bytes;
        private long _total;
        private long _speed;
        private string _message = "";
        private string _source = "";
        private string _target = "";
        private long _githubMs = -1;
        private long _cnbMs = -1;

        private EmojiFontDownloader() { }

        public EmojiFontStage Stage { get { lock (_gate) return _stage; } }
        public long Bytes { get { return _bytes; } }
        public long Total { get { return _total; } }
        /// <summary>本次下载的平均速度（字节 / 秒），尚未开始或已结束时为 0。</summary>
        public long Speed { get { lock (_gate) return _speed; } }
        public string Message { get { lock (_gate) return _message; } }
        public string Source { get { lock (_gate) return _source; } }
        public string Target { get { lock (_gate) return _target; } }
        public long GitHubMs { get { lock (_gate) return _githubMs; } }
        public long CnbMs { get { lock (_gate) return _cnbMs; } }
        public bool IsBusy
        {
            get
            {
                EmojiFontStage s = Stage;
                return s == EmojiFontStage.Probing || s == EmojiFontStage.Downloading || s == EmojiFontStage.Verifying;
            }
        }
        public double Progress { get { long t = _total; return t > 0 ? Math.Min(1.0, (double)_bytes / t) : 0; } }

        public void Start(string targetPath)
        {
            if (string.IsNullOrEmpty(targetPath)) return;
            lock (_gate)
            {
                if (_stage == EmojiFontStage.Probing || _stage == EmojiFontStage.Downloading || _stage == EmojiFontStage.Verifying) return;
                _cancel = false;
                _bytes = 0;
                _total = 0;
                _speed = 0;
                _stage = EmojiFontStage.Probing;
                _message = "正在探测 GitHub 与 CNB 下载源…";
                _source = "";
                _target = targetPath;
                _githubMs = -1;
                _cnbMs = -1;
                _thread = new Thread(Run);
                _thread.IsBackground = true;
                _thread.Name = "BambooEmojiFontDownload";
                _thread.Start();
            }
        }

        public void Cancel()
        {
            _cancel = true;
        }

        /// <summary>下载结束后清掉上一次的失败/完成状态（重试或移除字体后调用）。</summary>
        public void Dismiss()
        {
            lock (_gate)
            {
                if (_stage == EmojiFontStage.Done || _stage == EmojiFontStage.Failed)
                {
                    _stage = EmojiFontStage.Idle;
                    _message = "";
                    _bytes = 0;
                    _total = 0;
                    _speed = 0;
                }
            }
        }

        /// <summary>启用现代 TLS：.NET Framework 4.x 默认不含 TLS 1.2，而 CNB 与 GitHub 都要求 TLS 1.2 及以上。</summary>
        internal static void EnableModernTls()
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; }
            catch (NotSupportedException) { }
            catch (Exception) { }
        }

        private void Run()
        {
            string target;
            lock (_gate) target = _target;
            string part = target + ".download";
            try
            {
                if (string.IsNullOrEmpty(target)) throw new IOException("未指定字体保存路径");
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                EnableModernTls();
                DataStore.Log("emoji font download requested: target=" + target + "; security protocol=" + ServicePointManager.SecurityProtocol);

                // 1) 依次探测两端（各只取 1 字节），取更快的一端作为首选。
                long gh = Probe(EmojiFont.UrlFor(EmojiFont.GitHubHost));
                long cnb = Probe(EmojiFont.UrlFor(EmojiFont.CnbHost));
                lock (_gate) { _githubMs = gh; _cnbMs = cnb; }
                if (_cancel) throw new OperationCanceledException();
                List<string> urls = EmojiFont.CandidateUrls(gh, cnb);
                DataStore.Log("emoji font probe github=" + gh + "ms cnb=" + cnb + "ms => " + EmojiFont.HostLabel(EmojiFont.PreferredHost(gh, cnb)));

                // 2) 按测速顺序下载并校验，任一端失败自动换另一端；两端错误一起带给用户。
                string lastError = "";
                bool ok = false;
                for (int i = 0; i < urls.Count && !ok; i++)
                {
                    if (_cancel) throw new OperationCanceledException();
                    bool cnbHost = urls[i].IndexOf(EmojiFont.CnbBase, StringComparison.Ordinal) == 0;
                    string label = EmojiFont.HostLabel(cnbHost ? EmojiFont.CnbHost : EmojiFont.GitHubHost);
                    lock (_gate)
                    {
                        _source = label;
                        _bytes = 0;
                        _total = 0;
                        _speed = 0;
                        _stage = EmojiFontStage.Downloading;
                        _message = "正在连接 " + label + "…";
                    }
                    long started = Environment.TickCount;
                    try
                    {
                        DownloadOne(urls[i], part, label);
                        if (_cancel) throw new OperationCanceledException();
                        lock (_gate)
                        {
                            _stage = EmojiFontStage.Verifying;
                            _message = "正在校验字体文件…";
                        }
                        // 3) 大小与 SHA-256 都要与发布资产一致，才允许替换正式文件。
                        string problem = EmojiFont.Verify(part);
                        if (problem != null) throw new IOException(problem);
                        if (_cancel) throw new OperationCanceledException();
                        lock (_gate)
                        {
                            _speed = 0;
                            if (File.Exists(target)) File.Delete(target);
                            File.Move(part, target);
                            _stage = EmojiFontStage.Done;
                            _message = "表情字体已下载并通过校验";
                        }
                        DataStore.Log("emoji font download OK source=" + label + " bytes=" + _bytes + " elapsed_ms=" + (Environment.TickCount - started) + " sha256=" + EmojiFont.ExpectedSha256);
                        ok = true;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        lastError = (lastError.Length == 0 ? "" : lastError + "；") + label + "：" + ex.Message;
                        DataStore.Log("emoji font download FAIL source=" + label + " error=" + ex.Message);
                        try { if (File.Exists(part)) File.Delete(part); } catch { }
                    }
                }
                if (!ok) throw new IOException(lastError.Length > 0 ? lastError : "下载失败");
            }
            catch (Exception ex)
            {
                try { if (File.Exists(part)) File.Delete(part); } catch { }
                bool cancelled = _cancel || ex is ThreadAbortException;
                lock (_gate)
                {
                    _speed = 0;
                    if (cancelled)
                    {
                        // 取消不算失败：回到 Idle，保住原有已安装的字体，界面按当前文件状态显示并在标题里提示已取消。
                        _stage = EmojiFontStage.Idle;
                        _bytes = 0;
                        _total = 0;
                        _message = "已取消下载。";
                    }
                    else
                    {
                        _stage = EmojiFontStage.Failed;
                        _message = "下载失败：" + ex.Message;
                    }
                }
                if (cancelled) DataStore.Log("emoji font cancelled: " + target);
                else DataStore.Log("emoji font failed: " + ex);
            }
        }

        /// <summary>探测某端是否可用并返回耗时（毫秒）；不可用或超时返回 -1。只读 1 字节，不下载整个文件。</summary>
        private static long Probe(string url)
        {
            try
            {
                Stopwatch sw = Stopwatch.StartNew();
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.AddRange(0, 0);
                req.Timeout = 4000;
                req.ReadWriteTimeout = 6000;
                req.AllowAutoRedirect = true;
                req.UserAgent = SchemeNet.UserAgent;
                req.Accept = "*/*";
                req.AutomaticDecompression = DecompressionMethods.None;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    sw.Stop();
                    int code = (int)resp.StatusCode;
                    if (code == 200 || code == 206) return (long)sw.ElapsedMilliseconds;
                    return -1;
                }
            }
            catch { return -1; }
        }

        private void DownloadOne(string url, string partPath, string label)
        {
            EnableModernTls();
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.UserAgent = SchemeNet.UserAgent;
            req.Accept = "*/*";
            req.Timeout = 20000;
            req.ReadWriteTimeout = 45000;
            req.AllowAutoRedirect = true;
            req.AutomaticDecompression = DecompressionMethods.None;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            {
                int code = (int)resp.StatusCode;
                if (code != 200 && code != 206) throw new IOException("HTTP " + code);
                long total = resp.ContentLength;
                lock (_gate)
                {
                    _total = total;
                    _bytes = 0;
                    _speed = 0;
                    _message = "正在从 " + label + " 下载字体…";
                }
                using (Stream input = resp.GetResponseStream())
                using (FileStream output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 17))
                {
                    byte[] buffer = new byte[1 << 17];
                    int n;
                    long got = 0;
                    Stopwatch since = Stopwatch.StartNew();
                    while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (_cancel) throw new OperationCanceledException();
                        output.Write(buffer, 0, n);
                        got += n;
                        _bytes = got;
                        double seconds = since.Elapsed.TotalSeconds;
                        if (seconds >= 0.2) _speed = (long)(got / seconds);
                    }
                    output.Flush();
                    if (_cancel) throw new OperationCanceledException();
                    if (total > 0 && got != total)
                        throw new IOException("下载不完整：收到 " + got + " / " + total + " 字节");
                    lock (_gate) { _speed = 0; }
                }
            }
        }
    }
}
