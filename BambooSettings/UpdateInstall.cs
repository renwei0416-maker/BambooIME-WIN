using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>Cache and helper locations. These never live inside the user data root.</summary>
    public static class UpdatePaths
    {
        public const string HelperFileName = "BambooUpdateHelper.exe";

        public static string LocalRoot
        {
            get
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(local))
                    local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Local");
                return Path.Combine(local, "BambooIME");
            }
        }

        public static string UpdatesRoot { get { return Path.Combine(LocalRoot, "updates"); } }
        public static string DownloadsDir { get { return Path.Combine(UpdatesRoot, "downloads"); } }
        public static string HelperPath { get { return Path.Combine(UpdatesRoot, HelperFileName); } }
        public static string ApplyLogPath { get { return Path.Combine(UpdatesRoot, "apply-update.log"); } }
        public static string NotificationStatePath { get { return Path.Combine(DataStore.InternalDir, "update-notify.json"); } }

        public static string InstallerFileName(string version)
        {
            StringBuilder clean = new StringBuilder();
            string text = (version ?? "").Trim().TrimStart('v', 'V');
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_') clean.Append(c);
                else clean.Append('_');
            }
            if (clean.Length == 0) clean.Append("update");
            return "BambooIME-" + clean.ToString() + "-setup.exe";
        }
    }

    public static class UpdatePreferences
    {
        public const string AutoCheckStateKey = "auto_update_check";

        public static bool IsAutoCheckEnabled(Dictionary<string, object> state)
        {
            if (state == null) return true;
            object value;
            if (state.TryGetValue(AutoCheckStateKey, out value) && value is bool) return (bool)value;
            return true;
        }

        public static void SetAutoCheck(Dictionary<string, object> state, bool enabled)
        {
            if (state == null) throw new ArgumentNullException("state");
            state[AutoCheckStateKey] = enabled;
        }
    }

    /// <summary>Remembers that the user already saw the daily notice for this version.</summary>
    public static class UpdateNotification
    {
        public static bool ShouldNotify(string version, DateTime now)
        {
            try
            {
                string path = UpdatePaths.NotificationStatePath;
                if (!File.Exists(path)) return true;
                Dictionary<string, object> data = JsonUtil.Parse(File.ReadAllText(path, Encoding.UTF8));
                if (data == null) return true;
                string previousVersion = JsonUtil.Str(data, "version", "");
                string previousDate = JsonUtil.Str(data, "date", "");
                return !(string.Equals(previousVersion, version, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(previousDate, now.ToString("yyyy-MM-dd"), StringComparison.Ordinal));
            }
            catch
            {
                return true;
            }
        }

        public static void MarkNotified(string version, DateTime now)
        {
            try
            {
                string directory = DataStore.InternalDir;
                Directory.CreateDirectory(directory);
                Dictionary<string, object> data = new Dictionary<string, object>();
                data["version"] = version ?? "";
                data["date"] = now.ToString("yyyy-MM-dd");
                string path = UpdatePaths.NotificationStatePath;
                string temp = path + ".tmp";
                File.WriteAllText(temp, JsonUtil.Serialize(data), new UTF8Encoding(false));
                File.Copy(temp, path, true);
                File.Delete(temp);
            }
            catch { }
        }
    }

    /// <summary>Verifies the installer, copies this executable as a temporary helper, and hands off the install.</summary>
    public static class UpdateInstaller
    {
        public static string ComputeSha256(string path)
        {
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(stream);
                StringBuilder text = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) text.Append(hash[i].ToString("x2"));
                return text.ToString();
            }
        }

        public static bool VerifyFile(string path, long expectedSize, string expectedSha256)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(expectedSha256)) return false;
                if (!File.Exists(path)) return false;
                if (expectedSize <= 0 || new FileInfo(path).Length != expectedSize) return false;
                string actual = ComputeSha256(path);
                return string.Equals(actual, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static string BuildHelperArguments(string installerPath, int parentPid, string installDir,
            string expectedSha256, long expectedSize)
        {
            return "/apply-update " + DictManager.QuoteArg(installerPath) + " " + parentPid.ToString() + " " +
                DictManager.QuoteArg(installDir) + " " + DictManager.QuoteArg(expectedSha256) + " " +
                expectedSize.ToString();
        }

        /// <summary>
        /// Re-verifies the file, copies the running settings executable to the cache as the helper and starts it.
        /// The caller closes the settings window immediately afterwards; the helper waits for that process to exit.
        /// </summary>
        public static string LaunchHelper(string currentSettingsExe, string installerPath, UpdateManifest manifest, string installDir)
        {
            if (manifest == null || !UpdateChecker.IsInstallerMetadataComplete(manifest))
                throw new InvalidDataException("更新清单缺少安装包大小或 SHA-256 校验值。");
            if (!VerifyFile(installerPath, manifest.Size, manifest.Sha256))
                throw new InvalidDataException("安装包校验失败，已停止更新，未运行安装程序。");
            string helperDirectory = UpdatePaths.UpdatesRoot;
            Directory.CreateDirectory(helperDirectory);
            string helperPath = UpdatePaths.HelperPath;
            if (!string.Equals(Path.GetFullPath(currentSettingsExe), Path.GetFullPath(helperPath), StringComparison.OrdinalIgnoreCase))
            {
                try { if (File.Exists(helperPath)) File.Delete(helperPath); } catch { }
                File.Copy(currentSettingsExe, helperPath, true);
            }
            int parentPid = Process.GetCurrentProcess().Id;
            string arguments = BuildHelperArguments(installerPath, parentPid, installDir, manifest.Sha256, manifest.Size);
            ProcessStartInfo start = new ProcessStartInfo(helperPath, arguments);
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            start.WorkingDirectory = helperDirectory;
            Process process = Process.Start(start);
            if (process == null) throw new InvalidOperationException("无法启动更新助手。");
            process.Dispose();
            return helperPath;
        }

        public static void AppendHelperLog(string message)
        {
            try
            {
                Directory.CreateDirectory(UpdatePaths.UpdatesRoot);
                string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + message + "\r\n";
                File.AppendAllText(UpdatePaths.ApplyLogPath, line, new UTF8Encoding(false));
            }
            catch { }
        }

        private static void ReopenSettings(string installDir)
        {
            try
            {
                if (string.IsNullOrEmpty(installDir)) return;
                string exe = Path.Combine(installDir, "BambooSettings.exe");
                if (!File.Exists(exe)) return;
                ProcessStartInfo info = new ProcessStartInfo(exe, "/page 7");
                info.UseShellExecute = true;
                info.WorkingDirectory = installDir;
                Process.Start(info);
            }
            catch { }
        }

        private static int FailApply(string message, string installDir)
        {
            AppendHelperLog("FAILED: " + message);
            try
            {
                MessageBox.Show("BambooIME 更新未完成。\r\n\r\n" + message + "\r\n\r\n原版本保持不变，设置中心将重新打开。",
                    "BambooIME 更新未完成", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch { }
            ReopenSettings(installDir);
            return 1;
        }

        /// <summary>Entry point of the temporary helper: BambooUpdateHelper.exe /apply-update ...</summary>
        public static int RunApplyHelper(string[] args)
        {
            if (args == null || args.Length < 6 || !string.Equals(args[0], "/apply-update", StringComparison.OrdinalIgnoreCase))
            {
                AppendHelperLog("invalid helper arguments");
                return 2;
            }
            string installerPath = args[1];
            string installDir = args.Length > 3 ? args[3] : "";
            int parentPid;
            long expectedSize;
            if (!int.TryParse(args[2], out parentPid) || parentPid <= 0 ||
                !long.TryParse(args[5], out expectedSize) || expectedSize <= 0)
            {
                return FailApply("更新助手收到的参数无效。", installDir);
            }
            string expectedSha = args[4];
            AppendHelperLog("helper started; installer=" + installerPath + "; parentPid=" + parentPid +
                "; installDir=" + installDir + "; size=" + expectedSize);
            try
            {
                // The settings executable is still the running file being replaced. It must really exit first.
                try
                {
                    using (Process parent = Process.GetProcessById(parentPid))
                    {
                        if (parent.Id != Process.GetCurrentProcess().Id && !parent.WaitForExit(60000))
                            return FailApply("等待设置中心退出超时，未运行安装程序。", installDir);
                    }
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }

                if (!VerifyFile(installerPath, expectedSize, expectedSha))
                    return FailApply("安装包不存在，或其大小 / SHA-256 在启动前发生变化，未运行安装程序。", installDir);
                AppendHelperLog("installer verification passed; launching silent installer");

                ProcessStartInfo start = new ProcessStartInfo(installerPath, "/S");
                start.UseShellExecute = true;
                start.Verb = "runas";
                start.WorkingDirectory = Path.GetDirectoryName(installerPath);
                Process installer = null;
                try
                {
                    installer = Process.Start(start);
                }
                catch (Win32Exception ex)
                {
                    if (ex.NativeErrorCode == 1223)
                        return FailApply("安装已取消：未获得管理员权限（UAC），未对原版本做任何修改。", installDir);
                    return FailApply("无法启动安装程序：" + ex.Message, installDir);
                }
                if (installer == null) return FailApply("无法启动安装程序。", installDir);
                installer.WaitForExit();
                int exitCode = installer.ExitCode;
                installer.Dispose();
                AppendHelperLog("installer exited with code " + exitCode);
                if (exitCode != 0)
                    return FailApply("安装程序未成功完成（退出码 " + exitCode + "）。", installDir);

                string newSettings = Path.Combine(installDir, "BambooSettings.exe");
                if (!File.Exists(newSettings))
                    return FailApply("安装程序已结束，但找不到新的设置中心程序。", installDir);
                try
                {
                    ProcessStartInfo reopen = new ProcessStartInfo(newSettings, "/page 7");
                    reopen.UseShellExecute = true;
                    reopen.WorkingDirectory = installDir;
                    Process reopened = Process.Start(reopen);
                    if (reopened != null) reopened.Dispose();
                }
                catch (Exception ex)
                {
                    AppendHelperLog("install succeeded but settings relaunch failed: " + ex.Message);
                }
                AppendHelperLog("update finished successfully");
                return 0;
            }
            catch (Exception ex)
            {
                AppendHelperLog("helper exception: " + ex);
                return FailApply("更新安装失败：" + ex.Message, installDir);
            }
        }
    }
}
