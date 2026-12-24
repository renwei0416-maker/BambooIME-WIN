using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace BambooIME
{
    /// <summary>
    /// 扩展功能·语音输入：设置中心（BambooSettings）与语音宿主（BambooVoice）共用的常量与纯逻辑。
    /// 这个文件会同时编进两个 exe，不能依赖 WinForms 或其它页面类型。
    /// 离线模型与安卓版保持一致：480ms 流式 Zipformer 中英标点模型（sherpa-onnx）。
    /// </summary>
    public static class VoiceInfo
    {
        public const string ConfigVersion = "1";
        public const string ModelId = "sherpa-480ms";
        public const string ModelTitle = "离线模型 · Sherpa 480ms";
        public const string ModelArchiveName = "sherpa-onnx-x-asr-480ms-streaming-zipformer-transducer-zh-en-punct-2026-06-05.tar.bz2";
        public const long ModelArchiveSize = 584120230L;
        public const string ModelArchiveSha256 = "7e82f0a26f2bf8630141ebec658760b0fa585575fea2fee3d8edc4d3cb637b88";
        public const string ModelReleaseTag = "voice-models-x-asr-2026-06-05";
        public const string ModelRepoFile = "voice-models-x-asr-2026-06-05";

        public const string GitHubBase = "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/";
        public const string CnbBase = "https://cnb.cool/renwei.co/BambooIME/-/releases/download/" + ModelReleaseTag + "/";

        public const int SampleRate = 16000;
        public const int ChunkMs = 480;
        public const int ChunkSamples = 7680;
        public const double NoiseThreshold = 0.02;
        public const int PartialMinIntervalMs = 120;
        // 960 ms of trailing silence: measured against the bundled 480 ms model's own test WAVs,
        // a single 480 ms chunk lets the last character be dropped (e.g. "星期三" -> "星期").
        public const int TailFlushMs = 960;
        public const int NumThreads = 2;
        public const int MaxDecodeLoopsPerChunk = 64;
        public const int MaxFinalDecodeLoops = 512;
        public const int MaxFinalWaitMs = 2500;
        public const string DefaultHotkey = "Ctrl+Alt+V";
        public const string EngineOffline = "offline";
        public const string EngineDoubaoOfficial = "doubao-official";
        public const string EngineDoubaoFree = "doubao-free";
        public const string CommitPanel = "panel";   // 识别中只在悬浮预览窗显示，结束时一次性上屏
        public const string CommitDirect = "direct"; // 识别中把稳定文字实时键入当前窗口
        public const string DoubaoEndpoint = "wss://openspeech.bytedance.com/api/v3/sauc/bigmodel_async";
        public const string DoubaoFreeWsUrl = "wss://frontier-audio-ime-ws.doubao.com/ocean/api/v1/ws";
        public const string DoubaoFreeRegisterUrl = "https://log-klink.zijieapi.com/service/2/device_register/";
        public const string DoubaoDefaultResourceId = "volc.seedasr.sauc.duration";
        public const int DefaultSensitivity = 5;
        public const int MinSensitivity = 1;
        public const int MaxSensitivity = 10;
        public const long ApproxDiskBytes = 1500L * 1024L * 1024L;

        public static readonly string[] DownloadUrls =
        {
            CnbBase + ModelArchiveName,
            GitHubBase + ModelArchiveName
        };

        public static string FormatBytes(long bytes)
        {
            if (bytes < 0) bytes = 0;
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024L * 1024L) return (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
            if (bytes < 1024L * 1024L * 1024L) return (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
            return (bytes / 1073741824.0).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
        }
    }

    /// <summary>数据根解析：与 DataStore.Root 保持同一规则（环境变量 → 注册表 → %APPDATA%\BambooIME）。</summary>
    public static class VoicePaths
    {
        public static string Root
        {
            get
            {
                string env = Environment.GetEnvironmentVariable("BAMBOOIME_ROOT");
                if (!string.IsNullOrEmpty(env))
                {
                    try { return Path.GetFullPath(Environment.ExpandEnvironmentVariables(env.Trim().Trim('"'))); }
                    catch { }
                }
                string saved = null;
                try
                {
                    using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\BambooIME", false))
                    {
                        if (key != null) saved = key.GetValue("BambooRoot") as string;
                    }
                }
                catch { }
                if (!string.IsNullOrEmpty(saved))
                {
                    try { return Path.GetFullPath(Environment.ExpandEnvironmentVariables(saved.Trim().Trim('"'))); }
                    catch { }
                }
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BambooIME");
            }
        }

        public static string InternalDir { get { return Path.Combine(Root, ".bamboo"); } }
        public static string LogsDir { get { return Path.Combine(InternalDir, "logs"); } }
        public static string VoiceDir { get { return Path.Combine(InternalDir, "voice"); } }
        public static string SettingsPath { get { return Path.Combine(VoiceDir, "voice.json"); } }
        public static string ModelsDir { get { return Path.Combine(VoiceDir, "models"); } }
        public static string ModelDir { get { return Path.Combine(ModelsDir, VoiceInfo.ModelId); } }
        public static string ModelManifestPath { get { return Path.Combine(ModelDir, "model.json"); } }
        public static string DownloadsDir { get { return Path.Combine(VoiceDir, "downloads"); } }
        public static string DeviceCachePath { get { return Path.Combine(VoiceDir, "doubao-device.json"); } }
    }

    public sealed class VoiceSettings
    {
        public string Engine = "offline";
        public bool HotkeyEnabled = true;
        public string Hotkey = VoiceInfo.DefaultHotkey;
        public int Sensitivity = VoiceInfo.DefaultSensitivity;
        // n15b：上屏方式（panel = 结束时一次性上屏，direct = 边识别边直接上屏）
        public string CommitMode = VoiceInfo.CommitPanel;
        // 豆包在线语音（官方 API 需要用户自填 API Key；免 Key 通道不需要）
        public string DoubaoBackend = "official";
        public string DoubaoResourceId = VoiceInfo.DoubaoDefaultResourceId;
        public string DoubaoApiKeyProtected = "";

        public static VoiceSettings Defaults() { return new VoiceSettings(); }

        public VoiceSettings Clone()
        {
            return (VoiceSettings)MemberwiseClone();
        }

        public void Normalize()
        {
            if (Engine != "offline" && Engine != "doubao-official" && Engine != "doubao-free") Engine = "offline";
            if (CommitMode != VoiceInfo.CommitPanel && CommitMode != VoiceInfo.CommitDirect) CommitMode = VoiceInfo.CommitPanel;
            if (string.IsNullOrWhiteSpace(Hotkey)) Hotkey = VoiceInfo.DefaultHotkey;
            HotkeySpec parsed;
            if (!VoiceHotkeys.TryParse(Hotkey, out parsed)) Hotkey = VoiceInfo.DefaultHotkey;
            else Hotkey = VoiceHotkeys.Format(parsed);
            if (Sensitivity < VoiceInfo.MinSensitivity) Sensitivity = VoiceInfo.MinSensitivity;
            if (Sensitivity > VoiceInfo.MaxSensitivity) Sensitivity = VoiceInfo.MaxSensitivity;
            if (DoubaoBackend != "official" && DoubaoBackend != "free") DoubaoBackend = "official";
            if (string.IsNullOrEmpty(DoubaoResourceId)) DoubaoResourceId = VoiceInfo.DoubaoDefaultResourceId;
            if (DoubaoApiKeyProtected == null) DoubaoApiKeyProtected = "";
        }

        public static VoiceSettings FromDictionary(Dictionary<string, object> data)
        {
            VoiceSettings s = Defaults();
            if (data == null) return s;
            s.Engine = JsonUtil.Str(data, "engine", s.Engine);
            s.HotkeyEnabled = BoolValue(data, "hotkey_enabled", s.HotkeyEnabled);
            s.Hotkey = JsonUtil.Str(data, "hotkey", s.Hotkey);
            s.Sensitivity = JsonUtil.Int(data, "sensitivity", s.Sensitivity);
            s.CommitMode = JsonUtil.Str(data, "commit_mode", s.CommitMode);
            s.DoubaoBackend = JsonUtil.Str(data, "doubao_backend", s.DoubaoBackend);
            s.DoubaoResourceId = JsonUtil.Str(data, "doubao_resource_id", s.DoubaoResourceId);
            s.DoubaoApiKeyProtected = JsonUtil.Str(data, "doubao_api_key", s.DoubaoApiKeyProtected);
            s.Normalize();
            return s;
        }

        public Dictionary<string, object> ToDictionary()
        {
            Dictionary<string, object> data = new Dictionary<string, object>();
            data["version"] = VoiceInfo.ConfigVersion;
            data["engine"] = Engine;
            data["hotkey_enabled"] = HotkeyEnabled;
            data["hotkey"] = Hotkey;
            data["sensitivity"] = Sensitivity;
            data["commit_mode"] = CommitMode;
            data["doubao_backend"] = DoubaoBackend;
            data["doubao_resource_id"] = DoubaoResourceId;
            data["doubao_api_key"] = DoubaoApiKeyProtected ?? "";
            return data;
        }

        public static VoiceSettings Load()
        {
            try
            {
                string path = VoicePaths.SettingsPath;
                if (!File.Exists(path)) return Defaults();
                return FromDictionary(JsonUtil.Parse(File.ReadAllText(path, Encoding.UTF8)));
            }
            catch { return Defaults(); }
        }

        public void Save()
        {
            Directory.CreateDirectory(VoicePaths.VoiceDir);
            string path = VoicePaths.SettingsPath;
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonUtil.Serialize(ToDictionary()), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }

        private static bool BoolValue(Dictionary<string, object> data, string key, bool fallback)
        {
            object value;
            if (data == null || !data.TryGetValue(key, out value) || value == null) return fallback;
            if (value is bool) return (bool)value;
            string text = Convert.ToString(value);
            return string.Equals(text, "true", StringComparison.OrdinalIgnoreCase) || text == "1";
        }
    }

    /// <summary>豆包官方 API Key 的本地保护：DPAPI（当前 Windows 用户），落盘只存密文。</summary>
    public static class VoiceSecrets
    {
        private const string Prefix = "dpapi:";
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("BambooIME.Voice.Doubao.v1");

        public static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            try
            {
                byte[] data = Encoding.UTF8.GetBytes(plain);
                byte[] cipher = ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);
                return Prefix + Convert.ToBase64String(cipher);
            }
            catch { return ""; }
        }

        public static string Unprotect(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return "";
            if (!stored.StartsWith(Prefix, StringComparison.Ordinal)) return stored;
            try
            {
                byte[] cipher = Convert.FromBase64String(stored.Substring(Prefix.Length));
                byte[] data = ProtectedData.Unprotect(cipher, Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(data);
            }
            catch { return ""; }
        }
    }

    [Flags]
    public enum HotkeyModifiers
    {
        None = 0,
        Alt = 1,
        Ctrl = 2,
        Shift = 4,
        Win = 8
    }

    public sealed class HotkeySpec
    {
        public HotkeyModifiers Modifiers;
        public int VirtualKey;
        public string KeyName;
        public override string ToString() { return VoiceHotkeys.Format(this); }
    }

    /// <summary>全局热键文本与虚拟键的互相转换（"Ctrl+Alt+V" 形式）。</summary>
    public static class VoiceHotkeys
    {
        public const int VkEscape = 0x1B;
        private static readonly Dictionary<string, int> NamedKeys = BuildNamedKeys();

        private static Dictionary<string, int> BuildNamedKeys()
        {
            Dictionary<string, int> map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (char c = 'A'; c <= 'Z'; c++) map[c.ToString()] = (int)c;
            for (char c = '0'; c <= '9'; c++) map[c.ToString()] = (int)c;
            for (int i = 1; i <= 24; i++) map["F" + i.ToString(CultureInfo.InvariantCulture)] = 0x70 + i - 1;
            map["Space"] = 0x20;
            return map;
        }

        public static string NameForVirtualKey(int vk)
        {
            if (vk >= 'A' && vk <= 'Z') return ((char)vk).ToString();
            if (vk >= '0' && vk <= '9') return ((char)vk).ToString();
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x70 + 1).ToString(CultureInfo.InvariantCulture);
            if (vk == 0x20) return "Space";
            return null;
        }

        public static string Format(HotkeySpec spec)
        {
            if (spec == null) return "";
            List<string> parts = new List<string>();
            if ((spec.Modifiers & HotkeyModifiers.Ctrl) != 0) parts.Add("Ctrl");
            if ((spec.Modifiers & HotkeyModifiers.Alt) != 0) parts.Add("Alt");
            if ((spec.Modifiers & HotkeyModifiers.Shift) != 0) parts.Add("Shift");
            if ((spec.Modifiers & HotkeyModifiers.Win) != 0) parts.Add("Win");
            string name = spec.KeyName;
            if (string.IsNullOrEmpty(name)) name = NameForVirtualKey(spec.VirtualKey) ?? "";
            parts.Add(name);
            return string.Join("+", parts.ToArray());
        }

        public static bool TryParse(string text, out HotkeySpec spec)
        {
            spec = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string[] parts = text.Split(new char[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return false;
            HotkeyModifiers mods = HotkeyModifiers.None;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                string m = parts[i].Trim().ToLowerInvariant();
                if (m == "ctrl" || m == "control") mods |= HotkeyModifiers.Ctrl;
                else if (m == "alt") mods |= HotkeyModifiers.Alt;
                else if (m == "shift") mods |= HotkeyModifiers.Shift;
                else if (m == "win" || m == "meta" || m == "windows") mods |= HotkeyModifiers.Win;
                else return false;
            }
            string keyName = parts[parts.Length - 1].Trim();
            int vk;
            if (!NamedKeys.TryGetValue(keyName, out vk)) return false;
            if (vk == VkEscape) return false;
            // 必须包含 Ctrl / Alt / Win 中至少一个，避免占用普通打字按键。
            if ((mods & (HotkeyModifiers.Ctrl | HotkeyModifiers.Alt | HotkeyModifiers.Win)) == 0) return false;
            spec = new HotkeySpec { Modifiers = mods, VirtualKey = vk, KeyName = NameForVirtualKey(vk) };
            return true;
        }

        public static bool TryFromKey(int keyCode, bool ctrl, bool alt, bool shift, bool win, out HotkeySpec spec)
        {
            spec = null;
            int vk = keyCode & 0xFFFF;
            // Keys 枚举里字母/数字是大写 ASCII；避免误把 Shift+1 之类的按键码当作数字。
            string name = NameForVirtualKey(vk);
            if (name == null) return false;
            if (ctrl || alt || shift || win)
            {
                // 字符键需要 Shift 才能产生大写字母/符号的键盘布局下，keyCode 为数字键 (0x31-0x39) 时不作为热键。
                // 这里只接受与 NameForVirtualKey 一致的直接键码。
            }
            HotkeyModifiers mods = HotkeyModifiers.None;
            if (ctrl) mods |= HotkeyModifiers.Ctrl;
            if (alt) mods |= HotkeyModifiers.Alt;
            if (shift) mods |= HotkeyModifiers.Shift;
            if (win) mods |= HotkeyModifiers.Win;
            if ((mods & (HotkeyModifiers.Ctrl | HotkeyModifiers.Alt | HotkeyModifiers.Win)) == 0) return false;
            spec = new HotkeySpec { Modifiers = mods, VirtualKey = vk, KeyName = name };
            return true;
        }
    }

    /// <summary>候选/定稿文本清理：去掉中日韩字符之间被识别模型插入的多余空格。</summary>
    public static class VoiceText
    {
        public static bool IsCjk(char c)
        {
            return (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF) || (c >= 0xF900 && c <= 0xFAFF)
                || (c >= 0x3040 && c <= 0x30FF) || (c >= 0xAC00 && c <= 0xD7AF)
                || (c >= 0x3000 && c <= 0x303F) || (c >= 0xFF00 && c <= 0xFFEF)
                || c == '\u2018' || c == '\u2019' || c == '\u201C' || c == '\u201D' || c == '\u2014' || c == '\u2026';
        }

        public static string NormalizeCjkSpacing(string input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            string text = input.Replace("\r\n", "\n").Replace('\r', '\n');
            StringBuilder collapsed = new StringBuilder(text.Length);
            bool lastSpace = false;
            foreach (char c in text)
            {
                if (c == ' ' || c == '\t')
                {
                    if (!lastSpace) collapsed.Append(' ');
                    lastSpace = true;
                }
                else
                {
                    collapsed.Append(c);
                    lastSpace = false;
                }
            }
            string s = collapsed.ToString();
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == ' ' && sb.Length > 0 && i + 1 < s.Length)
                {
                    char prev = sb[sb.Length - 1];
                    char next = s[i + 1];
                    // 只去掉中日韩字符之间多余的词间空格；CJK 与拉丁文/数字之间保留一个空格（"我用 Python 写"）。
                    if (IsCjk(prev) && IsCjk(next)) continue;
                }
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }
    }

    /// <summary>录音/重采样等音频纯逻辑：设备若非 16k 单声道，先混为单声道再线性重采样到 16k。</summary>
    public static class VoiceAudio
    {
        public static float[] Pcm16ToFloat(byte[] data, int offset, int length)
        {
            int count = Math.Max(0, length / 2);
            float[] result = new float[count];
            for (int i = 0; i < count; i++)
            {
                short s = (short)(data[offset + i * 2] | (data[offset + i * 2 + 1] << 8));
                result[i] = s / 32768f;
            }
            return result;
        }

        public static float[] ToMono(float[] interleaved, int channels)
        {
            if (interleaved == null) return new float[0];
            if (channels <= 1) return (float[])interleaved.Clone();
            int frames = interleaved.Length / channels;
            float[] mono = new float[frames];
            for (int i = 0; i < frames; i++)
            {
                float sum = 0;
                for (int c = 0; c < channels; c++) sum += interleaved[i * channels + c];
                mono[i] = sum / channels;
            }
            return mono;
        }

        public static float[] ResampleLinear(float[] mono, int sourceRate, int targetRate)
        {
            if (mono == null || mono.Length == 0 || sourceRate <= 0) return new float[0];
            if (sourceRate == targetRate || targetRate <= 0) return (float[])mono.Clone();
            double ratio = (double)sourceRate / targetRate;
            int outCount = (int)Math.Floor(mono.Length / ratio);
            float[] output = new float[Math.Max(0, outCount)];
            for (int i = 0; i < output.Length; i++)
            {
                double pos = i * ratio;
                int idx = (int)pos;
                float frac = (float)(pos - idx);
                float a = mono[Math.Min(idx, mono.Length - 1)];
                float b = mono[Math.Min(idx + 1, mono.Length - 1)];
                output[i] = a + (b - a) * frac;
            }
            return output;
        }

        public static float[] ConvertTo16kMono(float[] interleaved, int channels, int sampleRate)
        {
            float[] mono = ToMono(interleaved, channels);
            return ResampleLinear(mono, sampleRate, VoiceInfo.SampleRate);
        }

        public static double Rms(float[] samples)
        {
            if (samples == null || samples.Length == 0) return 0;
            double sum = 0;
            for (int i = 0; i < samples.Length; i++) sum += (double)samples[i] * samples[i];
            return Math.Sqrt(sum / samples.Length);
        }

        public static bool IsSilent(float[] samples, double threshold)
        {
            return Rms(samples) < threshold;
        }
    }

    /// <summary>离线模型落盘后的最小校验：不依赖清单内容格式，按关键文件判断。</summary>
    public static class VoiceModels
    {
        public static string FindModelFile(string prefix)
        {
            try
            {
                if (!Directory.Exists(VoicePaths.ModelDir)) return null;
                string[] files = Directory.GetFiles(VoicePaths.ModelDir, prefix + "*.onnx");
                if (files.Length == 0) return null;
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                return files[0];
            }
            catch { return null; }
        }

        public static bool IsInstalled()
        {
            try
            {
                if (!File.Exists(VoicePaths.ModelManifestPath)) return false;
                string[] prefixes = { "encoder", "decoder", "joiner" };
                foreach (string prefix in prefixes)
                {
                    string file = FindModelFile(prefix);
                    if (file == null || new FileInfo(file).Length <= 0) return false;
                }
                string tokens = Path.Combine(VoicePaths.ModelDir, "tokens.txt");
                return File.Exists(tokens) && new FileInfo(tokens).Length > 0;
            }
            catch { return false; }
        }

        /// <summary>在解压目录中寻找同时含 encoder / decoder / joiner / tokens 的完整模型目录（测试与解压共用）。</summary>
        public static string FindCompleteDirectory(string root)
        {
            try
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return null;
                List<string> candidates = new List<string>();
                candidates.Add(root);
                candidates.AddRange(Directory.GetDirectories(root, "*", SearchOption.AllDirectories));
                candidates.Sort(StringComparer.OrdinalIgnoreCase);
                foreach (string dir in candidates)
                {
                    bool ok = File.Exists(Path.Combine(dir, "tokens.txt"));
                    if (!ok) continue;
                    string[] prefixes = { "encoder", "decoder", "joiner" };
                    foreach (string prefix in prefixes)
                    {
                        if (Directory.GetFiles(dir, prefix + "*.onnx").Length == 0) { ok = false; break; }
                    }
                    if (ok) return dir;
                }
            }
            catch { }
            return null;
        }

        /// <summary>需要从解压目录复制到最终模型目录的文件名（关键模型文件与同目录的附带说明）。</summary>
        public static string[] FilesToInstall(string sourceDir)
        {
            if (string.IsNullOrEmpty(sourceDir) || !Directory.Exists(sourceDir)) return new string[0];
            List<string> keep = new List<string>();
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string name = Path.GetFileName(file);
                string ext = Path.GetExtension(name).ToLowerInvariant();
                if (ext == ".onnx" || string.Equals(name, "tokens.txt", StringComparison.OrdinalIgnoreCase))
                    keep.Add(name);
            }
            keep.Sort(StringComparer.OrdinalIgnoreCase);
            return keep.ToArray();
        }
    }
}
