using System;
using System.Collections.Generic;
using System.IO;

namespace BambooIME
{
    /// <summary>输入配置向导内置形码方案包的目录项。</summary>
    public sealed class BuiltInShapeScheme
    {
        public string Key;
        public string Group;
        public string Title;
        public string ArchiveFileName;
        public string ProfileId;
        public string SchemaId;
        public string Description;
    }

    /// <summary>五笔 86 版、五笔 98 版与郑码的内置方案包目录。</summary>
    public static class BuiltInShapeCatalog
    {
        public const string GroupWubi = "wubi";
        public const string GroupZhengma = "zhengma";

        public static readonly BuiltInShapeScheme[] All = new BuiltInShapeScheme[]
        {
            new BuiltInShapeScheme
            {
                Key = "wubi86", Group = GroupWubi, Title = "86版五笔",
                ArchiveFileName = "rime-wubi-master.zip", ProfileId = "rime-wubi-master", SchemaId = "wubi86",
                Description = "五笔字型 86 版，主方案 wubi86。"
            },
            new BuiltInShapeScheme
            {
                Key = "wubi98", Group = GroupWubi, Title = "98版五笔",
                ArchiveFileName = "rime-wubi98-master.zip", ProfileId = "rime-wubi98-master", SchemaId = "wubi98",
                Description = "五笔字型 98 版，主方案 wubi98。"
            },
            new BuiltInShapeScheme
            {
                Key = "zhengma", Group = GroupZhengma, Title = "郑码",
                ArchiveFileName = "rime-zhengma-master.zip", ProfileId = "rime-zhengma-master", SchemaId = "zhengma",
                Description = "郑码，主方案 zhengma。"
            }
        };

        public static BuiltInShapeScheme Find(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            foreach (BuiltInShapeScheme scheme in All)
                if (string.Equals(scheme.Key, key, StringComparison.Ordinal)) return scheme;
            return null;
        }

        public static List<BuiltInShapeScheme> ForGroup(string group)
        {
            List<BuiltInShapeScheme> result = new List<BuiltInShapeScheme>();
            foreach (BuiltInShapeScheme scheme in All)
                if (string.Equals(scheme.Group, group, StringComparison.Ordinal)) result.Add(scheme);
            return result;
        }
    }

    /// <summary>输入配置向导内置形码方案包的安装、覆盖或重新部署结果。</summary>
    public sealed class BuiltInShapeOutcome
    {
        public bool Ok;
        public string Stage = "";
        public string Error;
        public BuiltInShapeScheme Scheme;
        public string ProfileId = "";
        public string SchemaId = "";
        public string PackageDir = "";
        public string BackupDir = "";
        public bool FilesWritten;
        public bool ConfigWritten;
        public bool ServiceStopped;
        public bool UsedExisting;
        public bool Reinstalled;
        public bool Restored;
    }

    /// <summary>
    /// 输入配置向导的五笔与郑码内置方案包流程（无界面）：校验内置压缩包 → 解压到暂存目录 →
    /// 首次安装直接写入方案包目录；覆盖安装先停止并确认输入法服务退出，再备份整个方案包目录、
    /// 清空 build 后写入；随后写入启用配置、设为当前方案并切换或部署。
    /// </summary>
    public sealed class BuiltInShapeFlow
    {
        public Func<bool> IsServerRunning;
        public Func<ToolResult> StopServer;
        public Action StartServer;
        public Func<ToolResult> Deploy;
        public Func<string, ToolResult> SwitchProfile;
        public Action<string> Status;
        public Action<long, long> Progress;
        public string ArchiveDir;

        public BuiltInShapeFlow()
        {
            IsServerRunning = RimeBridge.IsServerRunning;
            StopServer = RimeBridge.StopServer;
            StartServer = delegate { RimeBridge.StartServer(true); };
            Deploy = RimeBridge.Deploy;
            SwitchProfile = delegate(string profileId) { return RimeBridge.SwitchProfile(profileId); };
            ArchiveDir = Path.Combine(DataStore.InstallDir, "seed", "input");
        }

        /// <summary>安装目录中某内置方案包压缩包的路径。</summary>
        public static string DefaultArchivePath(BuiltInShapeScheme scheme)
        {
            if (scheme == null) return "";
            return Path.Combine(DataStore.InstallDir, "seed", "input", scheme.ArchiveFileName);
        }

        /// <summary>数据根目录中是否已有同名方案包文件夹。</summary>
        public static bool PackageExists(BuiltInShapeScheme scheme)
        {
            if (scheme == null) return false;
            return Directory.Exists(Path.Combine(DataStore.Root, scheme.ProfileId));
        }

