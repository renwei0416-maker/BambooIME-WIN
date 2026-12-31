using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Cache;
using System.Text;
using System.Threading;

namespace BambooIME
{
    /// <summary>一份由滚动数据 Release 发布的词库（内置原始词典或可选扩展词典）。</summary>
    public sealed class WanxiangExtraEntry
    {
        public string Id = "";
        public string Kind = "";
        public string Name = "";
        public string Purpose = "";
        public string Path = "";
        public string Asset = "";
        public string TargetBase = "";
        public string TargetPro = "";
        public long Size;
        public string Sha256 = "";
        public string UrlGithub = "";
        public string UrlCnb = "";

        public bool IsBuiltin { get { return string.Equals(Kind, "builtin", StringComparison.Ordinal); } }
        public bool IsExtra { get { return string.Equals(Kind, "extra", StringComparison.Ordinal); } }
        public bool IsBamboo { get { return string.Equals(Kind, "bamboo", StringComparison.Ordinal); } }

        public WanxiangExtraEntry Copy()
        {
            return (WanxiangExtraEntry)MemberwiseClone();
        }
    }

    public sealed class WanxiangExtrasState
    {
        public int Format = 1;
        public string TargetId = "";
        public string AuxCode = "";
        public List<string> Enabled = new List<string>();
        public List<WanxiangExtraEntry> Entries = new List<WanxiangExtraEntry>();
        /// <summary>每个安装目标文件上次采用的清单源 SHA-256（键为词库 id）。派生文件无法用自身字节与原始表指纹比较。</summary>
        public Dictionary<string, string> Sources = new Dictionary<string, string>(StringComparer.Ordinal);
        /// <summary>用户是否已经对 BambooIME 自有词库做过显式选择（默认启用，首次提交后记录实际勾选）。</summary>
        public bool BambooDecided;
    }

    /// <summary>手动“更新并部署”的结果。</summary>
    public sealed class WanxiangDictOutcome
    {
        public bool Ok;
        public bool Changed;
        public bool Restored;
        public bool Deployed;
        public string Error = "";
        public string Warning = "";
        public int BuiltinUpdated;
        public int ExtrasUpdated;
        public int BambooUpdated;
        public int Downloaded;
        public int FilesWritten;
    }

    /// <summary>下载/构建阶段回调：phase=download 时 index/total 表示第几份（从 1 开始），done/totalBytes 为字节进度。</summary>
    public delegate void WanxiangDictProgress(string phase, int index, int total, string name, long done, long totalBytes);

    /// <summary>
    /// 万象词库数据端约定：滚动 Release 发布 11 份内置原始词库、7 份可选扩展词典与 BambooIME 自有词库（BambooUpdate、BambooPopular），
    /// 固定普通文件名；Pro 的派生文件（内置 7 份 + 自有词库）按当前辅助码在本地生成；
    /// 一份统一清单记录每个文件的路径、大小与完整 SHA-256。清单不记录自身哈希，客户端通过双源读取、
    /// 防缓存参数与逐文件校验保证下载内容可信。
    /// </summary>
    public static partial class WanxiangExtras
    {
        public const string ManifestFormat = "bamboo.wanxiang.dicts-manifest/2";
        public const string ReleaseTag = "dicts";
        public const string ManifestGitHub = "https://github.com/renwei0416-maker/Bamboo_wanxiang/releases/download/dicts/wanxiang-dicts.json";
        public const string ManifestCnb = "https://cnb.cool/renwei.co/Bamboo_wanxiang/-/releases/download/dicts/wanxiang-dicts.json";
        public const long MaxManifestBytes = 4L * 1024 * 1024;
        public const long MaxDictionaryBytes = 160L * 1024 * 1024;

        /// <summary>清单中 11 份内置原始词库（按 id 排序，与发布器一致）。</summary>
        public static readonly string[] BuiltinIds =
        {
            "abbrev", "cuoyin", "diming", "duoyin", "en", "jichu",
            "mingren", "mixed", "t9_abbrev", "yiren", "zi"
        };

        /// <summary>清单中 7 份可选扩展词典（按 id 排序，与发布器一致）。</summary>
        public static readonly string[] ExtraIds =
        {
            "fangyan", "huaxue", "shici", "taifeng", "wuzhong", "yaopin", "yixue"
        };

        /// <summary>发布器一并滚动发布的 BambooIME 自有词库（Base 用原始文件，Pro 与内置词库一样按当前辅助码派生 .pro；BambooIds[0] 默认启用，其余默认不启用）。</summary>
        public static readonly string[] BambooIds = { "BambooUpdate", "BambooPopular" };

