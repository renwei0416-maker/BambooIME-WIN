using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Threading;

namespace BambooIME
{
    public enum WanxiangModelStage { Idle, Probing, Downloading, Done, Failed }

    /// <summary>
    /// 万象 LTS 语法模型（wanxiang-lts-zh-hans.gram）的后台下载（n16k）。
    /// 流程：同时测 CNB 与 GitHub 的模型直链 → 先试更快的一端 → 失败自动换另一端 → 完整落盘后才替换目标文件。
    /// 线程不碰任何界面控件；设置页用 Timer 轮询 Stage / Bytes / Total / Message。
    /// 不做自动部署：下载完成后由设置页提示用户重新部署或重启输入法。
    /// </summary>
    public sealed class WanxiangModelDownloader
    {
        public static readonly WanxiangModelDownloader Current = new WanxiangModelDownloader();

        private readonly object _gate = new object();
        private Thread _thread;
        private volatile bool _cancel;
        private WanxiangModelStage _stage = WanxiangModelStage.Idle;
        private long _bytes;
        private long _total;
        private string _message = "";
        private string _source = "";
        private string _target = "";
        private long _githubMs = -1;
        private long _cnbMs = -1;

        private WanxiangModelDownloader() { }

        public WanxiangModelStage Stage { get { lock (_gate) return _stage; } }
        public long Bytes { get { return _bytes; } }
        public long Total { get { return _total; } }
        public string Message { get { lock (_gate) return _message; } }
        public string Source { get { lock (_gate) return _source; } }
        public string Target { get { lock (_gate) return _target; } }
        public long GitHubMs { get { lock (_gate) return _githubMs; } }
        public long CnbMs { get { lock (_gate) return _cnbMs; } }
        public bool IsBusy { get { WanxiangModelStage s = Stage; return s == WanxiangModelStage.Probing || s == WanxiangModelStage.Downloading; } }
        public double Progress { get { long t = _total; return t > 0 ? Math.Min(1.0, (double)_bytes / t) : 0; } }

        public void Start(string targetPath)
        {
            if (string.IsNullOrEmpty(targetPath)) return;
            lock (_gate)
            {
                if (_stage == WanxiangModelStage.Probing || _stage == WanxiangModelStage.Downloading) return;
                _cancel = false;
                _bytes = 0;
                _total = 0;
                _stage = WanxiangModelStage.Probing;
                _message = "正在探测 CNB 与 GitHub 下载源…";
                _source = "";
                _target = targetPath;
                _githubMs = -1;
                _cnbMs = -1;
                _thread = new Thread(Run);
                _thread.IsBackground = true;
                _thread.Name = "BambooWanxiangModelDownload";
                _thread.Start();
            }
        }

        public void Cancel()
        {
            _cancel = true;
        }

        /// <summary>下载结束后清掉上一次的失败/完成状态（重试或删除模型后调用）。</summary>
        public void Dismiss()
        {
            lock (_gate)
            {
                if (_stage == WanxiangModelStage.Done || _stage == WanxiangModelStage.Failed)
                {
                    _stage = WanxiangModelStage.Idle;
                    _message = "";
                    _bytes = 0;
                    _total = 0;
                }
            }
        }

        /// <summary>
        /// 启用现代 TLS。与 VoiceModelDownloader.EnableModernTls 同理：.NET Framework 4.x 的默认
        /// SecurityProtocol 不含 TLS 1.2，而 CNB 与 GitHub 都要求 TLS 1.2 及以上（n16k）。
        /// </summary>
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
                if (string.IsNullOrEmpty(target)) throw new IOException("未指定模型保存路径");
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                EnableModernTls();
                DataStore.Log("wanxiang model download requested: target=" + target + "; security protocol=" + ServicePointManager.SecurityProtocol);

                // 1) 同时探测两端（各只取 1 字节，Content-Length 不受 Range 影响），取更快的一端作为首选。
                long gh = Probe(WanxiangModel.UrlFor(WanxiangModel.GitHubHost));
                long cnb = Probe(WanxiangModel.UrlFor(WanxiangModel.CnbHost));
                lock (_gate) { _githubMs = gh; _cnbMs = cnb; }
                if (_cancel) throw new OperationCanceledException();
                List<string> urls = WanxiangModel.CandidateUrls(gh, cnb);
                DataStore.Log("wanxiang model probe github=" + gh + "ms cnb=" + cnb + "ms => " + WanxiangModel.HostLabel(WanxiangModel.PreferredHost(gh, cnb)));

                // 2) 按测速顺序下载，任一端失败自动换另一端；两端错误一起带给用户。
                string lastError = "";
                bool ok = false;
                for (int i = 0; i < urls.Count && !ok; i++)
                {
                    if (_cancel) throw new OperationCanceledException();
                    string label = WanxiangModel.HostLabel(urls[i].IndexOf(WanxiangModel.CnbBase, StringComparison.Ordinal) == 0 ? WanxiangModel.CnbHost : WanxiangModel.GitHubHost);
                    lock (_gate)
                    {
                        _source = label;
                        _bytes = 0;
                        _total = 0;
                        _stage = WanxiangModelStage.Downloading;
                        _message = "正在连接 " + label + "…";
                    }
                    long started = Environment.TickCount;
                    try
                    {
                        DownloadOne(urls[i], part);
                        ok = true;
                        DataStore.Log("wanxiang model download OK source=" + label + " bytes=" + _bytes + " elapsed_ms=" + (Environment.TickCount - started));
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        lastError = (lastError.Length == 0 ? "" : lastError + "；") + label + "：" + ex.Message;
                        DataStore.Log("wanxiang model download FAIL source=" + label + " error=" + ex.Message);
                        try { if (File.Exists(part)) File.Delete(part); } catch { }
                    }
                }
                if (!ok) throw new IOException(lastError.Length > 0 ? lastError : "下载失败");
                if (_cancel) throw new OperationCanceledException();

                // 3) 完整文件（Content-Length 已核对）才替换正式文件名；半成品不会留在方案目录里。
                if (File.Exists(target)) File.Delete(target);
                File.Move(part, target);
                lock (_gate)
                {
                    _stage = WanxiangModelStage.Done;
                    _message = "万象模型已下载";
                }
                DataStore.Log("wanxiang model ready: " + target + " bytes=" + _bytes + " source=" + Source);
            }
            catch (Exception ex)
            {
                try { if (File.Exists(part)) File.Delete(part); } catch { }
                bool cancelled = _cancel || ex is ThreadAbortException;
                lock (_gate)
                {
                    _stage = WanxiangModelStage.Failed;
                    _message = cancelled ? "已取消下载。" : ("下载失败：" + ex.Message);
                }
                if (cancelled) DataStore.Log("wanxiang model cancelled: " + target);
                else DataStore.Log("wanxiang model failed: " + ex);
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

        private void DownloadOne(string url, string partPath)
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
                    _message = "正在从 " + _source + " 下载模型…";
                }
                using (Stream input = resp.GetResponseStream())
                using (FileStream output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 17))
                {
                    byte[] buffer = new byte[1 << 17];
                    int n;
                    long got = 0;
                    while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (_cancel) throw new OperationCanceledException();
                        output.Write(buffer, 0, n);
                        got += n;
                        _bytes = got;
                    }
                    output.Flush();
                    if (_cancel) throw new OperationCanceledException();
                    if (total > 0 && got != total)
                        throw new IOException("下载不完整：收到 " + got + " / " + total + " 字节");
                }
            }
        }
    }
}
