using System;
using System.Runtime.InteropServices;

namespace BambooIME
{
    /// <summary>Inserts recognized text into the foreground window as Unicode keystrokes.</summary>
    public static class TextInjector
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public INPUTUNION u;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint count, INPUT[] inputs, int size);

        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_UNICODE = 0x0004;

        public static int Send(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            int sent = 0;
            int batch = 32;
            int index = 0;
            while (index < normalized.Length)
            {
                int count = Math.Min(batch, normalized.Length - index);
                INPUT[] inputs = new INPUT[count * 2];
                for (int i = 0; i < count; i++)
                {
                    char c = normalized[index + i];
                    inputs[i * 2] = Key((ushort)c, 0);
                    inputs[i * 2 + 1] = Key((ushort)c, KEYEVENTF_KEYUP);
                }
                INPUT[] buffer = inputs;
                uint done = SendInput((uint)buffer.Length, buffer, Marshal.SizeOf(typeof(INPUT)));
                if (done == 0)
                {
                    // BlockInput can be active while the secure desktop is up.
                    break;
                }
                sent += count;
                index += count;
            }
            return sent;
        }

        private static INPUT Key(ushort scan, uint flags)
        {
            INPUT input = new INPUT();
            input.type = INPUT_KEYBOARD;
            input.u.ki.wVk = 0;
            input.u.ki.wScan = scan;
            input.u.ki.dwFlags = KEYEVENTF_UNICODE | flags;
            input.u.ki.time = 0;
            input.u.ki.dwExtraInfo = IntPtr.Zero;
            return input;
        }
    }
}
