using System;
using System.Collections.Generic;
using System.Text;

namespace BambooIME
{
    /// <summary>极简 YAML 树：只服务设置中心的体检（读 schema_id、schema_list、translator 等标量与列表）。</summary>
    public sealed class YamlNode
    {
        public string Scalar;
        public Dictionary<string, YamlNode> Map;
        public List<YamlNode> List;

        public static YamlNode ScalarNode(string value) { return new YamlNode { Scalar = value }; }

        public YamlNode Get(string key)
        {
            if (Map == null) return null;
            YamlNode value;
            return Map.TryGetValue(key, out value) ? value : null;
        }

        public string ScalarValue
        {
            get
            {
                if (Map != null || List != null) return null;
                if (Scalar == null) return null;
                string text = Scalar.Trim();
                if (text.Length == 0 || text == "~" || text == "null" || text == "Null" || text == "NULL") return null;
                return text;
            }
        }
    }

    public static class YamlLite
    {
        private struct YLine
        {
            public int Indent;
            public string Content;
        }

        public static YamlNode Parse(string text)
        {
            if (string.IsNullOrEmpty(text)) return YamlNode.ScalarNode("");
            string[] raw = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            List<YLine> lines = new List<YLine>();
            for (int n = 0; n < raw.Length; n++)
            {
                string line = raw[n];
                if (line.Length > 0 && line[0] == '\uFEFF') line = line.Substring(1);
                string trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("#") || trimmed == "---" || trimmed == "...") continue;
                int indent = 0;
                while (indent < line.Length && (line[indent] == ' ' || line[indent] == '\t')) { indent += line[indent] == '\t' ? 2 : 1; }
                string content = StripComment(line.Substring(Math.Min(line.Length, indent)).TrimEnd());
                if (content.Length == 0) continue;
                lines.Add(new YLine { Indent = indent, Content = content });
            }
            if (lines.Count == 0) return YamlNode.ScalarNode("");
            int index = 0;
            return ParseBlock(lines, ref index, lines[0].Indent);
        }

        /// <summary>顶层值列表（允许 "- a"、"- schema: x"、"- name: x"）。</summary>
        public static List<string> ListStrings(YamlNode node)
        {
            List<string> result = new List<string>();
            if (node == null || node.List == null) return result;
            foreach (YamlNode item in node.List)
            {
                string value = null;
                if (item.Map != null)
                {
                    YamlNode s = item.Get("schema") ?? item.Get("name") ?? item.Get("table");
                    if (s != null) value = s.ScalarValue;
                }
                else value = item.ScalarValue;
                if (!string.IsNullOrEmpty(value) && !result.Contains(value)) result.Add(value);
            }
            return result;
        }

        private static YamlNode ParseBlock(List<YLine> lines, ref int i, int indent)
        {
            if (i >= lines.Count) return YamlNode.ScalarNode("");
            if (IsListItem(lines[i].Content)) return ParseList(lines, ref i, indent);
            return ParseMap(lines, ref i, indent);
        }

        private static bool IsListItem(string content)
        {
            return content == "-" || content.StartsWith("- ");
        }

        private static YamlNode ParseMap(List<YLine> lines, ref int i, int indent)
        {
            YamlNode node = new YamlNode();
            node.Map = new Dictionary<string, YamlNode>(StringComparer.Ordinal);
            while (i < lines.Count)
            {
                YLine line = lines[i];
                if (line.Indent < indent) break;
                if (line.Indent > indent) { i++; continue; }
                if (IsListItem(line.Content)) break;
                string key, rest;
                if (!SplitPair(line.Content, out key, out rest)) { i++; continue; }
                int keyIndent = line.Indent;
                i++;
                YamlNode value = ParseValue(rest, lines, ref i, keyIndent);
                node.Map[key] = value;
            }
            return node;
        }

        private static YamlNode ParseList(List<YLine> lines, ref int i, int indent)
        {
            YamlNode node = new YamlNode();
            node.List = new List<YamlNode>();
            while (i < lines.Count)
            {
                YLine line = lines[i];
                if (line.Indent < indent) break;
                if (line.Indent > indent) { i++; continue; }
                if (!IsListItem(line.Content)) break;
                string rest = line.Content.Length > 1 ? line.Content.Substring(1).TrimStart() : "";
                i++;
                if (rest.Length == 0)
                {
                    if (i < lines.Count && lines[i].Indent > indent) node.List.Add(ParseBlock(lines, ref i, lines[i].Indent));
                    else node.List.Add(YamlNode.ScalarNode(""));
                }
                else
                {
                    string key, pairRest;
                    if (SplitPair(rest, out key, out pairRest))
                    {
                        YamlNode map = new YamlNode();
                        map.Map = new Dictionary<string, YamlNode>(StringComparer.Ordinal);
                        int keyIndent = line.Indent + 2;
                        map.Map[key] = ParseValue(pairRest, lines, ref i, keyIndent);
                        while (i < lines.Count && lines[i].Indent > indent && !IsListItem(lines[i].Content))
                        {
                            string k2, r2;
                            if (!SplitPair(lines[i].Content, out k2, out r2)) { i++; continue; }
                            int k2Indent = lines[i].Indent;
                            i++;
                            map.Map[k2] = ParseValue(r2, lines, ref i, k2Indent);
                        }
                        node.List.Add(map);
                    }
                    else node.List.Add(ParseInline(rest));
                }
            }
            return node;
        }

