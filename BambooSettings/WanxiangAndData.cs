using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace BambooIME
{
    public class WanxiangPage : BambooPage
    {
        private readonly ProfileInfo _info;
        private Label _modelStatus, _modelDetail;
        private VoiceProgress _modelProgress;
        private Button _btnModelDownload, _btnModelCancel, _btnModelDelete;
        private Timer _modelTimer;
        private string _modelTarget;
        private string _lastModelRender = "";
        private Label _updateStatus;

        public WanxiangPage(MainForm form) : base(form)
        {
            string active = DataStore.GetActiveProfile(Form.State);
            List<ProfileInfo> profiles = DataStore.GetProfiles();
            foreach (ProfileInfo p in profiles) if (p.Id == active) { _info = p; break; }
            if (_info == null)
            {
                CardPanel none = NewCard(140);
                AddLabel(none, "没有找到当前输入方案", 13f, true, P.Text, 24, 24);
                AddWrap(none, "请先在“方案管理”页面导入或启用一个方案。", 9.5f, false, P.Muted, 24, 64, 560);
                return;
            }
            if (_info.Id != DataStore.DefaultProfile)
            {
                CardPanel notice = NewCard(86);
                AddWrap(notice, "当前启用的是“" + _info.Name + "”，不是预装的 wanxiang-base。以下调节作用于当前启用方案。", 9.5f, false, P.Muted, 24, 22, 580);
            }

            CardPanel about = NewCard(174);
            AddLabel(about, "方案信息", 9.5f, false, P.Muted, 24, 18);
            AddLabel(about, _info.Name, 15f, true, P.Text, 24, 40);
            string meta = "方案 ID：" + _info.Id;
            if (!string.IsNullOrEmpty(_info.Version)) meta += "　·　版本 " + _info.Version;
            if (!string.IsNullOrEmpty(_info.License)) meta += "　·　" + _info.License;
            meta += "　·　" + _info.SchemaCount + " 个方案定义";
            AddLabel(about, meta, 9f, false, P.Muted, 24, 74);
            AddWrap(about, string.IsNullOrEmpty(_info.Description) ? "独立输入方案文件夹。" : _info.Description, 9.5f, false, P.Muted, 24, 100, 520);
            Button openFolder = new GhostButton(P, "打开方案文件夹");
            AddButton(about, openFolder, 520, 30, 136);
            Button wizard = new GhostButton(P, "打开输入配置向导");
            AddButton(about, wizard, 520, 74, 136);
            about.Resize += delegate
            {
                openFolder.Left = Math.Max(300, about.Width - openFolder.Width - 24);
                wizard.Left = Math.Max(300, about.Width - wizard.Width - 24);
            };
            openFolder.Click += delegate { RimeBridge.OpenFolder(_info.DirectoryPath); };
            wizard.Click += delegate { Form.Navigate(2); };

            BuildUpdateCard();

            // ── 万象模型（n16k）───────────────────────────────────────
            // 模型跟着当前启用的方案包走：只有 wanxiang-base / wanxiang-pro 使用万象 LTS 语法模型，
            // 其它方案显示提示并禁用下载，避免把模型放进不相干的方案目录。
            _modelTarget = WanxiangModel.TargetPath(DataStore.Root, _info.Id);
            CardPanel model = NewCard(334);
            AddLabel(model, "万象模型", 12f, true, P.Text, 24, 18);
            AddWrap(model, "万象 LTS 语法模型（" + WanxiangModel.FileName + "，约 366 MB）配合方案的 grammar 设置，让长句输入更顺、更容易成句联想；不随安装包分发，不下载也不影响基本打字。下载前会同时探测 CNB 与 GitHub 两端，先试响应更快的一端，失败自动换另一端；文件保存到当前启用方案包的目录。", 9.5f, false, P.Muted, 24, 52, 600);
            _modelStatus = AddLabel(model, "", 11f, true, P.Text, 24, 124);
            _modelDetail = AddWrap(model, "", 9f, false, P.Muted, 24, 150, 620);
            _modelProgress = new VoiceProgress(P) { Location = new Point(24, 218), Size = new Size(560, 14), Visible = false };
            model.Controls.Add(_modelProgress);
            _btnModelDownload = new AccentButton(P, "下载万象模型");
            AddButton(model, _btnModelDownload, 24, 244, 160);
            _btnModelCancel = new GhostButton(P, "取消");
            AddButton(model, _btnModelCancel, 196, 244, 96);
            _btnModelDelete = new GhostButton(P, "删除模型");
            AddButton(model, _btnModelDelete, 304, 244, 116);
            AddWrap(model, "下载完成后请点本页上方「重新部署」或重启输入法后生效；本页不会自动部署。", 9f, false, P.Muted, 24, 292, 620);

            _btnModelDownload.Click += delegate
            {
                WanxiangModelDownloader d = WanxiangModelDownloader.Current;
                if (d.IsBusy || _modelTarget == null) return;
                if (File.Exists(_modelTarget))
                {
                    long have = 0;
                    try { have = new FileInfo(_modelTarget).Length; } catch { }
                    if (MessageBox.Show(Form, "万象模型已下载（" + DataStore.FormatBytes(have) + "）。重新下载会替换现有文件，是否继续？", "重新下载万象模型", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                        return;
                }
                d.Start(_modelTarget);
                _lastModelRender = "";
                RefreshModelUi(true);
            };
            _btnModelCancel.Click += delegate
            {
                WanxiangModelDownloader.Current.Cancel();
                _lastModelRender = "";
                RefreshModelUi(true);
            };
            _btnModelDelete.Click += delegate
            {
                WanxiangModelDownloader d = WanxiangModelDownloader.Current;
                if (d.IsBusy || _modelTarget == null) return;
                if (MessageBox.Show(Form, "将删除已下载的万象语法模型（" + WanxiangModel.FileName + "）。删除后需要重新下载才能继续使用，是否继续？", "删除万象模型", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    return;
                try
                {
                    if (File.Exists(_modelTarget)) File.Delete(_modelTarget);
                    d.Dismiss();
                }
                catch (Exception ex)
                {
                    Form.ShowError("删除万象模型失败", ex.Message);
                }
                _lastModelRender = "";
                RefreshModelUi(true);
            };

            _lastModelRender = "";
            RefreshModelUi(true);
            _modelTimer = new Timer();
            _modelTimer.Interval = 400;
            _modelTimer.Tick += delegate { RefreshModelUi(false); };
            _modelTimer.Start();

            CardPanel size = NewCard(160);
            AddLabel(size, "候选词个数", 12f, true, P.Text, 24, 18);
            AddWrap(size, "写入 default.custom.yaml 的 menu/page_size。该 default 配置被当前输入法共享，修改后需重新部署。", 9.5f, false, P.Muted, 24, 54, 580);
            int currentSize = ReadPageSize(_info.DirectoryPath);
            NumericUpDown count = new NumericUpDown
            {
                Minimum = 3, Maximum = 10, Value = Math.Max(3, Math.Min(10, currentSize)), Location = new Point(24, 100), Size = new Size(82, 30),
                Font = new Font("Microsoft YaHei UI", 10f), BackColor = P.SurfaceAlt, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle
            };
            size.Controls.Add(count);
            AddLabel(size, "个 / 页", 9.5f, false, P.Muted, 114, 106);
            Button apply = new AccentButton(P, "保存并重新部署");
            AddButton(size, apply, 214, 98, 160);
            apply.Click += delegate
            {
                ToolResult result = new ToolResult();
                int value = (int)count.Value;
                RunBusy(Form, delegate { result = RimeBridge.ApplyPageSize(value, DataStore.LoadState()); });
                if (result.Ok)
                {
                    Form.ShowInfo("候选数量已保存", "每页候选词个数已设置为 " + value + "，并完成重新部署。");
                    Form.RequestReload();
                }
                else Form.ShowError("候选数量保存失败", result.ToMessage());
            };

            if (_info.Id == WanxiangCatalog.BaseId || _info.Id == WanxiangCatalog.ProId)
            {
                string tuningSchema = _info.Id == WanxiangCatalog.BaseId ? "wanxiang" : WanxiangCatalog.DetectProSchemaId(_info.DirectoryPath);
                if (!string.IsNullOrEmpty(tuningSchema) && YamlStore.SchemaExists(_info.DirectoryPath, tuningSchema))
                    BuildTuningCard(tuningSchema);
            }

            string switchSchema = YamlStore.CurrentSchemaId(_info.DirectoryPath);
            if (string.IsNullOrEmpty(switchSchema)) switchSchema = _info.SchemaId;
            List<SchemaSwitchDef> switchDefs = SchemaSwitches.Read(_info.DirectoryPath, switchSchema);
            CardPanel switches = NewCard(152 + switchDefs.Count * 46);
            AddLabel(switches, "方案开关", 12f, true, P.Text, 24, 18);
            AddWrap(switches, "自动识别当前方案（" + switchSchema + "）schema 顶层的 switches。点击状态按钮切换；修改写入 " +
                switchSchema + ".custom.yaml 的 switches/@序号/reset，并重新部署。", 9f, false, P.Muted, 24, 52, 600);
            int y = 108;
            if (switchDefs.Count == 0)
            {
                AddLabel(switches, "当前方案没有在顶层 schema 中声明 switches。", 9.5f, false, P.Muted, 24, y);
            }
            else
            {
                foreach (SchemaSwitchDef def in switchDefs)
                {
                    SchemaSwitchDef item = def;
                    Label dot = new Label { Text = "●", AutoSize = true, ForeColor = P.Accent, BackColor = Color.Transparent, Font = new Font("Microsoft YaHei UI", 7f), Location = new Point(26, y + 5) };
                    switches.Controls.Add(dot);
                    AddLabel(switches, def.Title, 9.5f, true, P.Text, 46, y);
                    AddLabel(switches, def.Detail, 8.5f, false, P.Muted, 46, y + 21);
                    Button stateButton = new GhostButton(P, "状态：" + def.Label);
                    AddButton(switches, stateButton, 470, y - 2, 180, 34);
                    stateButton.Click += delegate { ClickSchemaSwitch(stateButton, switchSchema, item); };
                    y += 46;
                }
            }

            CardPanel quick = NewCard(140);
            AddLabel(quick, "快捷入口", 12f, true, P.Text, 24, 18);
            Button theme = new GhostButton(P, "更换主题");
            AddButton(quick, theme, 24, 64, 120);
            theme.Click += delegate { Form.Navigate(3); };
            Button restart = new AccentButton(P, "重新部署");
            AddButton(quick, restart, 156, 64, 120);
            restart.Click += delegate { RunBusy(Form, delegate { DeployNow(); }); };
            Button config = new GhostButton(P, "打开 default.custom.yaml");
            AddButton(quick, config, 288, 64, 208);
            config.Click += delegate
            {
                string file = Path.Combine(_info.DirectoryPath, "default.custom.yaml");
                if (File.Exists(file)) RimeBridge.OpenUrl(file); else RimeBridge.OpenFolder(_info.DirectoryPath);
            };

            CardPanel note = NewCard(110);
            AddWrap(note, "预装 wanxiang-base 来自万象拼音官方 v18.4.2 基础版（经 CNB 下载）；来源与许可见方案目录中的 bamboo-package.json 及原始文件。主题定义与迁移数据保存在同一个 BambooIME 数据根。", 9f, false, P.Muted, 24, 22, 580);
        }

        private void BuildUpdateCard()
        {
            string bundled = Path.Combine(DataStore.InstallDir, "seed", "profiles", WanxiangCatalog.BaseId);
            WanxiangUpdateInfo info = WanxiangUpdates.Check(_info.Id, _info.DirectoryPath, bundled);
            if (info == null) return;

            CardPanel card = NewCard(174);
            AddLabel(card, "方案包更新", 9.5f, false, P.Muted, 24, 16);
            string name = info.IsPro ? "万象 Pro" : "万象基础版";
            AddLabel(card, "发现新版本 " + name + " v" + info.AvailableVersion + "（当前 v" + info.InstalledVersion + "）", 12f, true, P.Text, 24, 38);
            if (info.IsPro)
                AddWrap(card, "更新会重新下载 Pro 辅助码包，并优先带入上次保存的选择。写入前会停止竹韵服务、完整备份并校验方案，保留用户词库与自定义配置。", 9f, false, P.Muted, 24, 70, 600);
            else
                AddWrap(card, "更新为安装包内置的新版基础方案。更新前会停止竹韵服务、完整备份并校验当前方案；保留 custom、用户词库与个人设置，不改动原版 Rime。", 9f, false, P.Muted, 24, 70, 600);
            Button action = new AccentButton(P, info.IsPro ? "去更新" : "备份并更新");
            AddButton(card, action, 24, 118, 160);
            _updateStatus = AddWrap(card, "", 8.5f, false, P.Muted, 198, 128, 430);
            action.Click += delegate
            {
                if (info.IsPro)
                {
                    Form.WanxiangProUpdateRequested = true;
                    Form.Navigate(2);
                    return;
                }
                string confirm = "将把 wanxiang-base 从 v" + info.InstalledVersion + " 更新到 v" + info.AvailableVersion + "。\r\n\r\n" +
                    "更新前会停止竹韵 WeaselServer 与 BambooVoice，等待它们退出后完整备份当前方案并逐一校验；随后替换内置方案文件并重新部署。\r\n\r\n" +
                    "custom、用户词库与个人设置会保留；原版 Rime 服务不会改动。更新期间输入法会短暂不可用。\r\n\r\n是否继续？";
                if (MessageBox.Show(Form, confirm, "更新万象基础版", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                WanxiangBaseOutcome outcome = null;
                WanxiangBaseUpdateFlow flow = new WanxiangBaseUpdateFlow();
                flow.Status = delegate(string text)
                {
                    if (_updateStatus != null && !_updateStatus.IsDisposed) _updateStatus.Text = text;
                    Application.DoEvents();
                };
                RunBusy(Form, delegate { outcome = flow.Update(bundled); });
                if (outcome != null && outcome.Ok)
                {
                    Form.ShowInfo("万象基础版已更新", "已更新到 v" + info.AvailableVersion + " 并完成重新部署。\r\n\r\n更新前的完整备份：" + outcome.BackupDir);
                    Form.RequestReload();
                    return;
                }
                string message = outcome == null ? "未知错误" : (string.IsNullOrEmpty(outcome.Stage) ? "" : "阶段：" + outcome.Stage + "\r\n") + outcome.Error;
                if (outcome != null && outcome.Restored) message += "\r\n\r\n已自动恢复更新前的方案包。";
                if (outcome != null && !string.IsNullOrEmpty(outcome.BackupDir)) message += "\r\n\r\n更新前备份：" + outcome.BackupDir;
                Form.ShowError("更新万象基础版未完成", message);
                Form.RequestReload();
            };
        }

        private void BuildTuningCard(string schemaId)
        {
            WanxiangTuningState state = WanxiangTuning.Read(_info.DirectoryPath, schemaId);
            CardPanel tuning = NewCard(566);
            AddLabel(tuning, "万象设置", 12f, true, P.Text, 24, 18);
            AddWrap(tuning, "Android 万象拼音风格的常用开关。写入 " + schemaId + ".custom.yaml 的 patch，只作用于当前方案。", 9.5f, false, P.Muted, 24, 52, 600);

            CheckBox autoFreq = TuningCheck("自动调频", state.EnableUserDict, 24, 98);
            autoFreq.Width = 160;
            tuning.Controls.Add(autoFreq);
            AddLabel(tuning, "按历史选词调整候选顺序（enable_user_dict）", 9f, false, P.Muted, 160, 101);

            CheckBox context = TuningCheck("上下文联想", state.ContextualSuggestions, 24, 130);
            context.Width = 160;
            tuning.Controls.Add(context);
            AddLabel(tuning, "在输入时给出模型上下文提示（contextual_suggestions）", 9f, false, P.Muted, 160, 133);

            AddLabel(tuning, "进阶设置", 9.5f, true, P.Text, 24, 170);
            CheckBox completion = TuningCheck("候选词补全", state.EnableCompletion, 24, 200);
            completion.Width = 160;
            tuning.Controls.Add(completion);
            AddLabel(tuning, "为不完整编码补全候选词（enable_completion）", 9f, false, P.Muted, 160, 203);

            AddLabel(tuning, "模糊音（可多选）", 9.5f, true, P.Text, 24, 240);
            AddLabel(tuning, "写成 speller/algebra 引用，排在编码与辅助码之前；保留原有双拼与辅助码选择。", 9f, false, P.Muted, 24, 266);
            List<KeyValuePair<CheckBox, string>> fuzzy = new List<KeyValuePair<CheckBox, string>>();
            for (int i = 0; i < WanxiangTuning.FuzzyNames.Length; i++)
            {
                string name = WanxiangTuning.FuzzyNames[i];
                CheckBox box = TuningCheck(WanxiangTuning.FuzzyLabels[i], state.Fuzzy.Contains(name), 24 + (i % 2) * 320, 300 + (i / 2) * 32);
                box.Width = 160;
                box.AutoSize = false;
                tuning.Controls.Add(box);
                fuzzy.Add(new KeyValuePair<CheckBox, string>(box, name));
            }

            Button save = new AccentButton(P, "保存并重新部署");
            AddButton(tuning, save, 24, 482, 190);
            Button openPatch = new GhostButton(P, "打开补丁文件");
            AddButton(tuning, openPatch, 226, 482, 170);
            AddLabel(tuning, "保存前自动备份原补丁；写入后由 WeaselDeployer 重新部署。", 9f, false, P.Muted, 24, 528);

            save.Click += delegate
            {
                WanxiangTuningState wanted = new WanxiangTuningState
                {
                    EnableUserDict = autoFreq.Checked,
                    ContextualSuggestions = context.Checked,
                    EnableCompletion = completion.Checked
                };
                foreach (KeyValuePair<CheckBox, string> pair in fuzzy)
                    if (pair.Key.Checked) wanted.Fuzzy.Add(pair.Value);
                bool saved = false;
                string backup = null, saveError = null;
                ToolResult deployed = new ToolResult();
                RunBusy(Form, delegate
                {
                    saved = WanxiangTuning.Save(_info.DirectoryPath, schemaId, wanted, out backup, out saveError);
                    if (saved) deployed = RimeBridge.Deploy();
                });
                if (!saved)
                {
                    Form.ShowError("万象设置保存失败", saveError ?? "未知错误");
                    return;
                }
                if (!deployed.Ok)
                {
                    Form.ShowError("补丁已保存，但重新部署失败", "已写入 " + schemaId + ".custom.yaml" + (backup != null ? "\r\n原文件备份：" + backup : "") + "\r\n\r\n" + deployed.ToMessage());
                    Form.RequestReload();
                    return;
                }
                Form.ShowInfo("万象设置已保存", "开关与模糊音已写入 " + schemaId + ".custom.yaml，并完成重新部署。" + (backup != null ? "\r\n原文件备份：" + backup : ""));
                Form.RequestReload();
            };
            openPatch.Click += delegate
            {
                string file = Path.Combine(_info.DirectoryPath, schemaId + ".custom.yaml");
                if (File.Exists(file)) RimeBridge.OpenUrl(file); else RimeBridge.OpenFolder(_info.DirectoryPath);
            };
        }

        private void ClickSchemaSwitch(Button anchor, string schemaId, SchemaSwitchDef def)
        {
            if (def.IsBool)
            {
                ApplySchemaSwitch(schemaId, def, def.Reset == 0 ? 1 : 0);
                return;
            }
            ContextMenuStrip menu = new ContextMenuStrip();
            for (int i = 0; i < def.Options.Count; i++)
            {
                int option = i;
                ToolStripMenuItem item = new ToolStripMenuItem(def.LabelFor(i));
                item.Checked = i == def.Reset;
                item.Click += delegate { ApplySchemaSwitch(schemaId, def, option); };
                menu.Items.Add(item);
            }
            menu.Show(anchor, new Point(0, anchor.Height));
        }

        private void ApplySchemaSwitch(string schemaId, SchemaSwitchDef def, int value)
        {
            string backup = null, error = null;
            ToolResult result = new ToolResult();
            RunBusy(Form, delegate { result = SchemaSwitches.Apply(_info.DirectoryPath, schemaId, def.Index, value, out backup, out error); });
            if (!string.IsNullOrEmpty(error))
            {
                Form.ShowError("方案开关保存失败", error);
                return;
            }
            if (!result.Ok)
            {
                Form.ShowError("开关已保存，但重新部署失败",
                    "已写入 " + schemaId + ".custom.yaml 的 switches/@" + def.Index + "/reset: " + value +
                    (backup != null ? "\r\n原补丁备份：" + backup : "") + "\r\n\r\n" + result.ToMessage());
                Form.RequestReload();
                return;
            }
            Form.ShowInfo("方案开关已更新", def.Title + " → " + def.LabelFor(value) + "\r\n已写入 " + schemaId + ".custom.yaml 并重新部署。" +
                (backup != null ? "\r\n原补丁备份：" + backup : ""));
            Form.RequestReload();
        }

        private CheckBox TuningCheck(string text, bool isChecked, int x, int y)
        {
            return new CheckBox
            {
                Text = text, Checked = isChecked, AutoSize = false, Size = new Size(160, 24), Location = new Point(x, y),
                Font = new Font("Microsoft YaHei UI", 9.5f), ForeColor = P.Text, BackColor = Color.Transparent,
                UseVisualStyleBackColor = false, Cursor = Cursors.Hand
            };
        }

        private static int ReadPageSize(string profileDir)
        {
            try
            {
                string file = Path.Combine(profileDir, "default.custom.yaml");
                if (File.Exists(file))
                {
                    Match m = Regex.Match(File.ReadAllText(file), @"menu/page_size\s*:\s*(\d+)");
                    if (m.Success) return int.Parse(m.Groups[1].Value);
                }
                file = Path.Combine(profileDir, "default.yaml");
                if (File.Exists(file))
                {
                    Match m = Regex.Match(File.ReadAllText(file), @"(?s)menu\s*:\s*\r?\n(?:\s+[^\r\n]*\r?\n)*?\s+page_size\s*:\s*(\d+)");
                    if (m.Success) return int.Parse(m.Groups[1].Value);
                }
            }
            catch { }
            return 5;
        }

        /// <summary>
        /// 刷新「万象模型」卡片（n16k）。每 400ms 由 Timer 调用；只有内容变化时才改控件文本，
        /// 避免闪烁。下载线程不碰任何控件，所有显示都从这里读 WanxiangModelDownloader 的快照。
        /// </summary>
        private void RefreshModelUi(bool force)
        {
            if (_modelStatus == null) return;
            WanxiangModelDownloader d = WanxiangModelDownloader.Current;
            if (_modelTarget == null)
            {
                string unsupported = "unsupported|" + _info.Id;
                if (!force && unsupported == _lastModelRender) return;
                _lastModelRender = unsupported;
                _modelStatus.ForeColor = ThemeUi.ErrorColor(P);
                _modelStatus.Text = "当前方案不支持万象模型";
                _modelDetail.Text = "万象模型只随 wanxiang-base 与 wanxiang-pro 两个方案包使用。当前启用的是“" + _info.Name + "”（" + _info.Id + "），请先在「方案管理」切换到万象方案包，再回到本页下载。";
                _modelProgress.Visible = false;
                _btnModelDownload.Enabled = false;
                _btnModelCancel.Enabled = false;
                _btnModelDelete.Enabled = false;
                return;
            }

            WanxiangModelStage stage = d.Stage;
            bool busy = d.IsBusy;
            bool exists = false;
            long length = 0;
            try
            {
                FileInfo fi = new FileInfo(_modelTarget);
                exists = fi.Exists;
                if (exists) length = fi.Length;
            }
            catch { }
            string key = stage + "|" + d.Bytes + "|" + d.Total + "|" + d.Message + "|" + d.Source + "|" + d.Target + "|" + exists + "|" + length + "|" + _modelTarget;
            if (!force && key == _lastModelRender) return;
            _lastModelRender = key;

            _modelProgress.Visible = busy;
            _modelProgress.Value = busy ? (int)Math.Round(d.Progress * 100) : 0;
            _btnModelCancel.Enabled = busy;

            if (busy)
            {
                _modelStatus.ForeColor = P.Text;
                _btnModelDownload.Enabled = false;
                _btnModelDelete.Enabled = false;
                _btnModelDownload.Text = "正在下载…";
                if (stage == WanxiangModelStage.Probing)
                {
                    _modelStatus.Text = "正在探测下载源…";
                    _modelDetail.Text = "同时检测 CNB 与 GitHub 的响应速度，选择更快的一端下载；任一端失败会自动换另一端。";
                }
                else
                {
                    string source = d.Source.Length > 0 ? d.Source : "准备中";
                    _modelStatus.Text = "正在下载万象模型（" + source + "）";
                    if (d.Total > 0)
                        _modelDetail.Text = DataStore.FormatBytes(d.Bytes) + " / " + DataStore.FormatBytes(d.Total) + " · " + Math.Round(d.Progress * 100) + "%　保存位置：" + _modelTarget;
                    else if (d.Bytes > 0)
                        _modelDetail.Text = "已下载 " + DataStore.FormatBytes(d.Bytes) + "　保存位置：" + _modelTarget;
                    else
                        _modelDetail.Text = "正在连接 " + source + "…　保存位置：" + _modelTarget;
                }
            }
            else if (stage == WanxiangModelStage.Failed && d.Target == _modelTarget)
            {
                _modelStatus.ForeColor = ThemeUi.ErrorColor(P);
                _modelStatus.Text = "万象模型下载失败";
                _modelDetail.Text = d.Message + "　可点击「重试下载」重新开始。保存位置：" + _modelTarget;
                _btnModelDownload.Enabled = true;
                _btnModelDownload.Text = "重试下载";
                _btnModelDelete.Enabled = exists;
            }
            else if (exists)
            {
                _modelStatus.ForeColor = P.Text;
                _modelStatus.Text = "已下载万象模型（" + DataStore.FormatBytes(length) + "）";
                _modelDetail.Text = "保存位置：" + _modelTarget + "　请点本页上方「重新部署」或重启输入法后生效。";
                _btnModelDownload.Enabled = true;
                _btnModelDownload.Text = "重新下载";
                _btnModelDelete.Enabled = true;
            }
            else
            {
                _modelStatus.ForeColor = P.Text;
                _modelStatus.Text = "尚未下载万象模型（约 366 MB）";
                _modelDetail.Text = "保存位置：" + _modelTarget + "　下载完成后请重新部署或重启输入法后生效。";
                _btnModelDownload.Enabled = true;
                _btnModelDownload.Text = "下载万象模型";
                _btnModelDelete.Enabled = false;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _modelTimer != null)
            {
                try { _modelTimer.Stop(); _modelTimer.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
    }

    public class DataPage : BambooPage
    {
        public DataPage(MainForm form) : base(form)
        {
            long bytes = DataStore.GetDirectorySize(DataStore.Root);
            int profileCount = DataStore.GetProfiles().Count;
            int themeCount = ThemeInfo.LoadAll().Count;
            CardPanel root = NewCard(166);
            AddLabel(root, "BambooIME 数据根", 12f, true, P.Text, 24, 18);
            AddLabel(root, DataStore.Root, 9.5f, false, P.Muted, 24, 50);
            AddLabel(root, profileCount + " 个输入方案　·　" + themeCount + " 套主题　·　占用 " + DataStore.FormatBytes(bytes), 9.5f, false, P.Muted, 24, 78);
            Button open = new AccentButton(P, "打开数据根目录");
            AddButton(root, open, 24, 114, 118);
            open.Click += delegate { RimeBridge.OpenFolder(DataStore.Root); };
            Button logs = new GhostButton(P, "打开日志");
            AddButton(root, logs, 154, 114, 106);
            logs.Click += delegate { RimeBridge.OpenFolder(DataStore.LogsDir); };
            Button backups = new GhostButton(P, "打开备份");
            AddButton(root, backups, 272, 114, 106);
            backups.Click += delegate { RimeBridge.OpenFolder(DataStore.BackupsDir); };

            string pendingError;
            PendingDataRootCleanup pending = DataRootMigration.ReadPendingCleanup(DataStore.Root, out pendingError);
            if (pending != null)
            {
                CardPanel cleanup = NewCard(188);
                AddLabel(cleanup, "迁移后的旧目录等待清理", 12f, true, P.Text, 24, 18);
                AddLabel(cleanup, "旧目录：" + pending.OldRoot, 9.5f, false, P.Muted, 24, 50);
                AddWrap(cleanup, "新数据目录已经生效，输入法正在使用它。上次迁移只差删除旧目录这一步；如果旧目录被其他程序占用，可以先关闭占用它的程序再重试。", 9.5f, false, P.Muted, 24, 78, 600);
                Button retry = new AccentButton(P, "继续清理旧目录");
                AddButton(cleanup, retry, 24, 134, 154);
                retry.Click += delegate { DataRootMigrationUi.RetryCleanup(Form, P); };
            }
            else if (!string.IsNullOrEmpty(pendingError))
            {
                CardPanel cleanupError = NewCard(150);
                AddLabel(cleanupError, "迁移清理标记异常", 12f, true, P.Text, 24, 18);
                AddWrap(cleanupError, pendingError + "\r\n为避免误删数据，已停用新的数据迁移；请检查当前数据根 .bamboo 目录中的待清理标记。", 9.5f, false, P.Muted, 24, 50, 600);
            }

            bool isolated = DataStore.HasRootOverride;
            CardPanel move = NewCard(212);
            AddLabel(move, "迁移数据目录", 12f, true, P.Text, 24, 18);
            AddWrap(move, "把整个 BambooIME 数据根搬到新的位置。迁移会先停止输入法服务、语音与 WebDAV 自动同步，再整体复制并逐文件校验（SHA-256）；新目录成功启动并完成部署后，才会删除原目录。", 9.5f, false, P.Muted, 24, 50, 600);
            string moveHint;
            if (isolated) moveHint = "当前由 BAMBOOIME_ROOT 环境变量指定数据目录（隔离模式），不提供用户数据目录迁移。";
            else if (pending != null || !string.IsNullOrEmpty(pendingError)) moveHint = "请先处理上方的旧目录清理或迁移清理标记，再迁移数据目录。";
            else moveHint = "请选择一个已存在的空文件夹作为新数据根；不能选择当前数据根、它的上级或子目录。迁移期间请勿关闭设置中心或使用输入法。";
            AddWrap(move, moveHint, 9.5f, false, P.Muted, 24, 100, 600);
            Button migrateRoot = new AccentButton(P, "迁移数据目录…");
            AddButton(move, migrateRoot, 24, 158, 154);
            migrateRoot.Enabled = !isolated && pending == null && string.IsNullOrEmpty(pendingError);
            migrateRoot.Click += delegate { DataRootMigrationUi.Start(Form, P); };

            string legacy = DataStore.LegacyRimeDir;
            bool hasLegacy = Directory.Exists(legacy) && !string.Equals(legacy.TrimEnd('\\'), DataStore.Root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            CardPanel old = NewCard(174);
            AddLabel(old, "旧版 Rime 用户数据", 12f, true, P.Text, 24, 18);
            AddLabel(old, legacy, 9.5f, false, P.Muted, 24, 50);
            AddWrap(old, hasLegacy ? "检测到旧数据目录。迁移到新结构时使用“复制导入”，只复制方案文件，跳过 custom、*.custom.yaml、build、*.userdb 与锁文件；源目录不会被移动、修改或删除。" : "没有检测到独立的旧版 Rime 用户目录，或它与当前数据根相同。", 9.5f, false, P.Muted, 24, 78, 580);
            Button migrate = new AccentButton(P, "查看并迁移…");
            AddButton(old, migrate, 24, 122, 148);
            migrate.Enabled = hasLegacy;
            migrate.Click += delegate { ImportActions.ImportFromDialog(Form, true); };
            Button openLegacy = new GhostButton(P, "打开旧目录");
            AddButton(old, openLegacy, 184, 122, 118);
            openLegacy.Enabled = hasLegacy;
            openLegacy.Click += delegate { RimeBridge.OpenFolder(legacy); };

            CardPanel layout = NewCard(222);
            AddLabel(layout, "新的数据布局", 12f, true, P.Text, 24, 18);
            Label tree = new Label
            {
                Text = "%APPDATA%\\BambooIME\\\r\n" +
                       "├─ bamboo.json　　　　 设置状态（方案、主题、明暗）\r\n" +
                       "├─ wanxiang-base\\　　 完整方案与独立 build\\\r\n" +
                       "├─ wubi\\　　　　　　  另一个完整方案与独立 build\\\r\n" +
                       "├─ themes\\bamboo-jade\\ 一套主题（浅色 + 深色）\r\n" +
                       "└─ .bamboo\\　　　　　 备份、日志与导入暂存",
                Font = new Font("Microsoft YaHei UI", 9f), ForeColor = P.Muted, BackColor = P.Surface,
                AutoSize = true, Location = new Point(24, 56)
            };
            layout.Controls.Add(tree);
            CardPanel protection = NewCard(100);
            AddWrap(protection, "升级与切换都不会自动删除方案文件夹。旧 Rime 目录仅作为只读迁移来源，不会被修改；旧自定义补丁与 weasel.custom.yaml 在改动前都会保留备份。", 9f, false, P.Muted, 24, 22, 580);
        }
    }
}
