using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;

namespace BambooIME
{
    public sealed class SchemeClientException : Exception
    {
        public SchemeClientException(string message) : base(message) { }
    }

    public sealed class RemoteRelease
    {
        public string Tag = "";
        public string Name = "";
        public string PublishedAt = "";
        public string Body = "";
        public List<RemoteReleaseAsset> Assets = new List<RemoteReleaseAsset>();
    }

    public sealed class RemoteReleaseAsset
    {
        public string Name = "";
        public long Size = -1;
        public string Url = "";
    }

    public sealed class SchemeTreeResult
    {
        public string TreeSha = "";
        public SchemeSnapshot Snapshot;
    }

    public sealed class RepoProbeCandidate
    {
        public string Root = "";
        public bool HasDefault;
        public List<string> SchemaIds = new List<string>();
    }

    public sealed class RepoProbeResult
    {
        public string Repo = "";
        public string Host = "github.com";
        public string DefaultBranch = "";
        public List<RepoProbeCandidate> Candidates = new List<RepoProbeCandidate>();
    }

    /// <summary>方案源访问：GitHub / Gitee 的 tree、releases、raw 下载（GitHub 下载可走镜像加速）。</summary>
    public sealed class SchemeClient
    {
        static SchemeClient()
        {
            // .NET Framework 默认可能仍用旧版 TLS，不显式打开 TLS 1.2 会报“未能创建 SSL/TLS 安全通道”。
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
            try { ServicePointManager.DefaultConnectionLimit = 12; } catch { }
        }

        public bool MirrorEnabled = true;
        public static readonly string[] MirrorPrefixes = new string[] { "https://gh-proxy.com/", "https://ghfast.top/" };
        private readonly Dictionary<string, string> refCache = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly object sourceLock = new object();
        private string preferredSource;
        private readonly HashSet<string> failedSources = new HashSet<string>(StringComparer.Ordinal);

        public static string ApiBase(string host)
        {
            return string.Equals(host, "gitee.com", StringComparison.OrdinalIgnoreCase) ? "https://gitee.com/api/v5" : "https://api.github.com";
        }

        public static string HostName(string host)
        {
            return string.Equals(host, "gitee.com", StringComparison.OrdinalIgnoreCase) ? "Gitee" : "GitHub";
        }

        public static string DetectHost(string input)
        {
            return (input ?? "").ToLowerInvariant().Contains("gitee.com") ? "gitee.com" : "github.com";
        }

        public static string Encode(string value) { return Uri.EscapeDataString(value ?? ""); }

