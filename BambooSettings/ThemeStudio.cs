using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace BambooIME
{
    /// <summary>主题编译/校验错误（带文件与字段）。</summary>
    public sealed class ThemeIssue
    {
        public string File = "";
        public string Field = "";
        public string Message = "";
        public int Line;
        public override string ToString()
        {
            StringBuilder sb = new StringBuilder();
            if (!string.IsNullOrEmpty(File)) sb.Append(File).Append("：");
            if (!string.IsNullOrEmpty(Field)) sb.Append("[").Append(Field).Append("] ");
            if (Line > 0) sb.Append("第 ").Append(Line).Append(" 行 ");
            sb.Append(Message);
            return sb.ToString();
        }
    }

    /// <summary>preset_color_schemes 下的一套配色。</summary>
    public sealed class ThemeScheme
    {
        public string Id = "";
        public string Name = "";
        public string Author = "";
        public TYNode Node;
        public int Line;
        public string DisplayName { get { return string.IsNullOrEmpty(Name) ? Id : Name; } }

        /// <summary>由 scheme id / 显示名推断角色："light" / "dark" / ""（通用）。</summary>
        public string Role
        {
            get
            {
                string id = (Id ?? "").Trim().ToLowerInvariant();
                if (id.EndsWith("-light", StringComparison.Ordinal) || id.EndsWith("_light", StringComparison.Ordinal)) return "light";
                if (id.EndsWith("-dark", StringComparison.Ordinal) || id.EndsWith("_dark", StringComparison.Ordinal)) return "dark";
                string nm = (Name ?? "").ToLowerInvariant();
                if (nm.IndexOf('浅') >= 0 || nm.EndsWith(" light", StringComparison.Ordinal)) return "light";
                if (nm.IndexOf('深') >= 0 || nm.IndexOf('暗') >= 0 || nm.EndsWith(" dark", StringComparison.Ordinal)) return "dark";
                return "";
            }
        }
        public string RoleLabel { get { string r = Role; return r == "light" ? "浅色" : (r == "dark" ? "深色" : "通用"); } }
        /// <summary>颜色字节序；BambooIME 自带主题统一显式 argb（0xAARRGGBB），旧数据缺省时也按 argb 展示。</summary>
        public string ColorFormat { get { return Get("color_format", "argb").ToLowerInvariant(); } }

        public string Get(string key, string fallback)
        {
            TYNode n = Node == null ? null : Node.Get(key);
            return n != null && n.IsScalar && n.Value.Length > 0 ? n.Value : fallback;
        }

        public int GetInt(string key, int fallback)
        {
            int v;
            return int.TryParse(Get(key, ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        public bool GetBool(string key, bool fallback)
        {
            string v = Get(key, "").ToLowerInvariant();
            if (v == "true") return true;
            if (v == "false") return false;
            return fallback;
        }

        /// <summary>按声明顺序返回所有 *_color 标量字段。</summary>
        public List<KeyValuePair<string, string>> Colors()
        {
            List<KeyValuePair<string, string>> list = new List<KeyValuePair<string, string>>();
            if (Node == null || !Node.IsMap) return list;
            foreach (KeyValuePair<string, TYNode> kv in Node.Items)
            {
                if (kv.Value != null && kv.Value.IsScalar && ThemeStudio.IsColorKey(kv.Key))
                    list.Add(new KeyValuePair<string, string>(kv.Key, kv.Value.Value));
            }
            return list;
        }
    }

    /// <summary>一个主题源文件（base + 同目录 companion custom + build 产物）。</summary>
    public sealed class ThemeSource
    {
        public string RelativePath = "";
        public string FileName = "";
        public string Folder = "";       // 相对 themes 的目录（用 '/'；根目录为空串）
        public string FullPath = "";
        public string CustomPath = "";
        public string CustomRelativePath = "";
        public string BuildPath = "";
        public string BaseHash = "";
        public string CustomHash = "";
        public bool HasCustom;
        public TYNode Base;
        public TYNode CustomPatch;       // 展开斜杠后的补丁（仅 patch 内容）
        public TYNode Effective;
        public List<ThemeScheme> Schemes = new List<ThemeScheme>();
        public List<ThemeIssue> Errors = new List<ThemeIssue>();

        public bool Ok { get { return Errors.Count == 0; } }
        public TYNode Style { get { return Effective == null ? null : Effective.Get("style"); } }
        /// <summary>默认主题包 themes/Bamboo.yaml（或 Bamboo.yml）。</summary>
        public bool IsDefault
        {
            get
            {
                return string.Equals(FileName, "Bamboo.yaml", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(FileName, "Bamboo.yml", StringComparison.OrdinalIgnoreCase);
            }
        }
        /// <summary>主题包标题：优先 base 的 name，否则文件名。</summary>
        public string Title
        {
            get
            {
                TYNode root = Effective != null && Effective.IsMap ? Effective : Base;
                TYNode n = root != null && root.IsMap ? root.Get("name") : null;
                string v = n != null && n.IsScalar ? (n.Value ?? "").Trim() : "";
                return v.Length > 0 ? v : FileName;
            }
        }

        public ThemeScheme FindScheme(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (ThemeScheme s in Schemes) if (string.Equals(s.Id, id, StringComparison.Ordinal)) return s;
            return null;
        }

        public string StatusText
        {
            get
            {
                if (Errors.Count > 0) return "有错误（" + Errors.Count + "）";
                if (!File.Exists(BuildPath)) return "待编译";
                return "已编译";
            }
        }
    }

    public sealed class ThemeCompileReport
    {
        public bool Ok;
        public List<ThemeSource> Sources = new List<ThemeSource>();
        public List<string> Built = new List<string>();
        public List<ThemeIssue> Issues = new List<ThemeIssue>();

        public string FirstError
        {
            get
            {
                if (Issues.Count == 0) return "";
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < Issues.Count && i < 4; i++) { if (i > 0) sb.Append("；"); sb.Append(Issues[i].ToString()); }
                if (Issues.Count > 4) sb.Append("；…共 " + Issues.Count + " 项");
                return sb.ToString();
            }
        }

        public string Summary()
        {
            if (Issues.Count == 0) return "已编译 " + Built.Count + " 个主题文件到 themes\\build。";
            return "已编译 " + Built.Count + " 个主题文件；" + Issues.Count + " 个问题：" + FirstError;
        }
    }

    public sealed class ThemeRole
    {
        public string File = "";
        public string Scheme = "";
        public bool IsEmpty { get { return string.IsNullOrEmpty(File) || string.IsNullOrEmpty(Scheme); } }
        public ThemeRole Clone() { return new ThemeRole { File = File, Scheme = Scheme }; }
    }

    public sealed class ThemeRoles
    {
        public ThemeRole Light = new ThemeRole();
        public ThemeRole Dark = new ThemeRole();
        public bool IsComplete { get { return Light != null && Dark != null && !Light.IsEmpty && !Dark.IsEmpty; } }
        public ThemeRoles Clone()
        {
            return new ThemeRoles
            {
                Light = Light == null ? new ThemeRole() : Light.Clone(),
                Dark = Dark == null ? new ThemeRole() : Dark.Clone()
            };
        }
    }

    /// <summary>预览读取视图：优先读取 build 产物；也可由编辑中的内存节点直接构造。</summary>
    public sealed class ThemeView
    {
        public string File = "";
        public string SchemeId = "";
        public TYNode Root;
        public TYNode Style;
        public ThemeScheme Scheme;
        public bool FromBuild;

        public static ThemeView FromRoot(TYNode root, string schemeId, string file, bool fromBuild)
        {
            ThemeView v = new ThemeView { Root = root, File = file ?? "", SchemeId = schemeId ?? "", FromBuild = fromBuild };
            if (root == null || !root.IsMap) return v;
            v.Style = root.Get("style");
            TYNode presets = root.Get("preset_color_schemes");
            if (presets != null && presets.IsMap)
            {
                TYNode n = presets.Get(schemeId);
                if (n != null && n.IsMap)
                {
                    v.Scheme = new ThemeScheme { Id = schemeId, Node = n, Line = n.Line };
                    TYNode nm = n.Get("name"), au = n.Get("author");
                    v.Scheme.Name = nm != null && nm.IsScalar ? nm.Value : "";
                    v.Scheme.Author = au != null && au.IsScalar ? au.Value : "";
                }
            }
            return v;
        }
    }

    /// <summary>
    /// YAML 主题工作室核心逻辑（与 WinForms UI 分离，便于无界面测试）。
    /// 源码真相：&lt;Root&gt;\themes 下递归 *.yaml/*.yml（排除 build、隐藏目录、*.custom.yaml）；
    /// companion 补丁：同目录 &lt;stem&gt;.custom.yaml；产物：&lt;Root&gt;\themes\build\&lt;相对路径&gt;。
    /// </summary>
    public static class ThemeStudio
    {
        private static readonly Regex ColorRegex = new Regex(@"^0x([0-9a-fA-F]{6}|[0-9a-fA-F]{8})$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex SchemeIdRegex = new Regex(@"^[A-Za-z0-9_.\-]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // ============================================================ 基础判定

        public static bool IsColorKey(string key) { return !string.IsNullOrEmpty(key) && key.EndsWith("_color", StringComparison.Ordinal); }
        public static bool IsValidColor(string value) { return value != null && ColorRegex.IsMatch(value); }

        public static string SchemeIdFor(string themeId, string role) { return (themeId ?? "theme") + "-" + role; }

        public static bool IsSourceFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (name.StartsWith(".")) return false;
            if (name.EndsWith(".custom.yaml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".custom.yml", StringComparison.OrdinalIgnoreCase)) return false;
            return name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".yml", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsIgnoredSegment(string seg)
        {
            if (string.IsNullOrEmpty(seg)) return true;
            if (seg.StartsWith(".")) return true;
            return false;
        }

        /// <summary>将相对 themes 的路径映射为文件系统路径，并防止 .. / 根路径逃逸。</summary>
        public static string SafeCombine(string root, string relative)
        {
            if (string.IsNullOrEmpty(relative)) return null;
            string rel = relative.Replace('\\', '/');
            if (rel.StartsWith("/")) return null;
            if (rel.IndexOf(':') >= 0) return null;
            string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string combined = Path.GetFullPath(Path.Combine(fullRoot, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!combined.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
            return combined;
        }

        public static string RelativeFromRoot(string fullPath)
        {
            string root = Path.GetFullPath(DataStore.ThemesDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string full = Path.GetFullPath(fullPath);
            if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase)) return "";
            string prefix = root + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            return full.Substring(prefix.Length).Replace('\\', '/');
        }

        private static string Stem(string name)
        {
            int dot = name.LastIndexOf('.');
            return dot > 0 ? name.Substring(0, dot) : name;
        }

        private static string DirOfRelative(string rel)
        {
            int slash = rel.LastIndexOf('/');
            return slash >= 0 ? rel.Substring(0, slash + 1) : "";
        }

        // ============================================================ 扫描

        /// <summary>
        /// 列出候选主题源文件（尚未解析；不跟随重解析点）。
        /// 新模型：只扫描 &lt;themes&gt; 根目录下平铺的 *.yaml / *.yml（排除 *.custom.yaml、隐藏文件）；
        /// 子目录（themes\build 编译产物目录、旧版一主题一文件夹）一律不当作活动主题源；默认包 Bamboo.yaml 排在最前。
        /// </summary>
        public static List<ThemeSource> ListSources()
        {
            List<ThemeSource> list = new List<ThemeSource>();
            string root = DataStore.ThemesDir;
            try
            {
                Directory.CreateDirectory(root);
                foreach (FileInfo f in new DirectoryInfo(root).GetFiles())
                {
                    try { if ((f.Attributes & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                    if (!IsSourceFileName(f.Name)) continue;
                    ThemeSource src = new ThemeSource();
                    src.RelativePath = f.Name;
                    src.FileName = f.Name;
                    src.Folder = "";
                    src.FullPath = f.FullName;
                    string stem = Stem(f.Name);
                    src.CustomRelativePath = stem + ".custom.yaml";
                    src.CustomPath = SafeCombine(root, src.CustomRelativePath);
                    if (src.CustomPath == null || !File.Exists(src.CustomPath))
                    {
                        string alt = SafeCombine(root, stem + ".custom.yml");
                        if (alt != null && File.Exists(alt)) { src.CustomRelativePath = stem + ".custom.yml"; src.CustomPath = alt; }
                    }
                    src.BuildPath = SafeCombine(root, "build/" + stem + ".yaml");
                    if (src.CustomPath == null || src.BuildPath == null) continue;
                    list.Add(src);
                }
            }
            catch { }
            list.Sort(delegate(ThemeSource a, ThemeSource b)
            {
                if (a.IsDefault != b.IsDefault) return a.IsDefault ? -1 : 1;
                return string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        /// <summary>扫描并解析全部主题源。</summary>
        public static List<ThemeSource> LoadAll()
        {
            List<ThemeSource> list = ListSources();
            foreach (ThemeSource s in list) LoadSource(s);
            return list;
        }

        /// <summary>读取主题源并关联解析：base + custom patch → 校验 → schemes。不会抛异常（错误进 Errors）。</summary>
        public static ThemeSource LoadSource(ThemeSource src)
        {
            src.Errors = new List<ThemeIssue>();
            src.Schemes = new List<ThemeScheme>();
            src.Base = null; src.CustomPatch = null; src.Effective = null;
            try
            {
                if (src.FullPath == null || !File.Exists(src.FullPath)) { AddError(src.Errors, src.RelativePath, "", 0, "主题源文件不存在"); return src; }
                src.BaseHash = FileHash(src.FullPath);
                src.HasCustom = src.CustomPath != null && File.Exists(src.CustomPath);
                src.CustomHash = src.HasCustom ? FileHash(src.CustomPath) : "";
                string baseText = File.ReadAllText(src.FullPath, Encoding.UTF8);
                TYNode baseRoot; string err;
                if (!TYaml.TryParse(baseText, out baseRoot, out err)) { AddError(src.Errors, src.RelativePath, "", 0, "YAML 解析失败：" + err); return src; }
                if (baseRoot == null || !baseRoot.IsMap) { AddError(src.Errors, src.RelativePath, "", baseRoot == null ? 0 : baseRoot.Line, "根节点必须是映射（map），需包含 style / preset_color_schemes"); return src; }
                src.Base = baseRoot;
                TYNode patch = TYNode.NewMap(); src.CustomPatch = TYNode.NewMap();
                if (src.HasCustom)
                {
                    string customText = File.ReadAllText(src.CustomPath, Encoding.UTF8);
                    TYNode customRoot;
                    if (!TYaml.TryParse(customText, out customRoot, out err)) { AddError(src.Errors, src.CustomRelativePath, "", 0, "补丁 YAML 解析失败：" + err); return src; }
                    if (customRoot == null || !customRoot.IsMap) { AddError(src.Errors, src.CustomRelativePath, "", customRoot == null ? 0 : customRoot.Line, "补丁文件根节点必须是映射（顶层 patch:）"); return src; }
                    TYNode patchNode = customRoot.Get("patch");
                    if (patchNode == null)
                    {
                        if (customRoot.Items.Count > 0) AddError(src.Errors, src.CustomRelativePath, "patch", customRoot.Line, "补丁文件缺少顶层 patch:（customization 等其它键可保留）");
                        else patchNode = TYNode.NewMap();
                    }
                    if (patchNode != null && !patchNode.IsMap) { AddError(src.Errors, src.CustomRelativePath, "patch", patchNode.Line, "顶层 patch: 必须是映射"); return src; }
                    patch = ExpandSlashKeys(patchNode ?? TYNode.NewMap(), src.CustomRelativePath, src.Errors, "");
                    if (src.Errors.Count > 0) return src;
                    src.CustomPatch = patch;
                }
                TYNode effective = DeepMerge(baseRoot, patch);
                src.Effective = effective;
                if (!src.HasCustom)
                {
                    ValidateTheme(effective, src.RelativePath, "合并结果", src.Errors, src.Schemes);
                }
                else
                {
                    // 有 companion 补丁时区分错误来源：base 单独校验一次；合并不通过且 base 本来就坏在同一字段 → 归责 base，
                    // base 正常而合并后才出错 → 归责 custom（字段里给的是 custom 相对路径，方便用户定位）。
                    List<ThemeIssue> baseIssues = new List<ThemeIssue>();
                    ValidateTheme(baseRoot, src.RelativePath, "主题源", baseIssues, null);
                    List<ThemeIssue> mergedIssues = new List<ThemeIssue>();
                    ValidateTheme(effective, src.CustomRelativePath, "合并结果", mergedIssues, src.Schemes);
                    foreach (ThemeIssue bi in baseIssues)
                    {
                        if (mergedIssues.Exists(delegate(ThemeIssue mi) { return mi.Field == bi.Field; })) src.Errors.Add(bi);
                    }
                    foreach (ThemeIssue mi in mergedIssues)
                    {
                        if (!baseIssues.Exists(delegate(ThemeIssue bi) { return bi.Field == mi.Field; })) src.Errors.Add(mi);
                    }
                }
            }
            catch (Exception ex)
            {
                AddError(src.Errors, src.RelativePath, "", 0, "读取失败：" + ex.Message);
            }
            return src;
        }

        private static void AddError(List<ThemeIssue> errors, string file, string field, int line, string message)
        {
            errors.Add(new ThemeIssue { File = file ?? "", Field = field ?? "", Line = line, Message = message });
        }

        // ============================================================ 校验

        /// <summary>校验主题结构：根映射、style 映射、preset_color_schemes 映射与非空、*_color 为 0xRRGGBB/0xAARRGGBB。</summary>
        public static void ValidateTheme(TYNode root, string file, string context, List<ThemeIssue> errors, List<ThemeScheme> schemes)
        {
            if (root == null || !root.IsMap) { AddError(errors, file, "", root == null ? 0 : root.Line, context + "：根节点必须是映射"); return; }
            TYNode style = root.Get("style");
            if (style == null) AddError(errors, file, "style", root.Line, context + "：缺少 style（必须是映射，至少含 font_face/font_point 等样式键）");
            else if (!style.IsMap) AddError(errors, file, "style", style.Line, context + "：style 必须是映射");
            TYNode presets = root.Get("preset_color_schemes");
            if (presets == null) { AddError(errors, file, "preset_color_schemes", root.Line, context + "：缺少 preset_color_schemes"); return; }
            if (!presets.IsMap) { AddError(errors, file, "preset_color_schemes", presets.Line, context + "：preset_color_schemes 必须是映射"); return; }
            if (presets.Items.Count == 0) AddError(errors, file, "preset_color_schemes", presets.Line, context + "：preset_color_schemes 至少需要一套配色方案");
            foreach (KeyValuePair<string, TYNode> kv in presets.Items)
            {
                string field = "preset_color_schemes/" + kv.Key;
                if (kv.Key.Length == 0 || !SchemeIdRegex.IsMatch(kv.Key)) AddError(errors, file, field, kv.Value == null ? presets.Line : kv.Value.Line, "配色方案 ID 只能包含字母、数字、下划线、点和连字符");
                TYNode sc = kv.Value;
                if (sc == null || !sc.IsMap) { AddError(errors, file, field, sc == null ? presets.Line : sc.Line, context + "：配色方案必须是映射"); continue; }
                ValidateSchemeValue(kv.Key, sc, field, file, context, errors);
                if (schemes != null)
                {
                    ThemeScheme s = new ThemeScheme { Id = kv.Key, Node = sc, Line = sc.Line };
                    TYNode nm = sc.Get("name"), au = sc.Get("author");
                    s.Name = nm != null && nm.IsScalar ? nm.Value : "";
                    s.Author = au != null && au.IsScalar ? au.Value : "";
                    schemes.Add(s);
                }
            }
        }

        private static void ValidateSchemeValue(string key, TYNode value, string field, string file, string context, List<ThemeIssue> errors)
        {
            if (value == null || !value.IsMap) return;
            foreach (KeyValuePair<string, TYNode> kv in value.Items)
            {
                string childField = field + "/" + kv.Key;
                if (kv.Value != null && kv.Value.IsMap) { ValidateSchemeValue(kv.Key, kv.Value, childField, file, context, errors); continue; }
                if (!IsColorKey(kv.Key)) continue;
                if (kv.Value == null || !kv.Value.IsScalar)
                {
                    AddError(errors, file, childField, kv.Value == null ? 0 : kv.Value.Line, context + "：颜色值必须是 0xRRGGBB 或 0xAARRGGBB 字符串");
                    continue;
                }
                if (!IsValidColor(kv.Value.Value))
                    AddError(errors, file, childField, kv.Value.Line, context + "：非法颜色 \"" + kv.Value.Value + "\"，必须是 0xRRGGBB 或 0xAARRGGBB（3/4/6 位等其它十六进制写法不接受）");
            }
        }

        // ============================================================ 合并 / 斜杠路径

        /// <summary>深拷贝合并：patch 中映射与 base 映射递归合并，其余（含列表）整体替换。</summary>
        public static TYNode DeepMerge(TYNode baseNode, TYNode patchNode)
        {
            TYNode target;
            if (baseNode != null && baseNode.IsMap) target = baseNode.Clone();
            else if (baseNode != null && (patchNode == null || !patchNode.IsMap)) return baseNode.Clone();
            else target = TYNode.NewMap();
            DeepMergeInto(target, patchNode);
            return target;
        }

        public static void DeepMergeInto(TYNode target, TYNode patch)
        {
            if (target == null || patch == null || !target.IsMap || !patch.IsMap) return;
            foreach (KeyValuePair<string, TYNode> kv in patch.Items)
            {
                TYNode pv = kv.Value ?? TYNode.Scalar("");
                TYNode existing = target.Get(kv.Key);
                if (existing != null && existing.IsMap && pv.IsMap) DeepMergeInto(existing, pv);
                else target.Set(kv.Key, pv.Clone());
            }
        }

        /// <summary>
        /// 把 Rime patch 顶层键中的斜杠路径（如 preset_color_schemes/jade-light/back_color）展开为嵌套 map，
        /// 再与普通嵌套键深合并。仅处理 patch 顶层键；值内部的斜杠按字面量处理。
        /// </summary>
        public static TYNode ExpandSlashKeys(TYNode patch, string file, List<ThemeIssue> errors, string context)
        {
            TYNode result = TYNode.NewMap();
            if (patch == null) return result;
            if (!patch.IsMap) { AddError(errors, file, "patch", patch.Line, context + "补丁必须是映射"); return result; }
            foreach (KeyValuePair<string, TYNode> kv in patch.Items)
            {
                string key = kv.Key ?? "";
                TYNode value = kv.Value ?? TYNode.Scalar("");
                if (key.Length == 0) { AddError(errors, file, "patch", value.Line, context + "补丁键不能为空"); continue; }
                if (key.IndexOf('\t') >= 0 || key.IndexOf('\n') >= 0 || key.IndexOf('\r') >= 0)
                {
                    AddError(errors, file, key.Replace("\t", " ").Replace("\n", " "), value.Line, context + "补丁键不能包含制表符或换行");
                    continue;
                }
                if (key.StartsWith("/") || key.EndsWith("/") || key.Contains("//"))
                {
                    AddError(errors, file, key, value.Line, context + "斜杠路径不能以斜杠开头/结尾或包含空段");
                    continue;
                }
                if (key.Contains("/+") || key.Contains("/@") || key.EndsWith("+") && key.Contains("/"))
                {
                    AddError(errors, file, key, value.Line, context + "不支持 Rime patch 的列表操作符（/+、/@）；主题工作室只支持覆盖与递归合并 map");
                    continue;
                }
                string[] parts = key.Split('/');
                TYNode chain = value.Clone();
                for (int i = parts.Length - 1; i >= 0; i--)
                {
                    if (parts[i].Length == 0) { AddError(errors, file, key, value.Line, context + "斜杠路径包含空段"); chain = null; break; }
                    TYNode m = TYNode.NewMap();
                    m.Set(parts[i], chain);
                    chain = m;
                }
                if (chain != null) DeepMergeInto(result, chain);
            }
            return result;
        }

        // ============================================================ 哈希 / 原子写 / 备份

        public static string FileHash(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "";
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (SHA256 sha = SHA256.Create())
                {
                    byte[] hash = sha.ComputeHash(fs);
                    StringBuilder sb = new StringBuilder(hash.Length * 2);
                    foreach (byte b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                    return sb.ToString();
                }
            }
            catch { return ""; }
        }

        private static bool HashEquals(string a, string b)
        {
            return string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>原子写：先写同目录临时文件，再替换目标。失败时清理临时文件，旧文件保持原样。</summary>
        public static void WriteAtomic(string path, string content)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                File.WriteAllText(tmp, content ?? "", new UTF8Encoding(false));
                if (File.Exists(path))
                {
                    try { File.Replace(tmp, path, null); }
                    catch (IOException) { File.Copy(tmp, path, true); File.Delete(tmp); }
                    catch (PlatformNotSupportedException) { File.Copy(tmp, path, true); File.Delete(tmp); }
                }
                else File.Move(tmp, path);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        private static string BackupFile(string path, string tag)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            try
            {
                string dir = Path.Combine(DataStore.BackupsDir, "themes");
                Directory.CreateDirectory(dir);
                string name = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + tag + "-" + Path.GetFileName(path);
                string backup = Path.Combine(dir, name);
                int n = 1;
                while (File.Exists(backup)) backup = Path.Combine(dir, name + "." + (n++));
                File.Copy(path, backup, false);
                try { DataRetention.PruneBackups(DataStore.BackupsDir); } catch { }
                return backup;
            }
            catch { return null; }
        }

        // ============================================================ 编译

        /// <summary>编译全部主题源到 themes\build：校验失败的文件不写入，旧产物保留；成功文件原子替换。</summary>
        public static ThemeCompileReport CompileAll()
        {
            ThemeCompileReport report = new ThemeCompileReport();
            List<ThemeSource> sources = LoadAll();
            report.Sources = sources;
            foreach (ThemeSource src in sources)
            {
                if (!src.Ok)
                {
                    report.Issues.AddRange(src.Errors);
                    continue;
                }
                try
                {
                    string text = "# BambooIME compiled theme (generated) — source: " + src.RelativePath
                        + (src.HasCustom ? " + " + src.CustomRelativePath : "") + "; edits here are overwritten.\n"
                        + TYaml.Emit(src.Effective);
                    WriteAtomic(src.BuildPath, text);
                    report.Built.Add(src.RelativePath);
                }
                catch (Exception ex)
                {
                    AddError(report.Issues, src.RelativePath, "", 0, "写入编译产物失败（旧产物保留）：" + ex.Message);
                }
            }
            report.Ok = report.Issues.Count == 0;
            return report;
        }

        /// <summary>读取 build 产物根节点（不是源）。不存在或解析失败返回 null。</summary>
        public static TYNode LoadBuildRoot(string relativePath)
        {
            string path = SafeCombine(DataStore.ThemesDir, "build/" + relativePath);
            if (path == null || !File.Exists(path)) return null;
            try
            {
                TYNode root; string err;
                if (!TYaml.TryParse(File.ReadAllText(path, Encoding.UTF8), out root, out err)) return null;
                return root != null && root.IsMap ? root : null;
            }
            catch { return null; }
        }

        /// <summary>读取某主题文件某配色方案的预览视图：优先 build 产物，缺失时退回源的内存合并结果。</summary>
        public static ThemeView LoadView(string relativePath, string schemeId)
        {
            ThemeSource src = ListSources().Find(delegate(ThemeSource s) { return string.Equals(s.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase); });
            if (src == null) return null;
            TYNode build = LoadBuildRoot(src.RelativePath);
            if (build != null)
            {
                ThemeView bv = ThemeView.FromRoot(build, schemeId, src.RelativePath, true);
                if (bv.Scheme != null) return bv;
            }
            LoadSource(src);
            if (src.Effective == null) return null;
            return ThemeView.FromRoot(src.Effective.Clone(), schemeId, src.RelativePath, false);
        }

        // ============================================================ 保存 companion patch

        private static bool CheckExternalChanges(ThemeSource src, string expectedBaseHash, string expectedCustomHash, out string error)
        {
            error = null;
            if (src == null) { error = "主题不存在"; return false; }
            if (!File.Exists(src.FullPath)) { error = "主题源文件不存在：" + src.RelativePath; return false; }
            string curBase = FileHash(src.FullPath);
            string curCustom = FileHash(src.CustomPath);
            if (expectedBaseHash != null && !HashEquals(expectedBaseHash, curBase))
            {
                error = "主题源 " + src.RelativePath + " 已被外部修改。请先刷新并重新载入，再保存（未写入任何内容）。";
                return false;
            }
            if (expectedCustomHash != null && !HashEquals(expectedCustomHash, curCustom))
            {
                error = "补丁 " + src.CustomRelativePath + " 已被外部修改。请先刷新并重新载入，再保存（未写入任何内容）。";
                return false;
            }
            return true;
        }

        /// <summary>
        /// 保存补丁（结构化）：只写 companion custom（顶层 patch），保留其中其它顶层键；base 永不修改。
        /// 保存前用磁盘上的 base + 新 patch 重新合并并完整校验；外部已改 source/custom 时拒绝（需先刷新）。
        /// </summary>
        public static bool SaveCustom(ThemeSource src, TYNode patchNested, string expectedBaseHash, string expectedCustomHash, out string error)
        {
            error = null;
            if (src == null) { error = "主题不存在"; return false; }
            if (!CheckExternalChanges(src, expectedBaseHash, expectedCustomHash, out error)) return false;
            if (patchNested != null && !patchNested.IsMap) { error = "补丁根节点必须是映射（map）"; return false; }
            TYNode baseRoot; string err;
            try
            {
                if (!TYaml.TryParse(File.ReadAllText(src.FullPath, Encoding.UTF8), out baseRoot, out err)) { error = "基础主题解析失败：" + err; return false; }
            }
            catch (Exception ex) { error = "读取基础主题失败：" + ex.Message; return false; }
            if (baseRoot == null || !baseRoot.IsMap) { error = "基础主题根节点必须是映射"; return false; }
            TYNode patch = patchNested == null ? TYNode.NewMap() : patchNested.Clone();
            List<ThemeIssue> issues = new List<ThemeIssue>();
            TYNode effective = DeepMerge(baseRoot, patch);
            ValidateTheme(effective, src.RelativePath, "合并结果", issues, null);
            if (issues.Count > 0) { error = "无法保存：" + issues[0].ToString(); return false; }
            TYNode outRoot = TYNode.NewMap();
            if (File.Exists(src.CustomPath))
            {
                TYNode oldRoot; string oldErr;
                try { TYaml.TryParse(File.ReadAllText(src.CustomPath, Encoding.UTF8), out oldRoot, out oldErr); }
                catch (Exception ex) { error = "读取现有补丁失败：" + ex.Message; return false; }
                if (oldRoot == null || !oldRoot.IsMap) { error = "现有补丁 " + src.CustomRelativePath + " 根节点不是映射，无法安全保留其它键"; return false; }
                foreach (KeyValuePair<string, TYNode> kv in oldRoot.Items)
                {
                    if (string.Equals(kv.Key, "patch", StringComparison.Ordinal)) continue;
                    outRoot.Set(kv.Key, kv.Value == null ? TYNode.Scalar("") : kv.Value.Clone());
                }
            }
            outRoot.Set("patch", patch);
            string text = "# BambooIME 主题补丁（companion custom）— 仅包含相对基础主题的差异；基础主题 " + src.RelativePath + " 不会被改写。\n" + TYaml.Emit(outRoot);
            BackupFile(src.CustomPath, "custom");
            try { WriteAtomic(src.CustomPath, text); }
            catch (Exception ex) { error = "写入补丁失败（原文件保持不变）：" + ex.Message; return false; }
            return true;
        }

        /// <summary>
        /// 保存“原始 YAML”高级页文本到 companion custom：先解析并校验合并结果，再按用户文本原样原子写入（保留注释/排版与其它顶层键）。
        /// </summary>
        public static bool SaveCustomText(ThemeSource src, string rawText, string expectedBaseHash, string expectedCustomHash, out string error)
        {
            error = null;
            if (src == null) { error = "主题不存在"; return false; }
            if (!CheckExternalChanges(src, expectedBaseHash, expectedCustomHash, out error)) return false;
            if (rawText == null) rawText = "";
            TYNode customRoot; string err;
            if (!TYaml.TryParse(rawText, out customRoot, out err)) { error = "补丁 YAML 解析失败：" + err; return false; }
            if (customRoot == null || !customRoot.IsMap) { error = "补丁文件根节点必须是映射（顶层 patch:）"; return false; }
            TYNode patchNode = customRoot.Get("patch");
            if (patchNode == null && customRoot.Items.Count > 0) { error = "补丁文件顶层必须是 patch:（可保留 customization 等其它顶层键）"; return false; }
            if (patchNode != null && !patchNode.IsMap) { error = "顶层 patch: 必须是映射"; return false; }
            TYNode baseRoot;
            try
            {
                if (!TYaml.TryParse(File.ReadAllText(src.FullPath, Encoding.UTF8), out baseRoot, out err)) { error = "基础主题解析失败：" + err; return false; }
            }
            catch (Exception ex) { error = "读取基础主题失败：" + ex.Message; return false; }
            if (baseRoot == null || !baseRoot.IsMap) { error = "基础主题根节点必须是映射"; return false; }
            List<ThemeIssue> issues = new List<ThemeIssue>();
            TYNode patch = patchNode == null ? TYNode.NewMap() : ExpandSlashKeys(patchNode, src.CustomRelativePath, issues, "");
            TYNode effective = DeepMerge(baseRoot, patch);
            ValidateTheme(effective, src.RelativePath, "合并结果", issues, null);
            if (issues.Count > 0) { error = "无法保存：" + issues[0].ToString(); return false; }
            string text = rawText.Replace("\r\n", "\n").Replace("\r", "\n");
            if (text.Length > 0 && !text.EndsWith("\n")) text += "\n";
            BackupFile(src.CustomPath, "custom-raw");
            try { WriteAtomic(src.CustomPath, text); }
            catch (Exception ex) { error = "写入补丁失败（原文件保持不变）：" + ex.Message; return false; }
            return true;
        }

        /// <summary>只校验 companion custom 原文与 base 合并后是否合法（不写任何文件）；返回 null 表示通过，否则为错误说明。</summary>
        public static string ValidateCustomText(ThemeSource src, string rawText)
        {
            if (src == null) return "主题不存在";
            if (String.IsNullOrEmpty(src.FullPath) || !File.Exists(src.FullPath)) return "基础主题文件不存在";
            if (rawText == null) rawText = "";
            TYNode customRoot; string err;
            if (!TYaml.TryParse(rawText, out customRoot, out err)) return "补丁 YAML 解析失败：" + err;
            if (customRoot == null || !customRoot.IsMap) return "补丁文件根节点必须是映射（顶层 patch:）";
            TYNode patchNode = customRoot.Get("patch");
            if (patchNode == null && customRoot.Items.Count > 0) return "补丁文件顶层必须是 patch:（可保留 customization 等其它顶层键）";
            if (patchNode != null && !patchNode.IsMap) return "顶层 patch: 必须是映射";
            TYNode baseRoot; string berr;
            try
            {
                if (!TYaml.TryParse(File.ReadAllText(src.FullPath, Encoding.UTF8), out baseRoot, out berr)) return "基础主题解析失败：" + berr;
            }
            catch (Exception ex) { return "读取基础主题失败：" + ex.Message; }
            if (baseRoot == null || !baseRoot.IsMap) return "基础主题根节点必须是映射";
            List<ThemeIssue> issues = new List<ThemeIssue>();
            TYNode patch = patchNode == null ? TYNode.NewMap() : ExpandSlashKeys(patchNode, src.CustomRelativePath, issues, "");
            if (issues.Count == 0) ValidateTheme(DeepMerge(baseRoot, patch), src.RelativePath, "合并结果", issues, null);
            return issues.Count > 0 ? issues[0].ToString() : null;
        }

        /// <summary>
        /// 从基础主题文件里彻底删除一套配色（补丁无法删除基础键，故仅在用户确认后走此路径）：
        /// 先备份基础文件与补丁到 backups\themes，重写基础文件（保留其余配色/字段），再从 companion 补丁移除对它的覆盖。
        /// 若删除后 preset_color_schemes 为空或校验失败则拒绝（不写任何内容）。外部文件已被修改时拒绝。
        /// </summary>
        public static bool RemoveScheme(ThemeSource src, string schemeId, out string error)
        {
            error = null;
            if (src == null) { error = "主题不存在"; return false; }
            if (string.IsNullOrEmpty(schemeId)) { error = "缺少配色方案 ID"; return false; }
            if (!CheckExternalChanges(src, src.BaseHash, src.CustomHash, out error)) return false;
            TYNode baseRoot; string err;
            try
            {
                if (!TYaml.TryParse(File.ReadAllText(src.FullPath, Encoding.UTF8), out baseRoot, out err)) { error = "基础主题解析失败：" + err; return false; }
            }
            catch (Exception ex) { error = "读取基础主题失败：" + ex.Message; return false; }
            if (baseRoot == null || !baseRoot.IsMap) { error = "基础主题根节点必须是映射"; return false; }
            TYNode presets = baseRoot.Get("preset_color_schemes");
            if (presets == null || !presets.IsMap || presets.Get(schemeId) == null) { error = "基础主题 " + src.RelativePath + " 中不存在配色方案：" + schemeId; return false; }
            TYNode test = baseRoot.Clone();
            TYNode testPresets = test.Get("preset_color_schemes");
            if (testPresets != null && testPresets.IsMap) testPresets.Remove(schemeId);
            List<ThemeIssue> issues = new List<ThemeIssue>();
            ValidateTheme(test, src.RelativePath, "删除配色后的基础主题", issues, null);
            if (issues.Count > 0) { error = "无法删除：" + issues[0].ToString(); return false; }
            presets.Remove(schemeId);
            string text = "# BambooIME 主题包（base）— 已通过主题工作室移除配色 " + schemeId + "（原文件备份在 backups\\themes）。\n" + TYaml.Emit(baseRoot);
            BackupFile(src.FullPath, "base-remove-scheme");
            try { WriteAtomic(src.FullPath, text); }
            catch (Exception ex) { error = "写入基础主题失败（原文件保持不变）：" + ex.Message; return false; }
            TYNode patch = src.CustomPatch != null && src.CustomPatch.IsMap ? src.CustomPatch.Clone() : TYNode.NewMap();
            TYNode pp = patch.Get("preset_color_schemes");
            bool patchChanged = false;
            if (pp != null && pp.IsMap && pp.Get(schemeId) != null)
            {
                pp.Remove(schemeId);
                patchChanged = true;
                if (pp.Items.Count == 0) patch.Remove("preset_color_schemes");
            }
            if (patchChanged && src.CustomPath != null && File.Exists(src.CustomPath))
            {
                if (!SaveCustom(src, patch, null, src.CustomHash, out error)) return false;
            }
            return true;
        }

        // ============================================================ 旧 JSON → YAML 迁移 / 种子

        private static TYNode JsonToNode(object value)
        {
            if (value == null) return TYNode.Scalar("");
            Dictionary<string, object> dict = value as Dictionary<string, object>;
            if (dict != null)
            {
                TYNode m = TYNode.NewMap();
                foreach (KeyValuePair<string, object> kv in dict) m.Set(kv.Key, JsonToNode(kv.Value));
                return m;
            }
            object[] arr = value as object[];
            if (arr != null)
            {
                TYNode l = TYNode.NewList();
                foreach (object o in arr) l.Seq.Add(JsonToNode(o));
                return l;
            }
            ArrayList al = value as ArrayList;
            if (al != null)
            {
                TYNode l = TYNode.NewList();
                foreach (object o in al) l.Seq.Add(JsonToNode(o));
                return l;
            }
            if (value is bool) return TYNode.Scalar((bool)value ? "true" : "false");
            if (value is int || value is long || value is decimal || value is double || value is float)
                return TYNode.Scalar(Convert.ToString(value, CultureInfo.InvariantCulture));
            string s = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            if (IsValidColor(s)) return TYNode.Scalar(s);
            TYNode sn = TYNode.Str(s);
            return sn;
        }

        /// <summary>
        /// 把旧 theme.json（rime.light/dark 扁平字段 + colors）转成 Weasel YAML 主题源：
        /// 两套 preset_color_schemes（&lt;id&gt;-light / &lt;id&gt;-dark），style.color_scheme/_dark 指向它们，未知键（ui/name/description…）保留。
        /// 只读 JSON，不修改 JSON；设置中心 UI 仍可继续读 theme.json。
        /// </summary>
        public static string LegacyThemeToYaml(string json, string fallbackId, out string error)
        {
            error = null;
            Dictionary<string, object> raw;
            try { raw = JsonUtil.Parse(json ?? ""); }
            catch (Exception ex) { error = "theme.json 解析失败：" + ex.Message; return null; }
            if (raw == null || raw.Count == 0) { error = "theme.json 为空或不是对象"; return null; }
            Dictionary<string, object> rime = JsonUtil.Obj(raw, "rime");
            if (rime == null) { error = "theme.json 缺少 rime 段"; return null; }
            string id = JsonUtil.Str(raw, "id", string.IsNullOrEmpty(fallbackId) ? "theme" : fallbackId);
            if (string.IsNullOrEmpty(id)) id = "theme";
            id = Regex.Replace(id, @"[^A-Za-z0-9_.\-]", "-");
            Dictionary<string, object> light = JsonUtil.Obj(rime, "light");
            Dictionary<string, object> dark = JsonUtil.Obj(rime, "dark");
            if (light == null && dark == null) { error = "theme.json 的 rime 段缺少 light/dark"; return null; }
            string lightId = SchemeIdFor(id, "light");
            string darkId = SchemeIdFor(id, "dark");
            TYNode root = TYNode.NewMap();
            foreach (KeyValuePair<string, object> kv in raw)
            {
                if (kv.Key == "rime" || kv.Key == "id") continue;
                if (kv.Key == "schema" || kv.Key == "version") { root.Set(kv.Key, TYNode.Str(JsonUtil.Str(raw, kv.Key, ""))); continue; }
                root.Set(kv.Key, JsonToNode(kv.Value));
            }
            TYNode presets = TYNode.NewMap();
            TYNode lNode = BuildLegacyScheme(id, "light", light ?? dark, JsonUtil.Str(raw, "author", "BambooIME"));
            TYNode dNode = BuildLegacyScheme(id, "dark", dark ?? light, JsonUtil.Str(raw, "author", "BambooIME"));
            presets.Set(lightId, lNode);
            presets.Set(darkId, dNode);
            TYNode style = TYNode.NewMap();
            // 从浅色（或深色）rime 中取 Weasel style 常用字段，嵌套布局字段放入 style/layout。
            Dictionary<string, object> styleSrc = light ?? dark;
            foreach (KeyValuePair<string, object> kv in styleSrc)
            {
                if (kv.Key == "colors" || kv.Key == "name" || kv.Key == "author") continue;
                if (kv.Value is Dictionary<string, object>) continue;
                if (kv.Key == "corner_radius" || kv.Key == "border_width" || kv.Key == "shadow_radius" || kv.Key == "margin_x" || kv.Key == "margin_y"
                    || kv.Key == "spacing" || kv.Key == "candidate_spacing" || kv.Key == "hilite_padding" || kv.Key == "hilite_spacing")
                {
                    // 旧版部署器写入 layout/<key>；这里统一为 Weasel style/layout 嵌套键。
                    TYNode layout = style.EnsureMap("layout");
                    layout.Set(kv.Key, JsonToNode(kv.Value));
                }
                else if (kv.Key == "font_face" || kv.Key == "font_point" || kv.Key == "label_font_face" || kv.Key == "label_font_point" || kv.Key == "comment_font_face" || kv.Key == "comment_font_point")
                {
                    style.Set(kv.Key, JsonToNode(kv.Value));
                }
            }
            if (!style.Has("font_face")) style.Set("font_face", TYNode.Str("Microsoft YaHei UI"));
            if (!style.Has("font_point")) style.Set("font_point", TYNode.Scalar("15"));
            style.Set("color_scheme", TYNode.Str(lightId));
            style.Set("color_scheme_dark", TYNode.Str(darkId));
            // 旧 theme.json 的布局字段用的是旧键名（border_width / hilite_padding / round_corner），迁移产物必须是真实 Weasel UIStyle 主键，
            // 否则旧用户从 theme.json 迁移后边框/内边距会静默失效。
            style = NormalizeLegacyStyle(style);
            root.Set("style", style);
            root.Set("preset_color_schemes", presets);
            // 校验生成结果，防止把非法色值写进种子
            List<ThemeIssue> issues = new List<ThemeIssue>();
            ValidateTheme(root, "theme.yaml", "由 theme.json 生成的 YAML", issues, null);
            if (issues.Count > 0) { error = issues[0].ToString(); return null; }
            return "# BambooIME 主题源（YAML）— 由旧 theme.json 迁移生成：" + id + "\n"
                + "# 这是主题源（base）。编辑器只会写入同目录 " + id + ".custom.yaml 补丁，不会改写本文件。\n"
                + TYaml.Emit(root);
        }

        private static TYNode BuildLegacyScheme(string id, string role, Dictionary<string, object> section, string defaultAuthor)
        {
            TYNode sc = TYNode.NewMap();
            string fallbackName = id + (role == "dark" ? "（深）" : "（浅）");
            string name = JsonUtil.Str(section, "name", fallbackName);
            string author = JsonUtil.Str(section, "author", defaultAuthor);
            sc.Set("name", TYNode.Str(name));
            sc.Set("author", TYNode.Str(author));
            Dictionary<string, object> colors = JsonUtil.Obj(section, "colors");
            if (colors != null)
            {
                foreach (KeyValuePair<string, object> kv in colors)
                {
                    string v = Convert.ToString(kv.Value, CultureInfo.InvariantCulture) ?? "";
                    sc.Set(kv.Key, TYNode.Scalar(v));
                }
            }
            // 旧 theme.json 的颜色按 0xRRGGBB 设计；Weasel 真实默认字节序是 abgr，迁移时必须显式 argb，否则青瓷/晨露等色调错位。
            if (!sc.Has("color_format")) sc.Set("color_format", TYNode.Scalar("argb"));
            return sc;
        }

        // ------------------------------------------------------------ 旧数据迁移 / 种子（新模型：themes 根目录平铺主题文件）

        public const string DefaultThemeFileName = "Bamboo.yaml";
        private const string DefaultThemeBanner = "# BambooIME 默认主题包（base，只读真相）— 用户修改写入同目录 Bamboo.custom.yaml（顶层 patch:），编译产物为 build\\Bamboo.yaml。\n";
        private static readonly string[] BuiltinLegacyThemeIds = { "bamboo-celadon", "bamboo-ink", "bamboo-jade", "bamboo-paper" };

        public static bool IsBuiltinLegacyThemeId(string id)
        {
            foreach (string s in BuiltinLegacyThemeIds) if (string.Equals(s, id, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool IsCustomPatchFileName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.StartsWith(".")) return false;
            return name.EndsWith(".custom.yaml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".custom.yml", StringComparison.OrdinalIgnoreCase);
        }

        private static void CopyFolder(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (string f in Directory.GetFiles(source))
            {
                string dst = Path.Combine(destination, Path.GetFileName(f));
                if (!File.Exists(dst)) File.Copy(f, dst, false);
            }
            foreach (string d in Directory.GetDirectories(source))
            {
                DirectoryInfo di = new DirectoryInfo(d);
                if (di.Name.StartsWith(".") || (di.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                CopyFolder(d, Path.Combine(destination, di.Name));
            }
        }

        /// <summary>旧主题样式键名归一化为真实 Weasel UIStyle 主键：border_width→border、hilite_padding→hilite_padding_x/y、round_corner→hilited_corner_radius。</summary>
        private static TYNode NormalizeLegacyStyle(TYNode style)
        {
            if (style == null || !style.IsMap) return style == null ? null : style.Clone();
            TYNode copy = style.Clone();
            TYNode layout = copy.Get("layout");
            if (layout != null && layout.IsMap)
            {
                TYNode bw = layout.Get("border_width");
                if (bw != null && !layout.Has("border")) layout.Set("border", bw.Clone());
                layout.Remove("border_width");
                TYNode hp = layout.Get("hilite_padding");
                if (hp != null)
                {
                    if (!layout.Has("hilite_padding_x")) layout.Set("hilite_padding_x", hp.Clone());
                    if (!layout.Has("hilite_padding_y")) layout.Set("hilite_padding_y", hp.Clone());
                    layout.Remove("hilite_padding");
                }
                TYNode rc = layout.Get("round_corner");
                if (rc != null)
                {
                    if (!layout.Has("hilited_corner_radius")) layout.Set("hilited_corner_radius", rc.Clone());
                    layout.Remove("round_corner");
                }
            }
            return copy;
        }

        /// <summary>读取旧版 &lt;themes&gt;/&lt;id&gt;/ 目录的有效配置：theme.yaml（或 theme.json）叠加同名旧 companion 补丁。</summary>
        private static TYNode LoadLegacyFolderRoot(string dir, out string error)
        {
            error = null;
            string yaml = Path.Combine(dir, "theme.yaml");
            if (!File.Exists(yaml)) { string yml = Path.Combine(dir, "theme.yml"); if (File.Exists(yml)) yaml = yml; }
            string baseText = null;
            if (File.Exists(yaml))
            {
                try { baseText = File.ReadAllText(yaml, Encoding.UTF8); }
                catch (Exception ex) { error = ex.Message; return null; }
            }
            else
            {
                string json = Path.Combine(dir, "theme.json");
                if (!File.Exists(json)) { error = "目录里没有 theme.yaml 或 theme.json"; return null; }
                try { baseText = LegacyThemeToYaml(File.ReadAllText(json, Encoding.UTF8), Path.GetFileName(dir), out error); }
                catch (Exception ex) { error = ex.Message; return null; }
                if (baseText == null) return null;
            }
            TYNode root; string err;
            if (!TYaml.TryParse(baseText, out root, out err) || root == null || !root.IsMap) { error = "旧主题解析失败：" + err; return null; }
            foreach (string cand in new[] { "theme.custom.yaml", "theme.custom.yml", Path.GetFileName(dir) + ".custom.yaml" })
            {
                string cp = Path.Combine(dir, cand);
                if (!File.Exists(cp)) continue;
                TYNode cr; string ce;
                try { if (!TYaml.TryParse(File.ReadAllText(cp, Encoding.UTF8), out cr, out ce) || cr == null || !cr.IsMap) continue; }
                catch { continue; }
                TYNode pn = cr.Get("patch");
                if (pn == null || !pn.IsMap) continue;
                List<ThemeIssue> issues = new List<ThemeIssue>();
                TYNode patch = ExpandSlashKeys(pn, cand, issues, "");
                if (issues.Count > 0) { error = issues[0].ToString(); return null; }
                root = DeepMerge(root, patch);
                break;
            }
            return root;
        }

        /// <summary>把各 preset 中缺少 color_format 的配色补上 argb（BambooIME 旧数据按 0xRRGGBB 设计；显式写过的 color_format 不改）。</summary>
        public static bool EnsureColorFormatArgb(TYNode root)
        {
            if (root == null || !root.IsMap) return false;
            TYNode presets = root.Get("preset_color_schemes");
            if (presets == null || !presets.IsMap) return false;
            bool changed = false;
            foreach (KeyValuePair<string, TYNode> kv in presets.Items)
            {
                if (kv.Value == null || !kv.Value.IsMap) continue;
                if (!kv.Value.Has("color_format")) { kv.Value.Set("color_format", TYNode.Scalar("argb")); changed = true; }
            }
            return changed;
        }

        /// <summary>把旧内置主题的配色/元数据/样式合并进默认 Bamboo 根（不改写旧目录里的任何文件）。</summary>
        private static bool MergeLegacyIntoBamboo(TYNode bamboo, string id, TYNode legacy)
        {
            if (bamboo == null || legacy == null) return false;
            bool changed = false;
            TYNode metaRoot = bamboo.EnsureMap("bamboo_themes");
            TYNode meta = metaRoot.EnsureMap(id);
            foreach (string k in new[] { "name", "author", "version", "description" })
            {
                TYNode v = legacy.Get(k);
                if (v != null && v.IsScalar && v.Value.Length > 0) { meta.Set(k, v.Clone()); changed = true; }
            }
            TYNode ui = legacy.Get("ui");
            if (ui != null && ui.IsMap) { meta.Set("ui", ui.Clone()); changed = true; }
            TYNode legacyStyle = legacy.Get("style");
            if (legacyStyle != null && legacyStyle.IsMap)
            {
                TYNode norm = NormalizeLegacyStyle(legacyStyle);
                meta.Set("style", norm.Clone());
                if (string.Equals(id, "bamboo-jade", StringComparison.OrdinalIgnoreCase))
                {
                    // 默认主题包的共享 style 沿用旧默认主题“苍竹·晨露”的实际样式，其余键（如 label/comment 字体）保留种子默认。
                    TYNode targetStyle = bamboo.EnsureMap("style");
                    DeepMergeInto(targetStyle, norm);
                    changed = true;
                }
            }
            TYNode presets = legacy.Get("preset_color_schemes");
            if (presets != null && presets.IsMap)
            {
                TYNode target = bamboo.EnsureMap("preset_color_schemes");
                foreach (KeyValuePair<string, TYNode> kv in presets.Items)
                {
                    if (kv.Value == null || !kv.Value.IsMap) continue;
                    string pid = kv.Key ?? "";
                    if (pid.Length == 0 || !SchemeIdRegex.IsMatch(pid)) continue;
                    TYNode sc = kv.Value.Clone();
                    if (!sc.Has("color_format")) sc.Set("color_format", TYNode.Scalar("argb"));
                    target.Set(pid, sc);
                    changed = true;
                }
            }
            return changed;
        }

        private static TYNode DefaultStyleNode(string lightSchemeId, string darkSchemeId)
        {
            TYNode style = TYNode.NewMap();
            style.Set("font_face", TYNode.Str("Microsoft YaHei UI"));
            style.Set("font_point", TYNode.Scalar("15"));
            style.Set("label_font_face", TYNode.Str("Microsoft YaHei UI"));
            style.Set("label_font_point", TYNode.Scalar("15"));
            style.Set("comment_font_face", TYNode.Str("Microsoft YaHei UI"));
            style.Set("comment_font_point", TYNode.Scalar("15"));
            style.Set("inline_preedit", TYNode.Scalar("true"));
            style.Set("preedit_type", TYNode.Scalar("composition"));
            style.Set("antialias_mode", TYNode.Scalar("default"));
            style.Set("hover_type", TYNode.Scalar("semi_hilite"));
            TYNode layout = TYNode.NewMap();
            layout.Set("type", TYNode.Scalar("horizontal"));
            layout.Set("align_type", TYNode.Scalar("top"));
            layout.Set("corner_radius", TYNode.Scalar("8"));
            layout.Set("border", TYNode.Scalar("2"));
            layout.Set("shadow_radius", TYNode.Scalar("8"));
            layout.Set("shadow_offset_x", TYNode.Scalar("0"));
            layout.Set("shadow_offset_y", TYNode.Scalar("2"));
            layout.Set("margin_x", TYNode.Scalar("14"));
            layout.Set("margin_y", TYNode.Scalar("8"));
            layout.Set("spacing", TYNode.Scalar("8"));
            layout.Set("candidate_spacing", TYNode.Scalar("6"));
            layout.Set("hilite_padding_x", TYNode.Scalar("4"));
            layout.Set("hilite_padding_y", TYNode.Scalar("4"));
            layout.Set("hilite_spacing", TYNode.Scalar("4"));
            layout.Set("hilited_corner_radius", TYNode.Scalar("8"));
            layout.Set("min_width", TYNode.Scalar("0"));
            layout.Set("max_width", TYNode.Scalar("0"));
            layout.Set("min_height", TYNode.Scalar("0"));
            layout.Set("max_height", TYNode.Scalar("0"));
            layout.Set("baseline", TYNode.Scalar("0"));
            layout.Set("linespacing", TYNode.Scalar("0"));
            style.Set("layout", layout);
            style.Set("color_scheme", TYNode.Str(lightSchemeId ?? ""));
            style.Set("color_scheme_dark", TYNode.Str(darkSchemeId ?? ""));
            return style;
        }

        private static TYNode FallbackScheme(string name, string textColor, string backColor, string hiliteBack, string hiliteText)
        {
            TYNode sc = TYNode.NewMap();
            sc.Set("name", TYNode.Str(name));
            sc.Set("author", TYNode.Str("BambooIME"));
            sc.Set("color_format", TYNode.Scalar("argb"));
            sc.Set("text_color", TYNode.Scalar(textColor));
            sc.Set("back_color", TYNode.Scalar(backColor));
            sc.Set("border_color", TYNode.Scalar("0xcbdccf"));
            sc.Set("shadow_color", TYNode.Scalar("0x55000000"));
            sc.Set("hilited_text_color", TYNode.Scalar(textColor));
            sc.Set("hilited_back_color", TYNode.Scalar("0xe3eee5"));
            sc.Set("hilited_shadow_color", TYNode.Scalar("0x00000000"));
            sc.Set("hilited_candidate_text_color", TYNode.Scalar(hiliteText));
            sc.Set("hilited_candidate_back_color", TYNode.Scalar(hiliteBack));
            sc.Set("hilited_candidate_shadow_color", TYNode.Scalar("0x00000000"));
            sc.Set("candidate_text_color", TYNode.Scalar(textColor));
            sc.Set("candidate_back_color", TYNode.Scalar(backColor));
            sc.Set("candidate_shadow_color", TYNode.Scalar("0x00000000"));
            sc.Set("comment_text_color", TYNode.Scalar("0x63796b"));
            sc.Set("hilited_comment_text_color", TYNode.Scalar("0xffffff"));
            sc.Set("label_color", TYNode.Scalar("0x6b8574"));
            return sc;
        }

        /// <summary>安装目录缺少 seed\themes\Bamboo.yaml 时的最小兜底默认包（单套苍竹浅/深），保证主题工作室仍可用。</summary>
        private static TYNode BuildFallbackBambooRoot()
        {
            TYNode root = TYNode.NewMap();
            root.Set("schema", TYNode.Str("bamboo-theme/2"));
            root.Set("id", TYNode.Str("Bamboo"));
            root.Set("name", TYNode.Str("苍竹"));
            root.Set("author", TYNode.Str("BambooIME"));
            root.Set("version", TYNode.Str("2.0.0"));
            root.Set("description", TYNode.Str("BambooIME 默认主题包"));
            root.Set("style", DefaultStyleNode("bamboo-jade-light", "bamboo-jade-dark"));
            TYNode presets = TYNode.NewMap();
            presets.Set("bamboo-jade-light", FallbackScheme("苍竹·晨露（浅）", "0x1b2b22", "0xf7faf6", "0x2e6a4f", "0xffffff"));
            presets.Set("bamboo-jade-dark", FallbackScheme("苍竹·晨露（深）", "0xe6f0e9", "0x142019", "0x8fd0aa", "0x0b1a12"));
            root.Set("preset_color_schemes", presets);
            return root;
        }

        private static int CountSchemes(TYNode root)
        {
            TYNode presets = root != null && root.IsMap ? root.Get("preset_color_schemes") : null;
            return presets != null && presets.IsMap ? presets.Items.Count : 0;
        }

        /// <summary>
        /// 补齐主题 YAML 种子 / 迁移旧数据（幂等、绝不覆盖已存在的目标）：
        /// 1) 旧版 &lt;themes&gt;/&lt;内置 id&gt;/（theme.yaml / theme.custom.yaml / theme.json）合并进默认 themes\Bamboo.yaml（仅当 Bamboo.yaml 不存在）；
        /// 2) 其它旧版主题文件夹 &lt;id&gt;/theme.yaml(|.json)（+旧 companion）迁移为根目录平铺 &lt;id&gt;.yaml（+ &lt;id&gt;.custom.yaml，仅当目标不存在）；
        /// 3) 从 seed\themes 复制缺失的平铺基文件/补丁/编译产物（含 Bamboo.yaml）；缺失时用兜底默认包写出 Bamboo.yaml；
        /// 4) 被迁移过的旧目录整目录复制到 backups\themes\legacy-&lt;时间戳&gt;\ 保留，旧目录本身不删除不修改。
        /// </summary>
        public static int EnsureStudioSeeds(List<string> log)
        {
            if (log == null) log = new List<string>();
            int created = 0;
            string themesDir = DataStore.ThemesDir;
            Directory.CreateDirectory(themesDir);
            string seedThemes = Path.Combine(DataStore.InstallDir, "seed", "themes");
            string bambooPath = Path.Combine(themesDir, DefaultThemeFileName);
            bool bambooExisted = File.Exists(bambooPath);

            TYNode seedBamboo = null;
            string seedBambooPath = Path.Combine(seedThemes, DefaultThemeFileName);
            if (File.Exists(seedBambooPath))
            {
                try
                {
                    TYNode n; string e;
                    if (TYaml.TryParse(File.ReadAllText(seedBambooPath, Encoding.UTF8), out n, out e) && n != null && n.IsMap) seedBamboo = n;
                }
                catch { }
            }
            TYNode bambooDraft = null;
            bool bambooPending = false;
            if (!bambooExisted)
            {
                bambooDraft = seedBamboo != null ? seedBamboo.Clone() : BuildFallbackBambooRoot();
                bambooPending = true;
            }

            List<string> migratedFolders = new List<string>();
            try
            {
                foreach (DirectoryInfo dir in new DirectoryInfo(themesDir).GetDirectories())
                {
                    try
                    {
                        if (dir.Name.StartsWith(".") || string.Equals(dir.Name, "build", StringComparison.OrdinalIgnoreCase) || (dir.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (IsBuiltinLegacyThemeId(dir.Name))
                        {
                            if (bambooExisted) continue; // 目标已存在：绝不覆盖用户已有的 Bamboo.yaml
                            string err;
                            TYNode legacy = LoadLegacyFolderRoot(dir.FullName, out err);
                            if (legacy == null)
                            {
                                if (!string.IsNullOrEmpty(err)) log.Add("旧内置主题 " + dir.Name + " 未迁移（" + err + "）");
                                continue;
                            }
                            if (MergeLegacyIntoBamboo(bambooDraft, dir.Name, legacy))
                            {
                                migratedFolders.Add(dir.Name);
                                log.Add("已把旧内置主题 " + dir.Name + " 合并进 themes/Bamboo.yaml（旧目录保留并备份）");
                            }
                            continue;
                        }
                        // 用户自建旧文件夹主题 → 平铺 themes/<id>.yaml（目标已存在则完全不动）
                        string targetPath = Path.Combine(themesDir, dir.Name + ".yaml");
                        if (File.Exists(targetPath) || File.Exists(Path.Combine(themesDir, dir.Name + ".yml"))) continue;
                        string baseText = null;
                        string yamlPath = Path.Combine(dir.FullName, "theme.yaml");
                        if (!File.Exists(yamlPath)) yamlPath = Path.Combine(dir.FullName, "theme.yml");
                        if (File.Exists(yamlPath))
                        {
                            try { baseText = File.ReadAllText(yamlPath, Encoding.UTF8); } catch { baseText = null; }
                        }
                        string jsonErr = null;
                        if (baseText == null)
                        {
                            string json = Path.Combine(dir.FullName, "theme.json");
                            if (!File.Exists(json)) continue;
                            string y;
                            try { y = LegacyThemeToYaml(File.ReadAllText(json, Encoding.UTF8), dir.Name, out jsonErr); } catch (Exception ex) { y = null; jsonErr = ex.Message; }
                            if (y == null) { log.Add("旧主题 " + dir.Name + " 迁移失败（保持原样）：" + jsonErr); continue; }
                            baseText = y;
                        }
                        TYNode parsed; string perr;
                        if (!TYaml.TryParse(baseText, out parsed, out perr) || parsed == null || !parsed.IsMap)
                        {
                            log.Add("旧主题 " + dir.Name + " 无法解析为 YAML 映射（保持原样）：" + perr);
                            continue;
                        }
                        EnsureColorFormatArgb(parsed);
                        WriteAtomic(targetPath, "# BambooIME 主题包（base）— 由旧版 " + dir.Name + "/theme.yaml 迁移（旧目录保留并备份）\n" + TYaml.Emit(parsed));
                        created++;
                        bool hadCustom = false;
                        foreach (string cand in new[] { "theme.custom.yaml", "theme.custom.yml", dir.Name + ".custom.yaml" })
                        {
                            string cp = Path.Combine(dir.FullName, cand);
                            if (!File.Exists(cp)) continue;
                            string dst = Path.Combine(themesDir, dir.Name + ".custom.yaml");
                            if (!File.Exists(dst)) { File.Copy(cp, dst, false); hadCustom = true; }
                            break;
                        }
                        migratedFolders.Add(dir.Name);
                        log.Add("已将旧主题目录 " + dir.Name + " 迁移为平铺主题 " + dir.Name + ".yaml" + (hadCustom ? "（含 companion 补丁）" : "") + "；旧目录保留并备份");
                    }
                    catch (Exception ex) { log.Add("处理旧主题目录 " + dir.Name + " 失败：" + ex.Message); }
                }
            }
            catch (Exception ex) { log.Add("扫描旧主题目录失败：" + ex.Message); }

            // 3) 从种子补齐缺失的平铺主题文件 / 补丁 / 编译产物（绝不覆盖已有文件）
            try
            {
                if (Directory.Exists(seedThemes))
                {
                    foreach (FileInfo f in new DirectoryInfo(seedThemes).GetFiles())
                    {
                        if (f.Name.StartsWith(".")) continue;
                        if (!IsSourceFileName(f.Name) && !IsCustomPatchFileName(f.Name)) continue;
                        if (bambooPending && string.Equals(f.Name, DefaultThemeFileName, StringComparison.OrdinalIgnoreCase)) continue; // 由下方统一写出（种子 + 旧数据合并结果）
                        string target = Path.Combine(themesDir, f.Name);
                        if (File.Exists(target)) continue;
                        try { File.Copy(f.FullName, target, false); log.Add("已预装主题文件：" + f.Name); created++; }
                        catch (Exception ex) { log.Add("预装主题文件 " + f.Name + " 失败：" + ex.Message); }
                    }
                    string seedBuild = Path.Combine(seedThemes, "build");
                    if (Directory.Exists(seedBuild))
                    {
                        string userBuild = Path.Combine(themesDir, "build");
                        Directory.CreateDirectory(userBuild);
                        foreach (FileInfo f in new DirectoryInfo(seedBuild).GetFiles())
                        {
                            if (f.Name.StartsWith(".") || !IsSourceFileName(f.Name)) continue;
                            string target = Path.Combine(userBuild, f.Name);
                            if (File.Exists(target)) continue;
                            try { File.Copy(f.FullName, target, false); } catch { }
                        }
                    }
                }
            }
            catch (Exception ex) { log.Add("预装主题文件失败：" + ex.Message); }

            // 4) 默认 Bamboo.yaml 仍不存在 → 写出种子/合并结果/兜底包
            if (!File.Exists(bambooPath))
            {
                TYNode outRoot = bambooDraft ?? seedBamboo ?? BuildFallbackBambooRoot();
                try
                {
                    bool legacyMerged = migratedFolders.Exists(delegate(string n) { return IsBuiltinLegacyThemeId(n); });
                    WriteAtomic(bambooPath, DefaultThemeBanner + TYaml.Emit(outRoot));
                    created++;
                    log.Add("已生成默认主题包 themes/Bamboo.yaml（" + CountSchemes(outRoot) + " 套配色" + (legacyMerged ? "，含旧内置主题合并" : "") + "）");
                }
                catch (Exception ex) { log.Add("写入默认主题包 Bamboo.yaml 失败：" + ex.Message); }
            }

            // 4.5) 已有用户默认主题包时，把新版种子新增的来源主题元数据（如 wechat 的设置页调色板）补进
            //      bamboo_themes；只新增缺失条目，绝不覆盖用户已有条目，幂等。
            if (File.Exists(bambooPath) && seedBamboo != null)
            {
                try { MergeSeedBambooMeta(bambooPath, seedBamboo, log); }
                catch (Exception ex) { log.Add("合并新版默认主题元数据失败：" + ex.Message); }
            }

            // 5) 备份被迁移过的旧目录（整目录复制，不移动、不删除）
            if (migratedFolders.Count > 0)
            {
                try
                {
                    string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
                    string backupRoot = Path.Combine(DataStore.BackupsDir, "themes", "legacy-" + stamp);
                    foreach (string name in migratedFolders)
                    {
                        string src = Path.Combine(themesDir, name);
                        if (Directory.Exists(src)) CopyFolder(src, Path.Combine(backupRoot, name));
                    }
                    log.Add("旧主题目录已备份到：" + backupRoot);
                    try { DataRetention.PruneBackups(DataStore.BackupsDir); } catch { }
                }
                catch (Exception ex) { log.Add("备份旧主题目录失败：" + ex.Message); }
            }
            return created;
        }

        /// <summary>
        /// 升级迁移：用户已有 themes\Bamboo.yaml 时，新版种子默认主题包里新增的 bamboo_themes 来源主题
        /// （目前用于 wechat 的设置中心调色板）补写进用户文件。只新增缺失键，已存在的条目一律不动；
        /// 有实际改动时先备份到 backups\themes 再原子替换，重复调用无操作。
        /// </summary>
        private static int MergeSeedBambooMeta(string bambooPath, TYNode seedBamboo, List<string> log)
        {
            if (seedBamboo == null || !seedBamboo.IsMap) return 0;
            TYNode seedMeta = seedBamboo.Get("bamboo_themes");
            if (seedMeta == null || !seedMeta.IsMap || seedMeta.Items == null) return 0;
            string text;
            try { text = File.ReadAllText(bambooPath, Encoding.UTF8); }
            catch (Exception ex) { log.Add("读取默认主题包失败，跳过新版主题元数据合并：" + ex.Message); return 0; }
            TYNode root; string err;
            // 已有文件解析失败或结构异常时保持原样：不写回，也不在“首次启动/升级”日志里报错
            // （用户手工改坏的主题文件留待主题编辑器给出定位提示）。
            if (!TYaml.TryParse(text, out root, out err) || root == null || !root.IsMap) return 0;
            TYNode existingMeta = root.Get("bamboo_themes");
            if (existingMeta != null && !existingMeta.IsMap) return 0;
            if (existingMeta == null) existingMeta = root.EnsureMap("bamboo_themes");
            List<string> added = new List<string>();
            foreach (KeyValuePair<string, TYNode> kv in seedMeta.Items)
            {
                if (string.IsNullOrEmpty(kv.Key) || kv.Value == null) continue;
                if (existingMeta.Get(kv.Key) != null) continue;
                existingMeta.Items.Add(new KeyValuePair<string, TYNode>(kv.Key, kv.Value.Clone()));
                added.Add(kv.Key);
            }
            if (added.Count == 0) return 0;
            try
            {
                string backupDir = Path.Combine(DataStore.BackupsDir, "themes");
                Directory.CreateDirectory(backupDir);
                string backup = Path.Combine(backupDir, "Bamboo-before-seed-meta-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ".yaml");
                File.WriteAllText(backup, text, new UTF8Encoding(false));
                log.Add("已备份旧 themes/Bamboo.yaml 到：" + backup);
                try { DataRetention.PruneBackups(DataStore.BackupsDir); } catch { }
            }
            catch (Exception ex) { log.Add("备份 themes/Bamboo.yaml 失败（继续合并）：" + ex.Message); }
            WriteAtomic(bambooPath, DefaultThemeBanner + TYaml.Emit(root));
            log.Add("已把新版默认主题元数据合并进 themes/Bamboo.yaml：" + string.Join("、", added.ToArray()));
            return added.Count;
        }

        private static void CopyFolderFile(string source, string destination)
        {
            if (File.Exists(destination)) return;
            string dir = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.Copy(source, destination, false);
        }

        // ============================================================ 角色（bamboo.json: candidate_theme + active_theme）

        private static Dictionary<string, object> GetDict(Dictionary<string, object> state, string key)
        {
            if (state == null) return null;
            object v;
            return state.TryGetValue(key, out v) ? v as Dictionary<string, object> : null;
        }

        private static ThemeRole RoleFromDict(Dictionary<string, object> d)
        {
            ThemeRole r = new ThemeRole();
            if (d == null) return r;
            r.File = JsonUtil.Str(d, "file", "").Replace('\\', '/').TrimStart('/');
            r.Scheme = JsonUtil.Str(d, "scheme", "");
            return r;
        }

        private static Dictionary<string, object> RoleToDict(ThemeRole r)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["file"] = r == null ? "" : (r.File ?? "");
            d["scheme"] = r == null ? "" : (r.Scheme ?? "");
            return d;
        }

        /// <summary>读取 bamboo.json 的 candidate_theme（浅/深角色）。未配置时返回不完整的空角色。</summary>
        public static ThemeRoles GetRoles(Dictionary<string, object> state)
        {
            ThemeRoles roles = new ThemeRoles();
            Dictionary<string, object> ct = GetDict(state, "candidate_theme");
            if (ct == null) return roles;
            roles.Light = RoleFromDict(GetDict(ct, "light"));
            roles.Dark = RoleFromDict(GetDict(ct, "dark"));
            return roles;
        }

        public static void SetRoles(Dictionary<string, object> state, ThemeRoles roles)
        {
            if (state == null || roles == null) return;
            Dictionary<string, object> ct = GetDict(state, "candidate_theme");
            if (ct == null) { ct = new Dictionary<string, object>(); state["candidate_theme"] = ct; }
            ct["light"] = RoleToDict(roles.Light);
            ct["dark"] = RoleToDict(roles.Dark);
        }

        /// <summary>candidate_theme 是否显式带有 auto 标志（新版数据）。</summary>
        public static bool HasCandidateAuto(Dictionary<string, object> state)
        {
            Dictionary<string, object> ct = GetDict(state, "candidate_theme");
            if (ct == null || !ct.ContainsKey("auto")) return false;
            object v = ct["auto"];
            if (v is bool) return true;
            string s = v as string;
            bool b;
            return s != null && bool.TryParse(s, out b);
        }

        /// <summary>
        /// 候选窗配色是否随系统深浅色自动切换（bamboo.json: candidate_theme.auto）。
        /// 旧数据没有 auto 时回退 appearance.mode：system 即自动，light/dark 为固定。
        /// </summary>
        public static bool GetCandidateAuto(Dictionary<string, object> state)
        {
            Dictionary<string, object> ct = GetDict(state, "candidate_theme");
            if (ct != null && ct.ContainsKey("auto"))
            {
                object v = ct["auto"];
                if (v is bool) return (bool)v;
                if (v is string) { bool b; if (bool.TryParse((string)v, out b)) return b; }
            }
            string mode = DataStore.GetAppearanceMode(state);
            return string.Equals(mode, "system", StringComparison.OrdinalIgnoreCase)
                || string.Equals(mode, "scheme", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>设置候选窗是否随系统深浅色自动切换；不覆盖 light/dark 角色。</summary>
        public static void SetCandidateAuto(Dictionary<string, object> state, bool auto)
        {
            if (state == null) return;
            Dictionary<string, object> ct = GetDict(state, "candidate_theme");
            if (ct == null) { ct = new Dictionary<string, object>(); state["candidate_theme"] = ct; }
            ct["auto"] = auto;
        }

        /// <summary>
        /// 应用候选窗配色时使用的模式：自动 → system（浅色模式用 light、深色模式用 dark）；
        /// 固定 → light（此时 light 与 dark 存同一套配色，两者都写这一套）。
        /// 旧数据没有 auto 时沿用 appearance.mode 决定（light/dark 固定、system 跟随）。
        /// </summary>
        public static string GetCandidateApplyMode(Dictionary<string, object> state)
        {
            if (HasCandidateAuto(state))
                return GetCandidateAuto(state) ? "system" : "light";
            string mode = DataStore.GetAppearanceMode(state);
            return (mode == "light" || mode == "dark") ? mode : "system";
        }

        /// <summary>
        /// 当前候选窗实际生效的那套配色方案（按 candidate_theme.auto / appearance.mode 与系统深浅解析角色后取得）。
        /// 无法解析（没有主题源、角色为空、方案不存在）时返回 null。
        /// </summary>
        public static ThemeScheme GetEffectiveCandidateScheme(Dictionary<string, object> state, List<ThemeSource> sources, bool systemDark)
        {
            try
            {
                if (sources == null) sources = LoadAll();
                ThemeRoles roles = ResolveRoles(state, sources);
                if (roles == null) return null;
                string apply = GetCandidateApplyMode(state);
                ThemeRole role = apply == "dark" ? roles.Dark
                    : (apply == "light" ? roles.Light : (systemDark ? roles.Dark : roles.Light));
                if (role == null || role.IsEmpty || string.IsNullOrEmpty(role.Scheme)) return null;
                ThemeSource src = FindSourceByFile(sources, role.File);
                return src == null ? null : src.FindScheme(role.Scheme);
            }
            catch { return null; }
        }

        /// <summary>
        /// 判断一套配色实际是深色还是浅色：优先按方案角色（id/名称的浅/深标识），
        /// 通用方案按背景色 back_color 的亮度判断；无法判断返回 null。
        /// </summary>
        public static bool? SchemeIsDark(ThemeScheme scheme)
        {
            if (scheme == null) return null;
            string role = scheme.Role;
            if (role == "dark") return true;
            if (role == "light") return false;
            int r, g, b;
            if (!TryParseRgb(scheme.Get("back_color", ""), out r, out g, out b)) return null;
            double luminance = 0.299 * r + 0.587 * g + 0.114 * b;
            return luminance < 128.0;
        }

        private static bool TryParseRgb(string text, out int r, out int g, out int b)
        {
            r = g = b = 0;
            if (string.IsNullOrEmpty(text)) return false;
            string t = text.Trim();
            if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t.Substring(2);
            else if (t.StartsWith("#", StringComparison.Ordinal)) t = t.Substring(1);
            if (t.Length == 0 || t.Length > 16) return false;
            ulong v;
            if (!ulong.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return false;
            r = (int)((v >> 16) & 0xFF);
            g = (int)((v >> 8) & 0xFF);
            b = (int)(v & 0xFF);
            return true;
        }

        /// <summary>
        /// 为某主题包挑选默认浅/深配色：默认包 Bamboo 优先沿用旧默认“苍竹·晨露”的 bamboo-jade-light/dark；
        /// 额外主题优先 &lt;文件名&gt;-light/-dark，其次按方案角色（浅/深）挑选，最后回退第一套（通用方案浅深共用）。
        /// </summary>
        public static ThemeRoles DefaultRolesFor(ThemeSource src)
        {
            ThemeRoles roles = new ThemeRoles();
            if (src == null || src.Schemes.Count == 0) return roles;
            string stem = Stem(src.FileName ?? "");
            string lightId = null, darkId = null;
            if (src.IsDefault)
            {
                lightId = PickScheme(src, "bamboo-jade-light", "light");
                darkId = PickScheme(src, "bamboo-jade-dark", "dark");
            }
            else
            {
                lightId = PickScheme(src, stem + "-light", "light");
                darkId = PickScheme(src, stem + "-dark", "dark");
            }
            if (lightId == null) lightId = PickExplicitRole(src, "light");
            if (darkId == null) darkId = PickExplicitRole(src, "dark");
            if (lightId == null) lightId = src.Schemes[0].Id;
            if (darkId == null) darkId = lightId;
            roles.Light = new ThemeRole { File = src.RelativePath, Scheme = lightId };
            roles.Dark = new ThemeRole { File = src.RelativePath, Scheme = darkId };
            return roles;
        }

        private static string PickExplicitRole(ThemeSource src, string want)
        {
            if (src == null) return null;
            foreach (ThemeScheme s in src.Schemes) if (string.Equals(s.Role, want, StringComparison.OrdinalIgnoreCase)) return s.Id;
            return null;
        }

        /// <summary>按相对路径/文件名在主题源列表里查找主题包。</summary>
        public static ThemeSource FindSourceByFile(List<ThemeSource> sources, string file)
        {
            if (sources == null || string.IsNullOrEmpty(file)) return null;
            string f = file.Replace('\\', '/').Trim().TrimStart('/');
            int slash = f.LastIndexOf('/');
            if (slash >= 0) f = f.Substring(slash + 1); // 旧角色可能带目录前缀（bamboo-jade/theme.yaml）
            foreach (ThemeSource s in sources)
                if (string.Equals(s.RelativePath, file.Replace('\\', '/').Trim(), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(s.FileName, f, StringComparison.OrdinalIgnoreCase)) return s;
            return null;
        }

        /// <summary>默认主题包 themes/Bamboo.yaml（或 Bamboo.yml）；不存在返回 null。</summary>
        public static ThemeSource FindDefaultSource(List<ThemeSource> sources)
        {
            if (sources == null) return null;
            foreach (ThemeSource s in sources) if (s.IsDefault) return s;
            return null;
        }

        /// <summary>在全部主题源中查找包含指定 scheme id 的主题源（优先默认包 Bamboo.yaml）。</summary>
        public static ThemeSource FindSourceWithScheme(List<ThemeSource> sources, string schemeId)
        {
            if (sources == null || string.IsNullOrEmpty(schemeId)) return null;
            ThemeSource fallback = null;
            foreach (ThemeSource s in sources)
            {
                if (!s.Ok || s.FindScheme(schemeId) == null) continue;
                if (s.IsDefault) return s;
                if (fallback == null) fallback = s;
            }
            return fallback;
        }

        /// <summary>
        /// 旧角色 → 新平铺主题模型：保留浅/深各自选中的 scheme；file 若是旧目录路径（bamboo-ink/theme.yaml）或已不存在的文件，
        /// 则按 scheme 在现有主题源中找回并改写为平铺文件名（通常为 Bamboo.yaml）；仍找不到时按旧主题 id 推断浅/深方案。
        /// </summary>
        public static ThemeRoles NormalizeRoles(ThemeRoles roles, List<ThemeSource> sources)
        {
            ThemeRoles result = new ThemeRoles();
            if (roles == null || sources == null) return result;
            result.Light = NormalizeRole(roles.Light, sources, "light");
            result.Dark = NormalizeRole(roles.Dark, sources, "dark");
            return result;
        }

        private static ThemeRole NormalizeRole(ThemeRole role, List<ThemeSource> sources, string wantRole)
        {
            if (role == null) return new ThemeRole();
            string scheme = role.Scheme ?? "";
            ThemeSource src = FindSourceByFile(sources, role.File);
            if (src != null && src.Ok && src.FindScheme(scheme) != null)
                return new ThemeRole { File = src.RelativePath, Scheme = scheme };
            if (!string.IsNullOrEmpty(scheme))
            {
                ThemeSource byScheme = FindSourceWithScheme(sources, scheme);
                if (byScheme != null) return new ThemeRole { File = byScheme.RelativePath, Scheme = scheme };
            }
            string legacyId = LegacyThemeIdOf(role.File);
            // 只有旧版内置主题目录（bamboo-celadon/ink/jade/paper）才按 id 推断浅/深方案；
            // 其它找不到的 file/scheme 一律清空该角色（交给 ResolveRoles 回退），绝不随意挑一个同角色的方案冒充用户选择。
            if (IsBuiltinLegacyThemeId(legacyId))
            {
                ThemeSource bamboo = FindDefaultSource(sources);
                if (bamboo != null)
                {
                    string exact = legacyId + "-" + wantRole;
                    foreach (ThemeScheme s in bamboo.Schemes)
                        if (string.Equals(s.Id, exact, StringComparison.OrdinalIgnoreCase))
                            return new ThemeRole { File = bamboo.RelativePath, Scheme = s.Id };
                }
            }
            return new ThemeRole();
        }

        private static string LegacyThemeIdOf(string file)
        {
            string f = (file ?? "").Replace('\\', '/').Trim();
            if (f.Length == 0) return "";
            if (f.EndsWith("/theme.yaml", StringComparison.OrdinalIgnoreCase) || f.EndsWith("/theme.yml", StringComparison.OrdinalIgnoreCase))
            {
                int slash = f.LastIndexOf('/');
                return slash > 0 ? f.Substring(0, slash) : "";
            }
            if (f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)) return Stem(Path.GetFileName(f));
            return f;
        }

        /// <summary>
        /// 解析当前应使用的浅/深角色：已保存角色（自动映射旧路径）→ 旧 active_theme 推断 → 默认包默认角色。
        /// 任何一步失败都会继续回退，保证返回角色（may be incomplete 仅当没有任何可用主题源）。
        /// </summary>
        public static ThemeRoles ResolveRoles(Dictionary<string, object> state, List<ThemeSource> sources)
        {
            ThemeRoles roles = NormalizeRoles(GetRoles(state), sources);
            if (roles.IsComplete && ValidateRoles(roles, sources) == null) return roles;
            ThemeRoles legacy = ResolveLegacyActiveRoles(state, sources);
            if (legacy.IsComplete && ValidateRoles(legacy, sources) == null) return legacy;
            ThemeSource chosen = FindDefaultSource(sources);
            if (chosen == null && sources != null && sources.Count > 0) chosen = sources[0];
            return DefaultRolesFor(chosen);
        }

        private static string PickScheme(ThemeSource src, string exactId, string roleWord)
        {
            foreach (ThemeScheme s in src.Schemes) if (string.Equals(s.Id, exactId, StringComparison.OrdinalIgnoreCase)) return s.Id;
            foreach (ThemeScheme s in src.Schemes)
                if (s.Id.EndsWith("-" + roleWord, StringComparison.OrdinalIgnoreCase) || s.Id.EndsWith("_" + roleWord, StringComparison.OrdinalIgnoreCase)) return s.Id;
            foreach (ThemeScheme s in src.Schemes)
                if (s.Id.IndexOf(roleWord, StringComparison.OrdinalIgnoreCase) >= 0) return s.Id;
            return null;
        }

        /// <summary>若主题文件位于带 theme.json 的旧式目录（&lt;id&gt;/theme.yaml），同步 active_theme（Palette/Overview/Wanxiang 使用）。</summary>
        public static void SyncLegacyActiveTheme(Dictionary<string, object> state, string relativePath)
        {
            if (state == null || string.IsNullOrEmpty(relativePath)) return;
            string rel = relativePath.Replace('\\', '/');
            int slash = rel.IndexOf('/');
            if (slash <= 0) return;
            string first = rel.Substring(0, slash);
            string dir = SafeCombine(DataStore.ThemesDir, first);
            if (dir != null && File.Exists(Path.Combine(dir, "theme.json"))) state["active_theme"] = first;
        }

        /// <summary>
        /// 把设置中心旧 “active_theme”（bamboo-jade 等内置 id）解析成新模型的主题文件与浅/深方案：
        /// 内置 id 映射到默认包 Bamboo.yaml 内的 &lt;id&gt;-light / &lt;id&gt;-dark；其它 id 匹配平铺文件名 &lt;id&gt;.yaml。
        /// </summary>
        public static ThemeRoles ResolveLegacyActiveRoles(Dictionary<string, object> state, List<ThemeSource> validSources)
        {
            ThemeRoles roles = new ThemeRoles();
            string legacy = DataStore.GetActiveTheme(state);
            if (string.IsNullOrEmpty(legacy) || validSources == null) return roles;
            if (IsBuiltinLegacyThemeId(legacy))
            {
                ThemeSource bamboo = FindDefaultSource(validSources);
                if (bamboo != null && bamboo.Ok)
                {
                    string l = ExactOrRole(bamboo, legacy + "-light", "light");
                    string d = ExactOrRole(bamboo, legacy + "-dark", "dark");
                    if (l != null && d != null)
                    {
                        roles.Light = new ThemeRole { File = bamboo.RelativePath, Scheme = l };
                        roles.Dark = new ThemeRole { File = bamboo.RelativePath, Scheme = d };
                        return roles;
                    }
                }
            }
            foreach (ThemeSource s in validSources)
            {
                if (!s.Ok) continue;
                string stem = Stem(s.FileName ?? "");
                string first = s.Folder.TrimEnd('/');
                if (!string.Equals(stem, legacy, StringComparison.OrdinalIgnoreCase) && !string.Equals(first, legacy, StringComparison.OrdinalIgnoreCase)) continue;
                string lightId = PickScheme(s, legacy + "-light", "light");
                string darkId = PickScheme(s, legacy + "-dark", "dark");
                if (lightId == null || darkId == null) continue;
                roles.Light = new ThemeRole { File = s.RelativePath, Scheme = lightId };
                roles.Dark = new ThemeRole { File = s.RelativePath, Scheme = darkId };
                return roles;
            }
            return roles;
        }

        private static string ExactOrRole(ThemeSource src, string exactId, string roleWord)
        {
            foreach (ThemeScheme s in src.Schemes) if (string.Equals(s.Id, exactId, StringComparison.OrdinalIgnoreCase)) return s.Id;
            return PickExplicitRole(src, roleWord);
        }

        /// <summary>检查给定角色是否仍指向存在且编译成功的源文件/方案；返回错误说明或 null。</summary>
        public static string ValidateRoles(ThemeRoles roles, List<ThemeSource> sources)
        {
            if (roles == null || !roles.IsComplete) return "尚未选定浅色/深色配色角色";
            foreach (ThemeRole r in new[] { roles.Light, roles.Dark })
            {
                ThemeSource s = sources == null ? null : sources.Find(delegate(ThemeSource x) { return string.Equals(x.RelativePath, r.File, StringComparison.OrdinalIgnoreCase); });
                if (s == null) return "找不到主题源：" + r.File;
                if (!s.Ok) return "主题源有错误：" + (s.Errors.Count > 0 ? s.Errors[0].ToString() : r.File);
                if (s.FindScheme(r.Scheme) == null) return "主题源 " + r.File + " 中找不到配色方案：" + r.Scheme;
            }
            return null;
        }

        // ============================================================ 新建主题模板

        /// <summary>
        /// 生成一个新主题（单套配色 scheme id = id）的 YAML 源文本。template 非空时克隆其配色字段（用于“另存为/新建”）。
        /// root 保留 schema/id/name/author/version，style 带常用默认布局字段。
        /// </summary>
        /// <summary>把任意显示名/id 清洗为合法的 ASCII scheme id：非法片段折成单个 '-' 并去掉首尾 '-'；若完全没有 ASCII 字符（如纯中文），用稳定 FNV-1a 哈希生成 "theme-xxxxxxxx"，避免不同名字撞成同一个 id。</summary>
        public static string SanitizeThemeId(string id)
        {
            string raw = (id ?? "").Trim();
            string safeId = Regex.Replace(raw, @"[^A-Za-z0-9_.\-]+", "-").Trim('-');
            if (safeId.Length == 0)
            {
                uint h = 2166136261u;
                foreach (char c in raw) { h ^= c; h *= 16777619u; }
                safeId = "theme-" + h.ToString("x8", CultureInfo.InvariantCulture);
            }
            return safeId;
        }

        public static string NewThemeYaml(string id, string displayName, ThemeScheme template)
        {
            string safeId = SanitizeThemeId(id);
            string title = string.IsNullOrEmpty(displayName) ? safeId : displayName;
            TYNode root = TYNode.NewMap();
            root.Set("schema", TYNode.Str("bamboo-theme/2"));
            root.Set("id", TYNode.Str(safeId));
            root.Set("name", TYNode.Str(title));
            root.Set("author", TYNode.Str("我"));
            root.Set("version", TYNode.Str("1.0.0"));
            root.Set("description", TYNode.Str("由 BambooIME 主题工作室创建的主题包。"));
            TYNode style = DefaultStyleNode(safeId, safeId);
            TYNode scheme;
            if (template != null && template.Node != null && template.Node.IsMap)
            {
                scheme = template.Node.Clone();
                scheme.Remove("name");
                scheme.Remove("author");
            }
            else
            {
                scheme = TYNode.NewMap();
                scheme.Set("text_color", TYNode.Scalar("0x1b2b22"));
                scheme.Set("back_color", TYNode.Scalar("0xf7faf6"));
                scheme.Set("border_color", TYNode.Scalar("0xcbdccf"));
                scheme.Set("shadow_color", TYNode.Scalar("0x55000000"));
                scheme.Set("hilited_text_color", TYNode.Scalar("0x1b2b22"));
                scheme.Set("hilited_back_color", TYNode.Scalar("0xe7f0ea"));
                scheme.Set("hilited_shadow_color", TYNode.Scalar("0x00000000"));
                scheme.Set("hilited_candidate_text_color", TYNode.Scalar("0xffffff"));
                scheme.Set("hilited_candidate_back_color", TYNode.Scalar("0x2e6a4f"));
                scheme.Set("hilited_candidate_shadow_color", TYNode.Scalar("0x33000000"));
                scheme.Set("candidate_text_color", TYNode.Scalar("0x1b2b22"));
                scheme.Set("candidate_back_color", TYNode.Scalar("0xf7faf6"));
                scheme.Set("candidate_shadow_color", TYNode.Scalar("0x00000000"));
                scheme.Set("comment_text_color", TYNode.Scalar("0x63796b"));
                scheme.Set("hilited_comment_text_color", TYNode.Scalar("0xffffff"));
                scheme.Set("label_color", TYNode.Scalar("0x6b8574"));
                scheme.Set("hilited_label_color", TYNode.Scalar("0xffffff"));
            }
            if (!scheme.Has("color_format")) scheme.Set("color_format", TYNode.Scalar("argb"));
            scheme.Set("name", TYNode.Str(title));
            scheme.Set("author", TYNode.Str("我"));
            TYNode presets = TYNode.NewMap();
            presets.Set(safeId, scheme);
            root.Set("style", style);
            root.Set("preset_color_schemes", presets);
            return "# BambooIME 主题包（base）— " + title + "\n"
                + "# 文件 themes/" + safeId + ".yaml；编辑只写入 companion themes/" + safeId + ".custom.yaml（顶层 patch:），不改写本文件；编译产物 themes/build/" + safeId + ".yaml。\n"
                + TYaml.Emit(root);
        }

        // ============================================================ TSV 生成（只使用编译产物）

        private static string Hex(int value) { return value.ToString(CultureInfo.InvariantCulture); }

        /// <summary>
        /// 把 YAML 标量转为 TSV 行。推断规则：带引号的标量恒为 s；不带引号时 true/false→b、int32 整数→i、
        /// 小数→d、其它（含 0x 颜色原文）→s。含制表符/换行/空字符串值跳过并警告。
        /// </summary>
        private static bool AddScalarLine(List<string> lines, string key, TYNode v, List<string> warnings)
        {
            string value = v == null ? "" : (v.Value ?? "");
            if (key.IndexOf('\t') >= 0 || key.IndexOf('\n') >= 0 || key.IndexOf('\r') >= 0)
            {
                warnings.Add("跳过路径含制表符/换行的字段：" + key.Replace("\t", " ").Replace("\n", " "));
                return true;
            }
            if (value.IndexOf('\t') >= 0 || value.IndexOf('\n') >= 0 || value.IndexOf('\r') >= 0)
            {
                warnings.Add("跳过值含制表符/换行的字段（TSV 无法表达）：" + key);
                return true;
            }
            if (value.Length == 0)
            {
                warnings.Add("跳过空值字段：" + key);
                return true;
            }
            if (v != null && v.Quoted)
            {
                lines.Add("s\t" + key + "\t" + value);
                return true;
            }
            if (value == "true" || value == "false") { lines.Add("b\t" + key + "\t" + value); return true; }
            long l;
            if (long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out l))
            {
                if (l >= int.MinValue && l <= int.MaxValue) lines.Add("i\t" + key + "\t" + value);
                else lines.Add("d\t" + key + "\t" + value);
                return true;
            }
            double d;
            if (value.IndexOf('.') >= 0 && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
            {
                lines.Add("d\t" + key + "\t" + value);
                return true;
            }
            lines.Add("s\t" + key + "\t" + value);
            return true;
        }

        private static void Flatten(List<string> lines, string prefix, TYNode node, List<string> warnings)
        {
            if (node == null) return;
            if (node.IsMap)
            {
                foreach (KeyValuePair<string, TYNode> kv in node.Items)
                {
                    string key = prefix + "/" + kv.Key;
                    TYNode v = kv.Value;
                    if (v != null && v.IsMap) Flatten(lines, key, v, warnings);
                    else if (v != null && v.IsList) warnings.Add("跳过列表字段（TSV 无法表达）：" + key);
                    else AddScalarLine(lines, key, v ?? TYNode.Scalar(""), warnings);
                }
            }
            else if (node.IsList) warnings.Add("跳过列表字段（TSV 无法表达）：" + prefix);
            else AddScalarLine(lines, prefix, node, warnings);
        }

        /// <summary>
        /// 根据编译产物（build 根节点）生成 /bamboo-apply TSV：style 全部常用键（s/i/b/d）+ 选定浅/深 preset 的全部标量字段；
        /// 颜色等字符串保持编译 YAML 中的原值。mode=system 时 color_scheme=浅色、color_scheme_dark=深色；
        /// light 时两者都为浅色；dark 时两者都为深色。fontOverride&gt;0 时覆盖 style/font_point。
        /// </summary>
        public static List<string> BuildApplyLines(TYNode compiledLightRoot, string lightSchemeId, TYNode compiledDarkRoot, string darkSchemeId,
            string mode, int fontOverride, out List<string> warnings, out string error)
        {
            warnings = new List<string>();
            error = null;
            List<string> lines = new List<string>();
            if (compiledLightRoot == null || !compiledLightRoot.IsMap) { error = "缺少浅色角色的编译产物"; return lines; }
            TYNode style = compiledLightRoot.Get("style");
            TYNode styleCopy = style != null && style.IsMap ? style.Clone() : TYNode.NewMap();
            string cs = mode == "dark" ? darkSchemeId : lightSchemeId;
            string csd = mode == "light" ? lightSchemeId : darkSchemeId;
            styleCopy.Set("color_scheme", TYNode.Str(cs));
            styleCopy.Set("color_scheme_dark", TYNode.Str(csd));
            if (fontOverride > 0) styleCopy.Set("font_point", TYNode.Scalar(Hex(fontOverride)));
            foreach (KeyValuePair<string, TYNode> kv in styleCopy.Items)
            {
                string key = "style/" + kv.Key;
                TYNode v = kv.Value;
                if (v != null && v.IsMap) Flatten(lines, key, v, warnings);
                else if (v != null && v.IsList) warnings.Add("跳过列表字段（TSV 无法表达）：" + key);
                else AddScalarLine(lines, key, v ?? TYNode.Scalar(""), warnings);
            }
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (ThemeRole r in new[] { new ThemeRole { File = "", Scheme = lightSchemeId }, new ThemeRole { File = "", Scheme = darkSchemeId } })
            {
                TYNode root = r.Scheme == lightSchemeId ? compiledLightRoot : (compiledDarkRoot ?? compiledLightRoot);
                if (!seen.Add(r.Scheme)) continue;
                TYNode presets = root == null ? null : root.Get("preset_color_schemes");
                TYNode scheme = presets == null || !presets.IsMap ? null : presets.Get(r.Scheme);
                if (scheme == null || !scheme.IsMap) { error = "编译产物中找不到配色方案：" + r.Scheme; return new List<string>(); }
                Flatten(lines, "preset_color_schemes/" + r.Scheme, scheme, warnings);
            }
            return lines;
        }

        /// <summary>生成仅用于逻辑测试/显示的 TSV 预览（不写文件）。</summary>
        public static string DescribeLines(List<string> lines)
        {
            StringBuilder sb = new StringBuilder();
            if (lines == null) return "";
            foreach (string l in lines) sb.Append(l).Append('\n');
            return sb.ToString();
        }

        // ============================================================ 应用角色（备份、写入、部署、失败回滚）

        private static string NewBackupPath(string profile, string tag)
        {
            Directory.CreateDirectory(DataStore.BackupsDir);
            return Path.Combine(DataStore.BackupsDir, tag + "." + profile + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ".yaml");
        }

        private static bool TryRestore(string backup, string target)
        {
            if (backup == null || !File.Exists(backup)) return false;
            try { File.Copy(backup, target, true); return true; } catch { return false; }
        }

        /// <summary>
        /// 应用浅/深配色角色：重新编译 → 仅从 themes\build 产物生成 TSV → 由 WeaselDeployer /bamboo-apply 写入
        /// 当前 profile 的 weasel.custom.yaml（先备份）→ /deploy 并检查退出码；任一步失败回滚 weasel.custom.yaml。
        /// 成功后把角色写入 bamboo.json 的 candidate_theme，并在旧式目录时同步 active_theme。
        /// </summary>
        public static ToolResult ApplyRoles(Dictionary<string, object> state, ThemeRole lightRole, ThemeRole darkRole)
        {
            return ApplyRolesCore(state, lightRole, darkRole, null);
        }

        /// <summary>
        /// 显式指定候选窗是否随系统深浅色自动切换后应用配色：
        /// auto=true 时浅色模式用浅色角色、深色模式用深色角色；auto=false 时两种模式都用传入的同一套配色。
        /// 写入成功后才把 candidate_theme.auto 落盘（与设置页自身外观 appearance.mode 解耦）。
        /// </summary>
        public static ToolResult ApplyRoles(Dictionary<string, object> state, ThemeRole lightRole, ThemeRole darkRole, bool auto)
        {
            return ApplyRolesCore(state, lightRole, darkRole, (bool?)auto);
        }

        private static ToolResult ApplyRolesCore(Dictionary<string, object> state, ThemeRole lightRole, ThemeRole darkRole, bool? auto)
        {
            ToolResult result = new ToolResult();
            if (state == null) { result.Error = "缺少应用状态"; return result; }
            ThemeRoles roles = new ThemeRoles { Light = lightRole, Dark = darkRole };
            string profile = DataStore.GetActiveProfile(state);
            string profileDir = Path.Combine(DataStore.Root, profile);
            if (!Directory.Exists(profileDir)) { result.Error = "当前输入方案目录不存在：" + profileDir; return result; }
            ThemeCompileReport report = CompileAll();
            string roleError = ValidateRoles(roles, report.Sources);
            if (roleError != null) { result.Error = "无法应用主题：" + roleError + (report.Ok ? "" : "（" + report.FirstError + "）"); return result; }
            TYNode lightRoot = LoadBuildRoot(roles.Light.File);
            TYNode darkRoot = roles.Dark.File == roles.Light.File ? lightRoot : LoadBuildRoot(roles.Dark.File);
            if (lightRoot == null || darkRoot == null) { result.Error = "编译产物缺失或无法解析，请先编译主题。"; return result; }
            List<string> warnings;
            string error;
            string applyMode = auto.HasValue ? (auto.Value ? "system" : "light") : GetCandidateApplyMode(state);
            List<string> lines = BuildApplyLines(lightRoot, roles.Light.Scheme, darkRoot, roles.Dark.Scheme,
                applyMode, DataStore.GetFontOverride(state), out warnings, out error);
            if (error != null) { result.Error = error; return result; }
            if (lines.Count == 0) { result.Error = "没有可应用的样式字段。"; return result; }
            string weaselCustom = Path.Combine(profileDir, "weasel.custom.yaml");
            string backupPath = null; bool existedBefore = File.Exists(weaselCustom);
            try
            {
                backupPath = NewBackupPath(profile, "weasel.custom");
                if (existedBefore) File.Copy(weaselCustom, backupPath, true);
            }
            catch (Exception ex) { result.Error = "备份 weasel.custom.yaml 失败，已中止：" + ex.Message; return result; }
            ToolResult applied = RimeBridge.ApplyPatch(lines.ToArray(), "weasel");
            if (!applied.Ok)
            {
                bool restored = !existedBefore || TryRestore(backupPath, weaselCustom);
                string backupNote = "";
                if (existedBefore && backupPath != null)
                {
                    // 回滚成功则临时备份已无用途，删除；恢复失败时保留备份供人工抢救。
                    if (restored) DataRetention.TryDeleteFile(backupPath);
                    else backupNote = "；旧配置恢复失败，备份保留在：" + backupPath;
                }
                result.Ok = false; result.ExitCode = applied.ExitCode;
                result.Output = applied.Output;
                result.Error = (restored ? "主题写入失败（已回滚 weasel.custom.yaml）：" : "主题写入失败（回滚 weasel.custom.yaml 失败）：") + applied.ToMessage() + backupNote;
                return result;
            }
            // /bamboo-apply 保存 weasel.custom.yaml 后，Configurator::ApplyCustomPatch 末尾已执行
            // UpdateWorkspace（维护模式、rime->deploy()、weasel.yaml 编译、退出维护模式），包含完整部署；
            // 成功路径再次调用 RimeBridge.Deploy() 会重复全量部署，因此这里只沿用 applied 的结果。
            // 成功：写回状态
            SetRoles(state, roles);
            if (auto.HasValue) SetCandidateAuto(state, auto.Value);
            SyncActiveTheme(state, lightRoot, roles.Light);
            try { DataStore.SaveState(state); } catch (Exception ex) { warnings.Add("保存 bamboo.json 失败：" + ex.Message); }
            // 写入成功，临时备份不再保留。
            if (backupPath != null) DataRetention.TryDeleteFile(backupPath);
            StringBuilder sb = new StringBuilder();
            bool autoOut = auto.HasValue ? auto.Value : GetCandidateAuto(state);
            sb.Append("主题已应用：").Append(roles.Light.File);
            if (autoOut) sb.Append("（跟随系统：浅 ").Append(roles.Light.Scheme).Append(" / 深 ").Append(roles.Dark.Scheme).Append("）");
            else sb.Append("（固定 ").Append(roles.Light.Scheme).Append("，不随系统深浅色切换）");
            if (warnings.Count > 0)
            {
                sb.Append("；警告 ").Append(warnings.Count).Append(" 项：");
                for (int i = 0; i < warnings.Count && i < 6; i++) { if (i > 0) sb.Append("；"); sb.Append(warnings[i]); }
                if (warnings.Count > 6) sb.Append("；…");
            }
            result.Ok = true;
            result.ExitCode = applied.ExitCode;
            result.Output = sb.ToString();
            return result;
        }

        /// <summary>
        /// 应用成功后同步设置中心界面调色板 id（bamboo.json active_theme）：若浅色角色来自默认包内带 bamboo_themes 元数据的来源主题
        /// （如 bamboo-ink-light → bamboo-ink），则把 active_theme 指到该来源；旧式仍存在的 &lt;id&gt;/theme.yaml + theme.json 目录同样兼容。
        /// 其它情况保持原 active_theme（设置中心沿用当前调色板）。
        /// </summary>
        private static void SyncActiveTheme(Dictionary<string, object> state, TYNode lightRoot, ThemeRole lightRole)
        {
            if (state == null || lightRole == null || string.IsNullOrEmpty(lightRole.File)) return;
            try
            {
                string scheme = lightRole.Scheme ?? "";
                string split = SchemeOriginId(scheme, lightRole.File);
                TYNode meta = lightRoot != null && lightRoot.IsMap ? lightRoot.Get("bamboo_themes") : null;
                if (meta != null && meta.IsMap && !string.IsNullOrEmpty(split))
                {
                    foreach (KeyValuePair<string, TYNode> kv in meta.Items)
                    {
                        if (kv.Value != null && kv.Value.IsMap && string.Equals(kv.Key, split, StringComparison.OrdinalIgnoreCase))
                        {
                            state["active_theme"] = kv.Key;
                            return;
                        }
                    }
                }
                string rel = lightRole.File.Replace('\\', '/');
                int slash = rel.IndexOf('/');
                if (slash > 0)
                {
                    string first = rel.Substring(0, slash);
                    string dir = SafeCombine(DataStore.ThemesDir, first);
                    if (dir != null && File.Exists(Path.Combine(dir, "theme.json"))) state["active_theme"] = first;
                }
            }
            catch { }
        }

        /// <summary>由 scheme id（&lt;来源&gt;-light / -dark）或主题文件名推断设置中心调色板来源 id。</summary>
        private static string SchemeOriginId(string scheme, string file)
        {
            string s = (scheme ?? "").Trim();
            foreach (string suffix in new[] { "-light", "_light", "-dark", "_dark" })
            {
                if (s.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && s.Length > suffix.Length)
                    return s.Substring(0, s.Length - suffix.Length);
            }
            if (s.Length > 0) return "";
            string f = (file ?? "").Replace('\\', '/');
            int slash = f.LastIndexOf('/');
            if (slash >= 0) f = f.Substring(slash + 1);
            return Stem(f);
        }

        // ============================================================ 初始化入口（Program.cs /init 调用）

        /// <summary>
        /// /init 入口：补齐 YAML 种子/迁移旧 JSON → 编译全部主题源 → 解析（或回退默认）浅/深配色角色 → 应用并 /deploy。
        /// 角色来源优先级：bamboo.json candidate_theme → 旧 active_theme 对应的 &lt;id&gt;/theme.yaml → 第一个可用主题源（默认苍竹）。
        /// 返回 ToolResult（Output 含日志行）；任何失败都会在 Error 中说明。
        /// </summary>
        public static ToolResult Initialize(Dictionary<string, object> state)
        {
            ToolResult result = new ToolResult();
            try
            {
                if (state == null) state = DataStore.LoadState();
                Directory.CreateDirectory(DataStore.ThemesDir);
                List<string> log = new List<string>();
                try { EnsureStudioSeeds(log); } catch (Exception ex) { log.Add("主题种子迁移失败：" + ex.Message); }
                ThemeCompileReport report = CompileAll();
                List<ThemeSource> valid = report.Sources.FindAll(delegate(ThemeSource s) { return s.Ok; });
                if (valid.Count == 0)
                {
                    result.Ok = false;
                    result.Error = "主题编译失败，没有可用的 YAML 主题源：" + report.FirstError;
                    result.Output = string.Join("\n", log.ToArray());
                    return result;
                }
                foreach (string built in report.Built) log.Add("已编译主题：" + built);
                if (report.Issues.Count > 0) log.Add("主题编译问题：" + report.FirstError);
                ThemeRoles saved = GetRoles(state);
                ThemeRoles roles = NormalizeRoles(saved, valid);
                if (roles.IsComplete && ValidateRoles(roles, valid) == null)
                {
                    if (saved.IsComplete && (!string.Equals(saved.Light.File, roles.Light.File, StringComparison.OrdinalIgnoreCase) || !string.Equals(saved.Dark.File, roles.Dark.File, StringComparison.OrdinalIgnoreCase)))
                        log.Add("已把旧主题角色映射到新平铺主题：" + roles.Light.File + "（浅 " + roles.Light.Scheme + " / 深 " + roles.Dark.Scheme + "）");
                }
                else
                {
                    // 角色不可用（首次运行/旧数据/文件被删）：按旧 active_theme 推断，再回退默认包默认角色
                    ThemeRoles legacyRoles = ResolveLegacyActiveRoles(state, valid);
                    if (legacyRoles.IsComplete && ValidateRoles(legacyRoles, valid) == null)
                    {
                        roles = legacyRoles;
                        log.Add("已由旧 active_theme 解析主题角色：" + roles.Light.File + "（浅 " + roles.Light.Scheme + " / 深 " + roles.Dark.Scheme + "）");
                    }
                    else
                    {
                        ThemeSource chosen = FindDefaultSource(valid);
                        if (chosen == null) chosen = valid[0];
                        roles = DefaultRolesFor(chosen);
                        log.Add("使用默认主题：" + chosen.RelativePath);
                    }
                }
                ToolResult applied = ApplyRoles(state, roles.Light, roles.Dark);
                StringBuilder sb = new StringBuilder();
                foreach (string l in log) sb.Append(l).Append('\n');
                sb.Append(applied.Output);
                result.Ok = applied.Ok;
                result.ExitCode = applied.ExitCode;
                result.Output = sb.ToString().Trim();
                result.Error = applied.Error;
                return result;
            }
            catch (Exception ex)
            {
                result.Ok = false;
                result.Error = "主题初始化失败：" + ex.Message;
                return result;
            }
        }
    }
}
