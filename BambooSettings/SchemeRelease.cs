using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace BambooIME
{
    /// <summary>
    /// Release 拉取的后端编排。复用 SchemeClient.ListReleases / Download（含 GitHub 镜像回退）与
    /// SchemeZip.ListEntries / ExtractSelected；不直接操作用户目标目录。所有临时数据都落在
    /// DataStore.StagingDir 下本次拉取独占的目录中，调用方在安装或失败后负责清理。
    /// </summary>
    public static class SchemeReleaseService
    {
        public const int DefaultPerPage = 30;
        public const string ZipExtension = ".zip";

        public static bool IsSupportedHost(string host)
        {
            return string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(host, "gitee.com", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>返回 null 表示可尝试 Release；否则给出能直接展示的原因。</summary>
        public static string UnsupportedReason(WorkspaceSourceOption source)
        {
            if (source == null) return "未选择方案来源。";
            if (string.IsNullOrEmpty(source.Repo)) return "该来源没有配置仓库，不能拉取 Release。";
            if (string.IsNullOrEmpty(source.Host)) return "该来源没有配置托管站点，不能拉取 Release。";
            if (!IsSupportedHost(source.Host))
                return "当前仅支持 GitHub / Gitee 仓库的 Release，来源「" + source.Host + "」请改用全量或增量拉取。";
            return null;
        }

        public static List<RemoteRelease> LoadReleases(SchemeClient client, WorkspaceSourceOption source, int perPage)
        {
            string reason = UnsupportedReason(source);
            if (reason != null) throw new InvalidOperationException(reason);
            if (client == null) client = new SchemeClient();
            int count = perPage > 0 ? Math.Min(perPage, 100) : DefaultPerPage;
            List<RemoteRelease> list = client.ListReleases(source.Host, source.Repo, count);
            return list ?? new List<RemoteRelease>();
        }

        public static bool IsZipAsset(RemoteReleaseAsset asset)
        {
            if (asset == null) return false;
            string name = asset.Name ?? "";
            if (!name.EndsWith(ZipExtension, StringComparison.OrdinalIgnoreCase)) return false;
            if (asset.Size <= 0) return false;
            return asset.Url != null && (asset.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                                         asset.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase));
        }

        public static List<RemoteReleaseAsset> UsableAssets(RemoteRelease release)
        {
            List<RemoteReleaseAsset> list = new List<RemoteReleaseAsset>();
            if (release == null || release.Assets == null) return list;
            foreach (RemoteReleaseAsset asset in release.Assets) if (IsZipAsset(asset)) list.Add(asset);
            return list;
        }

        public static int CountUsableAssets(List<RemoteRelease> releases)
        {
            int count = 0;
            if (releases == null) return 0;
            foreach (RemoteRelease release in releases) count += UsableAssets(release).Count;
            return count;
        }

        public static string VersionLabel(RemoteRelease release)
        {
            if (release == null) return "";
            string tag = release.Tag ?? "";
            string name = release.Name ?? "";
            string text;
            if (name.Length == 0 || string.Equals(name, tag, StringComparison.Ordinal)) text = tag;
            else text = name + "  [" + tag + "]";
            if (text.Length == 0) text = "（未命名版本）";
            if (!string.IsNullOrEmpty(release.PublishedAt)) text += "  ·  " + FormatDate(release.PublishedAt);
            return text;
        }

        private static string FormatDate(string raw)
        {
            DateTime parsed;
            if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsed))
                return parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return raw.Length > 10 ? raw.Substring(0, 10) : raw;
        }

        public static string AssetLabel(RemoteReleaseAsset asset)
        {
            if (asset == null) return "";
            return asset.Name + "  ·  " + FormatSize(asset.Size);
        }

        public static string FormatSize(long bytes)
        {
            if (bytes < 0) return "大小未知";
            if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            double kb = bytes / 1024.0;
            if (kb < 1024.0) return kb.ToString("0.#", CultureInfo.InvariantCulture) + " KB";
            double mb = kb / 1024.0;
            return mb.ToString("0.##", CultureInfo.InvariantCulture) + " MB";
        }

        public static string BodyOrPlaceholder(RemoteRelease release)
        {
            if (release == null) return "";
            string body = (release.Body ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            return body.Length == 0 ? "（该版本没有填写说明。）" : body;
        }

        /// <summary>
        /// 为本次 Release 拉取创建 DataStore.StagingDir 下独占目录。调用方仅可在成功后删除该目录，
        /// 不能用它表示或覆盖用户目标目录。
        /// </summary>
        public static string CreateRunDirectory()
        {
            string stagingRoot = Path.GetFullPath(DataStore.StagingDir).TrimEnd('\\');
            Directory.CreateDirectory(stagingRoot);
            string name = "release-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string dir = Path.Combine(stagingRoot, name);
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static string SafeAssetFileName(string name)
        {
            // Do not call Path.GetFileName before cleaning: it throws on characters such as '<'
            // even though those characters can never escape a filename and are replaced below.
            string raw = (name ?? "").Replace('/', '\\').Trim();
            int slash = raw.LastIndexOf('\\');
            string file = (slash >= 0 ? raw.Substring(slash + 1) : raw).Trim();
            if (file.Length == 0) file = "release.zip";
            foreach (char c in Path.GetInvalidFileNameChars()) file = file.Replace(c, '_');
            if (file == "." || file == "..") file = "release.zip";
            if (!file.EndsWith(ZipExtension, StringComparison.OrdinalIgnoreCase)) file += ZipExtension;
            return file;
        }

        /// <summary>检查 ZIP 的中央目录：拒绝绝对路径、盘符、.. 与异常路径；列表为空也视为损坏。</summary>
        public static void ValidateZip(string zipPath)
        {
            if (string.IsNullOrEmpty(zipPath) || !File.Exists(zipPath)) throw new IOException("下载的压缩包不存在。");
            FileInfo info = new FileInfo(zipPath);
            if (info.Length <= 0) throw new IOException("下载的压缩包为 0 字节。");
            int files = 0;
            long total = 0;
            try
            {
                using (FileStream fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (ZipArchive archive = new ZipArchive(fs, ZipArchiveMode.Read))
                {
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        string name = (entry.FullName ?? "").Replace('\\', '/');
                        if (name.Length == 0 || name.EndsWith("/")) continue;
                        if (name.StartsWith("/", StringComparison.Ordinal) || name.Contains(":") || name.IndexOf('\0') >= 0)
                            throw new IOException("压缩包包含不安全的条目：" + entry.FullName);
                        foreach (string part in name.Split('/'))
                            if (part.Length == 0 || part == "." || part == "..")
                                throw new IOException("压缩包包含不安全的条目：" + entry.FullName);
                        files++;
                        total += entry.Length;
                        if (files > 50000) throw new IOException("压缩包文件数量过多，已拒绝加载。");
                        if (total > int.MaxValue) throw new IOException("压缩包解压后体积过大，已拒绝加载。");
                    }
                }
            }
            catch (InvalidDataException ex)
            {
                throw new IOException("下载的文件不是可打开的 ZIP 压缩包：" + ex.Message, ex);
            }
            if (files == 0) throw new IOException("压缩包内没有文件。");
        }

        public sealed class DownloadedRelease
        {
            public string RunDir = "";
            public string ZipPath = "";
            public SchemeFilter Filter;
            public List<SchemeZip.ZipEntryInfo> Entries = new List<SchemeZip.ZipEntryInfo>();
        }

        /// <summary>
        /// 下载 → 校验非空与大小 → 校验 ZIP → 读取安全条目。只写 RunDir，不碰用户目录。
        /// 失败时删除本次临时目录、写诊断日志，并把面向用户的错误放在异常消息里。
        /// </summary>
        public static DownloadedRelease DownloadRelease(SchemeClient client, WorkspaceSourceOption source, RemoteRelease release,
            RemoteReleaseAsset asset, Action<string> status, Action<long, long> progress)
        {
            if (client == null) client = new SchemeClient();
            string reason = UnsupportedReason(source);
            if (reason != null) throw new InvalidOperationException(reason);
            if (release == null) throw new ArgumentNullException("release");
            if (asset == null) throw new ArgumentNullException("asset");
            if (!IsZipAsset(asset))
                throw new InvalidOperationException("所选资产不是可用的 ZIP（需要 http/https 地址且大小大于 0）。请选择其他资产或版本。");
            string runDir = "";
            string zipPath = "";
            string stage = "准备下载";
            try
            {
                runDir = CreateRunDirectory();
                zipPath = Path.Combine(runDir, SafeAssetFileName(asset.Name));
                stage = "下载";
                if (status != null) status("正在下载 " + asset.Name + "（" + FormatSize(asset.Size) + "）…");
                client.Download(asset.Url, zipPath, source.Host, true, progress);
                stage = "校验大小";
                FileInfo info = new FileInfo(zipPath);
                if (!info.Exists || info.Length <= 0) throw new IOException("下载完成但压缩包为空。");
                if (asset.Size > 0 && info.Length != asset.Size)
                    throw new IOException("压缩包大小与版本资产不一致（期望 " + asset.Size + " 字节，实际 " + info.Length + " 字节）。");
                stage = "校验 ZIP";
                ValidateZip(zipPath);
                DownloadedRelease result = new DownloadedRelease();
                result.RunDir = runDir;
                result.ZipPath = zipPath;
                result.Filter = source.BuildFilter();
                result.Entries = SchemeZip.ListEntries(zipPath, result.Filter, null);
                if (result.Entries == null || result.Entries.Count == 0)
                    throw new IOException("压缩包可打开，但按当前来源的过滤规则没有可安装的文件。请检查来源排除规则或压缩包内容。");
                return result;
            }
            catch (Exception ex)
            {
                CleanupRunDirectory(runDir);
                LogFailure(source, release, asset, stage, ex);
                string message = ex.Message ?? ex.GetType().Name;
                if (!(ex is IOException) && !(ex is InvalidOperationException) && !(ex is SchemeClientException))
                    message = "Release 下载或校验失败：" + message;
                throw new InvalidOperationException(message + "（失败详情已写入 " + LogFilePath + "）", ex);
            }
        }

        /// <summary>把一个已校验 ZIP 中勾选的条目解压到本次暂存目录（仍不触碰目标目录）。</summary>
        public static int ExtractForInstall(DownloadedRelease downloaded, IEnumerable<string> selectedPaths, string extractDir,
            Action<long, long> progress)
        {
            if (downloaded == null) throw new ArgumentNullException("downloaded");
            HashSet<string> selected = new HashSet<string>(StringComparer.Ordinal);
            if (selectedPaths != null) foreach (string p in selectedPaths) if (!string.IsNullOrEmpty(p)) selected.Add(p);
            if (selected.Count == 0) throw new InvalidOperationException("请至少勾选一个要安装的文件。");
            string zip = Path.GetFullPath(downloaded.ZipPath);
            string run = Path.GetFullPath(downloaded.RunDir).TrimEnd('\\');
            if (!zip.StartsWith(run + "\\", StringComparison.OrdinalIgnoreCase)) throw new IOException("压缩包不在本次 Release 暂存目录中，已拒绝解压。");
            try
            {
                return SchemeZip.ExtractSelected(zip, extractDir, selected, null, progress);
            }
            catch (Exception ex)
            {
                LogFailure(null, null, null, "解压", ex);
                throw new InvalidOperationException("解压所选文件失败：" + ex.Message + "（详情已写入 " + LogFilePath + "）", ex);
            }
        }

        public static void CleanupRunDirectory(string runDir)
        {
            if (string.IsNullOrEmpty(runDir)) return;
            try
            {
                string staging = Path.GetFullPath(DataStore.StagingDir).TrimEnd('\\');
                string full = Path.GetFullPath(runDir).TrimEnd('\\');
                if (full.Length <= staging.Length + 1) return;
                if (!full.StartsWith(staging + "\\", StringComparison.OrdinalIgnoreCase)) return;
                if (!Path.GetFileName(full).StartsWith("release-", StringComparison.OrdinalIgnoreCase)) return;
                if (Directory.Exists(full)) Directory.Delete(full, true);
            }
            catch (Exception ex) { DataStore.Log("scheme release cleanup failed: " + ex.Message); }
        }

        public static string LogFilePath
        {
            get { return Path.Combine(DataStore.LogsDir, "scheme-release.log"); }
        }

        public static void LogFailure(WorkspaceSourceOption source, RemoteRelease release, RemoteReleaseAsset asset, string stage, Exception ex)
        {
            try
            {
                Directory.CreateDirectory(DataStore.LogsDir);
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "] stage=" + (stage ?? ""));
                if (source != null) sb.AppendLine("source=" + source.Id + " repo=" + source.Host + "/" + source.Repo);
                if (release != null) sb.AppendLine("release=" + release.Tag + " name=" + release.Name);
                if (asset != null) sb.AppendLine("asset=" + asset.Name + " size=" + asset.Size + " url=" + asset.Url);
                sb.AppendLine("error=" + (ex == null ? "" : ex.ToString()));
                DataRetention.RotateLog(LogFilePath);
                File.AppendAllText(LogFilePath, sb.ToString() + Environment.NewLine, new UTF8Encoding(false));
            }
            catch { }
            try { DataStore.Log("scheme release failed (" + (stage ?? "") + "): " + (ex == null ? "" : ex.Message)); } catch { }
        }
    }
}
