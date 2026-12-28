using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace BambooIME
{
    /// <summary>
    /// 「输入配置 → 符号面板」（n52）：符号面板表情字体（Noto Color Emoji）的状态与下载管理。
    /// 字体是可选的：不装时符号面板的「表情」页仍用系统 Segoe UI Emoji，常见表情正常、新版 emoji 会显示为方框。
    /// 安装后保存到数据根下的 fonts\NotoColorEmoji.ttf，用大小 + SHA-256 校验，通过后才替换正式文件；
    /// WeaselServer 的符号面板自己检查字体文件的变化并重建字体集，不需要重启服务。
    /// </summary>
    public class SymbolPanelPage : BambooPage
    {
        private readonly string _target;
        private readonly Label _status;
        private readonly Label _detail;
        private readonly Label _probe;
        private readonly VoiceProgress _progress;
        private readonly Button _btnDownload;
        private readonly Button _btnCancel;
        private readonly Button _btnRemove;
        private readonly Button _btnOpen;
        private readonly Button _btnLicense;
        private readonly Timer _timer;

        private string _lastRender = "";
        // 校验结果缓存：文件长度或修改时间变了才重新算 SHA-256，400ms 的轮询不会反复读 10 MB。
        private string _verifyKey = "";
        private bool _verifyDone;
        private bool _verifyOk;
        private string _verifyError = "";

        public SymbolPanelPage(MainForm form) : base(form)
        {
            _target = EmojiFont.TargetPath(DataStore.Root);

            // ── 字体状态 ──────────────────────────────────────────────
            CardPanel state = NewCard(232);
            AddLabel(state, "符号面板表情字体", 12f, true, P.Text, 24, 18);
            AddWrap(state, "Noto Color Emoji 是 Google 发布的开源彩色表情字体（SIL OFL 1.1）。符号面板的「表情」页在装有这份字体后会用彩色、整形后的字形绘制 emoji：新版表情不再显示为方框，组合表情（ZWJ 序列、国旗、键帽）也会显示为单个字形。字体不随安装包分发，可按需下载（约 10.2 MB）。", 9.5f, false, P.Muted, 24, 52, 600);
            _status = AddLabel(state, "", 11f, true, P.Text, 24, 140);
            _detail = AddWrap(state, "", 9f, false, P.Muted, 24, 168, 620);

            // ── 下载与移除 ────────────────────────────────────────────
            CardPanel download = NewCard(330);
            AddLabel(download, "下载与更新", 12f, true, P.Text, 24, 18);
            AddWrap(download, "下载前会同时探测 CNB 与 GitHub 两端的响应速度：先试更快的一端，失败或校验不通过会自动换另一端。下载完成后先核对文件大小与 SHA-256，两项都匹配才会替换正式文件；半成品不会留在字体目录里。", 9.5f, false, P.Muted, 24, 52, 600);
            _progress = new VoiceProgress(P) { Location = new Point(24, 124), Size = new Size(560, 14), Visible = false };
            download.Controls.Add(_progress);
            _btnDownload = new AccentButton(P, "下载表情字体");
            AddButton(download, _btnDownload, 24, 156, 170);
            _btnCancel = new GhostButton(P, "取消");
            AddButton(download, _btnCancel, 206, 156, 96);
            _btnRemove = new GhostButton(P, "移除字体");
            AddButton(download, _btnRemove, 314, 156, 116);
            _btnOpen = new GhostButton(P, "打开字体文件夹");
            AddButton(download, _btnOpen, 442, 156, 150);
            _probe = AddWrap(download, "", 9f, false, P.Muted, 24, 208, 620);
            AddWrap(download, "字体保存位置：" + _target, 9f, false, P.Muted, 24, 246, 620);
            AddWrap(download, "下载完成后无需重启输入法：符号面板每次显示或重绘时会检查字体文件是否变化，变化后自动重新加载并清空旧缓存。", 9f, false, P.Muted, 24, 278, 620);

            // ── 许可与来源 ────────────────────────────────────────────
            CardPanel license = NewCard(250);
            AddLabel(license, "许可与来源", 12f, true, P.Text, 24, 18);
            AddWrap(license, "Noto Color Emoji 由 Google 开发，采用 SIL Open Font License 1.1（OFL-1.1）发布。字体按原样分发、未作修改；许可证全文（OFL.txt）随字体一起放在资源 Release 中，也可以点下面的按钮查看。", 9.5f, false, P.Muted, 24, 52, 600);
            AddWrap(license, "Copyright 2022 Google Inc.　·　字体版本 2.057（noto-emoji 20260911）\r\n文件大小 10,730,124 字节　·　SHA-256：15671215AB769FDC7162A045D56FD7D7E477C51B04E6B3C761D914D8FDD6CC44\r\n发布资源：emoji-font-v1（GitHub / CNB 双源）", 9f, false, P.Muted, 24, 108, 620);
            _btnLicense = new GhostButton(P, "查看 OFL 许可");
            AddButton(license, _btnLicense, 24, 186, 140);

            _btnDownload.Click += delegate
            {
                EmojiFontDownloader d = EmojiFontDownloader.Current;
                if (d.IsBusy) return;
                if (File.Exists(_target))
                {
                    long have = 0;
                    try { have = new FileInfo(_target).Length; } catch { }
                    if (MessageBox.Show(Form, "表情字体已存在（" + DataStore.FormatBytes(have) + "）。重新下载会替换现有文件，是否继续？", "重新下载表情字体", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                        return;
                }
                d.Start(_target);
                _lastRender = "";
                RefreshUi(true);
            };
            _btnCancel.Click += delegate
            {
                EmojiFontDownloader.Current.Cancel();
                _lastRender = "";
                RefreshUi(true);
            };
            _btnRemove.Click += delegate
            {
                EmojiFontDownloader d = EmojiFontDownloader.Current;
                if (d.IsBusy) return;
                if (MessageBox.Show(Form, "将删除已下载的符号面板表情字体（" + EmojiFont.FileName + "）。删除后「表情」页改用系统 Segoe UI Emoji，部分新版表情会显示为方框，是否继续？", "移除表情字体", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    return;
                try
                {
                    if (File.Exists(_target)) File.Delete(_target);
                    if (File.Exists(EmojiFont.PartPath(DataStore.Root))) File.Delete(EmojiFont.PartPath(DataStore.Root));
                    d.Dismiss();
                    DataStore.Log("emoji font removed: " + _target);
                }
                catch (Exception ex)
                {
                    Form.ShowError("移除表情字体失败", ex.Message);
                }
                _verifyDone = false;
                _lastRender = "";
                RefreshUi(true);
            };
            _btnOpen.Click += delegate
            {
                try
                {
                    string dir = Path.GetDirectoryName(_target);
                    Directory.CreateDirectory(dir);
                    Process.Start("explorer.exe", "\"" + dir + "\"");
                }
                catch (Exception ex)
                {
                    Form.ShowError("打开字体文件夹失败", ex.Message);
                }
            };
            _btnLicense.Click += delegate
            {
                try { Process.Start(new ProcessStartInfo(EmojiFont.LicenseUrl) { UseShellExecute = true }); }
                catch (Exception ex) { Form.ShowError("打开许可页面失败", ex.Message + "\r\n\r\n" + EmojiFont.LicenseUrl); }
            };

            _lastRender = "";
            RefreshUi(true);
            _timer = new Timer();
            _timer.Interval = 400;
            _timer.Tick += delegate { RefreshUi(false); };
            _timer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _timer != null)
            {
                try { _timer.Stop(); _timer.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }

        /// <summary>读取正式字体文件的状态；同一文件（长度与修改时间未变）只校验一次 SHA-256。</summary>
        private void ReadFontState(out bool exists, out bool valid, out string error, out long length)
        {
            exists = false;
            valid = false;
            error = "";
            length = 0;
            try
            {
                FileInfo fi = new FileInfo(_target);
                if (!fi.Exists) return;
                exists = true;
                length = fi.Length;
                string key = length + "|" + fi.LastWriteTimeUtc.Ticks;
                if (!_verifyDone || _verifyKey != key)
                {
                    _verifyKey = key;
                    _verifyDone = true;
                    try
                    {
                        _verifyError = EmojiFont.Verify(_target) ?? "";
                        _verifyOk = _verifyError.Length == 0;
                    }
                    catch (Exception ex)
                    {
                        _verifyError = "无法读取字体文件：" + ex.Message;
                        _verifyOk = false;
                    }
                }
                valid = _verifyOk;
                error = _verifyError;
            }
            catch (Exception ex)
            {
                exists = false;
                error = ex.Message;
            }
        }

        /// <summary>
        /// 刷新本页控件。每 400ms 由 Timer 调用；只有内容变化时才改控件文本，避免闪烁。
        /// 下载线程不碰任何控件，所有显示都从这里读 EmojiFontDownloader 的快照。
        /// </summary>
        private void RefreshUi(bool force)
        {
            if (_status == null) return;
            EmojiFontDownloader d = EmojiFontDownloader.Current;
            EmojiFontStage stage = d.Stage;
            bool busy = d.IsBusy;
            bool mine = d.Target == _target;

            bool exists;
            bool valid;
            string error;
            long length;
            ReadFontState(out exists, out valid, out error, out length);

            string key = stage + "|" + d.Bytes + "|" + d.Total + "|" + d.Speed + "|" + d.Message + "|" + d.Source + "|" + mine
                + "|" + d.GitHubMs + "|" + d.CnbMs + "|" + exists + "|" + valid + "|" + error + "|" + length;
            if (!force && key == _lastRender) return;
            _lastRender = key;

            _progress.Visible = busy;
            _progress.Value = busy ? (int)Math.Round(d.Progress * 100) : 0;
            _btnCancel.Enabled = busy;

            string probe = "";
            if (mine && (d.GitHubMs >= 0 || d.CnbMs >= 0))
            {
                probe = "测速：GitHub " + (d.GitHubMs >= 0 ? d.GitHubMs + " ms" : "不可用")
                    + "　·　CNB " + (d.CnbMs >= 0 ? d.CnbMs + " ms" : "不可用")
                    + "　·　首选 " + EmojiFont.HostLabel(EmojiFont.PreferredHost(d.GitHubMs, d.CnbMs));
            }
            if (_probe.Text != probe) _probe.Text = probe;

            if (busy)
            {
                _status.ForeColor = P.Text;
                _btnDownload.Enabled = false;
                _btnDownload.Text = "正在下载…";
                _btnRemove.Enabled = false;
                if (stage == EmojiFontStage.Probing)
                {
                    _status.Text = "正在探测下载源…";
                    _detail.Text = "正在依次检测 GitHub 与 CNB 的响应速度（各读取 1 字节），随后从更快的一端下载；任一端失败会自动换另一端。";
                }
                else if (stage == EmojiFontStage.Verifying)
                {
                    _status.Text = "正在校验字体文件…";
                    _detail.Text = "正在核对文件大小与 SHA-256，两项都匹配才会替换正式文件。保存位置：" + _target;
                }
                else
                {
                    string source = d.Source.Length > 0 ? d.Source : "准备中";
                    _status.Text = "正在下载表情字体（" + source + "）";
                    if (d.Total > 0)
                    {
                        string speed = d.Speed > 0 ? DataStore.FormatBytes(d.Speed) + "/s" : (d.Bytes > 0 ? "正在计算速度…" : "正在连接…");
                        _detail.Text = DataStore.FormatBytes(d.Bytes) + " / " + DataStore.FormatBytes(d.Total) + " · "
                            + Math.Round(d.Progress * 100) + "% · " + speed + "　保存位置：" + _target;
                    }
                    else if (d.Bytes > 0)
                        _detail.Text = "已下载 " + DataStore.FormatBytes(d.Bytes) + "　保存位置：" + _target;
                    else
                        _detail.Text = "正在连接 " + source + "…　保存位置：" + _target;
                }
            }
            else if (stage == EmojiFontStage.Failed && mine)
            {
                _status.ForeColor = ThemeUi.ErrorColor(P);
                _status.Text = "表情字体下载失败";
                _detail.Text = d.Message + "　可点「重试下载」重新开始。保存位置：" + _target;
                _btnDownload.Enabled = true;
                _btnDownload.Text = "重试下载";
                _btnRemove.Enabled = exists;
            }
            else if (exists && valid)
            {
                _status.ForeColor = P.Success;
                _status.Text = "已安装 Noto Color Emoji（" + DataStore.FormatBytes(length) + "）";
                string done = stage == EmojiFontStage.Done && mine && d.Source.Length > 0 ? "已从 " + d.Source + " 下载并通过 SHA-256 校验。" : "";
                _detail.Text = done + ((mine && stage == EmojiFontStage.Idle && d.Message.Length > 0) ? d.Message : "") + "符号面板的「表情」页会使用这份字体彩色渲染；面板下次显示或重绘时自动生效，无需重启输入法。保存位置：" + _target;
                _btnDownload.Enabled = true;
                _btnDownload.Text = "重新下载";
                _btnRemove.Enabled = true;
            }
            else if (exists)
            {
                _status.ForeColor = ThemeUi.ErrorColor(P);
                _status.Text = "字体文件校验未通过";
                _detail.Text = error + "　请点「重新下载」获取完整的字体文件。保存位置：" + _target;
                _btnDownload.Enabled = true;
                _btnDownload.Text = "重新下载";
                _btnRemove.Enabled = true;
            }
            else
            {
                _status.ForeColor = P.Muted;
                _status.Text = "尚未安装表情字体（使用系统 Segoe UI Emoji）";
                _detail.Text = ((mine && stage == EmojiFontStage.Idle && d.Message.Length > 0) ? d.Message + "　" : "") + "未安装时「表情」页回退到系统 Segoe UI Emoji：常见表情仍可显示，但新版 emoji（U+1F972、U+1FAE0、U+1FAF6 等）会显示为方框。下载约 10.2 MB，保存位置：" + _target;
                _btnDownload.Enabled = true;
                _btnDownload.Text = "下载表情字体";
                _btnRemove.Enabled = false;
            }
        }
    }
}
