using System.Collections.Generic;

namespace OpenAxis.SolidWorks.Protocol
{
    /// <summary>
    /// Typed accessors over a decoded MessagePack map (Dictionary&lt;string, object&gt;).
    /// The decoder yields <see cref="long"/> for integers and <see cref="double"/> for
    /// floats; these helpers coerce both to the requested numeric type so callers don't
    /// have to care which the server happened to send.
    /// </summary>
    internal static class Msg
    {
        public static string Type(IDictionary<string, object> m) => Str(m, "type");

        public static string Str(IDictionary<string, object> m, string key)
        {
            return m != null && m.TryGetValue(key, out var v) && v is string s ? s : null;
        }

        public static long Int(IDictionary<string, object> m, string key, long fallback = 0)
        {
            if (m != null && m.TryGetValue(key, out var v))
            {
                if (v is long l) return l;
                if (v is double d) return (long)d;
            }
            return fallback;
        }

        public static double? Number(IDictionary<string, object> m, string key)
        {
            if (m != null && m.TryGetValue(key, out var v))
            {
                if (v is double d) return d;
                if (v is long l) return l;
            }
            return null;
        }

        /// <summary>Reads a fixed-length numeric array (e.g. a vec3 [x,y,z]). Returns null if absent/malformed.</summary>
        public static double[] Vec(IDictionary<string, object> m, string key, int expectedLen = -1)
        {
            if (m == null || !m.TryGetValue(key, out var v) || !(v is object[] arr)) return null;
            if (expectedLen >= 0 && arr.Length != expectedLen) return null;
            var outv = new double[arr.Length];
            for (int i = 0; i < arr.Length; i++)
            {
                switch (arr[i])
                {
                    case double d: outv[i] = d; break;
                    case long l: outv[i] = l; break;
                    default: return null;
                }
            }
            return outv;
        }

        public static List<string> StrList(IDictionary<string, object> m, string key)
        {
            var list = new List<string>();
            if (m != null && m.TryGetValue(key, out var v) && v is object[] arr)
            {
                foreach (var o in arr)
                    if (o is string s) list.Add(s);
            }
            return list;
        }
    }
}
