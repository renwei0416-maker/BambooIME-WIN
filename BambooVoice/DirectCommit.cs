using System;

namespace BambooIME
{
    /// <summary>
    /// 直接上屏的游标计算（n15c）。
    ///
    /// 在线 / 离线引擎的 partial 会反复改写前面的字（同音字、标点、分词等）。旧实现要求
    /// 「本轮稳定前缀必须以已上屏文本开头」，一旦引擎改写了已经键入的字，之后每一轮
    /// 都比较失败、直接 return，长句因此停在三十四个字左右再也不上屏。
    ///
    /// 这里只按「已经键入的字数」推进游标：
    ///   - partial 阶段只键入上一轮与本轮公共前缀（留 HoldbackChars 字余量，减少误键入）；
    ///   - 已经被改写的已上屏字无法回删（已经写进目标窗口），但游标之后的新内容继续键入；
    ///   - final 时把游标之后剩下的全文补齐。
    /// </summary>
    public static class DirectCommit
    {
        public const int HoldbackChars = 2;

        /// <summary>上一轮 partial 与本轮 text 的公共前缀，去掉末尾 HoldbackChars 字余量。</summary>
        public static string StablePrefix(string previousPartial, string text)
        {
            text = text ?? "";
            previousPartial = previousPartial ?? "";
            int common = 0;
            int limit = Math.Min(previousPartial.Length, text.Length);
            while (common < limit && previousPartial[common] == text[common]) common++;
            common = Math.Max(0, common - HoldbackChars);
            return text.Substring(0, Math.Min(common, text.Length));
        }

        /// <summary>
        /// 计算本次应从游标后追加键入的文字。committed 是已经成功键入的文字
        /// （引擎随后可能改写过其中前面的字）。返回空串表示暂时没有新的内容可键入。
        /// rewritten 表示本轮文本已经不再以已键入内容开头（改写了已经上屏的字）。
        /// </summary>
        public static string Delta(string committed, string stable, out bool rewritten)
        {
            committed = committed ?? "";
            stable = stable ?? "";
            rewritten = false;
            if (stable.Length <= committed.Length) return "";
            rewritten = committed.Length > 0 && !stable.StartsWith(committed, StringComparison.Ordinal);
            return stable.Substring(committed.Length);
        }
    }
}
