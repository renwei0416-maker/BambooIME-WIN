using System;
using System.Drawing;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// 「扩展功能」入口页：已接入的能力从这里进入各自的设置页，
    /// 不写任何配置文件，也不显示虚假的开关。
    /// </summary>
    public class ExtensionsPage : BambooPage
    {
        public ExtensionsPage(MainForm form) : base(form)
        {

            string[,] live =
            {
                { "语音输入", "离线 Sherpa 流式识别 · 全局热键 · 状态条麦克风入口", "打开语音设置", "13" },
                { "输入回退", "打个触发码回退刚上屏的文字 · 候选与语音上屏均可回退", "打开回退设置", "14" },
                { "AI 助手", "组合键请 AI 翻译、润色、扩写 · 回复直接写回光标", "打开 AI 设置", "15" },
                { "快捷动作", "拼写中键入触发码 · 撤销、复制、删行、移动光标、搜索与 AI 模式", "打开动作设置", "16" },
                { "手写板", "离线手写识别 · 托盘小三角唤出 · 停顿、候选数、拼音、笔宽", "打开手写板设置", "17" },
                { "剪贴板", "历史记录 · 托盘小三角唤出 · 搜索收藏多选 · 脱敏显示", "打开剪贴板设置", "18" },
                { "截图", "框选屏幕区域 · 复制到剪贴板或保存 PNG · 托盘/小三角菜单唤出", "打开截图设置", "19" },
                { "外语学习", "候选窗下方看外语词条 · 英、日词库按需下载或导入 · 点词上屏", "打开外语学习设置", "22" },
                { "文曲星", "候选窗下方看诗词名句词条 · 展开全文、点正文上屏 · 10 个词包内置", "打开文曲星设置", "23" },
                { "打字练习", "双拼 / 辅码练字 · 三角菜单唤出独立面板 · 按字频或随机出题", "打开打字练习设置", "25" }
            };
            CardPanel liveCard = NewCard(70 + live.GetLength(0) * 64);
            AddLabel(liveCard, "已接入", 12f, true, P.Text, 24, 18);
            int ly = 56;
            for (int i = 0; i < live.GetLength(0); i++)
            {
                int page = int.Parse(live[i, 3]);
                AddLabel(liveCard, live[i, 0], 11.5f, true, P.Text, 24, ly);
                Label desc = AddLabel(liveCard, live[i, 1], 9.5f, false, P.Muted, 150, ly + 3);
                desc.AutoSize = false;
                desc.AutoEllipsis = true;
                desc.Location = new Point(150, ly + 3);
                desc.Size = new Size(440, 22);
                desc.TextAlign = ContentAlignment.MiddleLeft;
                Button open = new AccentButton(P, live[i, 2]);
                AddButton(liveCard, open, 600, ly - 6, 170, 36);
                open.Click += delegate { Form.Navigate(page); };
                ly += 64;
            }

        }
    }
}
