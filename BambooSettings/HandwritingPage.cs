using System;
using System.Drawing;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// 「扩展功能 → 手写板」设置页：只保留四项已批准的选项——识别停顿、候选数量、显示拼音、画笔粗细。
    /// 手写板随输入法内置（托盘下方小三角唤出、左键书写、离线 ONNX 识别），因此不提供启停开关，
    /// 也没有模型下载、导入或版本控件。读写全部经由 HandwritingSettings（bamboo-handwriting.ini）。
    /// </summary>
    public class HandwritingPage : BambooPage
    {
        private readonly HandwritingSettings _settings;
        private readonly NumericUpDown _numDelay;
        private readonly NumericUpDown _numCandidates;
        private readonly CheckBox _chkPinyin;
        private readonly NumericUpDown _numPenWidth;
        private readonly Label _note;

        public HandwritingPage(MainForm form) : base(form)
        {
            _settings = HandwritingSettings.Load();

            HeroPanel hero = new HeroPanel(P, "手写板", "托盘小三角唤出、左键书写、离线 ONNX 识别。只保留四项常用选项，模型随安装包内置。");
            hero.Width = 700;
            Stack.Controls.Add(hero);

            // ── 识别与候选 ────────────────────────────────────────────
            CardPanel recognition = NewCard(318);
            AddLabel(recognition, "识别与候选", 12f, true, P.Text, 24, 18);

            AddLabel(recognition, "识别停顿（毫秒）", 10f, true, P.Text, 24, 62);
            _numDelay = MakeNum(recognition, HandwritingInfo.MinRecognitionDelayMs, HandwritingInfo.MaxRecognitionDelayMs,
                _settings.RecognitionDelayMs, 200, 56, 100, HandwritingInfo.RecognitionDelayStepMs);
            AddWrap(recognition, "写完最后一笔后等待多久开始识别。范围 300–1500 毫秒，步长 50，默认 700；保存时会按 50 毫秒对齐。调大更从容，调小更跟手。", 9f, false, P.Muted, 24, 94, 660);

            AddLabel(recognition, "候选数量", 10f, true, P.Text, 24, 142);
            _numCandidates = MakeNum(recognition, HandwritingInfo.MinCandidateCount, HandwritingInfo.MaxCandidateCount,
                _settings.CandidateCount, 200, 136, 100, 1);
            AddWrap(recognition, "每次识别最多给出的候选字词数量。范围 4–12，默认 8。", 9f, false, P.Muted, 24, 174, 660);

            _chkPinyin = new CheckBox
            {
                Text = "在候选中显示拼音（默认开启）", AutoSize = true, Location = new Point(24, 222),
                Font = new Font("Microsoft YaHei UI", 10f), ForeColor = P.Text, BackColor = Color.Transparent,
                UseVisualStyleBackColor = false, Checked = _settings.ShowPinyin, Cursor = Cursors.Hand
            };
            recognition.Controls.Add(_chkPinyin);
            AddWrap(recognition, "勾选后，每个候选旁边会显示对应的拼音，方便确认读音；取消勾选则只显示候选字词。", 9f, false, P.Muted, 24, 254, 660);

            // ── 画笔与保存 ────────────────────────────────────────────
            CardPanel pen = NewCard(352);
            AddLabel(pen, "画笔与保存", 12f, true, P.Text, 24, 18);

            AddLabel(pen, "画笔粗细", 10f, true, P.Text, 24, 62);
            _numPenWidth = MakeNum(pen, HandwritingInfo.MinPenWidth, HandwritingInfo.MaxPenWidth,
                _settings.PenWidth, 200, 56, 100, 1);
            AddWrap(pen, "可选 1–8，默认 3。数值越大笔迹越粗；手写板会按屏幕 DPI 缩放笔宽，在不同缩放下观感一致。", 9f, false, P.Muted, 24, 94, 660);

            Button save = new AccentButton(P, "保存设置");
            AddButton(pen, save, 24, 164, 140);
            _note = AddLabel(pen, "更改后点「保存设置」生效。", 9f, false, P.Muted, 180, 174);
            save.Click += delegate { SaveSettings(); };

            AddWrap(pen, "手写板随安装包内置离线 ONNX 模型，识别完全在本机完成。这里只保留四项精简选项，不提供启停开关，也没有模型下载、导入或版本设置。", 9f, false, P.Muted, 24, 224, 660);
        AddWrap(pen, "设置写入当前方案数据目录下的 bamboo-handwriting.ini（UTF-8 无 BOM），供手写板读取。", 9f, false, P.Muted, 24, 288, 660);

            AutoFlowAll();
        }

        /// <summary>「恢复本页默认」：把 bamboo-handwriting.ini 写回四项出厂默认值。</summary>
        public override bool SupportsResetDefaults { get { return true; } }

        public override void ResetDefaults()
        {
            string error;
            if (!HandwritingSettings.Defaults().TrySave(out error))
                throw new InvalidOperationException(error ?? "无法写入手写板配置文件。");
        }

        private NumericUpDown MakeNum(Control parent, int min, int max, int value, int x, int y, int width, int increment)
        {
            NumericUpDown num = new NumericUpDown
            {
                Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, value)),
                Increment = increment, DecimalPlaces = 0,
                Location = new Point(x, y), Size = new Size(width, 26),
                BackColor = P.Surface, ForeColor = P.Text, BorderStyle = BorderStyle.FixedSingle
            };
            parent.Controls.Add(num);
            return num;
        }

        private void SaveSettings()
        {
            _settings.RecognitionDelayMs = (int)_numDelay.Value;
            _settings.CandidateCount = (int)_numCandidates.Value;
            _settings.ShowPinyin = _chkPinyin.Checked;
            _settings.PenWidth = (int)_numPenWidth.Value;
            _settings.Normalize();

            string error;
            if (!_settings.TrySave(out error))
            {
                _note.ForeColor = ThemeUi.ErrorColor(P);
                _note.Text = "保存失败，原配置未改动。";
                Form.ShowError("保存手写板设置失败", (error ?? "未知错误") + "\r\n\r\n配置文件：" + HandwritingInfo.ConfigPath);
                return;
            }

            // 回写归一后的值，让界面与写入 INI 的内容一致（例如停顿被对齐到 50ms 步长）。
            SetValue(_numDelay, _settings.RecognitionDelayMs);
            SetValue(_numCandidates, _settings.CandidateCount);
            SetValue(_numPenWidth, _settings.PenWidth);
            _chkPinyin.Checked = _settings.ShowPinyin;

            _note.ForeColor = P.Muted;
            _note.Text = "已保存（" + DateTime.Now.ToString("HH:mm:ss") + "）。";
        }

        private static void SetValue(NumericUpDown num, int value)
        {
            decimal v = value;
            if (v < num.Minimum) v = num.Minimum;
            if (v > num.Maximum) v = num.Maximum;
            num.Value = v;
        }
    }
}
