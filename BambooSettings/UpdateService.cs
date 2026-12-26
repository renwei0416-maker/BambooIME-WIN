using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Threading;

namespace BambooIME
{
    public enum UpdateCheckKind
    {
        UpToDate,
        Available,
        Unavailable
    }

    public sealed class UpdateCheckResult
    {
        public UpdateCheckKind Kind { get; set; }
        public UpdateManifest Manifest { get; set; }
        public UpdateFeedResult[] Feeds { get; set; }
        public string Message { get; set; }
        public string Sources { get; set; }
        public UpdateRouteTiming[] Timings { get; set; }
        public UpdateRouteTiming Fastest { get; set; }
        public List<UpdateRoute> DownloadRoutes { get; set; }

        public bool HasUpdate
        {
            get { return Kind == UpdateCheckKind.Available && Manifest != null; }
        }

        public bool CanInstall
        {
            get { return HasUpdate && UpdateChecker.IsInstallerMetadataComplete(Manifest); }
        }
    }

    public static class UpdateService
    {
        /// <summary>Fetches both feeds, decides whether a newer release exists and orders its mirrors.</summary>
        public static UpdateCheckResult CheckForUpdate()
        {
            UpdateFeedResult[] feeds = UpdateChecker.FetchAllFeeds(UpdateChecker.RequestTimeoutMs);
            List<UpdateManifest> found = new List<UpdateManifest>();
            for (int i = 0; i < feeds.Length; i++)
                if (feeds[i] != null && feeds[i].Succeeded) found.Add(feeds[i].Manifest);

            UpdateManifest merged = UpdateChecker.MergeManifests(found);
            if (merged == null)
            {
                return new UpdateCheckResult
                {
                    Kind = UpdateCheckKind.Unavailable,
                    Feeds = feeds,
                    Sources = "无",
                    Message = UpdateChecker.DescribeUnavailable(feeds),
                    DownloadRoutes = new List<UpdateRoute>()
                };
            }

            string sources = UpdateChecker.DescribeAvailableSources(feeds);
            if (!UpdateChecker.IsNewer(merged.Version, UpdateChecker.CurrentVersion))
            {
                return new UpdateCheckResult
                {
                    Kind = UpdateCheckKind.UpToDate,
                    Manifest = merged,
                    Feeds = feeds,
                    Sources = sources,
                    Message = "当前已是最新版本（" + UpdateChecker.CurrentVersion + "）。",
                    DownloadRoutes = OrderRoutes(merged.Routes, null)
                };
            }

            UpdateRouteTiming[] timings = UpdateChecker.MeasureRoutes(merged.Routes, UpdateChecker.RouteProbeTimeoutMs);
            UpdateRouteTiming fastest = UpdateChecker.ChooseFastestRoute(timings);
            return new UpdateCheckResult
            {
                Kind = UpdateCheckKind.Available,
                Manifest = merged,
                Feeds = feeds,
                Sources = sources,
                Timings = timings,
                Fastest = fastest,
                Message = "",
                DownloadRoutes = OrderRoutes(merged.Routes, timings)
            };
        }