        /// <summary>早期版本使用的自有词库 id；仅用于读取旧状态并迁移到 BambooIds[0]。</summary>
        public const string LegacyBambooId = "wanxiang_bamboo";

        /// <summary>把旧状态里的自有词库 id 统一成当前 id；其他 id 原样返回。</summary>
        public static string MigrateId(string id)
        {
            return id == LegacyBambooId ? BambooIds[0] : id;
        }

        private static readonly object SourceSpeedLock = new object();
        private static int _preferredSource = -1;
        private static DateTime _preferredSourceAt = DateTime.MinValue;

        public static string StoreRoot(string root)
        {
            return Path.Combine(root, ".bamboo", "wanxiang-extras");
        }

        public static string RawDir(string root)
        {
            return Path.Combine(StoreRoot(root), "raw");
        }

        public static string RawPath(string root, string id)
        {
            return Path.Combine(RawDir(root), id + ".dict.yaml");
        }

        public static bool IsBuiltinId(string id)
        {
            return Array.IndexOf(BuiltinIds, id) >= 0;
        }

        public static bool IsExtraId(string id)
        {
            return Array.IndexOf(ExtraIds, id) >= 0;
        }

        public static bool IsBambooId(string id)
        {
            return Array.IndexOf(BambooIds, id) >= 0;
        }

        /// <summary>默认启用但尚未被用户显式选择过的词库（BambooIME 自有词库的第一项）视为启用。不写回 state.Enabled。</summary>
        public static List<string> EffectiveEnabled(WanxiangExtrasState state)
        {
            List<string> list = new List<string>();
            if (state == null) return list;
            foreach (string id in state.Enabled)
            {
                string mapped = MigrateId(id);
                if (!list.Contains(mapped)) list.Add(mapped);
            }
            if (!state.BambooDecided)
            {
                string id = BambooIds[0];
                if (!list.Contains(id)) list.Add(id);
            }
            return list;
        }

        /// <summary>Pro 方案下某词库使用的本地文件相对路径；返回 null 表示该词库不用于 Pro。</summary>
        public static string ExpectedProTarget(string id)
        {
            if (IsBambooId(id)) return "dicts/" + id + ".pro.dict.yaml";
            if (id == "t9_abbrev") return null;
            if (id == "abbrev" || id == "en" || id == "mixed") return "dicts/" + id + ".dict.yaml";
            return "dicts/" + id + ".pro.dict.yaml";
        }

        /// <summary>某个词库在目标方案中对应的本地相对路径（Base 为原始文件；Pro 可能是派生 .pro 文件）；null 表示不适用。</summary>
        public static string TargetRelative(string targetId, WanxiangExtraEntry entry)
        {
            if (entry == null) return null;
            if (targetId == WanxiangCatalog.ProId) return string.IsNullOrEmpty(entry.TargetPro) ? null : entry.TargetPro;
            if (targetId == WanxiangCatalog.BaseId) return entry.TargetBase;
            return null;
        }

        /// <summary>本机缓存是否完整匹配当前清单；不清除任何旧缓存，用于提示跳过更新或保留离线数据。</summary>
        public static bool IsCachedCurrent(string root, WanxiangExtraEntry entry, out bool cached)
        {
            cached = false;
            if (entry == null || !SafeId(entry.Id)) return false;
            string path = RawPath(root, entry.Id);
            try
            {
                if (!File.Exists(path)) return false;
                cached = true;
                return new FileInfo(path).Length == entry.Size &&
                    string.Equals(WanxiangCatalog.ComputeSha256(path), entry.Sha256, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static string StatePath(string root, string targetId)
        {
            return Path.Combine(StoreRoot(root), "state-" + targetId + ".json");
        }

        private static bool KnownTarget(string targetId)
        {
            return targetId == WanxiangCatalog.BaseId || targetId == WanxiangCatalog.ProId;
        }

        private static bool SafeId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 32) return false;
            for (int i = 0; i < id.Length; i++)
            {
                char c = id[i];
                if (!(c >= 'a' && c <= 'z') && !(c >= 'A' && c <= 'Z') && !(c >= '0' && c <= '9') && c != '-' && c != '_') return false;
            }
            return true;
        }

        private static bool LowerHex(string text, int length)
        {
            if (text == null || text.Length != length) return false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            }
            return true;
        }

        private static string Text(Dictionary<string, object> source, string key)
        {
            return (JsonUtil.Str(source, key, "") ?? "").Trim();
        }

