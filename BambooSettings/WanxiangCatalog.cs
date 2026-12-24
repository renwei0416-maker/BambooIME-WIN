using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace BambooIME
{
    public sealed class WanxiangVariant
    {
        public string Id;
        public string Title;
        public string File;
        public long Bytes;
        public string Note;
        public bool HasAux;
    }

    /// <summary>万象拼音 Release 下载：变体目录、GitHub/CNB 双源测速、失败回退与进度。</summary>
    public static class WanxiangCatalog
    {
        public const string Tag = "v18.4.0";
        public const string BaseId = "wanxiang-base";
        public const string ProId = "wanxiang-pro";
        public const string GitHubBase = "https://github.com/amzxyz/rime-wanxiang/releases/download/" + Tag + "/";
        public const string CnbBase = "https://cnb.cool/amzxyz/rime-wanxiang/-/releases/download/" + Tag + "/";
        public const int AuxNone = 0, AuxDirect = 1, AuxIndirect = 2;

        public static readonly WanxiangVariant[] Variants = new WanxiangVariant[]
        {
            new WanxiangVariant { Id = "base", Title = "基础版（全拼 / 双拼 + 九键）", File = "rime-wanxiang-base.zip", Bytes = 26091638, Note = "内置，不含辅助码", HasAux = false },
            new WanxiangVariant { Id = "flypy", Title = "小鹤辅助", File = "rime-wanxiang-flypy-fuzhu.zip", Bytes = 30292879, Note = "小鹤双拼 + 小鹤辅助码", HasAux = true },
            new WanxiangVariant { Id = "zrm", Title = "自然码辅助", File = "rime-wanxiang-zrm-fuzhu.zip", Bytes = 31424845, Note = "自然码 + 自然码辅助码", HasAux = true },
            new WanxiangVariant { Id = "wx", Title = "万象辅助", File = "rime-wanxiang-wx-fuzhu.zip", Bytes = 30307169, Note = "万象双拼 + 万象辅助码", HasAux = true },
            new WanxiangVariant { Id = "shouyou", Title = "首右辅助", File = "rime-wanxiang-shouyou-fuzhu.zip", Bytes = 29663509, Note = "首右 + 首右辅助码", HasAux = true },
            new WanxiangVariant { Id = "shyplus", Title = "首右+辅助", File = "rime-wanxiang-shyplus-fuzhu.zip", Bytes = 29883580, Note = "首右+ + 首右辅助码", HasAux = true },
            new WanxiangVariant { Id = "tiger", Title = "虎码首末辅助", File = "rime-wanxiang-tiger-fuzhu.zip", Bytes = 30360349, Note = "虎码首末 + 辅助码", HasAux = true },
            new WanxiangVariant { Id = "moqi", Title = "墨奇辅助", File = "rime-wanxiang-moqi-fuzhu.zip", Bytes = 30405092, Note = "墨奇 + 墨奇辅助码", HasAux = true },
            new WanxiangVariant { Id = "wubi", Title = "五笔前2辅助", File = "rime-wanxiang-wubi-fuzhu.zip", Bytes = 30159189, Note = "五笔前2 + 五笔前2辅助码", HasAux = true },
            new WanxiangVariant { Id = "hanxin", Title = "汉心辅助", File = "rime-wanxiang-hanxin-fuzhu.zip", Bytes = 29933949, Note = "汉心 + 汉心辅助码", HasAux = true }
        };

        public static List<WanxiangVariant> ProVariants()
        {
            List<WanxiangVariant> result = new List<WanxiangVariant>();
            foreach (WanxiangVariant v in Variants) if (v.Id != "base") result.Add(v);
            return result;
        }

        private static readonly object ProbeLock = new object();
        private static int _preferredProbe = 0; // 0 = 未探测, 1 = GitHub, 2 = CNB
        private static DateTime _probeAt = DateTime.MinValue;

        private static string PackUrl(string host, string file)
        {
            return (host == "cnb" ? CnbBase : GitHubBase) + file;
        }

        private static long ProbeMs(string url)
        {
            Stopwatch watch = Stopwatch.StartNew();
            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "GET";
                request.Timeout = 4000;
                request.ReadWriteTimeout = 6000;
                request.AllowAutoRedirect = true;
                request.UserAgent = "BambooIME/" + ProductVersion;
                request.AddRange(0, 0);
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                {
                    int code = (int)response.StatusCode;
                    response.Close();
                    if (code != 200 && code != 206) return -1;
                }
                watch.Stop();
                return watch.ElapsedMilliseconds;
            }
            catch
            {
                return -1;
            }
        }

        public static string ProductVersion
        {
            get { return "0.0.1"; }
        }

        private static void RefreshProbe()
        {
            lock (ProbeLock)
            {
                if (_preferredProbe != 0 && (DateTime.UtcNow - _probeAt).TotalMinutes < 10) return;
                string probeFile = Variants[0].File;
                long gh = ProbeMs(PackUrl("github", probeFile));
                long cnb = ProbeMs(PackUrl("cnb", probeFile));
                if (gh < 0 && cnb < 0) _preferredProbe = 1; // 都探测失败：先试 GitHub，失败后再回退
                else if (cnb >= 0 && (gh < 0 || cnb <= gh)) _preferredProbe = 2;
                else _preferredProbe = 1;
                _probeAt = DateTime.UtcNow;
                DataStore.Log("wanxiang probe github=" + gh + "ms cnb=" + cnb + "ms => " + (_preferredProbe == 2 ? "CNB" : "GitHub"));
            }
        }

        /// <summary>按探测结果排序的下载地址（首选 → 另一源 → GitHub 镜像）。</summary>
        public static List<string> CandidateUrls(string fileName)
        {
            RefreshProbe();
            List<string> urls = new List<string>();
            string first = _preferredProbe == 2 ? "cnb" : "github";
            string second = _preferredProbe == 2 ? "github" : "cnb";
            urls.Add(PackUrl(first, fileName));
            urls.Add(PackUrl(second, fileName));
            string gh = PackUrl("github", fileName);
            urls.Add("https://ghfast.top/" + gh);
            urls.Add("https://gh-proxy.com/" + gh);
            return urls;
        }

        /// <summary>下载指定变体 zip 到缓存目录。多源逐个尝试，全部失败返回 false。</summary>
        public static bool Download(string fileName, string destPath, Action<long, long> onProgress, out string error)
        {
            error = null;
            List<string> errors = new List<string>();
            foreach (string url in CandidateUrls(fileName))
            {
                string oneError;
                if (SchemeNet.DownloadDirect(url, destPath, 20000, 45000, onProgress, out oneError))
                {
                    DataStore.Log("wanxiang download OK " + url);
                    return true;
                }
                errors.Add(url + " → " + oneError);
                DataStore.Log("wanxiang download FAIL " + url + " : " + oneError);
            }
            error = "所有下载源均失败：\r\n" + string.Join("\r\n", errors.ToArray());
            return false;
        }

        public static string DefaultCacheDir
        {
            get { return Path.Combine(DataStore.StagingDir, "wanxiang"); }
        }

        /// <summary>解压 zip；跳过 custom/ 与 *.custom.yaml，防止路径穿越。返回解压文件数。</summary>
        public static int ExtractZip(string zipPath, string destDir, Action<long, long> onProgress, out string error)
        {
            error = null;
            int count = 0;
            long done = 0, total = 0;
            try
            {
                using (ZipArchive archive = ZipFile.OpenRead(zipPath))
                {
                    List<ZipArchiveEntry> entries = new List<ZipArchiveEntry>();
                    string common = null;
                    bool flattenable = true;
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        string name = entry.FullName.Replace('\\', '/');
                        if (name.Length == 0 || name.EndsWith("/")) continue;
                        if (name.StartsWith("/") || name.Contains("..")) continue;
                        if (name.StartsWith("custom/") || name.EndsWith(".custom.yaml")) continue;
                        entries.Add(entry);
                        int slash = name.IndexOf('/');
                        string first = slash > 0 ? name.Substring(0, slash) : "";
                        if (first.Length == 0) flattenable = false;
                        else if (common == null) common = first;
                        else if (common != first) flattenable = false;
                        total += Math.Max(0, entry.Length);
                    }
                    Directory.CreateDirectory(destDir);
                    byte[] buffer = new byte[81920];
                    foreach (ZipArchiveEntry entry in entries)
                    {
                        string name = entry.FullName.Replace('\\', '/');
                        if (flattenable && common != null && name.StartsWith(common + "/")) name = name.Substring(common.Length + 1);
                        string target = Path.Combine(destDir, name.Replace('/', Path.DirectorySeparatorChar));
                        string parent = Path.GetDirectoryName(target);
                        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                        using (Stream source = entry.Open())
                        using (FileStream output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            int read;
                            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                output.Write(buffer, 0, read);
                                done += read;
                                if (onProgress != null) onProgress(done, total);
                            }
                        }
                        count++;
                    }
                }
                return count;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                DataStore.Log("extract zip failed: " + ex);
                return count;
            }
        }

        /// <summary>把目录内容合并复制到目标目录（覆盖同名文件，不删除目标中额外文件）。</summary>
        public static void MergeCopy(string sourceDir, string targetDir)
        {
            Directory.CreateDirectory(targetDir);
            foreach (string dir in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
            {
                string rel = dir.Substring(sourceDir.Length).TrimStart('\\');
                Directory.CreateDirectory(Path.Combine(targetDir, rel));
            }
            foreach (string file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                string rel = file.Substring(sourceDir.Length).TrimStart('\\');
                string target = Path.Combine(targetDir, rel);
                string parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                File.Copy(file, target, true);
            }
        }

        /// <summary>在下载并解压后的方案包里找出 Pro 主方案 id。</summary>
        public static string DetectProSchemaId(string profileDir)
        {
            if (YamlStore.SchemaExists(profileDir, "wanxiang_pro")) return "wanxiang_pro";
            List<string> ids = YamlStore.ListSchemaIds(profileDir);
            foreach (string id in ids)
                if (id.IndexOf("_pro", StringComparison.OrdinalIgnoreCase) >= 0 || id.EndsWith("pro", StringComparison.OrdinalIgnoreCase)) return id;
            return null;
        }
    }

    /// <summary>万象拼音 speller/algebra 的托管补丁与 schema_list / 当前方案的组合写入。</summary>
    public static class WanxiangPatch
    {
        public const string BeginMarker = "# >>> BambooIME 万象拼音托管块（编码与辅助码）";
        public const string EndMarker = "# <<< BambooIME 万象拼音托管块";
        public const string Quanpin = "全拼";

        public static readonly string[] Schemes = new string[]
        {
            "小鹤双拼", "自然码", "搜狗双拼", "微软双拼", "智能ABC", "紫光双拼", "拼音加加",
            "国标双拼", "乱序17", "蓝天双拼", "大牛双拼", "首道双拼", "万象双拼"
        };

        /// <summary>生成 speller/algebra/__patch 的节点列表（26 键）。</summary>
        public static List<string> BuildNodes(bool pro, bool shuangpin, string scheme, int aux)
        {
            string section = pro ? "pro" : "base";
            string enc = (!shuangpin || string.IsNullOrEmpty(scheme)) ? Quanpin : scheme;
            List<string> nodes = new List<string>();
            nodes.Add("wanxiang_algebra:/" + section + "/" + enc);
            if (pro) nodes.Add("wanxiang_algebra:/pro/" + (aux == WanxiangCatalog.AuxIndirect ? "间接辅助" : "直接辅助"));
            nodes.Add("wanxiang_algebra:/26jian");
            return nodes;
        }

        private static void StripManagedBlock(List<string> lines, out List<string> outside, out List<string> preserved)
        {
            outside = new List<string>();
            preserved = new List<string>();
            bool inside = false;
            List<string> block = new List<string>();
            foreach (string line in lines)
            {
                string trimmed = line.Trim();
                if (!inside && trimmed.StartsWith(BeginMarker)) { inside = true; continue; }
                if (inside)
                {
                    if (trimmed.StartsWith(EndMarker)) inside = false;
                    else block.Add(line);
                    continue;
                }
                outside.Add(line);
            }
            // 托管块由本程序重写，但用户在块内额外添加的其它 patch 键仍要保留。
            int patch = YamlStore.FindTopLevelKey(block, "patch");
            if (patch < 0) return;
            int i = patch + 1;
            while (i < block.Count)
            {
                if (string.IsNullOrWhiteSpace(block[i])) { i++; continue; }
                int ind = YamlStore.Indent(block[i]);
                if (ind <= 0) { i++; continue; }
                if (Regex.IsMatch(block[i], @"^[ \t]+(?:speller/algebra|translator/(?:enable_user_dict|contextual_suggestions|enable_completion))\s*:"))
                {
                    int j = i + 1;
                    while (j < block.Count)
                    {
                        if (string.IsNullOrWhiteSpace(block[j])) { j++; continue; }
                        if (YamlStore.Indent(block[j]) <= ind) break;
                        j++;
                    }
                    i = j;
                    continue;
                }
                preserved.Add(block[i]);
                i++;
            }
        }

        /// <summary>把托管的 speller/algebra 节点写入 &lt;schemaId&gt;.custom.yaml，保留块外内容。</summary>
        public static string WriteManagedBlock(string profileDir, string schemaId, List<string> nodes, out string error)
        {
            error = null;
            string file = Path.Combine(profileDir, schemaId + ".custom.yaml");
            List<string> lines = new List<string>();
            try { if (File.Exists(file)) lines = new List<string>(YamlStore.ReadAllLines(file)); }
            catch (Exception ex) { error = "读取 " + file + " 失败：" + ex.Message; return null; }
            WanxiangTuningState existing = WanxiangTuning.FromCustomLines(lines);
            return WriteManagedBlockForTuning(profileDir, schemaId, nodes, existing, out error);
        }

        /// <summary>
        /// 写入编码节点与万象设置（开关、模糊音）。existingSettings 的 Has* 决定是否显式写对应
        /// translator 键；Fuzzy 中已选的模糊音会排在编码引用之前。
        /// </summary>
        public static string WriteManagedBlockForTuning(string profileDir, string schemaId, List<string> nodes, WanxiangTuningState settings, out string error)
        {
            error = null;
            string file = Path.Combine(profileDir, schemaId + ".custom.yaml");
            List<string> lines = new List<string>();
            try { if (File.Exists(file)) lines = new List<string>(YamlStore.ReadAllLines(file)); }
            catch (Exception ex) { error = "读取 " + file + " 失败：" + ex.Message; return null; }

            List<string> outside, preserved;
            StripManagedBlock(lines, out outside, out preserved);
            while (outside.Count > 0 && string.IsNullOrWhiteSpace(outside[outside.Count - 1])) outside.RemoveAt(outside.Count - 1);

            List<string> snippet = new List<string>();
            snippet.Add("  speller/algebra:");
            snippet.Add("    __patch:");
            HashSet<string> seen = new HashSet<string>();
            foreach (string fuzzy in WanxiangTuning.OrderedFuzzy(settings.Fuzzy))
            {
                string node = "wanxiang_algebra:/" + fuzzy;
                if (seen.Add(node)) snippet.Add("      - " + node);
            }
            foreach (string node in nodes)
            {
                if (string.IsNullOrEmpty(node) || node.StartsWith("wanxiang_algebra:/模糊音_")) continue;
                if (seen.Add(node)) snippet.Add("      - " + node);
            }
            if (settings.HasUserDict) snippet.Add("  translator/enable_user_dict: " + (settings.EnableUserDict ? "true" : "false"));
            if (settings.HasContextual) snippet.Add("  translator/contextual_suggestions: " + (settings.ContextualSuggestions ? "true" : "false"));
            if (settings.HasCompletion) snippet.Add("  translator/enable_completion: " + (settings.EnableCompletion ? "true" : "false"));
            snippet.AddRange(preserved);

            List<string> result = new List<string>(outside);
            int patchStart = YamlStore.FindTopLevelKey(result, "patch");
            if (patchStart >= 0)
            {
                if (Regex.IsMatch(result[patchStart], @"^patch\s*:\s*\{\s*\}\s*(#.*)?$")) result[patchStart] = "patch:";
                // 移除旧编码块与旧 translator 托管键（恢复 original 时重写后再统一插入）
                RemovePatchKey(result, patchStart, @"^[ \t]+speller/algebra\s*:\s*(#.*)?$");
                RemovePatchKey(result, patchStart, @"^[ \t]+translator/(enable_user_dict|contextual_suggestions|enable_completion)\s*:.*$");
                int patchEndFinal = YamlStore.SectionEnd(result, patchStart, 0);
                int insertAt = patchEndFinal;
                while (insertAt - 1 > patchStart && string.IsNullOrWhiteSpace(result[insertAt - 1])) insertAt--;
                result.InsertRange(insertAt, snippet);
            }
            else
            {
                if (result.Count > 0) result.Add("");
                result.Add(BeginMarker);
                result.Add("patch:");
                result.AddRange(snippet);
                result.Add(EndMarker);
            }
            try
            {
                YamlStore.WriteLines(file, result);
                return file;
            }
            catch (Exception ex) { error = "写入 " + file + " 失败：" + ex.Message; return null; }
        }

        private static void RemovePatchKey(List<string> lines, int patchStart, string pattern)
        {
            for (int guard = 0; guard < 32; guard++)
            {
                int patchEnd = YamlStore.SectionEnd(lines, patchStart, 0);
                int index = -1;
                for (int i = patchStart + 1; i < patchEnd; i++)
                    if (Regex.IsMatch(lines[i], pattern)) { index = i; break; }
                if (index < 0) return;
                int ind = YamlStore.Indent(lines[index]);
                int j = index + 1;
                while (j < lines.Count)
                {
                    if (string.IsNullOrWhiteSpace(lines[j]) || lines[j].TrimStart().StartsWith("#")) { j++; continue; }
                    if (YamlStore.Indent(lines[j]) <= ind) break;
                    j++;
                }
                int removeEnd = j;
                while (removeEnd > index + 1 && string.IsNullOrWhiteSpace(lines[removeEnd - 1])) removeEnd--;
                lines.RemoveRange(index, removeEnd - index);
            }
        }

        /// <summary>向导最终应用：写托管补丁、把 schema_list 设为该方案、记录为当前方案。</summary>
        public static bool ApplySelection(string profileId, string schemaId, bool pro, bool shuangpin, string scheme, int aux, out string error)
        {
            error = null;
            string profileDir = Path.Combine(DataStore.Root, profileId);
            if (!Directory.Exists(profileDir)) { error = "方案包目录不存在：" + profileDir; return false; }
            if (!YamlStore.SchemaExists(profileDir, schemaId)) { error = "方案包缺少 " + schemaId + ".schema.yaml。"; return false; }
            if (shuangpin && Array.IndexOf(Schemes, scheme) < 0) { error = "未知的双拼方案：" + scheme; return false; }
            if (pro && aux != WanxiangCatalog.AuxDirect && aux != WanxiangCatalog.AuxIndirect) { error = "Pro 方案必须选择直接或间接辅助码。"; return false; }
            if (pro && profileId == WanxiangCatalog.BaseId) { error = "基础版方案包不含 Pro 辅助码。请先在向导中下载并安装 Pro 方案包。"; return false; }
            string file = WriteManagedBlock(profileDir, schemaId, BuildNodes(pro, shuangpin, scheme, aux), out error);
            if (file == null) return false;
            try
            {
                YamlStore.WriteEnabledSchemaIds(profileDir, new List<string> { schemaId }, "由 BambooIME 输入配置向导写入：当前启用的输入方案");
                YamlStore.SetPreviousSchema(profileDir, schemaId);
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }
    }

    /// <summary>HTTP 与哈希公共工具（方案工具与万象下载共用）。</summary>
    public static class SchemeNet
    {
        static SchemeNet()
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
            try { ServicePointManager.DefaultConnectionLimit = 12; } catch { }
        }

        public static string UserAgent { get { return "BambooIME/0.0.1 (Windows; Weasel settings)"; } }

        public static string HttpGetString(string url, int timeoutMs, out string error)
        {
            error = null;
            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "GET";
                request.Timeout = timeoutMs;
                request.ReadWriteTimeout = timeoutMs;
                request.AllowAutoRedirect = true;
                request.UserAgent = UserAgent;
                request.Accept = "application/vnd.github+json, application/json, */*";
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                using (Stream stream = response.GetResponseStream())
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                    return reader.ReadToEnd();
            }
            catch (WebException ex)
            {
                error = ex.Message;
                try
                {
                    HttpWebResponse response = ex.Response as HttpWebResponse;
                    if (response != null)
                    {
                        error = "HTTP " + (int)response.StatusCode + " " + response.StatusDescription;
                        response.Close();
                    }
                }
                catch { }
                return null;
            }
            catch (Exception ex) { error = ex.Message; return null; }
        }

        /// <summary>直接下载到文件；先写 .part，成功后再改名。progress(已下载, 总字节)。</summary>
        public static bool DownloadDirect(string url, string destPath, int timeoutMs, int readWriteTimeoutMs, Action<long, long> progress, out string error)
        {
            error = null;
            string part = destPath + ".download";
            try
            {
                string parent = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "GET";
                request.Timeout = timeoutMs;
                request.ReadWriteTimeout = readWriteTimeoutMs;
                request.AllowAutoRedirect = true;
                request.UserAgent = UserAgent;
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                {
                    int code = (int)response.StatusCode;
                    if (code != 200 && code != 206) { error = "HTTP " + code; return false; }
                    long total = response.ContentLength;
                    long got = 0;
                    byte[] buffer = new byte[81920];
                    using (Stream input = response.GetResponseStream())
                    using (FileStream output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            output.Write(buffer, 0, read);
                            got += read;
                            if (progress != null) progress(got, total);
                        }
                    }
                    if (total > 0 && got != total) { error = "下载不完整：收到 " + got + " / " + total + " 字节"; return false; }
                }
                if (File.Exists(destPath)) File.Delete(destPath);
                File.Move(part, destPath);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                try { if (File.Exists(part)) File.Delete(part); } catch { }
                return false;
            }
        }

        public static bool IsIgnoredLocalPath(string relativePath)
        {
            string path = relativePath.Replace('\\', '/');
            foreach (string seg in path.Split('/'))
            {
                if (seg.Length == 0) return true;
                if (seg.StartsWith(".")) return true;
                if (seg == "build" || seg.EndsWith(".userdb")) return true;
            }
            string file = path.Substring(path.LastIndexOf('/') + 1);
            if (file.EndsWith(".custom.yaml")) return true;
            return false;
        }
    }
}
