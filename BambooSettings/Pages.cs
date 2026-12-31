using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace BambooIME
{
    public static class Pages
    {
        public const int LastIndex = 26;

        /// <summary>六个导航分组包含的页面索引（与 Sidebar 的六个入口一一对应）。</summary>
        public static readonly int[][] Groups =
        {
            new[] { 0, 1, 8 },
            new[] { 2, 5, 24, 26 },
            new[] { 3, 4, 11 },
            new[] { 6, 9, 10, 7 },
            new[] { 12, 13, 14, 15, 16, 17, 18, 19, 22, 23, 25 },
            new[] { 20, 21 }
        };

        public static int GroupOf(int pageIndex)
        {
            for (int g = 0; g < Groups.Length; g++) if (Array.IndexOf(Groups[g], pageIndex) >= 0) return g;
            return 1;
        }

        public static int[] GroupPages(int group)
        {
            return Groups[Math.Max(0, Math.Min(Groups.Length - 1, group))];
        }

        public static string Title(int index)
        {
            switch (index)
            {
                case 0: return "概览";
                case 1: return "方案管理";
                case 2: return "输入配置向导";
                case 3: return "主题";
                case 4: return "候选样式";
                case 5: return "万象拼音";
                case 6: return "数据与迁移";
                case 8: return "方案工具";
                case 9: return "词库导入";
                case 10: return "用户词管理";
                case 11: return "状态条指示器";
                case 12: return "扩展功能";
                case 13: return "语音输入";
                case 14: return "输入回退";
                case 15: return "AI 助手";
                case 16: return "快捷动作";
                case 17: return "手写板";
                case 18: return "剪贴板";
                case 19: return "截图";
                case 20: return "输入报告";
                case 21: return "统计设置";
                case 22: return "外语学习";
                case 23: return "文曲星";
                case 24: return "自定义短语";
                case 25: return "打字练习";
                case 26: return "符号面板";
                default: return "更新与关于";
            }
        }

        public static string Subtitle(int index)
        {
            switch (index)
            {
                case 0: return "输入体验，一目了然。";
                case 1: return "方案包、启用的输入方案与当前选择，都在这里管理。";
                case 2: return "配置万象拼音、五笔或郑码；五笔与郑码确认后才从内置压缩包解压、写入并部署。";
                case 3: return "一套主题，同时照亮浅色与深色。";
                case 4: return "调整候选窗的文字、布局与配色，实时预览后再保存部署。";
                case 5: return "为万象拼音准备的专属设置入口。";
                case 6: return "数据根、备份与旧版 Rime 迁移。";
                case 8: return "从 GitHub / Gitee 获取完整方案包：先预览差异再写入，支持备份恢复与体检修复。";
                case 9: return "把 Rime 词库加入方案的主词库；只追加 import_tables，可逐个移除。";
                case 10: return "备份、恢复、导入导出用户词典，并通过 WebDAV 在多台设备之间同步。";
                case 11: return "按需选择悬浮状态条上显示的按钮与指示器。";
                case 12: return "语音输入、输入回退、AI 助手、快捷动作、手写板等新能力，都在这里陪你慢慢长大。";
                case 13: return "用声音代替打字：离线 Sherpa 模型，可自选全局热键与状态条入口。";
                case 14: return "打个触发码，把刚上屏的文字删掉重来；候选与语音上屏都会记入回退账本。";
                case 15: return "选一段文字或直接按组合键，让 AI 翻译、润色、扩写或回复，结果写回光标处。";
                case 16: return "在拼写中键入触发码，直接发送常用按键：撤销、复制、删行、移动光标、搜索与 AI 模式。";
                case 17: return "托盘小三角唤出、左键书写、离线 ONNX 识别：只保留识别停顿、候选数量、显示拼音与画笔粗细四项。";
                case 18: return "托盘小三角唤出剪贴板历史：记录开关、历史上限、敏感内容隐藏、敏感关键词、单行粘贴与自动识别。";
                case 19: return "框选屏幕区域，复制到剪贴板或保存为 PNG：默认动作、保存位置与快捷键。";
                case 20: return "看见每一次敲击的节奏：仅本机统计，不记录输入原文。";
                case 21: return "输入统计只保存在这台电脑；随时暂停、导出或清空。";
                case 22: return "拼写时在候选窗下方看外语词条；英、日词库按需下载，点词即可上屏。";
                case 23: return "拼写时在候选窗下方看诗词名句词条：摘要、展开全文、点正文上屏；10 个词包随安装包内置。";
                case 24: return "不论当前使用哪个输入方案，编码匹配时短语排在候选第一位；可添加、修改、导入和导出短语。";
                case 25: return "三角菜单唤出独立练习面板：双拼或辅码两种模式、按字频或随机出题，答对自动下一题，面板可拖动、可隐藏。";
                case 26: return "为符号面板的「表情」页下载 Noto Color Emoji：双源测速、校验后安装，新表情不再显示为方框。";
                default: return "从 BambooIME 自有发布源获取新版本。";
            }
        }

        public static BambooPage Build(int index, MainForm form)
        {
            switch (index)
            {
                case 0: return new OverviewPage(form);
                case 1: return new ProfilesPage(form);
                case 2: return new WizardPage(form);
                case 3: return new ThemesPage(form);
                case 4: return new AppearancePage(form);
                case 5: return new WanxiangPage(form);
                case 6: return new DataPage(form);
                case 8: return new SchemeToolPage(form);
                case 9: return new DictImportPage(form);
                case 10: return new UserWordsPage(form);
                case 11: return new StatusBarPage(form);
                case 12: return new ExtensionsPage(form);
                case 13: return new VoicePage(form);
                case 14: return new RevertPage(form);
                case 15: return new AiPage(form);
                case 16: return new ActionsPage(form);
                case 17: return new HandwritingPage(form);
                case 18: return new ClipboardPage(form);
                case 19: return new ScreenshotPage(form);
                case 20: return new StatsReportPage(form);
                case 21: return new StatsSettingsPage(form);
                case 22: return new GlossaryPage(form);
                case 23: return new WenquxingPage(form);
                case 24: return new CustomPhrasePage(form);
                case 25: return new PracticePage(form);
                case 26: return new SymbolPanelPage(form);
                default: return new UpdatesPage(form);
            }
        }
    }

    public abstract class BambooPage : UserControl
    {
        protected readonly MainForm Form;
        protected readonly Palette P;
        protected readonly FlowLayoutPanel Stack;
        private bool fitting;

        private sealed class FlowRow
        {
            public int Top;
            public int Span;
            public readonly List<Control> Controls = new List<Control>();
        }

        private sealed class FlowInfo
        {
            public int Padding;
            public int BaseHeight;
            public readonly List<FlowRow> Rows = new List<FlowRow>();
        }

        private readonly Dictionary<Control, FlowInfo> flowCards = new Dictionary<Control, FlowInfo>();
        private readonly Dictionary<Control, int> flowOffset = new Dictionary<Control, int>();
        private readonly Dictionary<Control, Size> flowDesign = new Dictionary<Control, Size>();
        private readonly HashSet<Control> flowHooked = new HashSet<Control>();
        private readonly HashSet<Control> flowBusy = new HashSet<Control>();

        /// <summary>本页是否支持标题栏的「恢复本页默认」。</summary>
        public virtual bool SupportsResetDefaults { get { return false; } }

        /// <summary>把本页相关设置恢复为出厂默认（只覆盖本页用到的键）。</summary>
        public virtual void ResetDefaults() { }

        /// <summary>当前页面滚动容器的纵向偏移（非负像素）。</summary>
        public int ScrollOffsetY
        {
            get
            {
                if (Stack.IsDisposed) return 0;
                return Math.Max(0, -Stack.AutoScrollPosition.Y);
            }
        }

        /// <summary>在重建后的页面布局完成后恢复纵向滚动位置；超出当前可滚动范围时由滚动容器钳制。</summary>
        public void RestoreScrollOffset(int y)
        {
            if (IsDisposed || Stack.IsDisposed) return;
            Stack.PerformLayout();
            Stack.AutoScrollPosition = new Point(0, Math.Max(0, y));
        }

        protected BambooPage(MainForm form)
        {
            Form = form;
            P = form.P;
            Dock = DockStyle.Fill;
            BackColor = P.Bg;
            Stack = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
                AutoScroll = true, BackColor = P.Bg, Padding = new Padding(28, 22, 28, 28)
            };
            Controls.Add(Stack);
            Stack.Resize += delegate { FitChildren(); };
        }

        protected void FitChildren()
        {
            if (fitting) return;
            fitting = true;
            try
            {
                int width = Stack.ClientSize.Width - Stack.Padding.Horizontal - 18;
                if (width < 320) width = 320;
                foreach (Control c in Stack.Controls) if (c.Width != width) c.Width = width;
            }
            finally { fitting = false; }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            FitChildren();
        }

        protected CardPanel NewCard(int height, int padding = 22)
        {
            CardPanel card = new CardPanel(P, padding)
            {
                Height = height, Width = Math.Max(320, Stack.ClientSize.Width - 46), Margin = new Padding(0, 0, 0, 16)
            };
            Stack.Controls.Add(card);
            return card;
        }

        protected Label AddLabel(Control parent, string text, float size, bool bold, Color color, int x, int y)
        {
            Label label = UiKit.Label(text, size, bold, color);
            label.Location = new Point(x, y);
            parent.Controls.Add(label);
            return label;
        }

        protected Label AddWrap(Control parent, string text, float size, bool bold, Color color, int x, int y, int width)
        {
            Label label = UiKit.Label(text, size, bold, color);
            label.Location = new Point(x, y);
            label.MaximumSize = new Size(Math.Max(80, width), 0);
            parent.Controls.Add(label);
            return label;
        }

        /// <summary>
        /// 让卡片里按固定坐标摆放的内容随换行文字自动下推：先按当前 Top 分行（相差 6px 内视为同一行），
        /// 每行的行距取下一条控件（或卡片底边）与本行的距离；当某个自动换行的 Label 因窗口变窄
        /// 变高、超出原行距时，把它下面的所有行整体下移，并同步加高卡片，避免帮助文字互相压住或被截断。
        /// 窗口重新变宽后按原始设计位置重算，间距会收回到设计值。可在重建卡片内容后再次调用以重新登记。
        /// </summary>
        protected void AutoFlow(CardPanel card, int padding = 22)
        {
            if (card == null) return;
            List<Control> items = new List<Control>();
            foreach (Control c in card.Controls) items.Add(c);
            items.Sort(delegate(Control a, Control b)
            {
                int t = a.Top.CompareTo(b.Top);
                return t != 0 ? t : a.Left.CompareTo(b.Left);
            });
            FlowInfo info = new FlowInfo { Padding = padding, BaseHeight = card.Height };
            foreach (Control c in items)
            {
                FlowRow row = null;
                if (info.Rows.Count > 0)
                {
                    FlowRow last = info.Rows[info.Rows.Count - 1];
                    if (Math.Abs(c.Top - last.Top) <= 6) row = last;
                    else
                    {
                        // 同一行的左右搭配（如「保存设置」按钮 + 右侧的提示 Label）：水平不相交但垂直区间重叠时仍算同一行，
                        // 这样下推时它们一起移动，不会把行内并排的提示挤到按钮下面。
                        foreach (Control sibling in last.Controls)
                        {
                            if (sibling.Left + sibling.Width <= c.Left && c.Top < sibling.Top + sibling.Height && c.Top + c.Height > sibling.Top)
                            {
                                row = last;
                                break;
                            }
                        }
                    }
                }
                if (row == null) { row = new FlowRow(); row.Top = c.Top; info.Rows.Add(row); }
                row.Controls.Add(c);
                flowOffset[c] = c.Top - row.Top;
                Label lbl = c as Label;
                if (lbl != null && lbl.MaximumSize.Width > 0 && !flowDesign.ContainsKey(c)) flowDesign[c] = lbl.MaximumSize;
            }
            for (int i = 0; i < info.Rows.Count; i++)
            {
                FlowRow row = info.Rows[i];
                int next = (i + 1 < info.Rows.Count) ? info.Rows[i + 1].Top : info.BaseHeight - padding;
                row.Span = Math.Max(1, next - row.Top);
            }
            flowCards[card] = info;
            if (flowHooked.Add(card)) card.Resize += delegate { RelayoutFlow(card); };
            RelayoutFlow(card);
        }

        /// <summary>对本页 Stack 里所有可见卡片启用自动下推（页面构造末尾调用一次）。</summary>
        protected void AutoFlowAll()
        {
            foreach (Control c in Stack.Controls)
            {
                CardPanel card = c as CardPanel;
                if (card != null && !flowCards.ContainsKey(card)) AutoFlow(card);
            }
        }

        private void RelayoutFlow(Control card)
        {
            FlowInfo info;
            if (!flowCards.TryGetValue(card, out info)) return;
            if (!flowBusy.Add(card)) return;
            try
            {
                int inner = card.ClientSize.Width;
                int shift = 0;
                foreach (FlowRow row in info.Rows)
                {
                    int need = 0;
                    foreach (Control c in row.Controls)
                    {
                        Label lbl = c as Label;
                        Size design;
                        if (lbl != null && flowDesign.TryGetValue(c, out design) && design.Width > 0)
                        {
                            int avail = inner - c.Left - info.Padding - 4;
                            if (avail < 80) avail = 80;
                            if (avail > design.Width) avail = design.Width;
                            if (lbl.MaximumSize.Width != avail) lbl.MaximumSize = new Size(avail, 0);
                        }
                        int off;
                        if (!flowOffset.TryGetValue(c, out off)) off = 0;
                        int bottom = off + c.Height;
                        if (bottom > need) need = bottom;
                    }
                    int extra = need > row.Span ? need - row.Span : 0;
                    foreach (Control c in row.Controls)
                    {
                        int off;
                        if (!flowOffset.TryGetValue(c, out off)) off = 0;
                        int top = row.Top + shift + off;
                        if (c.Top != top) c.Top = top;
                    }
                    shift += extra;
                }
                int height = info.BaseHeight + shift;
                if (card.Height != height) card.Height = height;
            }
            finally { flowBusy.Remove(card); }
        }

        /// <summary>按当前文本重新计算已登记卡片的高度与行距；只改文字、不重建卡片时调用。</summary>
        protected void ReflowCards()
        {
            List<Control> cards = new List<Control>(flowCards.Keys);
            foreach (Control card in cards) RelayoutFlow(card);
        }

        protected Button AddButton(Control parent, Button button, int x, int y, int width, int height = 36)
        {
            button.Location = new Point(x, y);
            button.Size = new Size(width, height);
            parent.Controls.Add(button);
            return button;
        }

        protected static void RunBusy(Form owner, Action action)
        {
            Cursor old = owner.Cursor;
            owner.Cursor = Cursors.WaitCursor;
            owner.UseWaitCursor = true;
            Application.DoEvents();
            try { action(); }
            finally
            {
                owner.UseWaitCursor = false;
                owner.Cursor = old;
                Application.DoEvents();
            }
        }

        protected void DeployNow()
        {
            ToolResult result = RimeBridge.Deploy();
            if (result.Ok) Form.ShowInfo("重新部署", "部署完成，配置已生效。");
            else Form.ShowError("重新部署失败", result.ToMessage());
            Form.RequestReload();
        }
    }
}
