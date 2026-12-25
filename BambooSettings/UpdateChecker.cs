using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace BambooIME
{
    public sealed class UpdateRoute
    {
        public string Source { get; set; }
        public string Url { get; set; }

        public UpdateRoute()
        {
            Source = "";
            Url = "";
        }

        public UpdateRoute(string source, string url)
        {
            Source = source ?? "";
            Url = url ?? "";
        }
    }

    public sealed class UpdateManifest
    {
        public string Version { get; set; }
        public string Notes { get; set; }
        public List<UpdateRoute> Routes { get; private set; }

        public UpdateManifest()
        {
            Version = "";
            Notes = "";
            Routes = new List<UpdateRoute>();
        }
    }

    public sealed class UpdateFeedResult
    {
        public string FeedUrl { get; set; }
        public string Source { get; set; }
        public UpdateManifest Manifest { get; set; }
        public string Error { get; set; }

        public bool Succeeded { get { return Manifest != null; } }
    }

    public sealed class UpdateRouteTiming
    {
        public UpdateRoute Route { get; set; }
        public long Milliseconds { get; set; }

        public UpdateRouteTiming()
        {
            Milliseconds = -1;
        }

        public bool Succeeded { get { return Route != null && Milliseconds >= 0; } }
    }

    public static class UpdateChecker
    {
        public const string CurrentVersion = "0.0.3";
        public const string GitHubFeed = "https://github.com/renwei0416-maker/BambooIME-WIN/releases/latest/download/update-win.json";
        public const string CnbFeed = "https://cnb.cool/renwei.co/BambooIME-WIN/-/releases/latest/download/update-win.json";
        public const string ReleasesPage = "https://github.com/renwei0416-maker/BambooIME-WIN/releases";
        public const string AndroidPage = "https://github.com/renwei0416-maker/BambooIME";

        public static readonly string[] FeedUrls = new string[] { GitHubFeed, CnbFeed };
        public static readonly string[] FeedSources = new string[] { "GitHub", "CNB" };

        public const int RequestTimeoutMs = 6000;
        public const int RouteProbeTimeoutMs = 4000;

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

        private static string SourceLabel(string key)
        {
            string value = (key ?? "").Trim();
            if (value.StartsWith("github", StringComparison.OrdinalIgnoreCase)) return "GitHub";
            if (value.StartsWith("cnb", StringComparison.OrdinalIgnoreCase)) return "CNB";
            return value;
        }

        private static bool IsHttpUrl(string value)
        {
            Uri uri;
            return !string.IsNullOrEmpty(value) &&
                Uri.TryCreate(value, UriKind.Absolute, out uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }

        private static void AddRoute(UpdateManifest manifest, string source, string url)
        {
            string clean = (url ?? "").Trim();
            if (manifest == null || !IsHttpUrl(clean)) return;
            for (int i = 0; i < manifest.Routes.Count; i++)
                if (string.Equals(manifest.Routes[i].Url, clean, StringComparison.OrdinalIgnoreCase)) return;
            manifest.Routes.Add(new UpdateRoute(source, clean));
        }

        /// <summary>Parses a release update-win.json. network access is not required.</summary>
        public static UpdateManifest ParseManifest(string json, string feedSource)
        {
            if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("更新源返回了空内容。");
            Dictionary<string, object> data = JsonUtil.Parse(json);
            if (data == null) throw new InvalidDataException("更新源返回的数据格式不正确。");
            string version = JsonUtil.Str(data, "version", "").Trim();
            if (string.IsNullOrEmpty(version)) throw new InvalidDataException("更新源返回的数据缺少 version。");
            UpdateManifest manifest = new UpdateManifest();
            manifest.Version = version;
            manifest.Notes = JsonUtil.Str(data, "notes", "");

            object routesValue;
            if (data.TryGetValue("urls", out routesValue))
            {
                Dictionary<string, object> urls = routesValue as Dictionary<string, object>;
                if (urls != null)
                {
                    foreach (KeyValuePair<string, object> entry in urls)
                    {
                        string url = entry.Value as string;
                        AddRoute(manifest, SourceLabel(entry.Key), url);
                    }
                }
            }
            // Older manifests have a single url. Keep accepting them so both feeds can
            // still contribute a route while the release format is being rolled out.
            AddRoute(manifest, SourceLabel(feedSource), JsonUtil.Str(data, "url", ""));
            if (manifest.Routes.Count == 0) throw new InvalidDataException("更新源返回的数据缺少可用的下载地址。");
            return manifest;
        }

        private static void CopyManifest(UpdateManifest source, UpdateManifest target)
        {
            target.Version = source.Version;
            target.Notes = source.Notes ?? "";
            target.Routes.Clear();
            for (int i = 0; i < source.Routes.Count; i++)
                AddRoute(target, source.Routes[i].Source, source.Routes[i].Url);
        }

        /// <summary>Uses the highest advertised version and combines routes for equal versions.</summary>
        public static UpdateManifest MergeManifests(IEnumerable<UpdateManifest> manifests)
        {
            if (manifests == null) return null;
            UpdateManifest merged = null;
            foreach (UpdateManifest incoming in manifests)
            {
                if (incoming == null || string.IsNullOrEmpty(incoming.Version)) continue;
                if (merged == null)
                {
                    merged = new UpdateManifest();
                    CopyManifest(incoming, merged);
                    continue;
                }
                if (IsNewer(incoming.Version, merged.Version))
                {
                    CopyManifest(incoming, merged);
                    continue;
                }
                if (!string.Equals(incoming.Version.Trim(), merged.Version.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (string.IsNullOrEmpty(merged.Notes)) merged.Notes = incoming.Notes ?? "";
                for (int i = 0; i < incoming.Routes.Count; i++)
                    AddRoute(merged, incoming.Routes[i].Source, incoming.Routes[i].Url);
            }
            return merged;
        }

        private static string DescribeError(Exception ex)
        {
            WebException web = ex as WebException;
            if (web != null)
            {
                HttpWebResponse response = web.Response as HttpWebResponse;
                if (response != null) return "HTTP " + (int)response.StatusCode + " " + response.StatusDescription;
            }
            string message = (ex == null ? "" : ex.Message).Trim();
            return string.IsNullOrEmpty(message) ? "连接失败。" : message;
        }

        private static string DownloadString(string url, int timeoutMs)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "GET";
            request.Timeout = timeoutMs;
            request.ReadWriteTimeout = timeoutMs;
            request.UserAgent = "BambooIME/" + CurrentVersion;
            request.Accept = "application/json";
            request.AllowAutoRedirect = true;
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            using (WebResponse response = request.GetResponse())
            using (Stream stream = response.GetResponseStream())
            using (StreamReader reader = new StreamReader(stream, Encoding.UTF8, true))
                return reader.ReadToEnd();
        }

        public static UpdateFeedResult FetchFeed(string feedUrl, string source, int timeoutMs)
        {
            UpdateFeedResult result = new UpdateFeedResult();
            result.FeedUrl = feedUrl;
            result.Source = source;
            try
            {
                string body = DownloadString(feedUrl, timeoutMs);
                result.Manifest = ParseManifest(body, source);
            }
            catch (Exception ex)
            {
                result.Error = DescribeError(ex);
            }
            return result;
        }

        /// <summary>Fetches GitHub and CNB manifests concurrently, isolating either outage.</summary>
        public static UpdateFeedResult[] FetchAllFeeds(int timeoutMs)
        {
            int count = FeedUrls.Length;
            UpdateFeedResult[] results = new UpdateFeedResult[count];
            Thread[] workers = new Thread[count];
            for (int i = 0; i < count; i++)
            {
                int index = i;
                results[index] = new UpdateFeedResult();
                results[index].FeedUrl = FeedUrls[index];
                results[index].Source = FeedSources[index];
                results[index].Error = "更新源请求超时。";
                workers[index] = new Thread(delegate()
                {
                    results[index] = FetchFeed(FeedUrls[index], FeedSources[index], timeoutMs);
                });
                workers[index].IsBackground = true;
                workers[index].Start();
            }
            int wait = Math.Max(1, timeoutMs) + 1500;
            for (int i = 0; i < count; i++) workers[i].Join(wait);
            return results;
        }

        private static bool IsCnb(UpdateRoute route)
        {
            return route != null && route.Source != null &&
                route.Source.IndexOf("cnb", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Picks the reachable route with the lowest measured request time; CNB wins ties.</summary>
        public static UpdateRouteTiming ChooseFastestRoute(IEnumerable<UpdateRouteTiming> timings)
        {
            if (timings == null) return null;
            UpdateRouteTiming best = null;
            foreach (UpdateRouteTiming candidate in timings)
            {
                if (candidate == null || !candidate.Succeeded) continue;
                if (best == null || candidate.Milliseconds < best.Milliseconds ||
                    (candidate.Milliseconds == best.Milliseconds && IsCnb(candidate.Route) && !IsCnb(best.Route)))
                    best = candidate;
            }
            return best;
        }

        private static UpdateRouteTiming MeasureRoute(UpdateRoute route, int timeoutMs)
        {
            UpdateRouteTiming timing = new UpdateRouteTiming();
            timing.Route = route;
            timing.Milliseconds = -1;
            if (route == null || !IsHttpUrl(route.Url)) return timing;
            Stopwatch watch = Stopwatch.StartNew();
            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(route.Url);
                request.Method = "GET";
                request.AddRange(0, 0);
                request.Timeout = timeoutMs;
                request.ReadWriteTimeout = timeoutMs;
                request.UserAgent = "BambooIME/" + CurrentVersion;
                request.AllowAutoRedirect = true;
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                {
                    int code = (int)response.StatusCode;
                    if (code != 200 && code != 206) return timing;
                    using (Stream stream = response.GetResponseStream())
                    {
                        if (stream != null)
                        {
                            byte[] firstByte = new byte[1];
                            stream.Read(firstByte, 0, 1);
                        }
                    }
                }
                watch.Stop();
                timing.Milliseconds = watch.ElapsedMilliseconds;
            }
            catch
            {
                timing.Milliseconds = -1;
            }
            return timing;
        }

        /// <summary>Probes every download route in parallel with a one-byte range request.</summary>
        public static UpdateRouteTiming[] MeasureRoutes(IList<UpdateRoute> routes, int timeoutMs)
        {
            List<UpdateRoute> unique = new List<UpdateRoute>();
            if (routes != null)
            {
                for (int i = 0; i < routes.Count; i++)
                {
                    UpdateRoute route = routes[i];
                    if (route == null || !IsHttpUrl(route.Url)) continue;
                    bool duplicate = false;
                    for (int j = 0; j < unique.Count; j++)
                        if (string.Equals(unique[j].Url, route.Url, StringComparison.OrdinalIgnoreCase)) { duplicate = true; break; }
                    if (!duplicate) unique.Add(route);
                }
            }
            UpdateRouteTiming[] results = new UpdateRouteTiming[unique.Count];
            Thread[] workers = new Thread[unique.Count];
            for (int i = 0; i < unique.Count; i++)
            {
                int index = i;
                results[index] = new UpdateRouteTiming();
                results[index].Route = unique[index];
                results[index].Milliseconds = -1;
                workers[index] = new Thread(delegate()
                {
                    results[index] = MeasureRoute(unique[index], timeoutMs);
                });
                workers[index].IsBackground = true;
                workers[index].Start();
            }
            int wait = Math.Max(1, timeoutMs) + 1500;
            for (int i = 0; i < unique.Count; i++) workers[i].Join(wait);
            return results;
        }

        private static string DescribeAvailableSources(UpdateFeedResult[] results)
        {
            List<string> names = new List<string>();
            if (results != null)
                for (int i = 0; i < results.Length; i++)
                    if (results[i] != null && results[i].Succeeded && !names.Contains(results[i].Source)) names.Add(results[i].Source);
            return names.Count == 0 ? "无" : string.Join("、", names.ToArray());
        }

        private static string DescribeUnavailable(UpdateFeedResult[] results)
        {
            StringBuilder message = new StringBuilder();
            message.Append("暂时无法连接 BambooIME 的更新源，已同时尝试 GitHub 与 CNB。\r\n");
            if (results != null)
            {
                for (int i = 0; i < results.Length; i++)
                {
                    UpdateFeedResult result = results[i];
                    if (result == null) continue;
                    message.Append("\r\n").Append(result.Source).Append("：").Append(result.Error ?? "连接失败。");
                }
            }
            message.Append("\r\n\r\n也可以直接打开发布页：").Append(ReleasesPage);
            return message.ToString();
        }

        public static void Check(IWin32Window owner)
        {
            UpdateFeedResult[] results = FetchAllFeeds(RequestTimeoutMs);
            List<UpdateManifest> manifests = new List<UpdateManifest>();
            for (int i = 0; i < results.Length; i++)
                if (results[i] != null && results[i].Succeeded) manifests.Add(results[i].Manifest);
            UpdateManifest merged = MergeManifests(manifests);
            if (merged == null)
            {
                MessageBox.Show(owner, DescribeUnavailable(results), "检查更新", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string available = DescribeAvailableSources(results);
            if (!IsNewer(merged.Version, CurrentVersion))
            {
                MessageBox.Show(owner, "当前已是最新版本（" + CurrentVersion + "）。\r\n\r\n本次可用更新源：" + available + "。",
                    "检查更新", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            UpdateRouteTiming[] timings = MeasureRoutes(merged.Routes, RouteProbeTimeoutMs);
            UpdateRouteTiming fastest = ChooseFastestRoute(timings);
            string url = ReleasesPage;
            string routeLine;
            string question;
            if (fastest == null)
            {
                routeLine = "未检测到可用的一键下载线路，将打开发布页。";
                question = "是否打开发布页获取安装包？";
            }
            else
            {
                url = fastest.Route.Url;
                routeLine = "已自动选择下载线路：" + fastest.Route.Source + "（约 " + fastest.Milliseconds + " 毫秒）。";
                question = "是否打开下载链接获取安装包？";
            }
            string message = "发现新版本 " + merged.Version + "（当前 " + CurrentVersion + "）。\r\n\r\n本次可用更新源：" + available + "。";
            if (!string.IsNullOrEmpty(merged.Notes)) message += "\r\n\r\n" + merged.Notes;
            message += "\r\n\r\n" + routeLine + "\r\n\r\n" + question;
            if (MessageBox.Show(owner, message, "发现新版本", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                RimeBridge.OpenUrl(url);
        }
    }
}
