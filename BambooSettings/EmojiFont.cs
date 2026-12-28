using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace BambooIME
{
    /// <summary>
    /// 「符号面板」表情字体（n52）：Noto Color Emoji 的发布坐标、保存位置与校验规则。
    /// 不触网、不读写磁盘，供设置页、下载线程与自测共用。
    /// 字体不随安装包分发，按需从 BambooIME 自己的 GitHub / CNB 资源 Release（emoji-font-v1）下载，
    /// 保存到数据根下的 fonts\NotoColorEmoji.ttf；WeaselServer 的符号面板用同一规则找到它。
    /// </summary>
    public static class EmojiFont
    {
        public const string FileName = "NotoColorEmoji.ttf";
        public const string LicenseFileName = "OFL.txt";
        public const string ReleaseTag = "emoji-font-v1";
        /// <summary>发布资产的准确大小（10,730,124 字节，约 10.2 MB）。</summary>
        public const long ExpectedSize = 10730124L;
        /// <summary>发布资产的 SHA-256（小写十六进制）。</summary>
        public const string ExpectedSha256 = "15671215ab769fdc7162a045d56fd7d7e477c51b04e6b3c761d914d8fdd6cc44";
        public const string GitHubBase = "https://github.com/renwei0416-maker/BambooIME-WIN/releases/download/" + ReleaseTag + "/";
        public const string CnbBase = "https://cnb.cool/renwei.co/BambooIME-WIN/-/releases/download/" + ReleaseTag + "/";
        public const string LicenseUrl = GitHubBase + LicenseFileName;
        public const string GitHubHost = "github";
        public const string CnbHost = "cnb";

        /// <summary>字体所在的子目录：数据根下的 fonts。</summary>
        public static string FontsDir(string root)
        {
            return Path.Combine(root, "fonts");
        }

        /// <summary>符号面板读取的正式字体路径：&lt;数据根&gt;\fonts\NotoColorEmoji.ttf。</summary>
        public static string TargetPath(string root)
        {
            return Path.Combine(FontsDir(root), FileName);
        }

        /// <summary>下载中的半成品路径；校验通过前不占用正式文件名。</summary>
        public static string PartPath(string root)
        {
            return TargetPath(root) + ".download";
        }

        /// <summary>某一端的资源地址：两端文件名相同，只是前缀不同。</summary>
        public static string UrlFor(string host, string fileName = FileName)
        {
            return (host == CnbHost ? CnbBase : GitHubBase) + fileName;
        }

        /// <summary>
        /// 根据两端探测耗时（毫秒，小于 0 表示不可用）决定首选端：
        /// 一端不可用用另一端；两端都不可用仍先试 GitHub；都可用取更快的一端（相等时 CNB，与万象模型下载一致）。
        /// </summary>
        public static string PreferredHost(long githubMs, long cnbMs)
        {
            if (githubMs < 0 && cnbMs < 0) return GitHubHost;
            if (githubMs < 0) return CnbHost;
            if (cnbMs < 0) return GitHubHost;
            return cnbMs <= githubMs ? CnbHost : GitHubHost;
        }

        /// <summary>按“首选 → 另一端兜底”的顺序返回两端地址，共两个。</summary>
        public static List<string> CandidateUrls(long githubMs, long cnbMs)
        {
            string first = PreferredHost(githubMs, cnbMs);
            string second = first == CnbHost ? GitHubHost : CnbHost;
            return new List<string>(new string[] { UrlFor(first), UrlFor(second) });
        }

        /// <summary>下载源在界面与日志里的名字。</summary>
        public static string HostLabel(string host)
        {
            return host == CnbHost ? "CNB" : "GitHub";
        }

        /// <summary>文件的小写十六进制 SHA-256；读取失败时向上抛出异常。</summary>
        public static string Sha256File(string path)
        {
            using (FileStream input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(input);
                char[] chars = new char[hash.Length * 2];
                const string hex = "0123456789abcdef";
                for (int i = 0; i < hash.Length; i++)
                {
                    chars[i * 2] = hex[hash[i] >> 4];
                    chars[i * 2 + 1] = hex[hash[i] & 0xF];
                }
                return new string(chars);
            }
        }

        /// <summary>
        /// 校验正式字体文件：返回 null 表示通过；否则返回面向用户的原因（大小不符 / SHA-256 不符）。
        /// 文件不存在时抛出 FileNotFoundException，由调用方判断“尚未下载”。
        /// </summary>
        public static string Verify(string path)
        {
            FileInfo info = new FileInfo(path);
            if (!info.Exists) throw new FileNotFoundException("字体文件尚未下载", path);
            if (info.Length != ExpectedSize)
                return "字体文件大小不符（" + info.Length + " 字节，应为 " + ExpectedSize + " 字节）";
            string actual = Sha256File(path);
            if (!string.Equals(actual, ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                return "字体文件的 SHA-256 校验未通过";
            return null;
        }
    }
}
