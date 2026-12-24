using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace BambooIME
{
    public sealed class SchemaOption
    {
        public string Id;
        public string Name;
    }

    /// <summary>
    /// 方案包内 YAML 的最小读写工具：schema_list（default.custom.yaml）、当前方案（user.yaml）。
    /// 只改动自己负责的节点，文件中其它内容原样保留。
    /// </summary>
    public static class YamlStore
    {
        private static readonly Regex SchemaIdPattern = new Regex(@"^[A-Za-z0-9_][A-Za-z0-9_.\-]*$", RegexOptions.Compiled);

        public static bool IsValidSchemaId(string id)
        {
            return !string.IsNullOrEmpty(id) && SchemaIdPattern.IsMatch(id);
        }

        public static List<string> ListSchemaIds(string profileDir)
        {
            List<string> ids = new List<string>();
            if (!Directory.Exists(profileDir)) return ids;
            foreach (string file in Directory.GetFiles(profileDir, "*.schema.yaml", SearchOption.TopDirectoryOnly))
            {
                string name = Path.GetFileName(file);
                if (name.StartsWith("weasel", StringComparison.OrdinalIgnoreCase)) continue;
                ids.Add(name.Substring(0, name.Length - ".schema.yaml".Length));
            }
            ids.Sort(StringComparer.OrdinalIgnoreCase);
            return ids;
        }

        public static List<SchemaOption> ListSchemas(string profileDir)
        {
            List<SchemaOption> result = new List<SchemaOption>();
            foreach (string id in ListSchemaIds(profileDir))
            {
                Dictionary<string, object> header = DataStore.ReadSchemaHeader(Path.Combine(profileDir, id + ".schema.yaml"));
                string name = JsonUtil.Str(header, "name", id);
                result.Add(new SchemaOption { Id = id, Name = string.IsNullOrEmpty(name) ? id : name });
            }
            return result;
        }

        public static string SchemaDisplayName(string profileDir, string id)
        {
            Dictionary<string, object> header = DataStore.ReadSchemaHeader(Path.Combine(profileDir, id + ".schema.yaml"));
            string name = JsonUtil.Str(header, "name", id);
            return string.IsNullOrEmpty(name) ? id : name;
        }

        public static bool SchemaExists(string profileDir, string id)
        {
            return IsValidSchemaId(id) && File.Exists(Path.Combine(profileDir, id + ".schema.yaml"));
        }

        /// <summary>读取 default.yaml 顶层 schema_list 的原始条目（不过滤不存在的方案）。</summary>
        public static List<string> ReadDefaultSchemaIds(string profileDir)
        {
            List<string> ids = new List<string>();
            string file = Path.Combine(profileDir, "default.yaml");
            if (!File.Exists(file)) return ids;
            try
            {
                string[] lines = ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                {
                    if (Regex.IsMatch(lines[i], @"^[""']?schema_list[""']?\s*:"))
                        return ParseSchemaList(lines, i, 0);
                }
            }
            catch { }
            return ids;
        }

        /// <summary>读取 default.custom.yaml 中 patch.schema_list 的原始条目；hasList 表示补丁里是否存在该节点。</summary>
        public static List<string> ReadCustomSchemaIds(string profileDir, out bool hasList)
        {
            hasList = false;
            string file = Path.Combine(profileDir, "default.custom.yaml");
            if (!File.Exists(file)) return new List<string>();
            try
            {
                string[] lines = ReadAllLines(file);
                int patchStart = -1;
                for (int i = 0; i < lines.Length; i++)
                {
                    if (Regex.IsMatch(lines[i], @"^[""']?patch[""']?\s*:")) { patchStart = i; break; }
                }
                if (patchStart < 0) return new List<string>();

                // patch 也可能写成单行 flow map：patch: {schema_list: [...]}。
                string patchValue = ValueAfterColon(lines[patchStart]).Trim();
                if (patchValue.StartsWith("{"))
                {
                    Match flow = Regex.Match(patchValue, @"(?:^|[{,\s])[""']?schema_list[""']?\s*:\s*");
                    if (flow.Success)
                    {
                        hasList = true;
                        string tail = patchValue.Substring(flow.Index + flow.Length);
                        List<string> flowIds = new List<string>();
                        ParseInlineSchemaIds(tail, flowIds);
                        return flowIds;
                    }
                    return new List<string>();
                }

                int patchEnd = SectionEnd(lines, patchStart, 0);
                for (int i = patchStart + 1; i < patchEnd; i++)
                {
                    if (Regex.IsMatch(lines[i], @"^[ \t]+[""']?schema_list[""']?\s*:"))
                    {
                        hasList = true;
                        return ParseSchemaList(lines, i, Indent(lines[i]));
                    }
                }
            }
            catch { }
            return new List<string>();
        }

        /// <summary>当前生效的 schema_list（custom 覆盖 default），已去掉不存在的方案文件。</summary>
        public static List<string> ReadEnabledSchemaIds(string profileDir)
        {
            bool hasList;
            List<string> raw = ReadCustomSchemaIds(profileDir, out hasList);
            if (!hasList) raw = ReadDefaultSchemaIds(profileDir);
            List<string> filtered = new List<string>();
            foreach (string id in raw)
                if (SchemaExists(profileDir, id) && !filtered.Contains(id)) filtered.Add(id);
            return filtered;
        }

        public static string FindPreviousSchema(string profileDir)
        {
            string file = Path.Combine(profileDir, "user.yaml");
            if (!File.Exists(file)) return null;
            try
            {
                string[] lines = ReadAllLines(file);
                foreach (string line in lines)
                {
                    Match flat = Regex.Match(line, @"^var/previously_selected_schema\s*:\s*['""]?([A-Za-z0-9_.\-]+)['""]?\s*(#.*)?$");
                    if (flat.Success) return flat.Groups[1].Value;
                }
                int varStart = FindTopLevelKey(lines, "var");
                if (varStart < 0) return null;
                int varEnd = SectionEnd(lines, varStart, 0);
                for (int i = varStart + 1; i < varEnd; i++)
                {
                    Match m = Regex.Match(lines[i], @"^[ \t]+previously_selected_schema\s*:\s*['""]?([A-Za-z0-9_.\-]+)['""]?\s*(#.*)?$");
                    if (m.Success) return m.Groups[1].Value;
                }
            }
            catch { }
            return null;
        }

        /// <summary>当前正在使用的方案：user.yaml 中记住的方案（若仍启用），否则是启用列表中的第一个。</summary>
        public static string CurrentSchemaId(string profileDir)
        {
            List<string> enabled = ReadEnabledSchemaIds(profileDir);
            string previous = FindPreviousSchema(profileDir);
            if (previous != null && enabled.Contains(previous)) return previous;
            if (enabled.Count > 0) return enabled[0];
            return null;
        }

        /// <summary>写入 user.yaml 的 var/previously_selected_schema，供 librime 重新打开配置时恢复当前方案。</summary>
        public static void SetPreviousSchema(string profileDir, string schemaId)
        {
            if (!IsValidSchemaId(schemaId)) return;
            string file = Path.Combine(profileDir, "user.yaml");
            List<string> lines = new List<string>();
            try { if (File.Exists(file)) lines.AddRange(ReadAllLines(file)); } catch { }
            for (int i = 0; i < lines.Count; i++)
            {
                if (Regex.IsMatch(lines[i], @"^var/previously_selected_schema\s*:"))
                {
                    lines[i] = "var/previously_selected_schema: " + schemaId;
                    WriteLines(file, lines);
                    return;
                }
            }
            int varStart = FindTopLevelKey(lines, "var");
            if (varStart >= 0)
            {
                if (Regex.IsMatch(lines[varStart], @"^var\s*:\s*\{\s*\}\s*(#.*)?$")) lines[varStart] = "var:";
                int varEnd = SectionEnd(lines, varStart, 0);
                for (int i = varStart + 1; i < varEnd; i++)
                {
                    if (Regex.IsMatch(lines[i], @"^[ \t]+previously_selected_schema\s*:"))
                    {
                        lines[i] = LeadingWhitespace(lines[i]) + "previously_selected_schema: " + schemaId;
                        WriteLines(file, lines);
                        return;
                    }
                }
                int insertAt = varEnd;
                while (insertAt - 1 > varStart && string.IsNullOrWhiteSpace(lines[insertAt - 1])) insertAt--;
                lines.Insert(insertAt, "  previously_selected_schema: " + schemaId);
                WriteLines(file, lines);
                return;
            }
            while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[lines.Count - 1])) lines.RemoveAt(lines.Count - 1);
            if (lines.Count > 0) lines.Add("");
            lines.Add("var:");
            lines.Add("  previously_selected_schema: " + schemaId);
            WriteLines(file, lines);
        }

        /// <summary>
        /// 把已启用的方案写回 default.custom.yaml 的 patch.schema_list。
        /// 保留补丁文件里的其它内容；没有补丁文件就新建。ids 为空时只移除旧的 schema_list 节点。
        /// </summary>
        public static void WriteEnabledSchemaIds(string profileDir, IList<string> ids, string comment)
        {
            string file = Path.Combine(profileDir, "default.custom.yaml");
            List<string> lines;
            try { lines = File.Exists(file) ? new List<string>(ReadAllLines(file)) : new List<string>(); }
            catch { lines = new List<string>(); }

            for (int guard = 0; guard < 64; guard++)
            {
                int patchStart = FindTopLevelKey(lines, "patch");
                if (patchStart < 0) break;
                if (Regex.IsMatch(lines[patchStart], @"^patch\s*:\s*\{\s*\}\s*(#.*)?$")) lines[patchStart] = "patch:";
                int patchEnd = SectionEnd(lines, patchStart, 0);
                bool removed = false;
                for (int i = patchStart + 1; i < patchEnd; i++)
                {
                    if (!Regex.IsMatch(lines[i], @"^[ \t]+schema_list\s*:\s*(#.*)?$")) continue;
                    int ind = Indent(lines[i]);
                    int j = i + 1;
                    while (j < lines.Count)
                    {
                        if (string.IsNullOrWhiteSpace(lines[j]) || lines[j].TrimStart().StartsWith("#")) { j++; continue; }
                        if (Indent(lines[j]) <= ind) break;
                        j++;
                    }
                    int removeEnd = j;
                    while (removeEnd > i + 1 && string.IsNullOrWhiteSpace(lines[removeEnd - 1])) removeEnd--;
                    lines.RemoveRange(i, removeEnd - i);
                    removed = true;
                    break;
                }
                if (!removed) break;
            }

            if (ids != null && ids.Count > 0)
            {
                List<string> snippet = new List<string>();
                snippet.Add("  schema_list:");
                foreach (string id in ids)
                    if (IsValidSchemaId(id)) snippet.Add("    - schema: " + id);

                int patchStart = FindTopLevelKey(lines, "patch");
                if (patchStart >= 0)
                {
                    int patchEnd = SectionEnd(lines, patchStart, 0);
                    int insertAt = patchEnd;
                    while (insertAt - 1 > patchStart && string.IsNullOrWhiteSpace(lines[insertAt - 1])) insertAt--;
                    lines.InsertRange(insertAt, snippet);
                }
                else
                {
                    while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[lines.Count - 1])) lines.RemoveAt(lines.Count - 1);
                    if (lines.Count > 0) lines.Add("");
                    if (!string.IsNullOrEmpty(comment)) lines.Add("# " + comment);
                    lines.Add("patch:");
                    lines.AddRange(snippet);
                }
            }
            WriteLines(file, lines);
        }

        public static string LeadingWhitespace(string line)
        {
            int n = 0;
            while (n < line.Length && (line[n] == ' ' || line[n] == '\t')) n++;
            return line.Substring(0, n);
        }

        public static int Indent(string line)
        {
            int n = 0;
            foreach (char c in line) { if (c == ' ') n++; else if (c == '\t') n += 4; else break; }
            return n;
        }

        /// <summary>查找缩进不超过 maxIndent 的顶层键（key 后可带引号风格值）。返回行号或 -1。</summary>
        public static int FindTopLevelKey(string[] lines, string key)
        {
            return FindTopLevelKey(new List<string>(lines), key);
        }

        public static int FindTopLevelKey(IList<string> lines, string key)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i];
                if (line.Length == 0 || char.IsWhiteSpace(line[0])) continue;
                if (Regex.IsMatch(line, "^" + Regex.Escape(key) + @"\s*:\s*(#.*)?$")) return i;
                if (Regex.IsMatch(line, "^" + Regex.Escape(key) + @"\s*:\s*\{\s*\}\s*(#.*)?$")) return i;
            }
            return -1;
        }

        /// <summary>返回 start 所在块的结束行号（第一条缩进回到 <= startIndent 的正文行，或文件末尾）。</summary>
        public static int SectionEnd(IList<string> lines, int start, int startIndent)
        {
            for (int i = start + 1; i < lines.Count; i++)
            {
                string line = lines[i];
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (line.TrimStart().StartsWith("#")) continue;
                if (Indent(line) <= startIndent) return i;
            }
            return lines.Count;
        }

        /// <summary>
        /// 解析 schema_list 节点。兼容 Rime 前端写出的多种等价形式：
        ///   schema_list:
        ///     - schema: id            （标准块序列）
        ///     - {schema: id}          （Weasel SwitcherSettings 的流式映射）
        ///     - id                    （纯量条目）
        ///   schema_list: [{schema: id}, {schema: other}]   （单行 flow 序列）
        /// 条目后的注释、单双引号以及 "- " 写法都按 YAML 语义忽略。
        /// </summary>
        private static List<string> ParseSchemaList(string[] lines, int listHeaderIndex, int headerIndent)
        {
            List<string> ids = new List<string>();
            string inline = ValueAfterColon(lines[listHeaderIndex]).Trim();
            if (inline.Length > 0 && inline[0] != '&' && inline[0] != '*' && inline[0] != '|' && inline[0] != '>')
            {
                ParseInlineSchemaIds(inline, ids);
                return ids;
            }
            for (int j = listHeaderIndex + 1; j < lines.Length; j++)
            {
                string line = lines[j];
                string trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("#")) continue;
                int indent = Indent(line);
                bool dashAtSameIndent = indent == headerIndent && trimmed.StartsWith("-");
                if (indent <= headerIndent && !dashAtSameIndent) break;
                if (!trimmed.StartsWith("-")) continue;
                string id = ExtractSchemaId(trimmed.Substring(1));
                if (id != null) ids.Add(id);
            }
            return ids;
        }

        /// <summary>取一行 YAML 键值对冒号后的部分（按第一个冒号切分；键名允许带引号）。</summary>
        private static string ValueAfterColon(string line)
        {
            if (line == null) return "";
            int colon = line.IndexOf(':');
            if (colon < 0) return "";
            return StripComment(line.Substring(colon + 1));
        }

        /// <summary>去掉 YAML 行内注释（# 只有在引号外且前面是空白或行首时才开始注释）。</summary>
        private static string StripComment(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            bool single = false, dbl = false, escaped = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (escaped) { escaped = false; continue; }
                if (dbl && c == '\\') { escaped = true; continue; }
                if (c == '\'' && !dbl) single = !single;
                else if (c == '"' && !single) dbl = !dbl;
                else if (c == '#' && !single && !dbl && (i == 0 || char.IsWhiteSpace(text[i - 1])))
                    return text.Substring(0, i);
            }
            return text;
        }

        /// <summary>从一个条目（可带 "- " 前缀；块序列、flow 映射、纯量或 schema: 键值）提取合法方案 id。</summary>
        private static string ExtractSchemaId(string item)
        {
            string text = StripComment(item ?? "").Trim();
            if (text.StartsWith("-") && !text.StartsWith("--")) text = text.Substring(1).TrimStart();
            if (text.Length == 0) return null;
            if (text.StartsWith("{"))
            {
                // flow 映射：- {schema: wanxiang_pro} / - {schema: 'wanxiang_pro', name: ...}
                Match inner = Regex.Match(text, @"(?:^|[{,\s])[""']?schema[""']?\s*:\s*(.*)$");
                if (!inner.Success) return null;
                return CleanSchemaScalar(inner.Groups[1].Value);
            }
            Match key = Regex.Match(text, @"^[""']?schema[""']?\s*:\s*(.*)$");
            if (key.Success) return CleanSchemaScalar(key.Groups[1].Value);
            return CleanSchemaScalar(text);
        }

        private static string CleanSchemaScalar(string raw)
        {
            string s = StripComment(raw ?? "").Trim();
            if (s.Length == 0) return null;
            if (s[0] == '\'' || s[0] == '"')
            {
                char quote = s[0];
                int end = -1;
                for (int i = 1; i < s.Length; i++)
                {
                    if (s[i] == quote && !(quote == '"' && s[i - 1] == '\\')) { end = i; break; }
                }
                s = end > 0 ? s.Substring(1, end - 1) : s.Substring(1);
            }
            else
            {
                int cut = s.IndexOfAny(new char[] { ',', '}', ']' });
                if (cut >= 0) s = s.Substring(0, cut);
                s = s.Trim();
            }
            return IsValidSchemaId(s) ? s : null;
        }

        /// <summary>解析 schema_list 冒号后的同行动流式值：[{schema: a}, b] 或单个 schema 值。</summary>
        private static void ParseInlineSchemaIds(string rest, List<string> ids)
        {
            string text = StripComment(rest ?? "").Trim();
            if (text.Length == 0) return;
            if (text[0] == '[')
            {
                int depth = 0, close = -1;
                bool single = false, dbl = false;
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    if (c == '\'' && !dbl) single = !single;
                    else if (c == '"' && !single) dbl = !dbl;
                    if (single || dbl) continue;
                    if (c == '[') depth++;
                    else if (c == ']') { depth--; if (depth == 0) { close = i; break; } }
                }
                string inner = close > 0 ? text.Substring(1, close - 1) : text.Substring(1);
                foreach (string part in SplitFlowItems(inner))
                {
                    string id = ExtractSchemaId(part);
                    if (id != null) ids.Add(id);
                }
                return;
            }
            string singleId = ExtractSchemaId(text);
            if (singleId != null) ids.Add(singleId);
        }

        /// <summary>按顶层逗号切分 flow 序列/映射的内部文本（括号与引号内的逗号不切）。</summary>
        private static List<string> SplitFlowItems(string inner)
        {
            List<string> parts = new List<string>();
            if (string.IsNullOrEmpty(inner)) return parts;
            int depth = 0, start = 0;
            bool single = false, dbl = false;
            for (int i = 0; i < inner.Length; i++)
            {
                char c = inner[i];
                if (c == '\'' && !dbl) { single = !single; continue; }
                if (c == '"' && !single) { dbl = !dbl; continue; }
                if (single || dbl) continue;
                if (c == '{' || c == '[') depth++;
                else if (c == '}' || c == ']') depth--;
                else if (c == ',' && depth == 0)
                {
                    parts.Add(inner.Substring(start, i - start));
                    start = i + 1;
                }
            }
            parts.Add(inner.Substring(start));
            return parts;
        }

        public static string[] ReadAllLines(string file)
        {
            string text = File.ReadAllText(file, Encoding.UTF8);
            if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
            return text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
        }

        public static void WriteLines(string file, IList<string> lines)
        {
            List<string> clean = new List<string>(lines);
            while (clean.Count > 0 && (clean[clean.Count - 1] == null)) clean.RemoveAt(clean.Count - 1);
            string text = string.Join("\n", clean.ToArray()).TrimEnd('\n') + "\n";
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string tmp = file + ".bamboo-tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(file)) File.Copy(tmp, file, true);
            else File.Move(tmp, file);
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }
}
