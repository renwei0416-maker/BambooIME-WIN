using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace BambooIME
{
    /// <summary>豆包在线语音会话的统一入口（官方 API 与免 Key 实验通道实现同一接口）。</summary>
    internal interface IDoubaoClient : IDisposable
    {
        void Start();
        void Push(byte[] pcm, int count);
        void Finish();
        void Cancel();
    }

    internal static class DoubaoWire
    {
        public static byte[] Gzip(byte[] data)
        {
            using (MemoryStream output = new MemoryStream())
            {
                using (GZipStream gz = new GZipStream(output, CompressionMode.Compress, true))
                    gz.Write(data, 0, data.Length);
                return output.ToArray();
            }
        }

        public static byte[] Gunzip(byte[] data, int offset, int count)
        {
            using (MemoryStream input = new MemoryStream(data, offset, count, false))
            using (GZipStream gz = new GZipStream(input, CompressionMode.Decompress))
            using (MemoryStream output = new MemoryStream())
            {
                byte[] buffer = new byte[8192];
                int n;
                while ((n = gz.Read(buffer, 0, buffer.Length)) > 0) output.Write(buffer, 0, n);
                return output.ToArray();
            }
        }

        public static int ReadInt32BE(byte[] bytes, int offset)
        {
            return ((bytes[offset] & 0xff) << 24) | ((bytes[offset + 1] & 0xff) << 16)
                | ((bytes[offset + 2] & 0xff) << 8) | (bytes[offset + 3] & 0xff);
        }

        public static void WriteInt32BE(Stream stream, int value)
        {
            stream.WriteByte((byte)((value >> 24) & 0xff));
            stream.WriteByte((byte)((value >> 16) & 0xff));
            stream.WriteByte((byte)((value >> 8) & 0xff));
            stream.WriteByte((byte)(value & 0xff));
        }
    }

    /// <summary>豆包识别结果的拼接规则：段间仅在同为拉丁文本时补一个空格。</summary>
    internal static class DoubaoText
    {
        private const string NoSpaceBefore = "\uFF0C\u3002\uFF01\uFF1F\u3001\uFF1B\uFF1A,.!?;:)]}\uFF09\u3011\u300B";
        private const string NoSpaceAfter = "([{\uFF08\u3010\u300A";

        public static string JoinParts(IEnumerable<string> parts)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string raw in parts)
            {
                if (raw == null) continue;
                string text = raw.Trim();
                if (text.Length == 0) continue;
                if (sb.Length > 0 && NeedsSpace(sb[sb.Length - 1], text[0])) sb.Append(' ');
                sb.Append(text);
            }
            return sb.ToString();
        }

        public static bool NeedsSpace(char previous, char next)
        {
            if (char.IsWhiteSpace(previous) || char.IsWhiteSpace(next)) return false;
            if (NoSpaceBefore.IndexOf(next) >= 0 || NoSpaceAfter.IndexOf(previous) >= 0) return false;
            return !IsCjk(previous) && !IsCjk(next);
        }

        public static bool IsCjk(char ch)
        {
            return (ch >= 0x2e80 && ch <= 0x9fff) || (ch >= 0xf900 && ch <= 0xfaff)
                || (ch >= 0x3040 && ch <= 0x30ff) || (ch >= 0xac00 && ch <= 0xd7af);
        }
    }

    internal static class DoubaoJson
    {
        public static bool TryParse(string json, out Dictionary<string, object> obj)
        {
            obj = null;
            if (string.IsNullOrWhiteSpace(json)) return false;
            try { obj = JsonUtil.Parse(json); }
            catch { return false; }
            if (obj == null) obj = new Dictionary<string, object>();
            return true;
        }

        public static string AsString(object value)
        {
            if (value == null) return "";
            return value as string ?? Convert.ToString(value);
        }

        public static bool Bool(IDictionary<string, object> data, string key, bool fallback)
        {
            object value;
            if (data == null || !data.TryGetValue(key, out value) || value == null) return fallback;
            if (value is bool) return (bool)value;
            string text = Convert.ToString(value);
            return string.Equals(text, "true", StringComparison.OrdinalIgnoreCase) || text == "1";
        }

        public static string FirstString(Dictionary<string, object> data, params string[] keys)
        {
            if (data == null) return "";
            foreach (string key in keys)
            {
                object value;
                if (data.TryGetValue(key, out value) && value != null) return Convert.ToString(value);
            }
            return "";
        }

        public static IList<object> AsList(object value)
        {
            return value as IList<object>;
        }
    }
}
