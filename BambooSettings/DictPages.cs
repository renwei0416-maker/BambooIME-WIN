using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>“数据与迁移”下的二级页面：词库导入。</summary>
    public class DictImportPage : BambooPage
    {
        private readonly string _profileId;
        private readonly string _profileDir;
        private ComboBox _schemaCombo;
        private Label _info, _hint, _listHint, _status;
        private ListBox _list;
        private FlowLayoutPanel _row1, _row2;
        private Button _importBtn, _openBtn, _removeBtn;
        private CardPanel _card1, _card2;
        private List<SchemaChoice> _schemas = new List<SchemaChoice>();
        private bool _loading;

        public DictImportPage(MainForm form) : base(form)
        {
            _profileId = DictManager.ActiveProfileId();
            _profileDir = DictManager.ProfileDir(_profileId);
            BuildUi();
            LoadSchemas();
        }

        private TextBox StyledBox(int width)
        {
            return new TextBox
            {
                Font = new Font("Microsoft YaHei UI", 9.5f), BackColor = P.SurfaceAlt, ForeColor = P.Text,
                BorderStyle = BorderStyle.FixedSingle, Size = new Size(width, 28)
            };
        }

        private void BuildUi()
        {
            _card1 = NewCard(288);
            _card1.Resize += delegate { LayoutCard1(); };
            AddLabel(_card1, "词库导入 · 主词库", 12f, true, P.Text, 24, 18);
            _hint = AddWrap(_card1, "把 Rime 词典（*.dict.yaml）导入当前主词库：文件复制到本方案目录，并在主词库的 import_tables 中追加一行；随后重新部署。只支持 .dict.yaml，不会改动其他配置。", 9f, false, P.Muted, 24, 48, 600);
            AddLabel(_card1, "方案", 9.5f, true, P.Text, 24, 106);
            _schemaCombo = new ComboBox
            {
                Location = new Point(74, 102), Size = new Size(360, 28), DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat, BackColor = P.SurfaceAlt, ForeColor = P.Text, Font = new Font("Microsoft YaHei UI", 9.5f)
            };
            _schemaCombo.SelectedIndexChanged += delegate { if (!_loading) RefreshForSchema(); };
            _card1.Controls.Add(_schemaCombo);
            _row1 = new FlowLayoutPanel { Location = new Point(24, 142), Size = new Size(600, 40), WrapContents = true, BackColor = P.Surface, Margin = new Padding(0) };
            _card1.Controls.Add(_row1);
            _importBtn = new AccentButton(P, "导入词库…") { Size = new Size(124, 34), Margin = new Padding(0, 0, 8, 6) };
            _importBtn.Click += delegate { DoImport(); };
            _row1.Controls.Add(_importBtn);
            _openBtn = new GhostButton(P, "打开词库目录") { Size = new Size(140, 34), Margin = new Padding(0, 0, 8, 6) };
            _openBtn.Click += delegate { OpenProfileFolder(); };
            _row1.Controls.Add(_openBtn);
            _info = AddWrap(_card1, "", 9.2f, false, P.Text, 24, 190, 600);
        }

        private void LayoutCard1()
        {
            int inner = Math.Max(300, _card1.Width - 48);
            _hint.MaximumSize = new Size(inner, 0);
            _info.MaximumSize = new Size(inner, 0);
            _row1.Width = inner;
            _info.Location = new Point(24, _row1.Top + Math.Max(40, _row1.GetPreferredSize(new Size(inner, 0)).Height) + 8);
            _row1.Height = Math.Max(40, _row1.GetPreferredSize(new Size(inner, 0)).Height);
            _card1.Height = Math.Max(200, _info.Top + _info.Height + 18);
        }

        private void LoadSchemas()
        {
            _loading = true;
            try
            {
                _schemas = DictManager.EnabledSchemas(_profileDir);
                _schemaCombo.Items.Clear();
                string current = YamlStore.CurrentSchemaId(_profileDir);
                int sel = 0;
                for (int i = 0; i < _schemas.Count; i++)
                {
                    _schemaCombo.Items.Add(_schemas[i].ToString());
                    if (_schemas[i].Id == current) sel = i;
                }
                if (_schemaCombo.Items.Count > 0) _schemaCombo.SelectedIndex = sel;
            }
            finally { _loading = false; }
            RefreshForSchema();
        }

        private void RefreshForSchema()
        {
            int idx = _schemaCombo.SelectedIndex;
            string schemaId = idx >= 0 && idx < _schemas.Count ? _schemas[idx].Id : null;
            MainDictionaryInfo info = DictManager.Describe(_profileDir, schemaId);
            _importBtn.Enabled = info.Supported;
            _openBtn.Enabled = info.Supported;
            if (!info.Supported)
            {
                _info.Text = "不支持词库导入：" + info.Reason + "\r\n当前方案没有可管理的主词库文件；这里不会显示假入口或伪造导入结果。";
                _card2HintSet("");
                LayoutCard1();
                return;
            }
            List<string> reg = DictManager.ReadImported(_profileId, schemaId, info.DictionaryName);
            _info.Text = "主词库：" + info.DictionaryName + ".dict.yaml　·　import_tables " + info.ImportCount + " 项　·　由本工具添加 " + reg.Count + " 项\r\n导入目录：" + Path.Combine(_profileDir, info.ImportPrefix.Replace('/', Path.DirectorySeparatorChar));
            LayoutCard1();
            BuildSecondCard(info, schemaId, reg);
        }

        private void _card2HintSet(string s) { if (_listHint != null) _listHint.Text = s; }

        private void BuildSecondCard(MainDictionaryInfo info, string schemaId, List<string> reg)
        {
            if (_card2 == null)
            {
                _card2 = NewCard(260);
                _card2.Resize += delegate { LayoutCard2(); };
                AddLabel(_card2, "已导入的词库", 12f, true, P.Text, 24, 18);
                _listHint = AddWrap(_card2, "只列出通过 BambooIME 添加的条目。移除只撤销 import_tables 中的这一行并重新部署，不删除词典文件。", 9f, false, P.Muted, 24, 48, 600);
                _list = new ListBox
                {
                    Location = new Point(24, 98), Size = new Size(600, 104), Font = new Font("Consolas", 9.5f),
                    BackColor = P.SurfaceAlt, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false
                };
                _card2.Controls.Add(_list);
                _row2 = new FlowLayoutPanel { Location = new Point(24, 210), Size = new Size(600, 40), WrapContents = true, BackColor = P.Surface, Margin = new Padding(0) };
                _card2.Controls.Add(_row2);
                _removeBtn = new GhostButton(P, "移除所选导入") { Size = new Size(128, 34), Margin = new Padding(0, 0, 8, 6) };
                _removeBtn.Click += delegate { DoRemove(info, schemaId); };
                _row2.Controls.Add(_removeBtn);
                _status = AddWrap(_card2, "", 9f, false, P.Muted, 24, 248, 600);
            }
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (string e in reg) _list.Items.Add(e);
            _list.EndUpdate();
            _removeBtn.Enabled = _list.SelectedIndex >= 0;
            _list.SelectedIndexChanged += delegate { _removeBtn.Enabled = _list.SelectedIndex >= 0; };
            if (_list.SelectedIndex < 0 && _list.Items.Count > 0) _list.SelectedIndex = 0;
            LayoutCard2();
        }

        private void LayoutCard2()
        {
            if (_card2 == null) return;
            int inner = Math.Max(300, _card2.Width - 48);
            _listHint.MaximumSize = new Size(inner, 0);
            _status.MaximumSize = new Size(inner, 0);
            _list.Width = inner;
            _row2.Width = inner;
            _row2.Top = _list.Bottom + 10;
            _row2.Height = Math.Max(40, _row2.GetPreferredSize(new Size(inner, 0)).Height);
            _status.Location = new Point(24, _row2.Top + _row2.Height + 6);
            _card2.Height = Math.Max(200, _status.Top + _status.Height + 16);
        }

        private void OpenProfileFolder()
        {
            int idx = _schemaCombo.SelectedIndex;
            if (idx < 0 || idx >= _schemas.Count) return;
            MainDictionaryInfo info = DictManager.Describe(_profileDir, _schemas[idx].Id);
            if (!info.Supported) return;
            System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + info.DictFilePath + "\"");
        }

        private void DoImport()
        {
            int idx = _schemaCombo.SelectedIndex;
            if (idx < 0 || idx >= _schemas.Count) return;
            string schemaId = _schemas[idx].Id;
            MainDictionaryInfo info = DictManager.Describe(_profileDir, schemaId);
            if (!info.Supported) { Form.ShowError("词库导入", info.Reason); return; }
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "选择要导入的 Rime 词库（.dict.yaml）";
                dlg.Filter = "Rime 词库 (*.dict.yaml)|*.dict.yaml|所有文件 (*.*)|*.*";
                dlg.Multiselect = true;
                dlg.CheckFileExists = true;
                if (dlg.ShowDialog(Form) != DialogResult.OK) return;
                string[] files = dlg.FileNames;
                DictImportResult result = null;
                RunBusy(Form, delegate { result = DictManager.ImportFiles(_profileId, _profileDir, schemaId, files); });
                if (result != null && result.Ok)
                {
                    _status.Text = "上次导入：" + DateTime.Now.ToString("HH:mm:ss") + "　" + string.Join(" ", result.Messages.ToArray());
                    string msg = string.Join("\r\n", result.Messages.ToArray());
                    RefreshForSchema();
                    if (_status != null) _status.Text = "上次导入：" + DateTime.Now.ToString("HH:mm:ss") + "　" + msg;
                    Form.ShowInfo("词库导入", msg);
                }
                else
                {
                    string err = result == null ? "未知错误" : result.Error;
                    RefreshForSchema();
                    if (_status != null) _status.Text = "导入失败：" + err;
                    LayoutCard2();
                    Form.ShowError("词库导入失败", err);
                }
            }
        }

        private void DoRemove(MainDictionaryInfo info, string schemaId)
        {
            if (_list.SelectedIndex < 0) return;
            string entry = Convert.ToString(_list.SelectedItem);
            if (MessageBox.Show(Form, "从 import_tables 中移除「" + entry + "」并重新部署？\r\n词典文件会保留在原处。", "移除导入", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            DictImportResult result = null;
            RunBusy(Form, delegate { result = DictManager.RemoveImport(_profileId, _profileDir, schemaId, entry); });
            if (result != null && result.Ok)
            {
                RefreshForSchema();
                if (_status != null) _status.Text = "上次操作：" + DateTime.Now.ToString("HH:mm:ss") + "　" + string.Join(" ", result.Messages.ToArray());
                LayoutCard2();
            }
            else
            {
                string err = result == null ? "未知错误" : result.Error;
                if (_status != null) { _status.Text = "移除失败：" + err; LayoutCard2(); }
                Form.ShowError("移除导入失败", err);
            }
        }
    }

    /// <summary>“数据与迁移”下的二级页面：用户词管理（本地备份/恢复/导入/导出 + WebDAV + 定时同步）。</summary>
    public class UserWordsPage : BambooPage
    {
        private readonly string _profileId;
        private readonly string _profileDir;
        private ComboBox _dictCombo;
        private Label _notice, _localStatus, _webHint, _webStatus, _schedHint, _schedStatus;
        private FlowLayoutPanel _localFlow, _webFlow, _schedFlow;
        private Button _backupBtn, _restoreBtn, _exportBtn, _importBtn, _saveWebBtn, _testBtn, _syncBtn, _newIdBtn, _saveSchedBtn;
        private TextBox _urlBox, _remoteBox, _userBox, _passBox, _idBox, _timeBox;
        private ComboBox _schedMode, _intervalBox;
        private CardPanel _dictCard, _webCard, _schedCard;
        private List<UserDictEntry> _dicts = new List<UserDictEntry>();
        private bool _loading;
        private const int RowH = 36;

        public UserWordsPage(MainForm form) : base(form)
        {
            _profileId = DictManager.ActiveProfileId();
            _profileDir = DictManager.ProfileDir(_profileId);
            BuildUi();
            ReloadDicts();
            LoadConfig();
        }

        private TextBox StyledBox(int width, bool password = false)
        {
            return new TextBox
            {
                Font = new Font("Microsoft YaHei UI", 9.5f), BackColor = P.SurfaceAlt, ForeColor = P.Text,
                BorderStyle = BorderStyle.FixedSingle, Size = new Size(width, 28), UseSystemPasswordChar = password
            };
        }

        private FlowLayoutPanel MakeFlow(Control parent, int y)
        {
            FlowLayoutPanel flow = new FlowLayoutPanel { Location = new Point(24, y), Size = new Size(600, 40), WrapContents = true, BackColor = P.Surface, Margin = new Padding(0) };
            parent.Controls.Add(flow);
            return flow;
        }

        private void BuildUi()
        {
            _dictCard = NewCard(300);
            _dictCard.Resize += delegate { LayoutDictCard(); };
            AddLabel(_dictCard, "用户词典", 12f, true, P.Text, 24, 18);
            _notice = AddWrap(_dictCard, "", 9f, false, P.Muted, 24, 48, 600);
            AddLabel(_dictCard, "词典", 9.5f, true, P.Text, 24, 112);
            _dictCombo = new ComboBox
            {
                Location = new Point(76, 108), Size = new Size(300, 28), DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat, BackColor = P.SurfaceAlt, ForeColor = P.Text, Font = new Font("Microsoft YaHei UI", 9.5f)
            };
            _dictCard.Controls.Add(_dictCombo);
            Button refresh = new GhostButton(P, "刷新") { Size = new Size(80, 34), Margin = new Padding(0, 0, 8, 6) };
            refresh.Click += delegate { ReloadDicts(); };
            _localFlow = MakeFlow(_dictCard, 146);
            _backupBtn = new GhostButton(P, "备份") { Size = new Size(80, 34), Margin = new Padding(0, 0, 8, 6) };
            _backupBtn.Click += delegate { DoBackup(); };
            _restoreBtn = new GhostButton(P, "恢复…") { Size = new Size(88, 34), Margin = new Padding(0, 0, 8, 6) };
            _restoreBtn.Click += delegate { DoRestore(); };
            _exportBtn = new GhostButton(P, "导出…") { Size = new Size(88, 34), Margin = new Padding(0, 0, 8, 6) };
            _exportBtn.Click += delegate { DoExport(); };
            _importBtn = new GhostButton(P, "导入…") { Size = new Size(88, 34), Margin = new Padding(0, 0, 8, 6) };
            _importBtn.Click += delegate { DoImport(); };
            _localFlow.Controls.Add(refresh); _localFlow.Controls.Add(_backupBtn); _localFlow.Controls.Add(_restoreBtn); _localFlow.Controls.Add(_exportBtn); _localFlow.Controls.Add(_importBtn);
            _localStatus = AddWrap(_dictCard, "", 9f, false, P.Muted, 24, 196, 600);

            _webCard = NewCard(420);
            _webCard.Resize += delegate { LayoutWebCard(); };
            AddLabel(_webCard, "WebDAV 同步", 12f, true, P.Text, 24, 18);
            _webHint = AddWrap(_webCard, "把用户词快照（*.userdb.tsv）同步到 WebDAV。每台设备使用不同的“同步 ID”，云端路径为：<服务器地址>/<远端目录>/<同步 ID>/<词典名>.userdb.tsv。同名两端都变化时采用修改时间较新的一端，并在结果中提示冲突。", 9f, false, P.Muted, 24, 48, 600);
            int y = 112;
            _urlBox = Field("服务器地址", y, false); y += RowH;
            _remoteBox = Field("远端目录", y, false); y += RowH;
            _userBox = Field("用户名", y, false); y += RowH;
            _passBox = Field("密码 / 授权码", y, true); y += RowH;
            AddLabel(_webCard, "同步 ID", 9.3f, false, P.Text, 24, y + 4);
            _idBox = StyledBox(220); _idBox.Location = new Point(122, y); _idBox.ReadOnly = true; _webCard.Controls.Add(_idBox);
            _newIdBtn = new GhostButton(P, "更换") { Size = new Size(68, 28), Margin = new Padding(0) };
            _newIdBtn.Location = new Point(122 + 228, y - 2);
            _newIdBtn.Click += delegate { _idBox.Text = WebDavSettings.NewDeviceId(); _webStatus.Text = "同步 ID 已更换；保存设置后生效。下次同步会按新设备目录工作。"; };
            _webCard.Controls.Add(_newIdBtn);
            _webFlow = MakeFlow(_webCard, y + 40);
            _saveWebBtn = new AccentButton(P, "保存设置") { Size = new Size(108, 34), Margin = new Padding(0, 0, 8, 6) };
            _saveWebBtn.Click += delegate { SaveWebConfig(true); };
            _testBtn = new GhostButton(P, "测试连接") { Size = new Size(108, 34), Margin = new Padding(0, 0, 8, 6) };
            _testBtn.Click += delegate { DoTest(); };
            _syncBtn = new GhostButton(P, "保存并同步") { Size = new Size(122, 34), Margin = new Padding(0, 0, 8, 6) };
            _syncBtn.Click += delegate { DoSync(true); };
            _webFlow.Controls.Add(_saveWebBtn); _webFlow.Controls.Add(_testBtn); _webFlow.Controls.Add(_syncBtn);
            _webStatus = AddWrap(_webCard, "", 9f, false, P.Muted, 24, y + 90, 600);

            _schedCard = NewCard(240);
            _schedCard.Resize += delegate { LayoutSchedCard(); };
            AddLabel(_schedCard, "定时同步", 12f, true, P.Text, 24, 18);
            _schedHint = AddWrap(_schedCard, "定时同步使用当前用户的 Windows 计划任务调用 BambooSettings.exe /webdav-sync，无需保持设置中心打开。保存前请先填好上方的 WebDAV 设置。", 9f, false, P.Muted, 24, 48, 600);
            AddLabel(_schedCard, "方式", 9.3f, false, P.Text, 24, 106);
            _schedMode = new ComboBox
            {
                Location = new Point(70, 102), Size = new Size(150, 28), DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat, BackColor = P.SurfaceAlt, ForeColor = P.Text, Font = new Font("Microsoft YaHei UI", 9.5f)
            };
            _schedMode.Items.AddRange(new object[] { "关闭", "固定间隔", "每天定点" });
            _schedMode.SelectedIndexChanged += delegate { UpdateScheduleControls(); };
            _schedCard.Controls.Add(_schedMode);
            _intervalBox = new ComboBox
            {
                Location = new Point(232, 102), Size = new Size(120, 28), DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat, BackColor = P.SurfaceAlt, ForeColor = P.Text, Font = new Font("Microsoft YaHei UI", 9.5f)
            };
            foreach (int m in new int[] { 15, 30, 60, 120, 240, 480 }) _intervalBox.Items.Add(m + " 分钟");
            _intervalBox.SelectedIndex = 2;
            _schedCard.Controls.Add(_intervalBox);
            AddLabel(_schedCard, "定点", 9.3f, false, P.Text, 364, 106);
            _timeBox = StyledBox(70); _timeBox.Location = new Point(406, 102); _timeBox.Text = "08:00"; _schedCard.Controls.Add(_timeBox);
            _schedFlow = MakeFlow(_schedCard, 146);
            _saveSchedBtn = new GhostButton(P, "保存定时设置") { Size = new Size(140, 34), Margin = new Padding(0, 0, 8, 6) };
            _saveSchedBtn.Click += delegate { SaveSchedule(); };
            _schedFlow.Controls.Add(_saveSchedBtn);
            _schedStatus = AddWrap(_schedCard, "", 9f, false, P.Muted, 24, 194, 600);
        }

        private TextBox Field(string label, int y, bool password)
        {
            AddLabel(_webCard, label, 9.3f, false, P.Text, 24, y + 4);
            TextBox box = StyledBox(420, password);
            box.Location = new Point(122, y);
            _webCard.Controls.Add(box);
            return box;
        }

        // ---------- layout ----------
        private int Inner(CardPanel card) { return Math.Max(300, card.Width - 48); }

        private void LayoutDictCard()
        {
            int inner = Inner(_dictCard);
            _notice.MaximumSize = new Size(inner, 0);
            _localStatus.MaximumSize = new Size(inner, 0);
            _dictCombo.Width = Math.Max(180, Math.Min(360, inner - 130));
            _localFlow.Width = inner;
            _localFlow.Top = _dictCombo.Bottom + 8;
            _localFlow.Height = Math.Max(40, _localFlow.GetPreferredSize(new Size(inner, 0)).Height);
            _localStatus.Location = new Point(24, _localFlow.Top + _localFlow.Height + 6);
            _dictCard.Height = Math.Max(150, _localStatus.Top + _localStatus.Height + 16);
        }

        private void LayoutWebCard()
        {
            int inner = Inner(_webCard);
            _webHint.MaximumSize = new Size(inner, 0);
            _webStatus.MaximumSize = new Size(inner, 0);
            int boxWidth = Math.Max(220, inner - 122 - 24);
            _urlBox.Width = boxWidth; _remoteBox.Width = boxWidth; _userBox.Width = boxWidth; _passBox.Width = boxWidth;
            _newIdBtn.Left = 122 + Math.Min(228, boxWidth - 76);
            _webFlow.Width = inner;
            _webFlow.Height = Math.Max(40, _webFlow.GetPreferredSize(new Size(inner, 0)).Height);
            _webStatus.Location = new Point(24, _webFlow.Top + _webFlow.Height + 6);
            _webCard.Height = Math.Max(200, _webStatus.Top + _webStatus.Height + 16);
        }

        private void LayoutSchedCard()
        {
            int inner = Inner(_schedCard);
            _schedHint.MaximumSize = new Size(inner, 0);
            _schedStatus.MaximumSize = new Size(inner, 0);
            _schedFlow.Width = inner;
            _schedFlow.Top = 146;
            _schedFlow.Height = Math.Max(40, _schedFlow.GetPreferredSize(new Size(inner, 0)).Height);
            _schedStatus.Location = new Point(24, _schedFlow.Top + _schedFlow.Height + 6);
            _schedCard.Height = Math.Max(180, _schedStatus.Top + _schedStatus.Height + 16);
        }

        // ---------- local user dictionary ----------
        private string SelectedDict()
        {
            return _dictCombo.SelectedIndex >= 0 ? Convert.ToString(_dictCombo.SelectedItem) : null;
        }

        private void ReloadDicts()
        {
            _loading = true;
            try
            {
                string schemaId = YamlStore.CurrentSchemaId(_profileDir);
                string preferred = DictManager.PreferredUserDictName(_profileDir);
                _dicts = DictManager.ListUserDicts(_profileDir);
                _dictCombo.Items.Clear();
                int sel = 0;
                for (int i = 0; i < _dicts.Count; i++)
                {
                    _dictCombo.Items.Add(_dicts[i].Name);
                    if (string.Equals(_dicts[i].Name, preferred, StringComparison.OrdinalIgnoreCase)) sel = i;
                }
                if (_dicts.Count > 0) _dictCombo.SelectedIndex = sel;
                string scheme = string.IsNullOrEmpty(schemaId) ? "（未选择方案）" : schemaId;
                if (_dicts.Count == 0)
                {
                    _notice.Text = "方案：" + scheme + "　·　用户词典 0 个\r\n当前方案还没有用户词典数据（*.userdb）。使用该方案输入并部署后，Rime 会在此方案目录生成用户词典；之后可以在这里备份、导入或同步。";
                }
                else
                {
                    string names = "";
                    foreach (UserDictEntry e in _dicts) { if (names.Length > 0) names += "、"; names += e.Name; }
                    _notice.Text = "方案：" + scheme + "　·　用户词典 " + _dicts.Count + " 个：" + names + "\r\n快照格式为 *.userdb.tsv。恢复/导入前会自动把当前词典导出到 .bamboo\\backups\\userdict-*；导入是合并，不会清空现有词条。";
                }
            }
            finally { _loading = false; }
            UpdateLocalButtons();
            LayoutDictCard();
        }

        private void UpdateLocalButtons()
        {
            bool has = _dicts.Count > 0;
            _backupBtn.Enabled = has; _restoreBtn.Enabled = has; _exportBtn.Enabled = has; _importBtn.Enabled = has;
        }

        private void SetLocalStatus(string s)
        {
            _localStatus.Text = "上次操作：" + DateTime.Now.ToString("HH:mm:ss") + "　" + s;
            LayoutDictCard();
        }

        private void DoBackup()
        {
            string name = SelectedDict();
            if (name == null) return;
            ToolResult r = null;
            RunBusy(Form, delegate { r = DictManager.BackupUserDict(name); });
            if (r != null && r.Ok)
            {
                string path = (r.Output ?? "").Trim();
                if (path.Length == 0) path = Path.Combine(DictManager.SyncDir(_profileDir), name + ".userdb.txt");
                SetLocalStatus("已备份「" + name + "」→ " + path);
            }
            else SetLocalStatus("备份失败：" + (r == null ? "未知错误" : r.ToMessage()));
        }

        private void DoRestore()
        {
            string name = SelectedDict();
            if (name == null) return;
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "选择要恢复的用户词快照（*.userdb.*）";
                dlg.InitialDirectory = Directory.Exists(DictManager.SyncDir(_profileDir)) ? DictManager.SyncDir(_profileDir) : _profileDir;
                dlg.Filter = "用户词快照 (*.userdb.*)|*.userdb.*|所有文件 (*.*)|*.*";
                if (dlg.ShowDialog(Form) != DialogResult.OK) return;
                string file = dlg.FileName;
                if (MessageBox.Show(Form, "将用快照：\r\n" + file + "\r\n恢复用户词典「" + name + "」，这会覆盖该词典当前的本地用户词。\r\n恢复前会自动备份当前词典。是否继续？", "恢复用户词", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
                string backupErr;
                string backup = DictManager.SnapshotBeforeChange(name, out backupErr);
                if (backup == null) { SetLocalStatus("恢复前自动备份失败，已取消：" + backupErr); return; }
                ToolResult r = null;
                RunBusy(Form, delegate { r = DictManager.RestoreUserDict(file); });
                if (r != null && r.Ok) SetLocalStatus("已从 " + Path.GetFileName(file) + " 恢复「" + name + "」；恢复前快照：" + backup);
                else SetLocalStatus("恢复失败（原词典已备份到 " + backup + "）：" + (r == null ? "未知错误" : r.ToMessage()));
                ReloadDicts();
            }
        }

        private void DoExport()
        {
            string name = SelectedDict();
            if (name == null) return;
            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                dlg.Title = "导出用户词快照";
                dlg.FileName = name + ".userdb.tsv";
                dlg.Filter = "用户词快照 (*.tsv)|*.tsv|所有文件 (*.*)|*.*";
                if (dlg.ShowDialog(Form) != DialogResult.OK) return;
                string file = dlg.FileName;
                ToolResult r = null;
                RunBusy(Form, delegate { r = DictManager.ExportUserDict(name, file); });
                if (r != null && r.Ok) SetLocalStatus("已导出「" + name + "」→ " + file + "（写入 " + (r.Output ?? "").Trim() + " 条词条）。");
                else SetLocalStatus("导出失败：" + (r == null ? "未知错误" : r.ToMessage()));
            }
        }

        private void DoImport()
        {
            string name = SelectedDict();
            if (name == null) return;
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "选择要导入的用户词快照（*.tsv / *.txt）";
                dlg.Filter = "用户词快照 (*.tsv;*.txt)|*.tsv;*.txt|所有文件 (*.*)|*.*";
                if (dlg.ShowDialog(Form) != DialogResult.OK) return;
                string file = dlg.FileName;
                if (MessageBox.Show(Form, "将把快照：\r\n" + file + "\r\n合并导入用户词典「" + name + "」（不会清空现有词条）。\r\n导入前会自动备份当前词典。是否继续？", "导入用户词", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
                string backupErr;
                string backup = DictManager.SnapshotBeforeChange(name, out backupErr);
                if (backup == null) { SetLocalStatus("导入前自动备份失败，已取消：" + backupErr); return; }
                ToolResult r = null;
                RunBusy(Form, delegate { r = DictManager.ImportUserDict(name, file); });
                if (r != null && r.Ok) SetLocalStatus("已导入 " + Path.GetFileName(file) + " 到「" + name + "」（" + (r.Output ?? "").Trim() + " 条）；导入前快照：" + backup);
                else SetLocalStatus("导入失败（原词典已备份到 " + backup + "）：" + (r == null ? "未知错误" : r.ToMessage()));
                ReloadDicts();
            }
        }

        // ---------- WebDAV ----------
        private void LoadConfig()
        {
            WebDavConfig cfg = WebDavSettings.Load(_profileId);
            _loading = true;
            try
            {
                _urlBox.Text = cfg.Url;
                _remoteBox.Text = cfg.RemoteDir;
                _userBox.Text = cfg.Username;
                _passBox.Text = cfg.Password;
                _idBox.Text = cfg.DeviceId;
                _schedMode.SelectedIndex = cfg.ScheduleMode == "interval" ? 1 : (cfg.ScheduleMode == "daily" ? 2 : 0);
                int idx = 2;
                int[] mins = new int[] { 15, 30, 60, 120, 240, 480 };
                for (int i = 0; i < mins.Length; i++) if (mins[i] == cfg.IntervalMinutes) idx = i;
                _intervalBox.SelectedIndex = idx;
                _timeBox.Text = string.IsNullOrEmpty(cfg.DailyTime) ? "08:00" : cfg.DailyTime;
                _webStatus.Text = string.IsNullOrEmpty(cfg.LastResult) ? "尚未同步过。" : "上次同步 " + cfg.LastSync + "：\r\n" + cfg.LastResult;
            }
            finally { _loading = false; }
            UpdateScheduleControls();
            LayoutDictCard(); LayoutWebCard(); LayoutSchedCard();
        }

        private void CollectConfig(WebDavConfig cfg)
        {
            cfg.Url = _urlBox.Text.Trim();
            cfg.RemoteDir = _remoteBox.Text.Trim();
            cfg.Username = _userBox.Text.Trim();
            cfg.Password = _passBox.Text;
            cfg.DeviceId = _idBox.Text.Trim();
            cfg.ScheduleMode = _schedMode.SelectedIndex == 1 ? "interval" : (_schedMode.SelectedIndex == 2 ? "daily" : "off");
            int[] mins = new int[] { 15, 30, 60, 120, 240, 480 };
            cfg.IntervalMinutes = _intervalBox.SelectedIndex >= 0 && _intervalBox.SelectedIndex < mins.Length ? mins[_intervalBox.SelectedIndex] : 60;
            cfg.DailyTime = (_timeBox.Text ?? "").Trim();
        }

        private bool ValidateConfig(WebDavConfig cfg)
        {
            if (WebDavSettings.NormalizeServer(cfg.Url).Length == 0) { Form.ShowError("WebDAV 设置", "请填写有效的服务器地址（以 http:// 或 https:// 开头）。"); return false; }
            if (string.IsNullOrEmpty(cfg.DeviceId)) { cfg.DeviceId = WebDavSettings.NewDeviceId(); _idBox.Text = cfg.DeviceId; }
            return true;
        }

        private void SaveWebConfig(bool quiet)
        {
            WebDavConfig cfg = WebDavSettings.Load(_profileId);
            CollectConfig(cfg);
            if (!ValidateConfig(cfg)) return;
            WebDavSettings.Save(_profileId, cfg);
            if (!quiet) Form.ShowInfo("WebDAV 设置", "已保存。密码使用当前 Windows 用户的 DPAPI 加密存储。");
        }

        private void DoTest()
        {
            WebDavConfig cfg = WebDavSettings.Load(_profileId);
            CollectConfig(cfg);
            if (!ValidateConfig(cfg)) return;
            string msg = null;
            RunBusy(Form, delegate { msg = WebDavSyncEngine.TestConnection(cfg.Url, cfg.RemoteDir, cfg.Username, cfg.Password); });
            _webStatus.Text = DateTime.Now.ToString("HH:mm:ss") + "　" + msg;
            LayoutWebCard();
        }

        private void DoSync(bool saveFirst)
        {
            WebDavConfig cfg = WebDavSettings.Load(_profileId);
            CollectConfig(cfg);
            if (!ValidateConfig(cfg)) return;
            WebDavSettings.Save(_profileId, cfg);
            if (_dicts.Count == 0) { _webStatus.Text = "当前方案没有用户词典（*.userdb），无法同步。"; LayoutWebCard(); return; }
            SyncReport report = null;
            RunBusy(Form, delegate { report = WebDavSyncEngine.Sync(_profileId, _profileDir); });
            if (report != null)
            {
                _webStatus.Text = DateTime.Now.ToString("HH:mm:ss") + "　" + (report.Ok ? "同步完成：" : "同步结束（有错误）：") + report.Summary();
                if (!report.Ok) Form.ShowError("WebDAV 同步", report.Summary());
            }
            LayoutWebCard();
            ReloadDicts();
        }

        private void UpdateScheduleControls()
        {
            if (_loading || _schedMode == null) return;
            _intervalBox.Enabled = _schedMode.SelectedIndex == 1;
            _timeBox.Enabled = _schedMode.SelectedIndex == 2;
        }

        private void SaveSchedule()
        {
            WebDavConfig cfg = WebDavSettings.Load(_profileId);
            CollectConfig(cfg);
            if (!ValidateConfig(cfg)) return;
            if (cfg.ScheduleMode == "daily")
            {
                TimeSpan ts;
                if (!TimeSpan.TryParse(cfg.DailyTime, out ts) || ts.TotalHours >= 24) { Form.ShowError("定时同步", "定点时间格式应为 HH:mm，例如 08:00。"); return; }
                cfg.DailyTime = ts.Hours.ToString("00") + ":" + ts.Minutes.ToString("00");
                _timeBox.Text = cfg.DailyTime;
            }
            WebDavSettings.Save(_profileId, cfg);
            string msg = WebDavSchedule.Apply(_profileId, cfg);
            _schedStatus.Text = msg;
            LayoutSchedCard();
        }
    }
}
