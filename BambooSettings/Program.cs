using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

[assembly: AssemblyTitle("BambooIME 苍竹输入法")]
[assembly: AssemblyDescription("BambooIME 设置中心")]
[assembly: AssemblyCompany("BambooIME")]
[assembly: AssemblyProduct("BambooIME 苍竹输入法")]
[assembly: AssemblyCopyright("Copyright © BambooIME contributors; Rime/Weasel © Rime contributors (GPLv3)")]
[assembly: AssemblyVersion("0.0.8.0")]
[assembly: AssemblyFileVersion("0.0.8.0")]

namespace BambooIME
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length > 0 && string.Equals(args[0], "/apply-update", StringComparison.OrdinalIgnoreCase))
                return UpdateInstaller.RunApplyHelper(args);
            bool init = false, check = false, wizard = false, pageSet = false, webdavSync = false;
            bool migrateData = false, autoCheckUpdate = false;
            string webdavProfile = null;
            string migrateSource = null, migrateTarget = null;
            int startPage = 0;
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (string.Equals(arg, "/migrate-data", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 2 >= args.Length)
                    {
                        Console.Error.WriteLine("用法：BambooSettings.exe /migrate-data <原数据目录> <新数据目录>");
                        return 2;
                    }
                    migrateData = true;
                    migrateSource = args[++i];
                    migrateTarget = args[++i];
                    continue;
                }
                if (string.Equals(arg, "/init", StringComparison.OrdinalIgnoreCase)) init = true;
                if (string.Equals(arg, "/check-update", StringComparison.OrdinalIgnoreCase)) check = true;
                if (string.Equals(arg, "/auto-check-update", StringComparison.OrdinalIgnoreCase)) autoCheckUpdate = true;
                if (string.Equals(arg, "/wizard", StringComparison.OrdinalIgnoreCase)) wizard = true;
                if (string.Equals(arg, "/webdav-sync", StringComparison.OrdinalIgnoreCase) && !webdavSync)
                {
                    webdavSync = true;
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("/")) webdavProfile = args[++i];
                }
                string pageValue = null;
                if (string.Equals(arg, "/page", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    pageValue = args[++i];
                else if (arg.StartsWith("/page=", StringComparison.OrdinalIgnoreCase))
                    pageValue = arg.Substring("/page=".Length);
                int parsed;
            if (pageValue != null && int.TryParse(pageValue, out parsed) && parsed >= 0 && parsed <= Pages.LastIndex)
                {
                    startPage = parsed;
                    pageSet = true;
                }
            }
            if (migrateData) return RunDataRootMigrationHelper(migrateSource, migrateTarget);
            if (autoCheckUpdate) return RunAutoUpdateCheck();
            if (check)
            {
                startPage = 7;
                pageSet = true;
            }
            if (webdavSync)
            {
                try { DataStore.EnsureInit(); } catch (Exception ex) { DataStore.Log("webdav-sync init failed: " + ex.Message); return 1; }
                return WebDavSyncEngine.RunHeadless(webdavProfile);
            }
            if (init)
            {
                try
                {
                    ToolResult result = InstallBootstrap.Run();
                    if (result.Ok) DataStore.SyncNativeSelection();
                    DataStore.Log("init: " + (result.Ok ? "OK " : (result.NeedsSetup ? "NEED-SETUP " : "FAIL ")) + result.ToMessage());
                    if (!DataStore.HasRootOverride)
                    {
                        try
                        {
                            Dictionary<string, object> state = DataStore.LoadState();
                            UpdateScheduleResult schedule = UpdateSchedule.Apply(UpdatePreferences.IsAutoCheckEnabled(state));
                            DataStore.Log("init update schedule: " + (schedule.Ok ? "OK " : "FAIL ") + schedule.Message);
                        }
                        catch (Exception ex) { DataStore.Log("init update schedule failed: " + ex.Message); }
                    }
                    if (result.Ok) return 0;
                    return result.NeedsSetup ? InstallBootstrap.NeedsSetupExitCode : 2;
                }
                catch (Exception ex)
                {
                    DataStore.Log("init failed: " + ex);
                    return 1;
                }
            }
            try { DataStore.EnsureInit(); }
            catch (Exception ex)
            {
                MessageBox.Show("初始化 BambooIME 数据目录失败：\r\n" + ex.Message, "BambooIME", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
            try
            {
                bool autoEnabled = UpdatePreferences.IsAutoCheckEnabled(DataStore.LoadState());
                System.Threading.Thread scheduleThread = new System.Threading.Thread(delegate()
                {
                    try { UpdateSchedule.Apply(autoEnabled); } catch { }
                });
                scheduleThread.IsBackground = true;
                scheduleThread.Start();
            }
            catch { }
            Application.Run(new MainForm(pageSet ? startPage : (wizard ? 2 : 0), check));
            return 0;
        }

        /// <summary>
        /// Daily background check. It only notifies through a non-activating toast and never downloads or installs.
        /// Any network/source failure is silent here; the visible update page still explains manual failures.
        /// </summary>
        private static int RunAutoUpdateCheck()
        {
            try
            {
                DataStore.EnsureInit();
                UpdateCheckResult result = UpdateService.CheckForUpdate();
                if (!result.HasUpdate) return 0;
                DateTime now = DateTime.Now;
                if (!UpdateNotification.ShouldNotify(result.Manifest.Version, now)) return 0;
                UpdateNotification.MarkNotified(result.Manifest.Version, now);
                using (UpdateToastForm toast = new UpdateToastForm(result))
                    Application.Run(toast);
            }
            catch (Exception ex)
            {
                try { DataStore.Log("auto-check-update failed: " + ex.Message); } catch { }
            }
            return 0;
        }

        /// <summary>
        /// n32：在独立的短进程中执行迁移。此进程不初始化设置、不读取主题、也不写任何旧数据根日志；
        /// 父设置中心启动后退出，迁移助手自行确认已无其他写入进程。
        /// </summary>
        private static int RunDataRootMigrationHelper(string source, string target)
        {
            try
            {
                if (DataStore.HasRootOverride)
                {
                    Console.Error.WriteLine("当前由 BAMBOOIME_ROOT 环境变量指定数据目录（隔离模式），不能迁移用户数据目录。");
                    return 2;
                }
                string current = Path.GetFullPath(DataStore.Root).TrimEnd('\\');
                string requestedSource = Path.GetFullPath(source).TrimEnd('\\');
                if (!string.Equals(current, requestedSource, StringComparison.OrdinalIgnoreCase))
                {
                    Console.Error.WriteLine("请求迁移的源目录与当前 BambooIME 数据目录不一致，已拒绝迁移。");
                    return 2;
                }
                WindowsDataRootMigrationHost host = new WindowsDataRootMigrationHost();
                DataRootMigrationResult result = DataRootMigration.Run(requestedSource, target, host,
                    delegate(string message) { Console.WriteLine(message); }, null);
                if (result.Warnings != null)
                    foreach (string warning in result.Warnings) Console.Error.WriteLine("WARN: " + warning);
                if (result.Success)
                {
                    Console.WriteLine(result.Message);
                    return 0;
                }
                if (result.Cancelled) { Console.Error.WriteLine(result.Message); return 3; }
                Console.Error.WriteLine(result.Message);
                return 1;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("迁移失败：" + ex.Message);
                return 1;
            }
        }
    }
}
