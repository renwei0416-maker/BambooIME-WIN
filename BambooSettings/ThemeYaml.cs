using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BambooIME
{
    public enum TYKind { Scalar, Map, List }

    public sealed class TYParseException : Exception
    {
        public readonly int LineNo;
        public TYParseException(int line, string message) : base(message) { LineNo = line; }
    }

    /// <summary>
    /// 主题工作室专用的 YAML 节点（与只读的 YamlLite 独立，避免影响方案管理页）。
    /// 仅支持主题文件需要的 YAML 子集：块映射、块列表、flow 映射/列表、单双引号标量、注释、|/&gt; 块标量。
    /// 不支持锚点/别名/标签/多文档；遇到时给出带行号的明确错误。
    /// </summary>
    public sealed class TYNode
    {
        public TYKind Kind;
        public string Value = "";
        /// <summary>true 表示该标量输出时必须加双引号（字符串型或含特殊字符）。</summary>
        public bool Quoted;
        public List<KeyValuePair<string, TYNode>> Items;
        public List<TYNode> Seq;
        public int Line;

        public static TYNode NewMap() { return new TYNode { Kind = TYKind.Map, Items = new List<KeyValuePair<string, TYNode>>() }; }
        public static TYNode NewList() { return new TYNode { Kind = TYKind.List, Seq = new List<TYNode>() }; }

        /// <summary>按字面输出的标量（数字、布尔、0x 颜色、普通文本）。必要时才加引号。</summary>
        public static TYNode Scalar(string value) { return new TYNode { Kind = TYKind.Scalar, Value = value ?? "" }; }

        /// <summary>字符串标量：像数字/布尔/空值或含特殊字符时自动加引号，保证回读仍是字符串。</summary>
        public static TYNode Str(string value)
        {
            value = value ?? "";
            return new TYNode { Kind = TYKind.Scalar, Value = value, Quoted = !TYaml.IsPlainSafe(value) || TYaml.LooksLikeNonString(value) };
        }

        public bool IsMap { get { return Kind == TYKind.Map && Items != null; } }
        public bool IsList { get { return Kind == TYKind.List && Seq != null; } }
        public bool IsScalar { get { return Kind == TYKind.Scalar; } }

        public TYNode Get(string key)
        {
            if (!IsMap) return null;
            for (int i = 0; i < Items.Count; i++) if (string.Equals(Items[i].Key, key, StringComparison.Ordinal)) return Items[i].Value;
            return null;
        }

        public bool Has(string key) { return Get(key) != null; }

        public void Set(string key, TYNode value)
        {
            if (!IsMap) throw new InvalidOperationException("不是映射节点");
            value = value ?? TYNode.Scalar("");
            for (int i = 0; i < Items.Count; i++)
            {
                if (string.Equals(Items[i].Key, key, StringComparison.Ordinal)) { Items[i] = new KeyValuePair<string, TYNode>(key, value); return; }
            }
            Items.Add(new KeyValuePair<string, TYNode>(key, value));
        }

        public bool Remove(string key)
        {
            if (!IsMap) return false;
            for (int i = 0; i < Items.Count; i++)
            {
                if (string.Equals(Items[i].Key, key, StringComparison.Ordinal)) { Items.RemoveAt(i); return true; }
            }
            return false;
        }

        /// <summary>取子映射；不存在或不是映射时创建/替换为新的空映射。</summary>
        public TYNode EnsureMap(string key)
        {
            if (!IsMap) throw new InvalidOperationException("不是映射节点");
            TYNode child = Get(key);
            if (child != null && child.IsMap) return child;
            child = TYNode.NewMap();
            Set(key, child);
            return child;
        }

        public TYNode GetPath(string slashPath)
        {
            if (string.IsNullOrEmpty(slashPath)) return this;
            TYNode cur = this;
            foreach (string part in slashPath.Split('/'))
            {
                if (cur == null || !cur.IsMap) return null;
                cur = cur.Get(part);
            }
            return cur;
        }

        public TYNode EnsurePathMap(string slashPath)
        {
            TYNode cur = this;
            if (!string.IsNullOrEmpty(slashPath))
            {
                foreach (string part in slashPath.Split('/')) cur = cur.EnsureMap(part);
            }
            return cur;
        }

        public void SetPath(string slashPath, TYNode value)
        {
            string[] parts = slashPath.Split('/');
            TYNode cur = this;
            for (int i = 0; i < parts.Length - 1; i++) cur = cur.EnsureMap(parts[i]);
            cur.Set(parts[parts.Length - 1], value);
        }

        public bool RemovePath(string slashPath)
        {
            string[] parts = slashPath.Split('/');
            if (!IsMap) return false;
            if (parts.Length == 1) return Remove(parts[0]);
            TYNode child = Get(parts[0]);
            if (child == null || !child.IsMap) return false;
            string rest = string.Join("/", parts, 1, parts.Length - 1);
            bool removed = child.RemovePath(rest);
            if (removed && child.Items.Count == 0) Remove(parts[0]);
            return removed;
        }

        public TYNode Clone()
        {
            TYNode n = new TYNode { Kind = Kind, Value = Value, Quoted = Quoted, Line = Line };
            if (IsMap)
            {
                n.Items = new List<KeyValuePair<string, TYNode>>();
                foreach (KeyValuePair<string, TYNode> kv in Items) n.Items.Add(new KeyValuePair<string, TYNode>(kv.Key, kv.Value == null ? TYNode.Scalar("") : kv.Value.Clone()));
            }
            if (IsList)
            {
                n.Seq = new List<TYNode>();
                foreach (TYNode v in Seq) n.Seq.Add(v == null ? TYNode.Scalar("") : v.Clone());
            }
            return n;
        }
    }

    public static class TYaml
    {
        private sealed class SLine { public int Indent; public string Text; public string Raw; public int No; }
        private sealed class Reader { public List<SLine> L; public int Pos; }

        // ------------------------------------------------------------------ public API

        public static TYNode Parse(string text)
        {
            string error;
            TYNode node;
            if (!TryParse(text, out node, out error)) throw new TYParseException(1, error);
            return node;
        }

        public static bool TryParse(string text, out TYNode node, out string error)
        {
            node = null; error = null;
            try
            {
                node = ParseInternal(text ?? "");
                return true;
            }
            catch (TYParseException ex)
            {
                error = "第 " + ex.LineNo + " 行：" + ex.Message;
                return false;
            }
        }

        public static string Emit(TYNode root)
        {
            StringBuilder sb = new StringBuilder();
            if (root == null) return "";
            if (root.IsMap)
            {
                if (root.Items.Count == 0) sb.Append("{}\n"); else EmitMap(sb, root, 0);
            }
            else if (root.IsList)
            {
                if (root.Seq.Count == 0) sb.Append("[]\n"); else EmitList(sb, root, 0);
            }
            else sb.Append(FormatScalar(root)).Append('\n');
            return sb.ToString();
        }

        // ------------------------------------------------------------------ scalar helpers

        private static readonly Regex NonStringRegex = new Regex(
            @"^[-+]?(0x[0-9a-fA-F_]+|0o[0-7_]+|0b[01_]+|[0-9][0-9_]*(\.[0-9_]*)?([eE][-+]?[0-9]+)?|\.[0-9_]+([eE][-+]?[0-9]+)?)$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex DateRegex = new Regex(@"^\d{4}-\d{1,2}-\d{1,2}([Tt ].*)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>普通文本作为 YAML 纯量是否需要加引号。</summary>
        public static bool IsPlainSafe(string v)
        {
            if (string.IsNullOrEmpty(v)) return false;
            if (char.IsWhiteSpace(v[0]) || char.IsWhiteSpace(v[v.Length - 1])) return false;
            const string badLead = "-?:,[]{}#&*!|>'\"%@`";
            if (badLead.IndexOf(v[0]) >= 0) return false;
            if (v[v.Length - 1] == ':') return false;
            for (int i = 0; i < v.Length; i++)
            {
                char c = v[i];
                if (c < 0x20 || c == 0x7f || c == '\u0085' || c == '\u2028' || c == '\u2029') return false;
                if (c == ':' && i + 1 < v.Length && (v[i + 1] == ' ' || v[i + 1] == '\t')) return false;
                if (c == '#' && i > 0 && (v[i - 1] == ' ' || v[i - 1] == '\t')) return false;
                if ("[]{},`".IndexOf(c) >= 0) return false;
            }
            return true;
        }

        /// <summary>该文本若不加引号会被 YAML 读成非字符串（数字/布尔/null/日期等）。</summary>
        public static bool LooksLikeNonString(string v)
        {
            if (string.IsNullOrEmpty(v)) return true;
            string lower = v.ToLowerInvariant();
            switch (lower)
            {
                case "null": case "~": case "true": case "false": case "yes": case "no":
                case "on": case "off": case "y": case "n": case ".inf": case "-.inf": case "+.inf": case ".nan":
                    return true;
            }
            if (NonStringRegex.IsMatch(v)) return true;
            if (DateRegex.IsMatch(v)) return true;
            return false;
        }

        private static string FormatKey(string key)
        {
            if (key == null) key = "";
            if (key.Length > 0 && IsPlainSafe(key) && !key.Contains("'") && !key.Contains("\"")) return key;
            return DoubleQuote(key);
        }

        private static string FormatScalar(TYNode node)
        {
            if (node == null) return "\"\"";
            string v = node.Value ?? "";
            if (!node.Quoted) return IsPlainSafe(v) ? v : DoubleQuote(v);
            return DoubleQuote(v);
        }

        private static string DoubleQuote(string s)
        {
            StringBuilder sb = new StringBuilder("\"");
            foreach (char c in s ?? "")
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\0': sb.Append("\\0"); break;
                    default:
                        if (c < 0x20 || c == 0x7f) sb.Append("\\x").Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        private static void EmitMap(StringBuilder sb, TYNode map, int indent)
        {
            foreach (KeyValuePair<string, TYNode> kv in map.Items)
            {
                sb.Append(' ', indent).Append(FormatKey(kv.Key)).Append(':');
                TYNode v = kv.Value ?? TYNode.Scalar("");
                if (v.IsMap)
                {
                    if (v.Items.Count == 0) sb.Append(" {}\n");
                    else { sb.Append('\n'); EmitMap(sb, v, indent + 2); }
                }
                else if (v.IsList)
                {
                    if (v.Seq.Count == 0) sb.Append(" []\n");
                    else { sb.Append('\n'); EmitList(sb, v, indent + 2); }
                }
                else sb.Append(' ').Append(FormatScalar(v)).Append('\n');
            }
        }

        private static void EmitList(StringBuilder sb, TYNode list, int indent)
        {
            foreach (TYNode v0 in list.Seq)
            {
                TYNode v = v0 ?? TYNode.Scalar("");
                sb.Append(' ', indent);
                if (v.IsScalar) sb.Append("- ").Append(FormatScalar(v)).Append('\n');
                else if (v.IsMap)
                {
                    if (v.Items.Count == 0) sb.Append("- {}\n");
                    else { sb.Append("-\n"); EmitMap(sb, v, indent + 2); }
                }
                else
                {
                    if (v.Seq.Count == 0) sb.Append("- []\n");
                    else { sb.Append("-\n"); EmitList(sb, v, indent + 2); }
                }
            }
        }

        // ------------------------------------------------------------------ parsing

        private static TYNode ParseInternal(string text)
        {
            string norm = text.Replace("\r\n", "\n").Replace('\r', '\n');
            if (norm.Length > 0 && norm[0] == '\uFEFF') norm = norm.Substring(1);
            string[] raw = norm.Split('\n');
            Reader r = new Reader { L = new List<SLine>(), Pos = 0 };
            for (int i = 0; i < raw.Length; i++)
            {
                string s = raw[i];
                int ind = 0;
                while (ind < s.Length && s[ind] == ' ') ind++;
                if (ind < s.Length && s[ind] == '\t') throw new TYParseException(i + 1, "缩进不能使用 Tab，请改用空格");
                r.L.Add(new SLine { Indent = ind, Text = s.Substring(ind).TrimEnd(' ', '\t'), Raw = s, No = i + 1 });
            }
            while (true)
            {
                SLine line = Peek(r);
                if (line == null) return TYNode.NewMap();
                if (line.Indent == 0 && line.Text.StartsWith("%")) { r.Pos++; continue; }
                if (line.Indent == 0 && (line.Text == "---" || line.Text.StartsWith("--- ")))
                {
                    string after = StripComment(line.Text.Substring(3)).Trim();
                    if (after.Length > 0) throw new TYParseException(line.No, "不支持在 --- 后直接写内容");
                    r.Pos++;
                    continue;
                }
                break;
            }
            SLine first = Peek(r);
            if (first == null) return TYNode.NewMap();
            if (first.Indent == 0 && first.Text == "...") return TYNode.NewMap();
            TYNode root = ParseBlock(r);
            SLine rest = Peek(r);
            if (rest != null && rest.Indent == 0 && rest.Text == "...")
            {
                r.Pos++;
                rest = Peek(r);
            }
            if (rest != null)
            {
                if (rest.Text == "---" || rest.Text.StartsWith("--- "))
                    throw new TYParseException(rest.No, "仅支持单文档 YAML（发现第二个 ---）");
                throw new TYParseException(rest.No, "无法解析的内容或缩进错误：" + Clip(rest.Text));
            }
            return root ?? TYNode.NewMap();
        }

        private static bool IsBlank(SLine line) { return line.Text.Length == 0 || line.Text[0] == '#'; }

        private static SLine Peek(Reader r)
        {
            while (r.Pos < r.L.Count && IsBlank(r.L[r.Pos])) r.Pos++;
            return r.Pos < r.L.Count ? r.L[r.Pos] : null;
        }

        private static string Clip(string s)
        {
            s = s ?? "";
            return s.Length <= 48 ? s : s.Substring(0, 48) + "…";
        }

        private static bool IsSeqItemText(string text)
        {
            return text.Length >= 1 && text[0] == '-' && (text.Length == 1 || text[1] == ' ' || text[1] == '\t');
        }

        private static TYNode ParseBlock(Reader r)
        {
            SLine line = Peek(r);
            if (line == null) return null;
            if (IsSeqItemText(line.Text)) return ParseSequence(r, line.Indent);
            if (FindKeyColon(line.Text) >= 0) return ParseMapping(r, line.Indent);
            int indent = line.Indent;
            int no = line.No;
            r.Pos++;
            return ParseInlineValue(r, StripComment(line.Text).Trim(), indent, no, true);
        }

        private static TYNode ParseMapping(Reader r, int indent)
        {
            TYNode map = TYNode.NewMap();
            SLine firstLine = Peek(r);
            if (firstLine != null) map.Line = firstLine.No;
            while (true)
            {
                SLine line = Peek(r);
                if (line == null) break;
                if (line.Indent < indent) break;
                if (line.Indent == indent && (line.Text == "..." )) break;
                if (line.Indent > indent) throw new TYParseException(line.No, "缩进不一致（此处应为 " + indent + " 个空格）");
                if (IsSeqItemText(line.Text)) throw new TYParseException(line.No, "映射中出现了意外的列表项");
                string text = line.Text;
                int colon = FindKeyColon(text);
                if (colon < 0) throw new TYParseException(line.No, "无法解析为 '键: 值'：" + Clip(text));
                string key = ParseKey(StripComment(text.Substring(0, colon)).Trim(), line.No);
                if (key.Length == 0) throw new TYParseException(line.No, "键名不能为空");
                string rest = StripComment(text.Substring(colon + 1)).Trim();
                r.Pos++;
                TYNode val;
                if (rest.Length == 0)
                {
                    SLine next = Peek(r);
                    if (next != null && next.Indent > indent) val = ParseBlock(r);
                    else if (next != null && next.Indent == indent && IsSeqItemText(next.Text)) val = ParseSequence(r, indent);
                    else val = TYNode.Scalar("");
                }
                else val = ParseInlineValue(r, rest, indent, line.No, true);
                if (val == null) val = TYNode.Scalar("");
                if (val.Line == 0) val.Line = line.No;
                if (map.Has(key)) throw new TYParseException(line.No, "重复的键：" + key);
                map.Items.Add(new KeyValuePair<string, TYNode>(key, val));
            }
            return map;
        }

        private static TYNode ParseSequence(Reader r, int indent)
        {
            TYNode list = TYNode.NewList();
            SLine firstLine = Peek(r);
            if (firstLine != null) list.Line = firstLine.No;
            while (true)
            {
                SLine line = Peek(r);
                if (line == null) break;
                if (line.Indent < indent) break;
                if (line.Indent == indent && line.Text == "...") break;
                if (line.Indent != indent) throw new TYParseException(line.No, "列表项缩进不一致（此处应为 " + indent + " 个空格）");
                if (!IsSeqItemText(line.Text)) break;
                string afterDash = line.Text.Substring(1);
                if (afterDash.Length > 0 && afterDash[0] == '\t') throw new TYParseException(line.No, "列表项的缩进不能使用 Tab");
                int spaces = 0;
                while (spaces < afterDash.Length && afterDash[spaces] == ' ') spaces++;
                string restRaw = afterDash.Substring(spaces);
                string rest = StripComment(restRaw).Trim();
                int itemIndent = indent + 1 + spaces;
                TYNode v;
                if (rest.Length == 0)
                {
                    r.Pos++;
                    SLine next = Peek(r);
                    if (next != null && next.Indent > indent) v = ParseBlock(r);
                    else v = TYNode.Scalar("");
                    if (v != null && v.Line == 0) v.Line = line.No;
                }
                else if (IsSeqItemText(rest) || FindKeyColon(rest) >= 0)
                {
                    // 行内列表项/映射项：把当前行改写为虚拟缩进行的首行。
                    r.L[r.Pos] = new SLine { Indent = itemIndent, Text = restRaw, Raw = line.Raw, No = line.No };
                    v = IsSeqItemText(rest) ? ParseSequence(r, itemIndent) : ParseMapping(r, itemIndent);
                }
                else
                {
                    r.Pos++;
                    v = ParseInlineValue(r, rest, indent, line.No, true);
                }
                if (v == null) v = TYNode.Scalar("");
                if (v.Line == 0) v.Line = line.No;
                list.Seq.Add(v);
            }
            return list;
        }

        /// <summary>在文本中查找“键: ”的冒号位置；支持带引号的键。找不到返回 -1。</summary>
        private static int FindKeyColon(string text)
        {
            if (string.IsNullOrEmpty(text)) return -1;
            char c0 = text[0];
            if (c0 == '"' || c0 == '\'')
            {
                int j = 1; bool closed = false; bool dq = c0 == '"';
                while (j < text.Length)
                {
                    char c = text[j];
                    if (dq && c == '\\') { j += 2; continue; }
                    if (dq && c == '"') { j++; closed = true; break; }
                    if (!dq && c == '\'')
                    {
                        if (j + 1 < text.Length && text[j + 1] == '\'') { j += 2; continue; }
                        j++; closed = true; break;
                    }
                    j++;
                }
                if (!closed) return -1;
                while (j < text.Length && (text[j] == ' ' || text[j] == '\t')) j++;
                if (j < text.Length && text[j] == ':' && (j + 1 == text.Length || text[j + 1] == ' ' || text[j + 1] == '\t')) return j;
                return -1;
            }
            if (c0 == '{' || c0 == '[' || c0 == '|' || c0 == '>' || c0 == '&' || c0 == '*' || c0 == '!') return -1;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '#' && i > 0 && (text[i - 1] == ' ' || text[i - 1] == '\t')) return -1;
                if (c == ':' && (i + 1 == text.Length || text[i + 1] == ' ' || text[i + 1] == '\t')) return i;
            }
            return -1;
        }

        private static string ParseKey(string keyPart, int lineNo)
        {
            if (keyPart.Length == 0) return "";
            if (keyPart[0] == '"')
            {
                int end;
                string v = ReadDoubleQuoted(keyPart, 0, lineNo, out end);
                if (end != keyPart.Length) throw new TYParseException(lineNo, "带引号的键之后存在多余内容");
                return v;
            }
            if (keyPart[0] == '\'')
            {
                int end;
                string v = ReadSingleQuoted(keyPart, 0, lineNo, out end);
                if (end != keyPart.Length) throw new TYParseException(lineNo, "带引号的键之后存在多余内容");
                return v;
            }
            if ("&*!%@`".IndexOf(keyPart[0]) >= 0) throw new TYParseException(lineNo, "不支持的 YAML 特性（锚点/别名/标签）：" + Clip(keyPart));
            return keyPart;
        }

        private static string StripComment(string s)
        {
            if (string.IsNullOrEmpty(s)) return s ?? "";
            char quote = '\0';
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (quote != '\0')
                {
                    if (quote == '"' && c == '\\') { i++; continue; }
                    if (quote == '\'' && c == '\'' && i + 1 < s.Length && s[i + 1] == '\'') { i++; continue; }
                    if (c == quote) quote = '\0';
                    continue;
                }
                if (c == '"' || c == '\'')
                {
                    bool boundary = i == 0 || s[i - 1] == ' ' || s[i - 1] == '\t' || s[i - 1] == '[' || s[i - 1] == '{' || s[i - 1] == ',' || s[i - 1] == ':';
                    if (boundary) { quote = c; continue; }
                }
                if (c == '#' && (i == 0 || s[i - 1] == ' ' || s[i - 1] == '\t'))
                    return s.Substring(0, i).TrimEnd(' ', '\t');
            }
            return s;
        }

        private static TYNode ParseInlineValue(Reader r, string rest, int parentIndent, int lineNo, bool allowContinuation)
        {
            if (string.IsNullOrEmpty(rest)) return TYNode.Scalar("");
            char c = rest[0];
            if (c == '|' || c == '>') return ParseBlockScalar(r, rest, parentIndent, lineNo);
            if (c == '{' || c == '[')
            {
                string flow = rest;
                while (!FlowBalanced(flow))
                {
                    if (r.Pos >= r.L.Count) throw new TYParseException(lineNo, "flow 集合未闭合（缺少 } 或 ]）");
                    flow += "\n" + r.L[r.Pos].Raw;
                    r.Pos++;
                }
                return new FlowParser(flow, lineNo).ParseTop();
            }
            if (c == '"')
            {
                int end;
                string v = ReadDoubleQuoted(rest, 0, lineNo, out end);
                RequireTrailing(rest, end, lineNo);
                TYNode n = TYNode.Scalar(v); n.Quoted = true; return n;
            }
            if (c == '\'')
            {
                int end;
                string v = ReadSingleQuoted(rest, 0, lineNo, out end);
                RequireTrailing(rest, end, lineNo);
                TYNode n = TYNode.Scalar(v); n.Quoted = true; return n;
            }
            if ("&*!%@`".IndexOf(c) >= 0) throw new TYParseException(lineNo, "不支持的 YAML 特性（锚点/别名/标签/指令）：" + Clip(rest));
            if (c == '?') throw new TYParseException(lineNo, "不支持显式键（? 键）写法");
            if (c == ',' || c == ']' || c == '}') throw new TYParseException(lineNo, "非法的标量起始字符：" + c);
            if (c == '-' && (rest.Length == 1 || rest[1] == ' ')) throw new TYParseException(lineNo, "列表项必须位于行首并保持一致的缩进");
            string value = rest;
            if (allowContinuation)
            {
                while (true)
                {
                    SLine next = Peek(r);
                    if (next == null || next.Indent <= parentIndent) break;
                    if (next.Text == "---" || next.Text == "..." || next.Text.StartsWith("--- ")) break;
                    string cont = StripComment(next.Text).Trim();
                    r.Pos++;
                    if (cont.Length == 0) continue;
                    value += " " + cont;
                }
            }
            if (value.Contains(": ")) throw new TYParseException(lineNo, "标量值包含 ': '，请使用引号包裹：" + Clip(value));
            return TYNode.Scalar(value);
        }

        private static void RequireTrailing(string text, int end, int lineNo)
        {
            for (int i = end; i < text.Length; i++)
            {
                char c = text[i];
                if (c == ' ' || c == '\t') continue;
                if (c == '#') return;
                throw new TYParseException(lineNo, "引号字符串之后存在多余内容：" + Clip(text.Substring(end)));
            }
        }

        private static int ParseHex(string text, int start, int count, int lineNo)
        {
            if (start + count > text.Length) throw new TYParseException(lineNo, "转义序列不完整");
            string hex = text.Substring(start, count);
            int value;
            if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
                throw new TYParseException(lineNo, "非法的十六进制转义：\\" + hex);
            return value;
        }

        private static string ReadDoubleQuoted(string text, int start, int lineNo, out int end)
        {
            StringBuilder sb = new StringBuilder();
            int i = start + 1;
            while (i < text.Length)
            {
                char c = text[i];
                if (c == '"') { end = i + 1; return sb.ToString(); }
                if (c == '\\')
                {
                    i++;
                    if (i >= text.Length) break;
                    char e = text[i];
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 't': sb.Append('\t'); break;
                        case 'r': sb.Append('\r'); break;
                        case '0': sb.Append('\0'); break;
                        case 'a': sb.Append('\a'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'v': sb.Append('\v'); break;
                        case 'e': sb.Append((char)0x1b); break;
                        case ' ': sb.Append(' '); break;
                        case '"': sb.Append('"'); break;
                        case '/': sb.Append('/'); break;
                        case '\\': sb.Append('\\'); break;
                        case 'x': sb.Append((char)ParseHex(text, i + 1, 2, lineNo)); i += 2; break;
                        case 'u': sb.Append((char)ParseHex(text, i + 1, 4, lineNo)); i += 4; break;
                        case 'U':
                            int cp = ParseHex(text, i + 1, 8, lineNo);
                            try { sb.Append(char.ConvertFromUtf32(cp)); } catch { throw new TYParseException(lineNo, "非法的 Unicode 转义"); }
                            i += 8; break;
                        case 'N': sb.Append('\u0085'); break;
                        case '_': sb.Append('\u00A0'); break;
                        case 'L': sb.Append('\u2028'); break;
                        case 'P': sb.Append('\u2029'); break;
                        case '\n':
                        case '\r':
                            i++;
                            while (i < text.Length && (text[i] == ' ' || text[i] == '\t' || text[i] == '\r' || text[i] == '\n')) i++;
                            continue;
                        default: throw new TYParseException(lineNo, "不支持的转义序列：\\" + e);
                    }
                    i++;
                    continue;
                }
                if (c == '\n' || c == '\r')
                {
                    while (sb.Length > 0 && (sb[sb.Length - 1] == ' ' || sb[sb.Length - 1] == '\t')) sb.Length--;
                    while (i < text.Length && (text[i] == '\r' || text[i] == '\n')) i++;
                    while (i < text.Length && (text[i] == ' ' || text[i] == '\t')) i++;
                    if (sb.Length > 0) sb.Append(' ');
                    continue;
                }
                sb.Append(c);
                i++;
            }
            end = i;
            throw new TYParseException(lineNo, "双引号字符串未闭合");
        }

        private static string ReadSingleQuoted(string text, int start, int lineNo, out int end)
        {
            StringBuilder sb = new StringBuilder();
            int i = start + 1;
            while (i < text.Length)
            {
                char c = text[i];
                if (c == '\'')
                {
                    if (i + 1 < text.Length && text[i + 1] == '\'') { sb.Append('\''); i += 2; continue; }
                    end = i + 1;
                    return sb.ToString();
                }
                if (c == '\n' || c == '\r')
                {
                    while (sb.Length > 0 && (sb[sb.Length - 1] == ' ' || sb[sb.Length - 1] == '\t')) sb.Length--;
                    while (i < text.Length && (text[i] == '\r' || text[i] == '\n')) i++;
                    while (i < text.Length && (text[i] == ' ' || text[i] == '\t')) i++;
                    if (sb.Length > 0) sb.Append(' ');
                    continue;
                }
                sb.Append(c);
                i++;
            }
            end = i;
            throw new TYParseException(lineNo, "单引号字符串未闭合");
        }

        private static TYNode ParseBlockScalar(Reader r, string header, int parentIndent, int lineNo)
        {
            char style = header[0];
            string mods = StripComment(header.Substring(1)).Trim();
            bool strip = false, keep = false;
            int explicitIndent = 0;
            foreach (char m in mods)
            {
                if (m == '+') keep = true;
                else if (m == '-') strip = true;
                else if (m >= '1' && m <= '9') explicitIndent = m - '0';
                else throw new TYParseException(lineNo, "无法识别的块标量修饰符：" + Clip(header));
            }
            int contentIndent = explicitIndent > 0 ? parentIndent + explicitIndent : -1;
            List<string> lines = new List<string>();
            while (r.Pos < r.L.Count)
            {
                SLine ln = r.L[r.Pos];
                if (ln.Raw.Trim().Length == 0)
                {
                    lines.Add("");
                    r.Pos++;
                    continue;
                }
                if (ln.Indent <= parentIndent) break;
                if (contentIndent < 0) contentIndent = ln.Indent;
                if (ln.Indent < contentIndent) break;
                lines.Add(ln.Raw.Substring(contentIndent));
                r.Pos++;
            }
            int trailing = 0;
            while (lines.Count > 0 && lines[lines.Count - 1].Length == 0) { lines.RemoveAt(lines.Count - 1); trailing++; }
            string text;
            if (style == '|') text = string.Join("\n", lines.ToArray());
            else
            {
                StringBuilder sb = new StringBuilder();
                for (int k = 0; k < lines.Count; k++)
                {
                    string cur = lines[k];
                    if (k == 0) { sb.Append(cur); continue; }
                    string prev = lines[k - 1];
                    if (cur.Length == 0 || prev.Length == 0) sb.Append('\n').Append(cur);
                    else if (cur[0] == ' ' || cur[0] == '\t' || prev[0] == ' ' || prev[0] == '\t') sb.Append('\n').Append(cur);
                    else sb.Append(' ').Append(cur);
                }
                text = sb.ToString();
            }
            if (lines.Count > 0 && text.Length > 0 && !strip) text += "\n";
            if (keep) text += new string('\n', trailing);
            TYNode node = TYNode.Scalar(text); node.Quoted = true;
            return node;
        }

        private static bool FlowBalanced(string s)
        {
            int depth = 0; char quote = '\0';
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (quote != '\0')
                {
                    if (quote == '"' && c == '\\') { i++; continue; }
                    if (c == quote)
                    {
                        if (quote == '\'' && i + 1 < s.Length && s[i + 1] == '\'') { i++; continue; }
                        quote = '\0';
                    }
                    continue;
                }
                if (c == '"' || c == '\'') { quote = c; continue; }
                if (c == '#' && (i == 0 || s[i - 1] == ' ' || s[i - 1] == '\t' || s[i - 1] == '\n'))
                {
                    while (i < s.Length && s[i] != '\n') i++;
                    continue;
                }
                if (c == '{' || c == '[') depth++;
                else if (c == '}' || c == ']') depth--;
            }
            return depth <= 0 && quote == '\0';
        }

        private sealed class FlowParser
        {
            private readonly string s;
            private readonly int lineNo;
            private int i;

            public FlowParser(string text, int lineNo) { s = text; this.lineNo = lineNo; i = 0; }

            private int CurLine
            {
                get
                {
                    int n = lineNo;
                    for (int k = 0; k < i && k < s.Length; k++) if (s[k] == '\n') n++;
                    return n;
                }
            }

            private TYParseException Err(string m) { return new TYParseException(CurLine, m); }

            private void Ws()
            {
                while (i < s.Length)
                {
                    char c = s[i];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') { i++; continue; }
                    if (c == '#') { while (i < s.Length && s[i] != '\n') i++; continue; }
                    break;
                }
            }

            public TYNode ParseTop()
            {
                Ws();
                if (i >= s.Length) throw Err("flow 内容为空");
                TYNode v = ParseValue();
                Ws();
                if (i < s.Length) throw Err("flow 集合之后存在多余内容：" + Clip(s.Substring(i)));
                return v;
            }

            private TYNode ParseValue()
            {
                Ws();
                if (i >= s.Length) throw Err("flow 集合缺少值");
                char c = s[i];
                if (c == '{') return ParseMap();
                if (c == '[') return ParseList();
                if (c == '"')
                {
                    int end;
                    string v = ReadDoubleQuoted(s, i, CurLine, out end);
                    i = end;
                    TYNode n = TYNode.Scalar(v); n.Quoted = true; return n;
                }
                if (c == '\'')
                {
                    int end;
                    string v = ReadSingleQuoted(s, i, CurLine, out end);
                    i = end;
                    TYNode n = TYNode.Scalar(v); n.Quoted = true; return n;
                }
                if (c == '&' || c == '*' || c == '!') throw Err("不支持的 YAML 特性（锚点/别名/标签）：" + c);
                if (c == '}' || c == ']' || c == ',') throw Err("flow 集合中出现意外的 '" + c + "'");
                StringBuilder plain = new StringBuilder();
                int start = i;
                while (i < s.Length)
                {
                    char ch = s[i];
                    if (ch == ',' || ch == ']' || ch == '}' || ch == '[' || ch == '{') break;
                    if (ch == '\n')
                    {
                        int j = i + 1;
                        while (j < s.Length && (s[j] == ' ' || s[j] == '\t' || s[j] == '\r')) j++;
                        if (j < s.Length && s[j] == '\n') { i = j; continue; }
                        if (j >= s.Length || s[j] == ',' || s[j] == ']' || s[j] == '}' || s[j] == '#') break;
                        i = j;
                        if (plain.Length > 0) plain.Append(' ');
                        continue;
                    }
                    if (ch == '#' && i > start && (s[i - 1] == ' ' || s[i - 1] == '\t' || s[i - 1] == '\n')) break;
                    if (ch == ':' && (i + 1 >= s.Length || s[i + 1] == ' ' || s[i + 1] == '\t' || s[i + 1] == '\n' || s[i + 1] == ',' || s[i + 1] == ']' || s[i + 1] == '}')) break;
                    plain.Append(ch);
                    i++;
                }
                string value = plain.ToString().Trim();
                if (value.Length == 0) throw Err("flow 集合中的值为空");
                return TYNode.Scalar(value);
            }

            private string ParseFlowKey()
            {
                Ws();
                if (i >= s.Length) throw Err("flow 映射缺少键");
                if (s[i] == '"')
                {
                    int end;
                    string v = ReadDoubleQuoted(s, i, CurLine, out end);
                    i = end; Ws();
                    if (i >= s.Length || s[i] != ':') throw Err("flow 映射的键后缺少 ':'");
                    i++;
                    return v;
                }
                if (s[i] == '\'')
                {
                    int end;
                    string v = ReadSingleQuoted(s, i, CurLine, out end);
                    i = end; Ws();
                    if (i >= s.Length || s[i] != ':') throw Err("flow 映射的键后缺少 ':'");
                    i++;
                    return v;
                }
                int start = i;
                while (i < s.Length)
                {
                    char ch = s[i];
                    if (ch == ':' || ch == ',' || ch == '}' || ch == ']' || ch == '{' || ch == '[') break;
                    if (ch == '\n') break;
                    if (ch == '#' && i > start && (s[i - 1] == ' ' || s[i - 1] == '\t')) break;
                    i++;
                }
                string key = s.Substring(start, i - start).Trim();
                Ws();
                if (i >= s.Length || s[i] != ':') throw Err("flow 映射的键后缺少 ':'");
                i++;
                if (key.Length == 0) throw Err("flow 映射的键为空");
                return key;
            }

            private TYNode ParseMap()
            {
                i++;
                TYNode node = TYNode.NewMap();
                Ws();
                if (i < s.Length && s[i] == '}') { i++; return node; }
                while (true)
                {
                    string key = ParseFlowKey();
                    Ws();
                    TYNode val;
                    if (i < s.Length && (s[i] == ',' || s[i] == '}')) val = TYNode.Scalar("");
                    else val = ParseValue();
                    if (node.Has(key)) throw Err("flow 映射中重复的键：" + key);
                    node.Items.Add(new KeyValuePair<string, TYNode>(key, val));
                    Ws();
                    if (i >= s.Length) throw Err("flow 映射缺少 '}'");
                    if (s[i] == ',') { i++; Ws(); if (i < s.Length && s[i] == '}') { i++; return node; } continue; }
                    if (s[i] == '}') { i++; return node; }
                    throw Err("flow 映射中缺少 ',' 或 '}'");
                }
            }

            private TYNode ParseList()
            {
                i++;
                TYNode node = TYNode.NewList();
                Ws();
                if (i < s.Length && s[i] == ']') { i++; return node; }
                while (true)
                {
                    node.Seq.Add(ParseValue());
                    Ws();
                    if (i >= s.Length) throw Err("flow 列表缺少 ']'");
                    if (s[i] == ',') { i++; Ws(); if (i < s.Length && s[i] == ']') { i++; return node; } continue; }
                    if (s[i] == ']') { i++; return node; }
                    throw Err("flow 列表中缺少 ',' 或 ']'");
                }
            }
        }
    }
}
