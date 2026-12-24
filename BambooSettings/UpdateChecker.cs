using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Windows.Forms;

namespace BambooIME
{
    public static class UpdateChecker
    {
        public const string CurrentVersion = "0.0.1";
        public const string ReleasesPage = "https://github.com/renwei0416-maker/BambooIME/releases";
        public const string AndroidPage = "https://github.com/renwei0416-maker/BambooIME";

        public static bool IsNewer(string candidate, string current)
        {
            try
            {
                string left = candidate.Trim().TrimStart('v', 'V').Split('-', '+')[0];
                string right = current.Trim().TrimStart('v', 'V').Split('-', '+')[0];
                Version a, b;
                if (Version.TryParse(left, out a) && Version.TryParse(right, out b)) return a > b;
            }
            catch { }
            return false;
        }

        public static void Check(IWin32Window owner)
        {
            string feed = JsonUtil.Str(DataStore.LoadState(), "update_feed", "");
            try
            {
                if (string.IsNullOrEmpty(feed)) throw new InvalidOperationException("没有配置更新地址。");
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(feed);
                request.Timeout = 7000;
                request.ReadWriteTimeout = 7000;
                request.UserAgent = "BambooIME/" + CurrentVersion;
                request.AllowAutoRedirect = true;
                string body;
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                using (StreamReader reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                    body = reader.ReadToEnd();
                Dictionary<string, object> data = JsonUtil.Parse(body);
                string version = JsonUtil.Str(data, "version", "");
                if (string.IsNullOrEmpty(version)) throw new InvalidDataException("更新源返回的数据缺少 version。");
                if (IsNewer(version, CurrentVersion))
                {
                    string url = JsonUtil.Str(data, "url", ReleasesPage);
                    string notes = JsonUtil.Str(data, "notes", "");
                    string message = "发现新版本 " + version + "（当前 " + CurrentVersion + "）。";
                    if (!string.IsNullOrEmpty(notes)) message += "\r\n\r\n" + notes;
                    message += "\r\n\r\n是否打开发布页获取安装包？";
                    if (MessageBox.Show(owner, message, "发现新版本", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                        RimeBridge.OpenUrl(url);
                }
                else MessageBox.Show(owner, "当前已是最新版本（" + CurrentVersion + "）。", "检查更新", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner,
                    "暂时无法连接 BambooIME 自有发布源。\r\n\r\n" + feed + "\r\n\r\n" + ex.Message +
                    "\r\n\r\n也可以直接打开发布页：" + ReleasesPage,
                    "检查更新", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
    }
}
