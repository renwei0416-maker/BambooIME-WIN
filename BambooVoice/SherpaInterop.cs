using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace BambooIME
{
    // Managed mirror of the sherpa-onnx C API structs (sherpa-onnx v2.0.4 bindings).
    // Field order must stay identical to the C structs in c-api.h.

    [StructLayout(LayoutKind.Sequential)]
    internal struct SherpaFeatureConfig
    {
        public int SampleRate;
        public int FeatureDim;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SherpaOnlineTransducerModelConfig
    {
        [MarshalAs(UnmanagedType.LPStr)] public string Encoder;
        [MarshalAs(UnmanagedType.LPStr)] public string Decoder;
        [MarshalAs(UnmanagedType.LPStr)] public string Joiner;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SherpaOnlineParaformerModelConfig
    {
        [MarshalAs(UnmanagedType.LPStr)] public string Encoder;
        [MarshalAs(UnmanagedType.LPStr)] public string Decoder;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SherpaOnlineZipformer2CtcModelConfig
    {
        [MarshalAs(UnmanagedType.LPStr)] public string Model;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SherpaOnlineCtcFstDecoderConfig
    {
        [MarshalAs(UnmanagedType.LPStr)] public string Graph;
        public int MaxActive;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SherpaHomophoneReplacerConfig
    {
        [MarshalAs(UnmanagedType.LPStr)] public string DictDir;
        [MarshalAs(UnmanagedType.LPStr)] public string Lexicon;
        [MarshalAs(UnmanagedType.LPStr)] public string RuleFsts;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SherpaNemoCtcModelConfig
    {
        [MarshalAs(UnmanagedType.LPStr)] public string Model;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SherpaToneCtcModelConfig
    {
        [MarshalAs(UnmanagedType.LPStr)] public string Model;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SherpaKaldiModelConfig
    {
        [MarshalAs(UnmanagedType.LPStr)] public string ModelDir;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SherpaOnlineModelConfig
    {
        public SherpaOnlineTransducerModelConfig Transducer;
        public SherpaOnlineParaformerModelConfig Paraformer;
        public SherpaOnlineZipformer2CtcModelConfig Zipformer2Ctc;
        [MarshalAs(UnmanagedType.LPStr)] public string Tokens;
        public int NumThreads;
        [MarshalAs(UnmanagedType.LPStr)] public string Provider;
        public int Debug;
        [MarshalAs(UnmanagedType.LPStr)] public string ModelType;
        [MarshalAs(UnmanagedType.LPStr)] public string ModelingUnit;
        [MarshalAs(UnmanagedType.LPStr)] public string BpeVocab;
        [MarshalAs(UnmanagedType.LPStr)] public string TokensBuf;
        public int TokensBufSize;
        public SherpaNemoCtcModelConfig NemoCtc;
        public SherpaToneCtcModelConfig ToneCtc;
        public SherpaKaldiModelConfig Kaldi;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SherpaOnlineRecognizerConfig
    {
        public SherpaFeatureConfig FeatConfig;
        public SherpaOnlineModelConfig ModelConfig;
        [MarshalAs(UnmanagedType.LPStr)] public string DecodingMethod;
        public int MaxActivePaths;
        public int EnableEndpoint;
        public float Rule1MinTrailingSilence;
        public float Rule2MinTrailingSilence;
        public float Rule3MinUtteranceLength;
        [MarshalAs(UnmanagedType.LPStr)] public string HotwordsFile;
        public float HotwordsScore;
        public SherpaOnlineCtcFstDecoderConfig CtcFstDecoderConfig;
        [MarshalAs(UnmanagedType.LPStr)] public string RuleFsts;
        [MarshalAs(UnmanagedType.LPStr)] public string RuleFars;
        public float BlankPenalty;
        [MarshalAs(UnmanagedType.LPStr)] public string HotwordsBuf;
        public int HotwordsBufSize;
        public SherpaHomophoneReplacerConfig Hr;
    }

    internal static class SherpaNative
    {
        public const string Dll = "sherpa-onnx-c-api";

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr SherpaOnnxCreateOnlineRecognizer(ref SherpaOnlineRecognizerConfig config);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void SherpaOnnxDestroyOnlineRecognizer(IntPtr handle);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr SherpaOnnxCreateOnlineStream(IntPtr handle);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void SherpaOnnxDestroyOnlineStream(IntPtr handle);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void SherpaOnnxOnlineStreamAcceptWaveform(IntPtr handle, int sampleRate, float[] samples, int n);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void SherpaOnnxOnlineStreamInputFinished(IntPtr handle);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int SherpaOnnxIsOnlineStreamReady(IntPtr handle, IntPtr stream);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void SherpaOnnxDecodeOnlineStream(IntPtr handle, IntPtr stream);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr SherpaOnnxGetOnlineStreamResult(IntPtr handle, IntPtr stream);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void SherpaOnnxDestroyOnlineRecognizerResult(IntPtr result);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void SherpaOnnxOnlineStreamReset(IntPtr handle, IntPtr stream);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetShortPathNameW(string longPath, StringBuilder shortPath, uint size);

        /// <summary>sherpa-onnx on Windows expects ANSI paths; map non-ASCII directories to their 8.3 short path.</summary>
        public static string NativePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return path ?? "";
            bool ascii = true;
            for (int i = 0; i < path.Length; i++)
            {
                if (path[i] > 0x7F) { ascii = false; break; }
            }
            if (ascii) return path;
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                uint n = GetShortPathNameW(path, sb, (uint)sb.Capacity);
                if (n > 0 && n < sb.Capacity)
                {
                    string shortPath = sb.ToString();
                    bool ok = true;
                    for (int i = 0; i < shortPath.Length; i++)
                    {
                        if (shortPath[i] > 0x7F) { ok = false; break; }
                    }
                    if (ok) return shortPath;
                }
            }
            catch { }
            return path;
        }
    }

    /// <summary>One streaming sherpa-onnx recognition session (recognizer + stream).</summary>
    public sealed class SherpaSession : IDisposable
    {
        private IntPtr _recognizer;
        private IntPtr _stream;
        private bool _finished;

        public bool HasStream { get { return _stream != IntPtr.Zero; } }

        public void Open(string modelDir, int sensitivity, int numThreads)
        {
            Close();
            if (string.IsNullOrEmpty(modelDir) || !Directory.Exists(modelDir))
                throw new FileNotFoundException("离线语音模型目录不存在。", modelDir);
            string encoder = FindFirst(modelDir, "encoder");
            string decoder = FindFirst(modelDir, "decoder");
            string joiner = FindFirst(modelDir, "joiner");
            string tokens = Path.Combine(modelDir, "tokens.txt");
            if (encoder == null || decoder == null || joiner == null || !File.Exists(tokens))
                throw new FileNotFoundException("离线语音模型文件不完整（需要 encoder / decoder / joiner / tokens.txt）。", modelDir);

            SherpaOnlineRecognizerConfig cfg = new SherpaOnlineRecognizerConfig();
            cfg.FeatConfig.SampleRate = 16000;
            cfg.FeatConfig.FeatureDim = 80;
            cfg.ModelConfig.Transducer.Encoder = SherpaNative.NativePath(encoder);
            cfg.ModelConfig.Transducer.Decoder = SherpaNative.NativePath(decoder);
            cfg.ModelConfig.Transducer.Joiner = SherpaNative.NativePath(joiner);
            cfg.ModelConfig.Paraformer.Encoder = "";
            cfg.ModelConfig.Paraformer.Decoder = "";
            cfg.ModelConfig.Zipformer2Ctc.Model = "";
            cfg.ModelConfig.Tokens = SherpaNative.NativePath(tokens);
            cfg.ModelConfig.NumThreads = Math.Max(1, numThreads);
            cfg.ModelConfig.Provider = "cpu";
            cfg.ModelConfig.Debug = 0;
            cfg.ModelConfig.ModelType = "zipformer2";
            cfg.ModelConfig.ModelingUnit = "cjkchar";
            cfg.ModelConfig.BpeVocab = "";
            cfg.ModelConfig.TokensBuf = "";
            cfg.ModelConfig.TokensBufSize = 0;
            cfg.ModelConfig.NemoCtc.Model = "";
            cfg.ModelConfig.ToneCtc.Model = "";
            cfg.ModelConfig.Kaldi.ModelDir = "";
            cfg.DecodingMethod = "greedy_search";
            int paths = sensitivity < 1 ? 1 : (sensitivity > 10 ? 10 : sensitivity);
            cfg.MaxActivePaths = paths;
            cfg.EnableEndpoint = 0;
            cfg.Rule1MinTrailingSilence = 1.2f;
            cfg.Rule2MinTrailingSilence = 2.4f;
            cfg.Rule3MinUtteranceLength = 20f;
            cfg.HotwordsFile = "";
            cfg.HotwordsScore = 1.5f;
            cfg.CtcFstDecoderConfig.Graph = "";
            cfg.CtcFstDecoderConfig.MaxActive = 3000;
            cfg.RuleFsts = "";
            cfg.RuleFars = "";
            cfg.BlankPenalty = 0f;
            cfg.HotwordsBuf = "";
            cfg.HotwordsBufSize = 0;
            cfg.Hr.DictDir = "";
            cfg.Hr.Lexicon = "";
            cfg.Hr.RuleFsts = "";

            IntPtr recognizer = SherpaNative.SherpaOnnxCreateOnlineRecognizer(ref cfg);
            if (recognizer == IntPtr.Zero)
                throw new InvalidOperationException("无法加载离线语音模型（sherpa-onnx 返回空句柄）。");
            _recognizer = recognizer;
            IntPtr stream = SherpaNative.SherpaOnnxCreateOnlineStream(_recognizer);
            if (stream == IntPtr.Zero)
            {
                SherpaNative.SherpaOnnxDestroyOnlineRecognizer(_recognizer);
                _recognizer = IntPtr.Zero;
                throw new InvalidOperationException("无法创建语音识别流。");
            }
            _stream = stream;
            _finished = false;
        }

        public void Accept(float[] samples, int count)
        {
            if (_stream == IntPtr.Zero || samples == null || count <= 0) return;
            float[] buffer = samples;
            if (count != samples.Length)
            {
                buffer = new float[count];
                Array.Copy(samples, buffer, count);
            }
            SherpaNative.SherpaOnnxOnlineStreamAcceptWaveform(_stream, 16000, buffer, count);
        }

        public void InputFinished()
        {
            if (_stream != IntPtr.Zero)
            {
                SherpaNative.SherpaOnnxOnlineStreamInputFinished(_stream);
                _finished = true;
            }
        }

        public bool IsReady()
        {
            return _recognizer != IntPtr.Zero && _stream != IntPtr.Zero
                && SherpaNative.SherpaOnnxIsOnlineStreamReady(_recognizer, _stream) != 0;
        }

        public void Decode()
        {
            if (_recognizer != IntPtr.Zero && _stream != IntPtr.Zero)
                SherpaNative.SherpaOnnxDecodeOnlineStream(_recognizer, _stream);
        }

        public string GetText()
        {
            if (_recognizer == IntPtr.Zero || _stream == IntPtr.Zero) return "";
            IntPtr result = SherpaNative.SherpaOnnxGetOnlineStreamResult(_recognizer, _stream);
            if (result == IntPtr.Zero) return "";
            try
            {
                IntPtr textPtr = Marshal.ReadIntPtr(result, 0);
                return ReadUtf8(textPtr);
            }
            finally
            {
                SherpaNative.SherpaOnnxDestroyOnlineRecognizerResult(result);
            }
        }

        public void Reset()
        {
            if (_recognizer == IntPtr.Zero) return;
            if (_finished || _stream == IntPtr.Zero)
            {
                // A stream that saw InputFinished cannot be reused: sherpa-onnx raises a native
                // SEH exception on the next AcceptWaveform even after OnlineStreamReset.
                // Start each new dictation on a fresh stream instead (the loaded recognizer is reused).
                IntPtr fresh = SherpaNative.SherpaOnnxCreateOnlineStream(_recognizer);
                if (fresh == IntPtr.Zero) throw new InvalidOperationException("无法创建语音识别流。");
                if (_stream != IntPtr.Zero) SherpaNative.SherpaOnnxDestroyOnlineStream(_stream);
                _stream = fresh;
                _finished = false;
                return;
            }
            SherpaNative.SherpaOnnxOnlineStreamReset(_recognizer, _stream);
        }

        public void Close()
        {
            if (_stream != IntPtr.Zero)
            {
                SherpaNative.SherpaOnnxDestroyOnlineStream(_stream);
                _stream = IntPtr.Zero;
            }
            _finished = false;
            if (_recognizer != IntPtr.Zero)
            {
                SherpaNative.SherpaOnnxDestroyOnlineRecognizer(_recognizer);
                _recognizer = IntPtr.Zero;
            }
        }

        public void Dispose() { Close(); }

        private static string FindFirst(string dir, string prefix)
        {
            string[] files = Directory.GetFiles(dir, prefix + "*.onnx");
            if (files.Length == 0) return null;
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            return files[0];
        }

        private static string ReadUtf8(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return "";
            int len = 0;
            while (Marshal.ReadByte(ptr, len) != 0) len++;
            if (len == 0) return "";
            byte[] bytes = new byte[len];
            Marshal.Copy(ptr, bytes, 0, len);
            return Encoding.UTF8.GetString(bytes);
        }
    }
}
