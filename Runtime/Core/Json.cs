// A small JSON reader and writer with no dependencies (Unity doesn't ship
// System.Text.Json). Objects parse to Dictionary<string, object>, arrays to
// List<object>, numbers to long or double.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace Factoriato.Guild
{
    public static class Json
    {
        public static object Parse(string json)
        {
            if (json == null) return null;
            var p = new Parser(json);
            var v = p.Value();
            p.SkipWs();
            if (!p.End) throw new FormatException("Unexpected data after JSON value at " + p.Pos);
            return v;
        }

        public static string Serialize(object value)
        {
            var sb = new StringBuilder();
            Write(sb, value, 0);
            return sb.ToString();
        }

        /// <summary>Converts a parsed JSON value to T (primitives, string, dictionaries, lists).</summary>
        public static T Convert<T>(object value, T fallback)
        {
            if (value == null) return fallback;
            var t = typeof(T);
            try
            {
                if (value is T same) return same;
                if (t == typeof(int)) return (T)(object)System.Convert.ToInt32(value, CultureInfo.InvariantCulture);
                if (t == typeof(long)) return (T)(object)System.Convert.ToInt64(value, CultureInfo.InvariantCulture);
                if (t == typeof(float)) return (T)(object)System.Convert.ToSingle(value, CultureInfo.InvariantCulture);
                if (t == typeof(double)) return (T)(object)System.Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (t == typeof(bool) && value is bool b) return (T)(object)b;
                if (t == typeof(string)) return (T)(object)(value is string s ? s : Serialize(value));
            }
            catch (Exception) { }
            return fallback;
        }

        static void Write(StringBuilder sb, object v, int depth)
        {
            if (depth > 64) throw new InvalidOperationException("JSON nesting too deep");
            switch (v)
            {
                case null: sb.Append("null"); return;
                case string s: WriteString(sb, s); return;
                case bool b: sb.Append(b ? "true" : "false"); return;
                case char c: WriteString(sb, c.ToString()); return;
                case float f: sb.Append(f.ToString("R", CultureInfo.InvariantCulture)); return;
                case double d: sb.Append(d.ToString("R", CultureInfo.InvariantCulture)); return;
                case decimal m: sb.Append(m.ToString(CultureInfo.InvariantCulture)); return;
                case int or long or short or byte or uint or ulong or ushort or sbyte:
                    sb.Append(System.Convert.ToString(v, CultureInfo.InvariantCulture)); return;
                case DateTime dt: WriteString(sb, dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)); return;
                case Enum e: WriteString(sb, e.ToString()); return;
                case IDictionary dict:
                    sb.Append('{');
                    var first = true;
                    foreach (DictionaryEntry kv in dict)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        WriteString(sb, System.Convert.ToString(kv.Key, CultureInfo.InvariantCulture));
                        sb.Append(':');
                        Write(sb, kv.Value, depth + 1);
                    }
                    sb.Append('}');
                    return;
                case IEnumerable list:
                    sb.Append('[');
                    var f2 = true;
                    foreach (var item in list)
                    {
                        if (!f2) sb.Append(',');
                        f2 = false;
                        Write(sb, item, depth + 1);
                    }
                    sb.Append(']');
                    return;
            }
            // Plain objects and anonymous types: public properties and fields.
            sb.Append('{');
            var firstP = true;
            var type = v.GetType();
            foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
                if (!firstP) sb.Append(',');
                firstP = false;
                WriteString(sb, p.Name);
                sb.Append(':');
                Write(sb, p.GetValue(v), depth + 1);
            }
            foreach (var fi in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!firstP) sb.Append(',');
                firstP = false;
                WriteString(sb, fi.Name);
                sb.Append(':');
                Write(sb, fi.GetValue(v), depth + 1);
            }
            sb.Append('}');
        }

        static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (var c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        sealed class Parser
        {
            readonly string s;
            public int Pos;
            public Parser(string s) { this.s = s; }
            public bool End => Pos >= s.Length;

            public void SkipWs() { while (Pos < s.Length && char.IsWhiteSpace(s[Pos])) Pos++; }

            public object Value()
            {
                SkipWs();
                if (End) throw new FormatException("Unexpected end of JSON");
                var c = s[Pos];
                switch (c)
                {
                    case '{': return Obj();
                    case '[': return Arr();
                    case '"': return Str();
                    case 't': Expect("true"); return true;
                    case 'f': Expect("false"); return false;
                    case 'n': Expect("null"); return null;
                    default: return Num();
                }
            }

            void Expect(string w)
            {
                if (string.CompareOrdinal(s, Pos, w, 0, w.Length) != 0) throw new FormatException("Invalid JSON at " + Pos);
                Pos += w.Length;
            }

            Dictionary<string, object> Obj()
            {
                var d = new Dictionary<string, object>();
                Pos++;
                SkipWs();
                if (s[Pos] == '}') { Pos++; return d; }
                while (true)
                {
                    SkipWs();
                    var k = Str();
                    SkipWs();
                    if (s[Pos++] != ':') throw new FormatException("Expected ':' at " + Pos);
                    d[k] = Value();
                    SkipWs();
                    var c = s[Pos++];
                    if (c == '}') return d;
                    if (c != ',') throw new FormatException("Expected ',' at " + Pos);
                }
            }

            List<object> Arr()
            {
                var l = new List<object>();
                Pos++;
                SkipWs();
                if (s[Pos] == ']') { Pos++; return l; }
                while (true)
                {
                    l.Add(Value());
                    SkipWs();
                    var c = s[Pos++];
                    if (c == ']') return l;
                    if (c != ',') throw new FormatException("Expected ',' at " + Pos);
                }
            }

            string Str()
            {
                if (s[Pos] != '"') throw new FormatException("Expected string at " + Pos);
                Pos++;
                var sb = new StringBuilder();
                while (true)
                {
                    if (End) throw new FormatException("Unterminated string");
                    var c = s[Pos++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }
                    var e = s[Pos++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u': sb.Append((char)int.Parse(s.Substring(Pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture)); Pos += 4; break;
                        default: throw new FormatException("Bad escape at " + Pos);
                    }
                }
            }

            object Num()
            {
                var start = Pos;
                while (Pos < s.Length && "+-0123456789.eE".IndexOf(s[Pos]) >= 0) Pos++;
                var t = s.Substring(start, Pos - start);
                if (t.Length == 0) throw new FormatException("Invalid JSON at " + start);
                if (t.IndexOfAny(new[] { '.', 'e', 'E' }) < 0 && long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) return l;
                return double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }
    }
}