        private static YamlNode ParseValue(string rest, List<YLine> lines, ref int i, int parentIndent)
        {
            rest = rest.Trim();
            if (rest.Length == 0)
            {
                if (i < lines.Count && lines[i].Indent > parentIndent) return ParseBlock(lines, ref i, lines[i].Indent);
                // 与键同缩进的列表（部分仓库写法）：仅当下一个内容确实是列表项时接受
                if (i < lines.Count && lines[i].Indent == parentIndent && IsListItem(lines[i].Content))
                    return ParseList(lines, ref i, parentIndent);
                return YamlNode.ScalarNode("");
            }
            if (rest == "|" || rest == "|-" || rest == "|+" || rest == ">" || rest == ">-" || rest == ">+")
            {
                StringBuilder sb = new StringBuilder();
                int blockIndent = -1;
                while (i < lines.Count && lines[i].Indent > parentIndent)
                {
                    if (blockIndent < 0) blockIndent = lines[i].Indent;
                    if (sb.Length > 0) sb.Append(' ');
                    sb.Append(lines[i].Content);
                    i++;
                }
                return YamlNode.ScalarNode(sb.ToString());
            }
            return ParseInline(rest);
        }

        private static YamlNode ParseInline(string rest)
        {
            rest = rest.Trim();
            if (rest.StartsWith("[") && rest.EndsWith("]"))
            {
                string inner = rest.Substring(1, rest.Length - 2).Trim();
                YamlNode list = new YamlNode();
                list.List = new List<YamlNode>();
                if (inner.Length > 0)
                {
                    foreach (string part in SplitFlow(inner))
                    {
                        string token = part.Trim();
                        if (token.Length == 0) continue;
                        string key, r;
                        if (SplitPair(token, out key, out r)) { YamlNode m = new YamlNode(); m.Map = new Dictionary<string, YamlNode>(); m.Map[key] = ParseInline(r); list.List.Add(m); }
                        else list.List.Add(YamlNode.ScalarNode(Unquote(token)));
                    }
                }
                return list;
            }
            if (rest.StartsWith("{") && rest.EndsWith("}"))
            {
                YamlNode map = new YamlNode();
                map.Map = new Dictionary<string, YamlNode>(StringComparer.Ordinal);
                string inner = rest.Substring(1, rest.Length - 2).Trim();
                foreach (string part in SplitFlow(inner))
                {
                    string key, r;
                    if (SplitPair(part.Trim(), out key, out r)) map.Map[key] = ParseInline(r);
                }
                return map;
            }
            return YamlNode.ScalarNode(Unquote(rest));
        }

        private static List<string> SplitFlow(string text)
        {
            List<string> parts = new List<string>();
            int depth = 0;
            char quote = '\0';
            StringBuilder current = new StringBuilder();
            foreach (char c in text)
            {
                if (quote != '\0') { current.Append(c); if (c == quote) quote = '\0'; continue; }
                if (c == '"' || c == '\'') { quote = c; current.Append(c); continue; }
                if (c == '[' || c == '{') depth++;
                if (c == ']' || c == '}') depth--;
                if (c == ',' && depth == 0) { parts.Add(current.ToString()); current.Length = 0; continue; }
                current.Append(c);
            }
            if (current.Length > 0) parts.Add(current.ToString());
            return parts;
        }

        /// <summary>key: value —— 冒号后须是空白或行尾（避免把 "a:b" 当键）。</summary>
        private static bool SplitPair(string content, out string key, out string rest)
        {
            key = null; rest = null;
            char quote = '\0';
            int depth = 0;
            for (int p = 0; p < content.Length; p++)
            {
                char c = content[p];
                if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
                if (c == '"' || c == '\'') { quote = c; continue; }
                if (c == '[' || c == '{') depth++;
                if (c == ']' || c == '}') depth--;
                if (c == ':' && depth == 0)
                {
                    if (p + 1 == content.Length || content[p + 1] == ' ' || content[p + 1] == '\t')
                    {
                        key = Unquote(content.Substring(0, p).Trim());
                        rest = content.Substring(p + 1).Trim();
                        return key.Length > 0;
                    }
                }
            }
            return false;
        }

        private static string StripComment(string text)
        {
            char quote = '\0';
            for (int p = 0; p < text.Length; p++)
            {
                char c = text[p];
                if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
                if (c == '"' || c == '\'') { quote = c; continue; }
                if (c == '#' && (p == 0 || text[p - 1] == ' ' || text[p - 1] == '\t')) return text.Substring(0, p).TrimEnd();
            }
            return text;
        }

        private static string Unquote(string text)
        {
            if (text == null) return null;
            text = text.Trim();
            if (text.Length >= 2 && ((text[0] == '"' && text[text.Length - 1] == '"') || (text[0] == '\'' && text[text.Length - 1] == '\'')))
                return text.Substring(1, text.Length - 2);
            return text;
        }
    }
}
