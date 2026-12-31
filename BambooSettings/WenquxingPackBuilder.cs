using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace BambooIME
{
    /// <summary>由 .txt 生成的文曲星词包内容与统计；字段对应 BWX1 词包头部。</summary>
    public sealed class WenquxingBuildResult
    {
        public byte[] Bytes = new byte[0];
        public string Title = "";
        public int Entries;
        public int Keys;
        public int Records;
        public int Contents;
        public int ArenaBytes;
    }

    /// <summary>
    /// 文曲星词包编译器：把 my_tips 格式的 .txt 文本编译为 BWX1 .bwx 二进制包。
    /// 词条解析、记录去重、FNV-1a 哈希表与二进制布局与 Android 仓库 tools/wenquxing_pack.py 的 build 子命令一致。
    /// 文本先做编码识别与换行归一化：带 BOM 的 UTF-8 / UTF-16 按 BOM 解码，其余先按严格 UTF-8 解码，失败后再按 GB18030 解码。
    /// </summary>
    public static class WenquxingPackBuilder
    {
        public const int FormatVersion = 1;
        public const int HeaderSize = 48;
        public const int MaxTitleBytes = 65535;
        private const int MaxRecordId = 0x3FFFFFFF;
        private const int RecKey = 1;
        private const int RecSeg = 2;
        private const int RecFull = 3;
        private const int MinKeyLen = 2;
        private const int MinContentLen = 4;
        private const int MinContentLenNoKeyNoSep = 2;
        private const int MinSegLen = 4;
        private const string Punct = "，。？！；：、,.?!;:|｜";
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        /// <summary>读取 .txt 源文件并编译；title 为写入词包头部的标题（文件名为空时写入空标题）。</summary>
        public static WenquxingBuildResult BuildFile(string sourcePath, string title)
        {
            string path = sourcePath ?? "";
            byte[] raw;
            try
            {
                raw = File.ReadAllBytes(path);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("无法读取文本文件：" + ex.Message, ex);
            }
            return BuildBytes(raw, title);
        }

        /// <summary>按源文件原始字节编译。</summary>
        public static WenquxingBuildResult BuildBytes(byte[] raw, string title)
        {
            return BuildText(DecodeSource(raw), title);
        }

        /// <summary>按已解码文本编译；标题必须能在 UTF-8 下放入 u16 长度字段。</summary>
        public static WenquxingBuildResult BuildText(string text, string title)
        {
            Builder builder = new Builder();
            return builder.Compile(NormalizeNewlines(text), title ?? "");
        }

        /// <summary>识别文本编码并解码：UTF-8（可带 BOM）、UTF-16 LE/BE（带 BOM）或 GB18030；换行归一化为 \n。</summary>
        public static string DecodeSource(byte[] raw)
        {
            if (raw == null) raw = new byte[0];
            string text;
            if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
            {
                text = new UTF8Encoding(false, false).GetString(raw, 3, raw.Length - 3);
            }
            else if (raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE)
            {
                text = Encoding.Unicode.GetString(raw, 2, raw.Length - 2);
            }
            else if (raw.Length >= 2 && raw[0] == 0xFE && raw[1] == 0xFF)
            {
                text = Encoding.BigEndianUnicode.GetString(raw, 2, raw.Length - 2);
            }
            else
            {
                text = null;
                try
                {
                    text = new UTF8Encoding(false, true).GetString(raw);
                }
                catch (DecoderFallbackException)
                {
                }
                if (text == null)
                {
                    try
                    {
                        Encoding gb = Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                        text = gb.GetString(raw);
                    }
                    catch (Exception)
                    {
                        throw new InvalidOperationException("无法识别文本编码：文件不是有效的 UTF-8 或 GB18030 文本，请另存为 UTF-8 后再试。");
                    }
                }
            }
            return NormalizeNewlines(text);
        }

        /// <summary>把 \r\n 与单独的 \r 统一为 \n，与文本模式读取的通用换行转换一致。</summary>
        public static string NormalizeNewlines(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (text.IndexOf('\r') < 0) return text;
            return text.Replace("\r\n", "\n").Replace('\r', '\n');
        }

        private sealed class Builder
        {
            private struct Rec : IEquatable<Rec>
            {
                public int Type;
                public string Commit;

                public bool Equals(Rec other)
                {
                    return Type == other.Type && string.Equals(Commit ?? "", other.Commit ?? "", StringComparison.Ordinal);
                }

                public override bool Equals(object obj)
                {
                    return obj is Rec && Equals((Rec)obj);
                }

                public override int GetHashCode()
                {
                    return (Type * 397) ^ (Commit == null ? 0 : StringComparer.Ordinal.GetHashCode(Commit));
                }
            }

            private sealed class Bucket
            {
                public readonly List<Rec> Recs = new List<Rec>();
                public readonly HashSet<Rec> Seen = new HashSet<Rec>();
            }

            private struct ArenaRef
            {
                public int Off;
                public int Len;
            }

            private struct KeyRow
            {
                public int Off;
                public int Len;
                public int RecCount;
                public int RecStart;
            }

            private readonly Dictionary<string, Bucket> _buckets = new Dictionary<string, Bucket>(StringComparer.Ordinal);
            private readonly List<string> _keyOrder = new List<string>();
            private readonly MemoryStream _arena = new MemoryStream();
            private readonly Dictionary<string, ArenaRef> _arenaIndex = new Dictionary<string, ArenaRef>(StringComparer.Ordinal);
            private readonly Dictionary<string, int> _contents = new Dictionary<string, int>(StringComparer.Ordinal);
            private readonly List<ArenaRef> _contentRows = new List<ArenaRef>();
            private readonly List<KeyRow> _keyRows = new List<KeyRow>();
            private readonly List<uint> _recRows = new List<uint>();
            private int _entries;

            public WenquxingBuildResult Compile(string text, string title)
            {
                Parse(text);
                return Write(title);
            }

            /// <summary>按 my_tips 的 content:gmatch("([^=\n]+)=%s*%{([^}]*)}") 规则扫描 key= {value}。</summary>
            private void Parse(string text)
            {
                int pos = 0;
                int n = text.Length;
                while (true)
                {
                    int eq = text.IndexOf('=', pos);
                    if (eq < 0) break;
                    int start = eq;
                    while (start > pos && text[start - 1] != '=' && text[start - 1] != '\n') start--;
                    string key = PythonStrip(text.Substring(start, eq - start));
                    int rest = eq + 1;
                    while (rest < n && (text[rest] == ' ' || text[rest] == '\t' || text[rest] == '\r' || text[rest] == '\n')) rest++;
                    if (rest < n && text[rest] == '{')
                    {
                        int close = text.IndexOf('}', rest + 1);
                        if (close > 0)
                        {
                            string value = text.Substring(rest + 1, close - rest - 1);
                            if (key.Length > 0) Process(key, value);
                            pos = close + 1;
                            continue;
                        }
                    }
                    pos = eq + 1;
                }
            }

            private void Process(string key, string value)
            {
                _entries++;
                if (CodePointLength(key) < MinKeyLen) return;
                string full = RemoveWhitespace(value);
                bool plainBlock = value.IndexOf(key, StringComparison.Ordinal) < 0 && !HasSeparator(value);
                int floor = plainBlock ? MinContentLenNoKeyNoSep : MinContentLen;
                if (CodePointLength(full) < floor) return;

                Add(key, RecKey, value);
                if (full.Length > 0) Add(full, RecFull, key);
                List<string> segs = ExtractSentences(value);
                for (int i = 0; i < segs.Count; i++)
                {
                    string seg = segs[i];
                    if (seg.Length > 0 && !string.Equals(seg, key, StringComparison.Ordinal) && CodePointLength(seg) >= MinSegLen)
                        Add(seg, RecSeg, value);
                }
            }

            private void Add(string key, int type, string commit)
            {
                Bucket bucket;
                if (!_buckets.TryGetValue(key, out bucket))
                {
                    bucket = new Bucket();
                    _buckets[key] = bucket;
                    _keyOrder.Add(key);
                }
                Rec rec = new Rec { Type = type, Commit = commit };
                if (bucket.Seen.Add(rec)) bucket.Recs.Add(rec);
            }

            private ArenaRef Put(string s)
            {
                ArenaRef hit;
                if (_arenaIndex.TryGetValue(s, out hit)) return hit;
                byte[] raw = Utf8NoBom.GetBytes(s);
                int off = checked((int)_arena.Length);
                _arena.Write(raw, 0, raw.Length);
                hit = new ArenaRef { Off = off, Len = raw.Length };
                _arenaIndex[s] = hit;
                return hit;
            }

            private WenquxingBuildResult Write(string title)
            {
                int keyCount = _keyOrder.Count;
                if (keyCount == 0)
                    throw new InvalidOperationException("文本中没有可用的词条。词条格式为「词条名=」后跟花括号包住的正文；词条名至少 2 个字符，正文至少 4 个字符（不含标点与空白的纯文本短词条至少 2 个字符）。");
                if (keyCount > MaxRecordId) throw new InvalidOperationException("词条数量超过 BWX1 格式上限。");
                byte[] titleRaw = Utf8NoBom.GetBytes(title);
                if (titleRaw.Length > MaxTitleBytes)
                    throw new InvalidOperationException("词包名称过长：文件名按 UTF-8 编码后不能超过 65535 字节，请缩短文件名。");
                int titleLen = 0;
                if (titleRaw.Length > 0)
                {
                    ArenaRef tr = Put(title);
                    titleLen = tr.Len;
                }

                Dictionary<string, int> keyIndex = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < keyCount; i++) keyIndex[_keyOrder[i]] = i;

                for (int kid = 0; kid < keyCount; kid++)
                {
                    string key = _keyOrder[kid];
                    ArenaRef k = Put(key);
                    if (k.Len > 65535) throw new InvalidOperationException("词条「" + Shorten(key) + "」过长，BWX1 格式无法保存超过 65535 字节的词条。");
                    Bucket bucket = _buckets[key];
                    if (bucket.Recs.Count > 65535) throw new InvalidOperationException("词条「" + Shorten(key) + "」的命中记录数超过 BWX1 格式上限。");
                    int recStart = _recRows.Count;
                    for (int i = 0; i < bucket.Recs.Count; i++)
                    {
                        Rec r = bucket.Recs[i];
                        int cid;
                        if (r.Type == RecFull)
                        {
                            if (!keyIndex.TryGetValue(r.Commit ?? "", out cid) || cid > MaxRecordId)
                                throw new InvalidOperationException("词包索引内部错误：全文记录找不到对应词条。");
                        }
                        else
                        {
                            if (!_contents.TryGetValue(r.Commit ?? "", out cid))
                            {
                                cid = _contentRows.Count;
                                if (cid > MaxRecordId) throw new InvalidOperationException("词条内容数量超过 BWX1 格式上限。");
                                _contents[r.Commit ?? ""] = cid;
                                _contentRows.Add(Put(r.Commit ?? ""));
                            }
                        }
                        _recRows.Add(((uint)r.Type << 30) | (uint)cid);
                    }
                    _keyRows.Add(new KeyRow { Off = k.Off, Len = k.Len, RecCount = bucket.Recs.Count, RecStart = recStart });
                }

                int hashCap = Math.Max(8, NextPow2(Math.Max(1, (int)(keyCount * 1.5))));
                int mask = hashCap - 1;
                uint[] table = new uint[hashCap];
                for (int kid = 0; kid < keyCount; kid++)
                {
                    byte[] raw = Utf8NoBom.GetBytes(_keyOrder[kid]);
                    int slot = (int)(Fnv1a32(raw) & (uint)mask);
                    while (table[slot] != 0) slot = (slot + 1) & mask;
                    table[slot] = (uint)(kid + 1);
                }

                int arenaLen = checked((int)_arena.Length);
                ulong offHash = HeaderSize;
                ulong offKeys = offHash + (ulong)hashCap * 4;
                ulong offRecs = offKeys + (ulong)_keyRows.Count * 12;
                ulong offContents = offRecs + (ulong)_recRows.Count * 4;
                ulong offArena = offContents + (ulong)_contentRows.Count * 8;
                ulong total = offArena + (ulong)arenaLen;
                if (total > 0xFFFFFFFFUL) throw new InvalidOperationException("生成的词包超过 4 GB，超过 BWX1 格式上限。");

                byte[] bytes;
                using (MemoryStream ms = new MemoryStream((int)total))
                using (BinaryWriter w = new BinaryWriter(ms))
                {
                    w.Write((byte)'B'); w.Write((byte)'W'); w.Write((byte)'X'); w.Write((byte)'1');
                    w.Write((ushort)FormatVersion);
                    w.Write((ushort)titleLen);
                    w.Write((uint)_keyRows.Count);
                    w.Write((uint)_recRows.Count);
                    w.Write((uint)_contentRows.Count);
                    w.Write((uint)arenaLen);
                    w.Write((uint)hashCap);
                    w.Write((uint)offHash);
                    w.Write((uint)offKeys);
                    w.Write((uint)offRecs);
                    w.Write((uint)offContents);
                    w.Write((uint)offArena);
                    for (int i = 0; i < table.Length; i++) w.Write(table[i]);
                    for (int i = 0; i < _keyRows.Count; i++)
                    {
                        KeyRow r = _keyRows[i];
                        w.Write((uint)r.Off);
                        w.Write((ushort)r.Len);
                        w.Write((ushort)r.RecCount);
                        w.Write((uint)r.RecStart);
                    }
                    for (int i = 0; i < _recRows.Count; i++) w.Write(_recRows[i]);
                    for (int i = 0; i < _contentRows.Count; i++)
                    {
                        w.Write((uint)_contentRows[i].Off);
                        w.Write((uint)_contentRows[i].Len);
                    }
                    w.Write(_arena.GetBuffer(), 0, arenaLen);
                    w.Flush();
                    bytes = ms.ToArray();
                }

                WenquxingBuildResult result = new WenquxingBuildResult();
                result.Bytes = bytes;
                result.Title = title;
                result.Entries = _entries;
                result.Keys = _keyRows.Count;
                result.Records = _recRows.Count;
                result.Contents = _contentRows.Count;
                result.ArenaBytes = arenaLen;
                return result;
            }
        }

        private static uint Fnv1a32(byte[] data)
        {
            unchecked
            {
                uint h = 0x811C9DC5u;
                for (int i = 0; i < data.Length; i++) h = (h ^ data[i]) * 0x01000193u;
                return h;
            }
        }

        private static int NextPow2(int n)
        {
            int cap = 1;
            while (cap < n) cap <<= 1;
            return cap;
        }

        private static string Shorten(string s)
        {
            if (s.Length <= 24) return s;
            return s.Substring(0, 24) + "…";
        }

        /// <summary>Unicode 码点个数（与 Python len(str) 对齐）；UTF-16 代理对按 1 个字符计。</summary>
        private static int CodePointLength(string s)
        {
            int n = 0;
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) i++;
                n++;
            }
            return n;
        }

        /// <summary>去掉 U+3000 与所有码点不大于 0x20 的字符。</summary>
        private static string RemoveWhitespace(string s)
        {
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch == '\u3000' || ch <= ' ') continue;
                sb.Append(ch);
            }
            return sb.ToString();
        }

        private static bool HasSeparator(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (IsPunct(ch) || ch == '\u3000' || ch <= ' ') return true;
            }
            return false;
        }

        private static bool IsPunct(char ch)
        {
            return Punct.IndexOf(ch) >= 0;
        }

        private static List<string> ExtractSentences(string text)
        {
            List<string> output = new List<string>();
            StringBuilder buf = new StringBuilder();
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (IsPunct(ch) || ch == '\u3000' || ch <= ' ')
                {
                    if (buf.Length > 0)
                    {
                        output.Add(buf.ToString());
                        buf.Length = 0;
                    }
                }
                else buf.Append(ch);
            }
            if (buf.Length > 0) output.Add(buf.ToString());
            return output;
        }

        private static bool IsPythonSpace(char c)
        {
            return char.IsWhiteSpace(c) || (c >= '\u001c' && c <= '\u001f');
        }

        /// <summary>与 Python str.strip() 的空白定义对齐（含 \x1c–\x1f 控制字符）。</summary>
        private static string PythonStrip(string s)
        {
            int a = 0;
            int b = s.Length;
            while (a < b && IsPythonSpace(s[a])) a++;
            while (b > a && IsPythonSpace(s[b - 1])) b--;
            return (a == 0 && b == s.Length) ? s : s.Substring(a, b - a);
        }
    }
}
