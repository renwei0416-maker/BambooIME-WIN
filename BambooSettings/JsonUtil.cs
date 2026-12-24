using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace BambooIME
{
    public static class JsonUtil
    {
        private static readonly JavaScriptSerializer Serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        public static Dictionary<string, object> Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new Dictionary<string, object>();
            object value = Serializer.DeserializeObject(json);
            return value as Dictionary<string, object> ?? new Dictionary<string, object>();
        }

        public static string Serialize(object value)
        {
            return Serializer.Serialize(value);
        }

        public static string SerializePretty(object value)
        {
            return Serializer.Serialize(value).Replace(",", ",\r\n  ").Replace(":{", ": {\r\n  ");
        }

        public static Dictionary<string, object> Obj(Dictionary<string, object> source, string key)
        {
            if (source == null) return null;
            object value;
            if (!source.TryGetValue(key, out value)) return null;
            return value as Dictionary<string, object>;
        }

        public static string Str(Dictionary<string, object> source, string key, string fallback)
        {
            if (source == null) return fallback;
            object value;
            if (!source.TryGetValue(key, out value) || value == null) return fallback;
            return Convert.ToString(value);
        }

        public static int Int(Dictionary<string, object> source, string key, int fallback)
        {
            if (source == null) return fallback;
            object value;
            if (!source.TryGetValue(key, out value) || value == null) return fallback;
            int parsed;
            if (value is int) return (int)value;
            return int.TryParse(Convert.ToString(value), out parsed) ? parsed : fallback;
        }
    }
}
