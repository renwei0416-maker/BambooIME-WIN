using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>简单的主题化进度条：背景取自 Surface/Border，前景使用 Accent。</summary>
    public class VoiceProgress : Control
    {
        private readonly Palette _p;
        private int _value;
        public VoiceProgress(Palette p)
        {
            _p = p;
            Height = 14;
            DoubleBuffered = true;
            // WinForms rejects Color.Transparent unless the control style
            // already advertises support, so the style must be set first.
            // Getting this order wrong made the whole VoicePage fail to load
            // with "控件不支持透明的背景色".
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }
        public int Value
        {
            get { return _value; }
            set { _value = Math.Max(0, Math.Min(100, value)); Invalidate(); }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            UiKit.FillRound(g, UiKit.Blend(_p.Surface, _p.Border, 0.6), r, r.Height / 2);
            if (_value > 0)
            {
                int w = Math.Max(r.Height, (int)Math.Round(r.Width * (_value / 100.0)));
                if (w > r.Width) w = r.Width;
                UiKit.FillRound(g, _p.Accent, new Rectangle(0, 0, w, r.Height), r.Height / 2);
            }
        }
    }

    /// <summary>热键采集对话框：按下任意组合键，立即显示格式化结果；Enter 确认，Esc 取消。</summary>
    public class HotkeyCaptureDialog : Form
    {
        private readonly Palette _p;
        private readonly Label _preview, _hint;
        private readonly Button _ok;
        private HotkeySpec _spec;

        public HotkeySpec Result { get { return _spec; } }

        public HotkeyCaptureDialog(Palette p, string current)
        {
            _p = p;
            Text = "设置语音输入热键";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(460, 244);
            BackColor = p.Bg;
            ForeColor = p.Text;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            KeyPreview = true;

            Label title = UiKit.Label("按下新的热键组合", 13f, true, p.Text);
            title.Location = new Point(24, 20);
            Controls.Add(title);
            Label desc = UiKit.Label("至少包含 Ctrl / Alt / Win 中的一个修饰键，再按一个字母、数字、F1–F24 或空格。", 9f, false, p.Muted);
            desc.MaximumSize = new Size(412, 0);
            desc.Location = new Point(24, 54);
            Controls.Add(desc);

            _preview = UiKit.Label("", 20f, true, p.Accent);
            _preview.AutoSize = false;
            _preview.Size = new Size(412, 46);
            _preview.Location = new Point(24, 100);
            _preview.TextAlign = ContentAlignment.MiddleCenter;
            Controls.Add(_preview);

            _hint = UiKit.Label("", 9f, false, p.Muted);
            _hint.AutoSize = false;
            _hint.Size = new Size(412, 22);
            _hint.Location = new Point(24, 150);
            _hint.TextAlign = ContentAlignment.MiddleCenter;
            Controls.Add(_hint);

            _ok = new AccentButton(p, "使用此热键");
            _ok.Size = new Size(150, 36);
            _ok.Location = new Point(96, 188);
            _ok.Enabled = false;
            _ok.Click += delegate { DialogResult = DialogResult.OK; };
            Controls.Add(_ok);

            Button cancel = new GhostButton(p, "取消");
            cancel.Size = new Size(110, 36);
            cancel.Location = new Point(258, 188);
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; };
            Controls.Add(cancel);
            CancelButton = cancel;

            HotkeySpec currentSpec;
            if (VoiceHotkeys.TryParse(current, out currentSpec))
            {
                _spec = currentSpec;
                _preview.Text = VoiceHotkeys.Format(currentSpec);
            }
            else
            {
                _preview.Text = "（未设置）";
            }
            _hint.Text = "直接按下组合键；Enter 确认，Esc 取消。";
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys code = keyData & Keys.KeyCode;
            if (code == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                return true;
            }
            if (code == Keys.Enter)
            {
                if (_ok.Enabled) DialogResult = DialogResult.OK;
                return true;
            }
            bool ctrl = (keyData & Keys.Control) == Keys.Control;
            bool alt = (keyData & Keys.Alt) == Keys.Alt;
            bool shift = (keyData & Keys.Shift) == Keys.Shift;
            HotkeySpec candidate;
            if (VoiceHotkeys.TryFromKey((int)code, ctrl, alt, shift, false, out candidate))
            {
                _spec = candidate;
                _preview.Text = VoiceHotkeys.Format(candidate);
                _ok.Enabled = true;
                _hint.Text = "点击「使用此热键」保存，或直接按 Enter。";
            }
            else
            {
                _hint.Text = "这个组合不可用：需要至少一个 Ctrl / Alt / Win，并搭配字母、数字、F1–F24 或空格。";
            }
            return true;
        }
    }

    /// <summary>
    /// 「扩展功能 → 语音输入」设置页：引擎选择（离线 Sherpa / 豆包官方 API / 豆包免 Key 通道）、
    /// 离线模型管理、全局热键、识别灵敏度与上屏方式。所有设置写入数据根目录的 voice.json，
    /// 更改在下一次录音时生效。
    /// </summary>
    public class VoicePage : BambooPage
    {
        private readonly VoiceSettings _settings;
        private readonly Label _modelStatus, _modelDetail, _savedNote;
        private readonly VoiceProgress _progress;
        private readonly Button _btnDownload, _btnCancel, _btnDelete, _btnFolder, _btnHotkey;
        private readonly RadioButton _rbOffline, _rbOfficial, _rbFree;
        private readonly TextBox _txtApiKey;
        private readonly Button _btnSaveKey;
        private readonly Label _keyNote;
        private readonly RadioButton _rbCommitPanel, _rbCommitDirect;
        private readonly CheckBox _chkHotkey;
        private readonly NumericUpDown _numSensitivity;
        private readonly Timer _timer;
        private bool _loading;
        private string _lastModelRender = "";

        public VoicePage(MainForm form) : base(form)
        {
            _loading = true;
            _settings = VoiceSettings.Load();

            HeroPanel hero = new HeroPanel(P, "语音输入", "用声音代替打字：Sherpa 离线流式识别，或豆包在线识别；支持整段上屏与直接上屏。");
            hero.Width = 700;
            Stack.Controls.Add(hero);

            // ── 识别引擎 ──────────────────────────────────────────────
            CardPanel engine = NewCard(330);
            AddLabel(engine, "识别引擎", 12f, true, P.Text, 24, 18);
            _rbOffline = new RadioButton
            {
                Text = "离线 · Sherpa 480ms（推荐，开箱可用）", AutoSize = true, Location = new Point(24, 56),
                Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold), ForeColor = P.Text, BackColor = Color.Transparent,
                Checked = _settings.Engine == VoiceInfo.EngineOffline, Cursor = Cursors.Hand
            };
            engine.Controls.Add(_rbOffline);
            AddLabel(engine, "完全在本机运行，无需联网与 API Key；中英混合识别，自动标点。", 9f, false, P.Muted, 46, 84);
            _rbOfficial = new RadioButton
            {
                Text = "豆包在线 · 官方 API（需填写自己的 API Key）", AutoSize = true, Location = new Point(24, 118),
                Font = new Font("Microsoft YaHei UI", 10f), ForeColor = P.Text, BackColor = Color.Transparent,
                Checked = _settings.Engine == VoiceInfo.EngineDoubaoOfficial, Cursor = Cursors.Hand
            };
            engine.Controls.Add(_rbOfficial);
            AddLabel(engine, "API Key", 9.5f, false, P.Muted, 46, 152);
            _txtApiKey = new TextBox
            {
                Location = new Point(112, 148), Size = new Size(300, 26),
                BackColor = P.Surface, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle,
                UseSystemPasswordChar = true, Font = new Font("Consolas", 9.5f)
            };
            engine.Controls.Add(_txtApiKey);
            _btnSaveKey = new GhostButton(P, "保存 Key");
            AddButton(engine, _btnSaveKey, 420, 146, 96, 30);
            _keyNote = AddLabel(engine, "", 9f, false, P.Muted, 46, 180);
            _rbFree = new RadioButton
            {
                Text = "豆包在线 · 免 Key 实验通道（无需 API Key）", AutoSize = true, Location = new Point(24, 206),
                Font = new Font("Microsoft YaHei UI", 10f), ForeColor = P.Muted, BackColor = Color.Transparent,
                Checked = _settings.Engine == VoiceInfo.EngineDoubaoFree, Cursor = Cursors.Hand
            };
            _rbFree.ForeColor = P.Text;
            engine.Controls.Add(_rbFree);
            AddWrap(engine, "免 Key 通道自动注册临时设备并直连豆包同传语音识别，可能随时调整或限流；失败时请改用官方 API 或离线引擎。", 9f, false, P.Muted, 46, 234, 600);
            AddWrap(engine, "离线引擎完全在本机运行；两种豆包在线引擎需要联网，会把音频发送到豆包服务器。选择即时生效，下一次录音使用新引擎。", 9f, false, P.Muted, 24, 266, 620);
            _rbOffline.CheckedChanged += delegate
            {
                if (_loading || !_rbOffline.Checked) return;
                _settings.Engine = VoiceInfo.EngineOffline;
                SaveSettings();
            };
            _rbOfficial.CheckedChanged += delegate
            {
                if (_loading || !_rbOfficial.Checked) return;
                _settings.Engine = VoiceInfo.EngineDoubaoOfficial;
                SaveSettings();
                UpdateKeyUi();
            };
            _rbFree.CheckedChanged += delegate
            {
                if (_loading || !_rbFree.Checked) return;
                _settings.Engine = VoiceInfo.EngineDoubaoFree;
                SaveSettings();
                UpdateKeyUi();
            };
            _btnSaveKey.Click += delegate { SaveApiKey(); };
            _txtApiKey.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    SaveApiKey();
                }
            };

            // ── 离线模型 ──────────────────────────────────────────────
            CardPanel model = NewCard(322);
            AddLabel(model, "离线语音模型", 12f, true, P.Text, 24, 18);
            _modelStatus = AddLabel(model, "", 11.5f, true, P.Text, 24, 54);
            _modelDetail = AddWrap(model, "", 9f, false, P.Muted, 24, 84, 620);
            _progress = new VoiceProgress(P) { Location = new Point(24, 148), Size = new Size(560, 14), Visible = false };
            model.Controls.Add(_progress);
            _btnDownload = new AccentButton(P, "下载离线模型");
            AddButton(model, _btnDownload, 24, 178, 160);
            _btnCancel = new GhostButton(P, "取消");
            AddButton(model, _btnCancel, 196, 178, 96);
            _btnDelete = new GhostButton(P, "删除模型");
            AddButton(model, _btnDelete, 304, 178, 116);
            _btnFolder = new GhostButton(P, "打开模型文件夹");
            AddButton(model, _btnFolder, 432, 178, 166);
            AddWrap(model, "下载优先走 CNB 镜像，失败后自动回退 GitHub；完成后校验文件大小与 SHA-256，再用内置 7z 解压并只保留模型文件（encoder / decoder / joiner 与 tokens.txt）。模型约 557 MB（解压后约 588 MB），不随安装包分发。下载过程中可以离开本页，任务会在设置中心内继续。", 9f, false, P.Muted, 24, 232, 620);

            _btnDownload.Click += delegate
            {
                VoiceModelDownloader d = VoiceModelDownloader.Current;
                if (d.IsBusy) return;
                if (VoiceModels.IsInstalled())
                {
                    if (MessageBox.Show(Form, "离线模型已安装。重新下载会替换现有模型，期间仍可继续使用旧模型；是否继续？", "重新下载离线模型", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                        return;
                }
                d.Start();
                RefreshModelUi(true);
            };
            _btnCancel.Click += delegate { VoiceModelDownloader.Current.Cancel(); _lastModelRender = ""; RefreshModelUi(true); };
            _btnDelete.Click += delegate
            {
                VoiceModelDownloader d = VoiceModelDownloader.Current;
                if (d.IsBusy) return;
                if (MessageBox.Show(Form, "将删除已下载的离线模型（不会删除设置）。之后需要重新下载才能使用离线语音输入。继续？", "删除离线模型", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    return;
                VoiceModelDownloader.DeleteInstalled();
                _lastModelRender = "";
                RefreshModelUi(true);
            };
            _btnFolder.Click += delegate
            {
                try
                {
                    Directory.CreateDirectory(VoicePaths.ModelsDir);
                    Process.Start("explorer.exe", "\"" + VoicePaths.ModelsDir + "\"");
                }
                catch (Exception ex)
                {
                    Form.ShowError("无法打开文件夹", ex.Message);
                }
            };

            // ── 全局热键与灵敏度 ─────────────────────────────────────
            CardPanel hotkey = NewCard(336);
            AddLabel(hotkey, "全局热键与识别灵敏度", 12f, true, P.Text, 24, 18);
            _chkHotkey = new CheckBox
            {
                Text = "启用全局热键（默认 Ctrl+Alt+V）", AutoSize = true, Location = new Point(24, 54),
                Font = new Font("Microsoft YaHei UI", 10f), ForeColor = P.Text, BackColor = Color.Transparent,
                UseVisualStyleBackColor = false, Checked = _settings.HotkeyEnabled, Cursor = Cursors.Hand
            };
            hotkey.Controls.Add(_chkHotkey);
            AddLabel(hotkey, "当前热键", 9.5f, false, P.Muted, 24, 98);
            _btnHotkey = new GhostButton(P, _settings.Hotkey);
            _btnHotkey.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            AddButton(hotkey, _btnHotkey, 104, 88, 190, 34);
            _btnHotkey.Enabled = _settings.HotkeyEnabled;
            _btnHotkey.Click += delegate
            {
                using (HotkeyCaptureDialog dlg = new HotkeyCaptureDialog(P, _settings.Hotkey))
                {
                    if (dlg.ShowDialog(Form) != DialogResult.OK) return;
                    _settings.Hotkey = VoiceHotkeys.Format(dlg.Result);
                    _btnHotkey.Text = _settings.Hotkey;
                    SaveSettings();
                }
            };
            AddWrap(hotkey, "按一次热键（或点状态条上的麦克风）开始录音；再按一次热键，或点悬浮窗上的「停止」，立即结束本次录音并上屏。上屏方式见下方「上屏方式」。", 9f, false, P.Muted, 24, 138, 620);
            AddLabel(hotkey, "识别灵敏度（1–10，默认 5）", 9.5f, true, P.Text, 24, 212);
            _numSensitivity = new NumericUpDown
            {
                Minimum = 1, Maximum = 10, Value = Math.Max(1, Math.Min(10, _settings.Sensitivity)),
                Location = new Point(248, 208), Size = new Size(70, 26),
                BackColor = P.Surface, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle
            };
            hotkey.Controls.Add(_numSensitivity);
            AddWrap(hotkey, "流式解码同时保留的候选路径数（max_active_paths）。数字越大越准确，也越耗 CPU；推荐 5，听不清时可适当调高。", 9f, false, P.Muted, 24, 246, 620);
            _savedNote = AddLabel(hotkey, "更改会自动保存，并在下一次录音时生效。", 9f, false, P.Muted, 24, 296);

            _chkHotkey.CheckedChanged += delegate
            {
                if (_loading) return;
                _settings.HotkeyEnabled = _chkHotkey.Checked;
                _btnHotkey.Enabled = _chkHotkey.Checked;
                SaveSettings();
            };
            _numSensitivity.ValueChanged += delegate
            {
                if (_loading) return;
                _settings.Sensitivity = (int)_numSensitivity.Value;
                SaveSettings();
            };

            // ── 上屏方式 ─────────────────────────────────────────────
            CardPanel commit = NewCard(232);
            AddLabel(commit, "上屏方式", 12f, true, P.Text, 24, 18);
            _rbCommitPanel = new RadioButton
            {
                Text = "整段上屏（默认）", AutoSize = true, Location = new Point(24, 54),
                Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold), ForeColor = P.Text, BackColor = Color.Transparent,
                Checked = _settings.CommitMode != VoiceInfo.CommitDirect, Cursor = Cursors.Hand
            };
            commit.Controls.Add(_rbCommitPanel);
            AddWrap(commit, "识别中文字只显示在悬浮预览窗里；结束录音后，把最终整段文字一次性输入当前窗口。", 9f, false, P.Muted, 46, 82, 600);
            _rbCommitDirect = new RadioButton
            {
                Text = "直接上屏", AutoSize = true, Location = new Point(24, 126),
                Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold), ForeColor = P.Text, BackColor = Color.Transparent,
                Checked = _settings.CommitMode == VoiceInfo.CommitDirect, Cursor = Cursors.Hand
            };
            commit.Controls.Add(_rbCommitDirect);
            AddWrap(commit, "边说边把已经稳定的文字输入当前窗口，结束时自动补齐剩余文字，无需再点「完成」；适合口述长句。识别中途被改写的少量文字可能无法收回，悬浮窗只显示已输入字数，不再重复显示识别文字。", 9f, false, P.Muted, 46, 154, 600);
            _rbCommitPanel.CheckedChanged += delegate
            {
                if (_loading || !_rbCommitPanel.Checked) return;
                _settings.CommitMode = VoiceInfo.CommitPanel;
                SaveSettings();
            };
            _rbCommitDirect.CheckedChanged += delegate
            {
                if (_loading || !_rbCommitDirect.Checked) return;
                _settings.CommitMode = VoiceInfo.CommitDirect;
                SaveSettings();
            };

            // ── 使用说明 ─────────────────────────────────────────────
            CardPanel usage = NewCard(300);
            AddLabel(usage, "使用说明", 12f, true, P.Text, 24, 18);
            AddWrap(usage,
                "① 首次使用：选一个引擎。离线引擎需先在本页下载模型（约 557 MB，解压后约 588 MB）；豆包官方 API 需填写自己的 API Key；免 Key 通道无需填写。\r\n" +
                "② 开始：按一次全局热键，或点状态条上的麦克风按钮 / 托盘菜单「语音输入」。\r\n" +
                "③ 识别中：对着麦克风说话，整段上屏时实时预览显示在不会抢走焦点的悬浮窗里，直接上屏时悬浮窗只显示已输入进度；点悬浮窗上的「停止」可立即结束本次录音。\r\n" +
                "④ 上屏：整段上屏（默认）在结束时一次性把整段文字输入当前窗口；直接上屏则边说边输入稳定文字，结束时补齐剩余。\r\n" +
                "⑤ 结束：再按一次热键或点悬浮窗「停止」结束录音并上屏；已输入到窗口的文字不会回删。\r\n" +
                "⑥ 在线引擎会把音频发送到豆包服务器。语音由随输入法服务启动的 BambooVoice.exe 提供；服务未运行时，热键与状态条按钮会提示语音服务未就绪。",
                9f, false, P.Muted, 24, 52, 620);

            _loading = false;
            RefreshModelUi(true);
            UpdateKeyUi();
            _timer = new Timer();
            _timer.Interval = 400;
            _timer.Tick += delegate { RefreshModelUi(false); };
            _timer.Start();

            AutoFlowAll();
        }

        /// <summary>「恢复本页默认」：把 voice.json 的全部设置写回内置默认值（含清空已保存的 API Key）。</summary>
        public override bool SupportsResetDefaults { get { return true; } }

        public override void ResetDefaults()
        {
            VoiceSettings.Defaults().Save();
        }

        private void SaveSettings()
        {
            try
            {
                _settings.Save();
                _savedNote.ForeColor = P.Muted;
                _savedNote.Text = "已自动保存（" + DateTime.Now.ToString("HH:mm:ss") + "），更改在下一次录音时生效。";
            }
            catch (Exception ex)
            {
                _savedNote.ForeColor = ThemeUi.ErrorColor(P);
                _savedNote.Text = "保存失败：" + ex.Message;
            }
        }

        /// <summary>引擎/Key 变化后刷新 API Key 输入行的可用状态与说明。</summary>
        private void UpdateKeyUi()
        {
            bool official = _rbOfficial.Checked;
            _txtApiKey.Enabled = official;
            _btnSaveKey.Enabled = official;
            string key = "";
            try { key = VoiceSecrets.Unprotect(_settings.DoubaoApiKeyProtected).Trim(); }
            catch { key = ""; }
            _keyNote.ForeColor = P.Muted;
            if (key.Length > 0)
                _keyNote.Text = "已保存 API Key（当前用户 DPAPI 加密）；留空并保存不会覆盖它。";
            else
                _keyNote.Text = official ? "尚未填写：粘贴火山引擎语音识别服务的 API Key 后保存。" : "仅「官方 API」引擎需要 API Key。";
        }

        private void SaveApiKey()
        {
            string key = _txtApiKey.Text.Trim();
            if (key.Length == 0)
            {
                string existing = "";
                try { existing = VoiceSecrets.Unprotect(_settings.DoubaoApiKeyProtected).Trim(); }
                catch { }
                _keyNote.ForeColor = existing.Length > 0 ? P.Muted : ThemeUi.ErrorColor(P);
                _keyNote.Text = existing.Length > 0 ? "未输入新的 Key，保留已保存的 API Key。" : "请先粘贴 API Key，再点「保存 Key」。";
                return;
            }
            string stored = VoiceSecrets.Protect(key);
            if (stored.Length == 0)
            {
                _keyNote.ForeColor = ThemeUi.ErrorColor(P);
                _keyNote.Text = "无法加密保存 API Key（DPAPI 不可用），请重试。";
                return;
            }
            _settings.DoubaoApiKeyProtected = stored;
            SaveSettings();
            _txtApiKey.Text = "";
            UpdateKeyUi();
            _keyNote.Text = "API Key 已保存（当前用户 DPAPI 加密），下一次录音生效。";
        }

        private void RefreshModelUi(bool force)
        {
            VoiceModelDownloader d = VoiceModelDownloader.Current;
            VoiceDownloadStage stage = d.Stage;
            bool busy = d.IsBusy;
            bool installed = VoiceModels.IsInstalled();
            string key = stage + "|" + d.Bytes + "|" + d.Message + "|" + installed;
            if (!force && key == _lastModelRender) return;
            _lastModelRender = key;

            _progress.Visible = busy;
            _progress.Value = busy ? (int)Math.Round(d.Progress * 100) : 0;

            if (busy)
            {
                if (stage == VoiceDownloadStage.Downloading)
                {
                    _modelStatus.Text = "正在下载离线模型（" + (d.Source.Length > 0 ? d.Source : "准备中") + "）";
                    _modelDetail.Text = VoiceInfo.FormatBytes(d.Bytes) + " / " + VoiceInfo.FormatBytes(d.Total) + " · " + Math.Round(d.Progress * 100) + "%";
                }
                else
                {
                    _modelStatus.Text = stage == VoiceDownloadStage.Verifying ? "正在校验模型完整性…" : "正在解压模型（约 588 MB，请稍候）…";
                    _modelDetail.Text = "安装位置：" + VoicePaths.ModelDir;
                }
            }
            else if (stage == VoiceDownloadStage.Failed)
            {
                _modelStatus.Text = "离线模型尚未就绪";
                _modelDetail.Text = d.Message + " 可点击「重试下载」重新开始。安装位置：" + VoicePaths.ModelDir;
            }
            else if (installed)
            {
                _modelStatus.Text = "离线模型已安装，可以使用";
                _modelDetail.Text = "sherpa-onnx x-asr 480ms 流式 Zipformer · 中英 + 标点 · 安装位置：" + VoicePaths.ModelDir;
            }
            else
            {
                _modelStatus.Text = "尚未安装离线模型";
                _modelDetail.Text = "下载约 557 MB，解压后约 588 MB · 安装位置：" + VoicePaths.ModelDir;
            }

            _btnDownload.Enabled = !busy;
            _btnCancel.Enabled = busy;
            _btnDelete.Enabled = installed && !busy;
            string text = busy ? "正在下载…" : (installed ? "重新下载" : (stage == VoiceDownloadStage.Failed ? "重试下载" : "下载离线模型"));
            if (_btnDownload.Text != text) _btnDownload.Text = text;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _timer != null)
            {
                try { _timer.Stop(); _timer.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
    }
}