        public static string NormalizeRepo(string input)
        {
            string text = (input ?? "").Trim();
            if (text.Length == 0) return null;
            if (text.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) text = text.Substring(8);
            else if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) text = text.Substring(7);
            if (text.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) text = text.Substring(4);
            if (text.StartsWith("github.com/", StringComparison.OrdinalIgnoreCase)) text = text.Substring(11);
            else if (text.StartsWith("gitee.com/", StringComparison.OrdinalIgnoreCase)) text = text.Substring(10);
            text = text.TrimEnd('/');
            if (text.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) text = text.Substring(0, text.Length - 4);
            string[] parts = text.Split(new char[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return null;
            return parts[0] + "/" + parts[1];
        }

        private static string RepoUrl(string host, string repo)
        {
            return ApiBase(host) + "/repos/" + repo;
        }

        private static string TreeUrl(string host, string repo, string reference)
        {
            return RepoUrl(host, repo) + "/git/trees/" + Encode(reference) + "?recursive=1";
        }

        private static string ReleasesUrl(string host, string repo, int perPage)
        {
            return RepoUrl(host, repo) + "/releases?per_page=" + perPage.ToString(CultureInfo.InvariantCulture);
        }

        public static string RawUrl(string host, string repo, string reference, string path)
        {
            string[] segments = (path ?? "").Replace('\\', '/').Split(new char[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < segments.Length; i++) segments[i] = Encode(segments[i]);
            string encodedPath = string.Join("/", segments);
            if (string.Equals(host, "gitee.com", StringComparison.OrdinalIgnoreCase))
                return "https://gitee.com/" + repo + "/raw/" + Encode(reference) + "/" + encodedPath;
            return "https://raw.githubusercontent.com/" + repo + "/" + Encode(reference) + "/" + encodedPath;
        }

        private static string DescribeHttpCode(int code, string host)
        {
            string name = HostName(host);
            string hint;
            if (code == 401 || code == 403 || code == 429) hint = name + " 拒绝访问（可能是限流或私有仓库）";
            else if (code == 404) hint = "仓库、分支或文件不存在";
            else if (code >= 500 && code <= 599) hint = name + " 服务暂时不可用";
            else hint = "网络请求失败";
            return hint + "（HTTP " + code + "）";
        }

        public string GetString(string url, string host, int timeoutMs)
        {
            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "GET";
                request.Timeout = timeoutMs;
                request.ReadWriteTimeout = timeoutMs;
                request.AllowAutoRedirect = true;
                request.UserAgent = "BambooIME-scheme-sync";
                request.Accept = string.Equals(host, "gitee.com", StringComparison.OrdinalIgnoreCase) ? "application/json" : "application/vnd.github+json";
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                using (Stream stream = response.GetResponseStream())
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                    return reader.ReadToEnd();
            }
            catch (WebException ex)
            {
                HttpWebResponse response = ex.Response as HttpWebResponse;
                if (response != null)
                {
                    int code = (int)response.StatusCode;
                    response.Close();
                    throw new SchemeClientException(DescribeHttpCode(code, host));
                }
                if (ex.Status == WebExceptionStatus.Timeout) throw new SchemeClientException("网络请求超时，请检查网络或稍后重试");
                throw new SchemeClientException("网络请求失败：" + ex.Message);
            }
        }

        private static Dictionary<string, object> ParseObject(string text)
        {
            try
            {
                object value = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(text);
                Dictionary<string, object> d = value as Dictionary<string, object>;
                if (d == null) throw new SchemeClientException("响应格式不正确");
                return d;
            }
            catch (SchemeClientException) { throw; }
            catch { throw new SchemeClientException("响应格式不正确"); }
        }

        private static object[] ParseArray(string text)
        {
            try
            {
                object value = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(text);
                return value as object[] ?? new object[0];
            }
            catch { throw new SchemeClientException("响应格式不正确"); }
        }

        private static string GetStr(Dictionary<string, object> d, string key, string fallback)
        {
            if (d == null) return fallback;
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return fallback;
            return Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        private static long GetLong(Dictionary<string, object> d, string key, long fallback)
        {
            if (d == null) return fallback;
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return fallback;
            try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); } catch { return fallback; }
        }

        private string ResolveRef(string host, string repo, string branch)
        {
            if (!string.Equals(host, "gitee.com", StringComparison.OrdinalIgnoreCase)) return branch;
            if (!string.IsNullOrEmpty(branch) && branch.Length == 40)
            {
                bool hex = true;
                foreach (char c in branch) if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) { hex = false; break; }
                if (hex) return branch;
            }
            string key = host + "/" + repo + "/" + branch;
            lock (refCache) { string cached; if (refCache.TryGetValue(key, out cached)) return cached; }
            string url = RepoUrl(host, repo) + "/branches/" + Encode(branch);
            Dictionary<string, object> body = ParseObject(GetString(url, host, 25000));
            string sha = null;
            Dictionary<string, object> commit = body.ContainsKey("commit") ? body["commit"] as Dictionary<string, object> : null;
            if (commit != null) sha = GetStr(commit, "sha", null);
            if (string.IsNullOrEmpty(sha)) sha = GetStr(body, "name", branch);
            if (string.IsNullOrEmpty(sha)) throw new SchemeClientException("无法解析分支：" + branch);
            lock (refCache) { refCache[key] = sha; }
            return sha;
        }

        private List<SchemeEntry> FetchRawTree(string host, string repo, string branch, out string treeSha)
        {
            string reference = ResolveRef(host, repo, branch);
            Dictionary<string, object> root = ParseObject(GetString(TreeUrl(host, repo, reference), host, 40000));
            treeSha = GetStr(root, "sha", "");
            object trunc;
            if (root.TryGetValue("truncated", out trunc) && trunc != null && Convert.ToBoolean(trunc))
                throw new SchemeClientException("仓库文件列表过长（" + HostName(host) + " 返回了截断结果），暂不支持同步");
            List<SchemeEntry> entries = new List<SchemeEntry>();
            object[] tree = root.ContainsKey("tree") ? root["tree"] as object[] : null;
            if (tree == null) return entries;
            foreach (object item in tree)
            {
                Dictionary<string, object> obj = item as Dictionary<string, object>;
                if (obj == null) continue;
                if (GetStr(obj, "type", "") != "blob") continue;
                string path = GetStr(obj, "path", null);
                string sha = GetStr(obj, "sha", null);
                if (path == null || sha == null) continue;
                long size = GetLong(obj, "size", -1);
                entries.Add(new SchemeEntry(path, size, sha));
            }
            return entries;
        }