        private static string RawString(Dictionary<string, object> source, string key)
        {
            object value;
            if (source == null || !source.TryGetValue(key, out value)) return null;
            return value as string;
        }

        private static string DefaultAssetUrl(bool github, string asset)
        {
            if (github)
                return "https://github.com/renwei0416-maker/Bamboo_wanxiang/releases/download/" + ReleaseTag + "/" + asset;
            return "https://cnb.cool/renwei.co/Bamboo_wanxiang/-/releases/download/" + ReleaseTag + "/" + asset;
        }

        private static bool TrustedAssetUrl(string url, bool github, string asset)
        {
            if (string.IsNullOrEmpty(url)) return false;
            return string.Equals(url, DefaultAssetUrl(github, asset), StringComparison.Ordinal);
        }

        /// <summary>
        /// 严格解析统一清单：固定 format/release、恰为 11 内置 + 7 扩展、固定普通资产名、逐文件大小与完整 SHA-256。
        /// </summary>
        public static List<WanxiangExtraEntry> ParseManifest(string json, out string error)
        {
            error = null;
            if (json == null) { error = "清单为空。"; return null; }
            if (json.Length > 0 && json[0] == '\uFEFF') json = json.Substring(1);
            Dictionary<string, object> root;
            try { root = JsonUtil.Parse(json); }
            catch (Exception ex) { error = "清单不是有效的 JSON：" + ex.Message; return null; }
            if (root == null) { error = "清单不是 JSON 对象。"; return null; }
            string format = Text(root, "format");
            if (format != ManifestFormat) { error = "清单 format 不受支持：" + format; return null; }
            if (Text(root, "release") != ReleaseTag) { error = "清单 release 不是 " + ReleaseTag + "。"; return null; }
            object entriesValue;
            if (!root.TryGetValue("entries", out entriesValue)) { error = "清单缺少 entries。"; return null; }
            object[] items = entriesValue as object[];
            if (items == null) { error = "清单 entries 不是数组。"; return null; }
            int expectedCount = BuiltinIds.Length + ExtraIds.Length + BambooIds.Length;
            if (items.Length != expectedCount)
            {
                error = "清单词库数量不符：期望 " + expectedCount + " 项，实际 " + items.Length + " 项。";
                return null;
            }
            List<WanxiangExtraEntry> list = new List<WanxiangExtraEntry>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (object item in items)
            {
                Dictionary<string, object> map = item as Dictionary<string, object>;
                if (map == null) { error = "清单条目不是对象。"; return null; }
                string id = Text(map, "id");
                if (!SafeId(id)) { error = "清单条目 id 非法：" + id; return null; }
                if (!seen.Add(id)) { error = "清单条目 id 重复：" + id; return null; }
                bool builtinId = IsBuiltinId(id);
                bool extraId = IsExtraId(id);
                bool bambooId = IsBambooId(id);
                if (!builtinId && !extraId && !bambooId) { error = "清单包含未知词库 id：" + id; return null; }
                string kind = Text(map, "kind");
                if (kind != (builtinId ? "builtin" : extraId ? "extra" : "bamboo")) { error = "清单条目类别与 id 不符：" + id; return null; }
                string name = Text(map, "name");
                if (name.Length == 0) { error = "清单条目 " + id + " 缺少名称。"; return null; }
                string purpose = Text(map, "purpose");
                string asset = Text(map, "asset");
                if (asset != id + ".dict.yaml") { error = "清单条目 " + id + " 的资产名不是固定名 " + id + ".dict.yaml。"; return null; }
                string path = Text(map, "path");
                string expectedPath = "dicts/" + asset;
                if (path != expectedPath) { error = "清单条目 " + id + " 的 path 非法。"; return null; }
                Dictionary<string, object> targets = null;
                object targetsValue;
                if (map.TryGetValue("targets", out targetsValue)) targets = targetsValue as Dictionary<string, object>;
                if (targets == null) { error = "清单条目 " + id + " 缺少 targets。"; return null; }
                string targetBase = (RawString(targets, "base") ?? "").Trim();
                if (targetBase != expectedPath) { error = "清单条目 " + id + " 的 Base 目标非法。"; return null; }
                string targetPro = null;
                object proValue;
                if (targets.TryGetValue("pro", out proValue) && proValue != null)
                    targetPro = (proValue as string ?? "").Trim();
                string expectedPro = ExpectedProTarget(id);
                if (!string.Equals(targetPro ?? "", expectedPro ?? "", StringComparison.Ordinal))
                {
                    error = "清单条目 " + id + " 的 Pro 目标非法。";
                    return null;
                }
                object sizeValue;
                if (!map.TryGetValue("size", out sizeValue) || sizeValue == null) { error = "清单条目 " + id + " 缺少 size。"; return null; }
                long size;
                try { size = Convert.ToInt64(sizeValue, CultureInfo.InvariantCulture); }
                catch { error = "清单条目 " + id + " 的 size 非法。"; return null; }
                if (size <= 0 || size > MaxDictionaryBytes) { error = "清单条目 " + id + " 的 size 超出范围。"; return null; }
                string sha = Text(map, "sha256");
                if (!LowerHex(sha, 64)) { error = "清单条目 " + id + " 的 SHA-256 非法。"; return null; }
                Dictionary<string, object> urls = null;
                object urlsValue;
                if (map.TryGetValue("urls", out urlsValue)) urls = urlsValue as Dictionary<string, object>;
                if (urls == null) { error = "清单条目 " + id + " 缺少 urls。"; return null; }
                string urlGithub = (RawString(urls, "github") ?? "").Trim();
                string urlCnb = (RawString(urls, "cnb") ?? "").Trim();
                if (!TrustedAssetUrl(urlGithub, true, asset) || !TrustedAssetUrl(urlCnb, false, asset))
                {
                    error = "清单条目 " + id + " 的下载地址不是受信任的发布地址。";
                    return null;
                }
                WanxiangExtraEntry entry = new WanxiangExtraEntry();
                entry.Id = id;
                entry.Kind = kind;
                entry.Name = name;
                entry.Purpose = purpose;
                entry.Path = expectedPath;
                entry.Asset = asset;
                entry.TargetBase = targetBase;
                entry.TargetPro = targetPro ?? "";
                entry.Size = size;
                entry.Sha256 = sha;
                entry.UrlGithub = urlGithub;
                entry.UrlCnb = urlCnb;
                list.Add(entry);
            }
            foreach (string id in BuiltinIds)
                if (!seen.Contains(id)) { error = "清单缺少内置词库：" + id; return null; }
            foreach (string id in ExtraIds)
                if (!seen.Contains(id)) { error = "清单缺少扩展词库：" + id; return null; }
            foreach (string id in BambooIds)
                if (!seen.Contains(id)) { error = "清单缺少 BambooIME 自有词库：" + id; return null; }
            return list;
        }

