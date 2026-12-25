using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Web.Script.Serialization;

namespace BambooIME
{
    /// <summary>Read-only projection of the local WeaselServer statistics IPC.</summary>
    public sealed class StatsReport
    {
        public bool Ok;
        public string Error = "";
        public bool Enabled;
        public bool SaveOk;
        public string Today = "";
        public int RangeDays;
        public string FirstDay = "";
        public string LastDay = "";
        public string FirstActiveDay = "";
        public string LastActiveDay = "";
        public StatsTotals Totals = new StatsTotals();
        public StatsTotals Keyboard = new StatsTotals();
        public StatsTotals Voice = new StatsTotals();
        public long TodayChars;
        public long TodayEntries;
        public int ActiveDays;
        public StatsMetrics Metrics = new StatsMetrics();
        public readonly List<StatsBucket> Buckets = new List<StatsBucket>();
        public readonly List<StatsKey> Keys = new List<StatsKey>();
        public readonly List<StatsDay> Days = new List<StatsDay>();
        public readonly List<StatsSchema> Schemas = new List<StatsSchema>();

        public bool HasData
        {
            get { return Totals.Entries > 0 || Metrics.KeyPresses > 0; }
        }

        public string RangeLabel
        {
            get
            {
                if (RangeDays == 7) return "近 7 天";
                if (RangeDays == 30) return "近 30 天";
                return "全部时间";
            }
        }

        public static StatsReport Failure(string message)
        {
            return new StatsReport { Ok = false, Error = message ?? "无法读取输入统计" };
        }

        internal static Dictionary<string, object> ReadObject(object value)
        {
            return value as Dictionary<string, object>;
        }

        internal static object[] ReadArray(object value)
        {
            object[] array = value as object[];
            if (array != null) return array;
            ArrayList list = value as ArrayList;
            if (list != null) return list.ToArray();
            return new object[0];
        }

        internal static string ReadString(Dictionary<string, object> source, string key, string fallback)
        {
            object value;
            if (source != null && source.TryGetValue(key, out value) && value != null)
            {
                string text = value as string;
                return text ?? Convert.ToString(value, CultureInfo.InvariantCulture);
            }
            return fallback;
        }