        public SchemeTreeResult FetchTree(string host, string repo, string branch, string root, SchemeFilter filter)
        {
            string treeSha;
            List<SchemeEntry> raw = FetchRawTree(host, repo, branch, out treeSha);
            string prefix = (root ?? "").Trim('/');
            if (prefix.Length > 0) prefix += "/";
            SchemeSnapshot snapshot = new SchemeSnapshot();
            snapshot.Kind = ShaKind.GitBlobSha1;
            foreach (SchemeEntry entry in raw)
            {
                if (prefix.Length > 0 && !entry.Path.StartsWith(prefix, StringComparison.Ordinal)) continue;
                string relative = prefix.Length > 0 ? entry.Path.Substring(prefix.Length) : entry.Path;
                if (!filter.Keep(relative)) continue;
                snapshot.Entries[relative] = new SchemeEntry(relative, entry.Size, entry.Sha);
            }
            return new SchemeTreeResult { TreeSha = treeSha, Snapshot = snapshot };
        }

        public List<RemoteRelease> ListReleases(string host, string repo, int perPage)
        {
            object[] array = ParseArray(GetString(ReleasesUrl(host, repo, perPage), host, 40000));
            List<RemoteRelease> result = new List<RemoteRelease>();
            foreach (object item in array)
            {
                Dictionary<string, object> obj = item as Dictionary<string, object>;
                if (obj == null) continue;
                string tag = GetStr(obj, "tag_name", null);
                if (string.IsNullOrEmpty(tag)) continue;
                RemoteRelease r = new RemoteRelease();
                r.Tag = tag;
                r.Name = GetStr(obj, "name", tag);
                r.PublishedAt = GetStr(obj, "published_at", GetStr(obj, "created_at", ""));
                r.Body = GetStr(obj, "body", "");
                object[] assets = obj.ContainsKey("assets") ? obj["assets"] as object[] : null;
                if (assets != null)
                {
                    foreach (object a in assets)
                    {
                        Dictionary<string, object> ad = a as Dictionary<string, object>;
                        if (ad == null) continue;
                        RemoteReleaseAsset asset = new RemoteReleaseAsset();
                        asset.Name = GetStr(ad, "name", "");
                        asset.Size = GetLong(ad, "size", -1);
                        asset.Url = GetStr(ad, "browser_download_url", "");
                        if (asset.Name.Length > 0) r.Assets.Add(asset);
                    }
                }
                result.Add(r);
            }
            return result;
        }

        /// <summary>下载源键：空串表示原始地址，其它值为镜像前缀。</summary>
        private static string SourceKey(string candidate, string plain)
        {
            if (candidate.Length > plain.Length && candidate.EndsWith(plain, StringComparison.Ordinal))
                return candidate.Substring(0, candidate.Length - plain.Length);
            return "";
        }

        private static string SourceUrl(string source, string plain)
        {
            return source.Length == 0 ? plain : source + plain;
        }

        private void SelectSource(string source)
        {
            lock (sourceLock)
            {
                preferredSource = source;
                failedSources.Remove(source);
            }
        }

        private void DropSource(string source)
        {
            lock (sourceLock)
            {
                failedSources.Add(source);
                if (preferredSource == source) preferredSource = null;
            }
        }

        /// <summary>
        /// 返回本次下载要尝试的地址。开启镜像时先按镜像顺序给出候选，第一个成功者被记为首选源，
        /// 同一实例后续下载只尝试该源；失败的源被记为不可用并不再尝试，原始地址始终是最后兜底。
        /// </summary>
        public List<string> CandidateUrls(string url, bool mirror)
        {
            List<string> list = new List<string>();
            string plain = (url ?? "").Trim();
            if (plain.Length == 0) return list;
            if (mirror)
            {
                string preferred;
                HashSet<string> failed;
                lock (sourceLock)
                {
                    preferred = preferredSource;
                    failed = new HashSet<string>(failedSources, StringComparer.Ordinal);
                }
                if (preferred != null && !failed.Contains(preferred))
                {
                    list.Add(SourceUrl(preferred, plain));
                    return list;
                }
                foreach (string raw in MirrorPrefixes)
                {
                    string source = (raw ?? "").Trim();
                    if (source.Length == 0 || source == preferred || failed.Contains(source)) continue;
                    string candidate = source + plain;
                    if (candidate != plain && !list.Contains(candidate)) list.Add(candidate);
                }
            }
            if (!list.Contains(plain)) list.Add(plain);
            return list;
        }

