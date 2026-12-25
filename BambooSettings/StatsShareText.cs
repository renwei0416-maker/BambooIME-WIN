using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BambooIME
{
    /// <summary>Plain text clipboard summary, ordered like Android InputStatsShareText.</summary>
    public static class StatsShareText
    {
        public static string Build(StatsReport report)
        {
            if (report == null) return "";
            List<string> lines = new List<string>();
            lines.Add("BambooIME 输入报告 · " + report.RangeLabel);
            lines.Add("统计区间：" + RangeText(report));
            lines.Add("");
            lines.Add("输入字数：" + StatsFormat.Number(report.Totals.Chars) + " 字");
            lines.Add("提交次数：" + StatsFormat.Number(report.Totals.Entries) + " 次");
            lines.Add("平均速度：" + Speed(report.Metrics.AverageSpeed, 1));
            lines.Add("最高速度：" + Speed(report.Metrics.PeakSpeed, 0));
            lines.Add("击键速度：" + Rate(report.Metrics.KeystrokeRate));
            lines.Add("平均码长：" + CodeLength(report.Metrics.CodeLength));
            lines.Add("按键次数：" + StatsFormat.Number(report.Metrics.KeyPresses) + " 次");
            lines.Add("活跃天数：" + report.ActiveDays.ToString(CultureInfo.InvariantCulture) + " 天");
            lines.Add("键盘：" + StatsFormat.Number(report.Keyboard.Chars) + " 字 / " + StatsFormat.Number(report.Keyboard.Entries) + " 次");
            lines.Add("语音输入：" + StatsFormat.Number(report.Voice.Chars) + " 字 / " + StatsFormat.Number(report.Voice.Entries) + " 次");
            string top = TopKeys(report);
            if (top.Length > 0) lines.Add("高频按键：" + top);
            lines.Add("击键速度 = 有效击键 ÷ 活跃秒数（不含语音）；最高速度取 10 秒内上屏 ≥5 字时的字数×6。");
            lines.Add("平均码长 = 编码按键 ÷ 提交汉字；不含空格、回车、退格、选字、切屏与语音输入。");
            lines.Add("今日输入：" + StatsFormat.Number(report.TodayChars) + " 字 · 数据仅保存在本机，不记录输入内容。");
            return string.Join("\n", lines.ToArray());
        }

        private static string RangeText(StatsReport report)
        {
            if (report.Days.Count == 0) return report.RangeLabel;
            string first = report.Days[0].Day.Replace("-", ".");
            string last = report.Days[report.Days.Count - 1].Day.Replace("-", ".");
            return first == last ? first : first + " – " + last;
        }

        private static string Speed(double? value, int decimals)
        {
            if (!value.HasValue) return "—";
            string format = decimals == 1 ? "0.0" : "N0";
            return value.Value.ToString(format, CultureInfo.InvariantCulture) + " 字/分";
        }

        private static string Rate(double? value)
        {
            if (!value.HasValue) return "—";
            return value.Value.ToString("0.00", CultureInfo.InvariantCulture) + " 次/秒";
        }

        private static string CodeLength(double? value)
        {
            if (!value.HasValue) return "—";
            return value.Value.ToString("0.00", CultureInfo.InvariantCulture) + " 键/字";
        }

        private static string TopKeys(StatsReport report)
        {
            List<StatsKey> copy = new List<StatsKey>();
            foreach (StatsKey key in report.Keys)
                if (key.Count > 0) copy.Add(key);
            copy.Sort(delegate(StatsKey a, StatsKey b)
            {
                int byCount = b.Count.CompareTo(a.Count);
                return byCount != 0 ? byCount : string.CompareOrdinal(a.Id, b.Id);
            });
            StringBuilder text = new StringBuilder();
            for (int i = 0; i < copy.Count && i < 5; i++)
            {
                if (i > 0) text.Append("、");
                string label = string.IsNullOrEmpty(copy[i].Label) ? copy[i].Id : copy[i].Label;
                text.Append(StatsFormat.KeyLabel(label));
                text.Append(" ");
                text.Append(StatsFormat.Number(copy[i].Count));
                text.Append(" 次");
            }
            return text.ToString();
        }
    }
}
