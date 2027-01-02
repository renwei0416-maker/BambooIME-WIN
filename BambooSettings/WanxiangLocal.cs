using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace BambooIME
{
    /// <summary>内置万象方案快照、按目标渲染及本地安装。全程只读安装包 seed，不联网。</summary>
    public sealed class WanxiangLocalException : Exception
    {
        public WanxiangLocalException(string message) : base(message) { }
    }

    public sealed class WanxiangAuxOption
    {
        public string Code;
        public string Name;
        public string Title;
        public string SourceColumn;
        public string Codes;
        public string Chaifen;
        public bool IsCustom;
    }

    public sealed class WanxiangTargetOption
    {
        public string Id;
        public string Kind;
        public string Title;
    }

    public sealed class WanxiangPlanItem
    {
        public string Kind;
        public string Source;
        public string Target;
    }

    public sealed class WanxiangSeedIndex
    {
        public string Format;
        public string Name;
        public string Version;
        public string WanxiangVersion;
        public string UpstreamRef;
        public string UpstreamCommit;
        public string OverlayDir;
        public string ChaifenTarget;
        public string InjectSeparator;
        public readonly List<WanxiangTargetOption> Targets = new List<WanxiangTargetOption>();
        public readonly List<string> CommonFiles = new List<string>();
        public readonly List<string> BaseOnlyFiles = new List<string>();
        public readonly List<string> ProOverlayFiles = new List<string>();
        public readonly List<WanxiangPlanItem> ProGenerated = new List<WanxiangPlanItem>();
        public readonly List<WanxiangAuxOption> Auxiliary = new List<WanxiangAuxOption>();
    }

    public sealed class WanxiangSeed : IDisposable
    {
        public const string BundleDirName = "wanxiang";
        public const string IndexRelative = "bamboo/index.yaml";

        public string ZipPath;
        public string Root;
        public string SnapshotId;
        public WanxiangSeedIndex Index;

        public void Dispose() { }

        public static string BundleZipPath()
        {
            string dir = Path.Combine(DataStore.InstallDir, "seed", BundleDirName);
            if (!Directory.Exists(dir))
                throw new WanxiangLocalException("安装包缺少内置万象方案快照：\r\n" + dir + "\r\n请重新安装完整的竹韵输入法。");
            string[] files = Directory.GetFiles(dir, "Bamboo_wanxiang-*.zip", SearchOption.TopDirectoryOnly);
            if (files.Length == 0)
                throw new WanxiangLocalException("安装包的内置万象方案目录中没有方案压缩包：\r\n" + dir);
            if (files.Length > 1)
                throw new WanxiangLocalException("安装包内置了多个万象方案快照，无法判断使用哪一个：\r\n" + dir);
            return files[0];
        }

        public static WanxiangSeed Open(string zipOverride = null)
        {
            string zip = string.IsNullOrEmpty(zipOverride) ? BundleZipPath() : zipOverride;
            if (!File.Exists(zip))
                throw new WanxiangLocalException("内置万象方案快照不存在：\r\n" + zip);
            string hash = Sha256File(zip);
            // 解压目录固定为 wanxiang-seed（不再按哈希各留一份）；.bamboo-snapshot 记录完整哈希用于判断是否过期。
            string cache = Path.Combine(DataStore.StagingDir, DataRetention.SeedCacheName);
            string marker = Path.Combine(cache, ".bamboo-snapshot");
            bool valid = false;
            try { valid = File.Exists(marker) && File.ReadAllText(marker).Trim() == hash; } catch { valid = false; }
            if (!valid)
            {
                Directory.CreateDirectory(DataStore.StagingDir);
                string temp = Path.Combine(DataStore.StagingDir, DataRetention.SeedTempPrefix + Guid.NewGuid().ToString("N"));
                try
                {
                    ExtractZip(zip, temp, hash);
                    // 先解压到临时目录并校验；旧缓存改名为 old-* 保留，新缓存就位失败时移回旧缓存。
                    string previous = null;
                    if (Directory.Exists(cache))
                    {
                        previous = Path.Combine(DataStore.StagingDir, DataRetention.SeedOldPrefix + Guid.NewGuid().ToString("N"));
                        Directory.Move(cache, previous);
                    }
                    try
                    {
                        Directory.Move(temp, cache);
                    }
                    catch
                    {
                        if (previous != null)
                        {
                            try { if (!Directory.Exists(cache)) Directory.Move(previous, cache); } catch { }
                        }
                        throw;
                    }
                    if (previous != null) TryDeleteDirectory(previous);
                }
                catch
                {
                    TryDeleteDirectory(temp);
                    throw;
                }
            }
            string indexPath = FindIndex(cache);
            if (indexPath == null)
            {
                TryDeleteDirectory(cache);
                throw new WanxiangLocalException("内置万象方案快照中找不到 bamboo/index.yaml，无法部署。");
            }
            string root = Path.GetDirectoryName(Path.GetDirectoryName(indexPath));
            WanxiangSeed seed = new WanxiangSeed();
            seed.ZipPath = zip;
            seed.Root = root;
            seed.SnapshotId = hash;
            seed.Index = LoadIndex(root);
            return seed;
        }

        public string FilePath(string relative)
        {
            return Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
        }

        private static string FindIndex(string extracted)
        {
            try
            {
                string[] found = Directory.GetFiles(extracted, "index.yaml", SearchOption.AllDirectories);
                for (int i = 0; i < found.Length; i++)
                {
                    if (string.Equals(Path.GetFileName(Path.GetDirectoryName(found[i])), "bamboo", StringComparison.OrdinalIgnoreCase))
                        return found[i];
                }
            }
            catch { }
            return null;
        }

        private static void ExtractZip(string zipPath, string destination, string expectedHash)
        {
            Directory.CreateDirectory(destination);
            string baseFull = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            using (ZipArchive archive = ZipFile.OpenRead(zipPath))
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string name = entry.FullName.Replace('\\', '/');
                    if (name.Length == 0 || name.StartsWith("/", StringComparison.Ordinal)) continue;
                    string[] parts = name.Split('/');
                    bool unsafeName = false;
                    for (int i = 0; i < parts.Length; i++)
                    {
                        if (parts[i].Length == 0 || parts[i] == "." || parts[i] == ".." || parts[i].IndexOf(':') >= 0)
                        {
                            unsafeName = true;
                            break;
                        }
                    }
                    if (unsafeName) continue;
                    string full = Path.GetFullPath(Path.Combine(destination, name.Replace('/', Path.DirectorySeparatorChar)));
                    if (!full.StartsWith(baseFull, StringComparison.OrdinalIgnoreCase))
                        throw new WanxiangLocalException("内置万象方案压缩包包含不安全的路径：" + entry.FullName);
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
                    {
                        Directory.CreateDirectory(full);
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(full));
                    entry.ExtractToFile(full, true);
                }
            }
            File.WriteAllText(Path.Combine(destination, ".bamboo-snapshot"), expectedHash, new UTF8Encoding(false));
        }

        private static WanxiangSeedIndex LoadIndex(string root)
        {
            string text = File.ReadAllText(Path.Combine(root, IndexRelative.Replace('/', Path.DirectorySeparatorChar)), Encoding.UTF8);
            YamlNode node = YamlLite.Parse(text);
            WanxiangSeedIndex index = new WanxiangSeedIndex();
            index.Format = Required(node, "format");
            if (index.Format != "bamboo.wanxiang.index/2")
                throw new WanxiangLocalException("内置万象方案索引格式不受支持：" + index.Format);
            index.Name = Required(node, "name");
            index.Version = Required(node, "version");
            index.WanxiangVersion = Required(node, "wanxiang_version");
            index.UpstreamRef = Required(node, "upstream_ref");
            index.UpstreamCommit = Required(node, "upstream_commit");
            index.OverlayDir = Required(node, "pro_overlay_dir");
            index.ChaifenTarget = Required(node, "aux_chaifen_target");
            index.InjectSeparator = Required(node, "aux_inject_separator");
            index.CommonFiles.AddRange(RequiredList(node, "common_files"));
            index.BaseOnlyFiles.AddRange(RequiredList(node, "base_only_files"));
            index.ProOverlayFiles.AddRange(RequiredList(node, "pro_overlay_files"));
            foreach (YamlNode item in RequiredMapList(node, "deploy_targets"))
            {
                WanxiangTargetOption target = new WanxiangTargetOption();
                target.Id = Required(item, "id");
                target.Kind = Required(item, "kind");
                target.Title = Required(item, "title");
                index.Targets.Add(target);
            }
            foreach (YamlNode item in RequiredMapList(node, "pro_generated_dicts"))
            {
                WanxiangPlanItem itemPlan = new WanxiangPlanItem();
                itemPlan.Kind = "inject";
                itemPlan.Source = Required(item, "source");
                itemPlan.Target = Required(item, "target");
                index.ProGenerated.Add(itemPlan);
            }
            foreach (YamlNode item in RequiredMapList(node, "auxiliary"))
            {
                WanxiangAuxOption aux = new WanxiangAuxOption();
                aux.Code = Required(item, "aux");
                aux.Name = Required(item, "name");
                aux.Title = Required(item, "title");
                aux.SourceColumn = Required(item, "source_column");
                aux.Codes = Required(item, "codes");
                aux.Chaifen = Required(item, "chaifen");
                index.Auxiliary.Add(aux);
            }
            if (index.Targets.Count == 0 || index.Auxiliary.Count == 0 || index.CommonFiles.Count == 0 || index.ProGenerated.Count == 0)
                throw new WanxiangLocalException("内置万象方案索引不完整。");
            return index;
        }

        private static string Required(YamlNode node, string key)
        {
            YamlNode value = node == null ? null : node.Get(key);
            string scalar = value == null ? null : value.ScalarValue;
            if (string.IsNullOrEmpty(scalar)) throw new WanxiangLocalException("内置万象方案索引缺少字段：" + key);
            return scalar;
        }

        private static List<string> RequiredList(YamlNode node, string key)
        {
            YamlNode value = node == null ? null : node.Get(key);
            if (value == null || value.List == null || value.List.Count == 0)
                throw new WanxiangLocalException("内置万象方案索引缺少列表：" + key);
            List<string> result = new List<string>();
            foreach (YamlNode item in value.List)
            {
                string scalar = item == null ? null : item.ScalarValue;
                if (string.IsNullOrEmpty(scalar)) throw new WanxiangLocalException("内置万象方案索引列表含空项：" + key);
                result.Add(scalar);
            }
            return result;
        }

        private static List<YamlNode> RequiredMapList(YamlNode node, string key)
        {
            YamlNode value = node == null ? null : node.Get(key);
            if (value == null || value.List == null || value.List.Count == 0)
                throw new WanxiangLocalException("内置万象方案索引缺少列表：" + key);
            List<YamlNode> result = new List<YamlNode>();
            foreach (YamlNode item in value.List)
            {
                if (item == null || item.Map == null) throw new WanxiangLocalException("内置万象方案索引列表格式不正确：" + key);
                result.Add(item);
            }
            return result;
        }

        public static string Sha256File(string path)
        {
            using (FileStream stream = File.OpenRead(path))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(stream);
                StringBuilder text = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) text.Append(hash[i].ToString("x2"));
                return text.ToString();
            }
        }

        private static void TryDeleteDirectory(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
        }
    }

    /// <summary>把源分支 tools/deploy.py 的 build_plan/render 语义在设置程序中本地实现。</summary>
    public static class WanxiangLocalRenderer
    {
        public static List<WanxiangPlanItem> BuildPlan(WanxiangSeed seed, string targetId, string auxCode)
        {
            string kind = null;
            foreach (WanxiangTargetOption target in seed.Index.Targets)
                if (target.Id == targetId) kind = target.Kind;
            if (kind == null) throw new WanxiangLocalException("内置方案中没有部署目标：" + targetId);
            List<WanxiangPlanItem> plan = new List<WanxiangPlanItem>();
            foreach (string file in seed.Index.CommonFiles)
                plan.Add(new WanxiangPlanItem { Kind = "copy", Source = file, Target = file });
            if (kind == "base")
            {
                foreach (string file in seed.Index.BaseOnlyFiles)
                    plan.Add(new WanxiangPlanItem { Kind = "copy", Source = file, Target = file });
            }
            else if (kind == "pro")
            {
                WanxiangAuxOption aux = FindAux(seed, auxCode);
                foreach (string file in seed.Index.ProOverlayFiles)
                    plan.Add(new WanxiangPlanItem
                    {
                        Kind = "copy",
                        Source = seed.Index.OverlayDir + "/" + file,
                        Target = file
                    });
                foreach (WanxiangPlanItem generated in seed.Index.ProGenerated)
                    plan.Add(new WanxiangPlanItem { Kind = "inject", Source = generated.Source, Target = generated.Target });
                if (aux.IsCustom)
                {
                    // 自定义 YAML 只有字码，没有内置拆分表的部件串。渲染时从同一码表
                    // 生成仅含读法的注释表，不猜测部件拆分；注入词库仍只使用原 YAML。
                    plan.Add(new WanxiangPlanItem
                    {
                        Kind = "custom-chaifen",
                        Source = aux.Codes,
                        Target = seed.Index.ChaifenTarget
                    });
                }
                else
                {
                    plan.Add(new WanxiangPlanItem
                    {
                        Kind = "copy",
                        Source = aux.Chaifen,
                        Target = seed.Index.ChaifenTarget
                    });
                }
            }
            else throw new WanxiangLocalException("不支持的部署目标类型：" + kind);

            HashSet<string> targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (WanxiangPlanItem item in plan)
            {
                bool customChaifen = item.Kind == "custom-chaifen";
                if ((!customChaifen && !IsSafeRelative(item.Source)) || !IsSafeRelative(item.Target))
                    throw new WanxiangLocalException("内置方案索引包含不安全的相对路径：" + item.Source + " -> " + item.Target);
                if (!targets.Add(item.Target))
                    throw new WanxiangLocalException("内置方案索引的部署目标重复：" + item.Target);
                string source = customChaifen ? item.Source : seed.FilePath(item.Source);
                if (!File.Exists(source))
                    throw new WanxiangLocalException(customChaifen
                        ? "已选的自定义辅助码文件不存在：" + item.Source
                        : "内置方案快照缺少文件：" + item.Source);
            }
            return plan;
        }

        public static WanxiangAuxOption FindAux(WanxiangSeed seed, string code)
        {
            return WanxiangAuxLibrary.Find(seed, code);
        }

        /// <summary>渲染到空目录（调用方提供新建的暂存目录）。返回写入文件数。</summary>
        public static int Render(WanxiangSeed seed, string targetId, string auxCode, string outDir)
        {
            List<WanxiangPlanItem> plan = BuildPlan(seed, targetId, auxCode);
            bool isPro = targetId == WanxiangCatalog.ProId;
            string kind = isPro ? "pro" : "base";
            Dictionary<string, string> auxMap = null;
            if (isPro)
            {
                auxMap = LoadAuxMap(seed, auxCode);
                foreach (WanxiangPlanItem item in plan)
                {
                    if (item.Kind != "inject") continue;
                    string label = item.Source;
                    string text = InjectAuxCodes(ReadUtf8(seed.FilePath(item.Source)), auxMap, seed.Index.InjectSeparator, out string warning);
                    if (warning != null)
                        throw new WanxiangLocalException("辅助码注入无法对齐：" + warning + "（未写入任何用户方案文件）");
                    WriteUtf8(Path.Combine(outDir, item.Target.Replace('/', Path.DirectorySeparatorChar)), text);
                }
                foreach (WanxiangPlanItem item in plan)
                {
                    if (item.Kind != "custom-chaifen") continue;
                    WriteUtf8(Path.Combine(outDir, item.Target.Replace('/', Path.DirectorySeparatorChar)), BuildCustomChaifen(auxMap));
                }
            }
            foreach (WanxiangPlanItem item in plan)
            {
                if (item.Kind != "copy") continue;
                string dest = Path.Combine(outDir, item.Target.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(seed.FilePath(item.Source), dest, true);
            }
            return plan.Count;
        }

        private static bool IsSafeRelative(string relative)
        {
            if (string.IsNullOrEmpty(relative) || relative.IndexOf('\\') >= 0 || relative.IndexOf(':') >= 0 || relative.StartsWith("/", StringComparison.Ordinal)) return false;
            string[] parts = relative.Split('/');
            for (int i = 0; i < parts.Length; i++)
                if (parts[i].Length == 0 || parts[i] == "." || parts[i] == "..") return false;
            return true;
        }

        public static Dictionary<string, string> LoadAuxMap(WanxiangSeed seed, string auxCode)
        {
            WanxiangAuxOption aux = FindAux(seed, auxCode);
            string sourcePath = aux.IsCustom ? aux.Codes : seed.FilePath(aux.Codes);
            string label = aux.IsCustom ? "自定义辅助码 " + aux.Code : aux.Codes;
            string text = ReadUtf8(sourcePath);
            YamlNode root = YamlLite.Parse(text);
            if (RequiredScalar(root, "format") != "bamboo-aux-codes/2")
                throw new WanxiangLocalException("辅助码规范源格式不受支持：" + label);
            if (RequiredScalar(root, "aux") != aux.Code)
                throw new WanxiangLocalException("辅助码规范源与索引不一致：" + label);
            YamlNode entries = root.Get("entries");
            if (entries == null || entries.Map == null || entries.Map.Count == 0)
                throw new WanxiangLocalException("辅助码规范源没有码表：" + label);
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, YamlNode> pair in entries.Map)
            {
                if (pair.Value == null || pair.Value.List == null || pair.Value.List.Count == 0)
                    throw new WanxiangLocalException("辅助码规范源的码表项格式不正确：" + pair.Key);
                List<string> codes = new List<string>();
                foreach (YamlNode code in pair.Value.List)
                {
                    string scalar = code == null ? null : code.ScalarValue;
                    if (string.IsNullOrEmpty(scalar)) throw new WanxiangLocalException("辅助码规范源包含空读法：" + pair.Key);
                    codes.Add(scalar);
                }
                // 一个读音可能有多个辅助码，用逗号并列；读音与辅助码组之间才用索引里的分隔符。
                map[pair.Key] = string.Join(",", codes.ToArray());
            }
            return map;
        }

        /// <summary>自定义辅助码只有字→读法，不伪造拆分部件。按字符序生成稳定的候选注释表。</summary>
        private static string BuildCustomChaifen(Dictionary<string, string> auxMap)
        {
            List<string> characters = new List<string>(auxMap.Keys);
            characters.Sort(StringComparer.Ordinal);
            StringBuilder table = new StringBuilder();
            foreach (string character in characters)
                table.Append(character).Append('\t').Append(auxMap[character]).Append('\n');
            return table.ToString();
        }

        private static string RequiredScalar(YamlNode node, string key)
        {
            YamlNode value = node == null ? null : node.Get(key);
            string scalar = value == null ? null : value.ScalarValue;
            if (string.IsNullOrEmpty(scalar)) throw new WanxiangLocalException("辅助码规范源缺少字段：" + key);
            return scalar;
        }

        private static string ReadUtf8(string path)
        {
            string text;
            using (StreamReader reader = new StreamReader(path, Encoding.UTF8, true)) text = reader.ReadToEnd();
            return text;
        }

        private static void WriteUtf8(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }

        /// <summary>
        /// 与 sources/tools/deploy.py 的 inject_aux_codes 保持同一规则：读取 "...": 之后的词条，
        /// 逐行给音节追加辅助码；词条完全无法对齐时中止，不猜测、不跳过。
        /// </summary>
        public static string InjectAuxCodes(string text, Dictionary<string, string> auxMap, string sep, out string warning)
        {
            return InjectAuxCodes(text, auxMap, sep, false, out warning);
        }

        /// <summary>
        /// 扩展词库可能有超出当前码表的字。无法对齐的单行保留读音但不生成臆测辅助码，
        /// 并把第一处问题作为 warning 返回；已有可对齐位置继续按同一规则注入。
        /// </summary>
        public static string InjectAuxCodesTolerant(string text, Dictionary<string, string> auxMap, string sep,
            out string warning)
        {
            return InjectAuxCodes(text, auxMap, sep, true, out warning);
        }

        private static string InjectAuxCodes(string text, Dictionary<string, string> auxMap, string sep,
            bool tolerant, out string warning)
        {
            warning = null;
            string normalized = text.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n');
            StringBuilder output = new StringBuilder(normalized.Length * 2);
            bool processing = false;
            int start = 0;
            while (start <= normalized.Length)
            {
                int end = normalized.IndexOf('\n', start);
                bool hasNewline = end >= 0;
                string line = hasNewline ? normalized.Substring(start, end - start) : normalized.Substring(start);
                string original = line + (hasNewline ? "\n" : "");
                if (!processing)
                {
                    output.Append(original);
                    if (line.IndexOf("...", StringComparison.Ordinal) >= 0) processing = true;
                }
                else
                {
                    string raw = line.TrimEnd('\r');
                    if (raw.Length == 0 || raw.TrimStart().StartsWith("#", StringComparison.Ordinal))
                    {
                        output.Append(raw).Append('\n');
                    }
                    else
                    {
                        string[] parts = raw.Split('\t');
                        if (parts.Length == 1) output.Append(raw).Append('\n');
                        else
                        {
                            string han = parts[0];
                            string col2 = parts.Length > 1 ? parts[1] : "";
                            string col3 = parts.Length > 2 ? parts[2] : "";
                            string col4 = parts.Length > 3 ? parts[3] : "";
                            if (AllDigits(col2)) { col3 = col2; col2 = ""; }
                            string stripped = raw.Trim();
                            if (stripped == "的\td\t1000" || stripped == "了\tl\t999" || stripped == "吗\tm\t999" || stripped == "吧\tb\t999")
                            {
                                output.Append(raw).Append('\n');
                            }
                            else
                            {
                                string[] pinyins = col2.Length == 0 ? new string[0] : col2.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                                List<string> keys = BuildAlignmentKeys(han, pinyins);
                                if (keys == null)
                                {
                                    if (!tolerant)
                                    {
                                        warning = "无法对齐的词条：" + raw;
                                        return null;
                                    }
                                    if (warning == null) warning = "无法对齐的词条（保留原读音，未生成辅助码）：" + raw;
                                    keys = new List<string>();
                                }
                                StringBuilder cols = new StringBuilder();
                                for (int i = 0; i < pinyins.Length; i++)
                                {
                                    if (i > 0) cols.Append(' ');
                                    string key = i < keys.Count ? keys[i] : null;
                                    string code = "";
                                    if (!string.IsNullOrEmpty(key)) auxMap.TryGetValue(key, out code);
                                    cols.Append(pinyins[i]).Append(sep).Append(code ?? "");
                                }
                                string newCol2 = cols.ToString();
                                output.Append(han).Append('\t').Append(newCol2);
                                if (col4.Length > 0)
                                {
                                    output.Append('\t').Append(col3).Append('\t').Append(col4).Append('\n');
                                }
                                else
                                {
                                    if (col3.Length > 0) output.Append('\t').Append(col3);
                                    output.Append('\n');
                                }
                            }
                        }
                    }
                }
                if (!hasNewline) break;
                start = end + 1;
                if (start == normalized.Length) break;
            }
            return output.ToString();
        }

        private static bool AllDigits(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < text.Length; i++)
                if (!char.IsDigit(text[i])) return false;
            return true;
        }

        private sealed class Unit
        {
            public bool IsCjk;
            public string Text;
        }

        private sealed class AlignmentMemo
        {
            public readonly Dictionary<long, string[]> Values = new Dictionary<long, string[]>();
        }

        /// <summary>返回每个音节对齐的汉字（无查码位置为 null）；无法对齐返回 null。</summary>
        private static List<string> BuildAlignmentKeys(string word, string[] pinyins)
        {
            List<string> scalars = Scalars(word);
            List<string> hanChars = new List<string>();
            for (int i = 0; i < scalars.Count; i++) if (IsCjk(scalars[i])) hanChars.Add(scalars[i]);
            if (hanChars.Count == pinyins.Length) return hanChars;
            List<Unit> units = new List<Unit>();
            StringBuilder english = new StringBuilder();
            for (int i = 0; i < scalars.Count; i++)
            {
                string scalar = scalars[i];
                if (char.IsWhiteSpace(scalar, 0)) continue;
                if (IsCjk(scalar))
                {
                    if (english.Length > 0) { units.Add(new Unit { IsCjk = false, Text = english.ToString() }); english.Length = 0; }
                    units.Add(new Unit { IsCjk = true, Text = scalar });
                }
                else english.Append(scalar);
            }
            if (english.Length > 0) units.Add(new Unit { IsCjk = false, Text = english.ToString() });
            AlignmentMemo memo = new AlignmentMemo();
            string[] result = SolveAlignment(units, pinyins, 0, 0, memo);
            if (result == null) return null;
            return new List<string>(result);
        }

        private static string[] SolveAlignment(List<Unit> units, string[] segs, int u, int s, AlignmentMemo memo)
        {
            long key = ((long)u << 32) | (uint)s;
            string[] cached;
            if (memo.Values.TryGetValue(key, out cached)) return cached;
            string[] result;
            if (u == units.Count && s == segs.Length) result = new string[0];
            else if (u == units.Count || s == segs.Length) result = null;
            else
            {
                Unit unit = units[u];
                if (unit.IsCjk)
                {
                    string[] tail = SolveAlignment(units, segs, u + 1, s + 1, memo);
                    if (tail == null) result = null;
                    else
                    {
                        result = new string[tail.Length + 1];
                        result[0] = unit.Text;
                        Array.Copy(tail, 0, result, 1, tail.Length);
                    }
                }
                else
                {
                    string enText = unit.Text.ToLowerInvariant();
                    string current = "";
                    string mapped = NonHanToHan(unit.Text);
                    result = null;
                    for (int k = s; k < segs.Length && result == null; k++)
                    {
                        current += segs[k].ToLowerInvariant();
                        if (current == enText)
                        {
                            string[] tail = SolveAlignment(units, segs, u + 1, k + 1, memo);
                            if (tail != null)
                            {
                                int offset = k - s;
                                result = new string[1 + offset + tail.Length];
                                result[0] = mapped;
                                Array.Copy(tail, 0, result, 1 + offset, tail.Length);
                            }
                        }
                    }
                    if (result == null)
                    {
                        int remainingCn = 0;
                        for (int i = u + 1; i < units.Count; i++) if (units[i].IsCjk) remainingCn++;
                        int maxConsume = segs.Length - s - remainingCn;
                        for (int consume = maxConsume; consume > 0 && result == null; consume--)
                        {
                            string[] tail = SolveAlignment(units, segs, u + 1, s + consume, memo);
                            if (tail != null)
                            {
                                result = new string[1 + (consume - 1) + tail.Length];
                                result[0] = mapped;
                                Array.Copy(tail, 0, result, consume, tail.Length);
                            }
                        }
                    }
                }
            }
            memo.Values[key] = result;
            return result;
        }

        private static string NonHanToHan(string text)
        {
            switch (text)
            {
                case "0": return "零";
                case "1": return "一";
                case "2": return "二";
                case "3": return "三";
                case "4": return "四";
                case "5": return "五";
                case "6": return "六";
                case "7": return "七";
                case "8": return "八";
                case "9": return "九";
                default: return null;
            }
        }

        private static List<string> Scalars(string text)
        {
            List<string> result = new List<string>();
            for (int i = 0; i < text.Length;)
            {
                int width = char.IsSurrogatePair(text, i) ? 2 : 1;
                result.Add(text.Substring(i, width));
                i += width;
            }
            return result;
        }

        private static bool IsCjk(string scalar)
        {
            int cp = char.ConvertToUtf32(scalar, 0);
            return cp == 0x3007 ||
                (cp >= 0x2E80 && cp <= 0x2EFF) ||
                (cp >= 0x2F00 && cp <= 0x2FDF) ||
                (cp >= 0x3400 && cp <= 0x4DBF) ||
                (cp >= 0x4E00 && cp <= 0x9FFF) ||
                (cp >= 0x20000 && cp <= 0x3347F);
        }
    }

    public sealed class WanxiangInstallOutcome
    {
        public bool Ok;
        public string Stage = "";
        public string Error;
        public bool Restored;
        public string BackupDir = "";
        public string SchemaId = "";
        public string TargetDir = "";
        public string Version = "";
        public string SnapshotId = "";
        public string AuxCode = "";
        public int FilesWritten;
    }

    /// <summary>
    /// 设置向导的本地部署流程（无界面）：打开内置快照、渲染到暂存、必要时停止服务与备份，
    /// 合并写入目标目录（保留已有 custom 与用户词库），写托管配置，切换并部署；失败时恢复。
    /// </summary>
    public sealed class WanxiangLocalFlow
    {
        public Func<bool> IsServerRunning;
        public Func<ToolResult> StopServer;
        public Action StartServer;
        public Func<ToolResult> Deploy;
        public Func<string, ToolResult> SwitchProfile;
        public string SeedZipOverride;
        public string RootOverride;

        public WanxiangLocalFlow()
        {
            IsServerRunning = delegate { return RimeBridge.IsServerRunning() || RimeBridge.IsVoiceRunning(); };
            StopServer = RimeBridge.StopInputServices;
            // Only resume after files/rollback are final; do not let server auto-maintenance
            // start another deployment behind the wizard's explicit transaction.
            StartServer = delegate { RimeBridge.StartServer(true); };
            Deploy = RimeBridge.Deploy;
            SwitchProfile = delegate(string id) { return RimeBridge.SwitchProfile(id); };
        }

        public WanxiangInstallOutcome Install(string targetId, int auxMode, bool shuangpin, string scheme, string auxCode)
        {
            WanxiangInstallOutcome outcome = new WanxiangInstallOutcome();
            string stage = null;
            string target = null;
            bool existing = false;
            bool serviceStopped = false;
            bool wasRunning = false;
            bool changed = false;
            bool backupCreated = false;
            try
            {
                bool pro = targetId == WanxiangCatalog.ProId;
                if (!pro && targetId != WanxiangCatalog.BaseId)
                    throw new WanxiangLocalException("未知的方案目标：" + targetId);
                if (pro && auxMode != WanxiangCatalog.AuxDirect && auxMode != WanxiangCatalog.AuxIndirect)
                    throw new WanxiangLocalException("万象 Pro 必须选择直接或间接辅助码。");
                if (!pro) { auxMode = WanxiangCatalog.AuxNone; auxCode = ""; }

                using (WanxiangSeed seed = WanxiangSeed.Open(SeedZipOverride))
                {
                    outcome.Version = seed.Index.Version;
                    outcome.SnapshotId = seed.SnapshotId;
                    outcome.AuxCode = auxCode ?? "";
                    string rootDir = string.IsNullOrEmpty(RootOverride) ? DataStore.Root : RootOverride;
                    target = Path.Combine(rootDir, targetId);
                    outcome.TargetDir = target;
                    outcome.SchemaId = pro ? "wanxiang_pro" : "wanxiang";
                    existing = Directory.Exists(target) && Directory.GetFileSystemEntries(target).Length > 0;

                    outcome.Stage = "渲染方案到暂存目录";
                    stage = Path.Combine(DataStore.StagingDir, "wanxiang-local-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(stage);
                    int rendered = WanxiangLocalRenderer.Render(seed, targetId, pro ? auxCode : null, stage);

                    outcome.Stage = "准备扩展词库";
                    string extraError;
                    if (!WanxiangExtras.EnsureEnabledCached(rootDir, targetId, out extraError, null))
                        throw new WanxiangLocalException(extraError);

                    outcome.Stage = "停止输入法服务";
                    wasRunning = IsServerRunning();
                    if (wasRunning)
                    {
                        ToolResult stop = StopServer();
                        if (!stop.Ok) throw new WanxiangLocalException("无法停止输入法服务，尚未改动任何方案文件：" + stop.ToMessage());
                        for (int i = 0; i < 40 && IsServerRunning(); i++) System.Threading.Thread.Sleep(100);
                        if (IsServerRunning()) throw new WanxiangLocalException("输入法服务仍在运行，尚未改动任何方案文件。请稍后重试。");
                    }
                    serviceStopped = true;
                    if (existing)
                    {
                        outcome.Stage = "备份现有方案";
                        outcome.BackupDir = WizardProFlow.BackupDirectory(target, targetId);
                        backupCreated = true;
                    }

                    outcome.Stage = "写入方案文件";
                    changed = true;
                    if (existing)
                    {
                        try { WizardProFlow.ClearDirectoryContents(Path.Combine(target, "build")); }
                        catch (Exception ex) { throw new WanxiangLocalException("清空 build 缓存失败：" + WizardProFlow.DescribeFileFailure(ex)); }
                    }
                    outcome.FilesWritten = MergeStage(stage, target);
                    string extraWarning;
                    if (!WanxiangExtras.ApplyEnabledToTarget(rootDir, targetId, pro ? auxCode : "", target,
                        SeedZipOverride, out extraError, out extraWarning))
                        throw new WanxiangLocalException("启用扩展词库失败：" + extraError);

                    outcome.Stage = "写入配置";
                    string configError;
                    if (!WanxiangPatch.ApplySelection(targetId, outcome.SchemaId, pro, shuangpin,
                        string.IsNullOrEmpty(scheme) ? "" : scheme, auxMode, out configError))
                        throw new WanxiangLocalException("写入配置失败：" + configError);

                    outcome.Stage = "切换并重新部署";
                    ToolResult result;
                    bool switched = DataStore.GetActiveProfile(DataStore.LoadState()) != targetId;
                    if (switched)
                        result = SwitchProfile(targetId);
                    else
                        result = Deploy();
                    if (!result.Ok) throw new WanxiangLocalException("部署失败：" + result.ToMessage());
                    if (!switched)
                    {
                        StartServer();
                        serviceStopped = false;
                    }
                    else
                    {
                        // The real SwitchProfile starts the newly active service only after deploy.
                        serviceStopped = false;
                    }
                    outcome.Ok = true;
                    outcome.Stage = "完成";
                    WanxiangExtras.SaveAuxCode(rootDir, targetId, pro ? auxCode : "");
                    // 部署成功：只保留清理后的新方案，覆盖前的临时备份不再保留；清理失败则保留并如实显示备份路径。
                    if (backupCreated && TryDeleteBackup(outcome.BackupDir)) outcome.BackupDir = "";
                    return outcome;
                }
            }
            catch (Exception ex)
            {
                WanxiangLocalException local = ex as WanxiangLocalException;
                outcome.Error = local != null ? local.Message : WizardProFlow.DescribeFileFailure(ex);
                if (changed && !string.IsNullOrEmpty(target))
                {
                    try
                    {
                        if (backupCreated)
                        {
                            RestoreFromBackup(outcome.BackupDir, target);
                            outcome.Restored = true;
                        }
                        else if (!existing && Directory.Exists(target))
                        {
                            Directory.Delete(target, true);
                            outcome.Restored = true;
                        }
                    }
                    catch (Exception restoreError)
                    {
                        outcome.Error += "\r\n自动恢复也未能完成：" + WizardProFlow.DescribeFileFailure(restoreError) +
                            (backupCreated ? "\r\n原方案备份仍在：" + outcome.BackupDir : "");
                    }
                }
                if (serviceStopped && wasRunning)
                {
                    try { StartServer(); } catch { }
                }
                return outcome;
            }
            finally
            {
                if (stage != null && Directory.Exists(stage))
                {
                    try { Directory.Delete(stage, true); } catch { }
                }
            }
        }

        private static int MergeStage(string stage, string target)
        {
            Directory.CreateDirectory(target);
            int written = 0;
            foreach (string source in Directory.GetFiles(stage, "*", SearchOption.AllDirectories))
            {
                string rel = source.Substring(stage.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string relPosix = rel.Replace('\\', '/');
                string dest = Path.Combine(target, rel);
                if (File.Exists(dest) && WanxiangBaseUpdateFlow.IsUserOwned(relPosix)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                if (File.Exists(dest))
                {
                    FileAttributes attributes = File.GetAttributes(dest);
                    if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(dest, attributes & ~FileAttributes.ReadOnly);
                }
                File.Copy(source, dest, true);
                written++;
            }
            return written;
        }

        private static void RestoreFromBackup(string backup, string target)
        {
            if (string.IsNullOrEmpty(backup) || !Directory.Exists(backup))
                throw new IOException("备份目录不存在，无法恢复。");
            if (Directory.Exists(target)) Directory.Delete(target, true);
            WizardProFlow.CopyTree(backup, target);
            SortedDictionary<string, string> expected = WizardProFlow.Fingerprint(backup);
            SortedDictionary<string, string> actual = WizardProFlow.Fingerprint(target);
            if (!WizardProFlow.SameFingerprint(expected, actual))
                throw new IOException("恢复后的方案目录与备份指纹不一致。");
        }

        /// <summary>删除覆盖前的临时备份目录；成功返回 true。目录不存在也视为已清理。</summary>
        private static bool TryDeleteBackup(string backup)
        {
            try
            {
                if (string.IsNullOrEmpty(backup) || !Directory.Exists(backup)) return true;
                WizardProFlow.ClearDirectoryContents(backup);
                if (Directory.Exists(backup)) Directory.Delete(backup, false);
                return !Directory.Exists(backup);
            }
            catch { return false; }
        }
    }
}
