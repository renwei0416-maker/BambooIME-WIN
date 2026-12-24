using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace BambooIME
{
    public static class ImportActions
    {
        public static void ImportFromDialog(MainForm form, bool legacy)
        {
            string source;
            if (legacy)
            {
                source = DataStore.LegacyRimeDir;
                if (!Directory.Exists(source))
                {
                    form.ShowInfo("没有找到旧版 Rime 数据", "旧版数据目录不存在：\r\n" + source);
                    return;
                }
                DialogResult answer = MessageBox.Show(form,
                    "将以下文件夹复制为一个独立方案：\r\n" + source + "\r\n\r\n" +
                    "复制时会跳过 custom、*.custom.yaml、build、*.userdb 与锁文件，源目录不会修改或删除。" +
                    "\r\n\r\n是否继续？", "从旧版 Rime 迁移", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) return;
            }
            else
            {
                using (FolderBrowserDialog dialog = new FolderBrowserDialog())
                {
                    dialog.Description = "选择包含 *.schema.yaml 的完整方案文件夹";
                    dialog.ShowNewFolderButton = false;
                    dialog.SelectedPath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    if (dialog.ShowDialog(form) != DialogResult.OK) return;
                    source = dialog.SelectedPath;
                }
            }
            string preferred = legacy ? "rime-legacy" : new DirectoryInfo(source).Name;
            string error;
            string id;
            form.Cursor = Cursors.WaitCursor;
            form.UseWaitCursor = true;
            Application.DoEvents();
            try
            {
                id = DataStore.ImportProfile(source, DataStore.UniqueProfileId(preferred), legacy, out error);
            }
            finally
            {
                form.UseWaitCursor = false;
                form.Cursor = Cursors.Default;
            }
            if (string.IsNullOrEmpty(id))
            {
                form.ShowError("导入失败", error ?? "未知错误");
                return;
            }
            form.ShowInfo("导入完成", "方案已保存到：\r\n" + Path.Combine(DataStore.Root, id) +
                        "\r\n\r\n可在“方案管理”页面展开它、启用方案并设为当前方案。");
            form.RequestReload();
        }
    }

    /// <summary>方案管理：当前方案卡、其它方案包、包内方案的启用开关与当前方案切换。</summary>
    public class ProfilesPage : BambooPage
    {
        private static readonly HashSet<string> Expanded = new HashSet<string>();

        public ProfilesPage(MainForm form) : base(form)
        {
            HeroPanel hero = new HeroPanel(P, "方案包与输入方案，一处管理。", "每个方案包都是数据根下独立的 Rime 文件夹。在这里启用或停用包内的方案，并切换当前正在使用的方案。");
            hero.Width = 700;
            Stack.Controls.Add(hero);

            string active = DataStore.GetActiveProfile(Form.State);
            List<ProfileInfo> profiles = DataStore.GetProfiles();
            ProfileInfo activeInfo = null;
            foreach (ProfileInfo p in profiles) if (p.Id == active) { activeInfo = p; break; }

            AddCurrentCard(activeInfo);
            AddActions();
            AddHint();

            if (profiles.Count == 0)
            {
                CardPanel empty = NewCard(140);
                AddLabel(empty, "还没有输入方案包", 13f, true, P.Text, 24, 22);
                AddWrap(empty, "点击“导入方案文件夹…”选择一个顶层含 *.schema.yaml 的完整文件夹，或者运行安装程序重新写入预装万象基础方案。", 9.5f, false, P.Muted, 24, 62, 600);
                return;
            }

            if (activeInfo != null)
            {
                Label activeHeader = new Label { Text = "正在使用的方案包", Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold), ForeColor = P.Text, AutoSize = true, Margin = new Padding(2, 4, 0, 8), BackColor = P.Bg };
                Stack.Controls.Add(activeHeader);
                AddPackageCard(activeInfo, true);
            }

            List<ProfileInfo> others = new List<ProfileInfo>();
            foreach (ProfileInfo p in profiles) if (activeInfo == null || p.Id != activeInfo.Id) others.Add(p);
            if (others.Count > 0 || activeInfo != null)
            {
                Label otherHeader = new Label { Text = "其它可用的方案（" + others.Count + " 个方案包）", Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold), ForeColor = P.Text, AutoSize = true, Margin = new Padding(2, activeInfo == null ? 0 : 4, 0, 8), BackColor = P.Bg };
                Stack.Controls.Add(otherHeader);
            }
            foreach (ProfileInfo p in others) AddPackageCard(p, false);
        }

        private void AddCurrentCard(ProfileInfo activeInfo)
        {
            CardPanel card = NewCard(activeInfo == null ? 126 : 182);
            string active = DataStore.GetActiveProfile(Form.State);
            if (activeInfo == null)
            {
                AddLabel(card, "尚未启用任何方案包", 14f, true, P.Text, 24, 22);
                Label msg = AddWrap(card, "从下方选择一个方案包，展开后开启一个方案；再点方案行（或“设为当前方案”）即可开始使用。", 9.5f, false, P.Muted, 24, 60, 640);
                card.Resize += delegate { msg.MaximumSize = new Size(Math.Max(200, card.Width - 48), 0); };
                return;
            }
            string dir = activeInfo.DirectoryPath;
            string currentId = YamlStore.CurrentSchemaId(dir);
            List<string> enabled = YamlStore.ReadEnabledSchemaIds(dir);
            string currentName = currentId == null ? null : YamlStore.SchemaDisplayName(dir, currentId);
            AddLabel(card, "当前正在使用", 9.5f, false, P.Muted, 24, 16);
            string title = activeInfo.Name + (currentName == null ? " · 尚未启用方案" : " · " + currentName);
            Label titleLabel = AddLabel(card, title, 15f, true, currentName == null ? P.Muted : P.Text, 24, 40);
            string detail = "方案包 " + active + "　·　当前方案 " + (currentId ?? "无") + "　·　已启用 " + enabled.Count + " 个方案";
            AddLabel(card, detail, 9f, false, P.Muted, 24, 80);
            Pill badge = new Pill(P, "使用中", P.Selection, P.Accent);
            card.Controls.Add(badge);
            card.Resize += delegate
            {
                badge.Location = new Point(Math.Max(40, card.Width - badge.Width - 24), 20);
                titleLabel.MaximumSize = new Size(Math.Max(200, card.Width - 48 - 90), 0);
            };
            badge.Location = new Point(Math.Max(40, card.Width - badge.Width - 24), 20);
            Button manageSwitches = new GhostButton(P, "管理当前方案开关");
            AddButton(card, manageSwitches, 24, 122, 196);
            manageSwitches.Enabled = currentId != null;
            manageSwitches.Click += delegate
            {
                string id = YamlStore.CurrentSchemaId(dir);
                if (id == null || !YamlStore.SchemaExists(dir, id))
                {
                    Form.ShowError("无法管理方案开关", "当前方案包还没有启用的方案，请先开启一个方案。");
                    return;
                }
                using (SchemaSwitchDialog dialog = new SchemaSwitchDialog(Form, activeInfo, id)) dialog.ShowDialog(Form);
                Form.RequestReload();
            };
        }

        private void AddActions()
        {
            Panel actions = new Panel { Height = 46, Width = 700, BackColor = P.Bg, Margin = new Padding(0, 0, 0, 10) };
            Button tool = new AccentButton(P, "方案工具 →");
            AddButton(actions, tool, 0, 2, 132);
            tool.Click += delegate { Form.Navigate(8); };
            Button import = new GhostButton(P, "导入方案文件夹…");
            AddButton(actions, import, 142, 2, 164);
            import.Click += delegate { ImportActions.ImportFromDialog(Form, false); };
            Button legacy = new GhostButton(P, "从旧 Rime 迁移…");
            AddButton(actions, legacy, 316, 2, 156);
            legacy.Click += delegate { ImportActions.ImportFromDialog(Form, true); };
            Button openRoot = new GhostButton(P, "打开数据根目录");
            AddButton(actions, openRoot, 482, 2, 116);
            openRoot.Click += delegate { RimeBridge.OpenFolder(DataStore.Root); };
            Stack.Controls.Add(actions);
        }

        private void AddHint()
        {
            Label hint = UiKit.Label("开启 / 关闭方案只影响包内的 schema_list；切换当前方案会重新载入输入法。", 9f, false, P.Muted);
            hint.AutoSize = true;
            hint.Margin = new Padding(2, 0, 0, 12);
            Stack.Controls.Add(hint);
        }

        private void AddPackageCard(ProfileInfo info, bool active)
        {
            string dir = info.DirectoryPath;
            List<SchemaOption> schemas = YamlStore.ListSchemas(dir);
            List<string> enabled = YamlStore.ReadEnabledSchemaIds(dir);
            string currentId = YamlStore.CurrentSchemaId(dir);
            bool expanded = Expanded.Contains(info.Id);
            int rowHeight = 46;
            int cardHeight = expanded ? (190 + schemas.Count * rowHeight) : 178;
            CardPanel card = NewCard(cardHeight);
            Color rowBack = P.Bg;

            Label icon = new Label
            {
                Text = string.IsNullOrEmpty(info.Name) ? "?" : info.Name.Substring(0, 1),
                Font = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold), ForeColor = active ? P.Accent : P.Muted, BackColor = P.Selection,
                TextAlign = ContentAlignment.MiddleCenter, Size = new Size(46, 46), Location = new Point(24, 22)
            };
            card.Controls.Add(icon);
            AddLabel(card, info.Name, 13f, true, P.Text, 86, 16);

            Label meta1 = AddLabel(card, "ID：" + info.Id + "　·　" + schemas.Count + " 个方案定义　·　已启用 " + enabled.Count + " 个" + (string.IsNullOrEmpty(info.Version) ? "" : "　·　版本 " + info.Version), 9f, false, P.Muted, 86, 46);

            string stateLine;
            if (active)
            {
                stateLine = currentId == null ? "当前没有启用的方案。请勾选至少一个方案的“启用”。" : "当前方案：" + YamlStore.SchemaDisplayName(dir, currentId) + "（" + currentId + "）";
            }
            else if (currentId != null)
            {
                stateLine = "包内方案：" + YamlStore.SchemaDisplayName(dir, currentId) + (enabled.Count > 1 ? " 等 " + enabled.Count + " 个已启用" : "（已启用）");
            }
            else
            {
                stateLine = "尚未启用包内方案：展开后勾选“启用”，再点方案行即可切换。";
            }
            AddLabel(card, stateLine, 9f, true, active ? P.Accent : P.Text, 86, 66);

            Label description = new Label
            {
                Text = string.IsNullOrEmpty(info.Description) ? "独立的方案文件夹，可单独导入、管理与删除。" : info.Description,
                Font = new Font("Microsoft YaHei UI", 8.5f), ForeColor = P.Muted, AutoSize = false, AutoEllipsis = true,
                Location = new Point(86, 86), Size = new Size(600, 20), BackColor = P.Surface
            };
            card.Controls.Add(description);

            Pill activeBadge = null;
            if (active)
            {
                activeBadge = new Pill(P, "使用中", P.Selection, P.Accent);
                card.Controls.Add(activeBadge);
            }

            int buttonY = 130;
            if (!active)
            {
                Button use = new AccentButton(P, "设为当前方案");
                AddButton(card, use, 86, buttonY, 128);
                use.Click += delegate { SwitchToSchema(info, currentId ?? info.SchemaId, true); };
            }
            Button open = new GhostButton(P, "打开文件夹");
            int openX = active ? 86 : 226;
            AddButton(card, open, openX, buttonY, 104);
            open.Click += delegate { RimeBridge.OpenFolder(info.DirectoryPath); };
            Button toggle = new GhostButton(P, expanded ? "收起方案" : "展开方案");
            int toggleX = openX + 114;
            AddButton(card, toggle, toggleX, buttonY, 118);
            toggle.Click += delegate
            {
                if (Expanded.Contains(info.Id)) Expanded.Remove(info.Id); else Expanded.Add(info.Id);
                Form.RequestReload();
            };
            if (!active)
            {
                Button delete = new GhostButton(P, "删除方案包…");
                AddButton(card, delete, toggleX + 128, buttonY, 116);
                delete.Click += delegate { DeletePackage(info); };
            }
            else
            {
                Label protectedNote = AddLabel(card, "正在使用的方案包不可删除", 8.5f, false, P.Muted, toggleX + 130, buttonY + 9);
            }

            List<Panel> rows = new List<Panel>();
            if (expanded)
            {
                for (int i = 0; i < schemas.Count; i++)
                {
                    SchemaOption option = schemas[i];
                    string schemaId = option.Id;
                    bool isEnabled = enabled.Contains(schemaId);
                    bool isCurrent = active && currentId == schemaId;
                    Panel row = new Panel { Location = new Point(24, 180 + i * rowHeight), Size = new Size(600, rowHeight - 4), BackColor = rowBack, Cursor = Cursors.Hand };
                    card.Controls.Add(row);
                    rows.Add(row);

                    Label name = new Label { Text = option.Name, Font = new Font("Microsoft YaHei UI", 10f, isCurrent ? FontStyle.Bold : FontStyle.Regular), ForeColor = isCurrent ? P.Accent : P.Text, AutoSize = true, Location = new Point(12, 3), BackColor = rowBack, Cursor = Cursors.Hand };
                    row.Controls.Add(name);
                    Label idLabel = new Label { Text = schemaId + (isEnabled ? "" : "　·　未启用"), Font = new Font("Microsoft YaHei UI", 8.5f), ForeColor = P.Muted, AutoSize = true, Location = new Point(12, 23), BackColor = rowBack, Cursor = Cursors.Hand };
                    row.Controls.Add(idLabel);

                    if (isCurrent)
                    {
                        Pill currentPill = new Pill(P, "当前", P.Selection, P.Accent);
                        currentPill.Location = new Point(12 + name.PreferredWidth + 10, 3);
                        row.Controls.Add(currentPill);
                        currentPill.Cursor = Cursors.Hand;
                        EventHandler switchHandler = delegate { SwitchToSchema(info, schemaId, false); };
                        currentPill.Click += switchHandler;
                    }

                    CheckBox toggleBox = new CheckBox
                    {
                        Appearance = Appearance.Button, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleCenter,
                        Text = isEnabled ? "已启用" : "未启用", Checked = isEnabled, AutoSize = false, Size = new Size(66, 26),
                        ForeColor = isEnabled ? P.Accent : P.Muted, BackColor = P.Surface, Cursor = Cursors.Hand, TabStop = false
                    };
                    toggleBox.FlatAppearance.BorderColor = P.Border;
                    row.Controls.Add(toggleBox);
                    toggleBox.Location = new Point(Math.Max(400, row.Width - toggleBox.Width - 8), 8);
                    toggleBox.CheckedChanged += delegate
                    {
                        bool want = toggleBox.Checked;
                        toggleBox.Enabled = false;
                        Form.BeginInvoke(new Action(delegate { ToggleSchema(info, schemaId, want); }));
                    };

                    EventHandler rowSwitch = delegate { SwitchToSchema(info, schemaId, false); };
                    row.Click += rowSwitch;
                    name.Click += rowSwitch;
                    idLabel.Click += rowSwitch;
                }
            }

            card.Resize += delegate
            {
                int width = Math.Max(320, card.Width);
                if (activeBadge != null) activeBadge.Location = new Point(Math.Max(260, width - activeBadge.Width - 24), 18);
                description.Width = Math.Max(160, width - 86 - 26);
                foreach (Panel row in rows)
                {
                    row.Width = Math.Max(300, width - 48);
                    foreach (Control child in row.Controls)
                    {
                        CheckBox box = child as CheckBox;
                        if (box != null) box.Location = new Point(Math.Max(360, row.Width - box.Width - 8), 8);
                    }
                }
            };
        }

        /// <summary>开启或关闭包内某个方案（schema_list）。</summary>
        private void ToggleSchema(ProfileInfo info, string schemaId, bool enable)
        {
            string dir = info.DirectoryPath;
            string active = DataStore.GetActiveProfile(Form.State);
            bool isActivePackage = info.Id == active;
            List<string> enabled = YamlStore.ReadEnabledSchemaIds(dir);
            if (enable)
            {
                if (!enabled.Contains(schemaId)) enabled.Add(schemaId);
            }
            else
            {
                if (!enabled.Contains(schemaId)) return;
                if (enabled.Count <= 1)
                {
                    Form.ShowInfo("至少保留一个启用的方案", "每个方案包至少需要一个启用中的方案。若要停用“" + YamlStore.SchemaDisplayName(dir, schemaId) + "”，请先为本方案包启用另一个方案。");
                    Form.RequestReload();
                    return;
                }
                enabled.Remove(schemaId);
            }
            try
            {
                YamlStore.WriteEnabledSchemaIds(dir, enabled, "由 BambooIME 方案管理写入：已启用的输入方案");
                string newCurrent = YamlStore.CurrentSchemaId(dir);
                if (newCurrent != null)
                {
                    string previous = YamlStore.FindPreviousSchema(dir);
                    if (previous != newCurrent) YamlStore.SetPreviousSchema(dir, newCurrent);
                }
            }
            catch (Exception ex)
            {
                DataStore.Log("toggle schema failed: " + ex);
                Form.ShowError("保存启用状态失败", ex.Message);
                Form.RequestReload();
                return;
            }

            string schemaName = YamlStore.SchemaDisplayName(dir, schemaId);
            if (!isActivePackage)
            {
                Form.ShowInfo(enable ? "已启用方案" : "已停用方案", "“" + schemaName + "”已在方案包“" + info.Name + "”中" + (enable ? "启用" : "停用") + "。\r\n切到该方案包后生效。");
                Form.RequestReload();
                return;
            }

            ToolResult result = new ToolResult();
            RunBusy(Form, delegate { result = RimeBridge.Deploy(); });
            if (result.Ok)
            {
                string message = enable ? "已启用“" + schemaName + "”并重新部署。" : "已停用“" + schemaName + "”并重新部署。";
                string nowCurrent = YamlStore.CurrentSchemaId(dir);
                if (!enable && nowCurrent != null) message += "\r\n当前方案：" + YamlStore.SchemaDisplayName(dir, nowCurrent) + "（" + nowCurrent + "）";
                Form.ShowInfo(enable ? "已启用方案" : "已停用方案", message);
            }
            else
            {
                Form.ShowError("配置已保存，但部署失败", result.ToMessage());
            }
            Form.RequestReload();
        }

        /// <summary>把某个包内方案设为当前：未启用则先启用，并切换所属方案包（若需要）。</summary>
        private void SwitchToSchema(ProfileInfo info, string schemaId, bool fromPackageButton)
        {
            string dir = info.DirectoryPath;
            if (!YamlStore.SchemaExists(dir, schemaId))
            {
                Form.ShowError("找不到该方案", "方案包里没有 " + schemaId + ".schema.yaml。");
                return;
            }
            string active = DataStore.GetActiveProfile(Form.State);
            bool samePackage = info.Id == active;
            string schemaName = YamlStore.SchemaDisplayName(dir, schemaId);
            string currentId = YamlStore.CurrentSchemaId(dir);
            if (samePackage && currentId == schemaId)
            {
                Form.ShowInfo("已是当前方案", "当前方案已经是：“" + schemaName + "”。");
                return;
            }

            string prompt = samePackage
                ? "切换到“" + schemaName + "”会重新载入输入法，尚未上屏的编码将被清除。\r\n\r\n是否继续？"
                : "把方案包“" + info.Name + "”的“" + schemaName + "”设为当前方案，会重新载入输入法，尚未上屏的编码将被清除。\r\n\r\n是否继续？";
            DialogResult answer = MessageBox.Show(Form, prompt, "切换当前方案", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;

            string error = null;
            ToolResult result = new ToolResult();
            RunBusy(Form, delegate
            {
                try
                {
                    List<string> enabled = YamlStore.ReadEnabledSchemaIds(dir);
                    if (!enabled.Contains(schemaId))
                    {
                        enabled.Add(schemaId);
                        YamlStore.WriteEnabledSchemaIds(dir, enabled, "由 BambooIME 方案管理写入：已启用的输入方案");
                    }
                    YamlStore.SetPreviousSchema(dir, schemaId);
                }
                catch (Exception ex) { error = ex.Message; return; }
                result = samePackage ? RimeBridge.Deploy() : RimeBridge.SwitchProfile(info.Id);
            });

            if (error != null)
            {
                Form.ShowError("切换当前方案失败", error);
            }
            else if (result.Ok)
            {
                Form.ShowInfo("已切换当前方案", "当前方案：" + schemaName + "（" + schemaId + "）\r\n所属方案包：" + info.Name + (samePackage ? "" : "\r\n主题会在新方案中重新部署。"));
            }
            else
            {
                Form.ShowError("切换当前方案失败", result.ToMessage());
            }
            Form.RequestReload();
        }

        private void DeletePackage(ProfileInfo info)
        {
            if (info.Id == DataStore.GetActiveProfile(Form.State))
            {
                Form.ShowInfo("无法删除", "正在使用的方案包不可删除。请先把其它方案包设为当前方案。");
                return;
            }
            DialogResult answer = MessageBox.Show(Form,
                "删除方案包“" + info.Name + "”？\r\n\r\n将永久删除文件夹：\r\n" + info.DirectoryPath +
                "\r\n\r\n包内的方案、配置、词库与用户数据（包括 build）都会一并删除，无法撤销。",
                "删除方案包", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
            string error = null;
            RunBusy(Form, delegate
            {
                try { Directory.Delete(info.DirectoryPath, true); }
                catch (Exception ex) { error = ex.Message; }
            });
            if (error != null)
            {
                Form.ShowError("删除方案包失败", error + "\r\n\r\n如果输入法正在使用该文件夹中的文件，请先关闭占用它的程序后重试。");
                return;
            }
            Expanded.Remove(info.Id);
            DataStore.Log("profile deleted: " + info.Id);
            Form.ShowInfo("已删除方案包", "已删除：“" + info.Name + "”");
            Form.RequestReload();
        }
    }
}