        private void SetStatus(string text)
        {
            if (Status != null) Status(text);
        }

        private void SetStage(BuiltInShapeOutcome outcome, string stage, string status)
        {
            outcome.Stage = stage;
            SetStatus(status);
        }

        private void ReportProgress(long got, long total)
        {
            if (Progress != null) Progress(got, total);
        }

        private BuiltInShapeOutcome Begin(BuiltInShapeScheme scheme)
        {
            BuiltInShapeOutcome outcome = new BuiltInShapeOutcome { Stage = "准备", Scheme = scheme };
            if (scheme != null)
            {
                outcome.ProfileId = scheme.ProfileId;
                outcome.SchemaId = scheme.SchemaId;
                outcome.PackageDir = Path.Combine(DataStore.Root, scheme.ProfileId);
            }
            return outcome;
        }

        /// <summary>
        /// 从安装目录的 seed\input 解压并安装内置方案包。overwriteExisting=false 时目标文件夹已存在
        /// 则不改动文件并返回错误；overwriteExisting=true 时先停止并确认服务退出，再备份、清空 build 并写入。
        /// </summary>
        public BuiltInShapeOutcome Install(BuiltInShapeScheme scheme, bool overwriteExisting)
        {
            BuiltInShapeOutcome outcome = Begin(scheme);
            if (scheme == null)
            {
                outcome.Error = "未选择要安装的方案包。";
                return outcome;
            }

            string zipPath = Path.Combine(ArchiveDir, scheme.ArchiveFileName);
            if (!File.Exists(zipPath))
            {
                outcome.Error = "安装目录缺少内置方案包：" + zipPath + "。请重新安装 BambooIME 后重试。";
                return outcome;
            }

            string target = outcome.PackageDir;
            bool exists = Directory.Exists(target);
            if (exists && !overwriteExisting)
            {
                outcome.Error = "方案包 " + scheme.ProfileId + " 已存在。请选择“使用现有方案包并重新部署”或“备份后重新安装/覆盖”。";
                return outcome;
            }
            outcome.Reinstalled = exists;

            string tempDir = null;
            bool wasRunning = false;
            bool serviceStopped = false;
            bool modified = false;
            try
            {
                SetStage(outcome, "解压方案包", "正在解压 " + scheme.Title + " …");
                tempDir = NewStagingDir(scheme.ProfileId);
                string extractError;
                int count = WanxiangCatalog.ExtractZip(zipPath, tempDir, ReportProgress, out extractError);
                if (!string.IsNullOrEmpty(extractError) || count <= 0)
                {
                    outcome.Error = "解压方案包失败：" + (string.IsNullOrEmpty(extractError) ? "压缩包里没有可解压的文件。" : extractError);
                    return outcome;
                }
                if (!YamlStore.SchemaExists(tempDir, scheme.SchemaId))
                {
                    outcome.Error = "内置压缩包不完整：未找到 " + scheme.SchemaId + ".schema.yaml。";
                    return outcome;
                }

                SetStage(outcome, "停止输入法服务", "正在停止输入法服务 …");
                wasRunning = IsServerRunning();
                StopServer();
                if (IsServerRunning())
                {
                    outcome.Error = "无法停止输入法服务（WeaselServer 仍在运行），已中止；方案包未改动。请先退出输入法服务或关闭占用该目录的程序，稍后重试。";
                    return outcome;
                }
                serviceStopped = true;
                outcome.ServiceStopped = true;

                if (exists)
                {
                    SetStage(outcome, "备份方案包", "正在备份 " + scheme.ProfileId + " …");
                    try
                    {
                        outcome.BackupDir = BackupDirectory(target, scheme.ProfileId);
                    }
                    catch (Exception ex)
                    {
                        outcome.Error = "备份 " + scheme.ProfileId + " 失败，已中止（方案包未改动）：" + WizardProFlow.DescribeFileFailure(ex);
                        return outcome;
                    }
                    modified = true;

                    SetStage(outcome, "清空 build", "正在清空 build 编译缓存 …");
                    try
                    {
                        WizardProFlow.ClearDirectoryContents(Path.Combine(target, "build"));
                    }
                    catch (Exception ex)
                    {
                        outcome.Error = "清空 " + Path.Combine(target, "build") + " 失败，已中止：" + WizardProFlow.DescribeFileFailure(ex) +
                            " 覆盖前的备份位于 " + outcome.BackupDir + "。";
                        return outcome;
                    }
                }

                SetStage(outcome, "写入方案包", "正在写入方案包 " + scheme.ProfileId + " …");
                try
                {
                    WanxiangCatalog.MergeCopy(tempDir, target);
                }
                catch (Exception ex)
                {
                    outcome.Error = "写入 " + scheme.ProfileId + " 失败（可能有文件已部分覆盖），已中止：" + WizardProFlow.DescribeFileFailure(ex) +
                        (string.IsNullOrEmpty(outcome.BackupDir) ? "" : " 覆盖前的备份位于 " + outcome.BackupDir + "。");
                    return outcome;
                }
                outcome.FilesWritten = true;

                BuiltInShapeOutcome applied = ApplyAndDeploy(scheme, outcome);
                if (applied.Ok && applied.ServiceStopped)
                {
                    SetStage(outcome, "启动输入法服务", "正在启动输入法服务 …");
                    StartServer();
                    serviceStopped = false;
                    outcome.ServiceStopped = false;
                }
                // 覆盖部署成功：临时备份不再保留；清理失败时保留备份路径并在完成页如实显示。
                if (applied.Ok && modified && TryDeleteBackup(outcome)) outcome.BackupDir = "";
                return applied;
            }
            catch (Exception ex)
            {
                outcome.Error = WizardProFlow.DescribeFileFailure(ex);
                return outcome;
            }
            finally
            {
                // 覆盖部署中途失败：先用覆盖前的备份恢复方案包（恢复后备份本身保留，供用户核对）。
                if (!outcome.Ok && modified && !string.IsNullOrEmpty(outcome.BackupDir))
                {
                    try
                    {
                        RestoreBackup(outcome.BackupDir, target);
                        outcome.Restored = true;
                    }
                    catch (Exception restoreError)
                    {
                        outcome.Error += "\r\n自动恢复也未能完成：" + WizardProFlow.DescribeFileFailure(restoreError) +
                            "\r\n覆盖前的备份仍在：" + outcome.BackupDir;
                    }
                }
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

        /// <summary>不分发内置压缩包、不改动方案包文件；使用已有方案包写入启用配置并重新部署。</summary>
        public BuiltInShapeOutcome RedeployExisting(BuiltInShapeScheme scheme)
        {
            BuiltInShapeOutcome outcome = Begin(scheme);
            if (scheme == null)
            {
                outcome.Error = "未选择要重新部署的方案包。";
                return outcome;
            }
            bool wasRunning = false;
            bool serviceStopped = false;
            try
            {
                if (!Directory.Exists(outcome.PackageDir))
                {
                    outcome.Error = "数据目录中不存在方案包：" + outcome.PackageDir + "。";
                    return outcome;
                }
                if (!YamlStore.SchemaExists(outcome.PackageDir, scheme.SchemaId))
                {
                    outcome.Error = "方案包 " + scheme.ProfileId + " 中没有找到 " + scheme.SchemaId + ".schema.yaml，无法使用现有方案包；请选择“备份后重新安装/覆盖”。";
                    return outcome;
                }
                outcome.UsedExisting = true;

                SetStage(outcome, "停止输入法服务", "正在停止输入法服务 …");
                wasRunning = IsServerRunning();
                StopServer();
                if (IsServerRunning())
                {
                    outcome.Error = "无法停止输入法服务（WeaselServer 仍在运行），已中止重新部署；方案包未改动。";
                    return outcome;
                }
                serviceStopped = true;
                outcome.ServiceStopped = true;

                BuiltInShapeOutcome applied = ApplyAndDeploy(scheme, outcome);
                if (applied.Ok && applied.ServiceStopped)
                {
                    SetStage(outcome, "启动输入法服务", "正在启动输入法服务 …");
                    StartServer();
                    serviceStopped = false;
                    outcome.ServiceStopped = false;
                }
                return applied;
            }
            catch (Exception ex)
            {
                outcome.Error = WizardProFlow.DescribeFileFailure(ex);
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

        /// <summary>用覆盖前的备份恢复方案包目录（先清空目标，再复制并比对指纹）；成功后备份目录本身保留。</summary>
        private static void RestoreBackup(string backupDir, string target)
        {
            if (string.IsNullOrEmpty(backupDir) || !Directory.Exists(backupDir))
                throw new IOException("备份目录不存在，无法恢复。");
            if (Directory.Exists(target))
            {
                WizardProFlow.ClearDirectoryContents(target);
                if (Directory.Exists(target)) Directory.Delete(target, false);
            }
            WizardProFlow.CopyTree(backupDir, target);
            SortedDictionary<string, string> expected = WizardProFlow.Fingerprint(backupDir);
            SortedDictionary<string, string> actual = WizardProFlow.Fingerprint(target);
            if (!WizardProFlow.SameFingerprint(expected, actual))
                throw new IOException("恢复后的方案目录与备份指纹不一致。");
        }

        /// <summary>删除覆盖前的临时备份目录；成功返回 true。目录不存在也视为已清理。</summary>
        private static bool TryDeleteBackup(BuiltInShapeOutcome outcome)
        {
            try
            {
                if (string.IsNullOrEmpty(outcome.BackupDir) || !Directory.Exists(outcome.BackupDir)) return true;
                WizardProFlow.ClearDirectoryContents(outcome.BackupDir);
                if (Directory.Exists(outcome.BackupDir)) Directory.Delete(outcome.BackupDir, false);
                return !Directory.Exists(outcome.BackupDir);
            }
            catch { return false; }
        }

        private BuiltInShapeOutcome ApplyAndDeploy(BuiltInShapeScheme scheme, BuiltInShapeOutcome outcome)
        {
            string target = outcome.PackageDir;
            SetStage(outcome, "写入配置", "正在启用 " + scheme.Title + " 并设为当前方案 …");
            try
            {
                YamlStore.WriteEnabledSchemaIds(target, new List<string> { scheme.SchemaId },
                    "由 BambooIME 输入配置向导写入：当前启用的输入方案");
                YamlStore.SetPreviousSchema(target, scheme.SchemaId);
            }
            catch (Exception ex)
            {
                outcome.Error = "写入配置失败：" + WizardProFlow.DescribeFileFailure(ex);
                return outcome;
            }
            if (!YamlStore.SchemaExists(target, scheme.SchemaId) || YamlStore.CurrentSchemaId(target) != scheme.SchemaId)
            {
                outcome.Error = "写入配置后未能将 " + scheme.SchemaId + " 设为当前方案。";
                return outcome;
            }
            outcome.ConfigWritten = true;

            SetStage(outcome, "部署", "正在切换到 " + scheme.Title + " 方案包并重新部署 …");
            ToolResult result;
            string active = DataStore.GetActiveProfile(DataStore.LoadState());
            if (string.Equals(active, scheme.ProfileId, StringComparison.Ordinal))
                result = Deploy();
            else
                result = SwitchProfile(scheme.ProfileId);
            if (result.Ok && !string.Equals(active, scheme.ProfileId, StringComparison.Ordinal))
                outcome.ServiceStopped = false;
            if (!result.Ok)
            {
                outcome.Error = "部署失败：" + result.ToMessage();
                return outcome;
            }

            outcome.Stage = "完成";
            outcome.Ok = true;
            return outcome;
        }

        private static string NewStagingDir(string profileId)
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            string dest = Path.Combine(DataStore.StagingDir, "shape-" + profileId + "-" + stamp);
            int suffix = 2;
            while (Directory.Exists(dest) || File.Exists(dest))
                dest = Path.Combine(DataStore.StagingDir, "shape-" + profileId + "-" + stamp + "-" + suffix++);
            Directory.CreateDirectory(dest);
            return dest;
        }

        /// <summary>把方案包目录（含 custom，排除顶层 build）复制到 .bamboo\backups 下的新目录，返回备份路径。</summary>
        public static string BackupDirectory(string sourceDir, string prefix)
        {
            if (!Directory.Exists(sourceDir)) throw new DirectoryNotFoundException("方案包目录不存在：" + sourceDir);
            if (string.IsNullOrEmpty(prefix)) prefix = "scheme";
            Directory.CreateDirectory(DataStore.BackupsDir);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            string dest = Path.Combine(DataStore.BackupsDir, prefix + "-" + stamp);
            int suffix = 2;
            while (Directory.Exists(dest) || File.Exists(dest))
                dest = Path.Combine(DataStore.BackupsDir, prefix + "-" + stamp + "-" + suffix++);
            try
            {
                CopyTree(sourceDir, dest, true);
            }
            catch
            {
                try { if (Directory.Exists(dest)) Directory.Delete(dest, true); } catch { }
                throw;
            }
            DataStore.Log("built-in scheme backup " + sourceDir + " -> " + dest);
            try { DataRetention.PruneBackups(DataStore.BackupsDir); } catch { }
            return dest;
        }

        private static void CopyTree(string sourceDir, string destDir, bool skipTopBuild = false, bool top = true)
        {
            DirectoryInfo source = new DirectoryInfo(sourceDir);
            Directory.CreateDirectory(destDir);
            foreach (FileInfo file in source.GetFiles())
            {
                file.CopyTo(Path.Combine(destDir, file.Name), true);
            }
            foreach (DirectoryInfo child in source.GetDirectories())
            {
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (top && skipTopBuild && string.Equals(child.Name, "build", StringComparison.OrdinalIgnoreCase)) continue;
                CopyTree(child.FullName, Path.Combine(destDir, child.Name), skipTopBuild, false);
            }
        }
    }
}
