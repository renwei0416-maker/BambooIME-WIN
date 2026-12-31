using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace BambooIME
{
    public class ToolResult
    {
        public bool Ok;
        public bool NeedsSetup;
        public int ExitCode = -1;
        public string Output = "";
        public string Error = "";
        public string ToMessage()
        {
            string text = (Output + " " + Error).Trim();
            if (text.Length > 700) text = text.Substring(0, 700) + "…";
            return string.IsNullOrEmpty(text) ? (Ok ? "完成" : "操作失败") : text;
        }
    }

    public static class RimeBridge
    {
        public static ToolResult RunTool(string exeName, string arguments, int timeoutMs)
        {
            ToolResult result = new ToolResult();
            string exe = Path.Combine(DataStore.InstallDir, exeName);
            if (!File.Exists(exe))
            {
                result.Error = "找不到程序：" + exe;
                return result;
            }
            try
            {
                DataStore.SyncNativeSelection();
                ProcessStartInfo info = new ProcessStartInfo(exe, arguments);
                info.WorkingDirectory = DataStore.InstallDir;
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.RedirectStandardOutput = true;
                info.RedirectStandardError = true;
                info.StandardOutputEncoding = Encoding.UTF8;
                info.StandardErrorEncoding = Encoding.UTF8;
                if (DataStore.HasRootOverride)
                {
                    info.EnvironmentVariables["BAMBOOIME_ROOT"] = DataStore.Root;
                    info.EnvironmentVariables["BAMBOOIME_ACTIVE_PROFILE"] =
                        DataStore.GetActiveProfile(DataStore.LoadState());
                }
                StringBuilder output = new StringBuilder();
                StringBuilder error = new StringBuilder();
                using (Process process = new Process())
                {
                    process.StartInfo = info;
                    process.OutputDataReceived += (s, e) => { if (e.Data != null) output.AppendLine(e.Data); };
                    process.ErrorDataReceived += (s, e) => { if (e.Data != null) error.AppendLine(e.Data); };
                    process.Start();
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    if (!process.WaitForExit(timeoutMs))
                    {
                        try { process.Kill(); } catch { }
                        result.Error = "操作超时：" + exeName + " " + arguments;
                    }
                    else
                    {
                        process.WaitForExit();
                        result.ExitCode = process.ExitCode;
                        result.Ok = process.ExitCode == 0;
                    }
                }
                result.Output = output.ToString().Trim();
                result.Error = (result.Error + " " + error.ToString().Trim()).Trim();
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                result.Ok = false;
            }
            DataStore.Log("run " + exeName + " " + arguments + " => " + (result.Ok ? "OK" : "FAIL") + " " + result.ToMessage());
            return result;
        }

        /// <summary>只返回可执行文件位于当前安装目录的同名进程，绝不把 Rime 自带服务当作竹韵服务。</summary>
        private static List<Process> OwnedProcesses(string name)
        {
            List<Process> owned = new List<Process>();
            try
            {
                string expected = Path.GetFullPath(Path.Combine(DataStore.InstallDir, name + ".exe"));
                foreach (Process p in Process.GetProcessesByName(name))
                {
                    try
                    {
                        string actual = Path.GetFullPath(p.MainModule.FileName);
                        if (string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)) owned.Add(p);
                        else p.Dispose();
                    }
                    catch { try { p.Dispose(); } catch { } }
                }
            }
            catch { }
            return owned;
        }

        private static bool AnyOwned(List<Process> owned)
        {
            bool any = false;
            foreach (Process p in owned)
            {
                try { if (!p.HasExited) any = true; } catch { }
            }
            return any;
        }

        private static void DisposeProcesses(List<Process> owned)
        {
            foreach (Process p in owned) { try { p.Dispose(); } catch { } }
        }

        public static bool IsServerRunning()
        {
            List<Process> owned = OwnedProcesses("WeaselServer");
            bool running = AnyOwned(owned);
            DisposeProcesses(owned);
            return running;
        }

        public static bool IsVoiceRunning()
        {
            List<Process> owned = OwnedProcesses("BambooVoice");
            bool running = AnyOwned(owned);
            DisposeProcesses(owned);
            return running;
        }

        private static void WaitForOwnedExit(string name, int maxMs)
        {
            int waited = 0;
            List<Process> owned = null;
            while (true)
            {
                owned = OwnedProcesses(name);
                if (!AnyOwned(owned)) { DisposeProcesses(owned); return; }
                if (waited >= maxMs) break;
                DisposeProcesses(owned);
                Thread.Sleep(150);
                waited += 150;
            }
            try
            {
                foreach (Process p in owned)
                {
                    try { p.Kill(); p.WaitForExit(2000); } catch { }
                    try { p.Dispose(); } catch { }
                }
            }
            catch { }
        }

        public static ToolResult StopServer()
        {
            if (!IsServerRunning()) return new ToolResult { Ok = true };
            ToolResult result = RunTool("WeaselServer.exe", "/q", 8000);
            WaitForOwnedExit("WeaselServer", 5000);
            if (IsServerRunning()) result.Ok = false;
            if (!result.Ok && string.IsNullOrEmpty(result.Error)) result.Error = "无法确认竹韵 WeaselServer 已退出。";
            return result;
        }

        /// <summary>停止当前安装目录的输入法服务与语音辅助，正常等待退出，超时才只结束同路径的进程。</summary>
        public static ToolResult StopInputServices()
        {
            ToolResult result = StopServer();
            WaitForOwnedExit("BambooVoice", 4000);
            if (IsVoiceRunning())
            {
                RunTool("BambooVoice.exe", "/quit", 8000);
                WaitForOwnedExit("BambooVoice", 4000);
            }
            if (IsServerRunning() || IsVoiceRunning())
            {
                result.Ok = false;
                result.Error = (result.Error + " 无法确认竹韵 WeaselServer 与 BambooVoice 均已退出。").Trim();
            }
            return result;
        }

        public static void StartServer()
        {
            StartServer(false);
        }

        /// <summary>Start only a real profile. Wizard/installer callers use skipAutoDeploy after
        /// their own explicit deployment so the server's Rime maintenance cannot build a second time.</summary>
        public static void StartServer(bool skipAutoDeploy)
        {
            string exe = Path.Combine(DataStore.InstallDir, "WeaselServer.exe");
            if (!File.Exists(exe)) return;
            string active = DataStore.GetActiveProfile(DataStore.LoadState());
            if (!InstallBootstrap.IsUsableProfile(active))
            {
                DataStore.Log("start server refused: active profile is not usable: " + active);
                return;
            }
            try
            {
                DataStore.SyncNativeSelection();
                ProcessStartInfo info = new ProcessStartInfo(exe, "");
                info.WorkingDirectory = DataStore.InstallDir;
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                if (skipAutoDeploy)
                    info.EnvironmentVariables["BAMBOOIME_SKIP_AUTO_DEPLOY"] = "1";
                if (DataStore.HasRootOverride)
                {
                    info.EnvironmentVariables["BAMBOOIME_ROOT"] = DataStore.Root;
                    info.EnvironmentVariables["BAMBOOIME_ACTIVE_PROFILE"] = active;
                }
                Process.Start(info);
            }
            catch (Exception ex) { DataStore.Log("start server failed: " + ex.Message); }
        }

        public static ToolResult Deploy()
        {
            return RunTool("WeaselDeployer.exe", "/deploy", 300000);
        }

        public static ToolResult ApplyPatch(string[] lines, string configId)
        {
            Directory.CreateDirectory(DataStore.InternalDir);
            string patchFile = Path.Combine(DataStore.InternalDir, "last-apply.tsv");
            File.WriteAllLines(patchFile, lines, new UTF8Encoding(false));
            return ApplyPatchFile(patchFile, configId, false);
        }

        public static ToolResult ApplyPatchFile(string patchFile, string configId, bool fromInit)
        {
            string args = "/bamboo-apply \"" + patchFile + "\" \"" + configId + "\"";
            return RunTool("WeaselDeployer.exe", args, 300000);
        }

        private static string SchemeKey(string themeId, string variant)
        {
            StringBuilder sb = new StringBuilder("bamboo_");
            foreach (char c in themeId.ToLowerInvariant())
                sb.Append(char.IsLetterOrDigit(c) ? c : '_');
            return sb.Append('_').Append(variant).ToString();
        }

        public static string[] BuildThemePatch(ThemeInfo theme, Dictionary<string, object> state)
        {
            List<string> lines = new List<string>();
            string mode = DataStore.GetAppearanceMode(state);
            string activeVariant = mode == "dark" ? "dark" : "light";
            string darkVariant = mode == "light" ? "light" : "dark";
            lines.Add("s\tstyle/color_scheme\t" + SchemeKey(theme.Id, activeVariant));
            lines.Add("s\tstyle/color_scheme_dark\t" + SchemeKey(theme.Id, darkVariant));
            Dictionary<string, object> rime = JsonUtil.Obj(theme.Raw, "rime");
            foreach (string variant in new[] { "light", "dark" })
            {
                Dictionary<string, object> section = rime == null ? null : JsonUtil.Obj(rime, variant);
                if (section == null) continue;
                string prefix = "preset_color_schemes/" + SchemeKey(theme.Id, variant) + "/";
                lines.Add("s\t" + prefix + "name\t" + JsonUtil.Str(section, "name", theme.Name));
                lines.Add("s\t" + prefix + "author\t" + JsonUtil.Str(section, "author", theme.Author));
                Dictionary<string, object> colors = JsonUtil.Obj(section, "colors");
                if (colors != null)
                {
                    foreach (KeyValuePair<string, object> pair in colors)
                    {
                        string value = Convert.ToString(pair.Value);
                        lines.Add("s\t" + prefix + pair.Key + "\t" + value);
                    }
                }
            }
            Dictionary<string, object> light = rime == null ? null : JsonUtil.Obj(rime, "light");
            Dictionary<string, object> dark = rime == null ? null : JsonUtil.Obj(rime, "dark");
            Dictionary<string, object> style = activeVariant == "dark" && dark != null ? dark : (light ?? dark);
            if (style != null)
            {
                int fontPoint = DataStore.GetFontOverride(state);
                if (fontPoint <= 0) fontPoint = JsonUtil.Int(style, "font_point", 15);
                lines.Add("s\tstyle/font_face\t" + JsonUtil.Str(style, "font_face", "Microsoft YaHei UI"));
                lines.Add("i\tstyle/font_point\t" + fontPoint);
                string[] layoutKeys = { "corner_radius", "border_width", "shadow_radius", "margin_x", "margin_y", "spacing", "candidate_spacing", "hilite_padding", "hilite_spacing" };
                foreach (string key in layoutKeys)
                {
                    object raw;
                    if (style.TryGetValue(key, out raw) && raw != null)
                        lines.Add("i\tstyle/layout/" + key + "\t" + Convert.ToInt32(raw));
                }
            }
            return lines.ToArray();
        }

        public static ToolResult ApplyTheme(ThemeInfo theme, Dictionary<string, object> state, bool makeActive)
        {
            if (theme == null) { return new ToolResult { Error = "主题不存在" }; }
            string profile = DataStore.GetActiveProfile(state);
            string profileDir = Path.Combine(DataStore.Root, profile);
            if (!Directory.Exists(profileDir)) { return new ToolResult { Error = "当前输入方案目录不存在：" + profileDir }; }
            string weaselCustom = Path.Combine(profileDir, "weasel.custom.yaml");
            string backupPath = null;
            try
            {
                if (File.Exists(weaselCustom))
                {
                    Directory.CreateDirectory(DataStore.BackupsDir);
                    backupPath = Path.Combine(DataStore.BackupsDir, "weasel.custom." + profile + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".yaml");
                    File.Copy(weaselCustom, backupPath, true);
                }
            }
            catch { }
            string[] lines = BuildThemePatch(theme, state);
            ToolResult result = ApplyPatch(lines, "weasel");
            if (!result.Ok)
            {
                string restoreNote = "";
                if (backupPath != null)
                {
                    bool restored = false;
                    try { File.Copy(backupPath, weaselCustom, true); restored = true; }
                    catch { }
                    // 回滚成功则临时备份已无用途，删除；恢复失败时保留备份供人工抢救。
                    if (restored) DataRetention.TryDeleteFile(backupPath);
                    else restoreNote = "；旧配置恢复失败，备份保留在：" + backupPath;
                }
                result.Error = "主题写入失败：" + result.ToMessage() + restoreNote;
                return result;
            }
            if (makeActive)
            {
                state["active_theme"] = theme.Id;
                DataStore.SaveState(state);
            }
            if (backupPath != null) DataRetention.TryDeleteFile(backupPath);
            return result;
        }

        public static ToolResult ApplyPageSize(int size, Dictionary<string, object> state)
        {
            size = Math.Max(3, Math.Min(10, size));
            string[] lines = { "i\tmenu/page_size\t" + size };
            ToolResult result = ApplyPatch(lines, "default");
            if (result.Ok)
            {
                state["wanxiang_page_size"] = size;
                DataStore.SaveState(state);
            }
            return result;
        }

        public static ToolResult SwitchProfile(string profileId)
        {
            ToolResult result = new ToolResult();
            string dir = Path.Combine(DataStore.Root, profileId);
            if (!InstallBootstrap.IsUsableProfile(profileId)) { result.Error = "方案不存在或没有可用的 *.schema.yaml：" + profileId; return result; }
            Dictionary<string, object> state = DataStore.LoadState();
            bool wasRunning = IsServerRunning();
            ToolResult stopped = StopServer();
            if (IsServerRunning())
            {
                result.Error = "无法确认输入法服务已停止，未切换方案、未部署：" + stopped.ToMessage();
                return result;
            }
            string previous = DataStore.GetActiveProfile(state);
            if (!DataStore.HasRootOverride) RegistryValue.Set("BambooActiveProfile", profileId);
            state["active_profile"] = profileId;
            DataStore.SaveState(state);
            result = Deploy();
            if (!result.Ok)
            {
                // Never retry a failed deploy automatically. Put the previous selection back while
                // the service is still stopped; only a usable previous profile may be resumed.
                Dictionary<string, object> rollback = DataStore.LoadState();
                rollback["active_profile"] = previous;
                try { DataStore.SaveState(rollback); } catch { }
                if (!DataStore.HasRootOverride) RegistryValue.Set("BambooActiveProfile", previous);
                if (wasRunning && InstallBootstrap.IsUsableProfile(previous)) StartServer();
                return result;
            }
            // One explicit deploy has completed while the service was stopped. Start afterwards;
            // the skip flag prevents Rime's automatic maintenance from launching a second build.
            StartServer(true);
            return result;
        }

        public static void OpenFolder(string path)
        {
            try
            {
                Directory.CreateDirectory(path);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
            }
            catch { }
        }

        public static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch { }
        }
    }
}
