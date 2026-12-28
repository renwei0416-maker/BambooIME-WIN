using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace BambooIME
{
    /// <summary>
    /// 打字练习的配置契约（纯逻辑，不依赖 WinForms；与 C++ include/BambooPractice.h 保持一致）。
    /// 文件：数据根目录下的 practice.ini（并非某个方案目录），UTF-8 无 BOM、LF：
    ///   [practice]
    ///   enabled=0
    ///   mode=dp
    ///   scheme=flypy
    ///   aux_variant=flypy
    ///   show_hint=0
    ///   order=freq
    /// 设置页与练习面板（WeaselServer）读写同一个文件；练习面板重新显示时会重新读取。
    /// </summary>
    public sealed class PracticeConfig
    {
        public const string FileName = "practice.ini";
        public const string Section = "practice";
        public const string ModeDp = "dp";
        public const string ModeAux = "aux";
        public const string OrderFreq = "freq";
        public const string OrderRandom = "random";

        public static readonly string[] DpOrder = { "flypy", "zrm", "sogou", "mspy", "znabc", "ziguang", "gbpy", "sdpy" };
        public static readonly string[] AuxOrder = { "flypy", "zrm", "wx", "shouyou", "shyplus", "tiger", "moqi", "wubi", "hanxin" };

        public static readonly string[] DpNames = { "小鹤双拼", "自然码", "搜狗双拼", "微软双拼", "智能ABC", "紫光双拼", "国标双拼", "首道双拼" };
        public static readonly string[] AuxNames = { "小鹤辅助", "自然码辅助", "万象辅助", "首右辅助", "首右增强辅助", "虎码首末辅助", "墨奇辅助", "五笔前两码", "汉心辅助" };
        public static readonly bool[] DpVerified = { true, true, false, false, false, false, false, false };

        public bool Enabled;
        public string Mode = ModeDp;
        public string Scheme = "flypy";
        public string AuxVariant = "flypy";
        public bool ShowHint;
        public string Order = OrderFreq;

        public bool AuxMode { get { return Mode == ModeAux; } }

        public PracticeConfig Clone()
        {
            return new PracticeConfig
            {
                Enabled = Enabled, Mode = Mode, Scheme = Scheme, AuxVariant = AuxVariant,
                ShowHint = ShowHint, Order = Order
            };
        }

        public static PracticeConfig Defaults()
        {
            PracticeConfig cfg = new PracticeConfig();
            cfg.Normalize();
            return cfg;
        }

        public static string PathForRoot(string root)
        {
            if (string.IsNullOrEmpty(root)) return FileName;
            return Path.Combine(root, FileName);
        }

        public static string SchemeLabel(int index)
        {
            if (index < 0 || index >= DpOrder.Length) index = 0;
            string name = DpNames[index];
            return DpVerified[index] ? name : name + "（未校验）";
        }

        public static string AuxLabel(int index)
        {
            if (index < 0 || index >= AuxOrder.Length) index = 0;
            return AuxNames[index];
        }

        public static int SchemeIndexOf(string id)
        {
            int i = Array.IndexOf(DpOrder, id ?? "");
            return i < 0 ? 0 : i;
        }

        public static int AuxIndexOf(string id)
        {
            int i = Array.IndexOf(AuxOrder, id ?? "");
            return i < 0 ? 0 : i;
        }

        /// <summary>把未知枚举值回落到 Android 默认（dp / flypy / flypy / freq）。</summary>
        public void Normalize()
        {
            if (Mode != ModeDp && Mode != ModeAux) Mode = ModeDp;
            if (Array.IndexOf(DpOrder, Scheme ?? "") < 0) Scheme = "flypy";
            if (Array.IndexOf(AuxOrder, AuxVariant ?? "") < 0) AuxVariant = "flypy";
            if (Order != OrderFreq && Order != OrderRandom) Order = OrderFreq;
        }

        private static string Clean(string value)
        {
            return (value ?? "").Trim();
        }

        private static bool ParseBool(string raw, bool fallback)
        {
            string v = Clean(raw).ToLowerInvariant();
            if (v == "1" || v == "true" || v == "yes" || v == "on") return true;
            if (v == "0" || v == "false" || v == "no" || v == "off") return false;
            return fallback;
        }

        /// <summary>从指定 ini 读取；文件缺失 / 损坏时返回默认值；未知键忽略；BOM 与 CRLF 容忍。</summary>
        public static PracticeConfig LoadFrom(string path)
        {
            PracticeConfig cfg = Defaults();
            string text;
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return cfg;
                text = File.ReadAllText(path, Encoding.UTF8);
            }
            catch
            {
                return cfg;
            }
            string section = "";
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            foreach (string raw in lines)
            {
                string line = Clean(raw);
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                if (line[0] == '[' && line[line.Length - 1] == ']')
                {
                    section = Clean(line.Substring(1, line.Length - 2)).ToLowerInvariant();
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                if (section.Length > 0 && section != Section) continue;
                string key = Clean(line.Substring(0, eq)).ToLowerInvariant();
                string value = Clean(line.Substring(eq + 1));
                switch (key)
                {
                    case "enabled": cfg.Enabled = ParseBool(value, cfg.Enabled); break;
                    case "mode": cfg.Mode = value; break;
                    case "scheme": cfg.Scheme = value; break;
                    case "aux_variant": cfg.AuxVariant = value; break;
                    case "show_hint": cfg.ShowHint = ParseBool(value, cfg.ShowHint); break;
                    case "order": cfg.Order = value; break;
                }
            }
            cfg.Normalize();
            return cfg;
        }

        /// <summary>生成写入内容：UTF-8 无 BOM、LF、以 LF 结尾，键顺序固定，未知键不保留。</summary>
        public string Serialize()
        {
            PracticeConfig cfg = Clone();
            cfg.Normalize();
            StringBuilder sb = new StringBuilder();
            sb.Append("# BambooIME 打字练习设置（由设置页 / 练习面板写入）\n");
            sb.Append("[").Append(Section).Append("]\n");
            sb.Append("enabled=").Append(cfg.Enabled ? "1" : "0").Append('\n');
            sb.Append("mode=").Append(cfg.Mode).Append('\n');
            sb.Append("scheme=").Append(cfg.Scheme).Append('\n');
            sb.Append("aux_variant=").Append(cfg.AuxVariant).Append('\n');
            sb.Append("show_hint=").Append(cfg.ShowHint ? "1" : "0").Append('\n');
            sb.Append("order=").Append(cfg.Order).Append('\n');
            return sb.ToString();
        }

        public static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        /// <summary>原子写入（临时文件后替换）；失败返回 false 并给出中文错误。</summary>
        public bool TrySaveTo(string path, out string error)
        {
            error = null;
            Normalize();
            if (string.IsNullOrEmpty(path))
            {
                error = "配置文件路径为空。";
                return false;
            }
            string dir = Path.GetDirectoryName(path);
            string tmp = path + ".tmp";
            try
            {
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(tmp, Serialize(), Utf8NoBom);
                if (File.Exists(path)) File.Replace(tmp, path, null, true);
                else File.Move(tmp, path);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                return false;
            }
        }

        public bool TrySave(string dataRoot, out string error)
        {
            return TrySaveTo(PathForRoot(dataRoot), out error);
        }
    }
}
