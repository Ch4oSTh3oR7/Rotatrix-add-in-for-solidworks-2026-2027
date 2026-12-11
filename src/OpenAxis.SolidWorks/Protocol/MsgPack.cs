using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace OpenAxis.SolidWorks.Protocol
{
    /// <summary>
    /// Minimal, dependency-free MessagePack reader/writer covering exactly the subset the
    /// OpenAxis wire protocol uses: maps with string keys, strings, integers, doubles,
    /// booleans, nil, and arrays. Values decode into a plain object model:
    ///
    ///   map    -> Dictionary&lt;string, object&gt;
    ///   array  -> object[]
    ///   str    -> string
    ///   int    -> long
    ///   float  -> double
    ///   bool   -> bool
    ///   nil    -> null
    ///
    /// Multi-byte integers/floats are big-endian per the MessagePack spec.
    /// </summary>
    internal static class MsgPack
    {
        // ---- Encoding -------------------------------------------------------

        public static byte[] Encode(object value)
        {
            using (var ms = new MemoryStream())
            {
                Write(ms, value);
                return ms.ToArray();
            }
        }

        private static void Write(Stream s, object value)
        {
            switch (value)
            {
                case null:
                    s.WriteByte(0xc0);
                    break;
                case bool b:
                    s.WriteByte((byte)(b ? 0xc3 : 0xc2));
                    break;
                case string str:
                    WriteString(s, str);
                    break;
                case float f:
                    WriteDouble(s, f);
                    break;
                case double d:
                    WriteDouble(s, d);
                    break;
                case sbyte sb:
                    WriteInt(s, sb);
                    break;
                case byte by:
                    WriteInt(s, by);
                    break;
                case short sh:
                    WriteInt(s, sh);
                    break;
                case ushort us:
                    WriteInt(s, us);
                    break;
                case int i:
                    WriteInt(s, i);
                    break;
                case uint ui:
                    WriteInt(s, ui);
                    break;
                case long l:
                    WriteInt(s, l);
                    break;
                case IDictionary<string, object> map:
                    WriteMap(s, map);
                    break;
                case System.Collections.IEnumerable en when !(value is string):
                    WriteArray(s, en);
                    break;
                default:
                    throw new NotSupportedException("MsgPack cannot encode type " + value.GetType());
            }
        }

        private static void WriteString(Stream s, string str)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(str);
            int n = bytes.Length;
            if (n < 32)
            {
                s.WriteByte((byte)(0xa0 | n));
            }
            else if (n < 256)
            {
                s.WriteByte(0xd9);
                s.WriteByte((byte)n);
            }
            else if (n < 65536)
            {
                s.WriteByte(0xda);
                WriteBE(s, (uint)n, 2);
            }
            else
            {
                s.WriteByte(0xdb);
                WriteBE(s, (uint)n, 4);
            }
            s.Write(bytes, 0, bytes.Length);
        }

        private static void WriteInt(Stream s, long v)
        {
            if (v >= 0)
            {
                if (v < 128) { s.WriteByte((byte)v); return; }
                if (v < 256) { s.WriteByte(0xcc); s.WriteByte((byte)v); return; }
                if (v < 65536) { s.WriteByte(0xcd); WriteBE(s, (ulong)v, 2); return; }
                if (v < 4294967296L) { s.WriteByte(0xce); WriteBE(s, (ulong)v, 4); return; }
                s.WriteByte(0xcf); WriteBE(s, (ulong)v, 8); return;
            }
            else
            {
                if (v >= -32) { s.WriteByte((byte)(0xe0 | (v & 0x1f))); return; }
                if (v >= -128) { s.WriteByte(0xd0); s.WriteByte((byte)(sbyte)v); return; }
                if (v >= -32768) { s.WriteByte(0xd1); WriteBE(s, (ulong)v, 2); return; }
                if (v >= -2147483648L) { s.WriteByte(0xd2); WriteBE(s, (ulong)v, 4); return; }
                s.WriteByte(0xd3); WriteBE(s, (ulong)v, 8); return;
            }
        }

        private static void WriteDouble(Stream s, double d)
        {
            s.WriteByte(0xcb);
            long bits = BitConverter.DoubleToInt64Bits(d);
            WriteBE(s, (ulong)bits, 8);
        }

        private static void WriteMap(Stream s, IDictionary<string, object> map)
        {
            int n = map.Count;
            if (n < 16)
            {
                s.WriteByte((byte)(0x80 | n));
            }
            else if (n < 65536)
            {
                s.WriteByte(0xde);
                WriteBE(s, (uint)n, 2);
            }
            else
            {
                s.WriteByte(0xdf);
                WriteBE(s, (uint)n, 4);
            }
            foreach (var kv in map)
            {
                WriteString(s, kv.Key);
                Write(s, kv.Value);
            }
        }

        private static void WriteArray(Stream s, System.Collections.IEnumerable items)
        {
            var list = new List<object>();
            foreach (var o in items) list.Add(o);
            int n = list.Count;
            if (n < 16)
            {
                s.WriteByte((byte)(0x90 | n));
            }
            else if (n < 65536)
            {
                s.WriteByte(0xdc);
                WriteBE(s, (uint)n, 2);
            }
            else
            {
                s.WriteByte(0xdd);
                WriteBE(s, (uint)n, 4);
            }
            foreach (var o in list) Write(s, o);
        }

        private static void WriteBE(Stream s, ulong v, int bytes)
        {
            for (int i = bytes - 1; i >= 0; i--)
                s.WriteByte((byte)((v >> (i * 8)) & 0xff));
        }

        // ---- Decoding -------------------------------------------------------

        public static object Decode(byte[] data)
        {
            int pos = 0;
            return Read(data, ref pos);
        }

        private static object Read(byte[] d, ref int pos)
        {
            byte c = d[pos++];

            // positive fixint
            if (c <= 0x7f) return (long)c;
            // negative fixint
            if (c >= 0xe0) return (long)(sbyte)c;
            // fixstr
            if (c >= 0xa0 && c <= 0xbf) return ReadString(d, ref pos, c & 0x1f);
            // fixmap
            if (c >= 0x80 && c <= 0x8f) return ReadMap(d, ref pos, c & 0x0f);
            // fixarray
            if (c >= 0x90 && c <= 0x9f) return ReadArray(d, ref pos, c & 0x0f);

            switch (c)
            {
                case 0xc0: return null;
                case 0xc2: return false;
                case 0xc3: return true;

                case 0xcc: return (long)d[pos++];
                case 0xcd: return (long)(ushort)ReadBE(d, ref pos, 2);
                case 0xce: return (long)(uint)ReadBE(d, ref pos, 4);
                case 0xcf: return (long)ReadBE(d, ref pos, 8);

                case 0xd0: return (long)(sbyte)d[pos++];
                case 0xd1: return (long)(short)ReadBE(d, ref pos, 2);
                case 0xd2: return (long)(int)ReadBE(d, ref pos, 4);
                case 0xd3: return ReadBE(d, ref pos, 8);

                case 0xca:
                    {
                        int bits = (int)ReadBE(d, ref pos, 4);
                        return (double)BitConverter.ToSingle(BitConverter.GetBytes(bits), 0);
                    }
                case 0xcb:
                    {
                        long bits = ReadBE(d, ref pos, 8);
                        return BitConverter.Int64BitsToDouble(bits);
                    }

                case 0xd9: return ReadString(d, ref pos, d[pos++]);
                case 0xda: return ReadString(d, ref pos, (int)ReadBE(d, ref pos, 2));
                case 0xdb: return ReadString(d, ref pos, (int)ReadBE(d, ref pos, 4));

                case 0xc4: return ReadBin(d, ref pos, d[pos++]);
                case 0xc5: return ReadBin(d, ref pos, (int)ReadBE(d, ref pos, 2));
                case 0xc6: return ReadBin(d, ref pos, (int)ReadBE(d, ref pos, 4));

                case 0xdc: return ReadArray(d, ref pos, (int)ReadBE(d, ref pos, 2));
                case 0xdd: return ReadArray(d, ref pos, (int)ReadBE(d, ref pos, 4));

                case 0xde: return ReadMap(d, ref pos, (int)ReadBE(d, ref pos, 2));
                case 0xdf: return ReadMap(d, ref pos, (int)ReadBE(d, ref pos, 4));

                default:
                    throw new NotSupportedException("MsgPack: unsupported type byte 0x" + c.ToString("x2"));
            }
        }

        private static string ReadString(byte[] d, ref int pos, int len)
        {
            string s = Encoding.UTF8.GetString(d, pos, len);
            pos += len;
            return s;
        }

        private static byte[] ReadBin(byte[] d, ref int pos, int len)
        {
            var b = new byte[len];
            Array.Copy(d, pos, b, 0, len);
            pos += len;
            return b;
        }

        private static Dictionary<string, object> ReadMap(byte[] d, ref int pos, int count)
        {
            var map = new Dictionary<string, object>(count);
            for (int i = 0; i < count; i++)
            {
                object key = Read(d, ref pos);
                object val = Read(d, ref pos);
                map[Convert.ToString(key)] = val;
            }
            return map;
        }

        private static object[] ReadArray(byte[] d, ref int pos, int count)
        {
            var arr = new object[count];
            for (int i = 0; i < count; i++)
                arr[i] = Read(d, ref pos);
            return arr;
        }

        private static long ReadBE(byte[] d, ref int pos, int bytes)
        {
            long v = 0;
            for (int i = 0; i < bytes; i++)
                v = (v << 8) | d[pos++];
            return v;
        }
    }
}
