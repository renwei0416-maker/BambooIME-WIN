using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace BambooIME
{
    /// <summary>
    /// 扩展功能·截图：设置中心与 Win32 WeaselServer 共用的配置契约（纯逻辑，不依赖 WinForms）。
    /// 位置：当前方案数据目录（DataStore.Root\&lt;active profile&gt;，与剪贴板、手写板同一目录）下的
    /// screenshot.ini，UTF-8 无 BOM，内容形如：
    ///   [screenshot]
    ///   default_action=copy
    ///   save_dir=
    /// 与 WeaselServer\ScreenshotCapture.cpp 的 LoadScreenshotSettings / SaveScreenshotSettings
    /// 保持同一套段名、键名与默认值：default_action 取 copy 或 save（未知值按 copy）；
    /// save_dir 留空表示默认目录（%USERPROFILE%\Pictures\BambooIME）。
    /// </summary>
    public static class ScreenshotInfo
    {
        public const string Section = "screenshot";
        public const string FileName = "screenshot.ini";

        public const string KeyDefaultAction = "default_action";
        public const string KeySaveDir = "save_dir";

        public const string ActionCopy = "copy";
        public const string ActionSave = "save";

        public const bool DefaultIsSave = false;
        public const string DefaultSaveDir = "";

        /// <summary>配置文件绝对路径（跟随当前方案目录，与手写板、剪贴板等 INI 一致）。</summary>
        public static string ConfigPath
        {
            get
            {
                string profile = DataStore.GetActiveProfile(DataStore.LoadState());
                return Path.Combine(DataStore.Root, DataStore.SanitizeId(profile), FileName);
            }
        }

        /// <summary>出厂默认保存目录：&lt;我的图片&gt;\BambooIME（与 Android 的 Pictures/BambooIME 对齐）。</summary>
        public static string DefaultSaveDirectory()
        {
            string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (string.IsNullOrEmpty(pictures)) pictures = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(pictures)) pictures = Environment.GetEnvironmentVariable("USERPROFILE") ?? "";
            if (string.IsNullOrEmpty(pictures)) pictures = ".";
            return Path.Combine(pictures, "BambooIME");
        }
    }

    /// <summary>
    /// 截图的两项设置及 INI 读写。读取/解析失败时使用默认值；保存目录空白时按留空（默认目录）处理。
    /// </summary>
    public sealed class ScreenshotSettings
    {
        /// <summary>false=复制到剪贴板（默认）；true=保存为图片。决定 Enter 与双击选区的默认动作。</summary>
        public bool DefaultIsSave = ScreenshotInfo.DefaultIsSave;
        /// <summary>保存目录；留空表示默认目录（见 ScreenshotInfo.DefaultSaveDirectory）。</summary>
        public string SaveDir = ScreenshotInfo.DefaultSaveDir;

        public static ScreenshotSettings Defaults()
        {
            return new ScreenshotSettings();
        }

        public ScreenshotSettings Clone()
        {
            return (ScreenshotSettings)MemberwiseClone();
        }

        /// <summary>去掉首尾空白与成对的引号（与 C++ 侧 StripQuotes 一致）。</summary>
        public void Normalize()
        {
            string value = (SaveDir ?? "").Trim();
            if (value.Length >= 2 &&
                ((value[0] == '"' && value[value.Length - 1] == '"') || (value[0] == '\'' && value[value.Length - 1] == '\'')))
                value = value.Substring(1, value.Length - 2).Trim();
            SaveDir = value;
        }

        /// <summary>
        /// 校验保存目录：留空合法（使用默认目录）；否则必须是指向绝对路径的合法路径
        /// （允许 %USERPROFILE% 等环境变量）。合法返回 true；不合法时 error 给出原因。
        /// </summary>
        public static bool TryValidateSaveDir(string saveDir, out string error)
        {
            error = null;
            string value = (saveDir ?? "").Trim();
            if (value.Length >= 2 &&
                ((value[0] == '"' && value[value.Length - 1] == '"') || (value[0] == '\'' && value[value.Length - 1] == '\'')))
                value = value.Substring(1, value.Length - 2).Trim();
            if (value.Length == 0) return true;
            if (value.IndexOfAny(new char[] { '\r', '\n', '\t' }) >= 0)
            {
                error = "保存位置不能包含换行或制表符。";
                return false;
            }
            string expanded;
            try { expanded = Environment.ExpandEnvironmentVariables(value); }
            catch { expanded = value; }
            expanded = expanded.Trim();
            if (expanded.Length >= 2 &&
                ((expanded[0] == '"' && expanded[expanded.Length - 1] == '"') || (expanded[0] == '\'' && expanded[expanded.Length - 1] == '\'')))
                expanded = expanded.Substring(1, expanded.Length - 2).Trim();
            if (expanded.Length == 0)
            {
                error = "保存位置无效：展开环境变量后为空。";
                return false;
            }
            // 先查非法字符再调用 Path.IsPathRooted：.NET Framework 的 IsPathRooted 遇到非法字符会抛异常。
            // 跳过盘符（"C:"）后检查；目录分隔符本身合法。
            int start = expanded.Length >= 2 && expanded[1] == ':' ? 2 : 0;
            foreach (char ch in expanded.Substring(start))
            {
                if (ch == '\\' || ch == '/') continue;
                if (ch < 32 || ch == '<' || ch == '>' || ch == '"' || ch == '|' || ch == '?' || ch == '*')
                {
                    error = "保存位置包含非法字符：" + ch;
                    return false;
                }
            }
            // 只拒绝明显不完整的卷（如 "C:"、"C:foo"）；不要求目录此刻已存在（保存时自动创建）。
            if (expanded.Length <= 2 || expanded.TrimEnd('\\', '/').Length <= 2 ||
                (expanded[1] == ':' && expanded[2] != '\\' && expanded[2] != '/'))
            {
                error = "保存位置不完整，请填写完整的文件夹路径（如 D:\\截图）。";
                return false;
            }
            if (!IsRootedSafe(expanded))
            {
                error = "保存位置必须是绝对路径（例如 D:\\截图），或留空使用默认目录。";
                return false;
            }
            try
            {
                string full = Path.GetFullPath(expanded);
                if (string.IsNullOrEmpty(full))
                {
                    error = "保存位置无效。";
                    return false;
                }
                if (IsReservedName(full))
                {
                    error = "保存位置使用了系统保留的设备名（如 CON、PRN、NUL）。";
                    return false;
                }
            }
            catch (Exception ex)
            {
                error = "保存位置无效：" + ex.Message;
                return false;
            }
            return true;
        }

        /// <summary>Path.IsPathRooted 在 .NET Framework 遇到非法字符会抛异常；这里统一吞掉并按“非绝对路径”处理。</summary>
        private static bool IsRootedSafe(string path)
        {
            try { return path.Length > 0 && Path.IsPathRooted(path); }
            catch { return false; }
        }

        private static bool IsReservedName(string full)
        {
            // 只检查路径最后一级是否为 Windows 保留设备名（不检查盘符与已存在的系统目录）。
            string trimmed = full.TrimEnd('\\', '/');
            int slash = trimmed.LastIndexOfAny(new char[] { '\\', '/' });
            string name = slash >= 0 ? trimmed.Substring(slash + 1) : trimmed;
            if (name.Length == 0) return false;
            int dot = name.IndexOf('.');
            if (dot >= 0) name = name.Substring(0, dot);
            name = name.Trim().ToUpperInvariant();
            if (name == "CON" || name == "PRN" || name == "AUX" || name == "NUL") return true;
            if (name.Length == 4 && (name.StartsWith("COM") || name.StartsWith("LPT")) && name[3] >= '1' && name[3] <= '9') return true;
            return false;
        }

        /// <summary>实际生效的保存目录：留空/非法时回落到默认目录；展开环境变量并去掉成对引号。</summary>
        public string ResolveSaveDirectory()
        {
            string value = (SaveDir ?? "").Trim();
            if (value.Length >= 2 &&
                ((value[0] == '"' && value[value.Length - 1] == '"') || (value[0] == '\'' && value[value.Length - 1] == '\'')))
                value = value.Substring(1, value.Length - 2).Trim();
            if (value.Length == 0) return ScreenshotInfo.DefaultSaveDirectory();
            string expanded;
            try { expanded = Environment.ExpandEnvironmentVariables(value); }
            catch { expanded = value; }
            expanded = expanded.Trim();
            if (expanded.Length >= 2 &&
                ((expanded[0] == '"' && expanded[expanded.Length - 1] == '"') || (expanded[0] == '\'' && expanded[expanded.Length - 1] == '\'')))
                expanded = expanded.Substring(1, expanded.Length - 2).Trim();
            if (expanded.Length == 0 || !IsRootedSafe(expanded)) return ScreenshotInfo.DefaultSaveDirectory();
            return expanded;
        }

        /// <summary>
        /// 解析 INI 文本。只认 [screenshot] 段；default_action 只接受 copy / save（其它值保留默认），
        /// save_dir 去掉成对引号并去首尾空白。任何失败都不会抛异常。
        /// </summary>
        public static ScreenshotSettings Parse(string text)
        {
            ScreenshotSettings s = Defaults();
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
                    inSection = string.Equals(name, ScreenshotInfo.Section, StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (!inSection) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string value = line.Substring(eq + 1).Trim();
                if (value.Length >= 2 &&
                    ((value[0] == '"' && value[value.Length - 1] == '"') || (value[0] == '\'' && value[value.Length - 1] == '\'')))
                    value = value.Substring(1, value.Length - 2).Trim();
                if (string.Equals(key, ScreenshotInfo.KeyDefaultAction, StringComparison.OrdinalIgnoreCase))
                {
                    if (string.Equals(value, ScreenshotInfo.ActionSave, StringComparison.OrdinalIgnoreCase)) s.DefaultIsSave = true;
                    else if (string.Equals(value, ScreenshotInfo.ActionCopy, StringComparison.OrdinalIgnoreCase)) s.DefaultIsSave = false;
                }
                else if (string.Equals(key, ScreenshotInfo.KeySaveDir, StringComparison.OrdinalIgnoreCase))
                {
                    s.SaveDir = value;
                }
            }
            s.Normalize();
            return s;
        }

        /// <summary>按契约输出 INI 文本（[screenshot] + 两个键，CRLF 行尾）。</summary>
        public string SerializeText()
        {
            Normalize();
            StringBuilder sb = new StringBuilder();
            sb.Append('[').Append(ScreenshotInfo.Section).Append("]\r\n");
            sb.Append(ScreenshotInfo.KeyDefaultAction).Append('=').Append(DefaultIsSave ? ScreenshotInfo.ActionSave : ScreenshotInfo.ActionCopy).Append("\r\n");
            sb.Append(ScreenshotInfo.KeySaveDir).Append('=').Append(SaveDir ?? "").Append("\r\n");
            return sb.ToString();
        }

        /// <summary>从默认位置加载；文件不存在或读取失败时返回默认值。</summary>
        public static ScreenshotSettings Load()
        {
            return Load(ScreenshotInfo.ConfigPath);
        }

        public static ScreenshotSettings Load(string path)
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
        /// 保存到默认位置（当前方案数据目录\screenshot.ini）。成功返回 true；失败不抛异常，
        /// error 给出原因，原配置文件保持不变（临时文件会清理）。
        /// </summary>
        public bool TrySave(out string error)
        {
            return TrySave(ScreenshotInfo.ConfigPath, out error);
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
                // 与 ClipboardSettings.TrySave 一致：先写临时文件（UTF-8 无 BOM），再原子替换/移动。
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
