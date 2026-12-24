using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace BambooIME
{
    /// <summary>
    /// Sends text that the voice host actually typed into the focused window to
    /// the core server, so its revert ("qq/") ledger also covers voice input.
    /// Reporting is fire-and-forget: a missing server or a broken pipe never
    /// interrupts voice input, and a single background worker keeps the
    /// entries in the same order they were committed.
    /// </summary>
    internal static class BambooLedgerReporter
    {
        // Must match weasel::WEASEL_IPC_COMMAND in src\weasel\include\WeaselIPC.h:
        // WEASEL_IPC_ECHO = WM_APP + 1 ... WEASEL_IPC_BAMBOO_RECORD = WM_APP + 19.
        private const int IpcBambooRecord = 0x8000 + 19;
        private const string PipeLeaf = "BambooIMENamedPipe";
        private const uint GenericRead = 0x80000000;
        private const uint GenericWrite = 0x40000000;
        private const uint OpenExisting = 3;
        private const uint PipeReadModeMessage = 2;
        private const int ErrorPipeBusy = 231;
        private const int ConnectTimeoutMs = 250;

        private static readonly BlockingCollection<string> Pending =
            new BlockingCollection<string>();

        static BambooLedgerReporter()
        {
            Thread worker = new Thread(Pump);
            worker.IsBackground = true;
            worker.Name = "BambooLedgerReporter";
            worker.Start();
        }

        /// <summary>
        /// Queues text that was injected into the foreground window. Empty text
        /// is ignored. Never throws.
        /// </summary>
        public static void Record(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
                if (normalized.Length > 0) Pending.Add(normalized);
            }
            catch
            {
                // Reporting must never disturb voice input.
            }
        }

        private static void Pump()
        {
            foreach (string text in Pending.GetConsumingEnumerable())
            {
                try { Send(text); }
                catch { }
            }
        }

        private static string PipePath()
        {
            string user = Environment.UserName;
            return @"\\.\pipe\" + user + @"\" + PipeLeaf;
        }

        private static bool Send(string text)
        {
            string pipe = PipePath();
            IntPtr handle = OpenPipe(pipe);
            if (handle == new IntPtr(-1)) return false;
            try
            {
                int mode = (int)PipeReadModeMessage;
                if (!SetNamedPipeHandleState(handle, ref mode, IntPtr.Zero, IntPtr.Zero))
                    return false;
                byte[] body = Encoding.Unicode.GetBytes(text);
                byte[] message = new byte[12 + body.Length];
                Buffer.BlockCopy(BitConverter.GetBytes(IpcBambooRecord), 0, message, 0, 4);
                Buffer.BlockCopy(BitConverter.GetBytes((uint)0), 0, message, 4, 4);
                Buffer.BlockCopy(BitConverter.GetBytes((uint)0), 0, message, 8, 4);
                Buffer.BlockCopy(body, 0, message, 12, body.Length);
                int written;
                if (!WriteFile(handle, message, message.Length, out written, IntPtr.Zero))
                    return false;
                if (written != message.Length) return false;
                byte[] reply = new byte[4];
                int read;
                if (!ReadFile(handle, reply, reply.Length, out read, IntPtr.Zero))
                    return false;
                return read == 4 && BitConverter.ToInt32(reply, 0) != 0;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        private static IntPtr OpenPipe(string name)
        {
            // The server listens in a loop and spawns one thread per connection,
            // so a busy pipe only means "retry in a moment".
            for (int attempt = 0; attempt < 3; attempt++)
            {
                IntPtr handle = CreateFileW(name, GenericRead | GenericWrite, 0,
                    IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
                if (handle != new IntPtr(-1)) return handle;
                if (Marshal.GetLastWin32Error() != ErrorPipeBusy) break;
                WaitNamedPipeW(name, ConnectTimeoutMs);
            }
            return new IntPtr(-1);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string name, uint access, uint share,
            IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WaitNamedPipeW(string name, int timeoutMs);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetNamedPipeHandleState(IntPtr pipe, ref int mode,
            IntPtr maxCollectionCount, IntPtr collectDataTimeout);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WriteFile(IntPtr file, byte[] buffer, int count,
            out int written, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReadFile(IntPtr file, byte[] buffer, int count,
            out int read, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
