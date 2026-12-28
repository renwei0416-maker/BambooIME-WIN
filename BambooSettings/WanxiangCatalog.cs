using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace BambooIME
{
    /// <summary>同一个发布来源的一对记录：下载地址、文件大小和整包 SHA-256 必须来自该来源。</summary>
    public sealed class WanxiangAsset
    {
        public string Host;
        public string File;
        public string Url;
        public long Bytes;
        public string Sha256;
    }

    public sealed class WanxiangCandidate
    {
        public string Label;
        public string Url;
        public WanxiangAsset Asset;
    }

    public delegate bool WanxiangTransport(string url, string destPath, Action<long, long> onProgress, out string error);

    public sealed class WanxiangVariant
    {
        public string Id;
        public string Title;
        public string File;
        public string Note;
        public bool HasAux;
        public WanxiangAsset GitHub;
        public WanxiangAsset Cnb;

        public WanxiangAsset[] OfficialAssets()
        {
            return new WanxiangAsset[] { GitHub, Cnb };
        }
    }

    /// <summary>万象拼音 Release 下载：变体目录、GitHub/CNB 双源测速、失败回退与进度。</summary>
    public static class WanxiangCatalog
    {
        public const string Tag = "v18.4.2";
        public const string BaseId = "wanxiang-base";
        public const string ProId = "wanxiang-pro";
        public const string GitHubBase = "https://github.com/amzxyz/rime-wanxiang/releases/download/" + Tag + "/";
        public const string CnbBase = "https://cnb.cool/amzxyz/rime-wanxiang/-/releases/download/" + Tag + "/";
        public const int AuxNone = 0, AuxDirect = 1, AuxIndirect = 2;

        private static WanxiangVariant Variant(string id, string title, string file, string note, bool hasAux,
            long githubBytes, string githubSha256, long cnbBytes, string cnbSha256)
        {
            return new WanxiangVariant
            {
                Id = id, Title = title, File = file, Note = note, HasAux = hasAux,
                GitHub = new WanxiangAsset { Host = "GitHub", File = file, Url = GitHubBase + file, Bytes = githubBytes, Sha256 = githubSha256 },
                Cnb = new WanxiangAsset { Host = "CNB", File = file, Url = CnbBase + file, Bytes = cnbBytes, Sha256 = cnbSha256 }
            };
        }

        public static readonly WanxiangVariant[] Variants = new WanxiangVariant[]
        {
            Variant("base", "基础版（全拼 / 双拼 + 九键）", "rime-wanxiang-base.zip", "内置，不含辅助码", false,
                26349428, "34f4fcb80f1cb0a4381f360ab10f22492577b0021f7948a1465b5a5b6de17b84",
                26349329, "dfbb2b0659395384d3c5626dd558ae7634716b01b2f1e55d5661b40e8cf36b5e"),
            Variant("flypy", "小鹤辅助", "rime-wanxiang-flypy-fuzhu.zip", "小鹤双拼 + 小鹤辅助码", true,
                30603545, "2f58751488881187e54e97eed6b4a5500e9d29282f5d71466701e8b73ec0620e",
                30603446, "da8e4811b3549c5d006fec536e668c7d18c2c67a3fb2859df0c279f336ae3690"),
            Variant("zrm", "自然码辅助", "rime-wanxiang-zrm-fuzhu.zip", "自然码 + 自然码辅助码", true,
                31751142, "c56b424b12d9ac1540b3552c2a32e7a76ab19a33da40cfbdcf1f41088fbbdfcf",
                31751043, "0e597407099b6286aa98563e1aa04ec8fa91a4a84c10822af69a253c73181034"),
            Variant("wx", "万象辅助", "rime-wanxiang-wx-fuzhu.zip", "万象双拼 + 万象辅助码", true,
                30618330, "33719ddc467fd8715f9e64c38dea50e4b633b70eb2926654d3daed448bcca0f6",
                30618231, "8687a4187f226c861e16b202fe873676e4098c402d8e765eb5f92906f6628f99"),
            Variant("shouyou", "首右辅助", "rime-wanxiang-shouyou-fuzhu.zip", "首右 + 首右辅助码", true,
                29968853, "c4b64a62618a4eb333c2feb1a315596cac64dadb221b3dd40e5f6d8f03121240",
                29968754, "2e96d47031585872fb71eadd5499f26205430e35c8dcb4926d617105819a2008"),
            Variant("shyplus", "首右+辅助", "rime-wanxiang-shyplus-fuzhu.zip", "首右+ + 首右辅助码", true,
                30193472, "0ae3da807179bd7ac9ab6b30817bb9246b2ab00949f7830d66b633d1c83cf036",
                30193373, "2c5774c12c3c273c1eabc6045c5bad09ab41a3ee4f7f37230b73f88444732c3a"),
            Variant("tiger", "虎码首末辅助", "rime-wanxiang-tiger-fuzhu.zip", "虎码首末 + 辅助码", true,
                30673835, "e6516197f750356092913a716e4efaaf71ec32a8a744379670ae0b903c2dd166",
                30673736, "7fcefa544173698e19af67ed7391a5446248431484e71f4974e782d2093d1463"),
            Variant("moqi", "墨奇辅助", "rime-wanxiang-moqi-fuzhu.zip", "墨奇 + 墨奇辅助码", true,
                30717428, "e6ff620d5d886bea5fd1b0a0229b2b19b16eb138ea4edb663e3fb4c1d01b6777",
                30717329, "a6bf8853a9629446c5cd9e599a71ed5baec0b8984bc45db88ce306501119d5e8"),
            Variant("wubi", "五笔前2辅助", "rime-wanxiang-wubi-fuzhu.zip", "五笔前2 + 五笔前2辅助码", true,
                30468204, "d2fa5074ac50437e806a2b00072484ece78f5bceaed70bdec5268b6b2ca7975b",
                30468105, "3294c65d1465d7c6986e007f0e741f48a13644f3fdf732a1cec5c5ea7d1a1dde"),
            Variant("hanxin", "汉心辅助", "rime-wanxiang-hanxin-fuzhu.zip", "汉心 + 汉心辅助码", true,
                30243783, "2f3800fd5c212efd615d12a436bf164b4b1216cb939065706133f8ced093851e",
                30243684, "935e28dde58cb0ae70219a5946d34f5a48d97bd1a258b34c4171ef799acefae9")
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
            get { return "0.0.5"; }
        }

        private static void RefreshProbe()
        {
            lock (ProbeLock)
            {
                if (_preferredProbe != 0 && (DateTime.UtcNow - _probeAt).TotalMinutes < 10) return;
                long gh = ProbeMs(Variants[0].GitHub.Url);
                long cnb = ProbeMs(Variants[0].Cnb.Url);
                if (gh < 0 && cnb < 0) _preferredProbe = 1; // 都探测失败：先试 GitHub，失败后再回退
                else if (cnb >= 0 && (gh < 0 || cnb <= gh)) _preferredProbe = 2;
                else _preferredProbe = 1;
                _probeAt = DateTime.UtcNow;
                DataStore.Log("wanxiang probe github=" + gh + "ms cnb=" + cnb + "ms => " + (_preferredProbe == 2 ? "CNB" : "GitHub"));
            }
        }

        /// <summary>按探测结果排序的候选：首选官方源 → 另一官方源 → GitHub 镜像。每条记录都绑定它所属来源的校验值。</summary>
        public static List<WanxiangCandidate> Candidates(WanxiangVariant variant)
        {
            RefreshProbe();
            List<WanxiangCandidate> candidates = new List<WanxiangCandidate>();
            if (variant == null) return candidates;
            WanxiangAsset first = _preferredProbe == 2 ? variant.Cnb : variant.GitHub;
            WanxiangAsset second = _preferredProbe == 2 ? variant.GitHub : variant.Cnb;
            if (first != null) candidates.Add(new WanxiangCandidate { Label = first.Host, Url = first.Url, Asset = first });
            if (second != null) candidates.Add(new WanxiangCandidate { Label = second.Host, Url = second.Url, Asset = second });
            if (variant.GitHub != null)
            {
                candidates.Add(new WanxiangCandidate { Label = "GitHub 镜像 ghfast.top", Url = "https://ghfast.top/" + variant.GitHub.Url, Asset = variant.GitHub });
                candidates.Add(new WanxiangCandidate { Label = "GitHub 镜像 gh-proxy.com", Url = "https://gh-proxy.com/" + variant.GitHub.Url, Asset = variant.GitHub });
            }
            return candidates;
        }

        /// <summary>按来源各自的大小与 SHA-256 校验整包；通过返回 null，否则返回具体失配项。</summary>
        public static string ValidateAsset(string path, WanxiangAsset asset)
        {
            if (asset == null) return "缺少该来源的校验记录";
            long actual;
            try { actual = File.Exists(path) ? new FileInfo(path).Length : -1; }
            catch (Exception ex) { return "无法读取文件大小：" + ex.Message; }
            if (actual != asset.Bytes) return "大小不一致（期望 " + asset.Bytes + " 字节，实际 " + actual + " 字节）";
            string sha256;
            try { sha256 = ComputeSha256(path); }
            catch (Exception ex) { return "无法计算 SHA-256：" + ex.Message; }
            if (!string.Equals(sha256, asset.Sha256, StringComparison.OrdinalIgnoreCase))
                return "SHA-256 不一致（期望 " + asset.Sha256 + "，实际 " + sha256 + "）";
            return null;
        }

        public static string ComputeSha256(string path)
        {
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(stream);
                StringBuilder text = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) text.Append(b.ToString("x2"));
                return text.ToString();
            }
        }

        /// <summary>缓存文件是否与 GitHub 或 CNB 任一端的整对记录一致；一致才返回对应来源。</summary>
        public static WanxiangAsset FindMatchingAsset(string path, WanxiangVariant variant)
        {
            if (variant == null || !File.Exists(path)) return null;
            foreach (WanxiangAsset asset in variant.OfficialAssets())
                if (asset != null && ValidateAsset(path, asset) == null) return asset;
            return null;
        }

        /// <summary>列出当前文件与两端各自记录的差异，用于失败提示和日志。</summary>
        public static string MismatchDetails(string path, WanxiangVariant variant)
        {
            if (variant == null) return "缺少方案包记录";
            List<string> details = new List<string>();
            foreach (WanxiangAsset asset in variant.OfficialAssets())
                if (asset != null) details.Add(asset.Host + "：" + ValidateAsset(path, asset));
            return details.Count == 0 ? "缺少来源校验记录" : string.Join("；", details.ToArray());
        }

        public static string SourceSizes(WanxiangVariant variant)
        {
            if (variant == null || variant.GitHub == null || variant.Cnb == null) return "缺少来源大小记录";
            return "GitHub " + variant.GitHub.Bytes.ToString("N0") + " 字节　·　CNB " + variant.Cnb.Bytes.ToString("N0") + " 字节";
        }

        /// <summary>下载并逐源校验整包。传输或校验失败删除文件后继续；全部失败或失配时返回 false。</summary>
        public static bool Download(WanxiangVariant variant, string destPath, Action<long, long> onProgress, out string error)
        {
            return DownloadCandidates(Candidates(variant), destPath, onProgress, null, out error);
        }

        /// <summary>按候选顺序传输并逐条核对所属来源的整对记录；传输可替换以便隔离验证回退和删包。</summary>
        internal static bool DownloadCandidates(List<WanxiangCandidate> candidates, string destPath, Action<long, long> onProgress,
            WanxiangTransport transport, out string error)
        {
            error = null;
            List<string> errors = new List<string>();
            if (candidates == null || candidates.Count == 0)
            {
                error = "没有可用的下载源。";
                return false;
            }
            if (transport == null)
            {
                transport = delegate(string url, string path, Action<long, long> progress, out string transportError)
                {
                    return SchemeNet.DownloadDirect(url, path, 20000, 45000, progress, out transportError);
                };
            }
            foreach (WanxiangCandidate candidate in candidates)
            {
                string oneError;
                if (!transport(candidate.Url, destPath, onProgress, out oneError))
                {
                    oneError = oneError ?? "未知错误";
                    string failureCleanup = "";
                    try
                    {
                        if (File.Exists(destPath))
                        {
                            File.Delete(destPath);
                            failureCleanup = "，残留文件已删除";
                        }
                    }
                    catch (Exception ex) { failureCleanup = "，残留文件删除失败：" + ex.Message; }
                    errors.Add(candidate.Label + " → " + oneError + failureCleanup);
                    DataStore.Log("wanxiang download FAIL " + candidate.Label + " " + candidate.Url + " : " + oneError + failureCleanup);
                    continue;
                }
                string invalid = ValidateAsset(destPath, candidate.Asset);
                if (invalid == null)
                {
                    DataStore.Log("wanxiang download OK " + candidate.Label + " " + candidate.Url + " bytes=" + candidate.Asset.Bytes + " sha256=" + candidate.Asset.Sha256);
                    return true;
                }
                string deleteNote = "已删除";
                try { if (File.Exists(destPath)) File.Delete(destPath); }
                catch (Exception ex) { deleteNote = "删除失败：" + ex.Message; }
                errors.Add(candidate.Label + " → " + invalid + "，" + deleteNote);
                DataStore.Log("wanxiang download REJECT " + candidate.Label + " " + candidate.Url + " : " + invalid + "，" + deleteNote);
            }
            error = "所有下载源均失败或未通过校验：\r\n" + string.Join("\r\n", errors.ToArray());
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

        public static string UserAgent { get { return "BambooIME/0.0.5 (Windows; Weasel settings)"; } }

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
                    if (total > 0 && got != total)
                    {
                        error = "下载不完整：收到 " + got + " / " + total + " 字节";
                        try { if (File.Exists(part)) File.Delete(part); } catch { }
                        return false;
                    }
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
