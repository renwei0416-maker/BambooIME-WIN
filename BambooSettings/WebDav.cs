using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace BambooIME
{
    /// <summary>WebDAV 同步配置（每个输入方案/profile 一份）。密码用 Windows DPAPI 加密后保存。</summary>
    public class WebDavConfig
    {
        public string Url = "";
        public string RemoteDir = "";
        public string Username = "";
        public string Password = "";
        public string DeviceId = "";
        public string ScheduleMode = "off"; // off / interval / daily
        public int IntervalMinutes = 60;
        public string DailyTime = "08:00";
        public string LastResult = "";
        public string LastSync = "";
        public bool LastOk;
    }

    public static class Dpapi
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct DATA_BLOB { public int cbData; public IntPtr pbData; }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(ref DATA_BLOB pDataIn, string szDataDescr, IntPtr pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);
        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(ref DATA_BLOB pDataIn, IntPtr ppszDataDescr, IntPtr pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);
        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        private static byte[] Transform(byte[] data, bool protect)
        {
            if (data == null || data.Length == 0) return new byte[0];
            DATA_BLOB input = new DATA_BLOB();
            input.pbData = Marshal.AllocHGlobal(data.Length);
            input.cbData = data.Length;
            Marshal.Copy(data, 0, input.pbData, data.Length);
            try
            {
                DATA_BLOB output;
                bool ok = protect
                    ? CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out output)
                    : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out output);
                if (!ok) throw new CryptographicException("DPAPI 调用失败（" + Marshal.GetLastWin32Error() + "）。");
                try
                {
                    byte[] result = new byte[output.cbData];
                    Marshal.Copy(output.pbData, result, 0, output.cbData);
                    return result;
                }
                finally { LocalFree(output.pbData); }
            }
            finally { Marshal.FreeHGlobal(input.pbData); }
        }

        public static string ProtectToBase64(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return Convert.ToBase64String(Transform(Encoding.UTF8.GetBytes(text), true));
        }

        public static string UnprotectFromBase64(string enc)
        {
            if (string.IsNullOrEmpty(enc)) return "";
            try { return Encoding.UTF8.GetString(Transform(Convert.FromBase64String(enc), false)); }
            catch { return ""; }
        }
    }

    public static class WebDavSettings
    {
        public static string ConfigPath(string profileId)
        {
            return Path.Combine(DataStore.InternalDir, "webdav-" + DataStore.SanitizeId(profileId) + ".json");
        }

        public static string StatePath(string profileId)
        {
            return Path.Combine(DataStore.InternalDir, "webdav-state-" + DataStore.SanitizeId(profileId) + ".json");
        }

        public static WebDavConfig Load(string profileId)
        {
            WebDavConfig cfg = new WebDavConfig();
            string path = ConfigPath(profileId);
            try
            {
                if (!File.Exists(path)) return cfg;
                Dictionary<string, object> d = JsonUtil.Parse(File.ReadAllText(path, Encoding.UTF8));
                if (d == null) return cfg;
                cfg.Url = JsonUtil.Str(d, "url", "");
                cfg.RemoteDir = JsonUtil.Str(d, "remote_dir", "");
                cfg.Username = JsonUtil.Str(d, "username", "");
                cfg.Password = Dpapi.UnprotectFromBase64(JsonUtil.Str(d, "password_dpapi", ""));
                cfg.DeviceId = JsonUtil.Str(d, "device_id", "");
                cfg.ScheduleMode = JsonUtil.Str(d, "schedule_mode", "off");
                cfg.IntervalMinutes = JsonUtil.Int(d, "interval_minutes", 60);
                cfg.DailyTime = JsonUtil.Str(d, "daily_time", "08:00");
                cfg.LastResult = JsonUtil.Str(d, "last_result", "");
                cfg.LastSync = JsonUtil.Str(d, "last_sync", "");
                cfg.LastOk = JsonUtil.Str(d, "last_ok", "false") == "true";
            }
            catch { }
            if (cfg.IntervalMinutes < 15) cfg.IntervalMinutes = 15;
            if (cfg.ScheduleMode != "interval" && cfg.ScheduleMode != "daily") cfg.ScheduleMode = "off";
            return cfg;
        }

        public static void Save(string profileId, WebDavConfig cfg)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["url"] = cfg.Url ?? "";
            d["remote_dir"] = cfg.RemoteDir ?? "";
            d["username"] = cfg.Username ?? "";
            d["password_dpapi"] = Dpapi.ProtectToBase64(cfg.Password ?? "");
            d["device_id"] = cfg.DeviceId ?? "";
            d["schedule_mode"] = cfg.ScheduleMode ?? "off";
            d["interval_minutes"] = cfg.IntervalMinutes;
            d["daily_time"] = cfg.DailyTime ?? "08:00";
            d["last_result"] = cfg.LastResult ?? "";
            d["last_sync"] = cfg.LastSync ?? "";
            d["last_ok"] = cfg.LastOk ? "true" : "false";
            Directory.CreateDirectory(DataStore.InternalDir);
            File.WriteAllText(ConfigPath(profileId), JsonUtil.SerializePretty(d), new UTF8Encoding(false));
        }

        public static string NewDeviceId()
        {
            return Guid.NewGuid().ToString("N").Substring(0, 10);
        }

        /// <summary>校验并规范化 Web 地址。返回空串表示无效。</summary>
        public static string NormalizeServer(string raw)
        {
            string s = (raw ?? "").Trim();
            if (s.Length == 0) return "";
            Uri u;
            if (!Uri.TryCreate(s, UriKind.Absolute, out u))
            {
                if (s.Contains("://")) return "";
                if (!Uri.TryCreate("https://" + s, UriKind.Absolute, out u)) return "";
            }
            if (u.Scheme != "http" && u.Scheme != "https") return "";
            if (string.IsNullOrEmpty(u.Host)) return "";
            return u.AbsoluteUri.TrimEnd('/');
        }

        public static string CombineBase(string server, string remoteDir)
        {
            string s = NormalizeServer(server);
            string r = (remoteDir ?? "").Trim().Trim('/', '\\');
            if (s.Length == 0) return "";
            if (r.Length == 0) return s + "/";
            return s + "/" + r.Replace('\\', '/') + "/";
        }
    }

    public class WebDavException : Exception
    {
        public int Status;
        public WebDavException(int status, string message) : base(message) { Status = status; }
    }

    public class WebDavItem
    {
        public string Href = "";
        public string Name = "";
        public bool IsDirectory;
        public string ETag = "";
        public long Size;
        public DateTime ModifiedUtc = DateTime.MinValue;
    }

    /// <summary>精简 WebDAV 客户端：PROPFIND / MKCOL / PUT / GET / DELETE + Basic 认证。</summary>
    public class WebDavClient
    {
        private readonly string _base;
        private readonly string _auth;
        private readonly int _timeout;

        static WebDavClient()
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
        }

        public WebDavClient(string baseUrl, string username, string password, int timeoutMs = 30000)
        {
            _base = (baseUrl ?? "").TrimEnd('/') + "/";
            _timeout = timeoutMs;
            _auth = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes((username ?? "") + ":" + (password ?? "")));
        }

        public static string DescribeCode(int code)
        {
            switch (code)
            {
                case 401: return "用户名或密码被服务器拒绝（401）。";
                case 403: return "服务器拒绝访问（403）。";
                case 404: return "远端路径不存在（404）。";
                case 405: return "服务器不支持该 WebDAV 操作（405）。";
                case 409: return "远端父目录不存在（409）。";
                case 412: return "云端文件已被修改（412）。";
                case 507: return "服务器存储空间不足（507）。";
                default: return "WebDAV 服务器返回错误（" + code + "）。";
            }
        }

        private HttpWebRequest Make(string url, string method)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = _timeout;
            req.ReadWriteTimeout = _timeout;
            req.AllowAutoRedirect = false;
            req.KeepAlive = false;
            req.Proxy = null;
            req.ServicePoint.Expect100Continue = false;
            req.UserAgent = "BambooIME-WebDAV/1.0";
            req.Headers["Authorization"] = _auth;
            return req;
        }

        private HttpWebResponse Send(HttpWebRequest req)
        {
            try { return (HttpWebResponse)req.GetResponse(); }
            catch (WebException ex)
            {
                HttpWebResponse resp = ex.Response as HttpWebResponse;
                if (resp == null)
                {
                    if (ex.Status == WebExceptionStatus.Timeout || ex.Status == WebExceptionStatus.RequestCanceled) throw new WebDavException(0, "连接 WebDAV 服务器超时。");
                    throw new WebDavException(0, "无法连接 WebDAV 服务器：" + ex.Message);
                }
                int code = (int)resp.StatusCode;
                resp.Close();
                throw new WebDavException(code, DescribeCode(code));
            }
        }

        private static byte[] ReadAll(Stream s)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buf = new byte[65536];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                return ms.ToArray();
            }
        }

        private static string TextOf(XmlNode parent, string name)
        {
            foreach (XmlNode n in parent.ChildNodes)
                if (n.LocalName == name && n.NodeType == XmlNodeType.Element) return n.InnerText.Trim();
            return "";
        }

        public List<WebDavItem> Propfind(string url, int depth)
        {
            string body = "<?xml version=\"1.0\" encoding=\"utf-8\"?><d:propfind xmlns:d=\"DAV:\"><d:prop><d:resourcetype/><d:getetag/><d:getcontentlength/><d:getlastmodified/></d:prop></d:propfind>";
            HttpWebRequest req = Make(url, "PROPFIND");
            req.Headers["Depth"] = depth.ToString();
            req.ContentType = "application/xml; charset=utf-8";
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            req.ContentLength = bytes.Length;
            using (Stream rs = req.GetRequestStream()) rs.Write(bytes, 0, bytes.Length);
            List<WebDavItem> list = new List<WebDavItem>();
            using (HttpWebResponse resp = Send(req))
            using (Stream s = resp.GetResponseStream())
            {
                string xml = Encoding.UTF8.GetString(ReadAll(s));
                XmlDocument doc = new XmlDocument();
                doc.LoadXml(xml);
                XmlNamespaceManager ns = new XmlNamespaceManager(doc.NameTable);
                ns.AddNamespace("d", "DAV:");
                foreach (XmlNode node in doc.SelectNodes("//d:response", ns))
                {
                    WebDavItem item = new WebDavItem();
                    string href = TextOf(node, "href");
                    item.Href = href;
                    string path = href;
                    try { path = new Uri(new Uri(_base), href).AbsolutePath; } catch { }
                    try { path = Uri.UnescapeDataString(path); } catch { }
                    string trimmed = path.TrimEnd('/');
                    int slash = trimmed.LastIndexOf('/');
                    item.Name = slash >= 0 ? trimmed.Substring(slash + 1) : trimmed;
                    XmlNode propstat = node.SelectSingleNode("d:propstat[d:prop]", ns);
                    XmlNode prop = propstat != null ? propstat.SelectSingleNode("d:prop", ns) : null;
                    if (prop != null)
                    {
                        foreach (XmlNode c in prop.ChildNodes)
                        {
                            if (c.LocalName == "resourcetype")
                                foreach (XmlNode rt in c.ChildNodes) if (rt.LocalName == "collection") item.IsDirectory = true;
                        }
                        string etag = TextOf(prop, "getetag");
                        if (etag.Length > 0 && etag[0] != '"' && etag[0] != 'W') etag = "\"" + etag + "\"";
                        item.ETag = etag;
                        long size; if (long.TryParse(TextOf(prop, "getcontentlength"), out size)) item.Size = size;
                        string lm = TextOf(prop, "getlastmodified");
                        DateTime dt;
                        if (DateTime.TryParse(lm, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out dt))
                            item.ModifiedUtc = dt.ToUniversalTime();
                    }
                    list.Add(item);
                }
            }
            return list;
        }

        public void Mkcol(string url)
        {
            HttpWebRequest req = Make(url, "MKCOL");
            req.ContentLength = 0;
            try
            {
                using (HttpWebResponse resp = Send(req)) { int c = (int)resp.StatusCode; if (c != 200 && c != 201 && c != 204 && c != 405) throw new WebDavException(c, DescribeCode(c)); }
            }
            catch (WebDavException ex) { if (ex.Status != 405) throw; }
        }

        /// <summary>逐级确认集合存在（不存在则 MKCOL）。</summary>
        public void EnsureCollection(string url)
        {
            Uri target = new Uri(url);
            string[] segs = target.AbsolutePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            string cur = target.Scheme + "://" + target.Authority;
            for (int i = 0; i < segs.Length; i++)
            {
                cur += "/" + segs[i];
                try { Propfind(cur + "/", 0); }
                catch (WebDavException ex)
                {
                    if (ex.Status != 404) throw;
                    Mkcol(cur + "/");
                }
            }
        }

        public WebDavItem Put(string url, byte[] data, string ifMatch, bool createOnly, out int status)
        {
            HttpWebRequest req = Make(url, "PUT");
            if (!string.IsNullOrEmpty(ifMatch)) req.Headers["If-Match"] = ifMatch;
            else if (createOnly) req.Headers["If-None-Match"] = "*";
            req.ContentType = "application/octet-stream";
            req.ContentLength = data.Length;
            using (Stream rs = req.GetRequestStream()) rs.Write(data, 0, data.Length);
            try
            {
                using (HttpWebResponse resp = Send(req))
                {
                    status = (int)resp.StatusCode;
                    WebDavItem item = new WebDavItem();
                    item.ETag = resp.Headers["ETag"] ?? "";
                    item.Size = data.Length;
                    item.ModifiedUtc = DateTime.UtcNow;
                    item.Name = Uri.UnescapeDataString(new Uri(url).AbsolutePath.TrimEnd('/').Split('/')[new Uri(url).AbsolutePath.TrimEnd('/').Split('/').Length - 1]);
                    return item;
                }
            }
            catch (WebDavException ex) { status = ex.Status; throw; }
        }

        public byte[] Get(string url, out WebDavItem item)
        {
            HttpWebRequest req = Make(url, "GET");
            using (HttpWebResponse resp = Send(req))
            using (Stream s = resp.GetResponseStream())
            {
                item = new WebDavItem();
                item.ETag = resp.Headers["ETag"] ?? "";
                item.Size = resp.ContentLength;
                string lm = resp.Headers["Last-Modified"] ?? "";
                DateTime dt;
                if (DateTime.TryParse(lm, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out dt))
                    item.ModifiedUtc = dt.ToUniversalTime();
                return ReadAll(s);
            }
        }

        public void Delete(string url)
        {
            using (HttpWebResponse resp = Send(Make(url, "DELETE"))) { }
        }
    }

    public class DictSyncRecord
    {
        public string LocalDigest = "";
        public string Etag = "";
        public long Modified;
        public long Size;
    }

    public class SyncReport
    {
        public bool Ok = true;
        public int Uploaded, Downloaded, Skipped, Conflicts, Errors;
        public List<string> Lines = new List<string>();
        public string Summary()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("上传 " + Uploaded + "，下载 " + Downloaded + "，跳过 " + Skipped + "，冲突 " + Conflicts + "，错误 " + Errors);
            if (Lines.Count > 0) { sb.AppendLine(); sb.AppendLine(string.Join("\r\n", Lines.ToArray())); }
            return sb.ToString();
        }
    }

    /// <summary>用户词快照的双向同步（移植自万象 WebDAV 判定逻辑），凭据与远端信息分开存放。</summary>
    public static class WebDavSyncEngine
    {
        // 测试可替换导出/导入执行器。
        public static Func<string, string, ToolResult> Export = delegate(string name, string file) { return DictManager.ExportUserDict(name, file); };
        public static Func<string, string, ToolResult> Import = delegate(string name, string file) { return DictManager.ImportUserDict(name, file); };

        private static bool StrongEtag(string e)
        {
            return !string.IsNullOrEmpty(e) && e.Length >= 2 && e[0] == '"' && e[e.Length - 1] == '"';
        }

        private static long Unix(DateTime utc)
        {
            return utc <= new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc) ? 0 : (long)(utc.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        private static string Seg(string s) { return Uri.EscapeDataString(s); }

        /// <summary>
        /// 判断字节是否是 Rime 导出的用户词快照。真实 Rime 1.19 的 export 头为
        /// "# Rime user dictionary export" + #@/db_name、#@/db_type userdb、#@/rime_version、
        /// #@/tick、#@/user_id（backup 为 "# Rime user dictionary" 加同样的头），两者都没有
        /// #@/record_count。因此只认 #@/db_type 声明，并要求整份文本是合法 UTF-8。
        /// 整份解码（而非只取前 8KB）避免截断多字节汉字被误判成非法 UTF-8。
        /// </summary>
        public static bool LooksLikeSnapshot(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return false;
            string text = Encoding.UTF8.GetString(bytes);
            if (text.IndexOf('\uFFFD') >= 0) return false;
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            bool dbType = false;
            for (int i = 0; i < lines.Length; i++)
            {
                string l = lines[i];
                if (i == 0 && l.Length > 0 && l[0] == '\uFEFF') l = l.Substring(1);
                if (l.Length == 0) break;
                if (!l.StartsWith("#")) break;
                if (l.StartsWith("#@/db_type") && l.TrimEnd().EndsWith("userdb")) dbType = true;
            }
            return dbType;
        }

        private static Dictionary<string, DictSyncRecord> LoadState(string profileId)
        {
            Dictionary<string, DictSyncRecord> map = new Dictionary<string, DictSyncRecord>(StringComparer.OrdinalIgnoreCase);
            string path = WebDavSettings.StatePath(profileId);
            try
            {
                if (!File.Exists(path)) return map;
                Dictionary<string, object> root = JsonUtil.Parse(File.ReadAllText(path, Encoding.UTF8));
                Dictionary<string, object> dicts = root == null ? null : JsonUtil.Obj(root, "dicts");
                if (dicts == null) return map;
                foreach (KeyValuePair<string, object> kv in dicts)
                {
                    Dictionary<string, object> o = kv.Value as Dictionary<string, object>;
                    if (o == null) continue;
                    map[kv.Key] = new DictSyncRecord
                    {
                        LocalDigest = JsonUtil.Str(o, "local_digest", ""),
                        Etag = JsonUtil.Str(o, "etag", ""),
                        Modified = JsonUtil.Int(o, "modified", 0),
                        Size = JsonUtil.Int(o, "size", 0)
                    };
                }
            }
            catch { }
            return map;
        }

        private static void SaveState(string profileId, Dictionary<string, DictSyncRecord> map)
        {
            Dictionary<string, object> dicts = new Dictionary<string, object>();
            foreach (KeyValuePair<string, DictSyncRecord> kv in map)
            {
                Dictionary<string, object> o = new Dictionary<string, object>();
                o["local_digest"] = kv.Value.LocalDigest ?? "";
                o["etag"] = kv.Value.Etag ?? "";
                o["modified"] = kv.Value.Modified;
                o["size"] = kv.Value.Size;
                dicts[kv.Key] = o;
            }
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["dicts"] = dicts;
            Directory.CreateDirectory(DataStore.InternalDir);
            File.WriteAllText(WebDavSettings.StatePath(profileId), JsonUtil.SerializePretty(root), new UTF8Encoding(false));
        }

        public static string TestConnection(string server, string remoteDir, string username, string password)
        {
            string s = WebDavSettings.NormalizeServer(server);
            if (s.Length == 0) return "服务器地址无效，请填写以 http:// 或 https:// 开头的 WebDAV 地址。";
            string baseUrl = WebDavSettings.CombineBase(server, remoteDir);
            WebDavClient client = new WebDavClient(baseUrl, username, password);
            try
            {
                List<WebDavItem> items = client.Propfind(baseUrl, 1);
                return "连接成功：远端目录可访问（" + Math.Max(0, items.Count - 1) + " 项）。";
            }
            catch (WebDavException ex)
            {
                if (ex.Status == 404)
                {
                    try { client.Propfind(s + "/", 0); return "连接成功，但远端目录尚不存在；首次同步时会自动创建。"; }
                    catch (WebDavException ex2) { return ex2.Message; }
                }
                return ex.Message;
            }
            catch (Exception ex) { return ex.Message; }
        }

        /// <summary>执行一次完整同步。永不抛出异常；结果写入 SyncReport 与配置文件。</summary>
        public static SyncReport Sync(string profileId, string profileDir)
        {
            SyncReport report = new SyncReport();
            WebDavConfig cfg = WebDavSettings.Load(profileId);
            try
            {
                if (WebDavSettings.NormalizeServer(cfg.Url).Length == 0) { report.Ok = false; report.Lines.Add("尚未配置 WebDAV 服务器地址。"); Finish(profileId, cfg, report); return report; }
                if (string.IsNullOrEmpty(cfg.DeviceId)) { cfg.DeviceId = WebDavSettings.NewDeviceId(); WebDavSettings.Save(profileId, cfg); }
                string baseUrl = WebDavSettings.CombineBase(cfg.Url, cfg.RemoteDir);
                string deviceUrl = baseUrl.TrimEnd('/') + "/" + cfg.DeviceId + "/";
                WebDavClient client = new WebDavClient(baseUrl, cfg.Username, cfg.Password);
                List<UserDictEntry> dicts = DictManager.ListUserDicts(profileDir);
                if (dicts.Count == 0)
                {
                    report.Ok = false;
                    report.Lines.Add("当前方案还没有用户词典（*.userdb）。使用该方案输入并部署后再同步。");
                    Finish(profileId, cfg, report);
                    return report;
                }
                List<WebDavItem> remoteItems;
                try { remoteItems = client.Propfind(deviceUrl, 1); }
                catch (WebDavException ex)
                {
                    if (ex.Status == 404) { client.EnsureCollection(deviceUrl); remoteItems = new List<WebDavItem>(); }
                    else throw;
                }
                Dictionary<string, DictSyncRecord> state = LoadState(profileId);
                string tmpDir = Path.Combine(Path.GetTempPath(), "bamboo-webdav-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tmpDir);
                try
                {
                    foreach (UserDictEntry entry in dicts)
                    {
                        string name = entry.Name;
                        string fileName = name + ".userdb.tsv";
                        string snapshot = Path.Combine(tmpDir, fileName);
                        try
                        {
                            ToolResult er = Export(name, snapshot);
                            if (!er.Ok || !File.Exists(snapshot)) { report.Errors++; report.Lines.Add(name + "：导出本地用户词失败 — " + er.ToMessage()); continue; }
                            string digest = DictManager.Sha256File(snapshot);
                            DictSyncRecord rec;
                            state.TryGetValue(name, out rec);
                            WebDavItem remote = null;
                            foreach (WebDavItem it in remoteItems) if (!it.IsDirectory && string.Equals(it.Name, fileName, StringComparison.OrdinalIgnoreCase)) { remote = it; break; }
                            bool localChanged = rec == null || rec.LocalDigest != digest;
                            bool remoteChanged = rec == null || remote == null || rec.Etag != remote.ETag || rec.Modified != Unix(remote.ModifiedUtc) || rec.Size != remote.Size;
                            if (!localChanged && !remoteChanged) { report.Skipped++; continue; }
                            string itemUrl = deviceUrl + Seg(fileName);
                            // 本地已有且云端缺失时按上传处理，避免把“云端被删”误判成冲突。
                            bool conflict = localChanged && remoteChanged && remote != null;
                            bool upload;
                            if (conflict) upload = Unix(entry.ModifiedUtc) >= Unix(remote.ModifiedUtc);
                            else if (remote == null) upload = true;
                            else upload = localChanged;
                            if (conflict)
                            {
                                report.Conflicts++;
                                report.Lines.Add(name + "：同名两端都变化，按修改时间采用" + (upload ? "本地" : "云端") + "版本。");
                            }
                            if (upload)
                            {
                                byte[] data = File.ReadAllBytes(snapshot);
                                WebDavItem put;
                                int status;
                                try { put = client.Put(itemUrl, data, remote != null ? remote.ETag : null, remote == null, out status); }
                                catch (WebDavException ex)
                                {
                                    report.Errors++;
                                    report.Lines.Add(name + "：上传失败 — " + ex.Message + "（本次未覆盖云端）");
                                    continue;
                                }
                                string etag = put != null ? put.ETag : "";
                                DateTime modified = put != null ? put.ModifiedUtc : DateTime.UtcNow;
                                long size = data.Length;
                                if (string.IsNullOrEmpty(etag))
                                {
                                    try
                                    {
                                        foreach (WebDavItem it in client.Propfind(deviceUrl, 1))
                                            if (!it.IsDirectory && string.Equals(it.Name, fileName, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(it.ETag))
                                            { etag = it.ETag; modified = it.ModifiedUtc; size = it.Size; break; }
                                    }
                                    catch { }
                                }
                                DictSyncRecord nr = new DictSyncRecord { LocalDigest = digest, Etag = etag, Modified = Unix(modified), Size = size };
                                state[name] = nr;
                                report.Uploaded++;
                            }
                            else
                            {
                                WebDavItem got;
                                byte[] data = client.Get(itemUrl, out got);
                                if (!LooksLikeSnapshot(data)) { report.Errors++; report.Lines.Add(name + "：云端文件不是有效的用户词快照，已跳过导入。"); continue; }
                                string backupError;
                                string backup = DictManager.SnapshotBeforeChange(name, out backupError);
                                if (backup == null) { report.Errors++; report.Lines.Add(name + "：下载前自动备份失败，已取消导入 — " + backupError); continue; }
                                string download = Path.Combine(tmpDir, name + ".download.tsv");
                                File.WriteAllBytes(download, data);
                                ToolResult ir = Import(name, download);
                                if (!ir.Ok) { report.Errors++; report.Lines.Add(name + "：导入云端快照失败 — " + ir.ToMessage()); continue; }
                                string afterFile = Path.Combine(tmpDir, name + ".after.tsv");
                                ToolResult er2 = Export(name, afterFile);
                                string newDigest = (er2.Ok && File.Exists(afterFile)) ? DictManager.Sha256File(afterFile) : DictManager.Sha256File(download);
                                state[name] = new DictSyncRecord
                                {
                                    LocalDigest = newDigest,
                                    Etag = string.IsNullOrEmpty(got.ETag) ? (remote != null ? remote.ETag : "") : got.ETag,
                                    Modified = remote != null ? Unix(remote.ModifiedUtc) : Unix(got.ModifiedUtc),
                                    Size = data.Length
                                };
                                report.Downloaded++;
                            }
                            SaveState(profileId, state);
                        }
                        catch (WebDavException ex) { report.Errors++; report.Lines.Add(name + "：" + ex.Message); }
                        catch (Exception ex) { report.Errors++; report.Lines.Add(name + "：" + ex.Message); }
                    }
                }
                finally { try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { } }
                report.Ok = report.Errors == 0;
                Finish(profileId, cfg, report);
            }
            catch (WebDavException ex)
            {
                report.Ok = false; report.Errors++; report.Lines.Add(ex.Message);
                Finish(profileId, cfg, report);
            }
            catch (Exception ex)
            {
                report.Ok = false; report.Errors++; report.Lines.Add("同步失败：" + ex.Message);
                Finish(profileId, cfg, report);
            }
            return report;
        }

        private static void Finish(string profileId, WebDavConfig cfg, SyncReport report)
        {
            cfg.LastOk = report.Ok;
            cfg.LastResult = report.Summary();
            cfg.LastSync = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            try { WebDavSettings.Save(profileId, cfg); } catch { }
            try { DataStore.Log("webdav-sync [" + profileId + "]: " + report.Summary().Replace("\r\n", " | ")); } catch { }
        }

        public static int RunHeadless(string profileId)
        {
            try
            {
                string pid = string.IsNullOrEmpty(profileId) ? DictManager.ActiveProfileId() : profileId;
                string dir = DictManager.ProfileDir(pid);
                if (!Directory.Exists(dir)) return 2;
                SyncReport r = Sync(pid, dir);
                return r.Ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                try { DataStore.Log("webdav-sync headless failed: " + ex); } catch { }
                return 1;
            }
        }
    }

    /// <summary>定时同步：使用当前用户的 Windows 计划任务调用 `BambooSettings.exe /webdav-sync`（隔离根下不改系统任务）。</summary>
    public static class WebDavSchedule
    {
        public static string TaskName(string profileId)
        {
            return "BambooIME WebDAV Sync (" + DataStore.SanitizeId(profileId) + ")";
        }

        public static bool IsIsolated { get { return DataStore.HasRootOverride; } }

        public static string Apply(string profileId, WebDavConfig cfg)
        {
            string name = TaskName(profileId);
            if (IsIsolated) return "隔离模式（BAMBOOIME_ROOT）：已保存定时设置，未改动系统计划任务。";
            string exe = Path.Combine(DataStore.InstallDir, "BambooSettings.exe");
            if (cfg.ScheduleMode == "off")
            {
                Run("schtasks.exe", "/Delete /TN " + DictManager.QuoteArg(name) + " /F", true);
                return "定时同步已关闭。";
            }
            string mode;
            if (cfg.ScheduleMode == "interval")
                mode = "/SC MINUTE /MO " + Math.Max(15, cfg.IntervalMinutes).ToString();
            else
                mode = "/SC DAILY /ST " + cfg.DailyTime;
            string tr = "\"" + exe + "\" /webdav-sync " + profileId;
            string args = "/Create /F /TN " + DictManager.QuoteArg(name) + " " + mode + " /TR " + DictManager.QuoteArg(tr);
            string output;
            bool ok = Run("schtasks.exe", args, false, out output);
            if (!ok) return "创建 Windows 计划任务失败：" + output.Trim();
            return "已更新 Windows 计划任务：" + name + "（" + (cfg.ScheduleMode == "interval" ? "每 " + Math.Max(15, cfg.IntervalMinutes) + " 分钟" : "每天 " + cfg.DailyTime) + "）。";
        }

        private static bool Run(string exe, string args, bool ignoreFailure) { string o; return Run(exe, args, ignoreFailure, out o); }

        private static bool Run(string exe, string args, bool ignoreFailure, out string output)
        {
            output = "";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                    p.WaitForExit(20000);
                    bool ok = p.ExitCode == 0;
                    return ok || ignoreFailure;
                }
            }
            catch (Exception ex) { output = ex.Message; return ignoreFailure; }
        }
    }
}
