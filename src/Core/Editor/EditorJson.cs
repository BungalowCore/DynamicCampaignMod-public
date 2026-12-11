using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DynamicCampaignMod.Core.Editor
{
    // (Campaign editor on the globe) campaign.json as the editor saves it: read keeping every number's
    // text (a decimal keeps "139.4500" and "-47.0"; an integer stays one) and every date as the string it is (the page's JSON.stringify drops
    // a trailing zero, so a save takes the file's own text back for a number whose value didn't change: KeepNumberText), and written in the
    // house style of the shipped files:
    // - the top-level keys one a line, in the order they came (the page keeps the file's);
    // - a list of objects or of lists ("bases", "forces", a polygon's points) one element a line, each on its line whole, unless it holds a
    //   list of its own and runs past LongElement (a land region with its cities): then laid out by these same rules;
    // - an object that holds such a list, or that would run past MaxLine, one key a line; any other object or list on one line.
    // The layout follows from the values alone, so a file written once is written again to the same bytes.
    internal static class EditorJson
    {
        public const int MaxLine = 140, LongElement = 300;

        // The text parsed as the editor keeps it. Throws JsonReaderException (with its line and position) on bad JSON, and on text after it.
        public static JToken Parse(string text)
        {
            try
            {
                return Read(text, FloatParseHandling.Decimal);
            }
            catch (JsonReaderException) when (!Overflows(text))
            {
                throw;
            }
            catch (JsonReaderException)
            {
                // (A number past the decimal's range, 1e30: kept as a double, written by its round-trip form.)
                return Read(text, FloatParseHandling.Double);
            }
        }

        private static bool Overflows(string text)
        {
            try
            {
                Read(text, FloatParseHandling.Double);
                return true;
            }
            catch (JsonReaderException)
            {
                return false;
            }
        }

        private static JToken Read(string text, FloatParseHandling floats)
        {
            using (var reader = new JsonTextReader(new StringReader(text ?? "")) { DateParseHandling = DateParseHandling.None, FloatParseHandling = floats })
            {
                JToken token = JToken.ReadFrom(reader, new JsonLoadSettings { CommentHandling = CommentHandling.Ignore, DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                while (reader.Read())
                    if (reader.TokenType != JsonToken.Comment)
                        throw new JsonReaderException($"text after the end of the JSON (line {reader.LineNumber}, position {reader.LinePosition}).");
                return token;
            }
        }

        // (A save) Each number of `fresh` that holds the value the number at the same place of `old` holds (by key, and by index in a list)
        // given `old`'s text: the page sends JSON.stringify's numbers ("78" for "78.0"), which would otherwise rewrite every such decimal of
        // the file. Values never change; where the shapes differ nothing is taken.
        public static void KeepNumberText(JToken fresh, JToken old)
        {
            if (fresh is JObject fo && old is JObject oo)
            {
                foreach (JProperty p in fo.Properties().ToList())
                    if (oo.Property(p.Name)?.Value is JToken was)
                        Keep(p.Value, was);
            }
            else if (fresh is JArray fa && old is JArray oa)
            {
                for (int i = 0; i < fa.Count && i < oa.Count; i++)
                    Keep(fa[i], oa[i]);
            }
        }

        private static void Keep(JToken fresh, JToken old)
        {
            if (fresh is JValue fv && old is JValue ov)
            {
                if (IsNumber(fv) && IsNumber(ov) && SameNumber(fv.Value, ov.Value))
                    fv.Value = ov.Value;    // (Not Replace: it skips a value Equals calls the same, 2.5 for 2.50.)
            }
            else
                KeepNumberText(fresh, old);
        }

        private static bool IsNumber(JValue v) => v.Type == JTokenType.Integer || v.Type == JTokenType.Float;

        private static bool SameNumber(object a, object b)
        {
            if (Decimal(a) is decimal x && Decimal(b) is decimal y)
                return x == y;
            try
            {
                return Convert.ToDouble(a, CultureInfo.InvariantCulture) == Convert.ToDouble(b, CultureInfo.InvariantCulture);
            }
            catch (Exception e) when (e is OverflowException || e is InvalidCastException || e is FormatException)
            {
                return false;
            }
        }

        private static decimal? Decimal(object value)
        {
            switch (value)
            {
                case decimal d: return d;
                case long l: return l;
                case int i: return i;
                default: return null;
            }
        }

        // The house style's text, ending with a line end. `newline` "\n" or "\r\n" (a save keeps the file's own).
        public static string HouseStyle(JToken root, string newline = "\n")
        {
            var text = new StringBuilder();
            if (root is JObject top)
                Expanded(text, top, 0, newline);
            else
                Write(text, root, 0, 0, newline);
            return text.Append(newline).ToString();
        }

        // ---- The layout ----

        private static void Write(StringBuilder text, JToken token, int indent, int lead, string newline)
        {
            switch (token)
            {
                case JObject obj when Holds(obj) || lead + Compact(obj).Length > MaxLine:
                    Expanded(text, obj, indent, newline);
                    break;
                case JArray list when IsList(list):
                    text.Append('[').Append(newline);
                    for (int i = 0; i < list.Count; i++)
                    {
                        text.Append(' ', indent + 2);
                        JToken item = list[i];
                        if (item is JObject own && Holds(own) && Compact(own).Length > LongElement)
                            Expanded(text, own, indent + 2, newline);
                        else
                            text.Append(Compact(item));
                        text.Append(i + 1 < list.Count ? "," : "").Append(newline);
                    }
                    text.Append(' ', indent).Append(']');
                    break;
                default:
                    text.Append(Compact(token));
                    break;
            }
        }

        private static void Expanded(StringBuilder text, JObject obj, int indent, string newline)
        {
            if (!obj.HasValues)
            {
                text.Append("{}");
                return;
            }
            text.Append('{').Append(newline);
            JProperty last = obj.Properties().Last();
            foreach (JProperty p in obj.Properties())
            {
                string key = Quote(p.Name) + ": ";
                text.Append(' ', indent + 2).Append(key);
                Write(text, p.Value, indent + 2, indent + 2 + key.Length, newline);
                text.Append(p == last ? "" : ",").Append(newline);
            }
            text.Append(' ', indent).Append('}');
        }

        // A list laid out one element a line: of objects or lists.
        private static bool IsList(JArray list) => list.Count > 0 && list.All(t => t is JObject || t is JArray);

        // Whether an object holds such a list (itself or in an object of it): it is then laid out one key a line.
        private static bool Holds(JObject obj) => obj.Properties().Any(p => p.Value is JArray list && IsList(list) || p.Value is JObject inner && Holds(inner));

        // On one line: { "a": 1, "b": [1, 2] }.
        public static string Compact(JToken token)
        {
            switch (token)
            {
                case JObject obj:
                    return obj.HasValues ? "{ " + string.Join(", ", obj.Properties().Select(p => Quote(p.Name) + ": " + Compact(p.Value))) + " }" : "{}";
                case JArray list:
                    return "[" + string.Join(", ", list.Select(Compact)) + "]";
                case JValue value:
                    return Scalar(value);
                default:
                    return token.ToString(Formatting.None);
            }
        }

        private static string Scalar(JValue value)
        {
            switch (value.Type)
            {
                case JTokenType.Null:
                case JTokenType.Undefined:
                    return "null";
                case JTokenType.Boolean:
                    return (bool)value.Value ? "true" : "false";
                case JTokenType.Integer:
                    return Convert.ToString(value.Value, CultureInfo.InvariantCulture);
                case JTokenType.Float:
                    return Number(value.Value);
                default:
                    return Quote(Convert.ToString(value.Value, CultureInfo.InvariantCulture));
            }
        }

        // A number as it was read: a decimal by its own digits (its scale kept: "1.50" stays "1.50"), a double by its round-trip form, and
        // a point added where neither has one so that it stays a fraction ("2.0").
        private static string Number(object value)
        {
            string text = value is decimal d ? d.ToString(CultureInfo.InvariantCulture)
                : value is double x ? x.ToString("R", CultureInfo.InvariantCulture)
                : value is float f ? ((double)f).ToString("R", CultureInfo.InvariantCulture)
                : Convert.ToString(value, CultureInfo.InvariantCulture);
            return text.IndexOfAny(new[] { '.', 'E', 'e' }) < 0 ? text + ".0" : text;
        }

        public static string Quote(string text) => JsonConvert.ToString(text ?? "");
    }
}
