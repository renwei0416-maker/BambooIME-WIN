using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace BambooIME
{
    /// <summary>迁移开始前正在运行的输入法进程；回滚时只恢复这些进程。</summary>
    public class InputServiceSnapshot
    {
        public bool ServerRunning;
        public bool VoiceRunning;
        public bool AnyRunning { get { return ServerRunning || VoiceRunning; } }
    }

    /// <summary>被暂停的 WebDAV 计划任务；Restore 必须可重复调用。</summary>
    public interface IDataRootMigrationScheduleLease
    {
        void Restore(Action<string> progress);
    }

    /// <summary>
    /// 数据根迁移的外部副作用边界。生产实现为 WindowsDataRootMigrationHost；
    /// 测试可注入假宿主验证顺序、失败与回滚，而不触碰真实服务、注册表或计划任务。
    /// </summary>
    public interface IDataRootMigrationHost
    {
        string InstallDirectory { get; }
        InputServiceSnapshot GetRunningSnapshot();
        void StopAllWriters(Action<string> progress);
        IDataRootMigrationScheduleLease PauseSchedules(Action<string> progress);
        string ReadRootOverride();
        void WriteRootOverride(string valueOrNull);
        void StartAndDeploy(string dataRoot, Action<string> progress);
        void RestoreOldServices(string dataRoot, InputServiceSnapshot original, bool deploy, Action<string> progress);
    }

    public class DataRootMigrationResult
    {
        public bool Success;
        public bool Switched;
        public bool CleanupPending;
        public bool Cancelled;
        public bool RollbackFailed;
        public string OldRoot;
        public string NewRoot;
        public string MarkerPath;
        public string Message = "";
        public List<string> Warnings = new List<string>();
        public bool HasWarnings { get { return Warnings.Count > 0; } }
    }

    public class DataRootMigrationPlan
    {
        public bool Ok;
        public string Error;
        public string Source;
        public string Target;
        public int FileCount;
        public int DirectoryCount;
        public long TotalBytes;
    }

    public class PendingDataRootCleanup
    {
        public string OldRoot;
        public string NewRoot;
        public string MarkerPath;
    }

    /// <summary>
    /// n32：整根迁移。只有复制、逐文件 SHA-256 校验、原子挪入、注册表切换、
    /// 新根启动并部署全部成功后才清理旧根；任何预切换失败都不动旧根。
    /// </summary>
    public static class DataRootMigration
    {
        public const string PendingFileName = "data-root-migration-pending.txt";
        public const string MarkerVersion = "1";
        private const int BufferSize = 128 * 1024;
        private const long ReservedBytes = 32L * 1024 * 1024;

        private class MigrationCancelledException : Exception { }

        private class FileEntry
        {
            public long Length;
            public string Sha256;
            public FileAttributes Attributes;
            public DateTime CreationTimeUtc;
            public DateTime LastWriteTimeUtc;
        }

        private class DirEntry
        {
            public FileAttributes Attributes;
            public DateTime CreationTimeUtc;
            public DateTime LastWriteTimeUtc;
        }

        private class TreeSnapshot
        {
            public readonly SortedDictionary<string, DirEntry> Dirs = new SortedDictionary<string, DirEntry>(StringComparer.OrdinalIgnoreCase);
            public readonly SortedDictionary<string, FileEntry> Files = new SortedDictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
            public long TotalBytes;
        }

        // ───────────────────────── 路径与计划 ─────────────────────────

        public static DataRootMigrationPlan CreatePlan(string source, string target, string installDirectory)
        {
            DataRootMigrationPlan plan = new DataRootMigrationPlan();
            try
            {
                plan.Ok = false;
                if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(target))
                {
                    plan.Error = "源数据目录和目标目录不能为空。";
                    return plan;
                }
                string src = CanonicalDir(source);
                string dst = CanonicalDir(target);
                plan.Source = src;
                plan.Target = dst;
                if (!Directory.Exists(src))
                {
                    plan.Error = "当前数据目录不存在：" + src;
                    return plan;
                }
                if (IsDriveRoot(src))
                {
                    plan.Error = "不能整体迁移磁盘根目录。";
                    return plan;
                }
                if (IsDriveRoot(dst))
                {
                    plan.Error = "不能把磁盘根目录作为用户数据目录，请选择磁盘中的文件夹。";
                    return plan;
                }
                if (IsSameOrUnder(dst, src) || IsSameOrUnder(src, dst))
                {
                    plan.Error = "新目录不能与当前数据目录相同，也不能互相包含。";
                    return plan;
                }
                string targetRoot = Path.GetPathRoot(dst);
                DriveInfo drive = null;
                try { drive = new DriveInfo(targetRoot); } catch { }
                if (drive == null || !drive.IsReady || drive.DriveType != DriveType.Fixed)
                {
                    plan.Error = "新目录必须位于本机可用的固定磁盘上（不支持网络、光盘或可移动磁盘）。";
                    return plan;
                }
                string protectedError = CheckProtectedTarget(dst, installDirectory);
                if (protectedError != null)
                {
                    plan.Error = protectedError;
                    return plan;
                }
                string stateError = CheckTargetEmptyOrAbsent(dst);
                if (stateError != null)
                {
                    plan.Error = stateError;
                    return plan;
                }
                if (!Directory.Exists(dst))
                {
                    string parent = Path.GetDirectoryName(dst);
                    if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
                    {
                        plan.Error = "新目录的上级目录不存在：" + parent;
                        return plan;
                    }
                }
                TreeSnapshot snapshot = ScanTree(src, false, null);
                plan.Ok = true;
                plan.FileCount = snapshot.Files.Count;
                plan.DirectoryCount = Math.Max(0, snapshot.Dirs.Count - 1);
                plan.TotalBytes = snapshot.TotalBytes;
                return plan;
            }
            catch (Exception ex)
            {
                plan.Ok = false;
                plan.Error = "无法检查数据目录：" + ex.Message;
                return plan;
            }
        }

        private static string CanonicalDir(string path)
        {
            string full = Path.GetFullPath((path ?? "").Trim().Trim('"'));
            string root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase)) return root;
            return full.TrimEnd('\\', '/');
        }

        private static bool IsDriveRoot(string full)
        {
            string root = Path.GetPathRoot(full);
            return !string.IsNullOrEmpty(root) && string.Equals(CanonicalDir(full), CanonicalDir(root), StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSameOrUnder(string child, string parent)
        {
            string c = CanonicalDir(child);
            string p = CanonicalDir(parent);
            if (string.Equals(c, p, StringComparison.OrdinalIgnoreCase)) return true;
            string prefix = p.EndsWith("\\", StringComparison.Ordinal) ? p : p + "\\";
            return c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static string CheckProtectedTarget(string target, string installDirectory)
        {
            List<string> protectedDirs = new List<string>();
            AddProtected(protectedDirs, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            AddProtected(protectedDirs, Environment.GetFolderPath(Environment.SpecialFolder.System));
            AddProtected(protectedDirs, Environment.GetFolderPath(Environment.SpecialFolder.SystemX86));
            AddProtected(protectedDirs, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            AddProtected(protectedDirs, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            AddProtected(protectedDirs, Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
            AddProtected(protectedDirs, installDirectory);
            foreach (string p in protectedDirs)
                if (IsSameOrUnder(target, p))
                    return "不能把用户数据目录放在系统、程序或程序安装目录中：" + p;
            return null;
        }

        private static void AddProtected(List<string> list, string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            try { list.Add(CanonicalDir(dir)); } catch { }
        }

        private static string CheckTargetEmptyOrAbsent(string target)
        {
            if (File.Exists(target)) return "目标位置已存在同名文件：" + target;
            if (!Directory.Exists(target)) return null;
            DirectoryInfo info = new DirectoryInfo(target);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                return "目标目录是符号链接或联接，请选择一个普通的空文件夹。";
            if (Directory.GetFileSystemEntries(target).Length != 0)
                return "目标目录不是空的。请选择一个新的或不含任何文件的文件夹，以免覆盖现有数据。";
            return null;
        }

        private static void EnsureTargetStillUsable(string target)
        {
            string error = CheckTargetEmptyOrAbsent(target);
            if (error != null) throw new InvalidOperationException(error);
        }

        private static void EnsureSpace(string target, long totalBytes)
        {
            DriveInfo drive = new DriveInfo(Path.GetPathRoot(target));
            if (!drive.IsReady) throw new IOException("目标磁盘未就绪。");
            long required;
            try { required = checked(totalBytes + ReservedBytes); }
            catch (OverflowException) { throw new IOException("源数据目录过大，无法计算所需空间。"); }
            if (drive.AvailableFreeSpace < required)
                throw new IOException("目标磁盘空间不足：至少需要 " + FormatSize(required) + "，当前可用 " + FormatSize(drive.AvailableFreeSpace) + "。");
        }

        public static string FormatSize(long bytes)
        {
            if (bytes >= 1073741824L) return (bytes / 1073741824.0).ToString("0.00") + " GB";
            if (bytes >= 1048576L) return (bytes / 1048576.0).ToString("0.0") + " MB";
            if (bytes >= 1024L) return (bytes / 1024.0).ToString("0.0") + " KB";
            return bytes + " B";
        }

        // ───────────────────────── 扫描、复制与校验 ─────────────────────────

        private static void ThrowIfCancelled(Func<bool> isCancelled)
        {
            if (isCancelled != null && isCancelled()) throw new MigrationCancelledException();
        }

        private static string RelativeTo(string root, string full)
        {
            string prefix = root.EndsWith("\\", StringComparison.Ordinal) ? root : root + "\\";
            if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase)) return "";
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new IOException("路径不在预期目录内：" + full);
            return full.Substring(prefix.Length);
        }

        private static TreeSnapshot ScanTree(string root, bool withHashes, Func<bool> isCancelled)
        {
            TreeSnapshot snapshot = new TreeSnapshot();
            DirectoryInfo rootInfo = new DirectoryInfo(root);
            if (!rootInfo.Exists) throw new DirectoryNotFoundException("目录不存在：" + root);
            if ((rootInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("数据目录包含符号链接或联接（重解析点），为避免跟随链接或重复占用空间，已停止迁移：" + root);
            snapshot.Dirs[""] = MetadataOf(rootInfo);

            Stack<string> pending = new Stack<string>();
            pending.Push(rootInfo.FullName);
            while (pending.Count > 0)
            {
                ThrowIfCancelled(isCancelled);
                string dir = pending.Pop();
                DirectoryInfo di = new DirectoryInfo(dir);
                if (dir != rootInfo.FullName)
                {
                    if ((di.Attributes & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("数据目录包含符号链接或联接（重解析点），已停止迁移：" + dir);
                    snapshot.Dirs[RelativeTo(rootInfo.FullName, di.FullName)] = MetadataOf(di);
                }
                foreach (string file in Directory.GetFiles(dir))
                {
                    ThrowIfCancelled(isCancelled);
                    FileInfo fi = new FileInfo(file);
                    if ((fi.Attributes & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("数据目录包含符号链接文件，已停止迁移：" + file);
                    FileEntry entry = new FileEntry();
                    entry.Length = fi.Length;
                    entry.Attributes = fi.Attributes;
                    entry.CreationTimeUtc = fi.CreationTimeUtc;
                    entry.LastWriteTimeUtc = fi.LastWriteTimeUtc;
                    if (withHashes) entry.Sha256 = HashFile(file, isCancelled);
                    snapshot.Files[RelativeTo(rootInfo.FullName, fi.FullName)] = entry;
                    snapshot.TotalBytes += entry.Length;
                }
                foreach (string sub in Directory.GetDirectories(dir))
                {
                    DirectoryInfo si = new DirectoryInfo(sub);
                    if ((si.Attributes & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("数据目录包含符号链接或联接（重解析点），已停止迁移：" + sub);
                    pending.Push(si.FullName);
                }
            }
            return snapshot;
        }

        private static DirEntry MetadataOf(DirectoryInfo info)
        {
            DirEntry entry = new DirEntry();
            entry.Attributes = info.Attributes;
            entry.CreationTimeUtc = info.CreationTimeUtc;
            entry.LastWriteTimeUtc = info.LastWriteTimeUtc;
            return entry;
        }

        private static string HashFile(string path, Func<bool> isCancelled)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan))
            {
                byte[] buffer = new byte[BufferSize];
                int read;
                while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ThrowIfCancelled(isCancelled);
                    sha.TransformBlock(buffer, 0, read, null, 0);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "");
            }
        }

        private static void CopySnapshot(string source, string staging, TreeSnapshot snapshot, Func<bool> isCancelled, Action<string> progress)
        {
            foreach (string relative in snapshot.Dirs.Keys)
                if (relative.Length > 0) Directory.CreateDirectory(Path.Combine(staging, relative));
            int index = 0;
            int reportEvery = Math.Max(1, snapshot.Files.Count / 50);
            foreach (KeyValuePair<string, FileEntry> pair in snapshot.Files)
            {
                ThrowIfCancelled(isCancelled);
                string src = Path.Combine(source, pair.Key);
                string dst = Path.Combine(staging, pair.Key);
                string parent = Path.GetDirectoryName(dst);
                if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
                using (FileStream input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan))
                using (FileStream output = new FileStream(dst, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.WriteThrough))
                {
                    byte[] buffer = new byte[BufferSize];
                    int read;
                    long copied = 0;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        ThrowIfCancelled(isCancelled);
                        output.Write(buffer, 0, read);
                        copied += read;
                    }
                    if (copied != pair.Value.Length)
                        throw new IOException("复制期间文件长度发生变化：" + src);
                }
                File.SetCreationTimeUtc(dst, pair.Value.CreationTimeUtc);
                File.SetLastWriteTimeUtc(dst, pair.Value.LastWriteTimeUtc);
                File.SetAttributes(dst, pair.Value.Attributes & ~FileAttributes.ReparsePoint);
                index++;
                if (progress != null && (index == snapshot.Files.Count || index % reportEvery == 0))
                    progress("正在复制用户数据… " + index + " / " + snapshot.Files.Count + " 个文件（" + FormatSize(snapshot.TotalBytes) + "）");
            }
        }

        private static void ApplyDirectoryMetadata(string root, TreeSnapshot snapshot)
        {
            List<string> keys = new List<string>(snapshot.Dirs.Keys);
            keys.Sort(delegate(string a, string b) { return b.Length.CompareTo(a.Length); });
            foreach (string relative in keys)
            {
                string full = relative.Length == 0 ? root : Path.Combine(root, relative);
                DirEntry entry = snapshot.Dirs[relative];
                try
                {
                    Directory.SetCreationTimeUtc(full, entry.CreationTimeUtc);
                    Directory.SetLastWriteTimeUtc(full, entry.LastWriteTimeUtc);
                    File.SetAttributes(full, entry.Attributes & ~FileAttributes.ReparsePoint);
                }
                catch
                {
                    // Directory timestamps/attributes are best-effort metadata; content is already verified.
                }
            }
        }

        private static void CompareTrees(TreeSnapshot expected, TreeSnapshot actual, string message)
        {
            foreach (KeyValuePair<string, FileEntry> pair in expected.Files)
            {
                FileEntry other;
                if (!actual.Files.TryGetValue(pair.Key, out other))
                    throw new InvalidOperationException(message + "：缺少文件 " + pair.Key);
                if (pair.Value.Length != other.Length)
                    throw new InvalidOperationException(message + "：文件长度不一致 " + pair.Key);
                if (!string.Equals(pair.Value.Sha256, other.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(message + "：SHA-256 不一致 " + pair.Key);
            }
            foreach (string relative in actual.Files.Keys)
                if (!expected.Files.ContainsKey(relative))
                    throw new InvalidOperationException(message + "：出现多余文件 " + relative);
            foreach (string relative in expected.Dirs.Keys)
                if (!actual.Dirs.ContainsKey(relative))
                    throw new InvalidOperationException(message + "：缺少目录 " + (relative.Length == 0 ? "(根目录)" : relative));
            foreach (string relative in actual.Dirs.Keys)
                if (!expected.Dirs.ContainsKey(relative))
                    throw new InvalidOperationException(message + "：出现多余目录 " + relative);
            if (expected.Files.Count != actual.Files.Count || expected.TotalBytes != actual.TotalBytes)
                throw new InvalidOperationException(message + "：文件总数或总字节数不一致。");
        }

        private static void DeleteMarker(string markerPath)
        {
            if (!string.IsNullOrEmpty(markerPath) && File.Exists(markerPath))
            {
                File.SetAttributes(markerPath, FileAttributes.Normal);
                File.Delete(markerPath);
            }
        }

        /// <summary>不跟随重解析点地递归删除；用于迁移暂存、完整校验后的旧根和重试清理。</summary>
        private static void DeleteTree(string path)
        {
            if (!Directory.Exists(path)) return;
            DirectoryInfo info = new DirectoryInfo(path);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("拒绝跟随重解析点删除目录：" + path);
            foreach (string file in Directory.GetFiles(path))
            {
                FileInfo fi = new FileInfo(file);
                if ((fi.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    File.Delete(file);
                    continue;
                }
                try { File.Delete(file); }
                catch (UnauthorizedAccessException)
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                }
            }
            foreach (string sub in Directory.GetDirectories(path))
            {
                DirectoryInfo si = new DirectoryInfo(sub);
                if ((si.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("拒绝跟随重解析点删除目录：" + sub);
                DeleteTree(sub);
            }
            try { Directory.Delete(path, false); }
            catch (UnauthorizedAccessException)
            {
                File.SetAttributes(path, FileAttributes.Normal);
                Directory.Delete(path, false);
            }
        }

        // ───────────────────────── 主流程 ─────────────────────────

        public static DataRootMigrationResult Run(string source, string target, IDataRootMigrationHost host, Action<string> progress, Func<bool> isCancelled)
        {
            if (host == null) throw new ArgumentNullException("host");
            if (progress == null) progress = delegate(string text) { };
            DataRootMigrationResult result = new DataRootMigrationResult();
            DataRootMigrationPlan plan = CreatePlan(source, target, host.InstallDirectory);
            if (!plan.Ok)
            {
                result.Message = plan.Error ?? "无法开始迁移。";
                return result;
            }
            string oldRoot = plan.Source;
            string newRoot = plan.Target;
            result.OldRoot = oldRoot;
            result.NewRoot = newRoot;

            IDataRootMigrationScheduleLease lease = null;
            bool schedulesPaused = false;
            bool writersAttempted = false;
            bool rootSwitchAttempted = false;
            bool targetMoved = false;
            InputServiceSnapshot original = null;
            string originalOverride = null;
            string staging = null;
            string markerPath = null;
            bool completed = false;

            try
            {
                originalOverride = host.ReadRootOverride();

                // 先暂停定时任务，避免同步进程在停止服务或复制期间启动。
                progress("正在暂停 WebDAV 自动同步…");
                lease = host.PauseSchedules(progress);
                if (lease == null) throw new InvalidOperationException("无法暂停 WebDAV 自动同步计划任务。");
                schedulesPaused = true;

                original = host.GetRunningSnapshot();
                if (original == null) original = new InputServiceSnapshot();
                writersAttempted = true;
                progress("正在停止输入法服务并确认完全退出…");
                host.StopAllWriters(progress);
                ThrowIfCancelled(isCancelled);

                progress("正在读取并校验源数据目录…");
                TreeSnapshot sourceSnapshot = ScanTree(oldRoot, true, isCancelled);
                EnsureSpace(newRoot, sourceSnapshot.TotalBytes);
                EnsureTargetStillUsable(newRoot);
                ThrowIfCancelled(isCancelled);

                string parent = Path.GetDirectoryName(newRoot);
                string leaf = Path.GetFileName(newRoot);
                do
                {
                    staging = Path.Combine(parent, "." + leaf + ".bamboo-migration-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                } while (Directory.Exists(staging) || File.Exists(staging));
                Directory.CreateDirectory(staging);
                CopySnapshot(oldRoot, staging, sourceSnapshot, isCancelled, progress);
                ThrowIfCancelled(isCancelled);

                progress("正在逐文件校验副本（SHA-256）…");
                TreeSnapshot sourceAfter = ScanTree(oldRoot, true, isCancelled);
                TreeSnapshot staged = ScanTree(staging, true, isCancelled);
                CompareTrees(sourceSnapshot, sourceAfter, "源目录在复制期间发生了变化");
                CompareTrees(sourceAfter, staged, "新数据目录与源目录不一致");
                ThrowIfCancelled(isCancelled);
                EnsureTargetStillUsable(newRoot);

                string internalDir = Path.Combine(staging, ".bamboo");
                if (File.Exists(internalDir)) throw new IOException("暂存目录中的 .bamboo 不是文件夹。");
                Directory.CreateDirectory(internalDir);
                File.WriteAllText(Path.Combine(internalDir, PendingFileName), BuildMarker(oldRoot, newRoot), new UTF8Encoding(false));
                ApplyDirectoryMetadata(staging, sourceSnapshot);

                if (Directory.Exists(newRoot)) Directory.Delete(newRoot, false);
                Directory.Move(staging, newRoot);
                staging = null;
                targetMoved = true;
                markerPath = Path.Combine(newRoot, ".bamboo", PendingFileName);
                result.MarkerPath = markerPath;

                progress("正在切换用户数据目录…");
                rootSwitchAttempted = true;
                host.WriteRootOverride(newRoot);
                progress("正在新数据目录启动输入法并部署…");
                host.StartAndDeploy(newRoot, progress);

                result.Success = true;
                result.Switched = true;
                result.Message = "数据目录已整体迁移到新位置，输入法已在新目录启动并完成部署。";

                progress("正在清理原数据目录…");
                try
                {
                    DeleteTree(oldRoot);
                    if (Directory.Exists(oldRoot)) throw new IOException("原数据目录仍然存在。");
                    DeleteMarker(markerPath);
                    result.Message = "数据目录已整体迁移到新位置，原目录已清理，输入法已在新目录启动并完成部署。";
                }
                catch (Exception cleanupEx)
                {
                    result.CleanupPending = true;
                    result.Warnings.Add("新数据目录已启用，但原数据目录清理未完成：" + cleanupEx.Message +
                        " 待清理标记保留在 " + markerPath + "，可稍后使用“继续清理旧目录”重试。");
                    result.Message = "数据目录已迁移并切换，新目录已生效；但原目录未能完全清理，请稍后重试清理。";
                }
                completed = true;
            }
            catch (MigrationCancelledException)
            {
                result.Cancelled = true;
                result.Message = "迁移已取消：原数据目录保持不变，尚未切换数据根目录。";
            }
            catch (Exception ex)
            {
                result.Message = "迁移失败：" + ex.Message;
            }

            if (!completed)
            {
                if (rootSwitchAttempted)
                {
                    // 已尝试切换：先停新根进程，恢复原注册表值，再在新根部署失败时重新部署旧根。
                    progress("新目录切换或启动失败，正在恢复原数据目录…");
                    try { host.StopAllWriters(progress); }
                    catch (Exception stopEx) { result.RollbackFailed = true; result.Warnings.Add("停止新目录服务失败：" + stopEx.Message); }
                    bool registryRestored = false;
                    try
                    {
                        host.WriteRootOverride(originalOverride);
                        registryRestored = true;
                    }
                    catch (Exception regEx)
                    {
                        result.RollbackFailed = true;
                        result.Warnings.Add("恢复旧的数据目录注册表设置失败：" + regEx.Message);
                    }
                    if (registryRestored)
                    {
                        try { host.RestoreOldServices(oldRoot, original, true, progress); }
                        catch (Exception restoreEx)
                        {
                            result.RollbackFailed = true;
                            result.Warnings.Add("重新启动旧数据目录的输入法服务或部署失败：" + restoreEx.Message);
                        }
                    }
                    if (!result.RollbackFailed)
                    {
                        try
                        {
                            if (targetMoved) DeleteTree(newRoot);
                            markerPath = null;
                            result.MarkerPath = null;
                        }
                        catch (Exception cleanupEx)
                        {
                            result.Warnings.Add("已恢复旧数据目录，但新目录的失败副本未能清理：" + cleanupEx.Message + "（" + newRoot + "）");
                        }
                        result.Message += " 已恢复原数据目录；旧数据未被清除。";
                    }
                    else
                    {
                        result.Message += " 自动恢复未完全成功：旧数据仍保留在 " + oldRoot + "，请勿删除该目录。";
                    }
                }
                else
                {
                    // 尚未切换：旧根、注册表均未动。清理暂存或已挪入但未切换的副本，再恢复原先运行的服务。
                    if (targetMoved)
                    {
                        try { DeleteTree(newRoot); result.MarkerPath = null; markerPath = null; }
                        catch (Exception cleanupEx) { result.Warnings.Add("新目录副本未能清理：" + cleanupEx.Message + "（" + newRoot + "）"); }
                    }
                    else if (!string.IsNullOrEmpty(staging))
                    {
                        try { DeleteTree(staging); }
                        catch (Exception cleanupEx) { result.Warnings.Add("迁移暂存目录未能清理：" + cleanupEx.Message + "（" + staging + "）"); }
                    }
                    if (writersAttempted && original != null)
                    {
                        try { host.RestoreOldServices(oldRoot, original, false, progress); }
                        catch (Exception restoreEx)
                        {
                            result.RollbackFailed = true;
                            result.Warnings.Add("恢复原先运行的输入法服务失败：" + restoreEx.Message);
                        }
                        if (!result.RollbackFailed) result.Message += " 原数据目录未改动，原先运行的输入法服务已恢复。";
                    }
                }
            }

            if (schedulesPaused && lease != null)
            {
                try { lease.Restore(progress); }
                catch (Exception restoreEx)
                {
                    result.Warnings.Add("WebDAV 自动同步计划任务恢复失败：" + restoreEx.Message + " 请在设置中心的 WebDAV 页面重新保存定时设置。");
                }
            }
            return result;
        }

        // ───────────────────────── 待清理标记与重试 ─────────────────────────

        private static string BuildMarker(string oldRoot, string newRoot)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("version=" + MarkerVersion);
            sb.AppendLine("old=" + oldRoot);
            sb.AppendLine("new=" + newRoot);
            sb.AppendLine("createdUtc=" + DateTime.UtcNow.ToString("o"));
            return sb.ToString();
        }

        public static string MarkerPathFor(string root)
        {
            return Path.Combine(CanonicalDir(root), ".bamboo", PendingFileName);
        }

        /// <summary>读取当前数据根中的待清理标记；没有标记时返回 null 且 error 为 null。</summary>
        public static PendingDataRootCleanup ReadPendingCleanup(string currentRoot, out string error)
        {
            error = null;
            try
            {
                string root = CanonicalDir(currentRoot);
                string marker = Path.Combine(root, ".bamboo", PendingFileName);
                if (!File.Exists(marker)) return null;
                string version = null, oldRoot = null, newRoot = null;
                foreach (string raw in File.ReadAllLines(marker, Encoding.UTF8))
                {
                    string line = raw ?? "";
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string value = line.Substring(eq + 1).Trim();
                    if (key == "version") version = value;
                    else if (key == "old") oldRoot = value;
                    else if (key == "new") newRoot = value;
                }
                if (version != MarkerVersion || string.IsNullOrEmpty(oldRoot) || string.IsNullOrEmpty(newRoot))
                {
                    error = "待清理标记内容不完整或版本不受支持：" + marker;
                    return null;
                }
                string oldFull = CanonicalDir(oldRoot);
                string newFull = CanonicalDir(newRoot);
                if (!string.Equals(newFull, root, StringComparison.OrdinalIgnoreCase))
                {
                    error = "待清理标记中的新数据目录与当前数据目录不一致，已拒绝清理：" + marker;
                    return null;
                }
                PendingDataRootCleanup pending = new PendingDataRootCleanup();
                pending.OldRoot = oldFull;
                pending.NewRoot = newFull;
                pending.MarkerPath = marker;
                return pending;
            }
            catch (Exception ex)
            {
                error = "读取待清理标记失败：" + ex.Message;
                return null;
            }
        }

        public static DataRootMigrationResult RetryCleanup(string currentRoot, string installDirectory, Action<string> progress)
        {
            if (progress == null) progress = delegate(string text) { };
            DataRootMigrationResult result = new DataRootMigrationResult();
            string error;
            PendingDataRootCleanup pending = ReadPendingCleanup(currentRoot, out error);
            if (error != null)
            {
                result.Message = error;
                result.CleanupPending = true;
                return result;
            }
            if (pending == null)
            {
                result.Message = "当前数据目录没有待清理的旧目录。";
                return result;
            }
            result.OldRoot = pending.OldRoot;
            result.NewRoot = pending.NewRoot;
            result.MarkerPath = pending.MarkerPath;
            try
            {
                if (IsDriveRoot(pending.OldRoot)) throw new InvalidOperationException("待清理的旧目录不合法（磁盘根目录）。");
                if (IsSameOrUnder(pending.OldRoot, pending.NewRoot) || IsSameOrUnder(pending.NewRoot, pending.OldRoot))
                    throw new InvalidOperationException("待清理的旧目录与当前数据目录重叠，已拒绝删除。");
                string protectedError = CheckProtectedTarget(pending.OldRoot, installDirectory);
                if (protectedError != null) throw new InvalidOperationException(protectedError);

                progress("正在清理原数据目录：" + pending.OldRoot);
                if (Directory.Exists(pending.OldRoot)) DeleteTree(pending.OldRoot);
                if (Directory.Exists(pending.OldRoot)) throw new IOException("原数据目录仍然存在，请关闭占用它的程序后重试。");
                DeleteMarker(pending.MarkerPath);
                result.Success = true;
                result.Switched = true;
                result.CleanupPending = false;
                result.Message = "原数据目录已清理完成：" + pending.OldRoot;
                return result;
            }
            catch (Exception ex)
            {
                result.CleanupPending = true;
                result.Message = "清理原数据目录未完成：" + ex.Message;
                return result;
            }
        }
    }
}
