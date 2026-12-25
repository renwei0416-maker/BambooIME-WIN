using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// 「扩展功能 → 截图」设置页：默认动作（复制到剪贴板 / 保存为图片）与保存位置两项。
    /// 读写全部经由 ScreenshotSettings（screenshot.ini）。截图本体由 WeaselServer 的覆盖层完成，
    /// 入口在托盘菜单与状态条小三角菜单的「截图」。
    /// </summary>
    public class ScreenshotPage : BambooPage
    {
        private readonly ScreenshotSettings _settings;
        private readonly RadioButton _rbCopy;
        private readonly RadioButton _rbSave;
        private readonly TextBox _txtSaveDir;
        private readonly Label _dirHint;
        private readonly Label _note;

        public ScreenshotPage(MainForm form) : base(form)
        {
            _settings = ScreenshotSettings.Load();

            HeroPanel hero = new HeroPanel(P, "截图", "框选屏幕区域，复制到剪贴板或保存为 PNG；入口在托盘菜单与状态条小三角菜单的「截图」。");
            hero.Width = 700;
            Stack.Controls.Add(hero);

            // ── 使用方式 ──────────────────────────────────────────────
            CardPanel usage = NewCard(300);
            AddLabel(usage, "使用方式", 12f, true, P.Text, 24, 18);
            AddWrap(usage, "① 唤出：右键点击托盘里的输入法图标，在菜单里选「截图」；或点状态条上的小三角，在菜单末尾选「截图」。", 9.5f, false, P.Muted, 24, 58, 620);
            AddWrap(usage, "② 框选：屏幕冻结后，按住左键拖出选区。拖动选区内部可移动，拖动四角或四边的 8 个手柄可缩放，在选区外重新按下可重新框选；选区最小 8×8 像素。", 9.5f, false, P.Muted, 24, 104, 620);
            AddWrap(usage, "③ 确认：Enter 或双击选区执行下面的「默认动作」；Ctrl+C 复制到剪贴板，Ctrl+S 保存为图片，两者随时可用；Esc 或右键取消。", 9.5f, false, P.Muted, 24, 150, 620);
            AddWrap(usage, "④ 输出：复制会把无损 PNG 写入剪贴板（同时提供通用位图格式，普通程序可直接 Ctrl+V 粘贴）；保存会写到「保存位置」，文件名形如「截图-20261225-133000.png」，同名自动递增。", 9.5f, false, P.Muted, 24, 196, 620);
            AddWrap(usage, "截图前会自动隐藏状态条与输入法浮窗、收起菜单，不抓鼠标指针，也不会拍到自己。独占全屏游戏、UAC 安全桌面等受系统保护的画面可能拍不到；画面是按下截图那一刻的冻结帧。", 9.5f, false, P.Muted, 24, 242, 620);

            // ── 默认动作与保存位置 ────────────────────────────────────
            CardPanel settings = NewCard(520);
            AddLabel(settings, "默认动作", 12f, true, P.Text, 24, 18);
            _rbCopy = new RadioButton
            {
                Text = "复制到剪贴板（默认）", AutoSize = true, Location = new Point(24, 58),
                Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold), ForeColor = P.Text, BackColor = Color.Transparent,
                Checked = !_settings.DefaultIsSave, Cursor = Cursors.Hand
            };
            settings.Controls.Add(_rbCopy);
            AddLabel(settings, "按 Enter 或双击选区时，把截图复制到剪贴板，之后可直接 Ctrl+V 粘贴到当前窗口。", 9f, false, P.Muted, 46, 86);

            _rbSave = new RadioButton
            {
                Text = "保存为图片", AutoSize = true, Location = new Point(24, 116),
                Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold), ForeColor = P.Text, BackColor = Color.Transparent,
                Checked = _settings.DefaultIsSave, Cursor = Cursors.Hand
            };
            settings.Controls.Add(_rbSave);
            AddLabel(settings, "按 Enter 或双击选区时，直接把 PNG 写到下面的保存位置，不经过剪贴板。", 9f, false, P.Muted, 46, 144);

            AddLabel(settings, "保存位置", 10.5f, true, P.Text, 24, 198);
            _txtSaveDir = new TextBox
            {
                Location = new Point(24, 224), Size = new Size(376, 26),
                BackColor = P.Surface, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Microsoft YaHei UI", 10f), Text = _settings.SaveDir ?? ""
            };
            settings.Controls.Add(_txtSaveDir);

            Button browse = new Button { Text = "选择文件夹…" };
            StylePlainButton(browse);
            AddButton(settings, browse, 410, 220, 124, 32);
            browse.Click += delegate { ChooseFolder(); };

            Button open = new Button { Text = "打开文件夹" };
            StylePlainButton(open);
            AddButton(settings, open, 542, 220, 116, 32);
            open.Click += delegate { OpenFolder(); };

            _dirHint = AddWrap(settings, "", 9f, false, P.Muted, 24, 262, 620);
            UpdateDirHint();

            Button save = new AccentButton(P, "保存设置");
            AddButton(settings, save, 24, 330, 140);
            _note = AddLabel(settings, "更改后点「保存设置」生效。", 9f, false, P.Muted, 180, 340);
            save.Click += delegate { SaveSettings(); };
            _txtSaveDir.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    SaveSettings();
                }
            };

            AddWrap(settings, "留空则保存到默认目录（见上方当前生效目录），也支持 %USERPROFILE% 等环境变量；保存时若目录不存在会自动创建。目录请填绝对路径，例如 D:\\截图。", 9f, false, P.Muted, 24, 388, 620);
            AddWrap(settings, "设置写入当前方案数据目录下的 screenshot.ini（UTF-8 无 BOM），供 WeaselServer 读取；保存后下次截图生效。", 9f, false, P.Muted, 24, 432, 620);
            AddWrap(settings, "复制后的图片是否进入剪贴板历史，跟随「剪贴板」页的「启用剪贴板历史监听」，这里不再重复开关。", 9f, false, P.Muted, 24, 468, 620);
            AddWrap(settings, "配置文件：" + ScreenshotInfo.ConfigPath, 8.5f, false, P.Muted, 24, 504, 620);

            AutoFlowAll();
        }

        /// <summary>「恢复本页默认」：把 screenshot.ini 写回两项出厂默认值（默认动作=复制、保存位置留空）。</summary>
        public override bool SupportsResetDefaults { get { return true; } }

        public override void ResetDefaults()
        {
            string error;
            if (!ScreenshotSettings.Defaults().TrySave(out error))
                throw new InvalidOperationException(error ?? "无法写入截图配置文件。");
        }

        private void StylePlainButton(Button button)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = UiKit.Blend(P.Surface, P.Muted, 0.35);
            button.BackColor = P.Surface;
            button.ForeColor = P.Text;
            button.Font = new Font("Microsoft YaHei UI", 9.5f);
            button.Cursor = Cursors.Hand;
            button.UseVisualStyleBackColor = false;
            button.TabStop = false;
        }

        /// <summary>文本框里当前可用的目录（展开环境变量；留空或相对路径时回落到默认目录）。</summary>
        private string EffectiveDirectory()
        {
            ScreenshotSettings probe = _settings.Clone();
            probe.SaveDir = _txtSaveDir.Text;
            probe.Normalize();
            string error;
            if (!ScreenshotSettings.TryValidateSaveDir(probe.SaveDir, out error)) return ScreenshotInfo.DefaultSaveDirectory();
            return probe.ResolveSaveDirectory();
        }

        private void UpdateDirHint()
        {
            _dirHint.Text = "当前生效目录：" + EffectiveDirectory() + "（留空即使用此默认目录）。";
        }

        private void ChooseFolder()
        {
            string start = EffectiveDirectory();
            while (!string.IsNullOrEmpty(start) && !Directory.Exists(start))
            {
                string parent = Path.GetDirectoryName(start);
                if (string.IsNullOrEmpty(parent) || parent == start) break;
                start = parent;
            }
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = "选择截图保存位置";
                dialog.ShowNewFolderButton = true;
                if (!string.IsNullOrEmpty(start) && Directory.Exists(start)) dialog.SelectedPath = start;
                if (dialog.ShowDialog(Form) != DialogResult.OK) return;
                _txtSaveDir.Text = dialog.SelectedPath;
                UpdateDirHint();
            }
        }

        private void OpenFolder()
        {
            string error;
            ScreenshotSettings probe = _settings.Clone();
            probe.SaveDir = _txtSaveDir.Text;
            probe.Normalize();
            if (!ScreenshotSettings.TryValidateSaveDir(probe.SaveDir, out error))
            {
                Form.ShowError("无法打开保存位置", error ?? "保存位置无效。");
                return;
            }
            string dir = probe.ResolveSaveDirectory();
            try
            {
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Form.ShowError("无法打开保存位置", ex.Message + "\r\n\r\n目录：" + dir);
            }
        }

        private void SaveSettings()
        {
            string text = (_txtSaveDir.Text ?? "").Trim();
            string error;
            if (!ScreenshotSettings.TryValidateSaveDir(text, out error))
            {
                _note.ForeColor = ThemeUi.ErrorColor(P);
                _note.Text = "保存位置无效，未保存。";
                Form.ShowError("保存截图设置失败", (error ?? "保存位置无效。") + "\r\n\r\n配置文件：" + ScreenshotInfo.ConfigPath);
                return;
            }

            _settings.DefaultIsSave = _rbSave.Checked;
            _settings.SaveDir = text;
            _settings.Normalize();

            if (!_settings.TrySave(out error))
            {
                _note.ForeColor = ThemeUi.ErrorColor(P);
                _note.Text = "保存失败，原配置未改动。";
                Form.ShowError("保存截图设置失败", (error ?? "未知错误") + "\r\n\r\n配置文件：" + ScreenshotInfo.ConfigPath);
                return;
            }

            // 回写归一后的值，让界面与写入 INI 的内容一致。
            _txtSaveDir.Text = _settings.SaveDir;
            UpdateDirHint();
            _note.ForeColor = P.Muted;
            _note.Text = "已保存（" + DateTime.Now.ToString("HH:mm:ss") + "）。";
        }
    }
}
