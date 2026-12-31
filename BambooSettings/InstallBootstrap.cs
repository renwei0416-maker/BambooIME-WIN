using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace BambooIME
{
    /// <summary>
    /// Installer-only entry point. Opening the settings UI must not release a scheme, re-apply
    /// themes or deploy. Existing installs normally do no data work at all; only a changed
    /// packaged-theme fingerprint starts one theme update transaction.
    /// </summary>
    public static class InstallBootstrap
    {
        public const int NeedsSetupExitCode = 3;
        private const string FingerprintFile = "theme-seed.sha256";
        private const string InstallingFile = "install-in-progress";

        private sealed class ThemeBackup
        {
            public string Destination;
            public string Backup;
            public bool Existed;
        }

        public static ToolResult Run()
        {
            try { return RunCore(); }
            catch (Exception ex)
            {
                return new ToolResult { Ok = false, Error = "安装初始化失败：" + ex.Message };
            }
        }

        public static bool IsUsableProfile(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || id == "." || id == ".." ||
                id.IndexOfAny(new[] { '\\', '/', ':' }) >= 0) return false;
            try
            {
                string dir = Path.Combine(DataStore.Root, id);
                return Directory.Exists(dir) &&
                    Directory.GetFiles(dir, "*.schema.yaml", SearchOption.TopDirectoryOnly).Length > 0;
            }
            catch { return false; }
        }

        private static bool HasUsableProfile()
        {
            try
            {
                if (!Directory.Exists(DataStore.Root)) return false;
                foreach (string dir in Directory.GetDirectories(DataStore.Root))
                {
                    string name = Path.GetFileName(dir);
                    if (name.StartsWith(".") || name.Equals("themes", StringComparison.OrdinalIgnoreCase)) continue;
                    if (IsUsableProfile(name)) return true;
                }
            }
            catch { }
            return false;
        }

        private static ToolResult RunCore()
        {
            string installing = Path.Combine(DataStore.InternalDir, InstallingFile);
            bool recovering = File.Exists(installing);
            bool fresh = !Directory.Exists(DataStore.Root);
            if (!fresh)
            {
                try { fresh = !Directory.EnumerateFileSystemEntries(DataStore.Root).Any(); }
                catch { fresh = false; }
            }
            if (recovering)
            {
                // The previous first-install transaction never committed. The root was empty
                // when that transaction started, so discard only its partial generated tree and retry.
                WizardProFlow.ClearDirectoryContents(DataStore.Root);
                fresh = true;
            }

            if (HasUsableProfile())
            {
                Dictionary<string, object> state = DataStore.LoadState();
                string active = DataStore.GetActiveProfile(state);
                if (!IsUsableProfile(active))
                    return new ToolResult
                    {
                        Ok = false,
                        NeedsSetup = true,
                        Error = "当前方案“" + active + "”不可用，请在设置向导中重新选择或安装方案；未切换到其他方案，也未部署。"
                    };
                string seedHash = SeedThemeFingerprint();
                string applied = ReadFingerprint();
                if (string.IsNullOrEmpty(applied))
                {
                    // Migration baseline for an install made before fingerprinting existed.
                    // Its theme contents are already the user's. Recording the current shipped
                    // fingerprint avoids treating an upgrade as a theme change.
                    if (!Directory.Exists(DataStore.ThemesDir) || !File.Exists(Path.Combine(DataStore.ThemesDir, "Bamboo.yaml")))
                        return new ToolResult { Ok = false, Error = "现有安装缺少内置主题，无法判断是否需要更新；未改动用户数据。" };
                    WriteFingerprint(seedHash);
                    return new ToolResult { Ok = true, Output = "现有安装：记录主题基线，保持程序与数据不变。" };
                }
                if (string.Equals(applied, seedHash, StringComparison.OrdinalIgnoreCase))
                    return new ToolResult { Ok = true, Output = "现有安装：内置主题未变化，无需初始化或部署。" };
                return ApplyThemeUpdate(state, seedHash);
            }

            if (!fresh)
                return new ToolResult
                {
                    Ok = false,
                    NeedsSetup = true,
                    Error = "尚未安装可用的输入方案，请在设置向导中安装 Base 或 Pro 方案；未更改用户数据，也未部署其他方案。"
                };
            return FirstInstall();
        }

        private static ToolResult FirstInstall()
        {
            ToolResult result = new ToolResult();
            Directory.CreateDirectory(DataStore.Root);
            Directory.CreateDirectory(DataStore.InternalDir);
            Directory.CreateDirectory(DataStore.BackupsDir);
            Directory.CreateDirectory(DataStore.LogsDir);
            string installing = Path.Combine(DataStore.InternalDir, InstallingFile);
            File.WriteAllText(installing, "first-install\r\n", new UTF8Encoding(false));
            string target = Path.Combine(DataStore.Root, WanxiangCatalog.BaseId);
            string temp = null;
            List<ThemeBackup> themeBackups = null;
            try
            {
                using (WanxiangSeed seed = WanxiangSeed.Open())
                {
                    temp = Path.Combine(DataStore.StagingDir, "wanxiang-bootstrap-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(temp);
                    WanxiangLocalRenderer.Render(seed, WanxiangCatalog.BaseId, null, temp);
                    DataStore.CopyDirectory(temp, target, false);
                    DataStore.Log("首次安装：已从内置快照生成 " + WanxiangCatalog.BaseId + " " + seed.Index.Version);
                }
                string configError;
                if (!WanxiangPatch.ApplySelection(WanxiangCatalog.BaseId, "wanxiang", false, false, "", WanxiangCatalog.AuxNone, out configError))
                    throw new InvalidOperationException(configError ?? "写入 Base 配置失败。");

                Dictionary<string, object> state = DataStore.DefaultState();
                state["active_profile"] = WanxiangCatalog.BaseId;
                DataStore.SaveState(state);
                string hash = SeedThemeFingerprint();
                themeBackups = CopySeedThemes();
                ToolResult theme = ThemeStudio.Initialize(state);
                if (!theme.Ok) throw new InvalidOperationException(theme.ToMessage());
                WriteFingerprint(hash);
                if (!DataStore.HasRootOverride)
                {
                    RegistryValue.Set("BambooRoot", DataStore.Root);
                    RegistryValue.Set("BambooActiveProfile", WanxiangCatalog.BaseId);
                }
                File.Delete(installing);
                result.Ok = true;
                result.Output = "首次安装：已创建全拼 Base，应用内置主题并完成部署。";
                return result;
            }
            catch (Exception ex)
            {
                try { if (themeBackups != null) RestoreThemeFiles(themeBackups); } catch { }
                result.Ok = false;
                result.Error = "首次安装初始化失败：" + ex.Message;
                return result;
            }
            finally
            {
                try { if (!string.IsNullOrEmpty(temp) && Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
            }
        }

        private static ToolResult ApplyThemeUpdate(Dictionary<string, object> state, string seedHash)
        {
            List<ThemeBackup> backups = null;
            try
            {
                backups = CopySeedThemes();
                ToolResult applied = ThemeStudio.Initialize(state);
                if (!applied.Ok)
                {
                    RestoreThemeFiles(backups);
                    return new ToolResult { Ok = false, Error = "内置主题更新失败（已恢复原主题文件，未更新指纹）：" + applied.ToMessage() };
                }
                WriteFingerprint(seedHash);
                return new ToolResult { Ok = true, Output = "内置主题已更新，配色初始化与部署已完成一次。" };
            }
            catch (Exception ex)
            {
                try { if (backups != null) RestoreThemeFiles(backups); } catch { }
                return new ToolResult { Ok = false, Error = "内置主题更新失败（已恢复原主题文件）：" + ex.Message };
            }
        }

        private static List<ThemeBackup> CopySeedThemes()
        {
            string seed = Path.Combine(DataStore.InstallDir, "seed", "themes");
            if (!Directory.Exists(seed)) throw new DirectoryNotFoundException("安装包缺少 seed/themes：" + seed);
            List<ThemeBackup> backups = new List<ThemeBackup>();
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            try
            {
                foreach (string source in Directory.GetFiles(seed, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    string relative = source.Substring(seed.Length).TrimStart('\\', '/');
                    string destination = Path.Combine(DataStore.ThemesDir, relative);
                    byte[] incoming = File.ReadAllBytes(source);
                    if (File.Exists(destination) && incoming.SequenceEqual(File.ReadAllBytes(destination))) continue;
                    ThemeBackup backup = new ThemeBackup { Destination = destination, Existed = File.Exists(destination) };
                    if (backup.Existed)
                    {
                        backup.Backup = Path.Combine(DataStore.BackupsDir, "themes", "seed-update-" + stamp, relative);
                        Directory.CreateDirectory(Path.GetDirectoryName(backup.Backup));
                        File.Copy(destination, backup.Backup, true);
                    }
                    backups.Add(backup);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    File.WriteAllBytes(destination, incoming);
                }
                try { DataRetention.PruneBackups(DataStore.BackupsDir); } catch { }
            }
            catch
            {
                RestoreThemeFiles(backups);
                throw;
            }
            return backups;
        }

        private static void RestoreThemeFiles(List<ThemeBackup> backups)
        {
            for (int i = backups.Count - 1; i >= 0; i--)
            {
                ThemeBackup item = backups[i];
                if (item.Existed && File.Exists(item.Backup)) File.Copy(item.Backup, item.Destination, true);
                else if (!item.Existed && File.Exists(item.Destination)) File.Delete(item.Destination);
            }
        }

        public static string SeedThemeFingerprint()
        {
            string root = Path.Combine(DataStore.InstallDir, "seed", "themes");
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException("安装包缺少 seed/themes：" + root);
            string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            using (SHA256 sha = SHA256.Create())
            {
                foreach (string file in files)
                {
                    string relative = file.Substring(root.Length).Replace('\\', '/').ToLowerInvariant();
                    byte[] name = Encoding.UTF8.GetBytes(relative + "\0");
                    sha.TransformBlock(name, 0, name.Length, null, 0);
                    byte[] data = File.ReadAllBytes(file);
                    sha.TransformBlock(data, 0, data.Length, null, 0);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                StringBuilder hex = new StringBuilder();
                foreach (byte b in sha.Hash) hex.Append(b.ToString("x2"));
                return hex.ToString();
            }
        }

        private static string ReadFingerprint()
        {
            try
            {
                string path = Path.Combine(DataStore.InternalDir, FingerprintFile);
                return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8).Trim() : null;
            }
            catch { return null; }
        }

        private static void WriteFingerprint(string value)
        {
            Directory.CreateDirectory(DataStore.InternalDir);
            string path = Path.Combine(DataStore.InternalDir, FingerprintFile);
            string temp = path + ".tmp";
            File.WriteAllText(temp, value + "\r\n", new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
    }
}