        /// <summary>仅供隔离测试替换请求地址；生产环境保持 null，不改变正常下载行为。</summary>
        public static Func<string, string> TestUrlRewrite;

        private static HttpWebRequest Request(string url, int timeoutMs)
        {
            if (TestUrlRewrite != null) url = TestUrlRewrite(url);
            EmojiFontDownloader.EnableModernTls();
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.UserAgent = "BambooIME/" + WanxiangCatalog.ProductVersion;
            req.AllowAutoRedirect = true;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            // 同 URL 滚动发布：禁止本进程与系统 HTTP 缓存复用旧响应。
            req.CachePolicy = new HttpRequestCachePolicy(HttpRequestCacheLevel.Reload);
            req.Headers["Cache-Control"] = "no-cache";
            req.Headers["Pragma"] = "no-cache";
            HttpWebRequest web = req;
            web.ServicePoint.Expect100Continue = false;
            return req;
        }

        private static string NoCacheUrl(string url)
        {
            return url + (url.IndexOf('?') >= 0 ? "&" : "?") + "t=" + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
        }

        private static string VersionedAssetUrl(string url, string sha256)
        {
            return url + (url.IndexOf('?') >= 0 ? "&" : "?") + "v=" + sha256.Substring(0, 16);
        }

        private static byte[] ReadLimited(HttpWebResponse response, int limit)
        {
            using (Stream stream = response.GetResponseStream())
            using (MemoryStream memory = new MemoryStream())
            {
                byte[] buffer = new byte[16384];
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (memory.Length + read > limit) throw new IOException("返回内容超出允许大小。");
                    memory.Write(buffer, 0, read);
                }
                return memory.ToArray();
            }
        }

        private static string FetchSmall(string url, int limit)
        {
            HttpWebRequest req = Request(url, 15000);
            using (HttpWebResponse response = (HttpWebResponse)req.GetResponse())
            {
                if (response.StatusCode != HttpStatusCode.OK) throw new IOException("HTTP " + (int)response.StatusCode);
                try { return new UTF8Encoding(false, true).GetString(ReadLimited(response, limit)); }
                catch (DecoderFallbackException) { throw new IOException("清单不是有效的 UTF-8 文本。"); }
            }
        }

