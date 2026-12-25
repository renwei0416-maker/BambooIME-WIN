using System;
using System.Drawing;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// 「扩展功能」入口页：已接入的能力从这里进入各自的设置页；规划中的能力以清单形式展示，
    /// 不写任何配置文件，也不显示虚假的开关。
    /// </summary>
    public class ExtensionsPage : BambooPage
    {
        public ExtensionsPage(MainForm form) : base(form)
        {
            HeroPanel hero = new HeroPanel(P, "扩展功能", "语音输入、输入回退、AI 助手、快捷动作、手写板、剪贴板、截图已接入；外语学习等能力正在路上。");
            hero.Width = 700;
            Stack.Controls.Add(hero);

            string[,] live =
            {
                { "语音输入", "离线 Sherpa 流式识别 · 全局热键 · 状态条麦克风入口", "打开语音设置", "13" },
                { "输入回退", "打个触发码回退刚上屏的文字 · 候选与语音上屏均可回退", "打开回退设置", "14" },
                { "AI 助手", "组合键请 AI 翻译、润色、扩写 · 回复直接写回光标", "打开 AI 设置", "15" },
                { "快捷动作", "拼写中键入触发码 · 撤销、复制、删行、移动光标、搜索与 AI 模式", "打开动作设置", "16" },
                { "手写板", "离线手写识别 · 托盘小三角唤出 · 停顿、候选数、拼音、笔宽", "打开手写板设置", "17" },
                { "剪贴板", "历史记录 · 托盘小三角唤出 · 搜索收藏多选 · 脱敏显示", "打开剪贴板设置", "18" },
                { "截图", "框选屏幕区域 · 复制到剪贴板或保存 PNG · 托盘/小三角菜单唤出", "打开截图设置", "19" }
            };
            CardPanel liveCard = NewCard(70 + live.GetLength(0) * 64);
            AddLabel(liveCard, "已接入", 12f, true, P.Text, 24, 18);
            int ly = 56;
            for (int i = 0; i < live.GetLength(0); i++)
            {
                int page = int.Parse(live[i, 3]);
                AddLabel(liveCard, live[i, 0], 11.5f, true, P.Text, 24, ly);
                AddLabel(liveCard, live[i, 1], 9.5f, false, P.Muted, 150, ly + 3);
                Button open = new AccentButton(P, live[i, 2]);
                AddButton(liveCard, open, 600, ly - 6, 170, 36);
                open.Click += delegate { Form.Navigate(page); };
                ly += 64;
            }

            string[,] planned =
            {
                { "外语学习", "在候选窗或独立面板里复习生词，与用户词典联动。" },
                { "文曲星", "经典词典检索界面，按拼音、笔画或释义反查。" }
            };
            int cardHeight = 92 + planned.GetLength(0) * 64;
            CardPanel roadmap = NewCard(cardHeight);
            AddLabel(roadmap, "规划中", 12f, true, P.Text, 24, 18);
            AddWrap(roadmap, "以下能力尚未接入。这里只列出方向，不代表已经可用；具体功能会在各自的版本里交付。", 9.5f, false, P.Muted, 24, 48, 620);
            int y = 98;
            for (int i = 0; i < planned.GetLength(0); i++)
            {
                AddLabel(roadmap, planned[i, 0], 11f, true, P.Text, 24, y);
                AddWrap(roadmap, planned[i, 1], 9f, false, P.Muted, 150, y + 2, 470);
                Pill pill = new Pill(P, "规划中", UiKit.Blend(P.Surface, P.Muted, 0.14), P.Muted);
                pill.Location = new Point(640, y);
                roadmap.Controls.Add(pill);
                y += 64;
            }
        }
    }
}
