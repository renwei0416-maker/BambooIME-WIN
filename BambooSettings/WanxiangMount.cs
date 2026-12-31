using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace BambooIME
{
    /// <summary>
    /// 万象拼音受管主方案（Base 的 wanxiang / Pro 的 wanxiang_pro）的主词库挂载。
    /// bamboo.dict.yaml = 顶层词库头部（克隆并改名）+ import_tables:（核心词库 + 一个“托管块”：程序维护的词库层）
    /// + 用户自己的 import_tables 行（用户区）。
    /// 程序只改两个标记之间的“托管词库块”；块外（核心词库行、用户导入行、#- 停用行、注释、空行）原样保留。
    /// 启用状态只由该托管块里的条目决定；顶层词库本身从不被改写。
    /// </summary>
    /// <summary>词库管理里的一行“用户自己的词库条目”（import_tables 内、托管词库块之外）。</summary>
    public sealed class UserDictRow
    {
        public int LineIndex;
        public bool Enabled;
        public string Item;
        public string RawLine;
    }

    public static class WanxiangMount
    {
        public const string DictName = "bamboo";
        public const string DictFile = "bamboo.dict.yaml";
        /// <summary>旧版（单个注释行）词库层标记；只用于识别并迁移旧文件，不再写入。</summary>
        public const string LayerMarker = "# bamboo-mount-layers (BambooIME)";
        private const string BaseTopDict = "wanxiang.dict.yaml";
        private const string ProTopDict = "wanxiang_pro.dict.yaml";

        public static bool IsMainSchema(string profileId, string schemaId)
        {
            return (profileId == WanxiangCatalog.BaseId && schemaId == "wanxiang") ||
                   (profileId == WanxiangCatalog.ProId && schemaId == "wanxiang_pro");
        }

        public static string ProfileIdOf(string profileDir)
        {
            if (string.IsNullOrEmpty(profileDir)) return "";
            return Path.GetFileName(profileDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }

        public static string TopDictName(string targetId)
        {
            return targetId == WanxiangCatalog.ProId ? ProTopDict : BaseTopDict;
        }

        private static string ParentRoot(string profileDir)
        {
            string trimmed = (profileDir ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string parent = Path.GetDirectoryName(trimmed);
            return parent ?? "";
        }

        private static string Normalize(string text)
        {
            return (text ?? "").TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n');
        }

        public static string ExtraImportItem(string targetId, string id)
        {
            return "dicts/" + id + (targetId == WanxiangCatalog.ProId ? ".pro" : "");
        }

        /// <summary>BambooIME 自有词库在词库层里的引用项：Base 用原始文件，Pro 与内置词库一样按当前辅助码派生 .pro。</summary>
        public static string BambooImportItem(string targetId, string id)
        {
            return "dicts/" + id + (targetId == WanxiangCatalog.ProId ? ".pro" : "");
        }

        /// <summary>
        /// 把旧版词库层里的根级 wanxiang_bamboo 统一成 dicts/BambooUpdate，并把误写的 .pro 后缀规整到当前目标。
        /// 这里不做 raw→.pro 的升级；升级由 LayerItems 在 .pro 确实存在时迁移，避免图层指向尚未生成的文件。
        /// </summary>
        public static string NormalizeLayerItem(string targetId, string item)
        {
            if (string.IsNullOrEmpty(item)) return item;
            string name = item;
            if (name.EndsWith(".dict.yaml", StringComparison.Ordinal))
                name = name.Substring(0, name.Length - ".dict.yaml".Length);
            if (name == WanxiangExtras.LegacyBambooId || name == "dicts/" + WanxiangExtras.LegacyBambooId)
                return "dicts/" + WanxiangExtras.BambooIds[0];
            foreach (string id in WanxiangExtras.BambooIds)
            {
                if (name == "dicts/" + id + ".pro")
                    return targetId == WanxiangCatalog.ProId ? name : "dicts/" + id;
                if (name == "dicts/" + id || name == id)
                    return "dicts/" + id;
            }
            return item;
        }

        public static bool IsManagedImportItem(string targetId, string item)
        {
            if (string.IsNullOrEmpty(item)) return false;
            string normalized = NormalizeLayerItem(targetId, item);
            foreach (string id in WanxiangExtras.BambooIds)
            {
                if (normalized == id || normalized == "dicts/" + id ||
                    normalized == "dicts/" + id + ".pro" ||
                    normalized == id + ".dict.yaml" || normalized == "dicts/" + id + ".dict.yaml" ||
                    normalized == "dicts/" + id + ".pro.dict.yaml")
                    return true;
            }
            foreach (string id in WanxiangExtras.ExtraIds)
            {
                if (item == "dicts/" + id || item == "dicts/" + id + ".pro" ||
                    item == "dicts/" + id + ".dict.yaml" || item == "dicts/" + id + ".pro.dict.yaml") return true;
            }
            return false;
        }

        /// <summary>解析词库文件 import_tables 的块状条目；不修改文件。</summary>
        public static List<string> ParseImports(string text)
        {
            int markerAt;
            return ParseImports(text, out markerAt);
        }

        /// <summary>解析 import_tables 的块状条目；markerAt 为旧版词库层标记前的条目数（无标记为 -1）。</summary>
        private static List<string> ParseImports(string text, out int markerAt)
        {
            List<string> items = new List<string>();
            markerAt = -1;
            string normalized = Normalize(text);
            if (normalized.Length == 0) return items;
            string[] lines = normalized.Split('\n');
            bool inside = false;
            int importIndent = 0;
            foreach (string line in lines)
            {
                string trimmed = line.Trim();
                if (!inside)
                {
                    if (Regex.IsMatch(trimmed, @"^import_tables\s*:\s*(#.*)?$"))
                    {
                        inside = true;
                        importIndent = line.Length - line.TrimStart().Length;
                    }
                    continue;
                }
                if (trimmed.Length == 0) continue;
                if (trimmed.StartsWith("#", StringComparison.Ordinal))
                {
                    if (markerAt < 0 && trimmed.IndexOf("bamboo-mount-layers", StringComparison.Ordinal) >= 0) markerAt = items.Count;
                    continue;
                }
                int indent = line.Length - line.TrimStart().Length;
                if (indent <= importIndent || !trimmed.StartsWith("-")) break;
                string item = trimmed.Substring(1).Trim();
                int hash = item.IndexOf(" #", StringComparison.Ordinal);
                if (hash >= 0) item = item.Substring(0, hash).Trim();
                if (item.Length >= 2 && ((item[0] == '"' && item[item.Length - 1] == '"') || (item[0] == '\'' && item[item.Length - 1] == '\'')))
                    item = item.Substring(1, item.Length - 2);
                if (item.Length > 0) items.Add(item);
            }
            return items;
        }

        /// <summary>顶层词库中不属于托管层的条目，即受管核心词库。</summary>
        public static List<string> CoreItems(string targetId, string topText)
        {
            List<string> core = new List<string>();
            foreach (string item in ParseImports(topText))
                if (!IsManagedImportItem(targetId, item) && !core.Contains(item)) core.Add(item);
            return core;
        }

        /// <summary>当前方案是否已经把主 translator 指向 bamboo.dict.yaml（只读探测，不看用户区写法是否合规）。</summary>
        public static bool IsMounted(string profileDir, string schemaId)
        {
            try
            {
                if (!IsMainSchema(ProfileIdOf(profileDir), schemaId)) return false;
                if (!File.Exists(Path.Combine(profileDir, DictFile))) return false;
                string custom = Path.Combine(profileDir, schemaId + ".custom.yaml");
                if (!File.Exists(custom)) return false;
                string text = File.ReadAllText(custom);
                return Regex.IsMatch(text, @"^[ \t]*translator/dictionary[ \t]*:[ \t]*[""']?bamboo[""']?[ \t]*(#.*)?$", RegexOptions.Multiline);
            }
            catch { return false; }
        }

        /// <summary>没有 bamboo 时按旧状态推导启用项（含增量词库的默认启用规则）。</summary>
        private static List<string> StateFallbackIds(string profileDir, string targetId)
        {
            List<string> ids = new List<string>();
            try
            {
                WanxiangExtrasState state = WanxiangExtras.LoadState(ParentRoot(profileDir), targetId);
                foreach (string id in WanxiangExtras.EffectiveEnabled(state))
                    if ((WanxiangExtras.IsExtraId(id) || WanxiangExtras.IsBambooId(id)) && !ids.Contains(id)) ids.Add(id);
            }
            catch { }
            return ids;
        }

        /// <summary>当前启用的增量词库 / 可选扩展 id；bamboo 存在时读取其托管块，否则回退旧状态。</summary>
        public static List<string> EnabledIds(string profileDir, string targetId)
        {
            List<string> ids = new List<string>();
            try
            {
                string bamboo = Path.Combine(profileDir, DictFile);
                if (!File.Exists(bamboo)) return StateFallbackIds(profileDir, targetId);
                HashSet<string> layers = new HashSet<string>(LayerItems(profileDir, targetId), StringComparer.Ordinal);
                foreach (string id in WanxiangExtras.BambooIds)
                    if (layers.Contains(BambooImportItem(targetId, id)) ||
                        layers.Contains(BambooImportItem(WanxiangCatalog.BaseId, id)) || layers.Contains(id)) ids.Add(id);
                foreach (string id in WanxiangExtras.ExtraIds)
                    if (layers.Contains(ExtraImportItem(targetId, id))) ids.Add(id);
            }
            catch { }
            return ids;
        }

        /// <summary>
        /// 读取既有图层并迁移其中的旧引用：Pro 的旧 dicts/BambooUpdate 等指向 .pro；
        /// 但对应 .pro 文件尚未生成时保留原始引用，避免升级后图层指向不存在的文件而断词。
        /// </summary>
        private static string MigrateBambooLayerItem(string profileDir, string targetId, string raw)
        {
            string item = NormalizeLayerItem(targetId, raw);
            if (targetId != WanxiangCatalog.ProId) return item;
            foreach (string id in WanxiangExtras.BambooIds)
            {
                if (item != "dicts/" + id && item != BambooImportItem(targetId, id)) continue;
                bool proReady = File.Exists(Path.Combine(profileDir, "dicts", id + ".pro.dict.yaml"));
                return proReady ? BambooImportItem(targetId, id) : "dicts/" + id;
            }
            return item;
        }

        /// <summary>解析托管块里的词库条目行（`- item`，可能带行尾注释与引号）。</summary>
        private static List<string> ParseBlockItems(IList<string> innerLines)
        {
            List<string> items = new List<string>();
            if (innerLines == null) return items;
            foreach (string line in innerLines)
            {
                string t = (line ?? "").Trim();
                if (t.Length == 0 || !t.StartsWith("-", StringComparison.Ordinal)) continue;
                string item = t.Substring(1).Trim();
                int hash = item.IndexOf(" #", StringComparison.Ordinal);
                if (hash >= 0) item = item.Substring(0, hash).Trim();
                if (item.Length >= 2 && ((item[0] == '"' && item[item.Length - 1] == '"') || (item[0] == '\'' && item[item.Length - 1] == '\'')))
                    item = item.Substring(1, item.Length - 2);
                if (item.Length > 0) items.Add(item);
            }
            return items;
        }

        /// <summary>
        /// bamboo 的托管词库层（BambooIME 自有词库与可选扩展，保持其中顺序；只认程序能识别的托管条目）。
        /// 旧格式文件先按旧布局读取（旧标记行之后/非核心条目里的托管项）；bamboo 不存在时回退旧状态推导。
        /// 用户区里的条目（用户导入、#- 停用行）永远不在这里。
        /// </summary>
        public static List<string> LayerItems(string profileDir, string targetId)
        {
            try
            {
                string bamboo = Path.Combine(profileDir, DictFile);
                if (File.Exists(bamboo))
                {
                    string text = File.ReadAllText(bamboo);
                    RawYaml raw = RawYaml.Parse(text);
                    int b, e;
                    string locError;
                    if (ManagedBlocks.Locate(raw.Lines, ManagedBlocks.DictBeginMarker, ManagedBlocks.DictEndMarker, out b, out e, out locError) && b >= 0)
                    {
                        List<string> layers = new List<string>();
                        foreach (string rawItem in ParseBlockItems(ManagedBlocks.InnerLines(raw.Lines, ManagedBlocks.DictBeginMarker, ManagedBlocks.DictEndMarker)))
                        {
                            string normalized = MigrateBambooLayerItem(profileDir, targetId, rawItem);
                            if (IsManagedImportItem(targetId, normalized) && !layers.Contains(normalized)) layers.Add(normalized);
                        }
                        return layers;
                    }
                    int markerAt;
                    List<string> all = ParseImports(text, out markerAt);
                    if (markerAt >= 0)
                    {
                        List<string> marked = new List<string>();
                        for (int i = markerAt; i < all.Count; i++)
                        {
                            string item = MigrateBambooLayerItem(profileDir, targetId, all[i]);
                            if (IsManagedImportItem(targetId, item) && !marked.Contains(item)) marked.Add(item);
                        }
                        return marked;
                    }
                    List<string> managed = new List<string>();
                    foreach (string item in all)
                    {
                        string normalized = MigrateBambooLayerItem(profileDir, targetId, item);
                        if (IsManagedImportItem(targetId, normalized) && !managed.Contains(normalized)) managed.Add(normalized);
                    }
                    return managed;
                }
            }
            catch { }
            return ComposeLayers(targetId, StateFallbackIds(profileDir, targetId), new List<string>());
        }

        /// <summary>
        /// 词库管理读取用户区（import_tables 段内、托管词库块之外）的 `- X` / `#- X` 条目，仅供展示与手动勾选。
        /// 逐行做最简单的识别：不解析 YAML 语义、不检查引用的文件是否存在、不判断其它行写得对不对。
        /// 新格式跳过两个标记行之间的托管块；旧格式（无托管块）跳过核心词库行与程序管理的词库项。
        /// </summary>
        public static List<UserDictRow> ParseUserRows(IList<string> lines, string targetId, IList<string> coreItems)
        {
            List<UserDictRow> rows = new List<UserDictRow>();
            if (lines == null || lines.Count == 0) return rows;
            RawYaml raw = RawYaml.Parse(string.Join("\n", lines));
            int importAt = -1;
            for (int i = 0; i < raw.Lines.Count; i++)
            {
                if (RawYaml.IndentOf(raw.Lines[i]) == 0 && Regex.IsMatch(raw.Lines[i], @"^import_tables\s*:\s*(#.*)?$")) { importAt = i; break; }
            }
            if (importAt < 0) return rows;
            int sectionEnd = ImportSectionEnd(raw, importAt);
            int blockBegin, blockEnd;
            string locError;
            bool hasBlock = ManagedBlocks.Locate(raw.Lines, ManagedBlocks.DictBeginMarker, ManagedBlocks.DictEndMarker, out blockBegin, out blockEnd, out locError) && blockBegin >= 0;
            HashSet<string> core = new HashSet<string>(StringComparer.Ordinal);
            if (coreItems != null) foreach (string item in coreItems) if (item != null) core.Add(item);
            Regex rowPattern = new Regex(@"^([ \t]*)(#[ \t]*)?(-[ \t]+)(.*)$");
            for (int i = importAt + 1; i < sectionEnd; i++)
            {
                if (hasBlock && i >= blockBegin && i <= blockEnd) continue;
                string line = raw.Lines[i];
                if (line == null) continue;
                Match m = rowPattern.Match(line);
                if (!m.Success) continue;
                string rest = m.Groups[4].Value.Trim();
                string item = rest;
                int hash = item.IndexOf(" #", StringComparison.Ordinal);
                if (hash >= 0) item = item.Substring(0, hash).Trim();
                if (item.Length >= 2 && ((item[0] == '"' && item[item.Length - 1] == '"') || (item[0] == '\'' && item[item.Length - 1] == '\'')))
                    item = item.Substring(1, item.Length - 2);
                if (item.Length == 0) continue;
                if (!hasBlock)
                {
                    if (m.Groups[2].Success && line.IndexOf("bamboo-mount-layers", StringComparison.Ordinal) >= 0) continue;
                    if (core.Contains(item) || IsManagedImportItem(targetId, item)) continue;
                }
                rows.Add(new UserDictRow { LineIndex = i, Enabled = !m.Groups[2].Success, Item = item, RawLine = line });
            }
            return rows;
        }

        /// <summary>
        /// 用户手动勾选/取消自己那一条词库时，只翻转该行 `-` 前的 `#`：
        ///  启用：去掉 `#` 及紧随其后的空格（`  #- X` → `  - X`）；
        ///  停用：在 `-` 前加 `#`（`  - X` → `  #- X`）。
        /// 缩进、条目文字、行尾注释等其余字节一律不动；行不是这种条目时原样返回。
        /// </summary>
        public static string ToggleUserRow(string line)
        {
            if (string.IsNullOrEmpty(line)) return line;
            Match enabled = Regex.Match(line, @"^([ \t]*)#[ \t]*(-[ \t]+.*)$");
            if (enabled.Success) return enabled.Groups[1].Value + enabled.Groups[2].Value;
            Match disabled = Regex.Match(line, @"^([ \t]*)(-[ \t]+.*)$");
            if (disabled.Success) return disabled.Groups[1].Value + "#" + disabled.Groups[2].Value;
            return line;
        }

        /// <summary>
        /// 按“增量词库 → 扩展（固定顺序）”生成托管词库层；只包含 selectedIds 里的托管条目。
        /// existingLayers 只为兼容旧调用保留：用户区条目不再参与托管层合成，程序不会把它们搬进块里。
        /// </summary>
        public static List<string> ComposeLayers(string targetId, IEnumerable<string> selectedIds, IEnumerable<string> existingLayers)
        {
            HashSet<string> selected = new HashSet<string>(StringComparer.Ordinal);
            if (selectedIds != null) foreach (string id in selectedIds) if (!string.IsNullOrEmpty(id)) selected.Add(id);
            List<string> layers = new List<string>();
            foreach (string id in WanxiangExtras.BambooIds)
                if (selected.Contains(id)) layers.Add(BambooImportItem(targetId, id));
            foreach (string id in WanxiangExtras.ExtraIds)
                if (selected.Contains(id)) layers.Add(ExtraImportItem(targetId, id));
            return layers;
        }

        /// <summary>把核心词库与托管层按顺序追加为托管块内容（不含标记行）。返回 false 时 error 说明原因。</summary>
        private static bool AppendDictInner(List<string> lines, string targetId, IEnumerable<string> coreItems, IEnumerable<string> layerItems, out string error)
        {
            error = null;
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> coreSet = new HashSet<string>(StringComparer.Ordinal);
            if (coreItems != null)
                foreach (string item in coreItems) if (!string.IsNullOrEmpty(item)) coreSet.Add(item);
            if (coreItems != null)
            {
                foreach (string item in coreItems)
                {
                    if (string.IsNullOrEmpty(item) || seen.Contains(item)) continue;
                    if (!IsSafeItem(item)) { error = "核心词库引用包含无法写入的字符：" + item; return false; }
                    seen.Add(item);
                    lines.Add("  - " + item);
                }
            }
            if (layerItems != null)
            {
                foreach (string raw in layerItems)
                {
                    string item = NormalizeLayerItem(targetId, raw ?? "");
                    if (string.IsNullOrEmpty(item) || seen.Contains(item)) continue;
                    if (coreSet.Contains(item)) continue;
                    if (!IsSafeItem(item)) { error = "词库引用无效：" + item; return false; }
                    seen.Add(item);
                    lines.Add("  - " + item);
                }
            }
            return true;
        }

        /// <summary>
        /// 生成全新的 bamboo.dict.yaml 文本：头部克隆顶层词库并改名，import_tables: 下是一个完整的托管块
        /// （核心词库（顶层顺序）→ 托管词库层）。仅当 bamboo.dict.yaml 尚不存在时使用。
        /// </summary>
        public static string BuildText(string targetId, string topText, IEnumerable<string> layerItems, out string error)
        {
            error = null;
            string normalized = Normalize(topText);
            if (normalized.Length == 0) { error = "顶层词库内容为空，无法生成挂载词库。"; return null; }
            RawYaml top = RawYaml.Parse(normalized);
            int importAt = -1;
            for (int i = 0; i < top.Lines.Count; i++)
                if (Regex.IsMatch(top.Lines[i], @"^import_tables\s*:\s*(#.*)?$")) { importAt = i; break; }
            if (importAt < 0) { error = "顶层词库没有 import_tables 段，无法生成挂载词库。"; return null; }
            List<string> header = new List<string>();
            for (int i = 0; i < importAt; i++) header.Add(top.Lines[i]);
            bool nameFound = false;
            for (int i = 0; i < header.Count; i++)
            {
                if (Regex.IsMatch(header[i], @"^name\s*:")) { header[i] = "name: " + DictName; nameFound = true; }
            }
            if (!nameFound) { error = "顶层词库缺少 name 字段，无法生成挂载词库。"; return null; }
            while (header.Count > 0 && string.IsNullOrWhiteSpace(header[header.Count - 1])) header.RemoveAt(header.Count - 1);

            List<string> lines = new List<string>();
            lines.AddRange(header);
            lines.Add("import_tables:");
            lines.Add(ManagedBlocks.DictBeginMarker);
            if (!AppendDictInner(lines, targetId, CoreItems(targetId, normalized), layerItems, out error)) return null;
            lines.Add(ManagedBlocks.DictEndMarker);
            return string.Join("\n", lines.ToArray()) + "\n";
        }

        public static bool IsSafeItem(string item)
        {
            if (!Regex.IsMatch(item, @"^[A-Za-z0-9_.\-/]+$")) return false;
            foreach (string part in item.Split('/'))
                if (part == ".." || part == ".") return false;
            return true;
        }

        /// <summary>解析 import_tables 段的结束位置（exclusive）：下一条非空非注释且缩进 &lt;= import 行缩进的行。</summary>
        private static int ImportSectionEnd(RawYaml raw, int importAt)
        {
            int importIndent = RawYaml.IndentOf(raw.Lines[importAt]);
            int j = importAt + 1;
            while (j < raw.Lines.Count)
            {
                string line = raw.Lines[j];
                string t = line.Trim();
                if (t.Length == 0) { j++; continue; }
                if (t.StartsWith("#", StringComparison.Ordinal)) { j++; continue; }
                if (RawYaml.IndentOf(line) <= importIndent) break;
                j++;
            }
            return j;
        }

        /// <summary>
        /// 已有 bamboo.dict.yaml 时的唯一写法：
        ///  已有托管块 → 只替换两个标记行之间的内容（核心词库按顶层词库现算 + layerItems），块外逐字符不动；
        ///  旧格式（旧注释标记/无标记）→ 只把 import_tables 段里属于程序的旧活动条目（核心项与 IsManagedImportItem）
        ///  与旧注释标记行收进新建的托管块（插在 import_tables: 行之后），用户行、#- 行、注释、空行原样保留。
        /// 写入前会验证：除托管块（及被回收的程序旧行）外，文本逐字符不变。
        /// </summary>
        private static string RewriteBamboo(string original, string targetId, string topText, IEnumerable<string> layerItems, out string error)
        {
            error = null;
            RawYaml raw = RawYaml.Parse(original);
            int b, e;
            string locError;
            if (!ManagedBlocks.Locate(raw.Lines, ManagedBlocks.DictBeginMarker, ManagedBlocks.DictEndMarker, out b, out e, out locError))
            {
                error = locError;
                return null;
            }
            if (b >= 0)
            {
                string beforeOutside = ManagedBlocks.Outside(raw.Lines, raw.Newlines, b, e);
                List<string> content = new List<string>();
                if (!AppendDictInner(content, targetId, CoreItems(targetId, topText), layerItems, out error)) return null;
                List<string> newBlock = new List<string>();
                newBlock.Add(ManagedBlocks.DictBeginMarker);
                newBlock.AddRange(content);
                newBlock.Add(ManagedBlocks.DictEndMarker);
                raw.ReplaceRange(b, e - b + 1, newBlock);
                int nb = b;
                int ne = b + newBlock.Count - 1;
                string afterOutside = ManagedBlocks.Outside(raw.Lines, raw.Newlines, nb, ne);
                if (beforeOutside != afterOutside)
                {
                    error = "托管词库块外文本校验不一致，未写入。";
                    return null;
                }
                return raw.ToText();
            }

            int importAt = -1;
            for (int i = 0; i < raw.Lines.Count; i++)
            {
                if (RawYaml.IndentOf(raw.Lines[i]) == 0 && Regex.IsMatch(raw.Lines[i], @"^import_tables\s*:\s*(#.*)?$")) { importAt = i; break; }
            }
            if (importAt < 0) { error = "词库文件缺少 import_tables 段，无法写入托管块。"; return null; }
            int sectionEnd = ImportSectionEnd(raw, importAt);
            HashSet<string> core = new HashSet<string>(CoreItems(targetId, topText), StringComparer.Ordinal);
            List<int> removeAt = new List<int>();
            for (int i = importAt + 1; i < sectionEnd; i++)
            {
                string line = raw.Lines[i];
                string t = line.Trim();
                if (t.Length == 0) continue;
                if (t.StartsWith("#", StringComparison.Ordinal))
                {
                    if (t.IndexOf("bamboo-mount-layers", StringComparison.Ordinal) >= 0) removeAt.Add(i);
                    continue;
                }
                if (RawYaml.IndentOf(line) <= RawYaml.IndentOf(raw.Lines[importAt])) continue;
                if (!t.StartsWith("-", StringComparison.Ordinal)) continue;
                string item = t.Substring(1).Trim();
                int hash = item.IndexOf(" #", StringComparison.Ordinal);
                if (hash >= 0) item = item.Substring(0, hash).Trim();
                if (item.Length >= 2 && ((item[0] == '"' && item[item.Length - 1] == '"') || (item[0] == '\'' && item[item.Length - 1] == '\'')))
                    item = item.Substring(1, item.Length - 2);
                if (item.Length == 0) continue;
                if (core.Contains(item) || IsManagedImportItem(targetId, item)) removeAt.Add(i);
            }

            // 期望的块外文本：原文去掉即将被回收的程序旧行。
            HashSet<int> removed = new HashSet<int>(removeAt);
            StringBuilder expected = new StringBuilder();
            for (int i = 0; i < raw.Lines.Count; i++)
            {
                if (removed.Contains(i)) continue;
                expected.Append(raw.Lines[i]);
                expected.Append(i < raw.Newlines.Count ? raw.Newlines[i] : "");
            }

            for (int k = removeAt.Count - 1; k >= 0; k--) raw.RemoveRange(removeAt[k], 1);
            List<string> newLines = new List<string>();
            newLines.Add(ManagedBlocks.DictBeginMarker);
            if (!AppendDictInner(newLines, targetId, CoreItems(targetId, topText), layerItems, out error)) return null;
            newLines.Add(ManagedBlocks.DictEndMarker);
            raw.Insert(importAt + 1, newLines);
            int nb2 = importAt + 1;
            int ne2 = nb2 + newLines.Count - 1;
            string after = ManagedBlocks.Outside(raw.Lines, raw.Newlines, nb2, ne2);
            if (expected.ToString() != after)
            {
                error = "托管词库块外文本校验不一致，未写入。";
                return null;
            }
            return raw.ToText();
        }

        /// <summary>
        /// 读取目标目录中的顶层词库并生成 bamboo 文本（不写文件）：
        ///  - bamboo.dict.yaml 不存在：新建（克隆顶层词库头部 + import_tables: + 托管块）；
        ///  - 已存在：只重写托管块（旧格式则迁移程序旧行），其余原样。
        /// </summary>
        public static string BuildTextFromTarget(string targetDir, string targetId, IEnumerable<string> layerItems, out string error)
        {
            return BuildTextFromTarget(targetDir, targetId, layerItems, null, out error);
        }

        /// <summary>
        /// 同上；editedOriginal 非 null 时以它（界面上用户手动翻转 `#` 后的整篇文本）作为待改写的原文，
        /// 不再重新读盘。无论哪种来源都只替换托管块，其余文本逐字符保留。
        /// </summary>
        public static string BuildTextFromTarget(string targetDir, string targetId, IEnumerable<string> layerItems, string editedOriginal, out string error)
        {
            error = null;
            string topPath = Path.Combine(targetDir, TopDictName(targetId));
            if (!File.Exists(topPath)) { error = "当前 " + targetId + " 方案缺少 " + TopDictName(targetId) + "，无法生成挂载词库。"; return null; }
            string topText;
            try { topText = File.ReadAllText(topPath); }
            catch (Exception ex) { error = "读取 " + topPath + " 失败：" + ex.Message; return null; }
            string bambooPath = Path.Combine(targetDir, DictFile);
            if (!File.Exists(bambooPath)) return BuildText(targetId, topText, layerItems, out error);
            string original;
            if (editedOriginal != null)
            {
                original = editedOriginal;
            }
            else
            {
                try { original = File.ReadAllText(bambooPath); }
                catch (Exception ex) { error = "读取 " + bambooPath + " 失败：" + ex.Message; return null; }
            }
            return RewriteBamboo(original, targetId, topText, layerItems, out error);
        }

        private static void AtomicWrite(string file, string text)
        {
            string dir = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, text, new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(temp, file, null); else File.Move(temp, file);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        /// <summary>按当前词库层刷新 bamboo.dict.yaml（核心词库随顶层词库更新）。只改托管块，不触碰顶层词库。</summary>
        public static bool Refresh(string profileDir, string targetId, out string error)
        {
            error = null;
            try
            {
                if (string.IsNullOrEmpty(profileDir) || !Directory.Exists(profileDir)) { error = "方案目录不存在：" + profileDir; return false; }
                if (targetId != WanxiangCatalog.BaseId && targetId != WanxiangCatalog.ProId) { error = "未知的词库挂载目标：" + targetId; return false; }
                string text = BuildTextFromTarget(profileDir, targetId, LayerItems(profileDir, targetId), out error);
                if (text == null) return false;
                AtomicWrite(Path.Combine(profileDir, DictFile), text);
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        /// <summary>
        /// 词库管理保存：写入新的托管词库层并备份旧 bamboo；调用方负责部署失败时用返回的备份路径恢复。
        /// 只重写 bamboo.dict.yaml 的托管块，块外（用户区）原样。
        /// </summary>
        public static bool SaveLayers(string profileDir, string targetId, IList<string> layerItems, out string backupPath, out string error)
        {
            return SaveLayers(profileDir, targetId, layerItems, null, out backupPath, out error);
        }

        /// <summary>
        /// 同上；editedOriginal 非 null 时以它（界面里用户手动勾选、翻转过 `#` 的整篇文本）为写入基础。
        /// 备份仍是保存前的磁盘原文，调用方在部署失败时恢复它即可把用户区也一并还原到保存前。
        /// </summary>
        public static bool SaveLayers(string profileDir, string targetId, IList<string> layerItems, string editedOriginal, out string backupPath, out string error)
        {
            error = null;
            backupPath = null;
            try
            {
                if (string.IsNullOrEmpty(profileDir) || !Directory.Exists(profileDir)) { error = "方案目录不存在：" + profileDir; return false; }
                string file = Path.Combine(profileDir, DictFile);
                string text = BuildTextFromTarget(profileDir, targetId, layerItems, editedOriginal, out error);
                if (text == null) return false;
                if (File.Exists(file))
                {
                    string dir = Path.Combine(DataStore.BackupsDir, "bamboo-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
                    Directory.CreateDirectory(dir);
                    backupPath = Path.Combine(dir, DictFile);
                    File.Copy(file, backupPath, true);
                    try { DataRetention.PruneBackups(DataStore.BackupsDir); } catch { }
                }
                AtomicWrite(file, text);
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }
    }
}