        private static DateTimeOffset ManifestTime(string json)
        {
            try
            {
                Dictionary<string, object> root = JsonUtil.Parse(json);
                DateTimeOffset value;
                if (root != null && DateTimeOffset.TryParse(Text(root, "generated_at"),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out value)) return value;
            }
            catch { }
            return DateTimeOffset.MinValue;
        }

        /// <summary>从 GitHub / CNB 并行读取滚动清单（每次带防缓存参数），采用双端中较新且完整的一份；失败时用另一端。</summary>
        public static List<WanxiangExtraEntry> FetchManifest(out string error, out string source)
        {
            error = null;
            source = "";
            string[] urls = { NoCacheUrl(ManifestCnb), NoCacheUrl(ManifestGitHub) };
            string[] labels = { "CNB", "GitHub" };
            string last = "";
            List<WanxiangExtraEntry> bestEntries = null;
            DateTimeOffset bestTime = DateTimeOffset.MinValue;
            string[] texts = new string[urls.Length];
            string[] failures = new string[urls.Length];
            Thread[] readers = new Thread[urls.Length];
            for (int i = 0; i < urls.Length; i++)
            {
                int captured = i;
                readers[i] = new Thread(delegate()
                {
                    try { texts[captured] = FetchSmall(urls[captured], (int)MaxManifestBytes); }
                    catch (Exception ex) { failures[captured] = ex.Message; }
                });
                readers[i].IsBackground = true;
                readers[i].Start();
            }
            foreach (Thread reader in readers) reader.Join(20000);
            for (int i = 0; i < urls.Length; i++)
            {
                if (texts[i] == null) { last += labels[i] + "：" + (failures[i] ?? "请求超时。"); continue; }
                string parseError;
                List<WanxiangExtraEntry> entries = ParseManifest(texts[i], out parseError);
                if (entries == null) { last += labels[i] + "：" + parseError; continue; }
                DateTimeOffset stamp = ManifestTime(texts[i]);
                if (bestEntries == null || stamp > bestTime)
                {
                    bestEntries = entries;
                    bestTime = stamp;
                    source = labels[i];
                }
            }
            if (bestEntries != null)
            {
                DataStore.Log("wanxiang dicts manifest OK source=" + source + " entries=" + bestEntries.Count);
                return bestEntries;
            }
            error = "无法获取词库清单。" + last;
            return null;
        }

        private static bool VerifyFile(string path, WanxiangExtraEntry entry)
        {
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length != entry.Size) return false;
                return string.Equals(WanxiangCatalog.ComputeSha256(path), entry.Sha256, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>只读前 128 KiB 对比两端实际吞吐；不计入清单解析。</summary>
        private static long ProbeBytes(string url)
        {
            try
            {
                Stopwatch watch = Stopwatch.StartNew();
                HttpWebRequest req = Request(url, 10000);
                req.AddRange(0, 131071);
                using (HttpWebResponse response = (HttpWebResponse)req.GetResponse())
                using (Stream stream = response.GetResponseStream())
                {
                    byte[] buffer = new byte[16384];
                    long read = 0;
                    int n;
                    while (read < 131072 && (n = stream.Read(buffer, 0, buffer.Length)) > 0) read += n;
                    watch.Stop();
                    if (read == 0) return -1;
                    return Math.Max(1, watch.ElapsedMilliseconds);
                }
            }
            catch { return -1; }
        }

        /// <summary>开始新一批下载时清除本进程内的双端测速结果。</summary>
        public static void ResetSourcePreference()
        {
            lock (SourceSpeedLock)
            {
                _preferredSource = -1;
                _preferredSourceAt = DateTime.MinValue;
            }
        }

        private static string[] RankedUrls(WanxiangExtraEntry entry)
        {
            string[] urls = { entry.UrlCnb, entry.UrlGithub };
            string probeSuffix = "?v=" + entry.Sha256.Substring(0, 16) + "&probe=" +
                DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
            int first;
            lock (SourceSpeedLock)
            {
                if (_preferredSource < 0 || (DateTime.UtcNow - _preferredSourceAt).TotalMinutes > 2)
                {
                    long[] scores = new long[urls.Length];
                    Thread[] threads = new Thread[urls.Length];
                    for (int i = 0; i < urls.Length; i++)
                    {
                        int captured = i;
                        scores[i] = -1;
                        threads[i] = new Thread(delegate() { scores[captured] = ProbeBytes(urls[captured] + probeSuffix); });
                        threads[i].IsBackground = true;
                        threads[i].Start();
                    }
                    for (int i = 0; i < threads.Length; i++) threads[i].Join(12000);
                    _preferredSource = scores[0] > 0 ? 0 : 1;
                    if (_preferredSource == 1 && scores[1] <= 0) _preferredSource = 0;
                    _preferredSourceAt = DateTime.UtcNow;
                }
                first = _preferredSource;
            }
            int second = first == 0 ? 1 : 0;
            List<string> ranked = new List<string>();
            ranked.Add(urls[first]);
            ranked.Add(urls[second]);
            return ranked.ToArray();
        }

        private static void DownloadOne(string url, string part, long total, Action<string, long, long> progress)
        {
            HttpWebRequest req = Request(url, 20000);
            req.ReadWriteTimeout = 30000;
            using (HttpWebResponse response = (HttpWebResponse)req.GetResponse())
            using (Stream stream = response.GetResponseStream())
            using (FileStream file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                if (response.StatusCode != HttpStatusCode.OK) throw new IOException("HTTP " + (int)response.StatusCode);
                byte[] buffer = new byte[65536];
                long got = 0;
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (got + read > total) throw new IOException("下载内容超出清单声明的大小。");
                    file.Write(buffer, 0, read);
                    got += read;
                    if (progress != null) progress("", got, total);
                }
                file.Flush(true);
            }
        }

