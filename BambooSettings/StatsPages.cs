using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// 「工作台 → 输入统计 → 输入报告」。
    /// 所有数字都来自 WeaselServer 的只读本机统计快照；这个页面自己不做累计，
    /// 也不读取任何按键日志。切换时间或刷新只重新拉取一次快照。
    /// </summary>
    public sealed class StatsReportPage : BambooPage
    {
        private readonly StatsRangeToolbar _toolbar;
        private readonly StatsNoticeBar _notice;
        private readonly StatsHeroCard _hero;
        private readonly StatsMetricGrid _metrics;
        private readonly StatsTrendCard _trend;
        private readonly StatsDonutCard _donut;
        private readonly StatsHeatmapCard _heat;
        private readonly StatsSchemaCard _schema;
        private readonly AccentButton _export;
        private readonly GhostButton _copy;
        private readonly GhostButton _clear;
        private readonly GhostButton _privacy;
        private StatsReport _report = new StatsReport();
        private int _days = StatsClient.RangeWeek;
        private bool _loaded;
        private bool _busy;

        public StatsReportPage(MainForm form) : base(form)
        {
            _toolbar = new StatsRangeToolbar(P)
            {
                Height = 40, Width = 860, Margin = new Padding(0, 0, 0, 10)
            };
            _toolbar.RangeChanged += delegate(int days) { LoadReport(days); };
            _toolbar.RefreshRequested += delegate { LoadReport(_days); };
            Stack.Controls.Add(_toolbar);

            _notice = new StatsNoticeBar(P) { Height = 42, Width = 860, Margin = new Padding(0, 0, 0, 12), Visible = false };
            Stack.Controls.Add(_notice);

            _hero = AddCard(new StatsHeroCard(P), 0, 14);
            _metrics = AddCard(new StatsMetricGrid(P), 0, 12);
            _trend = AddCard(new StatsTrendCard(P), 0, 14);
            _donut = AddCard(new StatsDonutCard(P), 0, 14);
            _heat = AddCard(new StatsHeatmapCard(P), 0, 14);
            _schema = AddCard(new StatsSchemaCard(P), 0, 14);

            FlowLayoutPanel actions = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = P.Bg,
                Margin = new Padding(0, 2, 0, 12), Padding = new Padding(0)
            };
            _export = new AccentButton(P, "导出统计图");
            _copy = new GhostButton(P, "复制摘要");
            _clear = new GhostButton(P, "清空统计数据");
            _privacy = new GhostButton(P, "隐私说明");
            _export.Size = new Size(128, 34);
            _copy.Size = new Size(108, 34);
            _clear.Size = new Size(128, 34);
            _privacy.Size = new Size(108, 34);
            int marginIndex = 0;
            foreach (Button button in new Button[] { _export, _copy, _clear, _privacy })
            {
                button.Margin = new Padding(0, 0, 10, 0);
                button.Height = 34;
                actions.Controls.Add(button);
                marginIndex++;
            }
            Stack.Controls.Add(actions);

            Label footnote = UiKit.Label("统计只保存在这台电脑。报告不记录输入原文、候选词、剪贴板内容或语音音频。", 9f, false, P.Muted);
            footnote.AutoSize = true;
            footnote.MaximumSize = new Size(900, 0);
            footnote.Margin = new Padding(0, 0, 0, 12);
            Stack.Controls.Add(footnote);

            _export.Click += delegate { ExportPng(); };
            _copy.Click += delegate { CopySummary(); };
            _clear.Click += delegate { ClearData(); };
            _privacy.Click += delegate { ShowPrivacy(); };
            SetButtonsEnabled(false, false, false);
        }

        private T AddCard<T>(T card, int topMargin, int bottomMargin) where T : StatsCard
        {
            card.Width = 860;
            card.Margin = new Padding(0, topMargin, 0, bottomMargin);
            Stack.Controls.Add(card);
            return card;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (_loaded) return;
            _loaded = true;
            BeginInvoke(new Action(delegate
            {
                if (!IsDisposed) LoadReport(_days);
            }));
        }

        private void SetButtonsEnabled(bool export, bool copy, bool clear)
        {
            _export.Enabled = export;
            _copy.Enabled = copy;
            _clear.Enabled = clear;
        }

        /// <summary>
        /// 报告卡片会随区间数据改变高度（尤其方案卡），内联提示条也会显示/隐藏。
        /// FlowLayoutPanel 自动滚动范围不一定随子控件高度变化刷新；这里按实际可见子项重算，
        /// 确保底部操作按钮与隐私脚注能滚到可见区域，切换回空区间时也能收回多余高度。
        /// </summary>
        private void RefreshReportScrollExtent()
        {
            Stack.PerformLayout();
            int bottom = 0;
            foreach (Control c in Stack.Controls)
                if (c.Visible) bottom = Math.Max(bottom, c.Bottom);
            if (bottom > 0)
                Stack.AutoScrollMinSize = new Size(0, bottom + Stack.Padding.Bottom + 4);
            Stack.PerformLayout();
        }

        private void LoadReport(int days)
        {
            if (_busy) return;
            if (days != StatsClient.RangeWeek && days != StatsClient.RangeMonth) days = StatsClient.RangeAll;
            _busy = true;
            StatsReport report = null;
            try
            {
                RunBusy(Form, delegate { report = StatsClient.LoadReport(days); });
            }
            finally { _busy = false; }
            _days = days;
            _toolbar.SetDays(days);
            _report = report ?? StatsReport.Failure("无法读取输入统计");
            _hero.SetReport(_report);
            _metrics.SetReport(_report);
            _trend.SetReport(_report);
            _donut.SetReport(_report);
            _heat.SetReport(_report);
            _schema.SetReport(_report);

            if (!_report.Ok)
            {
                SetButtonsEnabled(false, false, false);
                string detail = StatsClient.ServerError(_report.Error);
                _notice.SetMessage("读取输入统计失败：" + detail, true);
                RefreshReportScrollExtent();
                return;
            }
            bool hasData = _report.HasData;
            SetButtonsEnabled(true, hasData, true);
            if (!_report.Enabled)
                _notice.SetMessage("输入统计已暂停记录；历史数据仍然可以查看、导出或清空。到「统计设置」重新开启。", false);
            else if (!hasData)
                _notice.SetMessage("这个时间范围内还没有输入统计。开始用 BambooIME 输入后，回到这里刷新即可查看。", false);
            else
                _notice.SetMessage("", false);
            RefreshReportScrollExtent();
        }

        private void ExportPng()
        {
            if (!_report.Ok) return;
            using (SaveFileDialog dialog = new SaveFileDialog())
            {
                dialog.Title = "导出输入统计图";
                dialog.Filter = "PNG 图片 (*.png)|*.png";
                dialog.AddExtension = true;
                dialog.DefaultExt = "png";
                dialog.OverwritePrompt = true;
                dialog.FileName = "BambooIME-输入统计-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".png";
                try
                {
                    string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                    if (!string.IsNullOrEmpty(pictures) && Directory.Exists(pictures)) dialog.InitialDirectory = pictures;
                }
                catch { }
                if (dialog.ShowDialog(Form) != DialogResult.OK) return;
                string path = dialog.FileName;
                string error = "";
                RunBusy(Form, delegate
                {
                    try
                    {
                        using (Bitmap bitmap = StatsReportExporter.Render(Form.P, _report, 1600))
                        using (FileStream stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                            bitmap.Save(stream, ImageFormat.Png);
                    }
                    catch (Exception ex) { error = ex.Message; }
                });
                if (error.Length > 0)
                {
                    _notice.SetMessage("导出失败：" + error, true);
                    return;
                }
                Form.ShowInfo("导出成功", "输入统计图已保存到：\r\n" + path);
            }
        }

        private void CopySummary()
        {
            if (!_report.Ok || !_report.HasData) return;
            try
            {
                Clipboard.SetText(StatsShareText.Build(_report));
                _notice.SetMessage("已把当前范围的文字摘要复制到剪贴板。", false);
            }
            catch (Exception ex)
            {
                _notice.SetMessage("复制摘要失败：" + ex.Message, true);
            }
        }

        private void ClearData()
        {
            if (!_report.Ok) return;
            string prompt = "确定要清空这台电脑上的全部输入统计吗？\r\n\r\n所有日期、方案使用、按键热力、速度与编码命中记录都会删除，无法恢复；统计开关的设置保持不变。";
            if (MessageBox.Show(Form, prompt, "清空全部统计数据", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK)
                return;
            if (_busy) return;
            _busy = true;
            StatsActionResult result = null;
            try
            {
                RunBusy(Form, delegate { result = StatsClient.Clear(); });
            }
            finally { _busy = false; }
            if (result == null || !result.Ok)
            {
                _notice.SetMessage("清空失败：" + StatsClient.ServerError(result == null ? "无法清空统计数据" : result.Error), true);
                return;
            }
            LoadReport(_days);
            if (result.SaveOk) _notice.SetMessage("全部输入统计已清空。", false);
            else _notice.SetMessage("内存中的统计已清空，但部分文件未能写入；请检查数据目录后重试。", true);
        }

        private void ShowPrivacy()
        {
            string text = "输入统计只保存在这台电脑的 BambooIME 数据目录，不上传、不云同步。\r\n\r\n" +
                "只记录汇总计数：上屏次数与字数、每日与每套输入方案、编码键与标记键次数、活跃用时与速度峰值、编码与上屏字符数量的分布。\r\n\r\n" +
                "不记录输入原文、候选词、剪贴板内容、语音音频，也不记录逐键时间线。导出统计图或复制摘要只包含当前选择的统计范围。\r\n\r\n" +
                "可在「统计设置」随时暂停记录或清空全部数据。";
            MessageBox.Show(Form, text, "输入统计与隐私", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    /// <summary>「工作台 → 输入统计 → 统计设置」：只负责本机开关与清空，不做任何联网操作。</summary>
    public sealed class StatsSettingsPage : BambooPage
    {
        private readonly CardPanel _statusCard;
        private readonly Label _statusTitle;
        private readonly Label _statusText;
        private readonly StatsSwitch _toggle;
        private readonly StatsNoticeBar _notice;
        private readonly GhostButton _clear;
        private readonly AccentButton _report;
        private bool _enabled = true;
        private bool _loaded;
        private bool _busy;

        public StatsSettingsPage(MainForm form) : base(form)
        {
            _notice = new StatsNoticeBar(P) { Height = 44, Width = 860, Margin = new Padding(0, 0, 0, 12), Visible = false };
            Stack.Controls.Add(_notice);

            _statusCard = NewCard(166);
            _statusTitle = AddLabel(_statusCard, "正在读取输入统计设置…", 11.5f, true, P.Text, 24, 22);
            _toggle = new StatsSwitch(P) { Location = new Point(760, 34), Enabled = false };
            _statusCard.Controls.Add(_toggle);
            _statusCard.Resize += delegate { _RestoreToggle(); };
            _statusText = AddWrap(_statusCard, "正在连接本机输入法统计服务。", 9.5f, false, P.Muted, 24, 64, 660);
            _toggle.Toggled += delegate(bool want) { OnToggle(want); };

            CardPanel info = NewCard(326);
            AddLabel(info, "只在本机，只记计数", 12f, true, P.Text, 24, 18);
            AddWrap(info, "输入统计用于回看自己的输入节奏，数据只保存在这台电脑的 BambooIME 数据目录，不上传、不云同步。", 9.5f, false, P.Muted, 24, 56, 820);
            AddLabel(info, "会记录什么", 10.5f, true, P.Accent, 24, 108);
            AddWrap(info, "• 每日上屏次数、字数与活跃用时；键盘与语音分开统计。\r\n" +
                "• 每套输入方案的上屏次数、字数与最近使用时间。\r\n" +
                "• 编码键与标记键（空格、回车、退格、选词数字等）的次数，用于键位热力。\r\n" +
                "• 编码键数—上屏字数分布，以及日常每分钟上屏字数和按键效率。", 9.5f, false, P.Text, 24, 140, 820);
            AddLabel(info, "不会记录什么", 10.5f, true, P.Accent, 24, 236);
            AddWrap(info, "不保存输入原文、候选词、剪贴板内容或语音音频，也不记录逐键时间线。", 9.5f, false, P.Text, 24, 268, 820);

            CardPanel manage = NewCard(170);
            AddLabel(manage, "管理统计数据", 12f, true, P.Text, 24, 18);
            AddWrap(manage, "暂停记录不会删除历史；清空操作不可撤销。导出与复制只使用当前报告里的汇总数字。", 9.5f, false, P.Muted, 24, 52, 820);
            _report = new AccentButton(P, "查看输入报告 →");
            _clear = new GhostButton(P, "清空全部统计数据");
            AddButton(manage, _report, 24, 100, 144, 36);
            AddButton(manage, _clear, 180, 100, 160, 36);
            _report.Click += delegate { Form.Navigate(20); };
            _clear.Click += delegate { ClearData(); };
            _clear.Enabled = false;
            AddWrap(manage, "开关的状态会写入本机数据目录；下方操作结果会显示在页面顶部。", 9f, false, P.Muted, 360, 112, 480);
            _RestoreToggle();
        }

        private void _RestoreToggle()
        {
            int x = Math.Max(24, _statusCard.ClientSize.Width - 78);
            if (_toggle.Left != x) _toggle.Left = x;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (_loaded) return;
            _loaded = true;
            BeginInvoke(new Action(delegate
            {
                if (!IsDisposed) LoadSettings();
            }));
        }

        private void UpdateStatus()
        {
            _statusTitle.Text = _enabled ? "输入统计正在记录" : "输入统计已暂停";
            _statusTitle.ForeColor = _enabled ? P.Text : P.Muted;
            _statusText.Text = _enabled
                ? "记录仅在本机进行。开始用 BambooIME 输入后，可在「输入报告」查看汇总、键位热力与趋势。"
                : "暂停后不再记录新的输入或按键；已有统计仍保留，可在「输入报告」查看、导出或清空。";
        }

        private void LoadSettings()
        {
            if (_busy) return;
            _busy = true;
            StatsSettingsInfo info = null;
            try
            {
                RunBusy(Form, delegate { info = StatsClient.LoadSettings(); });
            }
            finally { _busy = false; }
            if (info == null || !info.Ok)
            {
                _toggle.Enabled = false;
                _clear.Enabled = false;
                _statusTitle.Text = "统计服务暂不可用";
                _statusTitle.ForeColor = P.Muted;
                _statusText.Text = "还没有连接到本机输入法统计服务。请重新部署或启动输入法，然后重新打开本页。";
                _notice.SetMessage("读取设置失败：" + StatsClient.ServerError(info == null ? "无法读取统计设置" : info.Error), true);
                return;
            }
            _enabled = info.Enabled;
            _toggle.Enabled = true;
            _toggle.SetChecked(_enabled);
            _clear.Enabled = true;
            UpdateStatus();
            if (!info.SaveOk) _notice.SetMessage("已读取到当前统计状态，但配置文件暂时不可写；开关改动可能无法保留。", true);
            else _notice.SetMessage("", false);
        }

        private void OnToggle(bool want)
        {
            if (_busy) return;
            _busy = true;
            StatsSettingsInfo result = null;
            try
            {
                RunBusy(Form, delegate { result = StatsClient.SaveEnabled(want); });
            }
            finally { _busy = false; }
            if (result == null || !result.Ok)
            {
                _toggle.SetChecked(_enabled);
                _notice.SetMessage("修改统计开关失败：" + StatsClient.ServerError(result == null ? "统计设置未能保存" : result.Error), true);
                return;
            }
            _enabled = result.Enabled;
            _toggle.SetChecked(_enabled);
            UpdateStatus();
            if (!result.SaveOk)
                _notice.SetMessage("开关已在本次运行中生效，但设置未能写入数据目录；重启输入法后可能恢复原值。", true);
            else
                _notice.SetMessage(_enabled ? "统计记录已开启；从此刻起记录新的汇总计数。" : "统计记录已暂停；已有历史保持不变，随时可以重新开启。", false);
        }

        private void ClearData()
        {
            if (_busy) return;
            string prompt = "确定要清空这台电脑上的全部输入统计吗？\r\n\r\n所有日期、方案使用、按键热力、速度与编码命中记录都会删除，无法恢复；统计开关的设置保持不变。";
            if (MessageBox.Show(Form, prompt, "清空全部统计数据", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK)
                return;
            _busy = true;
            StatsActionResult result = null;
            try
            {
                RunBusy(Form, delegate { result = StatsClient.Clear(); });
            }
            finally { _busy = false; }
            if (result == null || !result.Ok)
            {
                _notice.SetMessage("清空失败：" + StatsClient.ServerError(result == null ? "无法清空统计数据" : result.Error), true);
                return;
            }
            if (result.SaveOk) _notice.SetMessage("全部输入统计已清空；统计开关保持不变。", false);
            else _notice.SetMessage("内存中的统计已清空，但部分文件未能写入；请检查数据目录后重试。", true);
        }
    }
}
