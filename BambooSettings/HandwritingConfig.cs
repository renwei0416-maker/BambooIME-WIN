using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace BambooIME
{
    /// <summary>
    /// 扩展功能·手写板：设置中心与 Win32 WeaselServer 共用的配置契约（纯逻辑，不依赖 WinForms）。
    /// 位置：当前方案数据目录（DataStore.Root\<active profile>，与 bamboo-statusbar.ini
    /// 同目录）下的 bamboo-handwriting.ini，UTF-8 无 BOM，内容形如：
    ///   [handwriting]
    ///   recognition_delay_ms=700
    ///   candidate_count=8
    ///   show_pinyin=1
    ///   pen_width=3
    /// 只保留这四项：手写板随输入法内置，不提供启停开关、模型下载或导入。
    /// </summary>
    public static class HandwritingInfo
    {
        public const string Section = "handwriting";
        public const string FileName = "bamboo-handwriting.ini";

        public const string KeyRecognitionDelayMs = "recognition_delay_ms";
        public const string KeyCandidateCount = "candidate_count";
        public const string KeyShowPinyin = "show_pinyin";
        public const string KeyPenWidth = "pen_width";

        public const int DefaultRecognitionDelayMs = 700;
        public const int MinRecognitionDelayMs = 300;
        public const int MaxRecognitionDelayMs = 1500;
        public const int RecognitionDelayStepMs = 50;

        public const int DefaultCandidateCount = 8;
        public const int MinCandidateCount = 4;
        public const int MaxCandidateCount = 12;

        public const bool DefaultShowPinyin = true;

        public const int DefaultPenWidth = 3;
        public const int MinPenWidth = 1;
        public const int MaxPenWidth = 8;

        /// <summary>配置文件绝对路径（跟随当前方案目录，与状态条等 INI 一致）。</summary>
        public static string ConfigPath
        {
            get
            {
                string profile = DataStore.GetActiveProfile(DataStore.LoadState());
                return Path.Combine(DataStore.Root, DataStore.SanitizeId(profile), FileName);
            }
        }
    }

    /// <summary>
    /// 手写板的四项设置及 INI 读写。读取/解析失败时使用默认值；数值越界按范围夹取；
    /// 识别停顿另按 50ms 步长对齐（写入与读取时都对齐），保证 C++ 端读到的总是合法值。
    /// </summary>
    public sealed class HandwritingSettings
    {
        public int RecognitionDelayMs = HandwritingInfo.DefaultRecognitionDelayMs;
        public int CandidateCount = HandwritingInfo.DefaultCandidateCount;
        public bool ShowPinyin = HandwritingInfo.DefaultShowPinyin;
        public int PenWidth = HandwritingInfo.DefaultPenWidth;

        public static HandwritingSettings Defaults()
        {
            return new HandwritingSettings();
        }

        public HandwritingSettings Clone()
        {
            return (HandwritingSettings)MemberwiseClone();
        }

        /// <summary>把所有字段收进允许范围；停顿对齐到 50ms 步长。</summary>
        public void Normalize()
        {
            RecognitionDelayMs = SnapRecognitionDelay(RecognitionDelayMs);
            if (CandidateCount < HandwritingInfo.MinCandidateCount) CandidateCount = HandwritingInfo.MinCandidateCount;
            if (CandidateCount > HandwritingInfo.MaxCandidateCount) CandidateCount = HandwritingInfo.MaxCandidateCount;
            if (PenWidth < HandwritingInfo.MinPenWidth) PenWidth = HandwritingInfo.MinPenWidth;
            if (PenWidth > HandwritingInfo.MaxPenWidth) PenWidth = HandwritingInfo.MaxPenWidth;
        }

        /// <summary>夹取到 300–1500 并四舍五入到最近的 50ms（300 与 1500 都是 50 的整数倍）。</summary>
        public static int SnapRecognitionDelay(int ms)
        {
            if (ms < HandwritingInfo.MinRecognitionDelayMs) return HandwritingInfo.MinRecognitionDelayMs;
            if (ms > HandwritingInfo.MaxRecognitionDelayMs) return HandwritingInfo.MaxRecognitionDelayMs;
            int step = HandwritingInfo.RecognitionDelayStepMs;
            int snapped = ((ms + step / 2) / step) * step;
            if (snapped < HandwritingInfo.MinRecognitionDelayMs) snapped = HandwritingInfo.MinRecognitionDelayMs;
            if (snapped > HandwritingInfo.MaxRecognitionDelayMs) snapped = HandwritingInfo.MaxRecognitionDelayMs;
            return snapped;
        }

        public static bool TryParseBool(string text, out bool value)
        {
            value = false;
            if (string.IsNullOrEmpty(text)) return false;
            string t = text.Trim();
            if (t == "1" || string.Equals(t, "true", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "yes", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "on", StringComparison.OrdinalIgnoreCase)) { value = true; return true; }
            if (t == "0" || string.Equals(t, "false", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "no", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "off", StringComparison.OrdinalIgnoreCase)) { value = false; return true; }
            return false;
        }

        /// <summary>
        /// 解析 INI 文本。只认 [handwriting] 段；单行格式错误只影响该键（保留默认值），
        /// 数值越界夹取，非数字回退默认值。任何失败都不会抛异常。
        /// </summary>
        public static HandwritingSettings Parse(string text)
        {
            HandwritingSettings s = Defaults();
            if (string.IsNullOrEmpty(text)) return s;
            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            if (normalized.Length > 0 && normalized[0] == '\uFEFF') normalized = normalized.Substring(1);
            string[] lines = normalized.Split('\n');
            bool inSection = false;
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line[0] == ';' || line[0] == '#') continue;
                if (line[0] == '[')
                {
                    int close = line.IndexOf(']');
                    string name = close > 1 ? line.Substring(1, close - 1).Trim() : "";
                    inSection = string.Equals(name, HandwritingInfo.Section, StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (!inSection) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string value = line.Substring(eq + 1).Trim();
                // 去掉行尾注释与成对引号（四项的值都是数字或布尔，不会含这些字符）。
                int comment = value.IndexOfAny(new char[] { ';', '#' });
                if (comment >= 0) value = value.Substring(0, comment).Trim();
                if (value.Length >= 2 &&
                    ((value[0] == '"' && value[value.Length - 1] == '"') || (value[0] == '\'' && value[value.Length - 1] == '\'')))
                    value = value.Substring(1, value.Length - 2).Trim();

                if (string.Equals(key, HandwritingInfo.KeyRecognitionDelayMs, StringComparison.OrdinalIgnoreCase))
                {
                    int v;
                    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) s.RecognitionDelayMs = v;
                }
                else if (string.Equals(key, HandwritingInfo.KeyCandidateCount, StringComparison.OrdinalIgnoreCase))
                {
                    int v;
                    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) s.CandidateCount = v;
                }
                else if (string.Equals(key, HandwritingInfo.KeyShowPinyin, StringComparison.OrdinalIgnoreCase))
                {
                    bool v;
                    if (TryParseBool(value, out v)) s.ShowPinyin = v;
                }
                else if (string.Equals(key, HandwritingInfo.KeyPenWidth, StringComparison.OrdinalIgnoreCase))
                {
                    int v;
                    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) s.PenWidth = v;
                }
            }
            s.Normalize();
            return s;
        }

        /// <summary>按契约顺序输出 INI 文本（[handwriting] + 四个键，CRLF 行尾）。</summary>
        public string SerializeText()
        {
            Normalize();
            StringBuilder sb = new StringBuilder();
            sb.Append('[').Append(HandwritingInfo.Section).Append("]\r\n");
            sb.Append(HandwritingInfo.KeyRecognitionDelayMs).Append('=').Append(RecognitionDelayMs.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            sb.Append(HandwritingInfo.KeyCandidateCount).Append('=').Append(CandidateCount.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            sb.Append(HandwritingInfo.KeyShowPinyin).Append('=').Append(ShowPinyin ? "1" : "0").Append("\r\n");
            sb.Append(HandwritingInfo.KeyPenWidth).Append('=').Append(PenWidth.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            return sb.ToString();
        }

        /// <summary>从默认位置加载；文件不存在或读取失败时返回默认值。</summary>
        public static HandwritingSettings Load()
        {
            return Load(HandwritingInfo.ConfigPath);
        }

        public static HandwritingSettings Load(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return Defaults();
                return Parse(File.ReadAllText(path, Encoding.UTF8));
            }
            catch
            {
                return Defaults();
            }
        }

        /// <summary>
        /// 保存到默认位置（当前方案数据目录\bamboo-handwriting.ini）。成功返回 true；失败不抛异常，
        /// error 给出原因，原配置文件保持不变（临时文件会清理）。
        /// </summary>
        public bool TrySave(out string error)
        {
            return TrySave(HandwritingInfo.ConfigPath, out error);
        }

        public bool TrySave(string path, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(path))
            {
                error = "配置路径为空。";
                return false;
            }
            string temp = path + ".tmp";
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                // 与 VoiceSettings.Save 一致：先写临时文件（UTF-8 无 BOM），再原子替换/移动。
                File.WriteAllText(temp, SerializeText(), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                return false;
            }
        }
    }
}
