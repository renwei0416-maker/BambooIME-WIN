using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// Shared on-disk contract with WeaselServer\StatusBar.cpp.  The server reads
    /// [statusbar] hidden=... from the same data root; both sides reserve IDs so
    /// future status-bar buttons can be toggled here without touching layout.
    /// </summary>
    public static class StatusBarOptions
    {
        // Order matches the on-screen left-to-right order in StatusBar.cpp:
        // the microphone sits directly left of the gear, and the gear is
        // always the rightmost slot.
        public static readonly string[] ButtonIds = { "ascii", "caps", "full_shape", "punct", "voice", "settings" };
        public static readonly string[] ButtonLabels = { "中 / 英切换", "caps 大小写指示", "半角 / 全角切换", "中文标点切换", "语音输入（麦克风）", "设置入口（齿轮）" };
        public static readonly string[] ButtonHints =
        {
            "点击在中文与英文输入之间切换。",
            "大写锁定开启时显示 CAPS 并高亮，仅作指示。",
            "点击切换半角与全角字符。",
            "点击切换中文标点与英文标点。",
            "点击开始 / 结束语音输入（需先在「扩展功能 → 语音输入」安装离线模型）。",
            "点击打开 BambooIME 设置中心。"
        };

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetPrivateProfileString(string section, string key, string fallback, StringBuilder result, uint size, string file);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WritePrivateProfileString(string section, string key, string value, string file);

        private const string ConfigSection = "statusbar";
        private const string ConfigFileName = "bamboo-statusbar.ini";

        private static string ProfileDirectory
        {
            get
            {
                string profile = DataStore.GetActiveProfile(DataStore.LoadState());
                return Path.Combine(DataStore.Root, DataStore.SanitizeId(profile));
            }
        }

        public static string ConfigPath
        {
            get { return Path.Combine(ProfileDirectory, ConfigFileName); }
        }

        private static string LegacyConfigPath
        {
            get { return Path.Combine(DataStore.Root, ConfigFileName); }
        }

        // The two profiles share a file name, so do not use the Win32 profile
        // read cache while comparing them: it can return the other file's keys.
        // Writes still go through WritePrivateProfileString for compatibility.
        private static string ReadIniValue(string path, string key)
        {
            try
            {
                if (!File.Exists(path)) return null;
                byte[] bytes = File.ReadAllBytes(path);
                string text;
                if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
                    text = Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
                else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
                    text = Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
                else if (bytes.Length >= 2 && bytes[0] == 0 && bytes[1] != 0)
                    text = Encoding.BigEndianUnicode.GetString(bytes);
                else if (bytes.Length >= 2 && bytes[0] != 0 && bytes[1] == 0)
                    text = Encoding.Unicode.GetString(bytes);
                else
                    text = Encoding.UTF8.GetString(bytes);
                if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
                bool inSection = false;
                foreach (string rawLine in text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string line = rawLine.Trim();
                    if (line.StartsWith("[") && line.EndsWith("]"))
                    {
                        inSection = string.Equals(line.Substring(1, line.Length - 2).Trim(), ConfigSection, StringComparison.OrdinalIgnoreCase);
                        continue;
                    }
                    if (!inSection) continue;
                    int equals = line.IndexOf('=');
                    if (equals > 0 &&
                        string.Equals(line.Substring(0, equals).Trim(), key, StringComparison.OrdinalIgnoreCase))
                        return line.Substring(equals + 1).Trim();
                }
            }
            catch { }
            return null;
        }

        private static void MigrateLegacySettings()
        {
            try
            {
                string path = ConfigPath;
                string legacy = LegacyConfigPath;
                if (string.Equals(path, legacy, StringComparison.OrdinalIgnoreCase) ||
                    !File.Exists(legacy))
                    return;
                string folder = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
                if (!File.Exists(path))
                {
                    File.Copy(legacy, path, false);
                    WritePrivateProfileString(null, null, null, path);
                    return;
                }
                foreach (string key in new string[] { "hidden", ColorModeKey, EnabledKey })
                {
                    if (ReadIniValue(path, key) != null) continue;
                    string value = ReadIniValue(legacy, key);
                    if (value == null) continue;
                    WritePrivateProfileString(ConfigSection, key, value, path);
                }
                WritePrivateProfileString(null, null, null, path);
            }
            catch { }
        }

        public static List<string> LoadHidden()
        {
            List<string> hidden = new List<string>();
            try
            {
                MigrateLegacySettings();
                string path = ConfigPath;
                if (!File.Exists(path)) return hidden;
                StringBuilder buffer = new StringBuilder(2048);
                GetPrivateProfileString(ConfigSection, "hidden", "", buffer, (uint)buffer.Capacity, path);
                string[] parts = buffer.ToString().Split(new char[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string part in parts)
                {
                    string id = part.Trim().ToLowerInvariant();
                    if (id.Length == 0 || hidden.Contains(id)) continue;
                    hidden.Add(id);
                }
            }
            catch { }
            return hidden;
        }

        public static bool IsShown(string id, IEnumerable<string> hidden)
        {
            if (string.IsNullOrEmpty(id)) return false;
            if (hidden == null) return true;
            foreach (string item in hidden)
            {
                if (string.Equals((item ?? "").Trim(), id, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }

        public static bool SaveHidden(IEnumerable<string> hidden, out string error)
        {
            error = "";
            try
            {
                MigrateLegacySettings();
                string path = ConfigPath;
                string folder = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
                HashSet<string> wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (hidden != null)
                {
                    foreach (string id in hidden)
                    {
                        if (!string.IsNullOrEmpty(id)) wanted.Add(id.Trim());
                    }
                }
                List<string> ordered = new List<string>();
                foreach (string id in ButtonIds)
                {
                    if (wanted.Remove(id)) ordered.Add(id);
                }
                // Keep unknown IDs from a newer registry hidden instead of
                // silently turning them back on from an older settings center.
                List<string> extras = new List<string>(wanted);
                extras.Sort(StringComparer.OrdinalIgnoreCase);
                ordered.AddRange(extras);

                string value = string.Join(",", ordered.ToArray());
                if (!WritePrivateProfileString(ConfigSection, "hidden", value, path))
                {
                    error = "无法写入 " + path + "（Win32 错误 " + Marshal.GetLastWin32Error() + "）。";
                    return false;
                }
                WritePrivateProfileString(null, null, null, path);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        // Palette source shared with WeaselServer\StatusBarTheme.h.  An absent
        // or unknown value keeps the historical fixed dark appearance.
        public const string ColorModeKey = "color_mode";
        public const string ColorModeDefault = "default";
        public const string ColorModeFollowTheme = "follow_theme";

        public static string LoadColorMode()
        {
            try
            {
                MigrateLegacySettings();
                string path = ConfigPath;
                if (!File.Exists(path)) return ColorModeDefault;
                StringBuilder buffer = new StringBuilder(64);
                GetPrivateProfileString(ConfigSection, ColorModeKey, "", buffer, (uint)buffer.Capacity, path);
                string value = buffer.ToString().Trim().ToLowerInvariant();
                if (value == ColorModeFollowTheme || value == "follow-theme" || value == "follow" || value == "theme")
                    return ColorModeFollowTheme;
                return ColorModeDefault;
            }
            catch { return ColorModeDefault; }
        }

        public static bool SaveColorMode(string colorMode, out string error)
        {
            error = "";
            try
            {
                MigrateLegacySettings();
                string path = ConfigPath;
                string folder = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
                string value = string.Equals((colorMode ?? "").Trim(), ColorModeFollowTheme, StringComparison.OrdinalIgnoreCase)
                    ? ColorModeFollowTheme
                    : ColorModeDefault;
                if (!WritePrivateProfileString(ConfigSection, ColorModeKey, value, path))
                {
                    error = "无法写入 " + path + "（Win32 错误 " + Marshal.GetLastWin32Error() + "）。";
                    return false;
                }
                WritePrivateProfileString(null, null, null, path);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        // Master visibility switch.  It is deliberately separate from the
        // hidden button list: turning the bar off keeps every per-button
        // preference, so turning it back on restores the previous layout.
        public const string EnabledKey = "enabled";

        public static bool LoadEnabled()
        {
            try
            {
                MigrateLegacySettings();
                string path = ConfigPath;
                if (!File.Exists(path)) return true;
                StringBuilder buffer = new StringBuilder(32);
                GetPrivateProfileString(ConfigSection, EnabledKey, "", buffer, (uint)buffer.Capacity, path);
                string value = buffer.ToString().Trim().ToLowerInvariant();
                if (value == "0" || value == "false" || value == "off" || value == "no")
                    return false;
                return true;
            }
            catch { return true; }
        }

        public static bool SaveEnabled(bool enabled, out string error)
        {
            error = "";
            try
            {
                MigrateLegacySettings();
                string path = ConfigPath;
                string folder = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
                if (!WritePrivateProfileString(ConfigSection, EnabledKey, enabled ? "1" : "0", path))
                {
                    error = "无法写入 " + path + "（Win32 错误 " + Marshal.GetLastWin32Error() + "）。";
                    return false;
                }
                WritePrivateProfileString(null, null, null, path);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static bool SaveSettings(IEnumerable<string> hidden, string colorMode, bool enabled, out string error)
        {
            if (!SaveHidden(hidden, out error)) return false;
            if (!SaveColorMode(colorMode, out error)) return false;
            return SaveEnabled(enabled, out error);
        }
    }

    public class StatusBarPage : BambooPage
    {
        public StatusBarPage(MainForm form) : base(form)
        {

            CardPanel colorCard = NewCard(262);
            AddLabel(colorCard, "配色方式", 12f, true, P.Text, 24, 18);
            AddWrap(colorCard, "选择状态条、三角菜单与符号面板的配色来源。保存后约 0.2 秒内更新；主题切换或保存后也会即时跟随。", 9.5f, false, P.Muted, 24, 50, 580);

            RadioButton defaultMode = new RadioButton
            {
                Text = "默认样式",
                AutoSize = true,
                Location = new Point(24, 108),
                Font = new Font("Microsoft YaHei UI", 10f),
                ForeColor = P.Text,
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false
            };
            defaultMode.AccessibleName = "配色方式：默认样式";
            colorCard.Controls.Add(defaultMode);

            RadioButton followMode = new RadioButton
            {
                Text = "跟随主题配色",
                AutoSize = true,
                Location = new Point(196, 108),
                Font = new Font("Microsoft YaHei UI", 10f),
                ForeColor = P.Text,
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false
            };
            followMode.AccessibleName = "配色方式：跟随主题配色";
            colorCard.Controls.Add(followMode);

            if (StatusBarOptions.LoadColorMode() == StatusBarOptions.ColorModeFollowTheme)
                followMode.Checked = true;
            else
                defaultMode.Checked = true;

            AddWrap(colorCard, "默认样式：保持深色状态条，以及固定的深色符号面板与三角菜单外观。", 9f, false, P.Muted, 24, 146, 580);
            AddWrap(colorCard, "跟随主题配色：状态条、展开的三角菜单与符号面板跟随当前实际生效的候选主题（包括明暗主题）；背景、文字与图标、高亮背景与高亮文字取自对应候选字段。透明或低对比主题会自动使用不透明背景并保证文字可读。", 9f, false, P.Muted, 24, 174, 580);

            CardPanel card = NewCard(480);
            AddLabel(card, "状态条显示与按钮", 12f, true, P.Text, 24, 18);
            AddWrap(card, "状态条仅在输入法会话激活时显示。勾选「关闭状态显示条」会完全隐藏状态条，下方按钮偏好会保留；取消下方按钮只移除对应按钮，全部取消时状态条也会自动隐藏。caps 仅在大写锁定时高亮，不可点击。", 9.5f, false, P.Muted, 24, 54, 580);

            CheckBox hideBar = new CheckBox
            {
                Text = "关闭状态显示条",
                Checked = !StatusBarOptions.LoadEnabled(),
                AutoSize = false,
                Size = new Size(200, 26),
                Location = new Point(24, 112),
                Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold),
                ForeColor = P.Text,
                BackColor = Color.Transparent,
                UseVisualStyleBackColor = false,
                Cursor = Cursors.Hand
            };
            hideBar.AccessibleName = "关闭状态显示条";
            card.Controls.Add(hideBar);
            AddLabel(card, "保存后隐藏整个状态条；下方按钮勾选保持不变。", 9f, false, P.Muted, 236, 115);

            List<string> hidden = StatusBarOptions.LoadHidden();
            List<KeyValuePair<CheckBox, string>> boxes = new List<KeyValuePair<CheckBox, string>>();
            int y = 150;
            for (int i = 0; i < StatusBarOptions.ButtonIds.Length; i++)
            {
                string id = StatusBarOptions.ButtonIds[i];
                CheckBox box = new CheckBox
                {
                    Text = StatusBarOptions.ButtonLabels[i],
                    Checked = StatusBarOptions.IsShown(id, hidden),
                    AutoSize = false,
                    Size = new Size(190, 26),
                    Location = new Point(24, y),
                    Font = new Font("Microsoft YaHei UI", 9.5f),
                    ForeColor = P.Text,
                    BackColor = Color.Transparent,
                    UseVisualStyleBackColor = false,
                    Cursor = Cursors.Hand
                };
                box.AccessibleName = StatusBarOptions.ButtonLabels[i];
                card.Controls.Add(box);
                AddLabel(card, StatusBarOptions.ButtonHints[i], 9f, false, P.Muted, 236, y + 3);
                boxes.Add(new KeyValuePair<CheckBox, string>(box, id));
                y += 34;
            }

            int actionsY = y + 14;
            Button save = new AccentButton(P, "保存设置");
            AddButton(card, save, 24, actionsY, 132);
            save.Click += delegate { SaveBoxes(boxes, followMode, hideBar); };
            Button showAll = new GhostButton(P, "全部显示");
            AddButton(card, showAll, 170, actionsY, 120);
            showAll.Click += delegate
            {
                hideBar.Checked = false;
                foreach (KeyValuePair<CheckBox, string> item in boxes) item.Key.Checked = true;
                SaveBoxes(boxes, followMode, hideBar);
            };
            AddWrap(card, "设置保存在当前方案数据目录的 bamboo-statusbar.ini；保存后状态条约 0.2 秒内更新。", 9f, false, P.Muted, 24, actionsY + 50, 580);
            card.Height = actionsY + 96;

            CardPanel note = NewCard(150);
            AddLabel(note, "后续新增的指示器", 12f, true, P.Text, 24, 18);
            AddWrap(note, "状态条采用可注册的按钮清单：新增功能会注册新的按钮 ID，勾选状态按 ID 保存。当前的六类按钮从左到右为 ascii、caps、full_shape、punct、voice（麦克风图标，默认显示）与 settings（齿轮图标，始终固定在最右端）。", 9.5f, false, P.Muted, 24, 54, 580);

            AutoFlowAll();
        }

        /// <summary>「恢复本页默认」：清掉 bamboo-statusbar.ini 的 hidden 列表（全部按钮恢复显示）并恢复默认配色方式。</summary>
        public override bool SupportsResetDefaults { get { return true; } }

        public override void ResetDefaults()
        {
            string error;
            if (!StatusBarOptions.SaveSettings(new string[0], StatusBarOptions.ColorModeDefault, true, out error))
                throw new InvalidOperationException(error);
        }

        private void SaveBoxes(List<KeyValuePair<CheckBox, string>> boxes, RadioButton followMode, CheckBox hideBar)
        {
            List<string> hidden = new List<string>();
            foreach (KeyValuePair<CheckBox, string> item in boxes)
            {
                if (!item.Key.Checked) hidden.Add(item.Value);
            }
            string colorMode = (followMode != null && followMode.Checked)
                ? StatusBarOptions.ColorModeFollowTheme
                : StatusBarOptions.ColorModeDefault;
            string error;
            bool enabled = hideBar == null || !hideBar.Checked;
            if (!StatusBarOptions.SaveSettings(hidden, colorMode, enabled, out error))
            {
                Form.ShowError("保存失败", error);
                return;
            }
            Form.ShowInfo("已保存", "状态条指示器设置已保存，状态条、三角菜单与符号面板将在约 0.2 秒内更新。");
        }
    }
}
