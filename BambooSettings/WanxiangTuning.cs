using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace BambooIME
{
    /// <summary>万象拼音 PC 端设置：translator 开关与 speller/algebra 中的模糊音引用。</summary>
    public sealed class WanxiangTuningState
    {
        public bool EnableUserDict;
        public bool ContextualSuggestions;
        public bool EnableCompletion;
        public bool HasUserDict;
        public bool HasContextual;
        public bool HasCompletion;
        public List<string> Fuzzy = new List<string>();
        public List<string> EncodingNodes = new List<string>();
    }

    public static class WanxiangTuning
    {
        public static readonly string[] FuzzyNames = new string[]
        {
            "模糊音_nl", "模糊音_ry", "模糊音_hf", "模糊音_rl", "模糊音_kg",
            "模糊音_en_eng", "模糊音_in_ing", "模糊音_c_ch", "模糊音_z_zh", "模糊音_s_sh"
        };

        public static readonly string[] FuzzyLabels = new string[]
        {
            "n / l", "r / y", "f / h", "r / l", "k / g",
            "en / eng", "in / ing", "c / ch", "z / zh", "s / sh"
        };

        public static bool IsKnownFuzzy(string name)
        {
            return name != null && Array.IndexOf(FuzzyNames, name) >= 0;
        }

        public static List<string> OrderedFuzzy(IEnumerable<string> names)
        {
            List<string> result = new List<string>();
            foreach (string known in FuzzyNames)
                foreach (string name in names)
                    if (name == known && !result.Contains(name)) { result.Add(name); break; }
            return result;
        }

        /// <summary>读取 schema 默认值，再用 custom 托管块里的显式设置覆盖；供页面展示。块外用户区不读。</summary>
        public static WanxiangTuningState Read(string profileDir, string schemaId)
        {
            WanxiangTuningState state = new WanxiangTuningState();
            try { ParseSchema(YamlStore.ReadAllLines(Path.Combine(profileDir, schemaId + ".schema.yaml")), state); }
            catch { }
            try
            {
                string file = Path.Combine(profileDir, schemaId + ".custom.yaml");
                if (File.Exists(file))
                {
                    RawYaml raw = RawYaml.Parse(File.ReadAllText(file));
                    List<string> inner = ManagedBlocks.InnerLines(raw.Lines, ManagedBlocks.TuningBeginMarker, ManagedBlocks.TuningEndMarker);
                    if (inner != null) ParseCustom(inner, state);
                }
            }
            catch { }
            return state;
        }

        /// <summary>读取给定的托管块内部行（不含标记行）里已经显式写入的设置；供编码向导重写托管块时保留原设置。</summary>
        public static WanxiangTuningState FromCustomLines(IList<string> lines)
        {
            WanxiangTuningState state = new WanxiangTuningState();
            ParseCustom(lines, state);
            return state;
        }

        /// <summary>
        /// 写入 custom 补丁并先备份；保留当前编码与辅助码引用，把所选模糊音放到编码引用之前。
        /// 调用方负责随后执行 WeaselDeployer.exe /deploy。
        /// </summary>
        public static bool Save(string profileDir, string schemaId, WanxiangTuningState wanted, out string backup, out string error)
        {
            backup = null;
            error = null;
            if (wanted == null) { error = "没有可保存的设置。"; return false; }
            if (!YamlStore.SchemaExists(profileDir, schemaId))
            {
                error = "找不到 " + schemaId + ".schema.yaml，无法写入万象设置。";
                return false;
            }
            foreach (string f in wanted.Fuzzy)
                if (!IsKnownFuzzy(f)) { error = "未知的模糊音预设：" + f; return false; }
            WanxiangTuningState current = Read(profileDir, schemaId);
            if (current.EncodingNodes.Count == 0)
            {
                error = "无法读取 " + schemaId + ".schema.yaml 的 speller/algebra；为避免覆盖编码，补丁未写入。";
                return false;
            }
            string file = Path.Combine(profileDir, schemaId + ".custom.yaml");
            try
            {
                if (File.Exists(file))
                {
                    string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                    backup = file + ".bak-" + stamp;
                    int suffix = 2;
                    while (File.Exists(backup)) backup = file + ".bak-" + stamp + "-" + suffix++;
                    File.Copy(file, backup, false);
                }
            }
            catch (Exception ex) { backup = null; error = "备份 " + file + " 失败：" + ex.Message; return false; }
            if (backup != null)
            {
                try { DataRetention.PruneCustomPatchBackups(profileDir); } catch { }
            }

            WanxiangTuningState next = new WanxiangTuningState();
            next.EnableUserDict = wanted.EnableUserDict;
            next.ContextualSuggestions = wanted.ContextualSuggestions;
            next.EnableCompletion = wanted.EnableCompletion;
            next.HasUserDict = true;
            next.HasContextual = true;
            next.HasCompletion = true;
            next.Fuzzy = OrderedFuzzy(wanted.Fuzzy);
            string writeError;
            string written = WanxiangPatch.WriteManagedBlockForTuning(profileDir, schemaId, current.EncodingNodes, next, out writeError);
            if (written == null) { error = writeError; return false; }
            return true;
        }

        private static void ParseSchema(IList<string> lines, WanxiangTuningState state)
        {
            int start = YamlStore.FindTopLevelKey(lines, "translator");
            if (start >= 0)
            {
                int end = YamlStore.SectionEnd(lines, start, YamlStore.Indent(lines[start]));
                for (int i = start + 1; i < end; i++)
                {
                    if (string.IsNullOrWhiteSpace(lines[i]) || lines[i].TrimStart().StartsWith("#")) continue;
                    Match m = Regex.Match(lines[i], @"^[ \t]+(enable_user_dict|contextual_suggestions|enable_completion)\s*:\s*(.*)$");
                    if (m.Success) ApplySwitch(state, m.Groups[1].Value, ParseBool(m.Groups[2].Value), false);
                }
            }
            List<string> nodes = ParseSchemaAlgebra(lines);
            if (nodes != null) ApplyAlgebra(state, nodes);
        }

        private static void ParseCustom(IList<string> lines, WanxiangTuningState state)
        {
            foreach (string raw in lines)
            {
                if (string.IsNullOrWhiteSpace(raw) || raw.TrimStart().StartsWith("#")) continue;
                Match m = Regex.Match(raw, @"^[ \t]+translator/(enable_user_dict|contextual_suggestions|enable_completion)\s*:\s*(.*)$");
                if (m.Success)
                {
                    bool? value = ParseBool(m.Groups[2].Value);
                    if (value.HasValue) ApplySwitch(state, m.Groups[1].Value, value.Value, true);
                }
            }
            List<string> nodes = ParseCustomAlgebra(lines);
            if (nodes != null) ApplyAlgebra(state, nodes);
        }

        private static void ApplySwitch(WanxiangTuningState state, string key, bool? value, bool isExplicit)
        {
            if (!value.HasValue) return;
            if (key == "enable_user_dict") { state.EnableUserDict = value.Value; state.HasUserDict = isExplicit; }
            else if (key == "contextual_suggestions") { state.ContextualSuggestions = value.Value; state.HasContextual = isExplicit; }
            else if (key == "enable_completion") { state.EnableCompletion = value.Value; state.HasCompletion = isExplicit; }
        }

        private static void ApplyAlgebra(WanxiangTuningState state, List<string> nodes)
        {
            state.EncodingNodes = new List<string>();
            List<string> fuzzy = new List<string>();
            foreach (string node in nodes)
            {
                string name = FuzzyName(node);
                if (name != null) { if (!fuzzy.Contains(name)) fuzzy.Add(name); }
                else if (!state.EncodingNodes.Contains(node)) state.EncodingNodes.Add(node);
            }
            state.Fuzzy = OrderedFuzzy(fuzzy);
        }

        private static string FuzzyName(string node)
        {
            Match m = Regex.Match(node ?? "", @"^wanxiang_algebra:/(模糊音_[a-z_]+)$");
            if (!m.Success) return null;
            string name = m.Groups[1].Value;
            return IsKnownFuzzy(name) ? name : null;
        }

        private static bool? ParseBool(string raw)
        {
            string value = Regex.Replace(raw ?? "", @"\s+#.*$", "").Trim().Trim('"', '\'').ToLowerInvariant();
            if (value == "true" || value == "yes" || value == "on" || value == "1") return true;
            if (value == "false" || value == "no" || value == "off" || value == "0") return false;
            return null;
        }

        private static string StripComment(string value)
        {
            bool single = false, dbl = false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '\'' && !dbl) single = !single;
                else if (c == '"' && !single) dbl = !dbl;
                else if (c == '#' && !single && !dbl) return value.Substring(0, i).Trim();
            }
            return value.Trim();
        }

        private static List<string> ReadListItems(IList<string> lines, int start, int end, int keyIndent)
        {
            List<string> items = new List<string>();
            for (int i = start + 1; i < end; i++)
            {
                if (YamlStore.Indent(lines[i]) <= keyIndent) break;
                Match m = Regex.Match(lines[i], @"^[ \t]*-\s*(.+?)\s*$");
                if (!m.Success) continue;
                string value = StripComment(m.Groups[1].Value);
                if (value.Length >= 2 && ((value[0] == '"' && value[value.Length - 1] == '"') || (value[0] == '\'' && value[value.Length - 1] == '\'')))
                    value = value.Substring(1, value.Length - 2);
                if (value.Length > 0) items.Add(value);
            }
            return items;
        }

        private static List<string> ParseSchemaAlgebra(IList<string> lines)
        {
            int start = YamlStore.FindTopLevelKey(lines, "speller");
            if (start < 0) return null;
            int end = YamlStore.SectionEnd(lines, start, YamlStore.Indent(lines[start]));
            for (int i = start + 1; i < end; i++)
            {
                if (!Regex.IsMatch(lines[i], @"^[ \t]+algebra\s*:\s*(#.*)?$")) continue;
                int indent = YamlStore.Indent(lines[i]);
                return ReadListItems(lines, i, YamlStore.SectionEnd(lines, i, indent), indent);
            }
            return null;
        }

        private static List<string> ParseCustomAlgebra(IList<string> lines)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                if (!Regex.IsMatch(lines[i], @"^[ \t]+speller/algebra\s*:\s*(#.*)?$")) continue;
                int indent = YamlStore.Indent(lines[i]);
                return ReadListItems(lines, i, YamlStore.SectionEnd(lines, i, indent), indent);
            }
            return null;
        }
    }
}
