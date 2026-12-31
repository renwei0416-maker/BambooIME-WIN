using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace BambooIME
{
    /// <summary>当前万象方案包与内置版本之间可用的更新信息。</summary>
    public sealed class WanxiangUpdateInfo
    {
        public string ProfileId;
        public string InstalledVersion;
        public string AvailableVersion;
        public bool IsPro;
    }

    /// <summary>记住用户上次确认的万象 Pro 包与输入方式，仅用于下次更新的初始选择。</summary>
    public sealed class WanxiangSelection
    {
        public string Version = "";
        public string VariantFile = "";
        public bool Shuangpin;
        public string Scheme = "";
        public int Aux = WanxiangCatalog.AuxNone;
    }

    public static class WanxiangUpdates
    {
        public const string SelectionFileName = "wanxiang-selection.json";

        /// <summary>比较点分数字版本；缺少或无效的版本返回 null，不显示更新提醒。</summary>
        public static int? CompareVersions(string installed, string available)
        {
            int[] left = ParseVersion(installed);
            int[] right = ParseVersion(available);
            if (left == null || right == null) return null;
            int count = Math.Max(left.Length, right.Length);
            for (int i = 0; i < count; i++)
            {
                int a = i < left.Length ? left[i] : 0;
                int b = i < right.Length ? right[i] : 0;
                if (a != b) return a < b ? -1 : 1;
            }
            return 0;
        }

        private static int[] ParseVersion(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string value = text.Trim().TrimStart('v', 'V');
            string[] parts = value.Split('.');
            if (parts.Length == 0) return null;
            int[] result = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!int.TryParse(parts[i], out result[i]) || result[i] < 0) return null;
            }
            return result;
        }

        public static string ReadBaseVersion(string profileDir)
        {
            try
            {
                string manifest = Path.Combine(profileDir, "bamboo-package.json");
                if (!File.Exists(manifest)) return "";
                Dictionary<string, object> data = JsonUtil.Parse(File.ReadAllText(manifest, Encoding.UTF8));
                return JsonUtil.Str(data, "version", "").Trim().TrimStart('v', 'V');
            }
            catch { return ""; }
        }

        public static string ReadProVersion(string profileDir)
        {
            try
            {
                string file = Path.Combine(profileDir, "version.txt");
                if (!File.Exists(file)) return "";
                string value = File.ReadAllText(file, Encoding.UTF8).Trim();
                int newline = value.IndexOfAny(new[] { '\r', '\n' });
                if (newline >= 0) value = value.Substring(0, newline).Trim();
                return value.TrimStart('v', 'V');
            }
            catch { return ""; }
        }

        /// <summary>只读检查已安装目录；base 对比安装包内置 seed，Pro 对比目录版本与当前目录版本。</summary>
        public static WanxiangUpdateInfo Check(string profileId, string profileDir, string bundledBaseDir)
        {
            if (profileId == WanxiangCatalog.BaseId)
            {
                string installed = ReadBaseVersion(profileDir);
                string available = ReadBaseVersion(bundledBaseDir);
                int? order = CompareVersions(installed, available);
                if (!order.HasValue || order.Value >= 0) return null;
                return new WanxiangUpdateInfo
                {
                    ProfileId = profileId, InstalledVersion = installed, AvailableVersion = available, IsPro = false
                };
            }
            if (profileId == WanxiangCatalog.ProId)
            {
                string installed = ReadProVersion(profileDir);
                string available = WanxiangCatalog.Tag.Trim().TrimStart('v', 'V');
                int? order = CompareVersions(installed, available);
                if (!order.HasValue || order.Value >= 0) return null;
                return new WanxiangUpdateInfo
                {
                    ProfileId = profileId, InstalledVersion = installed, AvailableVersion = available, IsPro = true
                };
            }
            return null;
        }

        public static WanxiangSelection LoadSelection()
        {
            try
            {
                string file = Path.Combine(DataStore.InternalDir, SelectionFileName);
                if (!File.Exists(file)) return null;
                Dictionary<string, object> data = JsonUtil.Parse(File.ReadAllText(file, Encoding.UTF8));
                WanxiangSelection selection = new WanxiangSelection
                {
                    Version = JsonUtil.Str(data, "version", ""),
                    VariantFile = JsonUtil.Str(data, "variant_file", ""),
                    Scheme = JsonUtil.Str(data, "scheme", ""),
                    Aux = JsonUtil.Int(data, "aux", WanxiangCatalog.AuxNone)
                };
                object shuangpin;
                if (data.TryGetValue("shuangpin", out shuangpin)) selection.Shuangpin = shuangpin is bool && (bool)shuangpin;
                return string.IsNullOrEmpty(selection.VariantFile) ? null : selection;
            }
            catch { return null; }
        }

        public static void SaveSelection(string version, WanxiangVariant variant, bool shuangpin, string scheme, int aux)
        {
            if (variant == null) return;
            try
            {
                Directory.CreateDirectory(DataStore.InternalDir);
                Dictionary<string, object> data = new Dictionary<string, object>();
                data["schema"] = 1;
                data["version"] = version ?? "";
                data["variant_file"] = variant.File;
                data["shuangpin"] = shuangpin;
                data["scheme"] = scheme ?? "";
                data["aux"] = aux;
                File.WriteAllText(Path.Combine(DataStore.InternalDir, SelectionFileName), JsonUtil.SerializePretty(data), new UTF8Encoding(false));
            }
            catch (Exception ex) { DataStore.Log("save wanxiang selection failed: " + ex.Message); }
        }
    }

    public sealed class WanxiangBaseOutcome
    {
        public bool Ok;
        public string Stage = "";
        public string Error = "";
        public string BackupDir = "";
        public bool FilesWritten;
        public bool Restored;
    }

    /// <summary>
    /// 内置 base 的离线升级：先把安装包 seed 复制到暂存并校验，再停止本机服务、完整备份并校验、
    /// 只替换内置文件，最后重启并部署。用户 custom、词库与 build 之外的私有数据不覆盖。
    /// 进程操作可替换，便于在隔离目录做故障注入测试。
    /// </summary>
    public sealed class WanxiangBaseUpdateFlow
    {
        public Func<bool> IsServiceRunning;
        public Func<ToolResult> StopService;
        public Action StartService;
        public Func<ToolResult> Deploy;
        public Action<string> Status;

        public WanxiangBaseUpdateFlow()
        {
            IsServiceRunning = delegate { return RimeBridge.IsServerRunning() || RimeBridge.IsVoiceRunning(); };
            StopService = RimeBridge.StopInputServices;
            StartService = RimeBridge.StartServer;
            Deploy = RimeBridge.Deploy;
        }

        private void SetStatus(string text)
        {
            if (Status != null) Status(text);
        }

        public static bool IsUserOwned(string relativePath)
        {
            string rel = (relativePath ?? "").Replace('\\', '/').TrimStart('/');
            if (rel.StartsWith("custom/", StringComparison.OrdinalIgnoreCase)) return true;
            if (rel.EndsWith(".custom.yaml", StringComparison.OrdinalIgnoreCase) ||
                rel.EndsWith(".custom.yml", StringComparison.OrdinalIgnoreCase)) return true;
            return string.Equals(rel, "user.yaml", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>仅复制内置文件；已存在的用户 custom 不覆盖。返回实际写入的文件数。</summary>
        private static int MergeBuiltIn(string stagedDir, string targetDir)
        {
            Directory.CreateDirectory(targetDir);
            string root = Path.GetFullPath(stagedDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            foreach (string dir in Directory.GetDirectories(stagedDir, "*", SearchOption.AllDirectories))
            {
                string rel = dir.Substring(root.Length - 1).TrimStart('\\', '/');
                if (rel.Equals("build", StringComparison.OrdinalIgnoreCase) ||
                    rel.StartsWith("build" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.Combine(targetDir, rel));
            }
            int written = 0;
            foreach (string file in Directory.GetFiles(stagedDir, "*", SearchOption.AllDirectories))
            {
                string rel = file.Substring(root.Length - 1).TrimStart('\\', '/');
                if (rel.Equals("build", StringComparison.OrdinalIgnoreCase) ||
                    rel.StartsWith("build" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                string dest = Path.Combine(targetDir, rel);
                if (IsUserOwned(rel) && File.Exists(dest)) continue;
                string parent = Path.GetDirectoryName(dest);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                File.Copy(file, dest, true);
                written++;
            }
            return written;
        }

        private static bool TryRestore(string backupDir, string targetDir)
        {
            try
            {
                WizardProFlow.ClearDirectoryContents(targetDir);
                WizardProFlow.CopyTree(backupDir, targetDir);
                SortedDictionary<string, string> before = WizardProFlow.Fingerprint(backupDir);
                SortedDictionary<string, string> after = WizardProFlow.Fingerprint(targetDir);
                if (!WizardProFlow.SameFingerprint(before, after)) return false;
                DataStore.Log("wanxiang-base rollback verified from " + backupDir);
                return true;
            }
            catch (Exception ex)
            {
                DataStore.Log("wanxiang-base rollback failed: " + ex);
                return false;
            }
        }

        public WanxiangBaseOutcome Update(string bundledBaseDir)
        {
            WanxiangBaseOutcome outcome = new WanxiangBaseOutcome { Stage = "检查内置包" };
            string target = Path.Combine(DataStore.Root, WanxiangCatalog.BaseId);
            string stage = Path.Combine(DataStore.StagingDir, "wanxiang-base-update-" + Guid.NewGuid().ToString("N"));
            bool wasRunning = false;
            bool stopped = false;
            try
            {
                string available = WanxiangUpdates.ReadBaseVersion(bundledBaseDir);
                string installed = WanxiangUpdates.ReadBaseVersion(target);
                int? order = WanxiangUpdates.CompareVersions(installed, available);
                if (!order.HasValue || order.Value >= 0)
                {
                    outcome.Error = "内置 base 方案包没有比当前安装版本更新的版本，已中止；现有方案未改动。";
                    return outcome;
                }
                if (!Directory.Exists(target) ||
                    Directory.GetFiles(bundledBaseDir, "*.schema.yaml", SearchOption.TopDirectoryOnly).Length == 0 ||
                    Directory.GetFiles(bundledBaseDir, "*.dict.yaml", SearchOption.TopDirectoryOnly).Length == 0)
                {
                    outcome.Error = "内置 base 方案包缺少方案或词库，已中止；现有方案未改动。";
                    return outcome;
                }

                outcome.Stage = "复制并校验内置包";
                SetStatus("正在隔离复制并校验内置 v" + available + " …");
                Directory.CreateDirectory(DataStore.StagingDir);
                WizardProFlow.CopyTree(bundledBaseDir, stage);
                SortedDictionary<string, string> bundled = WizardProFlow.Fingerprint(bundledBaseDir);
                SortedDictionary<string, string> staged = WizardProFlow.Fingerprint(stage);
                if (!WizardProFlow.SameFingerprint(bundled, staged))
                {
                    outcome.Error = "安装包内置的 base 备份副本与源文件不一致，已中止；现有方案未改动。";
                    return outcome;
                }
                outcome.Stage = "准备扩展词库";
                string extraError;
                if (!WanxiangExtras.EnsureEnabledCached(DataStore.Root, WanxiangCatalog.BaseId, out extraError, null))
                {
                    outcome.Error = extraError + " 已中止；现有方案未改动。";
                    return outcome;
                }

                wasRunning = IsServiceRunning();
                if (wasRunning)
                {
                    outcome.Stage = "停止输入法服务";
                    SetStatus("正在停止竹韵输入法服务，原版 Rime 服务不会改动 …");
                    StopService();
                    if (IsServiceRunning())
                    {
                        outcome.Error = "无法确认竹韵 WeaselServer 与 BambooVoice 已退出，已中止；现有方案未改动。请稍后重试。";
                        return outcome;
                    }
                    stopped = true;
                }

                outcome.Stage = "完整备份并校验";
                SetStatus("正在完整备份 wanxiang-base 并校验每个文件 …");
                try
                {
                    outcome.BackupDir = WizardProFlow.BackupDirectory(target, WanxiangCatalog.BaseId);
                }
                catch (Exception ex)
                {
                    outcome.Error = "备份 wanxiang-base 或校验备份失败，已中止；现有方案未改动：" + WizardProFlow.DescribeFileFailure(ex);
                    return outcome;
                }

                outcome.Stage = "替换内置文件";
                SetStatus("正在更新内置方案文件，保留 custom、用户词库与个人配置 …");
                try
                {
                    WizardProFlow.ClearDirectoryContents(Path.Combine(target, "build"));
                    MergeBuiltIn(stage, target);
                    string extraWarning;
                    if (!WanxiangExtras.ApplyEnabledToTarget(DataStore.Root, WanxiangCatalog.BaseId, "", target,
                        null, out extraError, out extraWarning))
                        throw new IOException("启用扩展词库失败：" + extraError);
                    string copied = WanxiangUpdates.ReadBaseVersion(target);
                    if (WanxiangUpdates.CompareVersions(copied, available) != 0)
                        throw new IOException("写入后的方案包版本与内置包不一致。");
                }
                catch (Exception ex)
                {
                    string first = WizardProFlow.DescribeFileFailure(ex);
                    outcome.Error = "写入 wanxiang-base 失败：" + first;
                    if (!string.IsNullOrEmpty(outcome.BackupDir))
                    {
                        outcome.Restored = TryRestore(outcome.BackupDir, target);
                        outcome.Error += outcome.Restored
                            ? " 已从覆盖前备份恢复原方案包。"
                            : " 自动恢复失败，请保留并使用备份：" + outcome.BackupDir;
                    }
                    return outcome;
                }
                outcome.FilesWritten = true;

                if (stopped)
                {
                    outcome.Stage = "启动输入法服务";
                    SetStatus("正在重新启动竹韵输入法服务 …");
                    StartService();
                    Thread.Sleep(1400);
                    stopped = false;
                }

                outcome.Stage = "重新部署";
                SetStatus("正在重新部署万象基础版 …");
                ToolResult deploy = Deploy();
                if (!deploy.Ok)
                {
                    outcome.Error = "部署失败：" + deploy.ToMessage();
                    if (IsServiceRunning())
                    {
                        StopService();
                    }
                    if (!string.IsNullOrEmpty(outcome.BackupDir))
                    {
                        outcome.Restored = TryRestore(outcome.BackupDir, target);
                        outcome.Error += outcome.Restored
                            ? " 已自动恢复更新前的方案包和配置，请稍后重试部署。"
                            : " 自动恢复失败，请使用备份：" + outcome.BackupDir;
                    }
                    return outcome;
                }

                DataStore.Log("wanxiang-base updated " + installed + " -> " + available + " backup=" + outcome.BackupDir);
                outcome.Stage = "完成";
                outcome.Ok = true;
                return outcome;
            }
            catch (Exception ex)
            {
                outcome.Error = WizardProFlow.DescribeFileFailure(ex);
                return outcome;
            }
            finally
            {
                try
                {
                    if (!outcome.Ok && wasRunning && !IsServiceRunning())
                    {
                        StartService();
                    }
                }
                catch { }
                try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch { }
            }
        }
    }
}
