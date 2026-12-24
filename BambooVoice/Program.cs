using System;
using System.Threading;
using System.Windows.Forms;

namespace BambooIME
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string mode = args.Length > 0 ? args[0].Trim().Trim('"').ToLowerInvariant() : "";
            bool isQuit = mode == "/quit" || mode == "--quit";
            bool isToggle = mode == "/toggle" || mode == "--toggle";
            bool isAutostart = mode == "/autostart" || mode == "--autostart";

            bool createdNew = false;
            Mutex mutex = null;
            try { mutex = new Mutex(true, "Local\\BambooIME.BambooVoice", out createdNew); }
            catch (Exception ex) { VoiceHost.Log("mutex error: " + ex.Message); }

            try
            {
                if (!createdNew)
                {
                    // Another host owns the microphone: forward toggle/quit to its window.
                    if (isToggle || isQuit) VoiceHost.SendToRunning(isQuit ? "/quit" : "/toggle");
                    return 0;
                }
                if (isQuit) return 0;

                // "/toggle" (tray / status bar when no host is running yet) starts listening right away.
                // "/autostart" (WeaselServer) and the plain launch just stay resident for the hotkey.
                using (VoiceHost host = new VoiceHost(isToggle))
                {
                    Application.Run(host);
                }
                return 0;
            }
            finally
            {
                if (mutex != null)
                {
                    try { if (createdNew) mutex.ReleaseMutex(); }
                    catch { }
                    mutex.Dispose();
                }
            }
        }
    }
}
