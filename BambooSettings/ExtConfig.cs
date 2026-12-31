using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace BambooIME
{
    /// <summary>
    /// 扩展功能的共享配置：数据根目录下的 bamboo-ext.conf（UTF-8，一行一项 key=value）。
    /// 与服务端的 src\weasel\include\BambooExtConfig.h 对应：设置中心负责规范化与写入，
    /// 服务端在文件变化后自动重新读取。未知的键会原样保留，后续模块（AI 助手、快捷动作）
    /// 共用同一份文件。
    /// </summary>
    public sealed class ExtConfig
    {
        public const string FileName = "bamboo-ext.conf";
        public const string DefaultTrigger = "qq/";
        public const int DefaultMaxCodePoints = 500;
        public const int MinMaxCodePoints = 1;
        public const int MaxMaxCodePoints = 2000;

        private readonly Dictionary<string, string> _values =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _order = new List<string>();

        public static string ConfigPath
        {
            get { return Path.Combine(VoicePaths.Root, FileName); }
        }

        public static ExtConfig Load()
        {
            ExtConfig config = new ExtConfig();
            bool loaded = false;
            try
            {
                string path = ConfigPath;
                if (File.Exists(path))
                {
                    string text = File.ReadAllText(path, Encoding.UTF8);
                    if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
                    config.Parse(text);
                    loaded = true;
                }
            }
            catch
            {
                // 损坏或暂时读不到的文件按默认值处理，和缺省文件一致。
            }
            bool cleaned = loaded && config.RemoveReservedGlossaryTriggers();
            if (loaded && config.EnforceWenquxingExclusion()) cleaned = true;
            if (loaded && cleaned)
            {
                try { config.Save(); }
                catch
                {
                    // 只读或暂时写不了文件时保持内存里的清理结果，下次保存时再落盘。
                }
            }
            return config;
        }

        /// <summary>
        /// 清理旧配置里占用了保留开关快捷码 wy; 或 mj; 的触发码：退出码/剪贴板码删键回到默认，
        /// AI 模式的触发码按规范化后的模式表重写，快捷动作与输入回退直接删掉占用保留码的项。
        /// 返回是否改动了配置。
        /// </summary>
        private bool RemoveReservedGlossaryTriggers()
        {
            bool changed = false;

            string exitCode = Get("ai.exit_code");
            if (exitCode != null && IsGlossaryReservedTrigger(exitCode))
            {
                RemoveKeys("ai.exit_code");
                changed = true;
            }
            string clipCode = Get("ai.clip_code");
            if (clipCode != null && IsGlossaryReservedTrigger(clipCode))
            {
                RemoveKeys("ai.clip_code");
                changed = true;
            }

            bool reservedModeCode = false;
            foreach (string key in _order)
            {
                if (!key.StartsWith("ai.mode.", StringComparison.OrdinalIgnoreCase)) continue;
                if (!key.EndsWith(".code", StringComparison.OrdinalIgnoreCase)) continue;
                if (IsGlossaryReservedTrigger(Get(key) ?? "")) { reservedModeCode = true; break; }
            }
            if (reservedModeCode)
            {
                // 规范化会把占用的触发码回退到同 id 默认码或 id 前缀码；再整表写回，旧 wy; 不再留在文件里。
                List<AiModeConfig> modes = AiModes;
                AiModes = modes;
                changed = true;
            }

            string shortcuts = Get("actions.shortcuts");
            if (shortcuts != null)
            {
                List<string> kept = new List<string>();
                bool removed = false;
                char[] separators = new char[] { ' ', '\t', '\r', '\n' };
                foreach (string piece in shortcuts.Split(separators, StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = piece.IndexOf('=');
                    if (eq > 0 && eq + 1 < piece.Length &&
                        IsGlossaryReservedTrigger(piece.Substring(0, eq)))
                    {
                        removed = true;
                        continue;
                    }
                    kept.Add(piece);
                }
                if (removed)
                {
                    Set("actions.shortcuts", string.Join(" ", kept.ToArray()));
                    changed = true;
                }
            }

            string revert = Get("revert.triggers");
            if (revert != null)
            {
                List<string> kept = new List<string>();
                bool removed = false;
                foreach (string piece in revert.Split('|'))
                {
                    string trigger = piece.Trim();
                    if (trigger.Length == 0) continue;
                    if (IsGlossaryReservedTrigger(trigger)) { removed = true; continue; }
                    kept.Add(trigger);
                }
                if (removed)
                {
                    if (kept.Count == 0) RemoveKeys("revert.triggers");
                    else Set("revert.triggers", string.Join("|", kept.ToArray()));
                    changed = true;
                }
            }
            return changed;
        }

        /// <summary>
        /// 文曲星与外语学习互斥：配置里两者同时开启时保留文曲星，把外语学习写回关闭。
        /// 与 C++ 的 ExtConfig::Sanitize 保持一致（文曲星优先）。返回是否改动了配置。
        /// </summary>
        private bool EnforceWenquxingExclusion()
        {
            if (ParseBool(Get("wenquxing.enabled"), false) && ParseBool(Get("glossary.enabled"), false))
            {
                Set("glossary.enabled", "0");
                return true;
            }
            return false;
        }

        public void Save()
        {
            string path = ConfigPath;
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            EnforceWenquxingExclusion();
            StringBuilder sb = new StringBuilder();
            foreach (string key in _order)
            {
                string value;
                if (_values.TryGetValue(key, out value))
                    sb.Append(key).Append('=').Append(value).Append('\n');
            }
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null, true);
            else File.Move(tmp, path);
        }

        private void Parse(string text)
        {
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                string value = line.Substring(eq + 1).Trim();
                if (key.Length == 0) continue;
                if (!_values.ContainsKey(key)) _order.Add(key);
                _values[key] = value;
            }
        }

        private string Get(string key)
        {
            string value;
            return _values.TryGetValue(key, out value) ? value : null;
        }

        private void Set(string key, string value)
        {
            if (!_values.ContainsKey(key)) _order.Add(key);
            _values[key] = value ?? "";
        }

        private static bool ParseBool(string value, bool fallback)
        {
            if (value == null) return fallback;
            switch (value.Trim().ToLowerInvariant())
            {
                case "1": case "true": case "yes": case "on": return true;
                case "0": case "false": case "no": case "off": return false;
                default: return fallback;
            }
        }

        // ── 输入回退 ─────────────────────────────────────────────────
        public bool RevertEnabled
        {
            get { return ParseBool(Get("revert.enabled"), true); }
            set { Set("revert.enabled", value ? "1" : "0"); }
        }

        // ── 自定义短语（与 C++ BambooExtConfig.h phrase.enabled 对应）──
        public bool PhraseEnabled
        {
            get { return ParseBool(Get("phrase.enabled"), true); }
            set { Set("phrase.enabled", value ? "1" : "0"); }
        }

        public int RevertMaxCodePoints
        {
            get
            {
                int parsed;
                if (!int.TryParse(Get("revert.max_code_points"), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out parsed))
                    parsed = DefaultMaxCodePoints;
                if (parsed < MinMaxCodePoints) parsed = MinMaxCodePoints;
                if (parsed > MaxMaxCodePoints) parsed = MaxMaxCodePoints;
                return parsed;
            }
            set
            {
                int clamped = value;
                if (clamped < MinMaxCodePoints) clamped = MinMaxCodePoints;
                if (clamped > MaxMaxCodePoints) clamped = MaxMaxCodePoints;
                Set("revert.max_code_points", clamped.ToString(CultureInfo.InvariantCulture));
            }
        }

        public List<string> RevertTriggers
        {
            get { return ParseTriggers(Get("revert.triggers")); }
            set { Set("revert.triggers", string.Join("|", NormalizeTriggers(value))); }
        }

        // ── AI 助手 ─────────────────────────────────────────────────
        public const string DefaultAiBaseUrl = "https://api.deepseek.com/v1/chat/completions";
        public const string DefaultAiModel = "deepseek-flash";
        public const string DefaultAiCombo = "ctrl+;";
        public const string DefaultAiClipCombo = "ctrl+alt+;";
        public const string DefaultAiClipCode = "jt;";
        public const string DefaultAiExitCode = "tc;";
        public const string DefaultAiSendKey = "/";
        public const string DefaultAiSentenceMarks = "。？！!?";
        public const string DefaultAiSource = "auto";

        public bool AiEnabled
        {
            get { return ParseBool(Get("ai.enabled"), true); }
            set { Set("ai.enabled", value ? "1" : "0"); }
        }

        /// <summary>留空表示使用默认地址；保存前去掉首尾空白。</summary>
        public string AiBaseUrl
        {
            get
            {
                string v = (Get("ai.base_url") ?? "").Trim();
                return v.Length == 0 ? DefaultAiBaseUrl : v;
            }
            set { Set("ai.base_url", (value ?? "").Trim()); }
        }

        public string AiModel
        {
            get
            {
                string v = (Get("ai.model") ?? "").Trim();
                return v.Length == 0 ? DefaultAiModel : v;
            }
            set { Set("ai.model", (value ?? "").Trim()); }
        }

        /// <summary>原样存储的 API Key：空、明文或 dpapi:&lt;Base64(DPAPI)&gt;。</summary>
        public string AiApiKeyRaw
        {
            get { return Get("ai.api_key") ?? ""; }
            set { Set("ai.api_key", (value ?? "").Trim()); }
        }

        public double AiTemperature
        {
            get
            {
                double parsed;
                if (!double.TryParse(Get("ai.temperature"), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out parsed))
                    parsed = 0.7;
                if (double.IsNaN(parsed)) parsed = 0.7;
                if (parsed < 0.0) parsed = 0.0;
                if (parsed > 2.0) parsed = 2.0;
                return parsed;
            }
            set
            {
                double clamped = value;
                if (double.IsNaN(clamped)) clamped = 0.7;
                if (clamped < 0.0) clamped = 0.0;
                if (clamped > 2.0) clamped = 2.0;
                Set("ai.temperature", clamped.ToString("0.###", CultureInfo.InvariantCulture));
            }
        }

        private int GetAiInt(string key, int fallback, int min, int max)
        {
            int parsed;
            if (!int.TryParse(Get(key), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out parsed))
                parsed = fallback;
            if (parsed < min) parsed = min;
            if (parsed > max) parsed = max;
            return parsed;
        }

        private void SetAiInt(string key, int value, int min, int max)
        {
            int clamped = value < min ? min : (value > max ? max : value);
            Set(key, clamped.ToString(CultureInfo.InvariantCulture));
        }

        public int AiMaxTokens
        {
            get { return GetAiInt("ai.max_tokens", 1024, 1, 32768); }
            set { SetAiInt("ai.max_tokens", value, 1, 32768); }
        }

        public int AiTimeoutMs
        {
            get { return GetAiInt("ai.timeout_ms", 10000, 5000, 300000); }
            set { SetAiInt("ai.timeout_ms", value, 5000, 300000); }
        }

        public bool AiDoubleTapEnabled
        {
            get { return ParseBool(Get("ai.double_tap_enabled"), false); }
            set { Set("ai.double_tap_enabled", value ? "1" : "0"); }
        }

        public int AiDoubleTapMs
        {
            get { return GetAiInt("ai.double_tap_ms", 1000, 200, 3000); }
            set { SetAiInt("ai.double_tap_ms", value, 200, 3000); }
        }

        public bool AiComboEnabled
        {
            get { return ParseBool(Get("ai.combo_enabled"), true); }
            set { Set("ai.combo_enabled", value ? "1" : "0"); }
        }

        public string AiCombo
        {
            get
            {
                string v = NormalizeKeyCombo(Get("ai.combo"));
                return v.Length == 0 ? DefaultAiCombo : v;
            }
            set
            {
                string v = NormalizeKeyCombo(value);
                Set("ai.combo", v.Length == 0 ? DefaultAiCombo : v);
            }
        }

        public bool AiClipEnabled
        {
            get { return ParseBool(Get("ai.clip_enabled"), true); }
            set { Set("ai.clip_enabled", value ? "1" : "0"); }
        }

        public bool AiClipComboEnabled
        {
            get { return ParseBool(Get("ai.clip_combo_enabled"), true); }
            set { Set("ai.clip_combo_enabled", value ? "1" : "0"); }
        }

        public string AiClipCombo
        {
            get
            {
                string v = NormalizeKeyCombo(Get("ai.clip_combo"));
                return v.Length == 0 ? DefaultAiClipCombo : v;
            }
            set
            {
                string v = NormalizeKeyCombo(value);
                Set("ai.clip_combo", v.Length == 0 ? DefaultAiClipCombo : v);
            }
        }

        public string AiClipCode
        {
            get
            {
                string v = (Get("ai.clip_code") ?? "").Trim().ToLowerInvariant();
                return IsValidAiTrigger(v) ? v : DefaultAiClipCode;
            }
            set
            {
                string v = (value ?? "").Trim().ToLowerInvariant();
                Set("ai.clip_code", IsValidAiTrigger(v) ? v : DefaultAiClipCode);
            }
        }

        public string AiExitCode
        {
            get
            {
                string v = (Get("ai.exit_code") ?? "").Trim().ToLowerInvariant();
                return IsValidAiTrigger(v) ? v : DefaultAiExitCode;
            }
            set
            {
                string v = (value ?? "").Trim().ToLowerInvariant();
                Set("ai.exit_code", IsValidAiTrigger(v) ? v : DefaultAiExitCode);
            }
        }

        public bool AiFallbackDefault
        {
            get { return ParseBool(Get("ai.fallback_default"), true); }
            set { Set("ai.fallback_default", value ? "1" : "0"); }
        }

        public bool AiDiscardComposition
        {
            get { return ParseBool(Get("ai.discard_composition"), true); }
            set { Set("ai.discard_composition", value ? "1" : "0"); }
        }

        public bool AiSentenceOnly
        {
            get { return ParseBool(Get("ai.sentence_only"), true); }
            set { Set("ai.sentence_only", value ? "1" : "0"); }
        }

        public bool AiSendAfter
        {
            get { return ParseBool(Get("ai.send_after"), false); }
            set { Set("ai.send_after", value ? "1" : "0"); }
        }

        public string AiSource
        {
            get { return NormalizeAiSource(Get("ai.source")); }
            set { Set("ai.source", NormalizeAiSource(value)); }
        }

        public string AiSentenceMarks
        {
            get
            {
                string v = Get("ai.sentence_marks");
                return string.IsNullOrEmpty(v) ? DefaultAiSentenceMarks : v;
            }
            set
            {
                string v = value ?? "";
                Set("ai.sentence_marks", v.Length == 0 ? DefaultAiSentenceMarks : v);
            }
        }

        public string AiSendKey
        {
            get
            {
                string v = Get("ai.send_key");
                if (v != null && v.Length == 1 && v[0] >= 0x21 && v[0] <= 0x7e) return v;
                return DefaultAiSendKey;
            }
            set
            {
                string v = value ?? "";
                if (v.Length != 1 || v[0] < 0x21 || v[0] > 0x7e) v = DefaultAiSendKey;
                Set("ai.send_key", v);
            }
        }

        /// <summary>一个 AI 模式：稳定标识、显示名、触发码与系统提示词（与 C++ AiMode 对应）。</summary>
        public sealed class AiModeConfig
        {
            public string Id = "";
            public string Name = "";
            public string Code = "";
            public string Prompt = "";

            public AiModeConfig Clone()
            {
                return new AiModeConfig { Id = Id, Name = Name, Code = Code, Prompt = Prompt };
            }
        }

        public const string DefaultAiModeOrder = "default,eng,jp,polish,zh,proofread,expand,reply,chat";

        /// <summary>内置 9 个 AI 模式（与 C++ DefaultAiModes 逐字一致）。</summary>
        public static List<AiModeConfig> DefaultAiModes()
        {
            List<AiModeConfig> m = new List<AiModeConfig>();
            m.Add(new AiModeConfig
            {
                Id = "default", Name = "默认", Code = "ai;",
                Prompt = "你是中文输入助手。如果是问题就进行精准简短的回复，如果是诗词或名句就回复原文和作者等。只输出结果正文，不要解释、不要提问、不加引号。每一次接收到的内容，单独回复不要理会之前提交的内容。"
            });
            m.Add(new AiModeConfig
            {
                Id = "eng", Name = "英文翻译", Code = "eg;",
                Prompt = "Translate the user's Chinese text into natural, idiomatic English. Output only the translation, no explanations, no quotes."
            });
            m.Add(new AiModeConfig
            {
                Id = "jp", Name = "日文翻译", Code = "jp;",
                Prompt = "把用户的中文翻译成自然、地道的日语。只输出译文，不要解释，不要加引号。"
            });
            m.Add(new AiModeConfig
            {
                Id = "polish", Name = "润色", Code = "rs;",
                Prompt = "你是中文润色助手。把用户给你的文字改得更通顺自然，保留原意和语气，不增删信息。只输出改写后的正文，不要解释、不要加引号。"
            });
            m.Add(new AiModeConfig
            {
                Id = "zh", Name = "中文翻译", Code = "fy;",
                Prompt = "把用户给你的外文翻译成自然、通顺的简体中文。只输出译文，不要解释，不要加引号。"
            });
            m.Add(new AiModeConfig
            {
                Id = "proofread", Name = "校对", Code = "jd;",
                Prompt = "你是中文校对。只改错别字、标点和语病，尽量保留原句，不要改写风格。原文没有问题时原样输出。只输出校正后的正文，不要解释、不要列出改动。"
            });
            m.Add(new AiModeConfig
            {
                Id = "expand", Name = "扩写", Code = "kx;",
                Prompt = "把用户给你的文字扩写到原来的两倍左右，可以补充合理的细节和过渡，但不要编造事实、不要改变原意。只输出扩写后的正文，不要解释、不要加引号。"
            });
            m.Add(new AiModeConfig
            {
                Id = "reply", Name = "回复", Code = "hf;",
                Prompt = "用户会给你别人说过的一段话。结合上文写一条得体的回复，语气按原话的场合来定，简短直接，不要客套堆砌。只输出回复正文，不要解释、不要加引号。"
            });
            m.Add(new AiModeConfig
            {
                Id = "chat", Name = "聊天", Code = "lt;",
                Prompt = "你是一个专业贴心的聊天机器人，根据用户给你发的内容进行彼此对聊。不管用户给你发什么都要进行回复，哪怕是你无法理解的或者太发散的和上文无关的，你都要能延伸话题。将对话愉快的延续下去。本模式下尽量读取上文，结合上文综合思考后回复。"
            });
            return m;
        }

        /// <summary>模式标识：1–24 个小写 ascii 字母、数字、下划线或短横线（与 C++ AiIsValidModeId 一致）。</summary>
        public static bool IsValidAiModeId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 24) return false;
            foreach (char c in id)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-';
                if (!ok) return false;
            }
            return true;
        }

        /// <summary>
        /// 与 C++ NormalizeAiModes 一致：裁剪、小写标识、丢弃无效或重复标识；
        /// 名称留空用标识；触发码无效时按内置同 id 的码、再用前两个字符 + ';' 兜底；
        /// 提示词留空时用内置同 id 的提示词、再用「默认」提示词；全部无效回到内置 9 项。
        /// </summary>
        private static string OneLineText(string value)
        {
            // 配置文件一行一项 key=value，文本中的换行（用户粘贴进提示词框）按空格折成一行。
            return (value ?? "").Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        public static List<AiModeConfig> NormalizeAiModes(IEnumerable<AiModeConfig> modes)
        {
            List<AiModeConfig> defs = DefaultAiModes();
            List<AiModeConfig> outp = new List<AiModeConfig>();
            if (modes != null)
            {
                foreach (AiModeConfig raw in modes)
                {
                    if (raw == null) continue;
                    AiModeConfig n = new AiModeConfig
                    {
                        Id = (raw.Id ?? "").Trim().ToLowerInvariant(),
                        Name = OneLineText(raw.Name),
                        Code = (raw.Code ?? "").Trim(),
                        Prompt = OneLineText(raw.Prompt)
                    };
                    if (!IsValidAiModeId(n.Id)) continue;
                    bool dup = false;
                    foreach (AiModeConfig o in outp) if (o.Id == n.Id) dup = true;
                    if (dup) continue;
                    if (n.Name.Length == 0) n.Name = n.Id;
                    if (!IsValidAiTrigger(n.Code))
                    {
                        n.Code = "";
                        foreach (AiModeConfig d in defs) if (d.Id == n.Id) n.Code = d.Code;
                        if (!IsValidAiTrigger(n.Code)) n.Code = (n.Id.Length >= 2 ? n.Id.Substring(0, 2) : n.Id) + ";";
                        if (!IsValidAiTrigger(n.Code)) continue;
                    }
                    if (n.Prompt.Length == 0)
                    {
                        foreach (AiModeConfig d in defs) if (d.Id == n.Id) n.Prompt = d.Prompt;
                        if (n.Prompt.Length == 0) n.Prompt = defs[0].Prompt;
                    }
                    outp.Add(n);
                }
            }
            if (outp.Count == 0) return defs;
            return outp;
        }

        private void RemoveKeys(string prefix)
        {
            List<string> remove = new List<string>();
            foreach (string key in _order)
                if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) remove.Add(key);
            foreach (string key in remove) { _order.Remove(key); _values.Remove(key); }
        }

        /// <summary>删除某一节的全部键（如 "ai."、"revert."、"actions."），用于恢复本页默认设置。</summary>
        public void RemoveSection(string prefix)
        {
            if (string.IsNullOrEmpty(prefix)) return;
            RemoveKeys(prefix);
        }

        /// <summary>
        /// AI 模式表（与 C++ ParseExtConfig 的 ai.mode.* / ai.mode_order 一致）。
        /// 只要文件里出现过任意 ai.mode.&lt;id&gt;.&lt;字段&gt;，整个模式表就以文件为准（不再混入内置）；
        /// ai.mode_order 只决定文件里已有模式的顺序。写入时按当前顺序展开成三行/模式。
        /// </summary>
        public List<AiModeConfig> AiModes
        {
            get
            {
                List<AiModeConfig> raw = new List<AiModeConfig>();
                bool fromFile = false;
                foreach (string key in _order)
                {
                    if (!key.StartsWith("ai.mode.", StringComparison.OrdinalIgnoreCase)) continue;
                    string rest = key.Substring(8);
                    int dot = rest.LastIndexOf('.');
                    if (dot <= 0) continue;
                    string id = rest.Substring(0, dot);
                    string field = rest.Substring(dot + 1);
                    if (id.Length == 0) continue;
                    fromFile = true;
                    AiModeConfig target = null;
                    foreach (AiModeConfig m in raw) if (m.Id == id) { target = m; break; }
                    if (target == null) { target = new AiModeConfig { Id = id }; raw.Add(target); }
                    string value = Get(key) ?? "";
                    if (field == "name") target.Name = value;
                    else if (field == "code") target.Code = value;
                    else if (field == "prompt") target.Prompt = value;
                }
                if (!fromFile) return DefaultAiModes();
                string order = Get("ai.mode_order") ?? "";
                if (order.Length > 0)
                {
                    List<AiModeConfig> ordered = new List<AiModeConfig>();
                    bool[] used = new bool[raw.Count];
                    foreach (string part in order.Split(','))
                    {
                        string id = part.Trim();
                        for (int i = 0; i < raw.Count; i++)
                        {
                            if (!used[i] && raw[i].Id == id) { ordered.Add(raw[i]); used[i] = true; break; }
                        }
                    }
                    for (int i = 0; i < raw.Count; i++) if (!used[i]) ordered.Add(raw[i]);
                    raw = ordered;
                }
                return NormalizeAiModes(raw);
            }
            set
            {
                List<AiModeConfig> modes = NormalizeAiModes(value);
                RemoveKeys("ai.mode.");
                List<string> ids = new List<string>();
                foreach (AiModeConfig m in modes) ids.Add(m.Id);
                Set("ai.mode_order", string.Join(",", ids.ToArray()));
                foreach (AiModeConfig m in modes)
                {
                    Set("ai.mode." + m.Id + ".name", m.Name);
                    Set("ai.mode." + m.Id + ".code", m.Code);
                    Set("ai.mode." + m.Id + ".prompt", m.Prompt);
                }
            }
        }

        /// <summary>AI 模式触发码：2–24 个可打印 ASCII 字符（大小写不敏感，统一小写）。</summary>
        public static bool IsValidAiTrigger(string code)
        {
            if (string.IsNullOrEmpty(code)) return false;
            if (code.Length < 2 || code.Length > 24) return false;
            if (IsGlossaryReservedTrigger(code)) return false;
            foreach (char c in code)
                if (c < 0x21 || c > 0x7e) return false;
            return true;
        }

        /// <summary>解析组合键："ctrl+;"、"ctrl+alt+;" 等；至少一个修饰键 + 一个可打印 ASCII 主键。</summary>
        public static bool TryParseKeyCombo(string text, out bool ctrl, out bool alt,
            out bool shift, out bool win, out char key)
        {
            ctrl = alt = shift = win = false;
            key = '\0';
            if (string.IsNullOrEmpty(text)) return false;
            string[] parts = text.Trim().Split('+');
            if (parts.Length < 2) return false;
            for (int i = 0; i < parts.Length; i++) parts[i] = parts[i].Trim();
            string last = parts[parts.Length - 1];
            if (last.Length != 1 || last[0] < 0x21 || last[0] > 0x7e) return false;
            key = char.ToLowerInvariant(last[0]);
            for (int i = 0; i + 1 < parts.Length; i++)
            {
                switch (parts[i].ToLowerInvariant())
                {
                    case "ctrl": case "control": ctrl = true; break;
                    case "alt": alt = true; break;
                    case "shift": shift = true; break;
                    case "win": case "super": case "meta": win = true; break;
                    default: return false;
                }
            }
            return ctrl || alt || shift || win;
        }

        /// <summary>规范化组合键写法（ctrl+alt+x → ctrl+alt+x，字母小写）；无效返回空串。</summary>
        public static string NormalizeKeyCombo(string text)
        {
            bool ctrl, alt, shift, win; char key;
            if (!TryParseKeyCombo(text, out ctrl, out alt, out shift, out win, out key))
                return "";
            List<string> parts = new List<string>();
            if (ctrl) parts.Add("ctrl");
            if (alt) parts.Add("alt");
            if (shift) parts.Add("shift");
            if (win) parts.Add("win");
            parts.Add(key.ToString());
            return string.Join("+", parts.ToArray());
        }

        /// <summary>"auto" | "composition" | "committed"（其它值回到 auto）。</summary>
        public static string NormalizeAiSource(string value)
        {
            string v = (value ?? "").Trim().ToLowerInvariant();
            if (v == "composition" || v == "committed") return v;
            return DefaultAiSource;
        }

        /// <summary>把中文全角标点转成对应的英文半角符号（与 C++ BambooTriggerText.h 一致），其余字符原样返回。</summary>
        public static char AsciiPunctuationForTrigger(char c)
        {
            switch (c)
            {
                case '\uFF0C': return ',';
                case '\u3002': case '\uFF0E': return '.';
                case '\uFF1B': return ';';
                case '\uFF1A': return ':';
                case '\uFF1F': return '?';
                case '\uFF01': return '!';
                case '\u3001': case '\uFF0F': return '/';
                case '\u201C': case '\u201D': return '"';
                case '\u2018': case '\u2019': return '\'';
                case '\uFF08': return '(';
                case '\uFF09': return ')';
                case '\u3010': case '\u300C': case '\u300E': case '\uFF3B': return '[';
                case '\u3011': case '\u300D': case '\u300F': case '\uFF3D': return ']';
                case '\u300A': case '\uFF1C': return '<';
                case '\u300B': case '\uFF1E': return '>';
                case '\uFF5B': return '{';
                case '\uFF5D': return '}';
                case '\u2014': case '\u2013': case '\uFF0D': return '-';
                case '\uFF5E': return '~';
                case '\u2026': return '^';
                case '\u00B7': return '`';
                case '\uFF04': return '$';
                case '\uFF05': return '%';
                case '\uFF06': return '&';
                case '\uFF0A': return '*';
                case '\uFF0B': return '+';
                case '\uFF20': return '@';
                case '\uFF03': return '#';
                case '\uFF1D': return '=';
                default: return c;
            }
        }

        /// <summary>把触发码里的中文全角标点规范成英文半角（用户常写「aa，」这种触发码）。</summary>
        public static string NormalizeTriggerText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            StringBuilder sb = new StringBuilder(text.Length);
            foreach (char c in text) sb.Append(AsciiPunctuationForTrigger(c));
            return sb.ToString();
        }

        /// <summary>外语学习开关的保留快捷码（与 C++ BambooTriggerText.h 的 kGlossaryToggleCode 一致）。</summary>
        public const string GlossaryToggleCode = "wy;";

        /// <summary>文曲星开关的保留快捷码（与 C++ BambooTriggerText.h 的 kWenquxingToggleCode 一致）。</summary>
        public const string WenquxingToggleCode = "mj;";

        /// <summary>触发码经全角标点归一化、ASCII 小写后是否正好是保留的开关快捷码 wy; 或 mj;。</summary>
        public static bool IsReservedToggleTrigger(string trigger)
        {
            if (string.IsNullOrEmpty(trigger)) return false;
            string normalized = NormalizeTriggerText(trigger).Trim().ToLowerInvariant();
            return normalized == GlossaryToggleCode || normalized == WenquxingToggleCode;
        }

        /// <summary>旧名保留，语义同 IsReservedToggleTrigger（同时覆盖 wy; 与 mj;）。</summary>
        public static bool IsGlossaryReservedTrigger(string trigger)
        {
            return IsReservedToggleTrigger(trigger);
        }

        /// <summary>触发码：2–24 个可打印 ASCII 字符，不含 | # =；中文全角标点先转成英文半角，统一小写。</summary>
        public static bool IsValidTrigger(string trigger)
        {
            if (string.IsNullOrEmpty(trigger)) return false;
            string normalized = NormalizeTriggerText(trigger);
            if (normalized.Length < 2 || normalized.Length > 24) return false;
            if (IsGlossaryReservedTrigger(normalized)) return false;
            foreach (char c in normalized)
            {
                if (c < 0x21 || c > 0x7e) return false;
                if (c == '|' || c == '#' || c == '=') return false;
            }
            return true;
        }

        /// <summary>把配置里的 revert.triggers（| 分隔）解析为规范化列表。</summary>
        public static List<string> ParseTriggers(string value)
        {
            List<string> raw = new List<string>();
            if (!string.IsNullOrEmpty(value)) raw.AddRange(value.Split('|'));
            return NormalizeTriggers(raw);
        }

        /// <summary>把设置页输入（空格或 | 分隔）拆分为规范化触发码。</summary>
        public static List<string> SplitTriggerInput(string text)
        {
            return NormalizeTriggers(TokenizeTriggerInput(text));
        }

        /// <summary>把设置页输入按空白或 | 拆成原始片段（不校验、不转小写），供界面报告无效触发码。</summary>
        public static List<string> TokenizeTriggerInput(string text)
        {
            List<string> raw = new List<string>();
            if (!string.IsNullOrEmpty(text))
            {
                StringBuilder token = new StringBuilder();
                foreach (char c in text)
                {
                    if (c == '|' || char.IsWhiteSpace(c))
                    {
                        if (token.Length > 0) { raw.Add(token.ToString()); token.Length = 0; }
                    }
                    else token.Append(c);
                }
                if (token.Length > 0) raw.Add(token.ToString());
            }
            return raw;
        }

        /// <summary>去空白、转小写、校验、去重；全部无效时回到默认的 qq/。</summary>
        public static List<string> NormalizeTriggers(IEnumerable<string> triggers)
        {
            List<string> clean = new List<string>();
            if (triggers != null)
            {
                foreach (string item in triggers)
                {
                    string t = NormalizeTriggerText((item ?? "").Trim()).ToLowerInvariant();
                    if (!IsValidTrigger(t)) continue;
                    if (!clean.Contains(t)) clean.Add(t);
                }
            }
            if (clean.Count == 0) clean.Add(DefaultTrigger);
            return clean;
        }

        // ── 快捷动作 ─────────────────────────────────────────────────
        public const string DefaultActionsSearchUrl = "https://www.baidu.com/s?wd=%s";
        public const string DefaultActionsSymbols =
            "\uFF0C\u3002\uFF01\uFF1F\uFF1B\uFF1A\u3001,.!?;:" +
            "\\\\\"" +
            "\u201C\u201D\u2018\u2019\u2026\u2014\uFF5E\u300C\u300D\u300E\u300F" +
            "\u3010\u3011\u300A\u300B\u3008\u3009\uFF08\uFF09()\uFF3B\uFF3D[]" +
            "\uFF5B\uFF5D{}<>+*/\\|&^%$#@~`\u00B7\u00B0\u00B1\u00D7\u00F7";
        public const int DefaultActionsKeyGapMs = 30;
        public const int MinActionsKeyGapMs = 0;
        public const int MaxActionsKeyGapMs = 500;
        public const int DefaultActionsMaxCodePoints = 500;
        public const int MinActionsMaxCodePoints = 1;
        public const int MaxActionsMaxCodePoints = 2000;

        /// <summary>内置的 26 项快捷动作（与 BambooActions.h 的 DefaultShortcutTable 对应）。</summary>
        public static readonly string[] DefaultActionShortcuts = new string[]
        {
            "z;=ctrl+z", "y;=ctrl+y", "a;=ctrl+a", "c;=ctrl+c", "v;=ctrl+v",
            "xx;=ctrl+x", "s;=up", "x;=down", "g;=end", "t;=home",
            "w;=ctrl+shift+left", "b;=ctrl+backspace", "r;=ctrl+delete",
            "h;=ctrl+home", "e;=ctrl+end", "d;=delete", "kk;=ctrl+shift+k",
            "aa;=ctrl+a-ctrl+c", "dd;=ctrl+shift+backspace",
            "ww;=ctrl+shift+left-ctrl+c", "hh;=shift+home-ctrl+c",
            "tt;=ctrl+shift+home-ctrl+c", "gg;=ctrl+shift+end-ctrl+c",
            "ss;=shift+home", "ff;=@to-symbol", "f;=@search",
        };

        public static string DefaultActionShortcutsText
        {
            get { return string.Join("\n", DefaultActionShortcuts); }
        }

        public bool ActionsEnabled
        {
            get { return ParseBool(Get("actions.enabled"), false); }
            set { Set("actions.enabled", value ? "1" : "0"); }
        }

        public bool ActionsDefaults
        {
            get { return ParseBool(Get("actions.defaults"), true); }
            set { Set("actions.defaults", value ? "1" : "0"); }
        }

        public string ActionsShortcuts
        {
            get { return Get("actions.shortcuts") ?? ""; }
            set
            {
                // 配置文件是一行一个 key=value；多行输入折成空格分隔（服务端按空白分词）。
                string v = value ?? "";
                StringBuilder sb = new StringBuilder();
                bool pendingSpace = false;
                foreach (char c in v)
                {
                    if (char.IsWhiteSpace(c)) { if (sb.Length > 0) pendingSpace = true; continue; }
                    if (pendingSpace) { sb.Append(' '); pendingSpace = false; }
                    sb.Append(c);
                }
                Set("actions.shortcuts", sb.ToString());
            }
        }

        private int GetActionsInt(string key, int fallback, int min, int max)
        {
            int parsed;
            if (!int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                parsed = fallback;
            if (parsed < min) parsed = min;
            if (parsed > max) parsed = max;
            return parsed;
        }

        private void SetActionsInt(string key, int value, int min, int max)
        {
            if (value < min) value = min;
            if (value > max) value = max;
            Set(key, value.ToString(CultureInfo.InvariantCulture));
        }

        public int ActionsKeyGapMs
        {
            get { return GetActionsInt("actions.key_gap_ms", DefaultActionsKeyGapMs, MinActionsKeyGapMs, MaxActionsKeyGapMs); }
            set { SetActionsInt("actions.key_gap_ms", value, MinActionsKeyGapMs, MaxActionsKeyGapMs); }
        }

        public string ActionsSearchUrl
        {
            get
            {
                string v = Get("actions.search_url");
                return string.IsNullOrEmpty(v) ? DefaultActionsSearchUrl : v;
            }
            set { Set("actions.search_url", (value ?? "").Trim()); }
        }

        public string ActionsSymbols
        {
            get
            {
                string v = Get("actions.symbols");
                if (string.IsNullOrEmpty(v)) return DefaultActionsSymbols;
                return UnescapeActionSymbols(v);
            }
            set { Set("actions.symbols", EscapeActionSymbols(value ?? "")); }
        }

        public int ActionsMaxCodePoints
        {
            get { return GetActionsInt("actions.max_code_points", DefaultActionsMaxCodePoints, MinActionsMaxCodePoints, MaxActionsMaxCodePoints); }
            set { SetActionsInt("actions.max_code_points", value, MinActionsMaxCodePoints, MaxActionsMaxCodePoints); }
        }

        /// <summary>把符号表写成配置文件里的一行（换行写成 \n，制表符 \t，反斜杠 \\）。</summary>
        public static string EscapeActionSymbols(string text)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in text ?? "")
            {
                if (c == '\\') sb.Append("\\\\");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\t') sb.Append("\\t");
                else sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>与 BambooActions.h 的 UnescapeActionSymbols 一致。</summary>
        public static string UnescapeActionSymbols(string text)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\\' && i + 1 < text.Length)
                {
                    char n = text[i + 1];
                    if (n == 'n') { sb.Append('\n'); i++; continue; }
                    if (n == 't') { sb.Append('\t'); i++; continue; }
                    if (n == '\\') { sb.Append('\\'); i++; continue; }
                }
                sb.Append(text[i]);
            }
            return sb.ToString();
        }

        // ── 外语学习（glossary）──────────────────────────────────────
        // 键名、范围和 C++ BambooGlossary.h 的 GlossaryConfig 保持一致。
        public const string DefaultGlossaryLanguage = "en";
        public const int DefaultGlossaryDisplayMode = 1;
        public const int DefaultGlossaryMaxRows = 6;
        public const int DefaultGlossaryScanCount = 6;
        public const int DefaultGlossarySenseCount = 2;
        public const int DefaultGlossaryMaxChars = 60;
        public const int DefaultGlossaryFontSize = 10;
        public const int DefaultGlossaryMinWidth = 360;
        public const int DefaultGlossaryMaxWidth = 760;

        public bool GlossaryEnabled
        {
            get { return ParseBool(Get("glossary.enabled"), false); }
            set
            {
                Set("glossary.enabled", value ? "1" : "0");
                if (value) Set("wenquxing.enabled", "0");
            }
        }

        public string GlossaryLanguage
        {
            get
            {
                string v = (Get("glossary.language") ?? "").Trim().ToLowerInvariant();
                return v == "ja" ? "ja" : DefaultGlossaryLanguage;
            }
            set { Set("glossary.language", (value ?? "").Trim().ToLowerInvariant() == "ja" ? "ja" : "en"); }
        }

        /// <summary>0 = 始终显示候选项，1 = 只显示命中的词条（默认）。</summary>
        public int GlossaryDisplayMode
        {
            get { return GetAiInt("glossary.display_mode", DefaultGlossaryDisplayMode, 0, 1); }
            set { SetAiInt("glossary.display_mode", value, 0, 1); }
        }

        public int GlossaryMaxRows
        {
            get { return GetAiInt("glossary.max_rows", DefaultGlossaryMaxRows, 1, 6); }
            set { SetAiInt("glossary.max_rows", value, 1, 6); }
        }

        /// <summary>查词时最多检查的高亮候选数；至少等于显示行数。</summary>
        public int GlossaryScanCount
        {
            get
            {
                int v = GetAiInt("glossary.scan_count", DefaultGlossaryScanCount, 1, 16);
                return v < GlossaryMaxRows ? GlossaryMaxRows : v;
            }
            set
            {
                int low = GlossaryMaxRows;
                SetAiInt("glossary.scan_count", value < low ? low : value, low, 16);
            }
        }

        public int GlossarySenseCount
        {
            get { return GetAiInt("glossary.sense_count", DefaultGlossarySenseCount, 1, 8); }
            set { SetAiInt("glossary.sense_count", value, 1, 8); }
        }

        public int GlossaryMaxChars
        {
            get { return GetAiInt("glossary.max_chars", DefaultGlossaryMaxChars, 12, 200); }
            set { SetAiInt("glossary.max_chars", value, 12, 200); }
        }

        public bool GlossaryShowPos
        {
            get { return ParseBool(Get("glossary.show_pos"), true); }
            set { Set("glossary.show_pos", value ? "1" : "0"); }
        }

        public bool GlossaryShowStyle
        {
            get { return ParseBool(Get("glossary.show_style"), true); }
            set { Set("glossary.show_style", value ? "1" : "0"); }
        }

        public bool GlossaryShowDomain
        {
            get { return ParseBool(Get("glossary.show_domain"), false); }
            set { Set("glossary.show_domain", value ? "1" : "0"); }
        }

        public bool GlossaryShowCl
        {
            get { return ParseBool(Get("glossary.show_cl"), true); }
            set { Set("glossary.show_cl", value ? "1" : "0"); }
        }

        public int GlossaryFontSize
        {
            get { return GetAiInt("glossary.font_size", DefaultGlossaryFontSize, 10, 24); }
            set { SetAiInt("glossary.font_size", value, 10, 24); }
        }

        public int GlossaryMinWidth
        {
            get { return GetAiInt("glossary.min_width", DefaultGlossaryMinWidth, 220, 1200); }
            set { SetAiInt("glossary.min_width", value, 220, 1200); }
        }

        public int GlossaryMaxWidth
        {
            get
            {
                int low = GlossaryMinWidth;
                return GetAiInt("glossary.max_width",
                    DefaultGlossaryMaxWidth < low ? low : DefaultGlossaryMaxWidth, low, 1600);
            }
            set
            {
                int low = GlossaryMinWidth;
                SetAiInt("glossary.max_width", value < low ? low : value, low, 1600);
            }
        }

        /// <summary>空串表示跟随皮肤；否则为 #RRGGBB。</summary>
        public string GlossaryBackground
        {
            get
            {
                string v = (Get("glossary.background") ?? "").Trim();
                return IsValidGlossaryBackground(v) ? v.ToUpperInvariant() : "";
            }
            set
            {
                string v = (value ?? "").Trim();
                Set("glossary.background", IsValidGlossaryBackground(v) ? v.ToUpperInvariant() : "");
            }
        }

        /// <summary>默认 false：点一个词就上屏并结束本次组合；true：保留候选继续点。</summary>
        public bool GlossaryContinuous
        {
            get { return ParseBool(Get("glossary.continuous"), false); }
            set { Set("glossary.continuous", value ? "1" : "0"); }
        }

        public static bool IsValidGlossaryBackground(string value)
        {
            if (value == null || value.Length != 7 || value[0] != '#') return false;
            for (int i = 1; i < value.Length; i++)
            {
                char c = value[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                    return false;
            }
            return true;
        }

        // ── 文曲星（wenquxing）──────────────────────────────────────
        // 键名、范围和 C++ BambooWenquxing.h 的 WenquxingConfig 保持一致。
        public const string DefaultWenquxingEnabledPacks = "mingju,songci1000,tangshi1000";
        public const int DefaultWenquxingMaxRows = 6;
        public const int DefaultWenquxingMaxChars = 40;
        public const int DefaultWenquxingMinTitleLen = 2;
        public const int DefaultWenquxingMinSegLen = 4;
        public const int DefaultWenquxingFontSize = 12;
        public const int DefaultWenquxingMinWidth = 360;
        public const int DefaultWenquxingMaxWidth = 760;
        public const int MaxWenquxingPacks = 64;
        public const int MaxWenquxingPackIdLength = 48;

        /// <summary>把逗号分隔的词包 id 规范化为小写、去重、只保留 [a-z0-9_-]（1–48 字符），用逗号连接。</summary>
        public static string NormalizeWenquxingPacks(string value)
        {
            List<string> kept = new List<string>();
            if (!string.IsNullOrEmpty(value))
            {
                foreach (string raw in value.Split(','))
                {
                    string id = raw.Trim().ToLowerInvariant();
                    if (id.Length == 0 || id.Length > MaxWenquxingPackIdLength) continue;
                    bool ok = true;
                    foreach (char c in id)
                    {
                        if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-'))
                        {
                            ok = false;
                            break;
                        }
                    }
                    if (!ok || kept.Contains(id)) continue;
                    kept.Add(id);
                    if (kept.Count >= MaxWenquxingPacks) break;
                }
            }
            return string.Join(",", kept.ToArray());
        }

        public bool WenquxingEnabled
        {
            get { return ParseBool(Get("wenquxing.enabled"), false); }
            set
            {
                Set("wenquxing.enabled", value ? "1" : "0");
                if (value) Set("glossary.enabled", "0");
            }
        }

        public string WenquxingEnabledPacks
        {
            get { return NormalizeWenquxingPacks(Get("wenquxing.enabled_packs") ?? DefaultWenquxingEnabledPacks); }
            set { Set("wenquxing.enabled_packs", NormalizeWenquxingPacks(value)); }
        }

        public int WenquxingMaxRows
        {
            get { return GetAiInt("wenquxing.max_rows", DefaultWenquxingMaxRows, 1, 6); }
            set { SetAiInt("wenquxing.max_rows", value, 1, 6); }
        }

        public int WenquxingMaxChars
        {
            get { return GetAiInt("wenquxing.max_chars", DefaultWenquxingMaxChars, 4, 100); }
            set { SetAiInt("wenquxing.max_chars", value, 4, 100); }
        }

        public int WenquxingMinTitleLen
        {
            get { return GetAiInt("wenquxing.min_title_len", DefaultWenquxingMinTitleLen, 1, 8); }
            set { SetAiInt("wenquxing.min_title_len", value, 1, 8); }
        }

        public int WenquxingMinSegLen
        {
            get { return GetAiInt("wenquxing.min_seg_len", DefaultWenquxingMinSegLen, 1, 8); }
            set { SetAiInt("wenquxing.min_seg_len", value, 1, 8); }
        }

        public int WenquxingFontSize
        {
            get { return GetAiInt("wenquxing.font_size", DefaultWenquxingFontSize, 10, 24); }
            set { SetAiInt("wenquxing.font_size", value, 10, 24); }
        }

        public int WenquxingMinWidth
        {
            get { return GetAiInt("wenquxing.min_width", DefaultWenquxingMinWidth, 220, 1200); }
            set { SetAiInt("wenquxing.min_width", value, 220, 1200); }
        }

        public int WenquxingMaxWidth
        {
            get
            {
                int low = WenquxingMinWidth;
                return GetAiInt("wenquxing.max_width",
                    DefaultWenquxingMaxWidth < low ? low : DefaultWenquxingMaxWidth, low, 1600);
            }
            set
            {
                int low = WenquxingMinWidth;
                SetAiInt("wenquxing.max_width", value < low ? low : value, low, 1600);
            }
        }

        /// <summary>空串表示跟随皮肤；否则为 #RRGGBB。</summary>
        public string WenquxingBackground
        {
            get
            {
                string v = (Get("wenquxing.background") ?? "").Trim();
                return IsValidGlossaryBackground(v) ? v.ToUpperInvariant() : "";
            }
            set
            {
                string v = (value ?? "").Trim();
                Set("wenquxing.background", IsValidGlossaryBackground(v) ? v.ToUpperInvariant() : "");
            }
        }

        /// <summary>默认 false：点一个词条就上屏并结束本次组合；true：保留候选继续点。</summary>
        public bool WenquxingContinuous
        {
            get { return ParseBool(Get("wenquxing.continuous"), false); }
            set { Set("wenquxing.continuous", value ? "1" : "0"); }
        }

        public bool WenquxingShowSource
        {
            get { return ParseBool(Get("wenquxing.show_source"), true); }
            set { Set("wenquxing.show_source", value ? "1" : "0"); }
        }
    }
}
