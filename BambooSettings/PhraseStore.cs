using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace BambooIME
{
    public sealed class PhraseEntry
    {
        public string Text { get; set; }
        public string Code { get; set; }
        public int Weight { get; set; }

        public PhraseEntry() { }

        public PhraseEntry(string text, string code, int weight)
        {
            Text = text;
            Code = code;
            Weight = weight;
        }
    }

    /// <summary>
    /// 自定义短语的持久层。文件位于数据根 phrases\custom_phrase.tsv，独立于任何
    /// Rime 方案；格式、检索顺序与 Android PhraseStore.kt 保持一致。
    /// </summary>
    public static class PhraseStore
    {
        public const int PrefixMinChars = 2;
        public const int PrefixLimit = 9;
        public const int PrefixGatherCap = 2000;
        public const int MinWeight = 0;
        public const int MaxWeight = 9999;
        public const string FileHeader =
            "# 自定义短语：内容<TAB>编码[<TAB>权重]，权重越大越靠前；空行和 # 开头的行忽略\n";

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static string DirectoryPath
        {
            get { return Path.Combine(VoicePaths.Root, "phrases"); }
        }

        public static string FilePath
        {
            get { return Path.Combine(DirectoryPath, "custom_phrase.tsv"); }
        }

        /// <summary>把编码规范成小写并去掉全部空白，与 Android normalizeCode 相同。</summary>
        public static string NormalizeCode(string code)
        {
            if (string.IsNullOrEmpty(code)) return "";
            StringBuilder sb = new StringBuilder(code.Length);
            foreach (char ch in code.Trim().ToLowerInvariant())
                if (!char.IsWhiteSpace(ch)) sb.Append(ch);
            return sb.ToString();
        }

        public static int ClampWeight(int weight)
        {
            if (weight < MinWeight) return MinWeight;
            if (weight > MaxWeight) return MaxWeight;
            return weight;
        }

        public static List<PhraseEntry> Parse(string text)
        {
            List<PhraseEntry> result = new List<PhraseEntry>();
            if (string.IsNullOrEmpty(text)) return result;
            if (text[0] == '\uFEFF') text = text.Substring(1);
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            foreach (string raw in lines)
            {
                string line = raw.TrimEnd('\r', '\n');
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (line.TrimStart().StartsWith("#", StringComparison.Ordinal)) continue;
                string[] parts = line.Split('\t', '\uFF1A');
                if (parts.Length < 2) continue;
                string phrase = parts[0].Trim();
                string code = NormalizeCode(parts[1]);
                if (phrase.Length == 0 || code.Length == 0) continue;
                int weight = 0;
                if (parts.Length >= 3)
                {
                    int parsed;
                    if (int.TryParse(parts[2].Trim(), NumberStyles.Integer,
                                     CultureInfo.InvariantCulture, out parsed))
                        weight = parsed;
                }
                result.Add(new PhraseEntry(phrase, code, ClampWeight(weight)));
            }
            return result;
        }

        /// <summary>导出标准 TSV：每行 LF 结尾，权重为 0 时省略第三列，不写表头。</summary>
        public static string Serialize(IEnumerable<PhraseEntry> entries)
        {
            StringBuilder sb = new StringBuilder();
            if (entries != null)
            {
                foreach (PhraseEntry entry in entries)
                {
                    if (entry == null) continue;
                    string phrase = (entry.Text ?? "").Trim();
                    string code = NormalizeCode(entry.Code);
                    if (phrase.Length == 0 || code.Length == 0) continue;
                    sb.Append(phrase).Append('\t').Append(code);
                    int weight = ClampWeight(entry.Weight);
                    if (weight != 0) sb.Append('\t').Append(weight.ToString(CultureInfo.InvariantCulture));
                    sb.Append('\n');
                }
            }
            return sb.ToString();
        }

        public static List<PhraseEntry> Dedupe(IEnumerable<PhraseEntry> entries)
        {
            Dictionary<string, PhraseEntry> seen = new Dictionary<string, PhraseEntry>(StringComparer.Ordinal);
            List<string> order = new List<string>();
            if (entries != null)
            {
                foreach (PhraseEntry entry in entries)
                {
                    if (entry == null) continue;
                    string phrase = (entry.Text ?? "").Trim();
                    string code = NormalizeCode(entry.Code);
                    if (phrase.Length == 0 || code.Length == 0) continue;
                    string key = phrase + "\0" + code;
                    PhraseEntry previous;
                    if (seen.TryGetValue(key, out previous))
                    {
                        int weight = ClampWeight(entry.Weight);
                        if (weight > previous.Weight) previous.Weight = weight;
                    }
                    else
                    {
                        PhraseEntry clean = new PhraseEntry(phrase, code, ClampWeight(entry.Weight));
                        seen[key] = clean;
                        order.Add(key);
                    }
                }
            }
            return order.Select(key => seen[key]).ToList();
        }

        public static List<PhraseEntry> Load()
        {
            try
            {
                EnsureSeeded();
                return Parse(File.ReadAllText(FilePath, Encoding.UTF8));
            }
            catch
            {
                return new List<PhraseEntry>();
            }
        }

        /// <summary>首次访问时在数据根写一份仅有说明的 LF 文件；之后永不覆盖。</summary>
        public static void EnsureSeeded()
        {
            if (File.Exists(FilePath)) return;
            Directory.CreateDirectory(DirectoryPath);
            File.WriteAllText(FilePath, FileHeader, Utf8NoBom);
        }

        public static void Save(IEnumerable<PhraseEntry> entries)
        {
            List<PhraseEntry> clean = Dedupe(entries);
            Directory.CreateDirectory(DirectoryPath);
            // WriteAllText 写入 UTF-8 无 BOM；Serialize 固定使用 LF，不依赖 Environment.NewLine。
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, Serialize(clean), Utf8NoBom);
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null, true);
            else File.Move(tmp, FilePath);
        }

        public static void ExportTo(string path)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, Serialize(Load()), Utf8NoBom);
            if (File.Exists(path)) File.Replace(tmp, path, null, true);
            else File.Move(tmp, path);
        }

        public static List<PhraseEntry> Lookup(string code)
        {
            string key = NormalizeCode(code);
            if (key.Length == 0) return new List<PhraseEntry>();
            return Load().Where(entry => entry.Code == key)
                         .OrderByDescending(entry => entry.Weight)
                         .ToList();
        }

        public static List<PhraseEntry> LookupPrefix(string input, int limit = PrefixLimit)
        {
            string key = NormalizeCode(input);
            if (key.Length < PrefixMinChars) return new List<PhraseEntry>();
            return Load().Select((entry, index) => new { entry, index })
                         .Where(x => x.entry.Code.StartsWith(key, StringComparison.Ordinal))
                         .OrderBy(x => x.entry.Code, StringComparer.Ordinal)
                         .ThenBy(x => x.index)
                         .Take(PrefixGatherCap)
                         .OrderByDescending(x => x.entry.Code == key)
                         .ThenByDescending(x => x.entry.Weight)
                         .ThenBy(x => x.entry.Code.Length)
                         .ThenBy(x => x.index)
                         .Take(limit)
                         .Select(x => x.entry)
                         .ToList();
        }

        public static bool Add(string text, string code, int weight)
        {
            string phrase = (text ?? "").Trim();
            string normalized = NormalizeCode(code);
            if (phrase.Length == 0 || normalized.Length == 0) return false;
            int clamped = ClampWeight(weight);
            List<PhraseEntry> entries = Load();
            int hit = entries.FindIndex(entry => entry.Text == phrase && entry.Code == normalized);
            if (hit >= 0)
            {
                if (clamped > entries[hit].Weight) entries[hit].Weight = clamped;
            }
            else
            {
                entries.Add(new PhraseEntry(phrase, normalized, clamped));
            }
            Save(entries);
            return hit < 0;
        }

        public static bool UpdateAt(int index, PhraseEntry entry)
        {
            List<PhraseEntry> entries = Load();
            if (index < 0 || index >= entries.Count || entry == null) return false;
            string phrase = (entry.Text ?? "").Trim();
            string normalized = NormalizeCode(entry.Code);
            if (phrase.Length == 0 || normalized.Length == 0) return false;
            entries[index] = new PhraseEntry(phrase, normalized, ClampWeight(entry.Weight));
            Save(entries);
            return true;
        }

        public static PhraseEntry RemoveAt(int index)
        {
            List<PhraseEntry> entries = Load();
            if (index < 0 || index >= entries.Count) return null;
            PhraseEntry removed = entries[index];
            entries.RemoveAt(index);
            Save(entries);
            return removed;
        }

        public static void ReplaceAll(IEnumerable<PhraseEntry> entries)
        {
            Save(entries);
        }

        public static void RemoveAll()
        {
            Save(new List<PhraseEntry>());
        }

        /// <summary>导入合并：同内容+编码取较大权重，其余追加；返回 { 新增, 更新 }。</summary>
        public static int[] Merge(IEnumerable<PhraseEntry> imported)
        {
            List<PhraseEntry> entries = Load();
            int added = 0, updated = 0;
            if (imported != null)
            {
                foreach (PhraseEntry entry in imported)
                {
                    if (entry == null) continue;
                    string phrase = (entry.Text ?? "").Trim();
                    string normalized = NormalizeCode(entry.Code);
                    if (phrase.Length == 0 || normalized.Length == 0) continue;
                    int weight = ClampWeight(entry.Weight);
                    int hit = entries.FindIndex(e => e.Text == phrase && e.Code == normalized);
                    if (hit >= 0)
                    {
                        if (weight > entries[hit].Weight)
                        {
                            entries[hit].Weight = weight;
                            updated++;
                        }
                    }
                    else
                    {
                        entries.Add(new PhraseEntry(phrase, normalized, weight));
                        added++;
                    }
                }
            }
            if (added > 0 || updated > 0) Save(entries);
            return new[] { added, updated };
        }
    }
}
