using System;
using System.Drawing;
using System.Windows.Forms;

namespace BambooIME
{
    public class UpdatesPage : BambooPage
    {
        public UpdatesPage(MainForm form) : base(form)
        {
            HeroPanel hero = new HeroPanel(P, "持续更新，来自苍竹。", "Windows 版从此以后使用 BambooIME 自有的发布源，不再依赖上游更新服务器。");
            hero.Width = 700;
            Stack.Controls.Add(hero);

            CardPanel update = NewCard(206);
            AddLabel(update, "软件更新", 12f, true, P.Text, 24, 18);
            AddLabel(update, "当前版本 " + UpdateChecker.CurrentVersion + "　·　" + (Environment.Is64BitProcess ? "64 位" : "32 位") + " 设置中心", 9.5f, false, P.Muted, 24, 54);
            AddWrap(update, "更新源为 BambooIME 的 GitHub Releases。发布 Windows 安装包时，将同时提供 update-win.json 供检查新版本。", 9.5f, false, P.Muted, 24, 82, 580);
            Button check = new AccentButton(P, "立即检查更新");
            AddButton(update, check, 24, 136, 148);
            check.Click += delegate
            {
                RunBusy(Form, delegate { UpdateChecker.Check(Form); });
            };
            Button release = new GhostButton(P, "打开发布页");
            AddButton(update, release, 184, 136, 118);
            release.Click += delegate { RimeBridge.OpenUrl(UpdateChecker.ReleasesPage); };
            Button android = new GhostButton(P, "Android 版项目");
            AddButton(update, android, 314, 136, 138);
            android.Click += delegate { RimeBridge.OpenUrl(UpdateChecker.AndroidPage); };

            CardPanel about = NewCard(206);
            AddLabel(about, "关于 BambooIME 苍竹输入法", 12f, true, P.Text, 24, 18);
            AddLabel(about, "BambooIME 苍竹输入法 · Windows", 13f, true, P.Text, 24, 54);
            AddWrap(about, "以 rime/weasel 0.18.0 为 Windows 内核，预装万物拼音基础方案，采用多方案独立目录与浅色/深色成对主题，并配有独立的设置中心。", 9.5f, false, P.Muted, 24, 86, 580);
            AddWrap(about, "设置中心外观使用浅色与深色两套主题；应用名、图标与设置入口均已改为 BambooIME 品牌。", 9f, false, P.Muted, 24, 144, 580);

            CardPanel license = NewCard(154);
            AddLabel(license, "许可与来源", 12f, true, P.Text, 24, 18);
            AddWrap(license, "Windows 内核：rime/weasel 0.18.0（GPLv3）。预装方案：wanxiang-base，取自 BambooIME Android 版，版本 18.4.0，CC BY 4.0。\r\n完整来源、版本信息与校验记录保存在项目的 README、docs 与各方案的 bamboo-package.json 中。", 9f, false, P.Muted, 24, 54, 580);
        }
    }
}
