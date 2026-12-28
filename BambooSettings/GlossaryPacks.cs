using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;

namespace BambooIME
{
    /// <summary>本地外语词库文件（BGE1）的检查结果。字段布局与 C++ BambooGlossary.cpp 一致。</summary>
    public sealed class GlossaryPackInfo
    {
        public bool Exists;
        public bool Valid;
        public string Language = "";
        public long Size;
        public uint Entries;
        public string Error = "";
    }

    /// <summary>
    /// 外语学习词库的本地存储与下载。词库不随安装包内置，统一放在数据根目录的 glossary；
    /// 服务端按 en.bge / ja.bge 映射并自动检测文件变化，因此下载、导入和删除都无需重启。
    /// </summary>
    public static class GlossaryPacks
    {
        public const string FolderName = "glossary";
        public const string EnFileName = "en.bge";
        public const string JaFileName = "ja.bge";

        private const string GitHubEn = "https://github.com/renwei0416-maker/BambooIME/releases/download/glossary-en-v1/glossary-en-cedict-1.0.bge";
        private const string GitHubJa = "https://github.com/renwei0416-maker/BambooIME/releases/download/glossary-ja-v1/glossary-ja-v1.bge";
        private const string CnbEn = "https://cnb.cool/renwei.co/BambooIME/-/releases/download/glossary-en-v1/glossary-en-cedict-1.0.bge";
        private const string CnbJa = "https://cnb.cool/renwei.co/BambooIME/-/releases/download/glossary-ja-v1/glossary-ja-v1.bge";

        static GlossaryPacks()
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
        }

        public static string FolderPath
        {
            get { return Path.Combine(VoicePaths.Root, FolderName); }
        }

        public static string NormalizeLanguage(string language)
        {
            return string.Equals((language ?? "").Trim(), "ja", StringComparison.OrdinalIgnoreCase) ? "ja" : "en";
        }

        public static string LanguageDisplayName(string language)
        {
            return NormalizeLanguage(language) == "ja" ? "日语" : "英语";
        }

        public static string FilePath(string language)
        {
            return Path.Combine(FolderPath, NormalizeLanguage(language) == "ja" ? JaFileName : EnFileName);
        }

        public static long OfficialSize(string language)
        {
            return NormalizeLanguage(language) == "ja" ? 16505046L : 8472162L;
        }

        public static string OfficialGitHubUrl(string language)
        {
            return NormalizeLanguage(language) == "ja" ? GitHubJa : GitHubEn;
        }

        public static string OfficialCnbUrl(string language)
        {
            return NormalizeLanguage(language) == "ja" ? CnbJa : CnbEn;
        }

        /// <summary>按桌面版下载策略排列：GitHub 镜像（与方案下载同一顺序）→ GitHub 原始 → CNB。</summary>
        public static List<string> DownloadUrls(string language)
        {
            List<string> urls = new List<string>();
            string github = OfficialGitHubUrl(language);
            foreach (string prefix in SchemeClient.MirrorPrefixes)
            {
                string candidate = prefix + github;
                if (!urls.Contains(candidate)) urls.Add(candidate);
            }
            urls.Add(github);
            urls.Add(OfficialCnbUrl(language));
            return urls;
        }