        /// <summary>把原始词库下载到缓存。两端先实测吞吐再下载，任一端失败、超长或哈希不符自动回退；只有完整校验通过才落盘。</summary>
        public static bool EnsureDownloaded(string root, WanxiangExtraEntry entry, out string error,
            Action<string, long, long> progress)
        {
            error = null;
            if (entry == null || !SafeId(entry.Id)) { error = "词库条目无效。"; return false; }
            string target = RawPath(root, entry.Id);
            if (VerifyFile(target, entry)) return true;
            try
            {
                Directory.CreateDirectory(RawDir(root));
                string part = Path.Combine(RawDir(root), entry.Id + "." + Guid.NewGuid().ToString("N") + ".part");
                string last = "";
                try
                {
                    foreach (string url in RankedUrls(entry))
                    {
                        try
                        {
                            if (progress != null) progress(entry.Name, 0, entry.Size);
                            DownloadOne(VersionedAssetUrl(url, entry.Sha256), part, entry.Size, progress);
                            if (!File.Exists(part) || new FileInfo(part).Length != entry.Size)
                                throw new IOException("大小不符（期望 " + entry.Size + " 字节）。");
                            string actual = WanxiangCatalog.ComputeSha256(part);
                            if (!string.Equals(actual, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                                throw new IOException("SHA-256 不符（期望 " + entry.Sha256 + "，实际 " + actual + "）。");
                            if (File.Exists(target)) File.Replace(part, target, null); else File.Move(part, target);
                            DataStore.Log("wanxiang dicts downloaded " + entry.Id + " bytes=" + entry.Size + " sha256=" + actual);
                            return true;
                        }
                        catch (Exception ex)
                        {
                            last += (last.Length == 0 ? "" : "；") + ex.Message;
                            try { if (File.Exists(part)) File.Delete(part); } catch { }
                        }
                    }
                }
                finally { try { if (File.Exists(part)) File.Delete(part); } catch { } }
                error = "下载词库“" + entry.Name + "”失败：" + last;
                return false;
            }
            catch (Exception ex) { error = "下载词库“" + entry.Name + "”失败：" + ex.Message; return false; }
        }

        public static WanxiangExtrasState LoadState(string root, string targetId)
        {
            WanxiangExtrasState state = new WanxiangExtrasState { TargetId = targetId };
            try
            {
                string path = StatePath(root, targetId);
                if (!File.Exists(path)) return state;
                Dictionary<string, object> data = JsonUtil.Parse(File.ReadAllText(path, Encoding.UTF8));
                state.AuxCode = Text(data, "aux_code");
                object bag;
                if (data.TryGetValue("bamboo_decided", out bag)) state.BambooDecided = bag is bool && (bool)bag;
                object[] enabled = data.ContainsKey("enabled") ? data["enabled"] as object[] : null;
                if (enabled != null)
                    foreach (object id in enabled)
                    {
                        if (id == null) continue;
                        string mapped = MigrateId(Convert.ToString(id));
                        if (!state.Enabled.Contains(mapped)) state.Enabled.Add(mapped);
                    }
                object[] entries = data.ContainsKey("entries") ? data["entries"] as object[] : null;
                if (entries != null)
                {
                    foreach (object item in entries)
                    {
                        Dictionary<string, object> map = item as Dictionary<string, object>;
                        if (map == null) continue;
                        WanxiangExtraEntry e = ParseStateEntry(map);
                        if (e != null) state.Entries.Add(e);
                    }
                }
                Dictionary<string, object> sources = null;
                object sourcesValue;
                if (data.TryGetValue("sources", out sourcesValue)) sources = sourcesValue as Dictionary<string, object>;
                if (sources != null)
                {
                    foreach (KeyValuePair<string, object> pair in sources)
                    {
                        string sha = (pair.Value as string ?? "").Trim().ToLowerInvariant();
                        string key = MigrateId(pair.Key);
                        if (SafeId(key) && LowerHex(sha, 64)) state.Sources[key] = sha;
                    }
                }
            }
            catch (Exception ex)
            {
                DataStore.Log("wanxiang extras state unreadable: " + ex.Message);
                return new WanxiangExtrasState { TargetId = targetId };
            }
            return state;
        }

        private static WanxiangExtraEntry ParseStateEntry(Dictionary<string, object> map)
        {
            string id = Text(map, "id");
            if (!SafeId(id)) return null;
            bool builtin = IsBuiltinId(id);
            bool extra = IsExtraId(id);
            bool bamboo = IsBambooId(id);
            if (!builtin && !extra && !bamboo) return null;
            string expectedKind = builtin ? "builtin" : extra ? "extra" : "bamboo";
            string kind = Text(map, "kind");
            if (kind.Length == 0) kind = expectedKind;
            if (kind != expectedKind) return null;
            string asset = Text(map, "asset");
            if (asset.Length == 0) asset = id + ".dict.yaml";
            if (asset != id + ".dict.yaml") return null;
            string name = Text(map, "name");
            if (name.Length == 0) name = id;
            WanxiangExtraEntry e = new WanxiangExtraEntry();
            e.Id = id;
            e.Kind = kind;
            e.Name = name;
            e.Purpose = Text(map, "purpose");
            e.Path = "dicts/" + asset;
            e.Asset = asset;
            Dictionary<string, object> targets = null;
            object targetsValue;
            if (map.TryGetValue("targets", out targetsValue)) targets = targetsValue as Dictionary<string, object>;
            if (targets != null)
            {
                e.TargetBase = (RawString(targets, "base") ?? "").Trim();
                object proValue;
                if (targets.TryGetValue("pro", out proValue) && proValue != null)
                    e.TargetPro = (proValue as string ?? "").Trim();
            }
            if (e.TargetBase.Length == 0) e.TargetBase = "dicts/" + asset;
            if (targets == null) e.TargetPro = ExpectedProTarget(id) ?? "";
            // 旧版 Pro 直通原始 Bamboo 文件；升级后 Pro 改为派生 .pro，旧状态按新落点迁移，
            // 缺少 .pro 时由 ApplyEnabledToTarget / BuildStage 从 raw 缓存补生成，避免升级断词。
            if (bamboo && e.TargetPro == "dicts/" + id + ".dict.yaml") e.TargetPro = ExpectedProTarget(id) ?? "";
            Dictionary<string, object> urls = null;
            object urlsValue;
            if (map.TryGetValue("urls", out urlsValue)) urls = urlsValue as Dictionary<string, object>;
            if (urls != null)
            {
                e.UrlGithub = (RawString(urls, "github") ?? "").Trim();
                e.UrlCnb = (RawString(urls, "cnb") ?? "").Trim();
            }
            if (e.UrlGithub.Length == 0) e.UrlGithub = Text(map, "url_github");
            if (e.UrlCnb.Length == 0) e.UrlCnb = Text(map, "url_cnb");
            if (e.UrlGithub.Length == 0) e.UrlGithub = DefaultAssetUrl(true, asset);
            if (e.UrlCnb.Length == 0) e.UrlCnb = DefaultAssetUrl(false, asset);
            try { e.Size = Convert.ToInt64(map["size"], CultureInfo.InvariantCulture); } catch { return null; }
            e.Sha256 = Text(map, "sha256").ToLowerInvariant();
            if (e.Size <= 0 || e.Size > MaxDictionaryBytes || !LowerHex(e.Sha256, 64)) return null;
            return e;
        }

        private static string WriteAtomic(string path, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, bytes);
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
                return null;
            }
            catch (Exception ex) { return ex.Message; }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
        }