        private static bool IsCnb(UpdateRoute route)
        {
            return route != null && route.Source != null &&
                route.Source.IndexOf("cnb", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Reachable mirrors first (fastest, CNB wins ties), unreachable mirrors last.</summary>
        public static List<UpdateRoute> OrderRoutes(IList<UpdateRoute> routes, UpdateRouteTiming[] timings)
        {
            List<UpdateRoute> result = new List<UpdateRoute>();
            List<UpdateRouteTiming> reachable = new List<UpdateRouteTiming>();
            if (timings != null)
                for (int i = 0; i < timings.Length; i++)
                {
                    UpdateRouteTiming timing = timings[i];
                    if (timing == null || !timing.Succeeded || timing.Route == null) continue;
                    if (!ContainsUrl(reachable, timing.Route.Url)) reachable.Add(timing);
                }
            reachable.Sort(delegate(UpdateRouteTiming a, UpdateRouteTiming b)
            {
                int compare = a.Milliseconds.CompareTo(b.Milliseconds);
                if (compare != 0) return compare;
                bool leftCnb = IsCnb(a.Route);
                bool rightCnb = IsCnb(b.Route);
                if (leftCnb != rightCnb) return leftCnb ? -1 : 1;
                return 0;
            });
            for (int i = 0; i < reachable.Count; i++) AddUnique(result, reachable[i].Route);
            if (routes != null)
                for (int i = 0; i < routes.Count; i++) AddUnique(result, routes[i]);
            return result;
        }

        private static bool ContainsUrl(List<UpdateRouteTiming> timings, string url)
        {
            for (int i = 0; i < timings.Count; i++)
                if (string.Equals(timings[i].Route.Url, url, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static void AddUnique(List<UpdateRoute> routes, UpdateRoute route)
        {
            if (route == null || string.IsNullOrEmpty(route.Url)) return;
            for (int i = 0; i < routes.Count; i++)
                if (string.Equals(routes[i].Url, route.Url, StringComparison.OrdinalIgnoreCase)) return;
            routes.Add(route);
        }
    }

    public enum UpdateDownloadStage
    {
        Preparing,
        Downloading,
        Verifying,
        Verified
    }

    public sealed class UpdateDownloadProgress
    {
        public UpdateDownloadStage Stage { get; set; }
        public string RouteSource { get; set; }
        public int RouteIndex { get; set; }
        public int RouteCount { get; set; }
        public long Received { get; set; }
        public long Total { get; set; }
        public long BytesPerSecond { get; set; }
        public long ElapsedMilliseconds { get; set; }

        public UpdateDownloadProgress()
        {
            RouteSource = "";
        }

        public int Percent
        {
            get
            {
                if (Total <= 0) return 0;
                long value = Received * 100L / Total;
                if (value < 0) return 0;
                if (value > 100) return 100;
                return (int)value;
            }
        }
    }

    /// <summary>Downloads the installer from the verified manifest, checks its size and SHA-256, then exposes the file.</summary>
    public static class UpdateDownloader
    {
        private const int BufferSize = 65536;
        private const int ConnectTimeoutMs = 20000;
        private const int ReadWriteTimeoutMs = 30000;

        public static string Download(UpdateCheckResult result, string destinationDirectory,
            Action<UpdateDownloadProgress> report, CancellationToken token)
        {
            if (result == null || !result.HasUpdate || result.Manifest == null)
                throw new InvalidOperationException("没有可下载的新版本。");
            UpdateManifest manifest = result.Manifest;
            if (!UpdateChecker.IsInstallerMetadataComplete(manifest))
                throw new InvalidDataException("更新清单缺少可用的安装包大小或 SHA-256 校验值，不能自动下载安装。");

            List<UpdateRoute> routes = result.DownloadRoutes;
            if (routes == null || routes.Count == 0) routes = UpdateService.OrderRoutes(manifest.Routes, result.Timings);
            if (routes.Count == 0) throw new InvalidDataException("更新清单中没有可用的下载线路。");

            string directory = string.IsNullOrEmpty(destinationDirectory) ? UpdatePaths.DownloadsDir : destinationDirectory;
            Directory.CreateDirectory(directory);
            string finalPath = Path.Combine(directory, UpdatePaths.InstallerFileName(manifest.Version));
            string partPath = finalPath + ".part";
            TryDelete(partPath);
            token.ThrowIfCancellationRequested();

            if (report != null)
                report(new UpdateDownloadProgress { Stage = UpdateDownloadStage.Preparing, Total = manifest.Size });

            List<string> failures = new List<string>();
            bool downloaded = false;
            for (int i = 0; i < routes.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                UpdateRoute route = routes[i];
                try
                {
                    DownloadRoute(route, partPath, manifest, i, routes.Count, report, token);
                    downloaded = true;
                    break;
                }
                catch (OperationCanceledException)
                {
                    TryDelete(partPath);
                    throw;
                }
                catch (Exception ex)
                {
                    failures.Add((route.Source ?? "线路") + "：" + ex.Message);
                    TryDelete(partPath);
                }
            }
            if (!downloaded)
                throw new InvalidDataException("所有下载线路均失败：\r\n" + string.Join("\r\n", failures.ToArray()));

            if (report != null)
                report(new UpdateDownloadProgress
                {
                    Stage = UpdateDownloadStage.Verifying,
                    Received = manifest.Size,
                    Total = manifest.Size,
                    RouteCount = routes.Count
                });

            try
            {
                long actualSize = new FileInfo(partPath).Length;
                if (actualSize != manifest.Size)
                    throw new InvalidDataException("安装包大小与更新清单不一致（应为 " + manifest.Size + " 字节，实际 " + actualSize + " 字节），已删除下载文件。");
                string actualSha = UpdateInstaller.ComputeSha256(partPath);
                if (!string.Equals(actualSha, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("安装包 SHA-256 校验失败，已删除下载文件，未运行安装程序。");
                TryDelete(finalPath);
                File.Move(partPath, finalPath);
            }
            catch
            {
                TryDelete(partPath);
                throw;
            }

            if (report != null)
                report(new UpdateDownloadProgress
                {
                    Stage = UpdateDownloadStage.Verified,
                    Received = manifest.Size,
                    Total = manifest.Size,
                    RouteCount = routes.Count
                });
            return finalPath;
        }

        private static void DownloadRoute(UpdateRoute route, string partPath, UpdateManifest manifest,
            int index, int count, Action<UpdateDownloadProgress> report, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Stopwatch watch = Stopwatch.StartNew();
            long received = 0;
            long lastReport = 0;
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(route.Url);
            request.Method = "GET";
            request.Timeout = ConnectTimeoutMs;
            request.ReadWriteTimeout = ReadWriteTimeoutMs;
            request.UserAgent = "BambooIME/" + UpdateChecker.CurrentVersion;
            request.Accept = "*/*";
            request.AllowAutoRedirect = true;
            request.AutomaticDecompression = DecompressionMethods.None;
            using (token.Register(delegate { try { request.Abort(); } catch { } }))
            {
                try
                {
                    using (WebResponse response = request.GetResponse())
                    using (Stream stream = response.GetResponseStream())
                    using (FileStream output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None,
                        BufferSize, FileOptions.SequentialScan))
                    {
                        if (stream == null) throw new IOException("下载线路没有返回内容。");
                        if (report != null)
                            report(new UpdateDownloadProgress
                            {
                                Stage = UpdateDownloadStage.Downloading,
                                RouteSource = route.Source,
                                RouteIndex = index + 1,
                                RouteCount = count,
                                Received = 0,
                                Total = manifest.Size,
                                BytesPerSecond = 0,
                                ElapsedMilliseconds = 0
                            });
                        byte[] buffer = new byte[BufferSize];
                        while (true)
                        {
                            token.ThrowIfCancellationRequested();
                            int read = stream.Read(buffer, 0, buffer.Length);
                            if (read <= 0) break;
                            token.ThrowIfCancellationRequested();
                            output.Write(buffer, 0, read);
                            received += read;
                            if (received > manifest.Size)
                                throw new IOException("下载内容超过更新清单声明的大小，已中止。");
                            long now = watch.ElapsedMilliseconds;
                            if (report != null && (now - lastReport >= 100 || received == manifest.Size))
                            {
                                lastReport = now;
                                report(BuildProgress(UpdateDownloadStage.Downloading, route, index, count, received,
                                    manifest.Size, now));
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (WebException ex)
                {
                    if (token.IsCancellationRequested) throw new OperationCanceledException(token);
                    throw new IOException(ex.Message, ex);
                }
            }
            if (token.IsCancellationRequested) throw new OperationCanceledException(token);
            if (received != manifest.Size)
                throw new IOException("线路传输不完整（收到 " + received + " / " + manifest.Size + " 字节）。");
            watch.Stop();
            if (report != null)
                report(BuildProgress(UpdateDownloadStage.Downloading, route, index, count, received,
                    manifest.Size, watch.ElapsedMilliseconds));
        }

        private static UpdateDownloadProgress BuildProgress(UpdateDownloadStage stage, UpdateRoute route,
            int index, int count, long received, long total, long elapsedMs)
        {
            long speed = elapsedMs > 0 ? (long)(received * 1000.0 / elapsedMs) : 0;
            return new UpdateDownloadProgress
            {
                Stage = stage,
                RouteSource = route.Source,
                // The settings page prints this as a 1-based "线路 i/n" label.
                RouteIndex = index + 1,
                RouteCount = count,
                Received = received,
                Total = total,
                BytesPerSecond = speed,
                ElapsedMilliseconds = elapsedMs
            };
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
