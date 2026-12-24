using System;
using System.Collections.Generic;

namespace BambooIME
{
    /// <summary>
    /// 万象 LTS 语法模型的纯规则（n16k）：文件名、双源地址、按探测耗时决定先后顺序、
    /// 以及“模型只跟随 wanxiang-base / wanxiang-pro 两个方案包目录”的目标路径判定。
    /// 不触网、不读写磁盘，供设置页、下载线程与扩展自测共用。
    /// 两端地址与安卓版（WanxiangVariants / WanxiangMirror）保持一致：
    /// GitHub 的 RIME-LMDG LTS release 与 CNB 的 rime-wanxiang model release tag。
    /// </summary>
    public static class WanxiangModel
    {
        public const string FileName = "wanxiang-lts-zh-hans.gram";
        public const string GitHubBase = "https://github.com/amzxyz/RIME-LMDG/releases/download/LTS/";
        public const string CnbBase = "https://cnb.cool/amzxyz/rime-wanxiang/-/releases/download/model/";
        public const string GitHubHost = "github";
        public const string CnbHost = "cnb";

        /// <summary>只有预装的万象基础包与万象 Pro 包使用这个语法模型。</summary>
        public static bool SupportsProfile(string profileId)
        {
            return profileId == "wanxiang-base" || profileId == "wanxiang-pro";
        }

        /// <summary>模型在方案包目录中的完整路径；当前方案不是万象包时返回 null（下载按钮禁用）。</summary>
        public static string TargetPath(string root, string profileId)
        {
            if (string.IsNullOrEmpty(root) || !SupportsProfile(profileId)) return null;
            return System.IO.Path.Combine(root, profileId, FileName);
        }

        /// <summary>某一端的模型下载地址：两端文件名相同，只是前缀不同。</summary>
        public static string UrlFor(string host)
        {
            return (host == CnbHost ? CnbBase : GitHubBase) + FileName;
        }

        /// <summary>
        /// 根据两端探测耗时（毫秒，小于 0 表示不可用）决定首选端：
        /// 一端不可用用另一端；两端都不可用仍先试 GitHub；都可用取更快的一端（相等时 CNB，与安卓版一致）。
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
    }
}
