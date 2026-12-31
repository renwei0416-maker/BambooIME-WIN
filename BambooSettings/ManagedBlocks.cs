using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace BambooIME
{
    /// <summary>
    /// 保留原始行内容与换行的极简文本容器，只服务于“托管块”编辑：
    /// 块外的行、换行符、BOM 与末尾是否有换行都保持原样。
    /// </summary>
    public sealed class RawYaml
    {
        public bool HasBom;
        public List<string> Lines = new List<string>();
        public List<string> Newlines = new List<string>();
        public string PreferredNewline = "\n";

        public static RawYaml Parse(string text)
        {
            RawYaml raw = new RawYaml();
            text = text ?? "";
            if (text.Length > 0 && text[0] == '\uFEFF')
            {
                raw.HasBom = true;
                text = text.Substring(1);
            }
            int i = 0;
            while (i < text.Length)
            {
                int start = i;
                while (i < text.Length && text[i] != '\n' && text[i] != '\r') i++;
                string line = text.Substring(start, i - start);
                string nl = "";
                if (i < text.Length)
                {
                    if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') { nl = "\r\n"; i += 2; }
                    else { nl = text[i] == '\r' ? "\r" : "\n"; i++; }
                }
                raw.Lines.Add(line);
                raw.Newlines.Add(nl);
            }
            raw.PreferredNewline = "\n";
            for (int k = 0; k < raw.Newlines.Count; k++)
            {
                if (raw.Newlines[k].Length > 0) { raw.PreferredNewline = raw.Newlines[k]; break; }
            }
            return raw;
        }

        public RawYaml Clone()
        {
            RawYaml copy = new RawYaml();
            copy.HasBom = HasBom;
            copy.PreferredNewline = PreferredNewline;
            copy.Lines = new List<string>(Lines);
            copy.Newlines = new List<string>(Newlines);
            return copy;
        }

        public string ToText()
        {
            StringBuilder sb = new StringBuilder();
            if (HasBom) sb.Append('\uFEFF');
            for (int i = 0; i < Lines.Count; i++)
            {
                sb.Append(Lines[i]);
                sb.Append(i < Newlines.Count ? Newlines[i] : "");
            }
            return sb.ToString();
        }

        public void ReplaceRange(int index, int count, IList<string> newLines)
        {
            if (newLines == null) newLines = new List<string>();
            if (count < 0) count = 0;
            if (index < 0 || index > Lines.Count) throw new ArgumentOutOfRangeException("index");
            if (index + count > Lines.Count) count = Lines.Count - index;
            string nl = PreferredNewline;
            if (count > 0 && index < Newlines.Count && Newlines[index].Length > 0) nl = Newlines[index];
            string tailNl = (count > 0 && index + count - 1 < Newlines.Count) ? Newlines[index + count - 1] : nl;
            List<string> addNl = new List<string>();
            for (int k = 0; k < newLines.Count; k++) addNl.Add(k == newLines.Count - 1 ? tailNl : nl);
            if (count > 0)
            {
                Lines.RemoveRange(index, count);
                Newlines.RemoveRange(index, count);
            }
            Lines.InsertRange(index, newLines);
            Newlines.InsertRange(index, addNl);
        }

        /// <summary>在 index 前插入若干行；在文件尾插入时保留文件原先“末尾有无换行”的状态。</summary>
        public void Insert(int index, IList<string> newLines)
        {
            if (newLines == null || newLines.Count == 0) return;
            if (index < 0) index = 0;
            if (index > Lines.Count) index = Lines.Count;
            string nl = PreferredNewline;
            bool atEnd = index == Lines.Count;
            bool noTrail = atEnd && Lines.Count > 0 && Newlines[Lines.Count - 1].Length == 0;
            if (noTrail) Newlines[Lines.Count - 1] = nl;
            List<string> addNl = new List<string>();
            for (int k = 0; k < newLines.Count; k++)
                addNl.Add(k == newLines.Count - 1 && noTrail ? "" : nl);
            Lines.InsertRange(index, newLines);
            Newlines.InsertRange(index, addNl);
        }

        public void RemoveRange(int index, int count)
        {
            if (count <= 0) return;
            if (index < 0 || index >= Lines.Count) return;
            if (index + count > Lines.Count) count = Lines.Count - index;
            Lines.RemoveRange(index, count);
            Newlines.RemoveRange(index, count);
        }

        public static int IndentOf(string line)
        {
            int n = 0;
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == ' ') n++;
                else if (line[i] == '\t') n += 4;
                else break;
            }
            return n;
        }
    }

    /// <summary>一次托管键写入：Key + 单行值（InlineValue）或块值（ValueLines，按其自身相对缩进再整体缩进一级）。</summary>
    public sealed class PatchKeySpec
    {
        public string Key;
        public string InlineValue;
        public List<string> ValueLines;

        public PatchKeySpec() { }

        public PatchKeySpec(string key, string inlineValue, IList<string> valueLines)
        {
            Key = key;
            InlineValue = inlineValue;
            ValueLines = valueLines == null ? null : new List<string>(valueLines);
        }
    }

    /// <summary>
    /// 托管块（两个标记行之间）的通用工具：
    ///  - 定位/校验标记；
    ///  - 块外文本（用于“写前写后块外必须一致”的自保比对）；
    ///  - PatchBlockEditor：只改 custom.yaml 托管块里的托管键，或把托管块插到安全位置。
    /// 托管块以外的一切（用户区）不解析、不校验、不修复、不重排。
    /// </summary>
    public static class ManagedBlocks
    {
        public const string TuningBeginMarker = "# >>> BambooIME 万象拼音托管块（编码与辅助码）";
        public const string TuningEndMarker = "# <<< BambooIME 万象拼音托管块";
        public const string DictBeginMarker = "# >>> BambooIME 万象拼音托管词库（程序管理，请勿手改）";
        public const string DictEndMarker = "# <<< BambooIME 万象拼音托管词库";

        /// <summary>
        /// 在行列表中找托管块。三种结果：
        ///  找到：beginLine/endLine 为标记行下标，返回 true；
        ///  都不存在：beginLine = endLine = -1，返回 true；
        ///  标记残缺（只有一半/顺序不对）：返回 false，error 说明。
        /// </summary>
        public static bool Locate(IList<string> lines, string beginMarker, string endMarker,
            out int beginLine, out int endLine, out string error)
        {
            beginLine = -1;
            endLine = -1;
            error = null;
            int b = -1, e = -1;
            for (int i = 0; i < lines.Count; i++)
            {
                string t = (lines[i] ?? "").Trim();
                if (b < 0 && t == beginMarker) b = i;
                else if (e < 0 && t == endMarker) e = i;
            }
            if (b < 0 && e < 0) return true;
            if (b < 0) { error = "托管块标记不完整（只找到结束标记），未写入。"; return false; }
            if (e < 0) { error = "托管块标记不完整（只找到开始标记），未写入。"; return false; }
            if (e < b) { error = "托管块标记顺序异常（结束标记在开始标记之前），未写入。"; return false; }
            beginLine = b;
            endLine = e;
            return true;
        }

        /// <summary>块外文本（不含 BOM、不含两个标记行及其之间的行），用于写前写后逐字符比对。</summary>
        public static string Outside(IList<string> lines, IList<string> newlines, int beginLine, int endLine)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < lines.Count; i++)
            {
                if (i >= beginLine && i <= endLine) continue;
                sb.Append(lines[i]);
                if (newlines != null && i < newlines.Count) sb.Append(newlines[i]);
            }
            return sb.ToString();
        }

        /// <summary>返回托管块标记之间的原始行（不含标记行）；没有块或标记残缺时返回 null。</summary>
        public static List<string> InnerLines(IList<string> lines, string beginMarker, string endMarker)
        {
            int b, e;
            string err;
            if (!Locate(lines, beginMarker, endMarker, out b, out e, out err)) return null;
            if (b < 0) return null;
            List<string> inner = new List<string>();
            for (int i = b + 1; i < e; i++) inner.Add(lines[i]);
            return inner;
        }

        public static List<string> InnerLines(string text, string beginMarker, string endMarker)
        {
            RawYaml raw = RawYaml.Parse(text ?? "");
            return InnerLines(raw.Lines, beginMarker, endMarker);
        }

        /// <summary>整文件原子写（UTF8 无 BOM；text 若需 BOM 会以 U+FEFF 字符形式自带）。</summary>
        public static bool WriteAtomic(string file, string text, out string error)
        {
            error = null;
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string dir = Path.GetDirectoryName(file);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(temp, text ?? "", new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
                return true;
            }
            catch (Exception ex)
            {
                error = "写入 " + file + " 失败：" + ex.Message;
                return false;
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }
    }

    /// <summary>
    /// custom.yaml 托管块编辑器。
    /// 只做三件事：在既有块的 body 里增/删/替换托管键；在块不存在时把块插在一个不会改变块外字节的位置
    /// （没有块外顶层 patch: 时插到文件顶部并自带 patch:，有块式 patch: 时插在该行之后且块内只放缩进键）；
    /// 写前写后比对块外文本，不一致就拒绝。
    /// </summary>
    public sealed class PatchBlockEditor
    {
        private static readonly Regex PatchHeaderRe = new Regex(@"^[""']?patch[""']?\s*:\s*(#.*)?$");
        private readonly string beginMarker;
        private readonly string endMarker;
        private RawYaml raw;
        private bool hasBlock;
        private int blockBegin = -1;
        private int blockEnd = -1;
        private int headerLine = -1;
        private int bodyStart = -1;
        private int bodyEnd = -1;
        private int keyIndent = 2;

        private PatchBlockEditor(RawYaml rawText, string begin, string end)
        {
            raw = rawText;
            beginMarker = begin;
            endMarker = end;
        }

        public bool HasBlock { get { return hasBlock; } }

        /// <summary>从未知文本打开（text 为 null/空 视为空文件）。标记残缺时返回 null 并给 error。</summary>
        public static PatchBlockEditor Open(string text, string beginMarker, string endMarker, out string error)
        {
            error = null;
            RawYaml raw = RawYaml.Parse(text ?? "");
            int b, e;
            if (!ManagedBlocks.Locate(raw.Lines, beginMarker, endMarker, out b, out e, out error)) return null;
            PatchBlockEditor editor = new PatchBlockEditor(raw, beginMarker, endMarker);
            if (b >= 0)
            {
                editor.hasBlock = true;
                editor.Refresh();
            }
            return editor;
        }

        public string CurrentText()
        {
            return raw.ToText();
        }

        /// <summary>块外当前文本（块不存在时为整篇文本，不含 BOM）。</summary>
        public string OutsideText()
        {
            if (!hasBlock) return raw.ToText().TrimStart('\uFEFF');
            return ManagedBlocks.Outside(raw.Lines, raw.Newlines, blockBegin, blockEnd);
        }

        private static bool IsCommentOrBlank(string line)
        {
            string t = line.Trim();
            return t.Length == 0 || t.StartsWith("#");
        }

        private void Refresh()
        {
            int b, e;
            string err;
            if (!ManagedBlocks.Locate(raw.Lines, beginMarker, endMarker, out b, out e, out err)) return;
            if (b < 0) return;
            blockBegin = b;
            blockEnd = e;
            headerLine = -1;
            for (int i = b + 1; i < e; i++)
            {
                string line = raw.Lines[i];
                if (line.Length == 0) continue;
                if (line[0] == ' ' || line[0] == '\t') continue;
                if (PatchHeaderRe.IsMatch(line.Trim())) { headerLine = i; break; }
            }
            bodyStart = headerLine >= 0 ? headerLine + 1 : b + 1;
            bodyEnd = e;
            int minIndent = int.MaxValue;
            for (int i = bodyStart; i < bodyEnd; i++)
            {
                if (IsCommentOrBlank(raw.Lines[i])) continue;
                int ind = RawYaml.IndentOf(raw.Lines[i]);
                if (ind > 0 && ind < minIndent) minIndent = ind;
            }
            keyIndent = minIndent == int.MaxValue ? 2 : minIndent;
            if (keyIndent <= 0) keyIndent = 2;
        }

        private static Regex KeyRegex(string key)
        {
            return new Regex(@"^[ \t]*(?:[""'])?[ \t]*" + Regex.Escape(key) + @"[ \t]*(?:[""'])?[ \t]*:(?:\s|$)");
        }

        private int FindKeyLine(string key, int start, int end)
        {
            Regex re = KeyRegex(key);
            for (int i = start; i < end; i++)
                if (re.IsMatch(raw.Lines[i])) return i;
            return -1;
        }

        /// <summary>key 行所带内容的结束下标（不含）：下一条非空非注释且缩进 &lt;= key 缩进的行；尾部空行/注释行留下不动。</summary>
        private int KeyEnd(int keyLine)
        {
            int ind = RawYaml.IndentOf(raw.Lines[keyLine]);
            int j = keyLine + 1;
            while (j < bodyEnd)
            {
                string t = raw.Lines[j].Trim();
                if (t.Length == 0) { j++; continue; }
                if (t.StartsWith("#")) { j++; continue; }
                if (RawYaml.IndentOf(raw.Lines[j]) <= ind) break;
                j++;
            }
            while (j > keyLine + 1)
            {
                string t = raw.Lines[j - 1].Trim();
                if (t.Length == 0 || t.StartsWith("#")) j--;
                else break;
            }
            return j;
        }

        private List<string> FormatKey(PatchKeySpec spec, int indent)
        {
            List<string> lines = new List<string>();
            string pad = new string(' ', indent);
            if (spec.InlineValue != null) lines.Add(pad + spec.Key + ": " + spec.InlineValue);
            else lines.Add(pad + spec.Key + ":");
            if (spec.ValueLines != null)
            {
                string childPad = new string(' ', indent + 2);
                foreach (string v in spec.ValueLines)
                {
                    if (v == null) continue;
                    lines.Add(childPad + v);
                }
            }
            return lines;
        }

        private void SetKey(PatchKeySpec spec)
        {
            Refresh();
            int k = FindKeyLine(spec.Key, bodyStart, bodyEnd);
            if (k >= 0)
            {
                int ke = KeyEnd(k);
                raw.ReplaceRange(k, ke - k, FormatKey(spec, keyIndent));
            }
            else
            {
                int at = bodyEnd;
                while (at > bodyStart && raw.Lines[at - 1].Trim().Length == 0) at--;
                raw.Insert(at, FormatKey(spec, keyIndent));
            }
            RemoveDuplicates(spec.Key);
        }

        private void RemoveDuplicates(string key)
        {
            Refresh();
            int first = FindKeyLine(key, bodyStart, bodyEnd);
            if (first < 0) return;
            for (int guard = 0; guard < 64; guard++)
            {
                Refresh();
                int next = FindKeyLine(key, first + 1, bodyEnd);
                if (next < 0) break;
                int ne = KeyEnd(next);
                raw.RemoveRange(next, ne - next);
            }
        }

        private void RemoveKey(string key)
        {
            for (int guard = 0; guard < 64; guard++)
            {
                Refresh();
                int k = FindKeyLine(key, bodyStart, bodyEnd);
                if (k < 0) break;
                int ke = KeyEnd(k);
                raw.RemoveRange(k, ke - k);
            }
        }

        /// <summary>块外第一个顶层 patch: 行下标；inlineRest 返回该行冒号后的非注释内容（可能为 ""）。</summary>
        private int FindTopLevelPatch(out string inlineRest)
        {
            inlineRest = null;
            for (int i = 0; i < raw.Lines.Count; i++)
            {
                string line = raw.Lines[i];
                if (line.Length == 0) continue;
                if (line[0] == ' ' || line[0] == '\t') continue;
                string t = line.Trim();
                if (!t.StartsWith("patch")) continue;
                Match m = Regex.Match(t, @"^[""']?patch[""']?\s*:(.*)$");
                if (!m.Success) continue;
                string rest = m.Groups[1].Value;
                int hash = rest.IndexOf('#');
                if (hash >= 0) rest = rest.Substring(0, hash);
                inlineRest = rest.Trim();
                return i;
            }
            return -1;
        }

        /// <summary>
        /// 写入托管键：specs 逐条设置/替换，removeKeys 中未被 specs 提及的键会被移除。
        /// 成功返回 true，新文本用 CurrentText() 取；失败返回 false，raw 不变。
        /// </summary>
        public bool Apply(IList<PatchKeySpec> specs, ICollection<string> removeKeys, out string error)
        {
            error = null;
            if (specs == null) specs = new List<PatchKeySpec>();
            RawYaml original = raw.Clone();
            string beforeOutside = hasBlock ? ManagedBlocks.Outside(original.Lines, original.Newlines, blockBegin, blockEnd)
                                            : original.ToText().TrimStart('\uFEFF');
            try
            {
                if (!hasBlock)
                {
                    string rest;
                    int patchLine = FindTopLevelPatch(out rest);
                    if (patchLine >= 0 && rest != null && rest.Length > 0)
                    {
                        error = "现有 patch 使用了行内写法，无法在不改动块外内容的前提下插入托管块；未写入。";
                        return false;
                    }
                    List<string> keys = new List<string>();
                    foreach (PatchKeySpec spec in specs) keys.AddRange(FormatKey(spec, 2));
                    List<string> block = new List<string>();
                    block.Add(beginMarker);
                    if (patchLine < 0) block.Add("patch:");
                    block.AddRange(keys);
                    block.Add(endMarker);
                    raw.Insert(patchLine < 0 ? 0 : patchLine + 1, block);
                    hasBlock = true;
                    Refresh();
                }
                else
                {
                    HashSet<string> specKeys = new HashSet<string>(StringComparer.Ordinal);
                    foreach (PatchKeySpec spec in specs) if (!string.IsNullOrEmpty(spec.Key)) specKeys.Add(spec.Key);
                    if (removeKeys != null)
                        foreach (string key in removeKeys)
                            if (!string.IsNullOrEmpty(key) && !specKeys.Contains(key)) RemoveKey(key);
                    foreach (PatchKeySpec spec in specs)
                    {
                        if (spec == null || string.IsNullOrEmpty(spec.Key)) continue;
                        SetKey(spec);
                    }
                }
                // 自保：块外文本必须逐字符不变。
                string afterOutside = ManagedBlocks.Outside(raw.Lines, raw.Newlines, blockBegin, blockEnd);
                if (beforeOutside != afterOutside)
                {
                    raw = original;
                    error = "托管块外文本校验不一致，未写入。";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                raw = original;
                error = "写入托管块失败：" + ex.Message;
                return false;
            }
        }
    }
}
