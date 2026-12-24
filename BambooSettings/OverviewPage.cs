using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace BambooIME
{
    public class OverviewPage : BambooPage
    {
        public OverviewPage(MainForm form) : base(form)
        {
            HeroPanel hero = new HeroPanel(P, "让输入，回归自然。", "BambooIME 苍竹输入法 · 为万象拼音准备的简洁输入体验");
            hero.Width = 700;
            Stack.Controls.Add(hero);
            BuildStatRow();

            CardPanel service = NewCard(176);
            AddLabel(service, "输入法服务", 12f, true, P.Text, 24, 20);
            bool running = RimeBridge.IsServerRunning();
            Pill statePill = new Pill(P, running ? "运行中" : "未启动", P.Selection, running ? P.Accent : P.Muted);
            statePill.Location = new Point(142, 16);
            service.Controls.Add(statePill);
            AddWrap(service, running ? "苍竹输入法服务正在后台运行，输入体验由当前方案与主题共同呈现。" : "后台服务尚未运行。重新部署或重新登录后，服务会自动启动。", 9.5f, false, P.Muted, 24, 54, 620);
            Button redeploy = new AccentButton(P, "重新部署");
            AddButton(service, redeploy, 24, 122, 116);
            redeploy.Click += delegate { RunBusy(Form, delegate { DeployNow(); }); };
            Button openInstall = new GhostButton(P, "打开程序目录");
            AddButton(service, openInstall, 152, 122, 132);
            openInstall.Click += delegate { RimeBridge.OpenFolder(DataStore.InstallDir); };
            Button logs = new GhostButton(P, "打开日志目录");
            AddButton(service, logs, 296, 122, 132);
            logs.Click += delegate { RimeBridge.OpenFolder(DataStore.LogsDir); };

            CardPanel about = NewCard(138);
            AddLabel(about, "数据根目录", 11f, true, P.Text, 24, 20);
            AddLabel(about, DataStore.Root, 9.5f, false, P.Muted, 24, 52);
            AddWrap(about, "每个输入方案拥有独立文件夹与 build；themes 保存浅色与深色主题。原有 Rime 数据不会被覆盖。", 9f, false, P.Muted, 24, 82, 620);
            Button openRoot = new GhostButton(P, "打开数据根目录");
            AddButton(about, openRoot, 0, 92, 120);
            openRoot.Location = new Point(about.Width - 144, 88);
            about.Resize += delegate { openRoot.Location = new Point(Math.Max(24, about.Width - openRoot.Width - 24), 88); };
            openRoot.Click += delegate { RimeBridge.OpenFolder(DataStore.Root); };
        }

        private void BuildStatRow()
        {
            Panel row = new Panel { Height = 190, Width = 700, BackColor = P.Bg, Margin = new Padding(0, 0, 0, 16) };
            CardPanel schemeCard = new CardPanel(P, 0);
            CardPanel themeCard = new CardPanel(P, 0);
            row.Controls.Add(schemeCard);
            row.Controls.Add(themeCard);
            Stack.Controls.Add(row);
            Dictionary<string, object> state = Form.State;
            string activeId = DataStore.GetActiveProfile(state);
            ProfileInfo activeProfile = null;
            foreach (ProfileInfo p in DataStore.GetProfiles()) if (p.Id == activeId) { activeProfile = p; break; }
            ThemeInfo theme = ThemeInfo.Find(DataStore.GetActiveTheme(state));
            if (theme == null) theme = ThemeInfo.DefaultBuiltin();

            Label schemeTitle = AddLabel(schemeCard, "当前输入方案", 9.5f, false, P.Muted, 24, 20);
            Label schemeName = AddLabel(schemeCard, activeProfile != null ? activeProfile.Name : activeId, 16f, true, P.Text, 24, 46);
            Pill schemeBadge = new Pill(P, "正在使用", P.Selection, P.Accent);
            schemeBadge.Location = new Point(260, 18);
            schemeCard.Controls.Add(schemeBadge);
            Label schemeDesc = AddWrap(schemeCard, activeProfile != null ? (string.IsNullOrEmpty(activeProfile.Description) ? "独立方案文件夹 · " + activeProfile.SchemaCount + " 个方案定义" : activeProfile.Description) : "未找到当前方案目录，请前往方案管理页面导入或启用。", 9f, false, P.Muted, 24, 84, 320);
            Button manage = new AccentButton(P, "打开方案管理");
            Button wizard = new GhostButton(P, "设置向导");
            AddButton(schemeCard, manage, 24, 140, 130);
            AddButton(schemeCard, wizard, 164, 140, 100);
            manage.Click += delegate { Form.Navigate(1); };
            wizard.Click += delegate { Form.Navigate(2); };

            AddLabel(themeCard, "当前主题", 9.5f, false, P.Muted, 24, 20);
            AddLabel(themeCard, theme.Name, 16f, true, P.Text, 24, 46);
            Pill themeBadge = new Pill(P, "浅色 + 深色", P.Selection, P.Accent);
            themeBadge.Location = new Point(230, 18);
            themeCard.Controls.Add(themeBadge);
            AddWrap(themeCard, string.IsNullOrEmpty(theme.Description) ? "一套主题，两种明暗。" : theme.Description, 9f, false, P.Muted, 24, 84, 320);
            ColorSwatches swatches = new ColorSwatches(theme, P);
            swatches.Location = new Point(24, 162);
            swatches.Size = new Size(150, 16);
            themeCard.Controls.Add(swatches);
            Button themeBtn = new AccentButton(P, "更换主题");
            AddButton(themeCard, themeBtn, 180, 140, 116);
            themeBtn.Click += delegate { Form.Navigate(3); };

            row.Resize += delegate
            {
                int gap = 16;
                int w = Math.Max(240, (row.ClientSize.Width - gap) / 2);
                schemeCard.Bounds = new Rectangle(0, 0, w, row.ClientSize.Height);
                themeCard.Bounds = new Rectangle(w + gap, 0, Math.Max(200, row.ClientSize.Width - w - gap), row.ClientSize.Height);
                schemeBadge.Location = new Point(Math.Max(150, schemeCard.Width - schemeBadge.Width - 20), 18);
                themeBadge.Location = new Point(Math.Max(140, themeCard.Width - themeBadge.Width - 20), 18);
                schemeDesc.MaximumSize = new Size(Math.Max(120, schemeCard.Width - 48), 0);
                themeDescSet(themeCard, theme, swatches, row);
            };
            row.PerformLayout();
        }

        private Label themeDescSet(CardPanel card, ThemeInfo theme, ColorSwatches swatches, Panel row)
        {
            foreach (Control c in card.Controls) if (c is Label && c.Location.Y == 84) { c.MaximumSize = new Size(Math.Max(120, card.Width - 48), 0); return (Label)c; }
            return null;
        }
    }

    public class ColorSwatches : Control
    {
        private readonly ThemeInfo _theme;
        private readonly Palette _p;
        public ColorSwatches(ThemeInfo theme, Palette p)
        {
            _theme = theme;
            _p = p;
            BackColor = _p.Surface;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(_p.Surface);
            string[] keys = { "accent", "surface_alt", "selection", "muted" };
            string[] fallback = { "#2E6A4F", "#ECF2ED", "#DDEBE1", "#5F7166" };
            for (int i = 0; i < keys.Length; i++)
            {
                using (SolidBrush b = new SolidBrush(_theme.Swatch("light", keys[i], fallback[i]))) g.FillEllipse(b, i * 26, 0, 16, 16);
                using (SolidBrush b = new SolidBrush(_theme.Swatch("dark", keys[i], "#98AC9F"))) g.FillEllipse(b, 96 + i * 18, 1, 12, 12);
            }
        }
    }
}
