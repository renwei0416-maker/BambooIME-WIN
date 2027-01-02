using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace BambooIME
{
    /// <summary>
    /// 用户数据目录保留策略：只清理已知命名的备份、日志、方案快照缓存与旧安装包，
    /// 其它文件与目录不处理。方法参数均为目录路径，不读取数据根设置。
    /// 各清理项相互独立，单项失败不影响其它项；全部方法不抛出异常。
    /// </summary>
    public static class DataRetention
    {
        public const string BackupMarkerName = ".bamboo-backup.json";
        public const string BackupKindAuto = "auto";
        public const string BackupKindManual = "manual";
        /// <summary>方案目录内体检修复备份的固定前缀（后接时间戳）。</summary>
        public const string SchemeRepairBackupPrefix = ".backup-检测修复-";
        /// <summary>解压后的万象方案快照固定缓存目录名（位于 .bamboo\staging 下）。</summary>
        public const string SeedCacheName = "wanxiang-seed";
        public const string SeedTempPrefix = "wanxiang-seed-tmp-";
        public const string SeedOldPrefix = "wanxiang-seed-old-";
        /// <summary>日志轮转阈值：单个日志超过该字节数后轮转为 &lt;文件名&gt;.1，只保留一个历史文件。</summary>
        public const long LogMaxBytes = 1024 * 1024;
        public const int StateBackupKeep = 3;
        public const int DictLayerBackupKeep = 2;
        public const int DictImportBackupKeep = 2;
        public const int DictRemoveBackupKeep = 2;
        public const int UserDictBackupKeep = 2;
        public const int SchemeBackupKeep = 1;
        /// <summary>方案目录内体检修复备份（.backup-检测修复-*）保留的份数。</summary>
        public const int SchemeRepairBackupKeep = 2;
        /// <summary>方案目录内 *.custom.yaml.bak-* 补丁备份每个文件保留的份数。</summary>
        public const int CustomPatchBackupKeep = 2;
        public const int ThemeBackupKeep = 1;
        public const int ThemeDeletedKeep = 3;
        public const int InstallerKeep = 2;

        private static readonly TimeSpan SeedTempTimeout = TimeSpan.FromHours(1);

        private static readonly Regex StateBackupFile = new Regex(@"^bamboo-\d{8}-\d{6}-\d{3}\.json$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex DictLayerBackupDir = new Regex(@"^bamboo-\d{8}-\d{6}-\d{3}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex DictImportBackupDir = new Regex(@"^dict-import-\d{8}-\d{6}-\d{3}(?:-\d+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex DictRemoveBackupDir = new Regex(@"^dict-remove-\d{8}-\d{6}-\d{3}(?:-\d+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex UserDictBackupDir = new Regex(@"^userdict-\d{8}-\d{6}-\d{3}(?:-\d+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex SchemeBackupDir = new Regex(@"^(?<prefix>.+)-(?<stamp>\d{8}-\d{6}-\d{3})(?:-(?<seq>\d+))?$", RegexOptions.CultureInvariant);
        private static readonly Regex CustomPatchBackupFile = new Regex(@"^weasel\.custom\.(?<profile>.+)\.\d{8}-\d{6}-\d{3}\.yaml$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex CustomPatchBakFile = new Regex(@"^(?<file>.+\.custom\.yaml)\.bak-(?<stamp>\d{8}-\d{6})(?:-(?<seq>\d+))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ThemeBackupFile = new Regex(@"^\d{8}-\d{6}-\d{3}-(?<rest>.+?)(?:\.\d+)?$", RegexOptions.CultureInvariant);
        private static readonly Regex ThemeSeedMetaBackupFile = new Regex(@"^Bamboo-before-seed-meta-\d{8}-\d{6}-\d{3}\.yaml$", RegexOptions.CultureInvariant);
        private static readonly Regex ThemeLegacyBackupDir = new Regex(@"^legacy-\d{8}-\d{6}-\d{3}$", RegexOptions.CultureInvariant);
        private static readonly Regex ThemeSeedUpdateBackupDir = new Regex(@"^seed-update-\d{8}-\d{6}-\d{3}$", RegexOptions.CultureInvariant);
        private static readonly Regex ThemeDeletedBackupDir = new Regex(@"^deleted-\d{8}-\d{6}-\d{3}(?:-.*)?$", RegexOptions.CultureInvariant);
        private static readonly Regex LegacySeedCacheDir = new Regex(@"^wanxiang-seed-[0-9a-f]{16}$", RegexOptions.CultureInvariant);
        private static readonly Regex InstallerFile = new Regex(@"^BambooIME-.+-setup\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // ============================================================ 备份标记

        /// <summary>在方案目录内的 .backup-* 备份目录写入标记（kind 为 auto 或 manual）。</summary>
        public static bool WriteBackupMarker(string backupDir, string kind, string reason)
        {
            try
            {
                if (string.IsNullOrEmpty(backupDir) || !Directory.Exists(backupDir)) return false;
                string normalized = string.Equals(kind, BackupKindManual, StringComparison.OrdinalIgnoreCase) ? BackupKindManual : BackupKindAuto;
                StringBuilder sb = new StringBuilder();
                sb.Append("{\r\n");
                sb.Append("  \"kind\": ").Append(JsonQuote(normalized)).Append(",\r\n");
                sb.Append("  \"reason\": ").Append(JsonQuote(reason ?? "")).Append(",\r\n");
                sb.Append("  \"time\": ").Append(JsonQuote(DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture))).Append("\r\n");
                sb.Append("}\r\n");
                File.WriteAllText(Path.Combine(backupDir, BackupMarkerName), sb.ToString(), new UTF8Encoding(false));
                return true;
            }
            catch { return false; }
        }

        /// <summary>读取备份目录标记的 kind；没有标记、标记不可读或格式不符时返回 null。</summary>
        public static string ReadBackupKind(string backupDir)
        {
            try
            {
                if (string.IsNullOrEmpty(backupDir)) return null;
                string marker = Path.Combine(backupDir, BackupMarkerName);
                if (!File.Exists(marker)) return null;
                return ReadJsonString(File.ReadAllText(marker, Encoding.UTF8), "kind");
            }
            catch { return null; }
        }

        // ============================================================ 日志与文件小工具

        /// <summary>
        /// 日志超过 maxBytes 时把当前文件改名为 &lt;文件名&gt;.1（覆盖旧的历史文件）。
        /// 调用方在追加之前调用；未超过阈值或轮转失败时保持原文件不变。
        /// </summary>
        public static bool RotateLog(string file, long maxBytes = LogMaxBytes)
        {
            try
            {
                if (string.IsNullOrEmpty(file) || maxBytes <= 0) return false;
                FileInfo info = new FileInfo(file);
                if (!info.Exists || info.Length <= maxBytes) return false;
                string old = file + ".1";
                if (File.Exists(old)) File.Delete(old);
                File.Move(file, old);
                return true;
            }
            catch { return false; }
        }

        public static bool TryDeleteFile(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                File.Delete(path);
                return true;
            }
            catch { return false; }
        }

        private static bool TryDeleteDirectory(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return false;
                DirectoryInfo info = new DirectoryInfo(path);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    Directory.Delete(path, false);
                    return true;
                }
                ClearReadOnly(info);
                Directory.Delete(path, true);
                return true;
            }
            catch { return false; }
        }

        private static void ClearReadOnly(DirectoryInfo dir)
        {
            try
            {
                FileAttributes attributes = dir.Attributes;
                if ((attributes & FileAttributes.ReadOnly) != 0) dir.Attributes = attributes & ~FileAttributes.ReadOnly;
            }
            catch { }
            try
            {
                foreach (FileInfo file in dir.GetFiles())
                {
                    try
                    {
                        FileAttributes attributes = file.Attributes;
                        if ((attributes & FileAttributes.ReadOnly) != 0) file.Attributes = attributes & ~FileAttributes.ReadOnly;
                    }
                    catch { }
                }
                foreach (DirectoryInfo child in dir.GetDirectories())
                {
                    try
                    {
                        if ((child.Attributes & FileAttributes.ReparsePoint) == 0) ClearReadOnly(child);
                    }
                    catch { }
                }
            }
            catch { }
        }

        // ============================================================ 入口

        /// <summary>设置中心启动时调用：清理 .bamboo\backups、各方案 .backup-* 与 *.custom.yaml.bak-*、方案快照缓存与旧安装包。</summary>
        public static int MaintainOnStartup(string root, string installerDir)
        {
            int removed = 0;
            if (string.IsNullOrEmpty(root)) return 0;
            try { removed += PruneBackups(Path.Combine(Path.Combine(root, ".bamboo"), "backups")); } catch { }
            try
            {
                if (Directory.Exists(root))
                {
                    foreach (DirectoryInfo dir in new DirectoryInfo(root).GetDirectories())
                    {
                        try
                        {
                            if (dir.Name.StartsWith(".", StringComparison.Ordinal)) continue;
                            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                            if (Directory.GetFiles(dir.FullName, "*.schema.yaml", SearchOption.TopDirectoryOnly).Length == 0) continue;
                            removed += PruneSchemeBackups(dir.FullName);
                            removed += PruneCustomPatchBackups(dir.FullName);
                        }
                        catch { }
                    }
                }
            }
            catch { }
            try { removed += PruneSeedCache(root); } catch { }
            try { removed += PruneInstallers(installerDir); } catch { }
            try
            {
                // 旧版 VoiceHost 的轮转文件；现行轮转只产生 <文件名>.1。
                string legacyVoiceOld = Path.Combine(Path.Combine(root, ".bamboo"), "logs", "voice.log.old");
                if (File.Exists(legacyVoiceOld) && TryDeleteFile(legacyVoiceOld)) removed++;
            }
            catch { }
            return removed;
        }

        // ============================================================ .bamboo\backups 白名单

        /// <summary>
        /// 按已知命名类别清理 .bamboo\backups：状态快照 3、词库层 2、导入/移除词库备份各 2、
        /// 用户词快照 2、整方案自动备份每方案 1、配色补丁备份每方案 1、主题备份每组 1（deleted 3）。
        /// 未识别的文件与目录保持原样。
        /// </summary>
        public static int PruneBackups(string backupsDir)
        {
            int removed = 0;
            if (string.IsNullOrEmpty(backupsDir) || !Directory.Exists(backupsDir)) return 0;
            FileInfo[] files;
            DirectoryInfo[] dirs;
            try
            {
                DirectoryInfo info = new DirectoryInfo(backupsDir);
                files = info.GetFiles();
                dirs = info.GetDirectories();
            }
            catch { return 0; }

            try
            {
                List<FileInfo> states = new List<FileInfo>();
                foreach (FileInfo f in files)
                    if (StateBackupFile.IsMatch(f.Name)) states.Add(f);
                SortByNameDescending(states, delegate(FileInfo f) { return f.Name; });
                for (int i = StateBackupKeep; i < states.Count; i++)
                    if (TryDeleteFile(states[i].FullName)) removed++;
            }
            catch { }

            try
            {
                List<DirectoryInfo> layers = new List<DirectoryInfo>();
                List<DirectoryInfo> imports = new List<DirectoryInfo>();
                List<DirectoryInfo> removes = new List<DirectoryInfo>();
                List<DirectoryInfo> userdicts = new List<DirectoryInfo>();
                Dictionary<string, List<DirectoryInfo>> schemes = new Dictionary<string, List<DirectoryInfo>>(StringComparer.OrdinalIgnoreCase);
                foreach (DirectoryInfo d in dirs)
                {
                    if (DictLayerBackupDir.IsMatch(d.Name)) { layers.Add(d); continue; }
                    if (DictImportBackupDir.IsMatch(d.Name)) { imports.Add(d); continue; }
                    if (DictRemoveBackupDir.IsMatch(d.Name)) { removes.Add(d); continue; }
                    if (UserDictBackupDir.IsMatch(d.Name)) { userdicts.Add(d); continue; }
                    Match m = SchemeBackupDir.Match(d.Name);
                    if (!m.Success) continue;
                    string prefix = m.Groups["prefix"].Value;
                    if (IsReservedBackupPrefix(prefix)) continue;
                    List<DirectoryInfo> list;
                    if (!schemes.TryGetValue(prefix, out list)) { list = new List<DirectoryInfo>(); schemes[prefix] = list; }
                    list.Add(d);
                }
                removed += PruneDirectoryList(layers, DictLayerBackupKeep);
                removed += PruneDirectoryList(imports, DictImportBackupKeep);
                removed += PruneDirectoryList(removes, DictRemoveBackupKeep);
                removed += PruneDirectoryList(userdicts, UserDictBackupKeep);
                foreach (KeyValuePair<string, List<DirectoryInfo>> pair in schemes)
                    removed += PruneDirectoryList(pair.Value, SchemeBackupKeep);
            }
            catch { }

            try
            {
                Dictionary<string, List<FileInfo>> customs = new Dictionary<string, List<FileInfo>>(StringComparer.OrdinalIgnoreCase);
                foreach (FileInfo f in files)
                {
                    Match m = CustomPatchBackupFile.Match(f.Name);
                    if (!m.Success) continue;
                    string profile = m.Groups["profile"].Value;
                    List<FileInfo> list;
                    if (!customs.TryGetValue(profile, out list)) { list = new List<FileInfo>(); customs[profile] = list; }
                    list.Add(f);
                }
                foreach (KeyValuePair<string, List<FileInfo>> pair in customs)
                {
                    List<FileInfo> list = pair.Value;
                    SortByNameDescending(list, delegate(FileInfo f) { return f.Name; });
                    for (int i = 1; i < list.Count; i++)
                        if (TryDeleteFile(list[i].FullName)) removed++;
                }
            }
            catch { }

            try { removed += PruneThemeBackups(Path.Combine(backupsDir, "themes")); } catch { }
            return removed;
        }

        private static bool IsReservedBackupPrefix(string prefix)
        {
            return string.Equals(prefix, "bamboo", StringComparison.OrdinalIgnoreCase)
                || string.Equals(prefix, "dict-import", StringComparison.OrdinalIgnoreCase)
                || string.Equals(prefix, "dict-remove", StringComparison.OrdinalIgnoreCase)
                || string.Equals(prefix, "userdict", StringComparison.OrdinalIgnoreCase);
        }

        private static int PruneDirectoryList(List<DirectoryInfo> list, int keep)
        {
            int removed = 0;
            SortByNameDescending(list, delegate(DirectoryInfo d) { return d.Name; });
            for (int i = keep; i < list.Count; i++)
                if (TryDeleteDirectory(list[i].FullName)) removed++;
            return removed;
        }

        private static int PruneThemeBackups(string themesDir)
        {
            int removed = 0;
            if (string.IsNullOrEmpty(themesDir) || !Directory.Exists(themesDir)) return 0;
            FileInfo[] files;
            DirectoryInfo[] dirs;
            try
            {
                DirectoryInfo info = new DirectoryInfo(themesDir);
                files = info.GetFiles();
                dirs = info.GetDirectories();
            }
            catch { return 0; }

            try
            {
                Dictionary<string, List<FileInfo>> groups = new Dictionary<string, List<FileInfo>>(StringComparer.OrdinalIgnoreCase);
                List<FileInfo> seedMeta = new List<FileInfo>();
                foreach (FileInfo f in files)
                {
                    if (ThemeSeedMetaBackupFile.IsMatch(f.Name)) { seedMeta.Add(f); continue; }
                    Match m = ThemeBackupFile.Match(f.Name);
                    if (!m.Success) continue;
                    string key = m.Groups["rest"].Value;
                    List<FileInfo> list;
                    if (!groups.TryGetValue(key, out list)) { list = new List<FileInfo>(); groups[key] = list; }
                    list.Add(f);
                }
                foreach (KeyValuePair<string, List<FileInfo>> pair in groups)
                {
                    List<FileInfo> list = pair.Value;
                    SortByNameDescending(list, delegate(FileInfo f) { return f.Name; });
                    for (int i = ThemeBackupKeep; i < list.Count; i++)
                        if (TryDeleteFile(list[i].FullName)) removed++;
                }
                SortByNameDescending(seedMeta, delegate(FileInfo f) { return f.Name; });
                for (int i = ThemeBackupKeep; i < seedMeta.Count; i++)
                    if (TryDeleteFile(seedMeta[i].FullName)) removed++;
            }
            catch { }

            try
            {
                List<DirectoryInfo> legacy = new List<DirectoryInfo>();
                List<DirectoryInfo> seedUpdates = new List<DirectoryInfo>();
                List<DirectoryInfo> deleted = new List<DirectoryInfo>();
                foreach (DirectoryInfo d in dirs)
                {
                    if (ThemeLegacyBackupDir.IsMatch(d.Name)) legacy.Add(d);
                    else if (ThemeSeedUpdateBackupDir.IsMatch(d.Name)) seedUpdates.Add(d);
                    else if (ThemeDeletedBackupDir.IsMatch(d.Name)) deleted.Add(d);
                }
                removed += PruneDirectoryList(legacy, ThemeBackupKeep);
                removed += PruneDirectoryList(seedUpdates, ThemeBackupKeep);
                removed += PruneDirectoryList(deleted, ThemeDeletedKeep);
            }
            catch { }
            return removed;
        }

        // ============================================================ 方案目录内 .backup-*

        /// <summary>
        /// 方案目录内的 .backup-*：体检修复备份（.backup-检测修复-*）保留最近 2 份，其余（自动、手动、无标记或标记不可读）合计保留最近 1 份。
        /// 名称按时间戳编码，按名称降序即从新到旧。
        /// </summary>
        public static int PruneSchemeBackups(string profileDir)
        {
            int removed = 0;
            try
            {
                if (string.IsNullOrEmpty(profileDir) || !Directory.Exists(profileDir)) return 0;
                List<DirectoryInfo> regular = new List<DirectoryInfo>();
                List<DirectoryInfo> repairs = new List<DirectoryInfo>();
                foreach (DirectoryInfo dir in new DirectoryInfo(profileDir).GetDirectories())
                {
                    try
                    {
                        if (!dir.Name.StartsWith(".backup-", StringComparison.Ordinal)) continue;
                        if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (dir.Name.StartsWith(SchemeRepairBackupPrefix, StringComparison.Ordinal)) repairs.Add(dir);
                        else regular.Add(dir);
                    }
                    catch { }
                }
                removed += PruneDirectoryList(regular, SchemeBackupKeep);
                removed += PruneDirectoryList(repairs, SchemeRepairBackupKeep);
            }
            catch { }
            return removed;
        }

        /// <summary>
        /// 方案目录内的补丁备份 &lt;方案&gt;.custom.yaml.bak-时间戳[-序号]：同一个 .custom.yaml 只保留最近 2 份，
        /// 其余按名称降序删除。设置中心其它位置（.bamboo\backups）的配色补丁备份不在此列。
        /// </summary>
        public static int PruneCustomPatchBackups(string profileDir)
        {
            int removed = 0;
            try
            {
                if (string.IsNullOrEmpty(profileDir) || !Directory.Exists(profileDir)) return 0;
                Dictionary<string, List<FileInfo>> groups = new Dictionary<string, List<FileInfo>>(StringComparer.OrdinalIgnoreCase);
                foreach (FileInfo f in new DirectoryInfo(profileDir).GetFiles())
                {
                    Match m = CustomPatchBakFile.Match(f.Name);
                    if (!m.Success) continue;
                    string key = m.Groups["file"].Value;
                    List<FileInfo> list;
                    if (!groups.TryGetValue(key, out list)) { list = new List<FileInfo>(); groups[key] = list; }
                    list.Add(f);
                }
                foreach (KeyValuePair<string, List<FileInfo>> pair in groups)
                {
                    List<FileInfo> list = pair.Value;
                    SortByNameDescending(list, delegate(FileInfo f) { return f.Name; });
                    for (int i = CustomPatchBackupKeep; i < list.Count; i++)
                        if (TryDeleteFile(list[i].FullName)) removed++;
                }
            }
            catch { }
            return removed;
        }

        // ============================================================ .bamboo\staging 快照缓存

        /// <summary>
        /// 清理快照缓存：固定目录 wanxiang-seed 保留；旧版带哈希的 wanxiang-seed-&lt;16位哈希&gt; 目录删除；
        /// 超过 1 小时的解压临时目录（wanxiang-seed-tmp-*、wanxiang-seed-old-*）删除；旧 .bamboo\seed-released 标记删除。
        /// </summary>
        public static int PruneSeedCache(string root)
        {
            int removed = 0;
            try
            {
                if (string.IsNullOrEmpty(root)) return 0;
                string internalDir = Path.Combine(root, ".bamboo");
                string staging = Path.Combine(internalDir, "staging");
                if (Directory.Exists(staging))
                {
                    foreach (DirectoryInfo dir in new DirectoryInfo(staging).GetDirectories())
                    {
                        try
                        {
                            string name = dir.Name;
                            if (name == SeedCacheName) continue;
                            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                            if (LegacySeedCacheDir.IsMatch(name))
                            {
                                if (TryDeleteDirectory(dir.FullName)) removed++;
                                continue;
                            }
                            bool temp = name.StartsWith(SeedTempPrefix, StringComparison.Ordinal) || name.StartsWith(SeedOldPrefix, StringComparison.Ordinal);
                            if (!temp) continue;
                            if ((DateTime.UtcNow - dir.LastWriteTimeUtc) < SeedTempTimeout) continue;
                            if (TryDeleteDirectory(dir.FullName)) removed++;
                        }
                        catch { }
                    }
                }
                string legacyMarker = Path.Combine(internalDir, "seed-released");
                if (File.Exists(legacyMarker) && TryDeleteFile(legacyMarker)) removed++;
            }
            catch { }
            return removed;
        }

        // ============================================================ 旧安装包

        /// <summary>更新下载目录内形如 BambooIME-*-setup.exe 的安装包只保留最新 2 个（按最后写入时间）。</summary>
        public static int PruneInstallers(string downloadsDir)
        {
            int removed = 0;
            try
            {
                if (string.IsNullOrEmpty(downloadsDir) || !Directory.Exists(downloadsDir)) return 0;
                List<FileInfo> list = new List<FileInfo>();
                foreach (FileInfo f in new DirectoryInfo(downloadsDir).GetFiles())
                    if (InstallerFile.IsMatch(f.Name)) list.Add(f);
                list.Sort(delegate(FileInfo a, FileInfo b)
                {
                    int order = b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc);
                    return order != 0 ? order : string.CompareOrdinal(b.Name, a.Name);
                });
                for (int i = InstallerKeep; i < list.Count; i++)
                    if (TryDeleteFile(list[i].FullName)) removed++;
            }
            catch { }
            return removed;
        }

        // ============================================================ 内部工具

        private static void SortByNameDescending<T>(List<T> items, Converter<T, string> name)
        {
            items.Sort(delegate(T a, T b) { return string.CompareOrdinal(name(b), name(a)); });
        }

        private static string JsonQuote(string value)
        {
            StringBuilder sb = new StringBuilder("\"");
            string text = value ?? "";
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\\') sb.Append("\\\\");
                else if (c == '"') sb.Append("\\\"");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\t') sb.Append("\\t");
                else if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else sb.Append(c);
            }
            sb.Append("\"");
            return sb.ToString();
        }

        private static string ReadJsonString(string text, string key)
        {
            if (string.IsNullOrEmpty(text)) return null;
            string token = "\"" + key + "\"";
            int at = text.IndexOf(token, StringComparison.Ordinal);
            if (at < 0) return null;
            int colon = text.IndexOf(':', at + token.Length);
            if (colon < 0) return null;
            int i = colon + 1;
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length || text[i] != '"') return null;
            i++;
            StringBuilder sb = new StringBuilder();
            while (i < text.Length)
            {
                char c = text[i];
                if (c == '\\' && i + 1 < text.Length)
                {
                    char next = text[i + 1];
                    if (next == 'n') sb.Append('\n');
                    else if (next == 'r') sb.Append('\r');
                    else if (next == 't') sb.Append('\t');
                    else if (next == 'u' && i + 5 < text.Length)
                    {
                        int code;
                        if (int.TryParse(text.Substring(i + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code)) sb.Append((char)code);
                        i += 4;
                    }
                    else sb.Append(next);
                    i += 2;
                    continue;
                }
                if (c == '"') break;
                sb.Append(c);
                i++;
            }
            return sb.ToString();
        }
    }
}