        /// <summary>检查文件头、语言、条目数及主要偏移是否落在文件内，不信任仅扩展名为 .bge 的文件。</summary>
        public static GlossaryPackInfo Inspect(string language, string path)
        {
            string want = NormalizeLanguage(language);
            GlossaryPackInfo info = new GlossaryPackInfo { Language = want, Exists = false, Valid = false };
            try
            {
                if (!File.Exists(path)) { info.Error = "尚未安装"; return info; }
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    info.Exists = true;
                    info.Size = fs.Length;
                    if (fs.Length < 36) { info.Error = "文件过小，不是完整的外语词库"; return info; }
                    byte[] h = new byte[36];
                    int got = 0;
                    while (got < h.Length)
                    {
                        int n = fs.Read(h, got, h.Length - got);
                        if (n <= 0) break;
                        got += n;
                    }
                    if (got < h.Length ||
                        h[0] != (byte)'B' || h[1] != (byte)'G' || h[2] != (byte)'E' || h[3] != (byte)'1')
                    { info.Error = "不是 BGE1 外语词库"; return info; }
                    if (BitConverter.ToUInt16(h, 4) != 1) { info.Error = "不支持的词库格式版本"; return info; }
                    uint code = BitConverter.ToUInt32(h, 8);
                    string fileLang = code == 0x00006A61u ? "ja" : (code == 0x00006E65u ? "en" : "");
                    if (fileLang != want)
                    {
                        info.Error = fileLang.Length == 0 ? "无法识别词库语言" : "这是" + LanguageDisplayName(fileLang) + "词库，请选择正确的导入位置";
                        return info;
                    }
                    uint entries = BitConverter.ToUInt32(h, 12);
                    uint senses = BitConverter.ToUInt32(h, 16);
                    uint offKeys = BitConverter.ToUInt32(h, 20);
                    uint offRecs = BitConverter.ToUInt32(h, 24);
                    uint offArena = BitConverter.ToUInt32(h, 28);
                    uint arenaSize = BitConverter.ToUInt32(h, 32);
                    long size = fs.Length;
                    if (entries == 0 || senses == 0) { info.Error = "词库中没有词条"; return info; }
                    if ((ulong)offKeys + (ulong)entries * 12UL > (ulong)size ||
                        (ulong)offRecs + (ulong)senses * 10UL > (ulong)size ||
                        (ulong)offArena + (ulong)arenaSize > (ulong)size)
                    { info.Error = "词库文件不完整或已损坏"; return info; }
                    info.Entries = entries;
                    info.Valid = true;
                    info.Error = "";
                    return info;
                }
            }
            catch (Exception ex)
            {
                info.Error = "无法读取：" + ex.Message;
                return info;
            }
        }

        public static GlossaryPackInfo Inspect(string language)
        {
            return Inspect(language, FilePath(language));
        }

        private static void CopyStream(Stream input, Stream output, long total, Action<long, long> progress)
        {
            byte[] buf = new byte[65536];
            long done = 0;
            int n;
            while ((n = input.Read(buf, 0, buf.Length)) > 0)
            {
                output.Write(buf, 0, n);
                done += n;
                if (progress != null) progress(done, total);
            }
            output.Flush();
        }

        /// <summary>隔离测试用下载钩子（正常运行始终为 null）；探针据此在不访问网络的情况下验证多源回退与失败清理。</summary>
        internal static Action<string, string, long, Action<long, long>> TestDownloadHook = null;

        private static bool DownloadOne(string url, string partPath, long expected, Action<long, long> progress)
        {
            if (TestDownloadHook != null)
            {
                TestDownloadHook(url, partPath, expected, progress);
                return true;
            }
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "GET";
            request.UserAgent = "BambooIME/" + typeof(GlossaryPacks).Assembly.GetName().Version.ToString();
            request.AllowAutoRedirect = true;
            request.Timeout = 30000;
            request.ReadWriteTimeout = 60000;
            using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
            {
                int status = (int)response.StatusCode;
                if (status < 200 || status >= 300) throw new IOException("HTTP " + status.ToString(CultureInfo.InvariantCulture));
                long total = response.ContentLength;
                if (total <= 0) total = expected;
                using (Stream input = response.GetResponseStream())
                using (FileStream output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    CopyStream(input, output, total, progress);
                }
                long got = new FileInfo(partPath).Length;
                if (response.ContentLength > 0 && got != response.ContentLength)
                    throw new IOException("下载不完整：收到 " + got + " B，应为 " + response.ContentLength + " B");
            }
            if (expected > 0 && new FileInfo(partPath).Length != expected)
                throw new IOException("词库大小不符：收到 " + new FileInfo(partPath).Length + " B，应为 " + expected + " B");
            return true;
        }

        private static void InstallPart(string partPath, string target)
        {
            Directory.CreateDirectory(FolderPath);
            if (!File.Exists(target)) { File.Move(partPath, target); return; }
            // 服务端查词时会短暂映射旧词库（打开-查询-关闭只需毫秒级）；重试替换以等待映射释放。
            // 不采用“先删旧文件再移动”：句柄尚未释放时旧词库会被删掉、新文件又装不进去，等于丢词库。
            Exception last = null;
            for (int attempt = 0; attempt < 25; attempt++)
            {
                try
                {
                    File.Replace(partPath, target, null, true);
                    return;
                }
                catch (IOException ex) { last = ex; }
                catch (UnauthorizedAccessException ex) { last = ex; }
                System.Threading.Thread.Sleep(40);
            }
            throw new IOException("无法替换词库文件（可能仍被占用）：" + (last != null ? last.Message : "未知错误"), last);
        }

        /// <summary>下载官方词库到临时文件，校验完整大小/BGE 头/语言后才替换正式文件；失败不留半成品。</summary>
        public static void Download(string language, Action<long, long> progress)
        {
            string lang = NormalizeLanguage(language);
            Directory.CreateDirectory(FolderPath);
            string target = FilePath(lang);
            string part = target + ".download.part";
            string lastError = "";
            foreach (string url in DownloadUrls(lang))
            {
                try
                {
                    if (File.Exists(part)) File.Delete(part);
                    DownloadOne(url, part, OfficialSize(lang), progress);
                    GlossaryPackInfo info = Inspect(lang, part);
                    if (!info.Valid) throw new IOException(info.Error);
                    InstallPart(part, target);
                    return;
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                    try { if (File.Exists(part)) File.Delete(part); } catch { }
                }
            }
            throw new IOException("所有下载源均失败。最后一次错误：" + (lastError.Length == 0 ? "未知错误" : lastError));
        }

        /// <summary>导入用户已有的 .bge；先复制为临时文件并验证语言与完整性，不直接覆盖现有词库。</summary>
        public static void ImportFile(string language, string sourcePath)
        {
            string lang = NormalizeLanguage(language);
            if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath)) throw new IOException("找不到所选词库文件。");
            string target = FilePath(lang);
            if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            {
                GlossaryPackInfo current = Inspect(lang, target);
                if (!current.Valid) throw new IOException(current.Error);
                return;
            }
            Directory.CreateDirectory(FolderPath);
            string part = target + ".import.part";
            try
            {
                File.Copy(sourcePath, part, true);
                GlossaryPackInfo info = Inspect(lang, part);
                if (!info.Valid) throw new IOException(info.Error);
                InstallPart(part, target);
            }
            finally
            {
                try { if (File.Exists(part)) File.Delete(part); } catch { }
            }
        }

        public static void Delete(string language)
        {
            string lang = NormalizeLanguage(language);
            string target = FilePath(lang);
            if (File.Exists(target)) File.Delete(target);
            string part = target + ".download.part";
            if (File.Exists(part)) File.Delete(part);
            string imp = target + ".import.part";
            if (File.Exists(imp)) File.Delete(imp);
        }
    }
}
