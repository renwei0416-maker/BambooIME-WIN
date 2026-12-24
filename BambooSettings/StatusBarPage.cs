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

        public static string ConfigPath
        {
            get { return Path.Combine(DataStore.Root, "bamboo-statusbar.ini"); }
        }

        public static List<string> LoadHidden()
        {
            List<string> hidden = new List<string>();
            try
            {
                string path = ConfigPath;
                if (!File.Exists(path)) return hidden;
                StringBuilder buffer = new StringBuilder(2048);
                GetPrivateProfileString("statusbar", "hidden", "", buffer, (uint)buffer.Capacity, path);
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
                if (!WritePrivateProfileString("statusbar", "hidden", value, path))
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
    }

    public class StatusBarPage : BambooPage
    {
        public StatusBarPage(MainForm form) : base(form)
        {
            HeroPanel hero = new HeroPanel(P, "状态条指示器", "按需挑选输入法状态条上显示的按钮，保存后即时生效；拖动状态条可调整位置。");
            hero.Width = 700;
            Stack.Controls.Add(hero);

            CardPanel card = NewCard(420);
            AddLabel(card, "显示在状态条上的按钮", 12f, true, P.Text, 24, 18);
            AddWrap(card, "状态条仅在输入法会话激活时显示。取消勾选会从状态条移除对应按钮；全部取消时状态条自动隐藏。caps 仅在大写锁定时高亮，不可点击。", 9.5f, false, P.Muted, 24, 54, 580);

            List<string> hidden = StatusBarOptions.LoadHidden();
            List<KeyValuePair<CheckBox, string>> boxes = new List<KeyValuePair<CheckBox, string>>();
            int y = 110;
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
            save.Click += delegate { SaveBoxes(boxes); };
            Button showAll = new GhostButton(P, "全部显示");
            AddButton(card, showAll, 170, actionsY, 120);
            showAll.Click += delegate
            {
                foreach (KeyValuePair<CheckBox, string> item in boxes) item.Key.Checked = true;
                SaveBoxes(boxes);
            };
            AddWrap(card, "设置保存在数据根目录的 bamboo-statusbar.ini；保存后状态条约 0.2 秒内更新。", 9f, false, P.Muted, 24, actionsY + 50, 580);
            card.Height = actionsY + 96;

            CardPanel note = NewCard(150);
            AddLabel(note, "后续新增的指示器", 12f, true, P.Text, 24, 18);
            AddWrap(note, "状态条采用可注册的按钮清单：新增功能会注册新的按钮 ID，勾选状态按 ID 保存。当前的六类按钮从左到右为 ascii、caps、full_shape、punct、voice（麦克风图标，默认显示）与 settings（齿轮图标，始终固定在最右端）。", 9.5f, false, P.Muted, 24, 54, 580);

            AutoFlowAll();
        }

        /// <summary>「恢复本页默认」：清掉 bamboo-statusbar.ini 的 hidden 列表（全部按钮恢复显示）。</summary>
        public override bool SupportsResetDefaults { get { return true; } }

        public override void ResetDefaults()
        {
            string error;
            if (!StatusBarOptions.SaveHidden(new string[0], out error))
                throw new InvalidOperationException(error);
        }

        private void SaveBoxes(List<KeyValuePair<CheckBox, string>> boxes)
        {
            List<string> hidden = new List<string>();
            foreach (KeyValuePair<CheckBox, string> item in boxes)
            {
                if (!item.Key.Checked) hidden.Add(item.Value);
            }
            string error;
            if (!StatusBarOptions.SaveHidden(hidden, out error))
            {
                Form.ShowError("保存失败", error);
                return;
            }
            Form.ShowInfo("已保存", "状态条指示器设置已保存，状态条将在约 0.2 秒内更新。");
        }
    }
}
