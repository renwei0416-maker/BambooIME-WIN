using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>wanxiang-pro 已存在 Pro 方案时的提醒选择。</summary>
    public enum ProOverwriteChoice
    {
        Cancel,
        Continue,
        RedeployOnly
    }

    /// <summary>提醒对话框：继续下载并覆盖，或取消下载只重新部署。</summary>
    public sealed class ProOverwriteDialog : Form
    {
        public ProOverwriteChoice Choice = ProOverwriteChoice.Cancel;

        public ProOverwriteDialog(Palette p)
        {
            Text = "万象 Pro 方案包已存在";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = p.Surface;
            ForeColor = p.Text;
            Font = new Font("Microsoft YaHei UI", 9f);
            ClientSize = new Size(620, 340);

            Label title = new Label
            {
                Text = "当前已经正在使用万象 Pro 方案，是否继续下载并覆盖方案文件夹？",
                Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold),
                ForeColor = p.Text, BackColor = p.Surface, AutoSize = true, Location = new Point(24, 20)
            };
            Controls.Add(title);

            Label body = new Label
            {
                Text = "wanxiang-pro 文件夹下已有万象 Pro 方案。\r\n\r\n" +
                       "“继续下载并覆盖”：下载所选辅助码包并覆盖现有文件。覆盖前会先停止输入法服务并确认退出，再备份整个 wanxiang-pro、清空 build 编译缓存；随后写入方案包与配置、重启服务并重新部署。操作期间输入法会短暂不可用。\r\n\r\n" +
                       "“取消下载只重新部署”：不下载，也不改动 wanxiang-pro 的方案包文件；只按当前选择的双拼与辅助码重写配置，随后重新部署。\r\n\r\n" +
                       "关闭此窗口则不执行任何操作。",
                ForeColor = p.Text, BackColor = p.Surface, AutoSize = true, MaximumSize = new Size(572, 0), Location = new Point(24, 58)
            };
            Controls.Add(body);

            Button continueButton = new AccentButton(p, "继续下载并覆盖");
            continueButton.Size = new Size(180, 36);
            continueButton.Location = new Point(24, 254);
            continueButton.Click += delegate { Choice = ProOverwriteChoice.Continue; DialogResult = DialogResult.OK; Close(); };
            Controls.Add(continueButton);

            Button redeployButton = new GhostButton(p, "取消下载只重新部署");
            redeployButton.Size = new Size(190, 36);
            redeployButton.Location = new Point(218, 254);
            redeployButton.Click += delegate { Choice = ProOverwriteChoice.RedeployOnly; DialogResult = DialogResult.OK; Close(); };
            Controls.Add(redeployButton);

            Label hint = new Label
            {
                Text = "继续下载并覆盖：停服 → 备份 → 清空 build → 覆盖 → 重启 → 写入配置 → 部署。",
                Font = new Font("Microsoft YaHei UI", 8.5f),
                ForeColor = p.Muted, BackColor = p.Surface, AutoSize = true, MaximumSize = new Size(572, 0), Location = new Point(24, 302)
            };
            Controls.Add(hint);
        }

        public static ProOverwriteChoice Ask(Form owner, Palette p)
        {
            using (ProOverwriteDialog dialog = new ProOverwriteDialog(p))
            {
                dialog.ShowDialog(owner);
                return dialog.Choice;
            }
        }
    }

    /// <summary>
    /// 万象 Pro 的进度对话框：variant 非空时执行下载/安装（overwrite 决定是否覆盖），
    /// variant 为空时只重写配置并重新部署。流程在对话框显示后于 UI 线程内同步执行并刷新状态。
    /// </summary>
    public sealed class ProInstallDialog : Form
    {
        private readonly Palette P;
        private readonly WanxiangVariant _variant;
        private readonly bool _shuangpin;
        private readonly string _scheme;
        private readonly int _aux;
        private readonly bool _overwrite;
        private readonly bool _redeployOnly;
        private Label _status;
        private Button _close;
        private readonly Stopwatch _watch = new Stopwatch();
        private long _lastPaintMs = -1000;
        private string _lastStatus = "准备中";
        private bool _running;
        private bool _started;
        private bool _cancelled;

        public WizardProOutcome Outcome;

        public ProInstallDialog(Palette p, WanxiangVariant variant, bool shuangpin, string scheme, int aux, bool overwrite)
        {
            P = p;
            _variant = variant;
            _shuangpin = shuangpin;
            _scheme = scheme;
            _aux = aux;
            _overwrite = overwrite;
            _redeployOnly = variant == null;

            Text = _redeployOnly ? "重新部署万象 Pro" : (_overwrite ? "下载并覆盖万象 Pro" : "下载并安装万象 Pro");
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = P.Surface;
            ForeColor = P.Text;
            Font = new Font("Microsoft YaHei UI", 9f);
            ClientSize = new Size(660, 300);

            string titleText = _redeployOnly ? "正在重新部署万象 Pro" : "正在准备 " + variant.Title;
            Label title = new Label
            {
                Text = titleText,
                Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold),
                ForeColor = P.Text, BackColor = P.Surface, AutoSize = true, Location = new Point(24, 18)
            };
            Controls.Add(title);

            string description;
            if (_redeployOnly)
            {
                description = "不下载、不改动方案包文件。将按当前选择的双拼与辅助码重写 wanxiang-pro 的配置，设为当前方案包并重新部署。";
            }
            else if (_overwrite)
            {
                description = "将下载「" + variant.Title + "」（" + WanxiangCatalog.SourceSizes(variant) + "；按实际来源核对大小与 SHA-256）并覆盖到 wanxiang-pro。\r\n" +
                              "写入前会停止输入法服务并确认退出，再备份整个 wanxiang-pro、清空 build 编译缓存；随后写入方案包、启动服务、写入配置并重新部署。";
            }
            else
            {
                description = "将下载「" + variant.Title + "」（" + WanxiangCatalog.SourceSizes(variant) + "；按实际来源核对大小与 SHA-256）并写入 wanxiang-pro。\r\n" +
                              "此分支不停止输入法服务、不清空 build；写入完成后写入配置、设为当前方案包并重新部署。";
            }
            Label desc = new Label
            {
                Text = description,
                ForeColor = P.Muted, BackColor = P.Surface, AutoSize = true, MaximumSize = new Size(612, 0), Location = new Point(24, 58)
            };
            Controls.Add(desc);

            _status = new Label
            {
                Text = "准备中 …",
                Font = new Font("Microsoft YaHei UI", 9f),
                ForeColor = P.Muted, BackColor = P.Surface,
                AutoSize = false, AutoEllipsis = true, Location = new Point(24, 164), Size = new Size(612, 48)
            };
            Controls.Add(_status);

            _close = new GhostButton(P, "关闭");
            _close.Size = new Size(100, 34);
            _close.Location = new Point(536, 244);
            _close.Enabled = false;
            _close.Click += delegate { Close(); };
            Controls.Add(_close);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_started) return;
            _started = true;
            BeginInvoke(new Action(delegate { Run(); }));
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_running)
            {
                e.Cancel = true;
                return;
            }
            _cancelled = true;
            base.OnFormClosing(e);
        }

        private void SetStatus(string text)
        {
            if (IsDisposed) return;
            _lastStatus = text;
            _status.Text = text;
            _status.ForeColor = P.Muted;
            Application.DoEvents();
        }

        private void ShowProgress(long got, long total)
        {
            if (IsDisposed) return;
            long ms = _watch.ElapsedMilliseconds;
            if (_lastPaintMs >= 0 && ms - _lastPaintMs < 120) return;
            _lastPaintMs = ms;
            string prefix = _lastStatus ?? "处理中";
            prefix = prefix.TrimEnd('…', ' ');
            string text = prefix + " " + DataStore.FormatBytes(got);
            if (total > 0)
            {
                int percent = (int)Math.Min(100, got * 100 / total);
                text += " / " + DataStore.FormatBytes(total) + "（" + percent + "%）";
            }
            _status.Text = text;
            Application.DoEvents();
        }

        private void Run()
        {
            if (_running || _cancelled || IsDisposed) return;
            _running = true;
            _close.Enabled = false;
            _watch.Reset();
            _watch.Start();
            _lastPaintMs = -1000;

            WizardProFlow flow = new WizardProFlow();
            flow.Status = delegate(string label) { SetStatus(label); };
            flow.Progress = delegate(long got, long total) { ShowProgress(got, total); };

            WizardProOutcome outcome;
            try
            {
                outcome = _redeployOnly
                    ? flow.Redeploy(_shuangpin, _scheme, _aux)
                    : flow.Install(_variant, _shuangpin, _scheme, _aux, _overwrite);
            }
            catch (Exception ex)
            {
                outcome = new WizardProOutcome { Stage = "未知", Error = ex.Message };
            }
            Outcome = outcome;
            _running = false;

            if (outcome.Ok)
            {
                DialogResult = DialogResult.OK;
                Close();
                return;
            }

            _close.Enabled = true;
            _status.ForeColor = P.Text;
            _status.Text = "未完成（" + outcome.Stage + "）。可关闭窗口后重试。";

            string text = string.IsNullOrEmpty(outcome.Error) ? "未知错误" : outcome.Error;
            string title = "无法完成：" + outcome.Stage;
            if (outcome.ConfigWritten)
            {
                title = "配置已写入，但切换或部署失败";
                text += "\r\n\r\n配置已写入，但切换当前方案包或重新部署失败。可关闭后重试，或到“方案管理”检查当前方案包，稍后重新部署。";
            }
            else if (outcome.FilesWritten)
            {
                title = "方案包已写入，但配置或部署未完成";
                text += "\r\n\r\nwanxiang-pro 的方案包文件已更新，但写入配置或切换部署未成功。可关闭后重试，或到“方案管理”检查当前方案包。";
            }
            MessageBox.Show(this, text, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
