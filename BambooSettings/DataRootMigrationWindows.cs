using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace BambooIME
{
    /// <summary>
    /// n32：真实 Windows 环境下的迁移宿主。使用独立的 BAMBOOIME_ROOT 环境变量启动
    /// 新根/旧根的 WeaselServer 与部署器，避免迁移期间 RimeBridge 的日志写回正在迁移的根。
    /// </summary>
    public class WindowsDataRootMigrationHost : IDataRootMigrationHost
    {
        private const string TaskPrefix = "BambooIME WebDAV Sync (";

        private class ProcessResult
        {
            public int ExitCode = -1;
            public bool TimedOut;
            public string Output = "";
            public string Error = "";
            public string Tail(int max)
            {
                string text = (Output + " " + Error).Trim();
                if (text.Length > max) return text.Substring(text.Length - max);
                return text;
            }
        }

        public string InstallDirectory { get { return DataStore.InstallDir; } }

        public InputServiceSnapshot GetRunningSnapshot()
        {
            InputServiceSnapshot snapshot = new InputServiceSnapshot();
            snapshot.ServerRunning = AnyProcess("WeaselServer");
            snapshot.VoiceRunning = AnyProcess("BambooVoice");
            return snapshot;
        }

        private static bool AnyProcess(string name)
        {
            Process[] processes = null;
            try
            {
                processes = Process.GetProcessesByName(name);
                return processes.Length > 0;
            }
            catch { return false; }
            finally
            {
                if (processes != null) foreach (Process p in processes) p.Dispose();
            }
        }

        public void StopAllWriters(Action<string> progress)
        {
            StopNamed("WeaselServer", "WeaselServer.exe", "/q", 8000, progress);
            StopNamed("BambooVoice", "BambooVoice.exe", "/quit", 5000, progress);

            // 其他设置窗口或正在运行的 WebDAV 同步也会写 .bamboo/logs 与状态文件。
            // 父窗口已在启动助手后退出；此处只等待短暂的收尾，不让新进程在复制期间写入。
            WaitUntilNoOtherSettings(3000);
            if (AnyOtherProcess("BambooSettings"))
                throw new InvalidOperationException("检测到其他 BambooIME 设置或同步进程仍在运行。请关闭其他设置窗口后再重试迁移。");
            if (AnyProcess("WeaselDeployer"))
                throw new InvalidOperationException("检测到正在运行的输入法部署任务。请等待部署完成后再重试迁移。");
            if (AnyProcess("WeaselServer") || AnyProcess("BambooVoice"))
                throw new InvalidOperationException("输入法服务或语音进程未能完全退出，已停止迁移。");
        }

        private static bool AnyOtherProcess(string name)
        {
            int self = Process.GetCurrentProcess().Id;
            Process[] processes = null;
            try
            {
                processes = Process.GetProcessesByName(name);
                foreach (Process p in processes)
                    if (p.Id != self) return true;
                return false;
            }
            catch { return false; }
            finally
            {
                if (processes != null) foreach (Process p in processes) p.Dispose();
            }
        }

        private static void WaitUntilNoOtherSettings(int maxMs)
        {
            int waited = 0;
            while (AnyOtherProcess("BambooSettings") && waited < maxMs)
            {
                Thread.Sleep(100);
                waited += 100;
            }
        }

        private void StopNamed(string processName, string exeName, string arguments, int waitMs, Action<string> progress)
        {
            if (!AnyProcess(processName)) return;
            string exe = Path.Combine(InstallDirectory, exeName);
            if (File.Exists(exe))
            {
                try { RunProcess(exe, arguments, waitMs, null); } catch { }
            }
            int waited = 0;
            while (AnyProcess(processName) && waited < waitMs) { Thread.Sleep(100); waited += 100; }
            if (AnyProcess(processName))
            {
                if (progress != null) progress("正在结束未能自动退出的 " + processName + " 进程…");
                foreach (Process p in Process.GetProcessesByName(processName))
                {
                    try { p.Kill(); p.WaitForExit(3000); } catch { }
                    p.Dispose();
                }
                waited = 0;
                while (AnyProcess(processName) && waited < 3000) { Thread.Sleep(100); waited += 100; }
            }
        }

        // ───────────────────────── 注册表与显式根进程 ─────────────────────────

        public string ReadRootOverride()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryValue.KeyPath, false))
            {
                if (key == null) return null;
                return key.GetValue("BambooRoot") as string;
            }
        }

        public void WriteRootOverride(string valueOrNull)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryValue.KeyPath))
            {
                if (key == null) throw new IOException("无法打开或创建 HKCU\\Software\\BambooIME。");
                if (string.IsNullOrEmpty(valueOrNull))
                    key.DeleteValue("BambooRoot", false);
                else
                    key.SetValue("BambooRoot", valueOrNull, RegistryValueKind.String);
            }
        }

        private static string ActiveProfileFor(string root)
        {
            try
            {
                string path = Path.Combine(root, "bamboo.json");
                if (File.Exists(path))
                {
                    Dictionary<string, object> state = JsonUtil.Parse(File.ReadAllText(path, Encoding.UTF8));
                    return DataStore.GetActiveProfile(state);
                }
            }
            catch { }
            return DataStore.DefaultProfile;
        }

        private ProcessStartInfo BuildInfo(string exe, string arguments, string dataRoot)
        {
            ProcessStartInfo info = new ProcessStartInfo(exe, arguments ?? "");
            info.WorkingDirectory = InstallDirectory;
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            if (!string.IsNullOrEmpty(dataRoot))
            {
                info.EnvironmentVariables["BAMBOOIME_ROOT"] = dataRoot;
                info.EnvironmentVariables["BAMBOOIME_ACTIVE_PROFILE"] = ActiveProfileFor(dataRoot);
            }
            return info;
        }

        private void StartServerFor(string root, bool voiceOnly)
        {
            string exeName = voiceOnly ? "BambooVoice.exe" : "WeaselServer.exe";
            string exe = Path.Combine(InstallDirectory, exeName);
            if (!File.Exists(exe)) throw new FileNotFoundException("找不到输入法程序：" + exe);
            ProcessStartInfo info = BuildInfo(exe, "", root);
            using (Process p = Process.Start(info))
            {
                if (p == null) throw new InvalidOperationException("无法启动 " + exeName + "。");
            }
            Thread.Sleep(300);
        }

        public void StartAndDeploy(string dataRoot, Action<string> progress)
        {
            if (progress == null) progress = delegate(string text) { };
            progress("正在启动新数据目录的输入法服务…");
            StartServerFor(dataRoot, false);
            progress("正在对新数据目录执行部署…");
            RunDeployFor(dataRoot);
        }

        private void RunDeployFor(string root)
        {
            string exe = Path.Combine(InstallDirectory, "WeaselDeployer.exe");
            if (!File.Exists(exe)) throw new FileNotFoundException("找不到输入法部署程序：" + exe);
            ProcessResult result = RunProcess(exe, "/deploy", 300000, root);
            if (result.TimedOut) throw new IOException("输入法部署超时（5 分钟）。");
            if (result.ExitCode != 0)
                throw new IOException("输入法部署失败（退出码 " + result.ExitCode + "）：" + result.Tail(500));
        }

        public void RestoreOldServices(string dataRoot, InputServiceSnapshot original, bool deploy, Action<string> progress)
        {
            if (original == null) return;
            if (progress == null) progress = delegate(string text) { };
            if (original.ServerRunning)
            {
                progress("正在恢复原数据目录的输入法服务…");
                StartServerFor(dataRoot, false);
                if (deploy)
                {
                    progress("正在对原数据目录重新部署…");
                    RunDeployFor(dataRoot);
                }
            }
            else if (original.VoiceRunning)
            {
                progress("正在恢复原数据目录的语音服务…");
                StartServerFor(dataRoot, true);
            }
        }

        // ───────────────────────── WebDAV 计划任务 ─────────────────────────

        private class WindowsScheduleLease : IDataRootMigrationScheduleLease
        {
            private readonly List<string> _enabled;
            private bool _restored;

            public WindowsScheduleLease(List<string> enabled)
            {
                _enabled = new List<string>(enabled);
            }

            public void Restore(Action<string> progress)
            {
                if (_restored) return;
                _restored = true;
                if (_enabled.Count == 0) return;
                if (progress != null) progress("正在恢复 WebDAV 自动同步计划任务…");
                List<string> failed = EnableTasks(_enabled);
                if (failed.Count > 0)
                    throw new IOException("以下 WebDAV 自动同步计划任务未能重新启用：" + string.Join("、", failed.ToArray()));
            }
        }

        public IDataRootMigrationScheduleLease PauseSchedules(Action<string> progress)
        {
            if (DataStore.HasRootOverride)
                throw new InvalidOperationException("当前由 BAMBOOIME_ROOT 环境变量指定数据目录（隔离模式），不能迁移用户数据目录。");
            List<string> names = FindSyncTasks();
            List<string> enabled = new List<string>();
            try
            {
                foreach (string name in names)
                {
                    ProcessResult xml = RunProcess("schtasks.exe", "/Query /TN " + DictManager.QuoteArg(name) + " /XML", 30000, null);
                    if (xml.TimedOut || xml.ExitCode != 0) throw new IOException("无法读取计划任务状态：" + name + " " + xml.Tail(300));
                    bool isEnabled = !Regex.IsMatch(xml.Output, @"<Enabled>\s*false\s*</Enabled>", RegexOptions.IgnoreCase);
                    if (!isEnabled) continue;
                    // /End 仅对正在运行的实例有意义，未运行时失败可忽略；随后禁用以防再次启动。
                    RunProcess("schtasks.exe", "/End /TN " + DictManager.QuoteArg(name), 30000, null);
                    ProcessResult disable = RunProcess("schtasks.exe", "/Change /TN " + DictManager.QuoteArg(name) + " /DISABLE", 30000, null);
                    if (disable.TimedOut || disable.ExitCode != 0)
                        throw new IOException("无法暂停 WebDAV 自动同步计划任务：" + name + " " + disable.Tail(300));
                    enabled.Add(name);
                }
            }
            catch
            {
                EnableTasks(enabled);
                throw;
            }
            if (enabled.Count > 0 && progress != null)
                progress("已暂停 " + enabled.Count + " 个 WebDAV 自动同步计划任务…");
            return new WindowsScheduleLease(enabled);
        }

        private static List<string> EnableTasks(List<string> names)
        {
            List<string> failed = new List<string>();
            foreach (string name in names)
            {
                try
                {
                    ProcessResult enable = RunProcess("schtasks.exe", "/Change /TN " + DictManager.QuoteArg(name) + " /ENABLE", 30000, null);
                    if (enable.TimedOut || enable.ExitCode != 0) failed.Add(name);
                }
                catch { failed.Add(name); }
            }
            return failed;
        }

        private static List<string> FindSyncTasks()
        {
            List<string> names = new List<string>();
            ProcessResult result = RunProcess("schtasks.exe", "/Query /FO CSV /NH", 60000, null);
            if (result.TimedOut || result.ExitCode != 0)
                throw new IOException("无法查询 Windows 计划任务：" + result.Tail(300));
            foreach (string raw in result.Output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string field = FirstCsvField(raw).Trim().TrimStart('\\');
                if (field.StartsWith(TaskPrefix, StringComparison.OrdinalIgnoreCase) &&
                    !names.Contains(field)) names.Add(field);
            }
            return names;
        }

        private static string FirstCsvField(string line)
        {
            if (string.IsNullOrEmpty(line)) return "";
            if (line[0] != '"') { int comma = line.IndexOf(','); return comma < 0 ? line : line.Substring(0, comma); }
            StringBuilder sb = new StringBuilder();
            for (int i = 1; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; continue; }
                    break;
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        // ───────────────────────── 子进程辅助 ─────────────────────────

        private static ProcessResult RunProcess(string exe, string arguments, int timeoutMs, string dataRoot)
        {
            ProcessResult result = new ProcessResult();
            ProcessStartInfo info = new ProcessStartInfo(exe, arguments ?? "");
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            info.WorkingDirectory = Path.GetDirectoryName(exe) ?? "";
            if (!string.IsNullOrEmpty(dataRoot))
            {
                info.EnvironmentVariables["BAMBOOIME_ROOT"] = dataRoot;
                info.EnvironmentVariables["BAMBOOIME_ACTIVE_PROFILE"] = ActiveProfileFor(dataRoot);
            }
            using (Process p = new Process())
            {
                p.StartInfo = info;
                if (!p.Start()) throw new InvalidOperationException("无法启动进程：" + exe);
                Task<string> stdout = p.StandardOutput.ReadToEndAsync();
                Task<string> stderr = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs))
                {
                    result.TimedOut = true;
                    try { p.Kill(); } catch { }
                    try { p.WaitForExit(3000); } catch { }
                }
                try { result.ExitCode = p.HasExited ? p.ExitCode : -1; } catch { result.ExitCode = -1; }
                try { result.Output = stdout.Wait(3000) ? stdout.Result : ""; } catch { }
                try { result.Error = stderr.Wait(3000) ? stderr.Result : ""; } catch { }
            }
            return result;
        }
    }
}