        private static string SaveState(string root, WanxiangExtrasState state)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["format"] = 1;
            map["target_id"] = state.TargetId;
            map["aux_code"] = state.AuxCode ?? "";
            map["bamboo_decided"] = state.BambooDecided;
            map["enabled"] = new List<object>(state.Enabled.ToArray());
            List<object> entries = new List<object>();
            foreach (WanxiangExtraEntry e in state.Entries)
            {
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["id"] = e.Id;
                item["kind"] = e.Kind;
                item["name"] = e.Name;
                item["purpose"] = e.Purpose ?? "";
                item["path"] = e.Path;
                item["asset"] = e.Asset;
                Dictionary<string, object> targets = new Dictionary<string, object>();
                targets["base"] = e.TargetBase;
                targets["pro"] = string.IsNullOrEmpty(e.TargetPro) ? null : e.TargetPro;
                item["targets"] = targets;
                item["size"] = e.Size;
                item["sha256"] = e.Sha256;
                Dictionary<string, object> urls = new Dictionary<string, object>();
                urls["github"] = e.UrlGithub;
                urls["cnb"] = e.UrlCnb;
                item["urls"] = urls;
                entries.Add(item);
            }
            map["entries"] = entries;
            Dictionary<string, object> sources = new Dictionary<string, object>();
            foreach (KeyValuePair<string, string> pair in state.Sources)
                if (SafeId(pair.Key) && !string.IsNullOrEmpty(pair.Value)) sources[pair.Key] = pair.Value;
            map["sources"] = sources;
            // 不用 SerializePretty：它会全局替换逗号，可能破坏名称中的逗号。
            return WriteAtomic(StatePath(root, state.TargetId), new UTF8Encoding(false).GetBytes(JsonUtil.Serialize(map)));
        }

        /// <summary>以最新清单条目为元数据基准，保留本机启用选择与上次采用的源哈希。</summary>
        public static WanxiangExtrasState MergeWithManifest(WanxiangExtrasState state, IList<WanxiangExtraEntry> manifest)
        {
            WanxiangExtrasState next = new WanxiangExtrasState();
            next.TargetId = state != null ? state.TargetId : "";
            next.AuxCode = state != null ? (state.AuxCode ?? "") : "";
            next.BambooDecided = state != null && state.BambooDecided;
            if (state != null)
            {
                next.Enabled = new List<string>(state.Enabled);
                foreach (KeyValuePair<string, string> pair in state.Sources) next.Sources[pair.Key] = pair.Value;
            }
            if (manifest != null)
                foreach (WanxiangExtraEntry entry in manifest) next.Entries.Add(entry.Copy());
            return next;
        }

        /// <summary>记住当前 Pro 使用的辅助码；不创建或改动任何启用项。</summary>
        public static void SaveAuxCode(string root, string targetId, string auxCode)
        {
            if (!KnownTarget(targetId)) return;
            try
            {
                WanxiangExtrasState state = LoadState(root, targetId);
                if (targetId != WanxiangCatalog.ProId) auxCode = "";
                WanxiangExtrasState next = new WanxiangExtrasState();
                next.TargetId = targetId;
                next.AuxCode = auxCode ?? "";
                next.BambooDecided = state.BambooDecided;
                next.Enabled = new List<string>(state.Enabled);
                next.Entries = state.Entries;
                foreach (KeyValuePair<string, string> pair in state.Sources) next.Sources[pair.Key] = pair.Value;
                string error = SaveState(root, next);
                if (error != null) DataStore.Log("wanxiang extras save aux failed: " + error);
            }
            catch (Exception ex) { DataStore.Log("wanxiang extras save aux failed: " + ex.Message); }
        }

        /// <summary>词库管理保存 bamboo 词库层后，把启用项同步为同一组词库 id。</summary>
        public static void SaveEnabled(string root, string targetId, IEnumerable<string> ids)
        {
            if (!KnownTarget(targetId)) return;
            try
            {
                WanxiangExtrasState state = LoadState(root, targetId);
                if (state == null) state = new WanxiangExtrasState();
                HashSet<string> on = new HashSet<string>(StringComparer.Ordinal);
                if (ids != null) foreach (string id in ids) on.Add(id);
                List<string> ordered = new List<string>();
                foreach (string id in ExtraIds) if (on.Contains(id)) ordered.Add(id);
                foreach (string id in BambooIds) if (on.Contains(id)) ordered.Add(id);
                state.TargetId = targetId;
                state.Enabled = ordered;
                string error = SaveState(root, state);
                if (error != null) DataStore.Log("wanxiang extras save enabled failed: " + error);
            }
            catch (Exception ex) { DataStore.Log("wanxiang extras save enabled failed: " + ex.Message); }
        }
    }
}
