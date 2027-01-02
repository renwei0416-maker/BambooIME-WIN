using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace BambooIME
{
    public enum Disposition { Backup, Direct, Clear }

    public sealed class SchemeFailure
    {
        public string Path;
        public string Message;
        public SchemeFailure(string path, string message) { Path = path; Message = message; }
    }

    public sealed class SchemeTransfer
    {
        public SchemeEntry Entry;
        public string SourcePath;
        public string DestPath;
    }

    public sealed class SchemeApplyResult
    {
        public List<string> Written = new List<string>();
        public int Kept;
        public List<SchemeFailure> Failures = new List<SchemeFailure>();
        public string BackupDir;
        public List<string> Deleted = new List<string>();
    }

    /// <summary>把远端文件落到方案包目录：.staging 暂存 → 校验 → 移动到目标；覆盖前可整目录备份。</summary>
    public sealed class SchemeApplier
    {
        public const string StagingDirName = ".staging";
        private readonly string packageDir;
        private string stagingDir;
        private string backupDir;

        public SchemeApplier(string packageDir) { this.packageDir = packageDir; }

        public string BackupDir { get { return backupDir; } }

        public static string SafeRelative(string relative)
        {
            string raw = (relative ?? "").Trim().Replace('\\', '/');
            if (raw.Length == 0 || raw.StartsWith("/") || raw.Contains(":")) throw new IOException("非法的相对路径：" + relative);
            string[] parts = raw.Split('/');
            foreach (string part in parts) if (part.Length == 0 || part == ".." || part == ".") throw new IOException("非法的相对路径：" + relative);
            return raw;
        }

        public static string SafeCombine(string root, string relative)
        {
            string normalized = SafeRelative(relative);
            string fullRoot = Path.GetFullPath(root).TrimEnd('\\') + "\\";
            string target = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', '\\')));
            if (!target.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)) throw new IOException("路径越界：" + relative);
            return target;
        }

        public static void CopyTree(string source, string dest, Action<int, int> progress)
        {
            CopyTree(source, dest, progress, false);
        }

        /// <summary>复制方案目录树。skipTopBuild 为 true 时忽略顶层 build 目录（自动备份不包含编译产物）。</summary>
        public static void CopyTree(string source, string dest, Action<int, int> progress, bool skipTopBuild)
        {
            List<string> files = new List<string>();
            CollectFiles(source, files, true, skipTopBuild);
            Directory.CreateDirectory(dest);
            for (int i = 0; i < files.Count; i++)
            {
                string relative = files[i].Substring(source.Length).TrimStart('\\', '/');
                string target = Path.Combine(dest, relative);
                string parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                File.Copy(files[i], target, true);
                if (progress != null) progress(i + 1, files.Count);
            }
        }

        private static void CollectFiles(string dir, List<string> files, bool skipBackupsAndStaging, bool skipTopBuild = false, bool top = true)
        {
            if (!Directory.Exists(dir)) return;
            foreach (string sub in Directory.GetDirectories(dir))
            {
                string name = Path.GetFileName(sub);
                if (skipBackupsAndStaging && (name.StartsWith(".backup-") || name == StagingDirName)) continue;
                if (top && skipTopBuild && string.Equals(name, "build", StringComparison.OrdinalIgnoreCase)) continue;
                CollectFiles(sub, files, skipBackupsAndStaging, skipTopBuild, false);
            }
            foreach (string file in Directory.GetFiles(dir))
            {
                // 备份标记只描述备份目录本身，不是方案内容；复制与恢复方案时都不带走。
                if (string.Equals(Path.GetFileName(file), DataRetention.BackupMarkerName, StringComparison.OrdinalIgnoreCase)) continue;
                files.Add(file);
            }
        }

        public string Backup()
        {
            return Backup(null, false);
        }

        /// <summary>
        /// 备份当前方案。reason 写入备份目录 .bamboo-backup.json 的 reason 字段；
        /// manual 为 true 表示用户手动“立即备份”：包含 build 目录；自动备份排除顶层 build 目录。
        /// 两类备份都受保留策略约束（方案目录内合计只保留最新 1 份），manual 仅写入标记备查。
        /// </summary>
        public string Backup(string reason, bool manual = false)
        {
            return Backup(reason, manual, true);
        }

        /// <summary>prune 为 false 时不清理旧备份：恢复流程要先备份当前状态，再读取作为恢复来源的备份目录，
        /// 等恢复完成后再统一清理。</summary>
        public string Backup(string reason, bool manual, bool prune)
        {
            if (!Directory.Exists(packageDir)) return null;
            List<string> files = new List<string>();
            CollectFiles(packageDir, files, true, !manual);
            if (files.Count == 0) return null;
            string baseName = ".backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            // 同一秒内的备份按后缀递增命名；旧后缀目录仍存在时不复用无后缀名字，
            // 保证按名称降序排列就是创建顺序（自动清理按名称保留最新一份）。
            int maxSuffix = -1;
            try
            {
                foreach (string existing in Directory.GetDirectories(packageDir, baseName + "*"))
                {
                    string name = Path.GetFileName(existing);
                    if (name == baseName) { if (maxSuffix < 0) maxSuffix = 0; continue; }
                    if (!name.StartsWith(baseName + "-", StringComparison.Ordinal)) continue;
                    int n;
                    if (int.TryParse(name.Substring(baseName.Length + 1), NumberStyles.None, CultureInfo.InvariantCulture, out n) && n > maxSuffix) maxSuffix = n;
                }
            }
            catch { }
            string dir = maxSuffix < 0
                ? Path.Combine(packageDir, baseName)
                : Path.Combine(packageDir, baseName + "-" + (maxSuffix + 1).ToString(CultureInfo.InvariantCulture));
            CopyTree(packageDir, dir, null, !manual);
            backupDir = dir;
            DataRetention.WriteBackupMarker(dir, manual ? DataRetention.BackupKindManual : DataRetention.BackupKindAuto,
                string.IsNullOrEmpty(reason) ? (manual ? "manual" : "auto") : reason);
            if (prune)
            {
                try { DataRetention.PruneSchemeBackups(packageDir); } catch { }
                try { DataRetention.PruneBackups(DataStore.BackupsDir); } catch { }
            }
            return dir;
        }

        public int ClearKeepingBackups()
        {
            int removed = 0;
            if (!Directory.Exists(packageDir)) return 0;
            foreach (string child in Directory.GetFileSystemEntries(packageDir))
            {
                string name = Path.GetFileName(child);
                if (name.StartsWith(".backup-") || name == StagingDirName) continue;
                try
                {
                    if (Directory.Exists(child)) Directory.Delete(child, true); else File.Delete(child);
                    removed++;
                }
                catch { }
            }
            return removed;
        }

        public void Prepare(SyncMode mode, Disposition disposition)
        {
            if (!Directory.Exists(packageDir)) Directory.CreateDirectory(packageDir);
            if (mode == SyncMode.Overwrite)
            {
                if (disposition == Disposition.Backup) Backup();
                else if (disposition == Disposition.Clear) ClearKeepingBackups();
            }
            stagingDir = Path.Combine(packageDir, StagingDirName);
            if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, true);
            Directory.CreateDirectory(stagingDir);
        }

        /// <summary>按转移清单写入。materialize(transfer, stagedFullPath) 负责生成暂存文件（下载或复制）。</summary>
        public SchemeApplyResult Apply(List<SchemeTransfer> transfers, int kept, ShaKind kind, SyncMode mode, Disposition disposition,
            Action<SchemeTransfer, string> materialize, Action<int, int, string> progress, List<string> deleted)
        {
            if (stagingDir == null) Prepare(mode, disposition);
            SchemeApplyResult result = new SchemeApplyResult();
            result.BackupDir = backupDir;
            result.Kept = kept;
            List<SchemeTransfer> list = new List<SchemeTransfer>(transfers);
            for (int i = 0; i < list.Count; i++)
            {
                SchemeTransfer t = list[i];
                try
                {
                    string staged = SafeCombine(stagingDir, t.DestPath);
                    string parent = Path.GetDirectoryName(staged);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    materialize(t, staged);
                    CheckFile(staged, t.Entry, kind);
                    string target = SafeCombine(packageDir, t.DestPath);
                    Commit(staged, target);
                    result.Written.Add(t.DestPath);
                }
                catch (Exception ex)
                {
                    result.Failures.Add(new SchemeFailure(t.DestPath, ex.Message));
                }
                if (progress != null) progress(i + 1, list.Count, t.DestPath);
            }
            if (deleted != null)
            {
                foreach (string path in deleted)
                {
                    try { if (DeleteRelative(path)) result.Deleted.Add(path); }
                    catch (Exception ex) { result.Failures.Add(new SchemeFailure(path, ex.Message)); }
                }
            }
            Finish();
            return result;
        }

        public bool DeleteRelative(string relativePath)
        {
            string raw = (relativePath ?? "").Trim();
            if (raw.Length == 0 || raw.StartsWith("/") || raw.StartsWith("\\") || raw.Contains(":")) throw new IOException("非法的相对路径：" + relativePath);
            string normalized = raw.Replace('\\', '/');
            string[] parts = normalized.Split('/');
            foreach (string part in parts) if (part.Length == 0 || part == ".." || part == ".") throw new IOException("非法的相对路径：" + relativePath);
            if (parts[0].StartsWith(".backup-") || parts[0] == StagingDirName) throw new IOException("拒绝删除备份或临时目录：" + relativePath);
            string target = SafeCombine(packageDir, normalized);
            if (!File.Exists(target)) return false;
            File.Delete(target);
            return true;
        }

        private static void CheckFile(string file, SchemeEntry entry, ShaKind kind)
        {
            if (!File.Exists(file)) throw new IOException("文件未生成");
            long length = new FileInfo(file).Length;
            if (entry.Size >= 0 && length != entry.Size) throw new IOException("大小不符（期望 " + entry.Size + "，实际 " + length + "）");
            string actual = SchemeDigest.Of(file, kind);
            if (!string.Equals(actual, entry.Sha, StringComparison.OrdinalIgnoreCase)) throw new IOException("校验失败（sha 不一致）");
        }

        private static void Commit(string staged, string target)
        {
            string parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            if (File.Exists(target)) File.Delete(target);
            try { File.Move(staged, target); }
            catch (IOException)
            {
                File.Copy(staged, target, true);
                try { File.Delete(staged); } catch { }
            }
        }

        public void Finish()
        {
            if (stagingDir != null)
            {
                try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, true); } catch { }
                stagingDir = null;
            }
        }
    }

    public static class SchemeZip
    {
        public sealed class ZipEntryInfo
        {
            public string Path;
            public long Size;
            public string Sha;
        }

        private static string NormalizeName(string name) { return (name ?? "").Replace('\\', '/'); }

        private static List<ZipArchiveEntry> CollectFileEntries(ZipArchive archive)
        {
            List<ZipArchiveEntry> list = new List<ZipArchiveEntry>();
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string name = NormalizeName(entry.FullName);
                if (name.Length == 0 || name.EndsWith("/")) continue;
                list.Add(entry);
            }
            return list;
        }

        private static string DetectPrefix(List<ZipArchiveEntry> entries)
        {
            if (entries.Count == 0) return "";
            HashSet<string> first = new HashSet<string>(StringComparer.Ordinal);
            bool allHaveSlash = true;
            foreach (ZipArchiveEntry e in entries)
            {
                string name = NormalizeName(e.FullName);
                int slash = name.IndexOf('/');
                if (slash <= 0) { allHaveSlash = false; first.Add(name); }
                else first.Add(name.Substring(0, slash));
            }
            if (!allHaveSlash || first.Count != 1) return "";
            foreach (string s in first) return s;
            return "";
        }

        public static string StripPrefix(string name, string prefix)
        {
            name = NormalizeName(name);
            if (prefix.Length == 0) return name;
            return name.StartsWith(prefix + "/", StringComparison.Ordinal) ? name.Substring(prefix.Length + 1) : name;
        }

        public static List<ZipEntryInfo> ListEntries(string zipPath, SchemeFilter filter, Action<long, long> progress)
        {
            List<ZipEntryInfo> result = new List<ZipEntryInfo>();
            long done = 0;
            using (FileStream fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (ZipArchive archive = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                List<ZipArchiveEntry> entries = CollectFileEntries(archive);
                string prefix = DetectPrefix(entries);
                foreach (ZipArchiveEntry entry in entries)
                {
                    string relative = StripPrefix(entry.FullName, prefix);
                    if (relative.Length == 0 || !filter.Keep(relative)) continue;
                    if (relative.StartsWith("/") || relative.Contains("..") || relative.Contains(":")) continue;
                    ZipEntryInfo info = new ZipEntryInfo();
                    info.Path = relative;
                    info.Size = entry.Length;
                    using (Stream stream = entry.Open()) info.Sha = SchemeDigest.Sha256(stream);
                    result.Add(info);
                    done += entry.Length;
                    if (progress != null) progress(done, done);
                }
            }
            result.Sort(delegate(ZipEntryInfo a, ZipEntryInfo b) { return string.CompareOrdinal(a.Path, b.Path); });
            return result;
        }

        private static string SafeTarget(string destCanonical, string relative, string rawName)
        {
            string normalized = NormalizeName(relative);
            if (normalized.StartsWith("/") || normalized.Contains(":")) throw new IOException("压缩包包含不安全的条目：" + rawName);
            foreach (string part in normalized.Split('/')) if (part.Length == 0 || part == ".." || part == ".") throw new IOException("压缩包包含不安全的条目：" + rawName);
            string fullRoot = Path.GetFullPath(destCanonical).TrimEnd('\\') + "\\";
            string target = Path.GetFullPath(Path.Combine(destCanonical, normalized.Replace('/', '\\')));
            if (!target.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)) throw new IOException("压缩包包含不安全的条目：" + rawName);
            return target;
        }

        /// <summary>只解压勾选的文件（相对内容根的路径），destOf 把相对路径映射到落盘相对路径。</summary>
        public static int ExtractSelected(string zipPath, string destDir, HashSet<string> selected, Func<string, string> destOf, Action<long, long> progress)
        {
            if (Directory.Exists(destDir)) Directory.Delete(destDir, true);
            Directory.CreateDirectory(destDir);
            int count = 0;
            long done = 0;
            using (FileStream fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (ZipArchive archive = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                List<ZipArchiveEntry> entries = CollectFileEntries(archive);
                string prefix = DetectPrefix(entries);
                foreach (ZipArchiveEntry entry in entries)
                {
                    string relative = StripPrefix(entry.FullName, prefix);
                    if (relative.Length == 0 || selected == null || !selected.Contains(relative)) continue;
                    string destPath = (destOf != null ? destOf(relative) : relative) ?? "";
                    destPath = destPath.Trim('/');
                    if (destPath.Length == 0) continue;
                    string target = SafeTarget(destDir, destPath, entry.FullName);
                    string parent = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    using (Stream input = entry.Open())
                    using (FileStream output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        byte[] buffer = new byte[65536];
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            output.Write(buffer, 0, read);
                            done += read;
                            if (progress != null) progress(done, done);
                        }
                    }
                    count++;
                }
            }
            return count;
        }
    }

    public sealed class SchemeBackup
    {
        public string Dir;
        public string Name;
        public DateTime Time;
        public int FileCount;
        public long Bytes;
    }

    public static class SchemeBackups
    {
        public const string Prefix = ".backup-";

        public static List<SchemeBackup> List(string packageDir)
        {
            List<SchemeBackup> result = new List<SchemeBackup>();
            if (!Directory.Exists(packageDir)) return result;
            foreach (string dir in Directory.GetDirectories(packageDir))
            {
                string name = Path.GetFileName(dir);
                if (!name.StartsWith(Prefix)) continue;
                SchemeBackup b = new SchemeBackup();
                b.Dir = dir; b.Name = name; b.Time = Directory.GetLastWriteTime(dir);
                try
                {
                    foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                    {
                        if (string.Equals(Path.GetFileName(file), DataRetention.BackupMarkerName, StringComparison.OrdinalIgnoreCase)) continue;
                        b.FileCount++;
                        b.Bytes += new FileInfo(file).Length;
                    }
                }
                catch { }
                result.Add(b);
            }
            result.Sort(delegate(SchemeBackup a, SchemeBackup b) { return b.Time.CompareTo(a.Time); });
            return result;
        }

        private static void Validate(string packageDir, string backupDir)
        {
            if (!Directory.Exists(packageDir)) throw new IOException("方案目录不存在：" + packageDir);
            if (!Directory.Exists(backupDir) || !Path.GetFileName(backupDir).StartsWith(Prefix)) throw new IOException("不是合法的备份目录：" + Path.GetFileName(backupDir));
            string parent = Path.GetFullPath(Path.GetDirectoryName(backupDir)).TrimEnd('\\');
            string expected = Path.GetFullPath(packageDir).TrimEnd('\\');
            if (!string.Equals(parent, expected, StringComparison.OrdinalIgnoreCase)) throw new IOException("备份目录不在方案目录内：" + backupDir);
        }

        /// <summary>恢复：先备份当前状态，再把备份内容覆盖回包目录；返回恢复前自动生成的备份目录（可能为空）。</summary>
        public static string Restore(string packageDir, string backupDir)
        {
            Validate(packageDir, backupDir);
            SchemeApplier applier = new SchemeApplier(packageDir);
            // 先备份当前状态但不清理旧备份：来源备份正在被读取，不能在复制完成前删掉。
            string before = applier.Backup("restore-before", false, false);
            SchemeApplier.CopyTree(backupDir, packageDir, null);
            // 备份内容不含 build 时，恢复后删除当前 build，避免残留与新内容不匹配的编译产物。
            try
            {
                if (!Directory.Exists(Path.Combine(backupDir, "build")))
                {
                    string build = Path.Combine(packageDir, "build");
                    if (Directory.Exists(build)) Directory.Delete(build, true);
                }
            }
            catch { }
            // 恢复完成后再按保留策略清理：regular 备份合计只保留最新 1 份，即刚生成的 restore-before；
            // 更早的备份（含刚被恢复的来源备份）随之删除；体检修复备份按自身规则保留 2 份。
            try { DataRetention.PruneSchemeBackups(packageDir); } catch { }
            return before;
        }

        /// <summary>删除方案目录内全部 .backup-* 备份（含体检修复备份），返回删除的数量；无法删除的目录保留。</summary>
        public static int CleanupAll(string packageDir)
        {
            int removed = 0;
            if (string.IsNullOrEmpty(packageDir) || !Directory.Exists(packageDir)) return 0;
            foreach (string dir in Directory.GetDirectories(packageDir))
            {
                try
                {
                    string name = Path.GetFileName(dir);
                    if (!name.StartsWith(Prefix, StringComparison.Ordinal)) continue;
                    if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
                    Directory.Delete(dir, true);
                    removed++;
                }
                catch { }
            }
            return removed;
        }

        public static void Delete(string packageDir, string backupDir)
        {
            Validate(packageDir, backupDir);
            Directory.Delete(backupDir, true);
        }
    }

    public enum HealthSeverity { Fatal, Error, Warning, Info }

    public enum FixKind { CreateDefault, AppendToList, RemoveFromList, RemoveBom }

    public sealed class HealthSchema
    {
        public string Id;
        public string File;
        public HealthSchema(string id, string file) { Id = id; File = file; }
        public string FileName { get { return Path.GetFileName(File); } }
    }

    public sealed class HealthFix
    {
        public FixKind Kind;
        public string Target;
        public List<HealthSchema> Schemas = new List<HealthSchema>();
    }

    public sealed class HealthItem
    {
        public HealthSeverity Severity;
        public string Message;
        public string File;
        public HealthFix Fix;
    }

    public enum HealthStatus { Healthy, Repairable, Broken }

    public sealed class HealthReport
    {
        public string RequestedDir;
        public string Root;
        public List<HealthSchema> Schemas = new List<HealthSchema>();
        public List<HealthItem> Items = new List<HealthItem>();

        public List<HealthFix> Fixes
        {
            get
            {
                List<HealthFix> list = new List<HealthFix>();
                foreach (HealthItem item in Items) if (item.Fix != null) list.Add(item.Fix);
                return list;
            }
        }

        public HealthStatus Status
        {
            get
            {
                if (Root == null) return HealthStatus.Broken;
                bool anyFatal = false, anyError = false;
                foreach (HealthItem item in Items)
                {
                    if (item.Severity == HealthSeverity.Fatal) anyFatal = true;
                    if (item.Severity == HealthSeverity.Error) anyError = true;
                }
                if (anyFatal || anyError) return Fixes.Count > 0 ? HealthStatus.Repairable : HealthStatus.Broken;
                return Fixes.Count > 0 ? HealthStatus.Repairable : HealthStatus.Healthy;
            }
        }

        public int Count(HealthSeverity severity)
        {
            int n = 0;
            foreach (HealthItem item in Items) if (item.Severity == severity) n++;
            return n;
        }

        public string StatusLabel
        {
            get { return Status == HealthStatus.Healthy ? "可用" : (Status == HealthStatus.Repairable ? "可修复" : "不可用"); }
        }
    }

    /// <summary>方案体检：schema_id、default.yaml / schema_list、嵌套文件、缺失词库、UTF-8 BOM 等。</summary>
    public static class SchemeChecker
    {
        private const string DefaultFile = "default.yaml";
        private const string CustomFile = "default.custom.yaml";
        private const string SchemaSuffix = ".schema.yaml";
        private const int MaxScanDepth = 3;
        private static readonly HashSet<string> SkipDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".github", "build", "sync", "docs", "others", "recipes", "test", "tests"
        };

        private static bool HasSchemaFile(string dir)
        {
            if (!Directory.Exists(dir)) return false;
            foreach (string file in Directory.GetFiles(dir)) if (file.EndsWith(SchemaSuffix, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool Scannable(string dir)
        {
            string name = Path.GetFileName(dir);
            return !name.StartsWith(".") && !SkipDirs.Contains(name);
        }

        public static string LocateRoot(string dir)
        {
            if (!Directory.Exists(dir)) return null;
            if (HasSchemaFile(dir)) return dir;
            Queue<KeyValuePair<string, int>> queue = new Queue<KeyValuePair<string, int>>();
            List<string> children = new List<string>(Directory.GetDirectories(dir));
            children.Sort(StringComparer.Ordinal);
            foreach (string child in children) if (Scannable(child)) queue.Enqueue(new KeyValuePair<string, int>(child, 1));
            while (queue.Count > 0)
            {
                KeyValuePair<string, int> pair = queue.Dequeue();
                if (HasSchemaFile(pair.Key)) return pair.Key;
                if (pair.Value < MaxScanDepth)
                {
                    List<string> subs = new List<string>(Directory.GetDirectories(pair.Key));
                    subs.Sort(StringComparer.Ordinal);
                    foreach (string sub in subs) if (Scannable(sub)) queue.Enqueue(new KeyValuePair<string, int>(sub, pair.Value + 1));
                }
            }
            return null;
        }

        public static List<string> FindNestedSchemaFiles(string root)
        {
            List<string> found = new List<string>();
            List<string> first = new List<string>(Directory.GetDirectories(root));
            first.Sort(StringComparer.Ordinal);
            foreach (string dir in first) if (Scannable(dir)) WalkNested(dir, 1, found);
            found.Sort(StringComparer.Ordinal);
            return found;
        }

        private static void WalkNested(string dir, int depth, List<string> found)
        {
            if (depth > MaxScanDepth) return;
            foreach (string file in Directory.GetFiles(dir)) if (file.EndsWith(SchemaSuffix, StringComparison.OrdinalIgnoreCase)) found.Add(file);
            foreach (string sub in Directory.GetDirectories(dir)) if (Scannable(sub)) WalkNested(sub, depth + 1, found);
        }

        public static bool HasUtf8Bom(string file)
        {
            try
            {
                using (FileStream input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    byte[] head = new byte[3];
                    int read = input.Read(head, 0, 3);
                    return read == 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF;
                }
            }
            catch { return false; }
        }

        private static YamlNode ParseFile(string file)
        {
            try { return YamlLite.Parse(File.ReadAllText(file, Encoding.UTF8)); }
            catch { return null; }
        }

        private static string ReadSchemaId(string file, YamlNode root)
        {
            if (root == null) return null;
            YamlNode sec = root.Get("schema");
            YamlNode id = sec != null ? sec.Get("schema_id") : null;
            if (id == null) id = root.Get("schema_id");
            return id != null ? id.ScalarValue : null;
        }

        private static List<string> ReadSchemaList(YamlNode node)
        {
            List<string> list = new List<string>();
            if (node == null) return list;
            return YamlLite.ListStrings(node);
        }

        private static void SortItems(List<HealthItem> items)
        {
            items.Sort(delegate(HealthItem a, HealthItem b)
            {
                int c = ((int)a.Severity).CompareTo((int)b.Severity);
                return c != 0 ? c : string.CompareOrdinal(a.Message, b.Message);
            });
        }

        public static HealthReport Check(string dir)
        {
            HealthReport report = new HealthReport();
            report.RequestedDir = dir;
            if (!Directory.Exists(dir))
            {
                report.Items.Add(new HealthItem { Severity = HealthSeverity.Fatal, Message = "目录不存在：" + dir });
                return report;
            }
            string root = LocateRoot(dir);
            report.Root = root;
            if (root == null)
            {
                report.Items.Add(new HealthItem { Severity = HealthSeverity.Fatal, Message = "没有找到方案文件（*.schema.yaml），这不是一个方案目录" });
                return report;
            }
            if (!string.Equals(root, dir, StringComparison.OrdinalIgnoreCase))
                report.Items.Add(new HealthItem { Severity = HealthSeverity.Info, Message = "检测目录下没有方案文件，已自动定位到子目录 " + Path.GetFileName(root) + "/" });

            List<string> schemaFiles = new List<string>(Directory.GetFiles(root, "*" + SchemaSuffix));
            schemaFiles.Sort(StringComparer.Ordinal);
            if (schemaFiles.Count == 0)
            {
                report.Items.Add(new HealthItem { Severity = HealthSeverity.Fatal, Message = "方案根目录里没有 *.schema.yaml", File = root });
                SortItems(report.Items);
                return report;
            }

            string defaultFile = Path.Combine(root, DefaultFile);
            string customFile = Path.Combine(root, CustomFile);

            bool customExists = File.Exists(customFile);
            YamlNode customRoot = customExists ? ParseFile(customFile) : null;
            YamlNode patchNode = customRoot != null ? customRoot.Get("patch") : null;
            List<string> patchIds = null;
            if (patchNode != null)
            {
                YamlNode sl = patchNode.Get("schema_list");
                if (sl != null) patchIds = ReadSchemaList(sl);
            }
            bool defaultExists = File.Exists(defaultFile);
            List<string> baseIds = new List<string>();
            if (defaultExists)
            {
                YamlNode defRoot = ParseFile(defaultFile);
                if (defRoot != null) baseIds = ReadSchemaList(defRoot.Get("schema_list"));
            }
            List<string> effectiveIds = patchIds ?? baseIds;
            bool fromPatch = patchIds != null;

            report.Schemas = new List<HealthSchema>();
            foreach (string file in schemaFiles)
            {
                string fileName = Path.GetFileName(file);
                fileName = fileName.Substring(0, fileName.Length - SchemaSuffix.Length);
                YamlNode schemaRoot = ParseFile(file);
                string declared = ReadSchemaId(file, schemaRoot);
                if (declared == null)
                {
                    if (effectiveIds.Contains(fileName))
                        report.Items.Add(new HealthItem { Severity = HealthSeverity.Error, File = file, Message = "schema 里没有 schema_id（schema.schema_id），Rime 部署该方案会失败" });
                    else
                        report.Items.Add(new HealthItem { Severity = HealthSeverity.Warning, File = file, Message = "schema 里没有 schema_id（schema.schema_id），该方案当前未启用" });
                }
                else if (!string.Equals(declared, fileName, StringComparison.Ordinal))
                {
                    report.Items.Add(new HealthItem { Severity = HealthSeverity.Warning, File = file, Message = "schema_id「" + declared + "」与文件名「" + fileName + "」不一致，Rime 会按 schema_id 找词典" });
                }
                report.Schemas.Add(new HealthSchema(declared ?? fileName, file));
            }

            if (!defaultExists)
            {
                HealthItem item = new HealthItem { Severity = HealthSeverity.Fatal, File = root, Message = "缺少 default.yaml：Rime 没有方案列表，输入法无法加载这套方案" };
                item.Fix = new HealthFix { Kind = FixKind.CreateDefault, Target = defaultFile, Schemas = new List<HealthSchema>(report.Schemas) };
                report.Items.Add(item);
            }

            if (effectiveIds.Count == 0)
            {
                if (!fromPatch && defaultExists)
                {
                    HealthItem item = new HealthItem { Severity = HealthSeverity.Warning, File = defaultFile, Message = "default.yaml 的 schema_list 为空或读不出来" };
                    item.Fix = new HealthFix { Kind = FixKind.AppendToList, Target = defaultFile, Schemas = new List<HealthSchema>(report.Schemas) };
                    report.Items.Add(item);
                }
            }
            else
            {
                List<string> missing = new List<string>();
                foreach (string id in effectiveIds)
                {
                    bool found = false;
                    foreach (HealthSchema s in report.Schemas) if (string.Equals(s.Id, id, StringComparison.Ordinal)) { found = true; break; }
                    if (!found && !missing.Contains(id)) missing.Add(id);
                }
                if (missing.Count > 0)
                {
                    if (fromPatch)
                    {
                        report.Items.Add(new HealthItem { Severity = HealthSeverity.Error, File = customFile, Message = "default.custom.yaml 的 schema_list 引用了 " + missing.Count + " 个不存在的 schema：" + string.Join("、", missing.ToArray()) });
                    }
                    else if (defaultExists)
                    {
                        HealthItem item = new HealthItem { Severity = HealthSeverity.Error, File = defaultFile, Message = "schema_list 引用了 " + missing.Count + " 个不存在的 schema：" + string.Join("、", missing.ToArray()) };
                        HealthFix fix = new HealthFix { Kind = FixKind.RemoveFromList, Target = defaultFile };
                        foreach (string id in missing) fix.Schemas.Add(new HealthSchema(id, defaultFile));
                        item.Fix = fix;
                        report.Items.Add(item);
                    }
                }
                List<HealthSchema> notListed = new List<HealthSchema>();
                foreach (HealthSchema s in report.Schemas) if (!effectiveIds.Contains(s.Id)) notListed.Add(s);
                if (notListed.Count > 0 && !fromPatch && defaultExists)
                {
                    List<string> names = new List<string>();
                    foreach (HealthSchema s in notListed) names.Add(s.Id);
                    HealthItem item = new HealthItem { Severity = HealthSeverity.Warning, File = defaultFile, Message = "有 " + notListed.Count + " 个 schema 没列进 schema_list，Rime 不会加载：" + string.Join("、", names.ToArray()) };
                    item.Fix = new HealthFix { Kind = FixKind.AppendToList, Target = defaultFile, Schemas = notListed };
                    report.Items.Add(item);
                }
            }

            List<string> nested = FindNestedSchemaFiles(root);
            if (nested.Count > 0)
            {
                string parent = Path.GetDirectoryName(nested[0]);
                report.Items.Add(new HealthItem { Severity = HealthSeverity.Error, File = parent, Message = "方案文件在子目录 " + Path.GetFileName(parent) + "/ 里，Rime 只读取方案根目录，需要把 " + nested.Count + " 个文件挪到根目录" });
            }

            List<HealthSchema> enabled = new List<HealthSchema>();
            foreach (HealthSchema s in report.Schemas) if (effectiveIds.Contains(s.Id)) enabled.Add(s);
            if (enabled.Count > 0)
            {
                try
                {
                    List<KeyValuePair<string, string>> missingDicts = SchemeSelfCheck.Check(root, enabled, null);
                    foreach (KeyValuePair<string, string> pair in missingDicts)
                        report.Items.Add(new HealthItem { Severity = HealthSeverity.Error, File = root, Message = "词典文件缺失：" + pair.Value + "（schema " + pair.Key + "）" });
                }
                catch { }
            }

            if (patchNode != null)
            {
                YamlNode listElement = patchNode.Get("schema_list");
                if (listElement != null && ReadSchemaList(listElement).Count == 0)
                    report.Items.Add(new HealthItem { Severity = HealthSeverity.Warning, File = customFile, Message = "default.custom.yaml 的 patch.schema_list 为空，Rime 不会加载任何方案（可在方案包管理里启用方案）" });
                List<string> copied = new List<string>();
                foreach (string key in patchNode.Map.Keys)
                {
                    if (key == "schema_list" || key == "schema_list/+" || key.EndsWith("/+")) continue;
                    copied.Add(key);
                }
                if (copied.Count > 0)
                {
                    List<string> shown = copied.GetRange(0, Math.Min(5, copied.Count));
                    report.Items.Add(new HealthItem { Severity = HealthSeverity.Info, File = customFile, Message = "default.custom.yaml 里还有 " + copied.Count + " 个 patch 键不会被复制（" + string.Join("、", shown.ToArray()) + "）" });
                }
            }

            List<string> bomCandidates = new List<string>(schemaFiles);
            if (defaultExists) bomCandidates.Add(defaultFile);
            if (customExists) bomCandidates.Add(customFile);
            foreach (string file in bomCandidates)
            {
                if (HasUtf8Bom(file))
                {
                    HealthItem item = new HealthItem { Severity = HealthSeverity.Warning, File = file, Message = "文件带 UTF-8 BOM，Rime 可能解析失败" };
                    item.Fix = new HealthFix { Kind = FixKind.RemoveBom, Target = file };
                    report.Items.Add(item);
                }
            }

            foreach (string sub in Directory.GetDirectories(root))
            {
                string name = Path.GetFileName(sub);
                if (name.StartsWith(".backup-")) report.Items.Add(new HealthItem { Severity = HealthSeverity.Info, File = sub, Message = "存在备份目录 " + name + "，确认没问题后可以删除" });
            }

            SortItems(report.Items);
            return report;
        }
    }

    /// <summary>轻量词库自检：translator.dictionary / import_tables（含词库自身的 import_tables）指向的文件是否存在。</summary>
    public static class SchemeSelfCheck
    {
        public static List<KeyValuePair<string, string>> Check(string packageDir, List<HealthSchema> schemas, List<HealthSchema> only)
        {
            List<KeyValuePair<string, string>> missing = new List<KeyValuePair<string, string>>();
            if (schemas == null) return missing;
            foreach (HealthSchema schema in schemas)
            {
                if (only != null && !only.Contains(schema)) continue;
                string schemaId = schema.Id;
                string fileName = Path.GetFileName(schema.File);
                if (fileName.EndsWith(".schema.yaml", StringComparison.OrdinalIgnoreCase)) schemaId = fileName.Substring(0, fileName.Length - ".schema.yaml".Length);
                HashSet<string> refs = new HashSet<string>(StringComparer.Ordinal);
                YamlNode root = null;
                try { root = YamlLite.Parse(File.ReadAllText(schema.File, Encoding.UTF8)); } catch { }
                if (root == null) continue;
                YamlNode translator = root.Get("translator");
                string dict = translator != null && translator.Get("dictionary") != null ? translator.Get("dictionary").ScalarValue : null;
                if (!string.IsNullOrEmpty(dict)) refs.Add(dict);
                List<string> tables = ReadTables(root, translator);
                foreach (string t in tables) refs.Add(t);
                HashSet<string> visited = new HashSet<string>(StringComparer.Ordinal);
                foreach (string r in refs) CollectMissing(packageDir, schemaId, r, visited, missing);
            }
            return missing;
        }

        private static List<string> ReadTables(YamlNode root, YamlNode translator)
        {
            List<string> result = new List<string>();
            if (translator != null)
            {
                List<string> l = YamlLite.ListStrings(translator.Get("import_tables"));
                if (l.Count > 0) return l;
            }
            List<string> top = YamlLite.ListStrings(root.Get("import_tables"));
            return top;
        }

        private static string Normalize(string reference)
        {
            string text = (reference ?? "").Trim().Replace('\\', '/');
            while (text.StartsWith("./")) text = text.Substring(2);
            return text;
        }

        private static string ResolveFile(string packageDir, string normalized)
        {
            if (!SafePathOk(normalized)) return null;
            string direct = Path.Combine(packageDir, normalized);
            if (File.Exists(direct)) return direct;
            if (!normalized.EndsWith(".dict.yaml", StringComparison.OrdinalIgnoreCase) && !normalized.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            {
                string candidate = Path.Combine(packageDir, normalized + ".dict.yaml");
                if (File.Exists(candidate)) return candidate;
                candidate = Path.Combine(packageDir, normalized + ".txt");
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        private static bool SafePathOk(string relative)
        {
            if (relative.StartsWith("/") || relative.Contains(":")) return false;
            foreach (string part in relative.Split('/')) if (part == "..") return false;
            return true;
        }

        private static void CollectMissing(string packageDir, string schemaId, string reference, HashSet<string> visited, List<KeyValuePair<string, string>> missing)
        {
            string normalized = Normalize(reference);
            if (normalized.Length == 0 || !visited.Add("ref:" + normalized)) return;
            string file = ResolveFile(packageDir, normalized);
            if (file == null)
            {
                missing.Add(new KeyValuePair<string, string>(schemaId, reference));
                return;
            }
            if (!visited.Add("file:" + file.ToLowerInvariant())) return;
            try
            {
                YamlNode root = YamlLite.Parse(File.ReadAllText(file, Encoding.UTF8));
                foreach (string child in YamlLite.ListStrings(root.Get("import_tables"))) CollectMissing(packageDir, schemaId, child, visited, missing);
            }
            catch { }
        }
    }

    public sealed class RepairChange
    {
        public string File;
        public string Preview;
        public byte[] Content;
    }

    public sealed class RepairPlan
    {
        public string Root;
        public List<RepairChange> Changes = new List<RepairChange>();
    }

    public sealed class RepairResult
    {
        public string BackupDir;
        public List<string> Written = new List<string>();
        public List<string> Failures = new List<string>();
    }

    /// <summary>把体检给出的可修项落盘：先备份到 .backup-检测修复-时间戳，再写临时文件改名。</summary>
    public static class SchemeRepair
    {
        public static RepairPlan Plan(string root, List<HealthFix> fixes)
        {
            RepairPlan plan = new RepairPlan();
            plan.Root = root;
            Dictionary<string, List<HealthFix>> groups = new Dictionary<string, List<HealthFix>>(StringComparer.OrdinalIgnoreCase);
            List<string> order = new List<string>();
            foreach (HealthFix fix in fixes)
            {
                if (fix == null || fix.Target == null) continue;
                List<HealthFix> list;
                if (!groups.TryGetValue(fix.Target, out list)) { list = new List<HealthFix>(); groups[fix.Target] = list; order.Add(fix.Target); }
                list.Add(fix);
            }
            foreach (string file in order)
            {
                List<HealthFix> group = groups[file];
                bool exists = File.Exists(file);
                HealthFix create = group.Find(delegate(HealthFix f) { return f.Kind == FixKind.CreateDefault; });
                if (create != null)
                {
                    List<string> ids = new List<string>();
                    foreach (HealthSchema s in create.Schemas) if (!string.IsNullOrEmpty(s.Id) && !ids.Contains(s.Id)) ids.Add(s.Id);
                    string defaultText = BuildDefaultYaml(ids);
                    plan.Changes.Add(new RepairChange { File = file, Preview = defaultText, Content = new UTF8Encoding(false).GetBytes(defaultText) });
                    continue;
                }
                HealthFix bom = group.Find(delegate(HealthFix f) { return f.Kind == FixKind.RemoveBom; });
                if (bom != null)
                {
                    if (!exists) continue;
                    byte[] bytes = File.ReadAllBytes(file);
                    if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                    {
                        byte[] stripped = new byte[bytes.Length - 3];
                        Array.Copy(bytes, 3, stripped, 0, stripped.Length);
                        plan.Changes.Add(new RepairChange { File = file, Preview = "去掉文件开头的 UTF-8 BOM", Content = stripped });
                    }
                    continue;
                }
                List<string> removeIds = new List<string>();
                List<string> appendIds = new List<string>();
                foreach (HealthFix f in group)
                {
                    if (f.Kind == FixKind.RemoveFromList) foreach (HealthSchema s in f.Schemas) if (!removeIds.Contains(s.Id)) removeIds.Add(s.Id);
                    if (f.Kind == FixKind.AppendToList) foreach (HealthSchema s in f.Schemas) if (!appendIds.Contains(s.Id) && !removeIds.Contains(s.Id)) appendIds.Add(s.Id);
                }
                if (removeIds.Count == 0 && appendIds.Count == 0) continue;
                string text = exists ? File.ReadAllText(file, Encoding.UTF8) : "";
                string patched = PatchSchemaList(text, removeIds, appendIds);
                plan.Changes.Add(new RepairChange { File = file, Preview = patched, Content = new UTF8Encoding(false).GetBytes(patched) });
            }
            return plan;
        }

        public static RepairResult Apply(RepairPlan plan)
        {
            RepairResult result = new RepairResult();
            bool needsBackup = false;
            foreach (RepairChange c in plan.Changes) if (File.Exists(c.File)) { needsBackup = true; break; }
            string backupDir = null;
            if (needsBackup)
            {
                backupDir = Path.Combine(plan.Root, ".backup-检测修复-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
                Directory.CreateDirectory(backupDir);
            }
            foreach (RepairChange change in plan.Changes)
            {
                try
                {
                    string parent = Path.GetDirectoryName(change.File);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    bool existed = File.Exists(change.File);
                    if (existed && backupDir != null)
                    {
                        string backupFile = Path.Combine(backupDir, Path.GetFileName(change.File));
                        File.Copy(change.File, backupFile, true);
                    }
                    string tmp = change.File + ".tmp";
                    File.WriteAllBytes(tmp, change.Content);
                    if (existed) File.Delete(change.File);
                    File.Move(tmp, change.File);
                    result.Written.Add(change.File);
                }
                catch (Exception ex)
                {
                    result.Failures.Add(Path.GetFileName(change.File) + "：" + ex.Message);
                }
            }
            if (result.Written.Count == 0 && backupDir != null && Directory.Exists(backupDir))
            {
                try { Directory.Delete(backupDir, true); } catch { }
                backupDir = null;
            }
            result.BackupDir = backupDir;
            return result;
        }

        public static string BuildDefaultYaml(List<string> ids)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("# 由 BambooIME「方案检测修复」生成\n");
            sb.Append("# 只补齐 Rime 加载方案所需的最小结构，方案自身的 menu、switches 等配置没有复制\n");
            sb.Append("config_version: \"1.0\"\n");
            sb.Append("schema_list:\n");
            foreach (string id in ids) sb.Append("  - schema: ").Append(id).Append('\n');
            return sb.ToString();
        }

        private static string IdOfListItem(string line)
        {
            string raw = (line ?? "").Trim();
            if (raw.StartsWith("- schema:")) return raw.Substring("- schema:".Length).Trim().Trim('"', '\'');
            if (raw.StartsWith("- name:")) return raw.Substring("- name:".Length).Trim().Trim('"', '\'');
            if (raw.StartsWith("-") && !raw.Contains(":")) return raw.Substring(1).Trim().Trim('"', '\'');
            return null;
        }

        public static string PatchSchemaList(string text, List<string> removeIds, List<string> appendIds)
        {
            string eol = text.Contains("\r\n") ? "\r\n" : "\n";
            List<string> lines = new List<string>();
            foreach (string part in text.Split('\n')) lines.Add(part.TrimEnd('\r'));
            int keyIndex = -1;
            for (int i = 0; i < lines.Count; i++) if (lines[i].TrimStart().StartsWith("schema_list:")) { keyIndex = i; break; }
            if (keyIndex < 0)
            {
                StringBuilder block = new StringBuilder("schema_list:");
                foreach (string id in appendIds) block.Append(eol).Append("  - schema: ").Append(id);
                string baseText = text.TrimEnd('\r', '\n');
                return baseText.Length == 0 ? block.ToString() + eol : baseText + eol + block + eol;
            }
            string keyLine = lines[keyIndex];
            int colonPos = keyLine.IndexOf("schema_list:", StringComparison.Ordinal);
            string inline = keyLine.Substring(colonPos + "schema_list:".Length).Trim();
            if (inline == "[]" || inline == "~") lines[keyIndex] = keyLine.Substring(0, colonPos) + "schema_list:";
            int end = keyIndex + 1;
            while (end < lines.Count)
            {
                string raw = lines[end];
                string trimmed = raw.Trim();
                if (trimmed.Length == 0) { end++; continue; }
                if (raw.StartsWith(" ") || raw.StartsWith("\t") || raw.StartsWith("-")) { end++; continue; }
                break;
            }
            string itemIndent = "  ";
            for (int i = keyIndex + 1; i < end; i++)
            {
                if (lines[i].TrimStart().StartsWith("-")) { int dash = lines[i].IndexOf('-'); itemIndent = lines[i].Substring(0, dash); break; }
            }
            List<string> blockLines = new List<string>();
            for (int i = keyIndex + 1; i < end; i++)
            {
                string id = IdOfListItem(lines[i]);
                if (id != null && removeIds.Contains(id)) continue;
                blockLines.Add(lines[i]);
            }
            foreach (string id in appendIds) blockLines.Add(itemIndent + "- schema: " + id);
            lines.RemoveRange(keyIndex + 1, end - keyIndex - 1);
            lines.InsertRange(keyIndex + 1, blockLines);
            return string.Join(eol, lines.ToArray());
        }
    }
}
