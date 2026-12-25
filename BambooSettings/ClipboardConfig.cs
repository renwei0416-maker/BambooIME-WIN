using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace BambooIME
{
    /// <summary>
    /// 扩展功能·剪贴板：设置中心与 Win32 WeaselServer 共用的配置契约（纯逻辑，不依赖 WinForms）。
    /// 位置：当前方案数据目录（DataStore.Root\<active profile>，与手写板配置同目录）下的
    /// clipboard.ini，UTF-8 无 BOM，内容形如：
    ///   [clipboard]
    ///   enabled=1
    ///   max_items=100
    ///   mask_sensitive=1
    ///   sensitive_words=密码,password,口令
    ///   single_line=0
    ///   detect_links=1
    ///   detect_contacts=1
    ///   detect_address=1
    /// 与 WeaselServer\ClipboardStore.cpp 的 LoadClipboardPrefs 保持同一套键名与默认值。
    /// </summary>
    public static class ClipboardInfo
    {
        public const string Section = "clipboard";
        public const string FileName = "clipboard.ini";

        public const string KeyEnabled = "enabled";
        public const string KeyMaxItems = "max_items";
        public const string KeyMaskSensitive = "mask_sensitive";
        public const string KeySensitiveWords = "sensitive_words";
        public const string KeySingleLine = "single_line";
        public const string KeyDetectLinks = "detect_links";
        public const string KeyDetectContacts = "detect_contacts";
        public const string KeyDetectAddress = "detect_address";

        public const bool DefaultEnabled = true;
        public const int DefaultMaxItems = 100;
        public const int MinMaxItems = 20;
        public const int MaxMaxItems = 500;
        public const int MaxItemsStep = 10;

        public const bool DefaultMaskSensitive = true;
        public const string DefaultSensitiveWords = "密码,password,口令";

        public const bool DefaultSingleLine = false;
        public const bool DefaultDetectLinks = true;
        public const bool DefaultDetectContacts = true;
        public const bool DefaultDetectAddress = true;

        /// <summary>配置文件绝对路径（跟随当前方案目录，与手写板等 INI 一致）。</summary>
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
    /// 剪贴板的八项设置及 INI 读写。读取/解析失败时使用默认值；历史上限越界按 20–500 夹取。
    /// </summary>
    public sealed class ClipboardSettings
    {
        public bool Enabled = ClipboardInfo.DefaultEnabled;
        public int MaxItems = ClipboardInfo.DefaultMaxItems;
        public bool MaskSensitive = ClipboardInfo.DefaultMaskSensitive;
        public string SensitiveWords = ClipboardInfo.DefaultSensitiveWords;
        public bool SingleLine = ClipboardInfo.DefaultSingleLine;
        public bool DetectLinks = ClipboardInfo.DefaultDetectLinks;
        public bool DetectContacts = ClipboardInfo.DefaultDetectContacts;
        public bool DetectAddress = ClipboardInfo.DefaultDetectAddress;

        public static ClipboardSettings Defaults()
        {
            return new ClipboardSettings();
        }

        public ClipboardSettings Clone()
        {
            return (ClipboardSettings)MemberwiseClone();
        }

        /// <summary>把所有字段收进允许范围；敏感词去掉首尾空白。</summary>
        public void Normalize()
        {
            if (MaxItems < ClipboardInfo.MinMaxItems) MaxItems = ClipboardInfo.MinMaxItems;
            if (MaxItems > ClipboardInfo.MaxMaxItems) MaxItems = ClipboardInfo.MaxMaxItems;
            SensitiveWords = (SensitiveWords ?? "").Trim();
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
        /// 解析 INI 文本。只认 [clipboard] 段；单行格式错误只影响该键（保留默认值），
        /// 数值越界夹取，非数字回退默认值。任何失败都不会抛异常。
        /// </summary>
        public static ClipboardSettings Parse(string text)
        {
            ClipboardSettings s = Defaults();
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
                    inSection = string.Equals(name, ClipboardInfo.Section, StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (!inSection) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string value = line.Substring(eq + 1).Trim();
                if (string.Equals(key, ClipboardInfo.KeySensitiveWords, StringComparison.OrdinalIgnoreCase))
                {
                    // 敏感词允许包含逗号、分号与 # 之外的所有字符；成对引号去掉。
                    if (value.Length >= 2 &&
                        ((value[0] == '"' && value[value.Length - 1] == '"') || (value[0] == '\'' && value[value.Length - 1] == '\'')))
                        value = value.Substring(1, value.Length - 2).Trim();
                    s.SensitiveWords = value;
                    continue;
                }
                // 去掉行尾注释与成对引号（其余值都是数字或布尔）。
                int comment = value.IndexOfAny(new char[] { ';', '#' });
                if (comment >= 0) value = value.Substring(0, comment).Trim();
                if (value.Length >= 2 &&
                    ((value[0] == '"' && value[value.Length - 1] == '"') || (value[0] == '\'' && value[value.Length - 1] == '\'')))
                    value = value.Substring(1, value.Length - 2).Trim();

                if (string.Equals(key, ClipboardInfo.KeyEnabled, StringComparison.OrdinalIgnoreCase))
                {
                    bool v;
                    if (TryParseBool(value, out v)) s.Enabled = v;
                }
                else if (string.Equals(key, ClipboardInfo.KeyMaxItems, StringComparison.OrdinalIgnoreCase))
                {
                    int v;
                    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) s.MaxItems = v;
                }
                else if (string.Equals(key, ClipboardInfo.KeyMaskSensitive, StringComparison.OrdinalIgnoreCase))
                {
                    bool v;
                    if (TryParseBool(value, out v)) s.MaskSensitive = v;
                }
                else if (string.Equals(key, ClipboardInfo.KeySingleLine, StringComparison.OrdinalIgnoreCase))
                {
                    bool v;
                    if (TryParseBool(value, out v)) s.SingleLine = v;
                }
                else if (string.Equals(key, ClipboardInfo.KeyDetectLinks, StringComparison.OrdinalIgnoreCase))
                {
                    bool v;
                    if (TryParseBool(value, out v)) s.DetectLinks = v;
                }
                else if (string.Equals(key, ClipboardInfo.KeyDetectContacts, StringComparison.OrdinalIgnoreCase))
                {
                    bool v;
                    if (TryParseBool(value, out v)) s.DetectContacts = v;
                }
                else if (string.Equals(key, ClipboardInfo.KeyDetectAddress, StringComparison.OrdinalIgnoreCase))
                {
                    bool v;
                    if (TryParseBool(value, out v)) s.DetectAddress = v;
                }
            }
            s.Normalize();
            return s;
        }

        /// <summary>按契约顺序输出 INI 文本（[clipboard] + 八个键，CRLF 行尾）。</summary>
        public string SerializeText()
        {
            Normalize();
            StringBuilder sb = new StringBuilder();
            sb.Append('[').Append(ClipboardInfo.Section).Append("]\r\n");
            sb.Append(ClipboardInfo.KeyEnabled).Append('=').Append(Enabled ? "1" : "0").Append("\r\n");
            sb.Append(ClipboardInfo.KeyMaxItems).Append('=').Append(MaxItems.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            sb.Append(ClipboardInfo.KeyMaskSensitive).Append('=').Append(MaskSensitive ? "1" : "0").Append("\r\n");
            sb.Append(ClipboardInfo.KeySensitiveWords).Append('=').Append(SensitiveWords ?? "").Append("\r\n");
            sb.Append(ClipboardInfo.KeySingleLine).Append('=').Append(SingleLine ? "1" : "0").Append("\r\n");
            sb.Append(ClipboardInfo.KeyDetectLinks).Append('=').Append(DetectLinks ? "1" : "0").Append("\r\n");
            sb.Append(ClipboardInfo.KeyDetectContacts).Append('=').Append(DetectContacts ? "1" : "0").Append("\r\n");
            sb.Append(ClipboardInfo.KeyDetectAddress).Append('=').Append(DetectAddress ? "1" : "0").Append("\r\n");
            return sb.ToString();
        }

        /// <summary>从默认位置加载；文件不存在或读取失败时返回默认值。</summary>
        public static ClipboardSettings Load()
        {
            return Load(ClipboardInfo.ConfigPath);
        }

        public static ClipboardSettings Load(string path)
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
        /// 保存到默认位置（当前方案数据目录\clipboard.ini）。成功返回 true；失败不抛异常，
        /// error 给出原因，原配置文件保持不变（临时文件会清理）。
        /// </summary>
        public bool TrySave(out string error)
        {
            return TrySave(ClipboardInfo.ConfigPath, out error);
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