        /// <summary>
        /// 下载文件。GitHub 且开启镜像时先试镜像再回退原始地址；成功的源在本次实例内固定为首选，
        /// 失败的源在本次实例内不再尝试；失败的下载不留下 0 字节残留。
        /// </summary>
        public void Download(string url, string destPath, string host, bool useMirror, Action<long, long> progress)
        {
            bool mirror = useMirror && MirrorEnabled && string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase) && url.StartsWith("http", StringComparison.OrdinalIgnoreCase);
            string plain = (url ?? "").Trim();
            List<string> errors = new List<string>();
            List<string> tried = new List<string>();
            while (true)
            {
                string candidate = null;
                foreach (string next in CandidateUrls(url, mirror))
                    if (!tried.Contains(next)) { candidate = next; break; }
                if (candidate == null) break;
                tried.Add(candidate);
                string error;
                if (SchemeNet.DownloadDirect(candidate, destPath, 25000, 60000, progress, out error))
                {
                    if (mirror) SelectSource(SourceKey(candidate, plain));
                    DataStore.Log("scheme download OK " + candidate);
                    return;
                }
                errors.Add(candidate + " → " + error);
                DataStore.Log("scheme download FAIL " + candidate + " : " + error);
                try { if (File.Exists(destPath)) File.Delete(destPath); } catch { }
                string failedSource = SourceKey(candidate, plain);
                // 镜像返回 404 视为该镜像不可用并继续降级；只有原始地址 404 才直接终止。
                if (mirror && failedSource.Length > 0) { DropSource(failedSource); continue; }
                if (error != null && error.Contains("404")) break;
                if (mirror) DropSource(failedSource);
            }
            throw new SchemeClientException("下载失败：\r\n" + string.Join("\r\n", errors.ToArray()));
        }

        public void DownloadRaw(string host, string repo, string branch, string path, string destPath, Action<long, long> progress)
        {
            string reference = ResolveRef(host, repo, branch);
            string url = RawUrl(host, repo, reference, path);
            Download(url, destPath, host, true, progress);
        }

        public RepoProbeResult ProbeRepo(string host, string repo)
        {
            Dictionary<string, object> body = ParseObject(GetString(RepoUrl(host, repo), host, 25000));
            string defaultBranch = GetStr(body, "default_branch", "");
            if (defaultBranch.Length == 0) throw new SchemeClientException("无法读取仓库默认分支：" + repo);
            string treeSha;
            List<SchemeEntry> raw = FetchRawTree(host, repo, defaultBranch, out treeSha);
            Dictionary<string, List<string>> groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            HashSet<string> dirsWithDefault = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (SchemeEntry entry in raw)
            {
                if (entry.Path.EndsWith(".schema.yaml", StringComparison.OrdinalIgnoreCase))
                {
                    int slash = entry.Path.LastIndexOf('/');
                    string dir = slash > 0 ? entry.Path.Substring(0, slash) : "";
                    List<string> list;
                    if (!groups.TryGetValue(dir, out list)) { list = new List<string>(); groups[dir] = list; }
                    string file = slash > 0 ? entry.Path.Substring(slash + 1) : entry.Path;
                    list.Add(file.Substring(0, file.Length - ".schema.yaml".Length));
                }
                else if (entry.Path.EndsWith("default.yaml", StringComparison.OrdinalIgnoreCase) && (entry.Path == "default.yaml" || entry.Path.EndsWith("/default.yaml", StringComparison.OrdinalIgnoreCase)))
                {
                    string dir = entry.Path.Length > "default.yaml".Length ? entry.Path.Substring(0, entry.Path.Length - "default.yaml".Length).TrimEnd('/') : "";
                    dirsWithDefault.Add(dir);
                }
            }
            RepoProbeResult result = new RepoProbeResult();
            result.Repo = repo; result.Host = host; result.DefaultBranch = defaultBranch;
            foreach (KeyValuePair<string, List<string>> pair in groups)
            {
                RepoProbeCandidate candidate = new RepoProbeCandidate();
                candidate.Root = pair.Key;
                candidate.HasDefault = dirsWithDefault.Contains(pair.Key);
                pair.Value.Sort(StringComparer.Ordinal);
                candidate.SchemaIds = pair.Value;
                result.Candidates.Add(candidate);
            }
            result.Candidates.Sort(delegate(RepoProbeCandidate a, RepoProbeCandidate b)
            {
                int da = 0; foreach (char c in a.Root) if (c == '/') da++;
                int db = 0; foreach (char c in b.Root) if (c == '/') db++;
                int cmp = da.CompareTo(db);
                return cmp != 0 ? cmp : string.CompareOrdinal(a.Root, b.Root);
            });
            return result;
        }
    }
}
