using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace BambooIME
{
    public class ProfileInfo
    {
        public string Id, Name, Version, Description, License, SchemaId, DirectoryPath;
        public int SchemaCount;
        public List<SchemaSwitch> Switches = new List<SchemaSwitch>();
    }

    public class SchemaSwitch
    {
        public string Name, States, Reset;
    }

    public static class RegistryValue
    {
        public const string KeyPath = @"Software\BambooIME";

        public static string Get(string name)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(KeyPath, false))
                {
                    if (key == null) return null;
                    return key.GetValue(name) as string;
                }
            }
            catch { return null; }
        }

        public static void Set(string name, string value)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(KeyPath))
                {
                    if (key != null) key.SetValue(name, value ?? "", RegistryValueKind.String);
                }
            }
            catch { }
        }
    }

    public static class DataStore
    {
        public const string ProductName = "BambooIME 苍竹输入法";
        public const string DefaultProfile = "wanxiang-base";
        public const string DefaultTheme = "bamboo-jade";

        public static bool HasRootOverride { get { return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BAMBOOIME_ROOT")); } }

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
                string saved = RegistryValue.Get("BambooRoot");
                if (!string.IsNullOrEmpty(saved))
                {
                    try { return Path.GetFullPath(Environment.ExpandEnvironmentVariables(saved.Trim().Trim('"'))); }
                    catch { }
                }
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BambooIME");
            }
        }

        public static string ThemesDir { get { return Path.Combine(Root, "themes"); } }
        public static string InternalDir { get { return Path.Combine(Root, ".bamboo"); } }
        public static string BackupsDir { get { return Path.Combine(InternalDir, "backups"); } }
        public static string LogsDir { get { return Path.Combine(InternalDir, "logs"); } }
        public static string StagingDir { get { return Path.Combine(InternalDir, "staging"); } }
        public static string StatePath { get { return Path.Combine(Root, "bamboo.json"); } }

        public static string LegacyRimeDir
        {
            get
            {
                string dir = RegistryValue.Get("RimeUserDir");
                if (string.IsNullOrEmpty(dir))
                    dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rime");
                try { return Path.GetFullPath(Environment.ExpandEnvironmentVariables(dir)); }
                catch { return dir; }
            }
        }

        public static string InstallDir { get { return AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'); } }

        public static Dictionary<string, object> DefaultState()
        {
            Dictionary<string, object> state = new Dictionary<string, object>();
            state["schema"] = 1;
            state["active_profile"] = DefaultProfile;
            state["active_theme"] = DefaultTheme;
            Dictionary<string, object> appearance = new Dictionary<string, object>();
            appearance["mode"] = "scheme";
            appearance["font_point"] = 0;
            state["appearance"] = appearance;
            state["update_feed"] = UpdateChecker.GitHubFeed;
            state["auto_update_check"] = true;
            return state;
        }

        public static Dictionary<string, object> LoadState()
        {
            Dictionary<string, object> state = null;
            try
            {
                if (File.Exists(StatePath)) state = JsonUtil.Parse(File.ReadAllText(StatePath, Encoding.UTF8));
            }
            catch { state = null; }
            Dictionary<string, object> defaults = DefaultState();
            if (state == null) return defaults;
            foreach (KeyValuePair<string, object> pair in defaults)
                if (!state.ContainsKey(pair.Key) || state[pair.Key] == null) state[pair.Key] = pair.Value;
            Dictionary<string, object> appearance = JsonUtil.Obj(state, "appearance");
            if (appearance == null)
            {
                appearance = new Dictionary<string, object>();
                state["appearance"] = appearance;
            }
            if (!appearance.ContainsKey("mode")) appearance["mode"] = "scheme";
            // 旧版“跟随系统”已改名为“跟随配色”：读入时把旧的 system 归一化为 scheme。
            if (appearance["mode"] is string && string.Equals((string)appearance["mode"], "system", StringComparison.OrdinalIgnoreCase))
                appearance["mode"] = "scheme";
            if (!appearance.ContainsKey("font_point")) appearance["font_point"] = 0;
            return state;
        }

        public static string GetActiveProfile(Dictionary<string, object> state)
        {
            return JsonUtil.Str(state, "active_profile", DefaultProfile);
        }

        public static string GetActiveTheme(Dictionary<string, object> state)
        {
            return JsonUtil.Str(state, "active_theme", DefaultTheme);
        }

        public static string GetAppearanceMode(Dictionary<string, object> state)
        {
            string mode = JsonUtil.Str(JsonUtil.Obj(state, "appearance"), "mode", "scheme");
            return string.Equals(mode, "system", StringComparison.OrdinalIgnoreCase) ? "scheme" : mode;
        }

        public static int GetFontOverride(Dictionary<string, object> state)
        {
            return JsonUtil.Int(JsonUtil.Obj(state, "appearance"), "font_point", 0);
        }

        public static void SetAppearanceMode(Dictionary<string, object> state, string mode)
        {
            Dictionary<string, object> appearance = JsonUtil.Obj(state, "appearance");
            if (appearance == null) { appearance = new Dictionary<string, object>(); state["appearance"] = appearance; }
            if (string.Equals(mode, "system", StringComparison.OrdinalIgnoreCase)) mode = "scheme";
            appearance["mode"] = mode;
        }

        /// <summary>
        /// 设置中心自己的外观（"light" / "dark"），只影响设置窗口，不影响候选窗配色。
        /// 没写过时回退旧的 appearance.mode（light/dark 沿用；system/scheme 返回 null 由调用方按系统深浅决定）。
        /// </summary>
        public static string GetSettingsTheme(Dictionary<string, object> state)
        {
            Dictionary<string, object> appearance = JsonUtil.Obj(state, "appearance");
            string ui = JsonUtil.Str(appearance, "ui_theme", "");
            if (string.Equals(ui, "dark", StringComparison.OrdinalIgnoreCase)) return "dark";
            if (string.Equals(ui, "light", StringComparison.OrdinalIgnoreCase)) return "light";
            string mode = GetAppearanceMode(state);
            if (mode == "dark") return "dark";
            if (mode == "light") return "light";
            return null;
        }

        public static void SetSettingsTheme(Dictionary<string, object> state, string theme)
        {
            Dictionary<string, object> appearance = JsonUtil.Obj(state, "appearance");
            if (appearance == null) { appearance = new Dictionary<string, object>(); state["appearance"] = appearance; }
            appearance["ui_theme"] = string.Equals(theme, "dark", StringComparison.OrdinalIgnoreCase) ? "dark" : "light";
        }

        public static void SetFontOverride(Dictionary<string, object> state, int point)
        {
            Dictionary<string, object> appearance = JsonUtil.Obj(state, "appearance");
            if (appearance == null) { appearance = new Dictionary<string, object>(); state["appearance"] = appearance; }
            appearance["font_point"] = point;
        }

        public static void SaveState(Dictionary<string, object> state)
        {
            Directory.CreateDirectory(InternalDir);
            Directory.CreateDirectory(BackupsDir);
            try
            {
                if (File.Exists(StatePath))
                {
                    string backup = Path.Combine(BackupsDir, "bamboo-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".json");
                    File.Copy(StatePath, backup, true);
                }
            }
            catch { }
            string temp = StatePath + ".tmp";
            File.WriteAllText(temp, JsonUtil.Serialize(state), new UTF8Encoding(false));
            if (File.Exists(StatePath)) File.Replace(temp, StatePath, null);
            else File.Move(temp, StatePath);
            try
            {
                FileInfo[] backups = new DirectoryInfo(BackupsDir).GetFiles("bamboo-*.json");
                Array.Sort(backups, (a, b) => string.CompareOrdinal(b.Name, a.Name));
                for (int i = 40; i < backups.Length; i++) backups[i].Delete();
            }
            catch { }
        }

        public static bool IsReparse(DirectoryInfo dir)
        {
            return (dir.Attributes & FileAttributes.ReparsePoint) != 0;
        }

        private static bool SkipDirectory(string name, bool top, bool legacy)
        {
            if (name == ".git" || name == ".bamboo") return true;
            if (name.EndsWith(".userdb", StringComparison.OrdinalIgnoreCase)) return true;
            if (top && name == "build") return true;
            if (legacy && top && name == "custom") return true;
            return false;
        }

        public static void CopyDirectory(string source, string destination, bool legacy)
        {
            DirectoryInfo root = new DirectoryInfo(source);
            if (!root.Exists) throw new DirectoryNotFoundException("源目录不存在：" + source);
            Directory.CreateDirectory(destination);
            CopyContents(root, destination, true, legacy);
        }

        private static void CopyContents(DirectoryInfo source, string destination, bool top, bool legacy)
        {
            foreach (FileInfo file in source.GetFiles())
            {
                if (legacy && file.Name.EndsWith(".custom.yaml", StringComparison.OrdinalIgnoreCase)) continue;
                if (file.Name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) continue;
                file.CopyTo(Path.Combine(destination, file.Name), true);
            }
            foreach (DirectoryInfo child in source.GetDirectories())
            {
                if (SkipDirectory(child.Name, top, legacy) || IsReparse(child)) continue;
                string target = Path.Combine(destination, child.Name);
                Directory.CreateDirectory(target);
                CopyContents(child, target, false, legacy);
            }
        }

        public static string SanitizeId(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return DefaultProfile;
            char[] invalid = Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder();
            foreach (char c in value.Trim())
            {
                if (Array.IndexOf(invalid, c) >= 0 || c == '/' || c == '\\' || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|') sb.Append('-');
                else sb.Append(c);
            }
            string result = sb.ToString().Trim().TrimEnd('.');
            if (result.Length == 0) result = DefaultProfile;
            if (result.Length > 64) result = result.Substring(0, 64);
            return result;
        }

        public static List<string> EnsureInit()
        {
            List<string> log = new List<string>();
            // 只有全新的数据根才自动释放内置方案与主题。旧数据根不因缺少某个目录或方案而重新释放；
            // 删除过的方案、主题也不在后续启动时被悄悄恢复。升级统一走显式更新并先备份。
            bool freshRoot = !Directory.Exists(Root);
            if (!freshRoot)
            {
                try { freshRoot = !Directory.EnumerateFileSystemEntries(Root).GetEnumerator().MoveNext(); }
                catch { freshRoot = false; }
            }
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(ThemesDir);
            Directory.CreateDirectory(InternalDir);
            Directory.CreateDirectory(BackupsDir);
            Directory.CreateDirectory(LogsDir);
            string seed = Path.Combine(InstallDir, "seed");
            string seedProfiles = Path.Combine(seed, "profiles");
            if (freshRoot && Directory.Exists(seedProfiles))
            {
                foreach (DirectoryInfo dir in new DirectoryInfo(seedProfiles).GetDirectories())
                {
                    if (dir.Name.StartsWith(".")) continue;
                    string target = Path.Combine(Root, dir.Name);
                    if (Directory.Exists(target)) continue;
                    CopyDirectory(dir.FullName, target, false);
                    log.Add("已预装方案：" + dir.Name);
                }
            }
            string seedThemes = Path.Combine(seed, "themes");
            if (freshRoot && Directory.Exists(seedThemes))
            {
                foreach (DirectoryInfo dir in new DirectoryInfo(seedThemes).GetDirectories())
                {
                    if (dir.Name.StartsWith(".") || string.Equals(dir.Name, "build", StringComparison.OrdinalIgnoreCase)) continue;
                    string target = Path.Combine(ThemesDir, dir.Name);
                    if (Directory.Exists(target)) continue;
                    CopyDirectory(dir.FullName, target, false);
                    log.Add("已安装主题：" + dir.Name);
                }
                // 新版主题是真源：themes 根目录平铺 <name>.yaml / <name>.custom.yaml，
                // 编译产物在 themes\build\<name>.yaml。只补缺失文件，不覆盖用户对内置主题的修改。
                string seedBuild = Path.Combine(seedThemes, "build");
                foreach (string file in Directory.GetFiles(seedThemes))
                {
                    string name = Path.GetFileName(file);
                    if (name.StartsWith(".")) continue;
                    if (!name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)) continue;
                    string target = Path.Combine(ThemesDir, name);
                    if (File.Exists(target)) continue;
                    Directory.CreateDirectory(ThemesDir);
                    File.Copy(file, target, false);
                    log.Add("已安装主题源：" + name);
                    string builtSeed = Path.Combine(seedBuild, name);
                    if (File.Exists(builtSeed))
                    {
                        string builtTarget = Path.Combine(ThemesDir, "build", name);
                        if (!File.Exists(builtTarget))
                        {
                            Directory.CreateDirectory(Path.Combine(ThemesDir, "build"));
                            File.Copy(builtSeed, builtTarget, false);
                        }
                    }
                }
            }
            Dictionary<string, object> state = LoadState();
            string active = GetActiveProfile(state);
            if (!Directory.Exists(Path.Combine(Root, active)))
            {
                if (Directory.Exists(Path.Combine(Root, DefaultProfile))) active = DefaultProfile;
                state["active_profile"] = active;
            }
            string theme = GetActiveTheme(state);
            if (ThemeInfo.Find(theme) == null)
            {
                theme = DefaultTheme;
                state["active_theme"] = theme;
            }
            SaveState(state);
            try
            {
                // 标记只用于记录“此数据根已初始化”；是否首次释放由上面的 freshRoot 当次判断决定。
                File.WriteAllText(Path.Combine(InternalDir, "seed-released"), freshRoot ? "seeded\r\n" : "existing\r\n", new UTF8Encoding(false));
            }
            catch (Exception ex) { log.Add("记录初始化标记失败：" + ex.Message); }
            if (!HasRootOverride)
            {
                RegistryValue.Set("BambooRoot", Root);
                RegistryValue.Set("BambooActiveProfile", active);
            }
            log.Add("BambooIME 数据根：" + Root);
            log.Add("当前方案：" + active);
            return log;
        }

        public static List<ProfileInfo> GetProfiles()
        {
            List<ProfileInfo> profiles = new List<ProfileInfo>();
            try
            {
                if (!Directory.Exists(Root)) return profiles;
                foreach (DirectoryInfo dir in new DirectoryInfo(Root).GetDirectories())
                {
                    if (dir.Name.StartsWith(".") || dir.Name == "themes" || dir.Name == "seed" || dir.Name == "logs" || dir.Name == "backups") continue;
                    if (IsReparse(dir)) continue;
                    string[] schemas = Directory.GetFiles(dir.FullName, "*.schema.yaml", SearchOption.TopDirectoryOnly);
                    if (schemas.Length == 0) continue;
                    ProfileInfo info = new ProfileInfo { Id = dir.Name, Name = dir.Name, Version = "", Description = "", License = "", DirectoryPath = dir.FullName, SchemaCount = schemas.Length };
                    try
                    {
                        string meta = Path.Combine(dir.FullName, "bamboo-package.json");
                        if (File.Exists(meta))
                        {
                            Dictionary<string, object> m = JsonUtil.Parse(File.ReadAllText(meta, Encoding.UTF8));
                            info.Name = JsonUtil.Str(m, "name", info.Name);
                            info.Version = JsonUtil.Str(m, "version", "");
                            info.Description = JsonUtil.Str(m, "description", "");
                            info.License = JsonUtil.Str(m, "license", JsonUtil.Str(m, "license_name", ""));
                        }
                    }
                    catch { }
                    info.SchemaId = ReadPrimarySchema(dir.FullName, schemas);
                    Dictionary<string, object> sch = ReadSchemaHeader(Path.Combine(dir.FullName, info.SchemaId + ".schema.yaml"));
                    if (string.IsNullOrEmpty(info.Name) || info.Name == dir.Name) info.Name = JsonUtil.Str(sch, "name", info.Name);
                    if (string.IsNullOrEmpty(info.Version)) info.Version = JsonUtil.Str(sch, "version", "");
                    if (string.IsNullOrEmpty(info.Description)) info.Description = JsonUtil.Str(sch, "description", "");
                    info.Switches = ReadSwitches(Path.Combine(dir.FullName, info.SchemaId + ".schema.yaml"));
                    profiles.Add(info);
                }
            }
            catch { }
            profiles.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase));
            return profiles;
        }

        private static string ReadPrimarySchema(string dir, string[] schemas)
        {
            try
            {
                // 直接拷贝进来的方案包（没有部署记录）同样以包内实际 schema_list 与文件为准：
                // 同时兼容块序列、flow 映射（- {schema: id}）与单行 flow 序列，不判断方案来源。
                foreach (string id in YamlStore.ReadEnabledSchemaIds(dir))
                {
                    if (File.Exists(Path.Combine(dir, id + ".schema.yaml"))) return id;
                }
            }
            catch { }
            foreach (string file in schemas)
            {
                string name = Path.GetFileName(file);
                if (name.StartsWith("weasel", StringComparison.OrdinalIgnoreCase)) continue;
                return name.Substring(0, name.Length - ".schema.yaml".Length);
            }
            return Path.GetFileName(schemas[0]).Replace(".schema.yaml", "");
        }

        public static Dictionary<string, object> ReadSchemaHeader(string file)
        {
            Dictionary<string, object> result = new Dictionary<string, object>();
            try
            {
                if (!File.Exists(file)) return result;
                int count = 0;
                foreach (string raw in File.ReadAllLines(file))
                {
                    string line = raw.TrimEnd();
                    if (line.Length == 0 || line.TrimStart().StartsWith("#")) continue;
                    if (!char.IsWhiteSpace(line[0]))
                    {
                        // Rime 方案把名称放在顶层 `schema:` 块内（schema:\n  schema_id: …\n  name: …），
                        // 跳过 schema: 这一行后继续读取其缩进子项；其它顶层键仍是头部结束。
                        if (line.Trim() == "schema:") continue;
                        break;
                    }
                    Match m = Regex.Match(line, @"^\s{0,4}(name|version|description|author|license)\s*:\s*(.+?)\s*$");
                    if (m.Success)
                    {
                        string value = m.Groups[2].Value.Trim();
                        if ((value.StartsWith("'") && value.EndsWith("'")) || (value.StartsWith("\"") && value.EndsWith("\""))) value = value.Substring(1, value.Length - 2);
                        result[m.Groups[1].Value] = value;
                    }
                    if (++count > 60) break;
                }
            }
            catch { }
            return result;
        }

        public static List<SchemaSwitch> ReadSwitches(string schemaFile)
        {
            List<SchemaSwitch> list = new List<SchemaSwitch>();
            try
            {
                if (!File.Exists(schemaFile)) return list;
                string[] lines = File.ReadAllLines(schemaFile);
                int index = -1;
                for (int i = 0; i < lines.Length; i++) if (Regex.IsMatch(lines[i], @"^switches\s*:\s*$")) { index = i; break; }
                if (index < 0) return list;
                SchemaSwitch current = null;
                for (int i = index + 1; i < lines.Length; i++)
                {
                    string line = lines[i];
                    string trimmed = line.Trim();
                    if (trimmed.Length == 0 || trimmed.StartsWith("#")) continue;
                    if (!char.IsWhiteSpace(line[0])) break;
                    Match nm = Regex.Match(trimmed, @"^-\s*name:\s*(.+?)\s*$");
                    if (nm.Success)
                    {
                        current = new SchemaSwitch { Name = nm.Groups[1].Value.Trim().Trim('\'', '"'), States = "", Reset = "" };
                        list.Add(current);
                        Match sm = Regex.Match(trimmed, @"states:\s*\[(.*?)\]");
                        if (sm.Success) current.States = sm.Groups[1].Value;
                        continue;
                    }
                    if (current == null) continue;
                    Match st = Regex.Match(trimmed, @"^states:\s*\[(.*?)\]");
                    if (st.Success) current.States = st.Groups[1].Value;
                    Match rs = Regex.Match(trimmed, @"^reset:\s*(\S+)");
                    if (rs.Success) current.Reset = rs.Groups[1].Value;
                }
            }
            catch { }
            return list;
        }

        public static string ImportProfile(string source, string preferredId, bool legacy, out string error)
        {
            error = null;
            try
            {
                if (string.IsNullOrEmpty(source) || !Directory.Exists(source)) { error = "源文件夹不存在。"; return null; }
                DirectoryInfo src = new DirectoryInfo(source);
                if (src.FullName.TrimEnd('\\') == Root.TrimEnd('\\') || src.FullName.StartsWith(Root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) && src.Parent != null && src.Parent.FullName.TrimEnd('\\') == Root.TrimEnd('\\'))
                {
                    if (src.FullName.TrimEnd('\\') == Root.TrimEnd('\\')) { error = "不能导入数据根本身。"; return null; }
                }
                if (Directory.GetFiles(source, "*.schema.yaml", SearchOption.TopDirectoryOnly).Length == 0)
                {
                    error = "所选文件夹顶层没有 *.schema.yaml，不是可用的 Rime 方案文件夹。";
                    return null;
                }
                string id = SanitizeId(string.IsNullOrWhiteSpace(preferredId) ? src.Name : preferredId);
                string destination = Path.Combine(Root, id);
                if (Directory.Exists(destination)) { error = "目标方案 ID 已存在：" + id; return null; }
                string staging = Path.Combine(StagingDir, "import-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(staging);
                try
                {
                    CopyDirectory(source, staging, legacy);
                    Directory.CreateDirectory(Root);
                    Directory.Move(staging, destination);
                }
                catch
                {
                    try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
                    throw;
                }
                return id;
            }
            catch (Exception ex) { error = ex.Message; return null; }
        }

        public static string UniqueProfileId(string baseId)
        {
            string id = SanitizeId(baseId);
            if (!Directory.Exists(Path.Combine(Root, id))) return id;
            for (int i = 2; i < 1000; i++)
            {
                string candidate = id + "-" + i;
                if (!Directory.Exists(Path.Combine(Root, candidate))) return candidate;
            }
            return id + "-" + DateTime.Now.ToString("HHmmss");
        }

        public static long GetDirectorySize(string path)
        {
            long total = 0;
            try
            {
                foreach (string file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                {
                    try { total += new FileInfo(file).Length; } catch { }
                }
            }
            catch { }
            return total;
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes >= 1073741824L) return (bytes / 1073741824.0).ToString("0.00") + " GB";
            if (bytes >= 1048576L) return (bytes / 1048576.0).ToString("0.0") + " MB";
            if (bytes >= 1024L) return (bytes / 1024.0).ToString("0.0") + " KB";
            return bytes + " B";
        }

        public static void Log(string message)
        {
            try
            {
                Directory.CreateDirectory(LogsDir);
                File.AppendAllText(Path.Combine(LogsDir, "settings.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }
    }
}
