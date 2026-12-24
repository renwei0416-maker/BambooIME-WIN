using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace BambooIME
{
    /// <summary>
    /// 16 kHz / mono / 16-bit PCM microphone capture through winmm waveIn.
    /// A dedicated thread waits on the waveIn event and re-queues finished
    /// buffers, so no wave API is called from inside a wave callback.
    /// </summary>
    public sealed class AudioCapture : IDisposable
    {
        public const int SampleRate = VoiceInfo.SampleRate;
        public const int BytesPerSecond = SampleRate * 2;
        private const int BufferBytes = BytesPerSecond / 5;  // 200 ms per buffer
        private const int BufferCount = 4;

        public event Action<string> Failed;
        /// <summary>Raised on the capture thread with 16-bit mono PCM.</summary>
        public event Action<byte[], int> Data;

        private IntPtr _hwi = IntPtr.Zero;
        private IntPtr _event = IntPtr.Zero;
        private readonly List<IntPtr> _headers = new List<IntPtr>();
        private readonly List<IntPtr> _buffers = new List<IntPtr>();
        private Thread _thread;
        private volatile bool _running;
        private volatile bool _disposed;

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        private const uint WAVE_MAPPER = 0xFFFFFFFF;
        // winmm 的 mmsystem.h：CALLBACK_TYPEMASK = 0x00070000，CALLBACK_WINDOW = 0x00010000，
        // CALLBACK_EVENT = 0x00050000。n15a 起误写成 0x00010000（等于 CALLBACK_WINDOW），
        // waveInOpen 便把这个事件句柄当窗口句柄用，直接返回 MMSYSERR_INVALPARAM (11)——
        // 用户看到的“无法打开麦克风（waveIn 错误 11）”。事件驱动必须用 0x00050000。
        private const uint CALLBACK_EVENT = 0x00050000;
        private const uint WHDR_DONE = 0x00000001;
        private const uint WHDR_PREPARED = 0x00000002;
        private const uint INFINITE = 0xFFFFFFFF;
        private const uint WAIT_OBJECT_0 = 0;
        private const uint WAIT_TIMEOUT = 0x102;

        [DllImport("winmm.dll")]
        private static extern int waveInOpen(out IntPtr hwi, uint device, ref WAVEFORMATEX fmt, IntPtr callback, IntPtr instance, uint flags);
        [DllImport("winmm.dll")]
        private static extern int waveInPrepareHeader(IntPtr hwi, IntPtr header, uint size);
        [DllImport("winmm.dll")]
        private static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr header, uint size);
        [DllImport("winmm.dll")]
        private static extern int waveInAddBuffer(IntPtr hwi, IntPtr header, uint size);
        [DllImport("winmm.dll")]
        private static extern int waveInStart(IntPtr hwi);
        [DllImport("winmm.dll")]
        private static extern int waveInStop(IntPtr hwi);
        [DllImport("winmm.dll")]
        private static extern int waveInReset(IntPtr hwi);
        [DllImport("winmm.dll")]
        private static extern int waveInClose(IntPtr hwi);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateEvent(IntPtr attrs, bool manualReset, bool initialState, string name);
        [DllImport("kernel32.dll")]
        private static extern bool SetEvent(IntPtr handle);
        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        private static int HeaderSize { get { return Marshal.SizeOf(typeof(WAVEHDR)); } }

        public bool Start()
        {
            if (_hwi != IntPtr.Zero) return true;
            _event = CreateEvent(IntPtr.Zero, false, false, null);
            if (_event == IntPtr.Zero) return Fail("无法创建录音事件。");
            WAVEFORMATEX fmt = new WAVEFORMATEX();
            fmt.wFormatTag = 1;  // PCM
            fmt.nChannels = 1;
            fmt.nSamplesPerSec = SampleRate;
            fmt.wBitsPerSample = 16;
            fmt.nBlockAlign = 2;
            fmt.nAvgBytesPerSec = SampleRate * 2;
            fmt.cbSize = 0;
            IntPtr hwi;
            int rc = waveInOpen(out hwi, WAVE_MAPPER, ref fmt, _event, IntPtr.Zero, CALLBACK_EVENT);
            if (rc != 0)
            {
                CloseHandle(_event);
                _event = IntPtr.Zero;
                return Fail(MicError(rc));
            }
            _hwi = hwi;
            bool ok = true;
            for (int i = 0; i < BufferCount && ok; i++)
            {
                IntPtr header = Marshal.AllocHGlobal(HeaderSize);
                ZeroMemory(header, HeaderSize);
                IntPtr data = Marshal.AllocHGlobal(BufferBytes);
                WAVEHDR h = new WAVEHDR();
                h.lpData = data;
                h.dwBufferLength = (uint)BufferBytes;
                Marshal.StructureToPtr(h, header, false);
                _headers.Add(header);
                _buffers.Add(data);
                rc = waveInPrepareHeader(_hwi, header, (uint)HeaderSize);
                ok = rc == 0;
                if (ok)
                {
                    rc = waveInAddBuffer(_hwi, header, (uint)HeaderSize);
                    ok = rc == 0;
                }
                if (!ok)
                {
                    Cleanup();
                    return Fail(MicError(rc));
                }
            }
            rc = waveInStart(_hwi);
            if (rc != 0)
            {
                Cleanup();
                return Fail(MicError(rc));
            }
            _running = true;
            _thread = new Thread(CaptureLoop);
            _thread.IsBackground = true;
            _thread.Name = "BambooVoice.Audio";
            _thread.Start();
            return true;
        }

        public void Stop()
        {
            if (_hwi == IntPtr.Zero) return;
            _running = false;
            SetEvent(_event);
            Thread thread = _thread;
            _thread = null;
            if (thread != null && thread.IsAlive)
            {
                try { thread.Join(1500); } catch { }
            }
            Cleanup();
        }

        private void Cleanup()
        {
            IntPtr hwi = _hwi;
            _hwi = IntPtr.Zero;
            if (hwi != IntPtr.Zero)
            {
                waveInStop(hwi);
                waveInReset(hwi);
                for (int i = 0; i < _headers.Count; i++)
                    waveInUnprepareHeader(hwi, _headers[i], (uint)HeaderSize);
                waveInClose(hwi);
            }
            for (int i = 0; i < _headers.Count; i++) Marshal.FreeHGlobal(_headers[i]);
            for (int i = 0; i < _buffers.Count; i++) Marshal.FreeHGlobal(_buffers[i]);
            _headers.Clear();
            _buffers.Clear();
            if (_event != IntPtr.Zero)
            {
                CloseHandle(_event);
                _event = IntPtr.Zero;
            }
        }

        private void CaptureLoop()
        {
            while (_running)
            {
                uint wait = WaitForSingleObject(_event, 200);
                if (wait != WAIT_OBJECT_0 && wait != WAIT_TIMEOUT) break;
                for (int i = 0; i < _headers.Count; i++)
                {
                    IntPtr header = _headers[i];
                    WAVEHDR h = (WAVEHDR)Marshal.PtrToStructure(header, typeof(WAVEHDR));
                    if ((h.dwFlags & WHDR_DONE) == 0) continue;
                    int bytes = (int)h.dwBytesRecorded;
                    if (bytes > 0 && Data != null && _running)
                    {
                        byte[] copy = new byte[bytes];
                        Marshal.Copy(h.lpData, copy, 0, bytes);
                        try { Data(copy, bytes); } catch { }
                    }
                    if (!_running) break;
                    h.dwBytesRecorded = 0;
                    h.dwFlags &= ~(WHDR_DONE | WHDR_PREPARED);
                    Marshal.StructureToPtr(h, header, false);
                    waveInPrepareHeader(_hwi, header, (uint)HeaderSize);
                    waveInAddBuffer(_hwi, header, (uint)HeaderSize);
                }
            }
        }

        private static void ZeroMemory(IntPtr pointer, int length)
        {
            for (int i = 0; i < length; i++) Marshal.WriteByte(pointer, i, 0);
        }

        private static string MicError(int code)
        {
            // winmm 错误码：2 MMSYSERR_BADDEVICEID / 4 MMSYSERR_ALLOCATED / 6 MMSYSERR_NODRIVER /
            // 11 MMSYSERR_INVALPARAM / 32 WAVERR_BADFORMAT。5 是 MMSYSERR_INVALHANDLE，
            // 与录音格式无关（n15a4 一并纠正）。
            if (code == 2) return "未找到可用的录音设备。";
            if (code == 4) return "麦克风正被其他程序占用。";
            if (code == 6) return "未找到可用的音频输入驱动。";
            if (code == 11) return "录音参数无效（waveIn 错误 11）。";
            if (code == 32) return "麦克风不支持 16 kHz 单声道 16 位录音。";
            return "无法打开麦克风（waveIn 错误 " + code + "）。";
        }

        private bool Fail(string message)
        {
            Action<string> handler = Failed;
            if (handler != null) handler(message);
            return false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
        }
    }
}
