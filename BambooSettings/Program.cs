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
[assembly: AssemblyVersion("0.0.3.0")]
[assembly: AssemblyFileVersion("0.0.3.0")]

namespace BambooIME
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool init = false, check = false, wizard = false, pageSet = false, webdavSync = false;
            string webdavProfile = null;
            int startPage = 0;
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (string.Equals(arg, "/init", StringComparison.OrdinalIgnoreCase)) init = true;
                if (string.Equals(arg, "/check-update", StringComparison.OrdinalIgnoreCase)) check = true;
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
            if (pageValue != null && int.TryParse(pageValue, out parsed) && parsed >= 0 && parsed <= Pages.LastIndex && parsed != 7)
                {
                    startPage = parsed;
                    pageSet = true;
                }
            }
            if (check)
            {
                try { DataStore.EnsureInit(); } catch { }
                UpdateChecker.Check(null);
                return 0;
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
                    List<string> log = DataStore.EnsureInit();
                    Dictionary<string, object> state = DataStore.LoadState();
                    ToolResult result = ThemeStudio.Initialize(state);
                    DataStore.Log("init: " + string.Join("; ", log.ToArray()) + "; theme => " + (result.Ok ? "OK " + result.Output : "FAIL " + result.ToMessage()));
                    return result.Ok ? 0 : 2;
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
            Application.Run(new MainForm(pageSet ? startPage : (wizard ? 2 : 0)));
            return 0;
        }
    }
}