        internal static long ReadLong(Dictionary<string, object> source, string key, long fallback)
        {
            object value;
            if (source == null || !source.TryGetValue(key, out value) || value == null) return fallback;
            try { return Convert.ToInt64(value, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        internal static int ReadInt(Dictionary<string, object> source, string key, int fallback)
        {
            return (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, ReadLong(source, key, fallback)));
        }

        internal static double ReadDouble(Dictionary<string, object> source, string key, double fallback)
        {
            object value;
            if (source == null || !source.TryGetValue(key, out value) || value == null) return fallback;
            try { return Convert.ToDouble(value, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        internal static double? ReadNullableDouble(Dictionary<string, object> source, string key)
        {
            object value;
            if (source == null || !source.TryGetValue(key, out value) || value == null) return null;
            try
            {
                double number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                return double.IsNaN(number) || double.IsInfinity(number) ? (double?)null : number;
            }
            catch { return null; }
        }

        internal static bool ReadBool(Dictionary<string, object> source, string key, bool fallback)
        {
            object value;
            if (source == null || !source.TryGetValue(key, out value) || value == null) return fallback;
            try { return Convert.ToBoolean(value, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        internal static StatsReport From(Dictionary<string, object> root)
        {
            StatsReport report = new StatsReport();
            report.Ok = ReadBool(root, "ok", false);
            report.Error = ReadString(root, "error", "");
            if (!report.Ok)
            {
                if (report.Error.Length == 0) report.Error = "无法读取输入统计";
                return report;
            }
            report.Enabled = ReadBool(root, "enabled", true);
            report.SaveOk = ReadBool(root, "saveOk", true);
            report.Today = ReadString(root, "today", "");
            report.RangeDays = ReadInt(root, "rangeDays", 0);
            report.FirstDay = ReadString(root, "firstDay", "");
            report.LastDay = ReadString(root, "lastDay", "");
            report.FirstActiveDay = ReadString(root, "firstActiveDay", "");
            report.LastActiveDay = ReadString(root, "lastActiveDay", "");
            report.Totals = StatsTotals.From(ReadObject(Value(root, "totals")));
            report.Keyboard = StatsTotals.From(ReadObject(Value(root, "keyboard")));
            report.Voice = StatsTotals.From(ReadObject(Value(root, "voice")));
            report.TodayChars = ReadLong(root, "todayChars", 0);
            report.TodayEntries = ReadLong(root, "todayEntries", 0);
            report.ActiveDays = ReadInt(root, "activeDays", 0);
            report.Metrics = StatsMetrics.From(ReadObject(Value(root, "metrics")));

            foreach (object item in ReadArray(Value(root, "buckets")))
            {
                Dictionary<string, object> d = item as Dictionary<string, object>;
                if (d != null) report.Buckets.Add(StatsBucket.From(d));
            }
            foreach (object item in ReadArray(Value(root, "keys")))
            {
                Dictionary<string, object> d = item as Dictionary<string, object>;
                if (d != null) report.Keys.Add(StatsKey.From(d));
            }
            foreach (object item in ReadArray(Value(root, "days")))
            {
                Dictionary<string, object> d = item as Dictionary<string, object>;
                if (d != null) report.Days.Add(StatsDay.From(d));
            }
            foreach (object item in ReadArray(Value(root, "schemas")))
            {
                Dictionary<string, object> d = item as Dictionary<string, object>;
                if (d != null) report.Schemas.Add(StatsSchema.From(d));
            }
            return report;
        }

        private static object Value(Dictionary<string, object> source, string key)
        {
            object value;
            return source != null && source.TryGetValue(key, out value) ? value : null;
        }
    }

    public sealed class StatsTotals
    {
        public long Entries;
        public long Chars;
        public long ActiveMs;
        public long TimedChars;

        internal static StatsTotals From(Dictionary<string, object> d)
        {
            StatsTotals value = new StatsTotals();
            value.Entries = StatsReport.ReadLong(d, "entries", 0);
            value.Chars = StatsReport.ReadLong(d, "chars", 0);
            value.ActiveMs = StatsReport.ReadLong(d, "activeMs", 0);
            value.TimedChars = StatsReport.ReadLong(d, "timedChars", 0);
            return value;
        }
    }

    public sealed class StatsMetrics
    {
        public double? AverageSpeed;
        public double? PeakSpeed;
        public double? KeystrokeRate;
        public double? CodeLength;
        public long KeyPresses;
        public long CodeKeys;
        public long CodeChars;
        public long KeyActivityPresses;
        public long KeyActivityMs;

        internal static StatsMetrics From(Dictionary<string, object> d)
        {
            StatsMetrics value = new StatsMetrics();
            value.AverageSpeed = StatsReport.ReadNullableDouble(d, "averageSpeed");
            value.PeakSpeed = StatsReport.ReadNullableDouble(d, "peakSpeed");
            value.KeystrokeRate = StatsReport.ReadNullableDouble(d, "keystrokeRate");
            value.CodeLength = StatsReport.ReadNullableDouble(d, "codeLength");
            value.KeyPresses = StatsReport.ReadLong(d, "keyPresses", 0);
            value.CodeKeys = StatsReport.ReadLong(d, "codeKeys", 0);
            value.CodeChars = StatsReport.ReadLong(d, "codeChars", 0);
            value.KeyActivityPresses = StatsReport.ReadLong(d, "keyActivityPresses", 0);
            value.KeyActivityMs = StatsReport.ReadLong(d, "keyActivityMs", 0);
            return value;
        }
    }

    public sealed class StatsBucket
    {
        public int Bucket;
        public long Entries;
        public long Chars;

        internal static StatsBucket From(Dictionary<string, object> d)
        {
            return new StatsBucket
            {
                Bucket = StatsReport.ReadInt(d, "bucket", 0),
                Entries = StatsReport.ReadLong(d, "entries", 0),
                Chars = StatsReport.ReadLong(d, "chars", 0)
            };
        }
    }

    public sealed class StatsKey
    {
        public string Id = "";
        public string Label = "";
        public int Row;
        public double Weight;
        public long Count;

        internal static StatsKey From(Dictionary<string, object> d)
        {
            return new StatsKey
            {
                Id = StatsReport.ReadString(d, "id", ""),
                Label = StatsReport.ReadString(d, "label", ""),
                Row = StatsReport.ReadInt(d, "row", -1),
                Weight = StatsReport.ReadDouble(d, "weight", 1.0),
                Count = StatsReport.ReadLong(d, "count", 0)
            };
        }
    }

    public sealed class StatsDay
    {
        public string Day = "";
        public long Entries;
        public long Chars;
        public long KeyboardEntries;
        public long KeyboardChars;
        public long VoiceEntries;
        public long VoiceChars;
        public long ActiveMs;
        public long TimedChars;
        public long KeyPresses;
        public long Peak;

        internal static StatsDay From(Dictionary<string, object> d)
        {
            return new StatsDay
            {
                Day = StatsReport.ReadString(d, "day", ""),
                Entries = StatsReport.ReadLong(d, "entries", 0),
                Chars = StatsReport.ReadLong(d, "chars", 0),
                KeyboardEntries = StatsReport.ReadLong(d, "keyboardEntries", 0),
                KeyboardChars = StatsReport.ReadLong(d, "keyboardChars", 0),
                VoiceEntries = StatsReport.ReadLong(d, "voiceEntries", 0),
                VoiceChars = StatsReport.ReadLong(d, "voiceChars", 0),
                ActiveMs = StatsReport.ReadLong(d, "activeMs", 0),
                TimedChars = StatsReport.ReadLong(d, "timedChars", 0),
                KeyPresses = StatsReport.ReadLong(d, "keyPresses", 0),
                Peak = StatsReport.ReadLong(d, "peak", 0)
            };
        }
    }

    public sealed class StatsSchema
    {
        public string Id = "";
        public string Name = "";
        public long Entries;
        public long Chars;
        public long LastUsed;

        public string DisplayName
        {
            get
            {
                if (!string.IsNullOrEmpty(Name)) return Name;
                if (!string.IsNullOrEmpty(Id)) return Id;
                return "未知方案";
            }
        }

        internal static StatsSchema From(Dictionary<string, object> d)
        {
            return new StatsSchema
            {
                Id = StatsReport.ReadString(d, "id", ""),
                Name = StatsReport.ReadString(d, "name", ""),
                Entries = StatsReport.ReadLong(d, "entries", 0),
                Chars = StatsReport.ReadLong(d, "chars", 0),
                LastUsed = StatsReport.ReadLong(d, "lastUsed", 0)
            };
        }
    }

    public sealed class StatsSettingsInfo
    {
        public bool Ok;
        public string Error = "";
        public bool Enabled = true;
        public bool SaveOk = true;
    }

    public sealed class StatsActionResult
    {
        public bool Ok;
        public string Error = "";
        public bool SaveOk = true;
    }

    public static class StatsClient
    {
        public const int RangeWeek = 7;
        public const int RangeMonth = 30;
        public const int RangeAll = 0;

        public static StatsReport LoadReport(int days)
        {
            try
            {
                Dictionary<string, object> root = Request("{\"cmd\":\"report\",\"days\":" +
                    Math.Max(0, days).ToString(CultureInfo.InvariantCulture) + "}");
                return StatsReport.From(root);
            }
            catch (Exception ex)
            {
                return StatsReport.Failure(FriendlyError(ex, "无法读取输入统计"));
            }
        }

        public static StatsSettingsInfo LoadSettings()
        {
            try
            {
                Dictionary<string, object> root = Request("{\"cmd\":\"settings\"}");
                StatsSettingsInfo info = new StatsSettingsInfo();
                info.Ok = StatsReport.ReadBool(root, "ok", false);
                info.Error = StatsReport.ReadString(root, "error", "");
                info.Enabled = StatsReport.ReadBool(root, "enabled", true);
                info.SaveOk = StatsReport.ReadBool(root, "saveOk", true);
                if (!info.Ok && info.Error.Length == 0) info.Error = "无法读取统计设置";
                return info;
            }
            catch (Exception ex)
            {
                return new StatsSettingsInfo { Ok = false, Error = FriendlyError(ex, "无法读取统计设置") };
            }
        }

        public static StatsSettingsInfo SaveEnabled(bool enabled)
        {
            try
            {
                Dictionary<string, object> root = Request("{\"cmd\":\"setEnabled\",\"enabled\":" +
                    (enabled ? "true" : "false") + "}");
                StatsSettingsInfo info = new StatsSettingsInfo();
                info.Ok = StatsReport.ReadBool(root, "ok", false);
                info.Error = StatsReport.ReadString(root, "error", "");
                info.Enabled = StatsReport.ReadBool(root, "enabled", enabled);
                info.SaveOk = StatsReport.ReadBool(root, "saveOk", true);
                if (!info.Ok && info.Error.Length == 0) info.Error = "统计设置未能保存";
                return info;
            }
            catch (Exception ex)
            {
                return new StatsSettingsInfo { Ok = false, Error = FriendlyError(ex, "统计设置未能保存") };
            }
        }

        public static StatsActionResult Clear()
        {
            try
            {
                Dictionary<string, object> root = Request("{\"cmd\":\"clear\"}");
                StatsActionResult result = new StatsActionResult();
                result.Ok = StatsReport.ReadBool(root, "ok", false);
                result.Error = StatsReport.ReadString(root, "error", "");
                result.SaveOk = StatsReport.ReadBool(root, "saveOk", true);
                if (!result.Ok && result.Error.Length == 0) result.Error = "统计数据未能清空";
                return result;
            }
            catch (Exception ex)
            {
                return new StatsActionResult { Ok = false, Error = FriendlyError(ex, "统计数据未能清空") };
            }
        }

        private static Dictionary<string, object> Request(string json)
        {
            string userName = Environment.UserName;
            // Production uses the per-user pipe created by WeaselServer. The override is
            // only a test seam so isolated UI renders never connect to the real service.
            string pipeName = "BambooIMEStats-" + userName;
            string overrideName = Environment.GetEnvironmentVariable("BAMBOOIME_STATS_PIPE");
            if (!string.IsNullOrEmpty(overrideName)) pipeName = overrideName.Trim();
            using (NamedPipeClientStream pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut))
            {
                try
                {
                    pipe.Connect(700);
                }
                catch (TimeoutException)
                {
                    throw new IOException("服务未启动");
                }
                byte[] bytes = Encoding.UTF8.GetBytes(json + "\n");
                pipe.Write(bytes, 0, bytes.Length);
                pipe.Flush();
                using (StreamReader reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, true))
                {
                    string line = reader.ReadLine();
                    if (string.IsNullOrEmpty(line)) throw new IOException("服务未返回数据");
                    JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
                    Dictionary<string, object> root = serializer.DeserializeObject(line) as Dictionary<string, object>;
                    if (root == null) throw new IOException("服务返回了无法识别的数据");
                    return root;
                }
            }
        }

        private static string FriendlyError(Exception ex, string fallback)
        {
            if (ex is TimeoutException) return "输入法统计服务未响应，请重新部署输入法后重试。";
            if (ex is FileNotFoundException || ex is IOException)
            {
                string message = ex.Message ?? "";
                if (message.IndexOf("pipe", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    message.IndexOf("服务", StringComparison.Ordinal) >= 0 ||
                    ex is FileNotFoundException || ex is TimeoutException)
                    return "输入法统计服务未运行。请重新部署或启动输入法后重试。";
            }
            return fallback + "：" + (string.IsNullOrEmpty(ex.Message) ? ex.GetType().Name : ex.Message);
        }

        public static string ServerError(string code)
        {
            if (code == "save_failed") return "统计数据写入失败，请检查数据目录是否可写。";
            if (code == "invalid_enabled") return "统计开关参数无效。";
            if (code == "unknown_command") return "当前输入法服务不支持输入统计，请重新部署输入法。";
            if (code == "request_too_large") return "统计请求超出服务允许的大小。";
            return string.IsNullOrEmpty(code) ? "输入法服务返回了未知错误。" : code;
        }
    }

    public static class StatsFormat
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string Number(long value)
        {
            return value.ToString("N0", Inv);
        }

        public static string Signed(double value, int decimals)
        {
            return value.ToString("N" + decimals.ToString(Inv), Inv);
        }

        public static string Metric(double? value, string format)
        {
            if (!value.HasValue || double.IsNaN(value.Value) || double.IsInfinity(value.Value)) return "—";
            return value.Value.ToString(format, Inv);
        }

        public static string DateShort(string ymd)
        {
            if (string.IsNullOrEmpty(ymd)) return "尚无记录";
            DateTime date;
            if (DateTime.TryParseExact(ymd, "yyyy-MM-dd", Inv, DateTimeStyles.None, out date))
                return date.ToString("MM-dd", Inv);
            return ymd;
        }

        public static string DateLong(string ymd)
        {
            if (string.IsNullOrEmpty(ymd)) return "尚无记录";
            DateTime date;
            if (DateTime.TryParseExact(ymd, "yyyy-MM-dd", Inv, DateTimeStyles.None, out date))
                return date.ToString("yyyy年M月d日", Inv);
            return ymd;
        }

        public static string Duration(long ms)
        {
            if (ms < 0) ms = 0;
            long seconds = ms / 1000;
            if (seconds < 60) return seconds.ToString(Inv) + " 秒";
            long minutes = seconds / 60;
            if (minutes < 60) return minutes.ToString(Inv) + " 分 " + (seconds % 60).ToString(Inv) + " 秒";
            long hours = minutes / 60;
            return hours.ToString(Inv) + " 小时 " + (minutes % 60).ToString(Inv) + " 分";
        }

        public static string RelativeDay(string day, string today)
        {
            if (string.IsNullOrEmpty(day)) return "尚未使用";
            DateTime a, b;
            if (DateTime.TryParseExact(day, "yyyy-MM-dd", Inv, DateTimeStyles.None, out a) &&
                DateTime.TryParseExact(today, "yyyy-MM-dd", Inv, DateTimeStyles.None, out b))
            {
                int days = (int)(b.Date - a.Date).TotalDays;
                if (days == 0) return "今天";
                if (days == 1) return "昨天";
                if (days > 1 && days < 30) return days.ToString(Inv) + " 天前";
            }
            return day;
        }

        public static string LastUsed(long unixMs, string today)
        {
            if (unixMs <= 0) return "使用日期未知";
            try
            {
                DateTime local = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                    .AddMilliseconds(unixMs).ToLocalTime();
                return RelativeDay(local.ToString("yyyy-MM-dd", Inv), today);
            }
            catch { return "使用日期未知"; }
        }

        public static string KeyLabel(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            switch (value)
            {
                case " ":
                case "　": return "空格";
                case "⌫": return "退格";
                case "↵": return "回车";
                default: return value;
            }
        }

        public static string BucketLabel(int bucket)
        {
            switch (bucket)
            {
                case 1: return "单字";
                case 2: return "两字";
                case 3: return "三字";
                case 4: return "四字";
                case 5: return "四字以上";
                default: return "其他";
            }
        }
    }
}
