using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace BambooIME
{
    /// <summary>输入配置向导中万象 Pro 安装、覆盖或重新部署的结果。</summary>
    public sealed class WizardProOutcome
    {
        public bool Ok;
        public string Stage = "";
        public string Error;
        public string SchemaId = "";
        public bool FilesWritten;
        public bool ConfigWritten;
        public string BackupDir = "";
        public bool ServiceStopped;
    }

    /// <summary>
    /// 输入配置向导的万象 Pro 流程（无界面）：下载/解压到暂存目录 → 覆盖时停止服务、备份、清空 build →
    /// 写入方案包 → 写入托管配置 → 切换当前方案包并部署。外部进程操作与下载/解压可替换，便于隔离验证。
    /// </summary>
    public sealed class WizardProFlow
    {
        public Func<bool> IsServerRunning;
        public Func<ToolResult> StopServer;
        public Action StartServer;
        public Func<ToolResult> Deploy;
        public Func<string, ToolResult> SwitchProfile;
        public Func<WanxiangVariant, string, Action<long, long>, string> Download;
        public Func<string, string, Action<long, long>, string> ExtractZip;
        public Action<string> Status;
        public Action<long, long> Progress;

        public WizardProFlow()
        {
            IsServerRunning = delegate { return RimeBridge.IsServerRunning() || RimeBridge.IsVoiceRunning(); };
            StopServer = RimeBridge.StopInputServices;
            // Restored/redeployed services already have final files on disk. Suppress Rime's
            // automatic maintenance so they cannot launch a second build after our explicit one.
            StartServer = delegate { RimeBridge.StartServer(true); };
            Deploy = RimeBridge.Deploy;
            SwitchProfile = delegate(string profileId) { return RimeBridge.SwitchProfile(profileId); };
            Download = DefaultDownload;
            ExtractZip = DefaultExtract;
        }

        private static string DefaultDownload(WanxiangVariant variant, string destPath, Action<long, long> onProgress)
        {
            string error;
            if (WanxiangCatalog.Download(variant, destPath, onProgress, out error)) return null;
            return error ?? "下载失败";
        }

        private static string DefaultExtract(string zipPath, string destDir, Action<long, long> onProgress)
        {
            string error;
            int count = WanxiangCatalog.ExtractZip(zipPath, destDir, onProgress, out error);
            if (!string.IsNullOrEmpty(error)) return error;
            if (count <= 0) return "压缩包里没有可解压的文件。";
            return null;
        }

        /// <summary>wanxiang-pro 文件夹下已有的 Pro 主方案 id；没有时返回 null。</summary>
        public static string InstalledProSchemaId()
        {
            string dir = Path.Combine(DataStore.Root, WanxiangCatalog.ProId);
            return WanxiangCatalog.DetectProSchemaId(dir);
        }

        /// <summary>判断异常链是否为 Windows 文件正被内存映射（1224 ERROR_USER_MAPPED_FILE）导致的失败。</summary>
        public static bool IsMappedFileError(Exception ex)
        {
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                if (e.HResult == unchecked((int)0x800704C8) || e.HResult == 1224) return true;
                string message = e.Message ?? "";
                if (message.IndexOf("用户映射区域", StringComparison.Ordinal) >= 0) return true;
            }
            return false;
        }

        /// <summary>把文件被映射占用的系统错误转成带下一步建议的提示；普通错误原样返回消息。</summary>
        public static string DescribeFileFailure(Exception ex)
        {
            if (ex == null) return "未知错误";
            if (!IsMappedFileError(ex)) return ex.Message;
            return "文件仍被其他程序占用（Windows 错误 1224：文件正在被内存映射），无法删除或覆盖。请先关闭输入法服务或其他占用该文件的程序，稍后重试。" + ex.Message;
        }

        private void SetStatus(string text)
        {
            if (Status != null) Status(text);
        }

        private void ReportProgress(long got, long total)
        {
            if (Progress != null) Progress(got, total);
        }

        /// <summary>下载（或使用缓存）并解压指定的 Pro 辅助码包。只读取缓存与暂存目录，不改动已安装的方案包。</summary>
        private string PreparePackage(WanxiangVariant variant, WizardProOutcome outcome, out string zipPath, out string tempDir)
        {
            zipPath = null;
            tempDir = null;
            Directory.CreateDirectory(WanxiangCatalog.DefaultCacheDir);
            zipPath = Path.Combine(WanxiangCatalog.DefaultCacheDir, variant.File);
            WanxiangAsset cached = WanxiangCatalog.FindMatchingAsset(zipPath, variant);
            if (cached == null)
            {
                if (File.Exists(zipPath)) File.Delete(zipPath);
                outcome.Stage = "下载方案包";
                SetStatus("正在下载 " + variant.Title + " …");
                string downloadError = Download(variant, zipPath, ReportProgress);
                if (downloadError != null)
                {
                    outcome.Error = "下载失败：" + downloadError;
                    return outcome.Error;
                }
                WanxiangAsset matched = WanxiangCatalog.FindMatchingAsset(zipPath, variant);
                if (matched == null)
                {
                    string mismatch = WanxiangCatalog.MismatchDetails(zipPath, variant);
                    try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
                    outcome.Error = "下载的压缩包未通过 GitHub / CNB 来源校验（" + mismatch + "），已删除。";
                    return outcome.Error;
                }
                DataStore.Log("wanxiang verified " + matched.Host + " " + variant.File + " sha256=" + matched.Sha256);
            }
            else
            {
                DataStore.Log("wanxiang cache hit " + cached.Host + " " + variant.File + " sha256=" + cached.Sha256);
            }

            outcome.Stage = "解压方案包";
            SetStatus("正在解压 " + variant.Title + " …");
            tempDir = Path.Combine(DataStore.StagingDir, "wanxiang-extract-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            string extractError = ExtractZip(zipPath, tempDir, ReportProgress);
            if (extractError != null)
            {
                outcome.Error = "解压失败：" + extractError;
                return outcome.Error;
            }
            if (WanxiangCatalog.DetectProSchemaId(tempDir) == null)
            {
                outcome.Error = "这个压缩包里没有找到 Pro 主方案（*_pro.schema.yaml），已停止安装。";
                return outcome.Error;
            }
            return null;
        }

        /// <summary>
        /// 安装 Pro 方案包。overwrite=false 时不停止输入法服务、不清理 build，直接写入 wanxiang-pro；
        /// overwrite=true 时先停止服务并确认退出，再备份整个 wanxiang-pro、清空 build 目录，然后覆盖。
        /// </summary>
        public WizardProOutcome Install(WanxiangVariant variant, bool shuangpin, string scheme, int aux, bool overwrite)
        {
            WizardProOutcome outcome = new WizardProOutcome { Stage = "准备" };
            if (variant == null)
            {
                outcome.Error = "未选择辅助码包。";
                return outcome;
            }
            if (aux != WanxiangCatalog.AuxDirect && aux != WanxiangCatalog.AuxIndirect)
            {
                outcome.Error = "Pro 方案必须选择直接辅助码或间接辅助码。";
                return outcome;
            }

            string tempDir = null;
            bool wasRunning = false;
            bool serviceStopped = false;
            try
            {
                string zipPath;
                string prepareError = PreparePackage(variant, outcome, out zipPath, out tempDir);
                if (prepareError != null) return outcome;

                string target = Path.Combine(DataStore.Root, WanxiangCatalog.ProId);
                outcome.Stage = "停止输入法服务";
                SetStatus("正在停止输入法服务 …");
                wasRunning = IsServerRunning();
                StopServer();
                if (IsServerRunning())
                {
                    outcome.Error = "无法停止输入法服务（竹韵 WeaselServer 或 BambooVoice 仍在运行），已中止；方案包未改动。请稍后重试。";
                    return outcome;
                }
                serviceStopped = true;
                outcome.ServiceStopped = true;

                if (overwrite)
                {
                    outcome.Stage = "备份方案包";
                    SetStatus("正在备份 wanxiang-pro …");
                    try
                    {
                        outcome.BackupDir = BackupDirectory(target);
                    }
                    catch (Exception ex)
                    {
                        outcome.Error = "备份 wanxiang-pro 失败，已中止（方案包未改动）：" + DescribeFileFailure(ex);
                        return outcome;
                    }

                    outcome.Stage = "清空 build";
                    SetStatus("正在清空 build 编译缓存 …");
                    try
                    {
                        ClearDirectoryContents(Path.Combine(target, "build"));
                    }
                    catch (Exception ex)
                    {
                        outcome.Error = "清空 " + Path.Combine(target, "build") + " 失败，已中止：" + DescribeFileFailure(ex) +
                            " 覆盖前的备份位于 " + outcome.BackupDir + "。";
                        return outcome;
                    }
                }

                outcome.Stage = "写入方案包";
                SetStatus("正在写入方案包 wanxiang-pro …");
                try
                {
                    WanxiangCatalog.MergeCopy(tempDir, target);
                }
                catch (Exception ex)
                {
                    outcome.Error = "写入 wanxiang-pro 失败（可能有文件已部分覆盖），已中止：" + DescribeFileFailure(ex) +
                        (string.IsNullOrEmpty(outcome.BackupDir) ? "" : " 覆盖前的备份位于 " + outcome.BackupDir + "。");
                    return outcome;
                }
                outcome.FilesWritten = true;
                string schemaId = WanxiangCatalog.DetectProSchemaId(target);
                if (schemaId == null)
                {
                    outcome.Error = "安装后没有在 wanxiang-pro 中找到 Pro 主方案。";
                    return outcome;
                }
                outcome.SchemaId = schemaId;

                outcome.Stage = "写入配置";
                SetStatus("正在写入配置 …");
                string err;
                if (!WanxiangPatch.ApplySelection(WanxiangCatalog.ProId, schemaId, true, shuangpin, scheme, aux, out err))
                {
                    outcome.Error = "写入配置失败：" + err;
                    return outcome;
                }
                outcome.ConfigWritten = true;

                outcome.Stage = "部署";
                SetStatus("正在切换到万象 Pro 方案包并重新部署 …");
                ToolResult result;
                bool switched = DataStore.GetActiveProfile(DataStore.LoadState()) != WanxiangCatalog.ProId;
                if (switched)
                    result = SwitchProfile(WanxiangCatalog.ProId);
                else
                    result = Deploy();
                if (!result.Ok)
                {
                    outcome.Error = "部署失败：" + result.ToMessage();
                    return outcome;
                }
                if (!switched)
                {
                    SetStatus("正在启动输入法服务 …");
                    StartServer();
                }
                serviceStopped = false;
                outcome.ServiceStopped = false;

                outcome.Stage = "完成";
                outcome.Ok = true;
                WanxiangUpdates.SaveSelection(WanxiangUpdates.ReadProVersion(target), variant, shuangpin, scheme, aux);
                return outcome;
            }
            catch (Exception ex)
            {
                outcome.Error = DescribeFileFailure(ex);
                return outcome;
            }
            finally
            {
                if (!outcome.Ok && serviceStopped && wasRunning)
                {
                    try { StartServer(); } catch { }
                }
                if (tempDir != null && Directory.Exists(tempDir))
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                }
            }
        }

        /// <summary>不下载、不改动方案包文件：按当前双拼与辅助码重写 wanxiang-pro 的配置并重新部署。</summary>
        public WizardProOutcome Redeploy(bool shuangpin, string scheme, int aux)
        {
            WizardProOutcome outcome = new WizardProOutcome { Stage = "准备" };
            bool wasRunning = false;
            bool serviceStopped = false;
            try
            {
                string target = Path.Combine(DataStore.Root, WanxiangCatalog.ProId);
                string schemaId = WanxiangCatalog.DetectProSchemaId(target);
                if (schemaId == null)
                {
                    outcome.Error = "wanxiang-pro 中找不到 Pro 主方案，无法重新部署。";
                    return outcome;
                }
                outcome.SchemaId = schemaId;

                outcome.Stage = "停止输入法服务";
                SetStatus("正在停止输入法服务 …");
                wasRunning = IsServerRunning();
                StopServer();
                if (IsServerRunning())
                {
                    outcome.Error = "无法停止输入法服务（竹韵 WeaselServer 或 BambooVoice 仍在运行），已中止；方案包未改动。请稍后重试。";
                    return outcome;
                }
                serviceStopped = true;
                outcome.ServiceStopped = true;

                outcome.Stage = "写入配置";
                SetStatus("正在写入配置 …");
                string err;
                if (!WanxiangPatch.ApplySelection(WanxiangCatalog.ProId, schemaId, true, shuangpin, scheme, aux, out err))
                {
                    outcome.Error = "写入配置失败：" + err;
                    return outcome;
                }
                outcome.ConfigWritten = true;

                outcome.Stage = "部署";
                SetStatus("正在切换到万象 Pro 方案包并重新部署 …");
                ToolResult result;
                bool switched = DataStore.GetActiveProfile(DataStore.LoadState()) != WanxiangCatalog.ProId;
                if (switched)
                    result = SwitchProfile(WanxiangCatalog.ProId);
                else
                    result = Deploy();
                if (!result.Ok)
                {
                    outcome.Error = "部署失败：" + result.ToMessage();
                    return outcome;
                }
                if (!switched)
                {
                    SetStatus("正在启动输入法服务 …");
                    StartServer();
                }
                serviceStopped = false;
                outcome.ServiceStopped = false;

                outcome.Stage = "完成";
                outcome.Ok = true;
                return outcome;
            }
            catch (Exception ex)
            {
                outcome.Error = DescribeFileFailure(ex);
                return outcome;
            }
            finally
            {
                if (!outcome.Ok && serviceStopped && wasRunning)
                {
                    try { StartServer(); } catch { }
                }
            }
        }

        /// <summary>把方案包目录（含 custom，排除顶层 build）复制到 .bamboo\backups 下的新目录，并校验每个文件，返回备份路径。</summary>
        public static string BackupDirectory(string sourceDir, string prefix = "wanxiang-pro")
        {
            if (!Directory.Exists(sourceDir)) throw new DirectoryNotFoundException("方案包目录不存在：" + sourceDir);
            if (string.IsNullOrWhiteSpace(prefix)) prefix = "wanxiang-pro";
            Directory.CreateDirectory(DataStore.BackupsDir);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            string dest = Path.Combine(DataStore.BackupsDir, prefix + "-" + stamp);
            int suffix = 2;
            while (Directory.Exists(dest) || File.Exists(dest))
                dest = Path.Combine(DataStore.BackupsDir, prefix + "-" + stamp + "-" + suffix++);
            try
            {
                CopyTree(sourceDir, dest, true);
                SortedDictionary<string, string> sourcePrint = Fingerprint(sourceDir, true);
                SortedDictionary<string, string> backupPrint = Fingerprint(dest);
                if (!SameFingerprint(sourcePrint, backupPrint))
                    throw new IOException("备份后的文件清单、大小或 SHA-256 与源目录不一致。");
            }
            catch
            {
                try { if (Directory.Exists(dest)) Directory.Delete(dest, true); } catch { }
                throw;
            }
            DataStore.Log("wizard backup verified " + sourceDir + " -> " + dest);
            try { DataRetention.PruneBackups(DataStore.BackupsDir); } catch { }
            return dest;
        }

        /// <summary>复制目录树。skipTopBuild 为 true 时跳过顶层 build 目录（自动备份不保存编译产物）。</summary>
        internal static void CopyTree(string sourceDir, string destDir, bool skipTopBuild = false)
        {
            CopyTreeCore(sourceDir, destDir, skipTopBuild, true);
        }

        private static void CopyTreeCore(string sourceDir, string destDir, bool skipTopBuild, bool top)
        {
            DirectoryInfo source = new DirectoryInfo(sourceDir);
            Directory.CreateDirectory(destDir);
            foreach (FileInfo file in source.GetFiles())
            {
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("备份目录含重解析点，无法保证完整复制：" + file.FullName);
                file.CopyTo(Path.Combine(destDir, file.Name), true);
            }
            foreach (DirectoryInfo child in source.GetDirectories())
            {
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("备份目录含重解析点，无法保证完整复制：" + child.FullName);
                if (top && skipTopBuild && string.Equals(child.Name, "build", StringComparison.OrdinalIgnoreCase)) continue;
                CopyTreeCore(child.FullName, Path.Combine(destDir, child.Name), false, false);
            }
        }

        /// <summary>递归记录目录、文件名、长度和 SHA-256；目录被服务占用或正在变化时校验会失败。skipTopBuild 为 true 时排除顶层 build。</summary>
        internal static SortedDictionary<string, string> Fingerprint(string root, bool skipTopBuild = false)
        {
            SortedDictionary<string, string> map = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string full = Path.GetFullPath(root).TrimEnd('\\', '/');
            CollectFingerprint(new DirectoryInfo(full), full, "", map, skipTopBuild, true);
            return map;
        }

        private static void CollectFingerprint(DirectoryInfo dir, string root, string relative, SortedDictionary<string, string> map, bool skipTopBuild, bool top)
        {
            foreach (FileInfo file in dir.GetFiles())
            {
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("目录含重解析点，无法保证完整复制：" + file.FullName);
                string rel = string.IsNullOrEmpty(relative) ? file.Name : Path.Combine(relative, file.Name);
                using (FileStream stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (SHA256 sha = SHA256.Create())
                {
                    map["F:" + rel] = file.Length + ":" + BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                }
            }
            foreach (DirectoryInfo child in dir.GetDirectories())
            {
                if (top && skipTopBuild && string.Equals(child.Name, "build", StringComparison.OrdinalIgnoreCase)) continue;
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("目录含重解析点，无法保证完整复制：" + child.FullName);
                string rel = string.IsNullOrEmpty(relative) ? child.Name : Path.Combine(relative, child.Name);
                map["D:" + rel] = "";
                CollectFingerprint(child, root, rel, map, false, false);
            }
        }

        internal static bool SameFingerprint(SortedDictionary<string, string> left, SortedDictionary<string, string> right)
        {
            if (left == null || right == null || left.Count != right.Count) return false;
            foreach (KeyValuePair<string, string> pair in left)
            {
                string value;
                if (!right.TryGetValue(pair.Key, out value) || !string.Equals(pair.Value, value, StringComparison.Ordinal)) return false;
            }
            return true;
        }

        /// <summary>删除目录下的全部文件与子目录，保留目录本身；只读文件属性在删除前清除。</summary>
        public static int ClearDirectoryContents(string dir)
        {
            if (!Directory.Exists(dir)) return 0;
            int removed = 0;
            foreach (string file in Directory.GetFiles(dir))
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
                removed++;
            }
            foreach (string child in Directory.GetDirectories(dir))
            {
                DirectoryInfo info = new DirectoryInfo(child);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    Directory.Delete(child, false);
                    removed++;
                    continue;
                }
                ClearReadOnly(info);
                Directory.Delete(child, true);
                removed++;
            }
            return removed;
        }

        private static void ClearReadOnly(DirectoryInfo dir)
        {
            try
            {
                FileAttributes directoryAttributes = dir.Attributes;
                if ((directoryAttributes & FileAttributes.ReadOnly) != 0)
                    dir.Attributes = directoryAttributes & ~FileAttributes.ReadOnly;
            }
            catch { }
            foreach (FileInfo file in dir.GetFiles())
            {
                try
                {
                    FileAttributes attributes = file.Attributes;
                    if ((attributes & FileAttributes.ReadOnly) != 0) file.Attributes = attributes & ~FileAttributes.ReadOnly;
                }
                catch { }
            }
            foreach (DirectoryInfo child in dir.GetDirectories()) ClearReadOnly(child);
        }
    }
}
