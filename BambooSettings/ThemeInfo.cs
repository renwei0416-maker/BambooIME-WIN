using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BambooIME
{
    public class Palette
    {
        public Color Accent, AccentHover, AccentPressed, Sidebar, Bg, Surface, SurfaceAlt, Text, Muted, Border, Selection, OnAccent, IconBg;
        // Win11 Fluent 中性灰阶与系统强调色（v2.1 方向）：设置中心只有浅色 / 深色两套取值，不再随候选窗主题变色。
        public Color Text3, Divider, Danger, Success, ControlBg, ControlBorder, NavActive;
        // n27：强调前景与主按钮填充是两种角色。浅绿适合深底文字；大面积按钮仍用叶绿底 + 近白字。
        public Color ButtonBg, ButtonHover, ButtonPressed, ButtonText;

        public static Palette Load(string themeId, bool dark)
        {
            // themeId 只作调用兼容保留：外观不取主题包里的 ui 调色板，旧 id / 未知 id 都返回同一套 Fluent 色板。
            Func<string, Color> hex = new Func<string, Color>(delegate(string s) { return ColorTranslator.FromHtml(s); });
            if (dark)
            {
                return new Palette
                {
                    // n27 品牌竹绿：浅叶绿用于深底文字/图标，主按钮取竹字徽标的深端，
                    // 悬停转到标题栏小竹牌的叶绿。仅深色主题；浅色蓝保留原样。
                    Accent = hex("#7ACD9C"), AccentHover = hex("#9FDBB8"), AccentPressed = hex("#1C5834"),
                    ButtonBg = hex("#236A41"), ButtonHover = hex("#2E7D4E"), ButtonPressed = hex("#1C5834"), ButtonText = hex("#F7FCF9"),
                    Sidebar = hex("#202020"), Bg = hex("#202020"), Surface = hex("#2B2B2B"),
                    SurfaceAlt = hex("#333333"), Text = hex("#F5F5F5"), Muted = hex("#C5C5C5"),
                    Border = hex("#3D3D3D"), Selection = hex("#20382B"), OnAccent = hex("#F7FCF9"),
                    IconBg = hex("#20382B"),
                    Text3 = hex("#969696"), Divider = hex("#383838"), Danger = hex("#FF99A4"), Success = hex("#6CCB5F"),
                    ControlBg = hex("#2D2D2D"), ControlBorder = hex("#484848"), NavActive = hex("#2E2E2E")
                };
            }
            return new Palette
            {
                Accent = hex("#005FB8"), AccentHover = hex("#1B6FC3"), AccentPressed = hex("#005398"),
                ButtonBg = hex("#005FB8"), ButtonHover = hex("#1B6FC3"), ButtonPressed = hex("#005398"), ButtonText = hex("#FFFFFF"),
                Sidebar = hex("#F3F3F3"), Bg = hex("#F3F3F3"), Surface = hex("#FFFFFF"),
                SurfaceAlt = hex("#F7F7F7"), Text = hex("#1B1B1B"), Muted = hex("#5D5D5D"),
                Border = hex("#E4E4E4"), Selection = hex("#E9EEF3"), OnAccent = hex("#FFFFFF"), IconBg = hex("#E9EEF3"),
                Text3 = hex("#8A8A8A"), Divider = hex("#ECECEC"), Danger = hex("#C42B1C"), Success = hex("#0F7B0F"),
                ControlBg = hex("#FCFCFC"), ControlBorder = hex("#D3D3D3"), NavActive = hex("#E9E9E9")
            };
        }
    }

    public class ThemeInfo
    {
        public string Id, Name, Description, Author, Version, DirectoryPath;
        public Dictionary<string, object> Raw;

        public Color Swatch(string mode, string key, string fallback)
        {
            Dictionary<string, object> ui = JsonUtil.Obj(Raw, "ui");
            Dictionary<string, object> section = ui == null ? null : JsonUtil.Obj(ui, mode);
            string value = JsonUtil.Str(section, key, "");
            try { return ColorTranslator.FromHtml(string.IsNullOrEmpty(value) ? fallback : value); }
            catch { return ColorTranslator.FromHtml(fallback); }
        }

        public string RimeName(string variant)
        {
            Dictionary<string, object> rime = JsonUtil.Obj(Raw, "rime");
            Dictionary<string, object> sec = rime == null ? null : JsonUtil.Obj(rime, variant);
            return JsonUtil.Str(sec, "name", Name + (variant == "dark" ? "（深）" : "（浅）"));
        }

        public static ThemeInfo DefaultBuiltin()
        {
            return new ThemeInfo { Id = "bamboo-jade", Name = "苍竹·晨露", Description = "", Author = "BambooIME", Version = "1.0.0", Raw = new Dictionary<string, object>() };
        }

        public static ThemeInfo Find(string id)
        {
            foreach (ThemeInfo t in LoadAll()) if (string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) return t;
            return null;
        }

        private static object NodeToObject(TYNode node)
        {
            if (node == null) return null;
            if (node.IsMap)
            {
                Dictionary<string, object> d = new Dictionary<string, object>();
                foreach (KeyValuePair<string, TYNode> kv in node.Items) d[kv.Key] = NodeToObject(kv.Value);
                return d;
            }
            if (node.IsList)
            {
                List<object> l = new List<object>();
                foreach (TYNode v in node.Seq) l.Add(NodeToObject(v));
                return l;
            }
            return node.Value ?? "";
        }

        private static Dictionary<string, object> NodeToDict(TYNode node)
        {
            return NodeToObject(node) as Dictionary<string, object> ?? new Dictionary<string, object>();
        }

        private static ThemeInfo FromPackageNode(string id, string file, TYNode node)
        {
            Dictionary<string, object> raw = NodeToDict(node);
            return new ThemeInfo
            {
                Id = id, DirectoryPath = Path.GetDirectoryName(file), Raw = raw,
                Name = JsonUtil.Str(raw, "name", id), Description = JsonUtil.Str(raw, "description", ""),
                Author = JsonUtil.Str(raw, "author", "BambooIME"), Version = JsonUtil.Str(raw, "version", "1.0.0")
            };
        }

        /// <summary>
        /// 读取设置中心界面调色板来源（Palette / Overview / Data 使用）：
        /// 1) 旧式 &lt;themes&gt;/&lt;id&gt;/theme.json（迁移后旧目录仍保留可读）；
        /// 2) 新式 themes 根目录平铺 YAML 主题包（优先 build\&lt;stem&gt;.yaml 编译产物，缺失时读 base + companion custom 合并结果）；
        /// 3) 默认包内 bamboo_themes 元数据的每个来源主题（bamboo-celadon / ink / jade / paper，旧 active_theme 仍可直接命中）。
        /// 注意：额外平铺主题的 preset_color_schemes 是配色方案，不作为独立 ThemeInfo 列出（主题包才是单位）。
        /// </summary>
        public static List<ThemeInfo> LoadAll()
        {
            List<ThemeInfo> list = new List<ThemeInfo>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!Directory.Exists(DataStore.ThemesDir)) Directory.CreateDirectory(DataStore.ThemesDir);
                foreach (string dir in Directory.GetDirectories(DataStore.ThemesDir))
                {
                    DirectoryInfo di = new DirectoryInfo(dir);
                    if (di.Name.StartsWith(".") || string.Equals(di.Name, "build", StringComparison.OrdinalIgnoreCase) || (di.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    string file = Path.Combine(dir, "theme.json");
                    if (!File.Exists(file)) continue;
                    try
                    {
                        Dictionary<string, object> raw = JsonUtil.Parse(File.ReadAllText(file));
                        ThemeInfo t = new ThemeInfo
                        {
                            Id = di.Name, DirectoryPath = dir, Raw = raw,
                            Name = JsonUtil.Str(raw, "name", di.Name), Description = JsonUtil.Str(raw, "description", ""),
                            Author = JsonUtil.Str(raw, "author", "未知作者"), Version = JsonUtil.Str(raw, "version", "1.0.0")
                        };
                        if (seen.Add(t.Id)) list.Add(t);
                    }
                    catch { }
                }
                foreach (string file in Directory.GetFiles(DataStore.ThemesDir))
                {
                    string name = Path.GetFileName(file);
                    if (name.StartsWith(".")) continue;
                    if (name.EndsWith(".custom.yaml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".custom.yml", StringComparison.OrdinalIgnoreCase)) continue;
                    bool yaml = name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".yml", StringComparison.OrdinalIgnoreCase);
                    if (!yaml) continue;
                    string stem = Path.GetFileNameWithoutExtension(name);
                    try
                    {
                        string build = Path.Combine(DataStore.ThemesDir, "build", stem + ".yaml");
                        string text = null;
                        if (File.Exists(build)) text = File.ReadAllText(build, System.Text.Encoding.UTF8);
                        else
                        {
                            ThemeSource src = new ThemeSource
                            {
                                FullPath = file, RelativePath = name, FileName = name,
                                CustomPath = Path.Combine(DataStore.ThemesDir, stem + ".custom.yaml"),
                                CustomRelativePath = stem + ".custom.yaml"
                            };
                            ThemeStudio.LoadSource(src);
                            if (src.Effective == null) continue;
                            text = TYaml.Emit(src.Effective);
                        }
                        TYNode node; string err;
                        if (!TYaml.TryParse(text, out node, out err) || node == null || !node.IsMap) continue;
                        ThemeInfo pkg = FromPackageNode(stem, file, node);
                        if (seen.Add(pkg.Id)) list.Add(pkg);
                        TYNode meta = node.Get("bamboo_themes");
                        if (meta != null && meta.IsMap)
                        {
                            foreach (KeyValuePair<string, TYNode> kv in meta.Items)
                            {
                                if (kv.Value == null || !kv.Value.IsMap || !seen.Add(kv.Key)) continue;
                                TYNode synth = kv.Value.Clone();
                                if (synth.Get("ui") == null)
                                {
                                    TYNode pui = node.Get("ui");
                                    if (pui != null && pui.IsMap) synth.Set("ui", pui.Clone());
                                }
                                Dictionary<string, object> raw = NodeToDict(synth);
                                list.Add(new ThemeInfo
                                {
                                    Id = kv.Key, DirectoryPath = Path.GetDirectoryName(file), Raw = raw,
                                    Name = JsonUtil.Str(raw, "name", kv.Key), Description = JsonUtil.Str(raw, "description", ""),
                                    Author = JsonUtil.Str(raw, "author", "BambooIME"), Version = JsonUtil.Str(raw, "version", "1.0.0")
                                });
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCulture));
            return list;
        }
    }

    public static class UiKit
    {
        public static Color Blend(Color a, Color b, double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = Math.Max(1, radius * 2);
            if (r.Width <= d || r.Height <= d) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, Color color, Rectangle r, int radius)
        {
            using (GraphicsPath p = RoundRect(r, radius)) using (SolidBrush b = new SolidBrush(color)) g.FillPath(b, p);
        }

        public static void DrawRound(Graphics g, Color color, Rectangle r, int radius, float width)
        {
            using (GraphicsPath p = RoundRect(r, radius)) using (Pen pen = new Pen(color, width)) g.DrawPath(pen, p);
        }

        public static Label Label(string text, float size, bool bold, Color color)
        {
            return new Label
            {
                Text = text, AutoSize = true, Font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
                ForeColor = color, BackColor = Color.Transparent, Margin = new Padding(0)
            };
        }
    }

}
