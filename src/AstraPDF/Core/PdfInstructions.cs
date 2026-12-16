using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace AstraPDF.Core
{
    // Byte offsets are kept in a one-byte-per-character view of the decoded page stream.
    // Text strings, escaped delimiters, arrays and property dictionaries remain opaque to the operator reader.
    internal sealed class PdfInstruction
    {
        internal int Start, End;
        internal string Operator;
        internal string[] Arguments;
        internal bool ShowsText => Operator == "Tj" || Operator == "TJ" || Operator == "'" || Operator == "\"";
        internal string Splice(string stream, string replacement) =>
            stream.Substring(0, Start) + "\n" + replacement + "\n" + stream.Substring(End);

        internal static List<PdfInstruction> Read(string data)
        {
            var list = new List<PdfInstruction>();
            var operands = new List<string>();
            int i = 0, start = 0;
            while (SkipWhite(data, ref i))
            {
                if (operands.Count == 0) start = i;
                int at = i;
                char first = data[i];
                Token(data, ref i);
                string token = data.Substring(at, i - at);
                if (first == '/' || first == '(' || first == '[' || first == '<' ||
                    first == '.' || first == '+' || first == '-' || (first >= '0' && first <= '9') ||
                    token == "true" || token == "false" || token == "null")
                {
                    operands.Add(token);
                    continue;
                }
                if (token == "BI") SkipImage(data, ref i);
                list.Add(new PdfInstruction { Start = start, End = i, Operator = token, Arguments = operands.ToArray() });
                operands.Clear();
            }
            return list;
        }

        internal static List<string> ArrayItems(string array)
        {
            var result = new List<string>();
            int i = 1;
            while (SkipWhite(array, ref i) && array[i] != ']')
            {
                int at = i;
                Token(array, ref i);
                result.Add(array.Substring(at, i - at));
            }
            return result;
        }

        internal static string Number(double value) => value.ToString("0.##########", CultureInfo.InvariantCulture);
        internal static double ParseNumber(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

        private static bool White(char c) => c == 0 || c == ' ' || c == '\r' || c == '\n' || c == '\f' || c == '\t';
        private static bool Delimiter(char c) => White(c) || "()<>[]{}/%".IndexOf(c) >= 0;

        private static bool SkipWhite(string text, ref int i)
        {
            while (i < text.Length)
            {
                if (White(text[i])) i++;
                else if (text[i] == '%')
                {
                    while (i < text.Length && text[i] != '\r' && text[i] != '\n') i++;
                }
                else break;
            }
            return i < text.Length;
        }

        private static void Token(string s, ref int i, int depth = 0)
        {
            if (depth > 128) throw BadStream();
            char c = s[i++];
            if (c == '(')
            {
                int level = 1;
                while (i < s.Length)
                {
                    char next = s[i++];
                    if (next == '\\') { if (i < s.Length) i++; }
                    else if (next == '(') level++;
                    else if (next == ')' && --level == 0) return;
                }
                throw BadStream();
            }
            if (c == '[' || (c == '<' && i < s.Length && s[i] == '<'))
            {
                bool dict = c == '<';
                if (dict) i++;
                while (SkipWhite(s, ref i))
                {
                    if (!dict && s[i] == ']') { i++; return; }
                    if (dict && s[i] == '>' && i + 1 < s.Length && s[i + 1] == '>') { i += 2; return; }
                    Token(s, ref i, depth + 1);
                }
                throw BadStream();
            }
            if (c == '<')
            {
                i = s.IndexOf('>', i);
                if (i < 0) throw BadStream();
                i++;
                return;
            }
            while (i < s.Length && !Delimiter(s[i])) i++;
        }

        private static void SkipImage(string text, ref int i)
        {
            var entries = new Dictionary<string, string>();
            while (SkipWhite(text, ref i))
            {
                int start = i;
                Token(text, ref i);
                string key = text.Substring(start, i - start);
                if (key == "ID") break;
                if (!key.StartsWith("/") || !SkipWhite(text, ref i)) throw BadStream();
                int at = i;
                Token(text, ref i);
                entries[key] = text.Substring(at, i - at);
            }
            if (i >= text.Length || !White(text[i])) throw BadStream();
            if (text[i++] == '\r' && i < text.Length && text[i] == '\n') i++;
            int data = i;
            string Get(string a, string b) => entries.TryGetValue(a, out var x) || entries.TryGetValue(b, out x) ? x : "";
            string filter = Get("/F", "/Filter");
            if (filter.StartsWith("[")) filter = ArrayItems(filter).FirstOrDefault() ?? "";
            int end = -1;
            if (int.TryParse(Get("/L", "/Length"), out var length) && length >= 0)
                end = checked(data + length);
            else if (filter == "")
            {
                bool mask = Get("/IM", "/ImageMask") == "true";
                string color = Get("/CS", "/ColorSpace");
                int components = 0;
                if (mask || color == "/G" || color == "/DeviceGray") components = 1;
                else if (color == "/RGB" || color == "/DeviceRGB") components = 3;
                else if (color == "/CMYK" || color == "/DeviceCMYK") components = 4;
                else if (color.StartsWith("["))
                {
                    string space = ArrayItems(color).FirstOrDefault();
                    if (space == "/Indexed" || space == "/I") components = 1;
                }
                int bits = mask ? 1 : int.TryParse(Get("/BPC", "/BitsPerComponent"), out var n) ? n : 0;
                if (components > 0 && bits > 0 && int.TryParse(Get("/W", "/Width"), out var w) &&
                    int.TryParse(Get("/H", "/Height"), out var h) && w > 0 && h > 0)
                    end = checked(data + (int)(((long)w * components * bits + 7) / 8 * h));
            }
            else if (filter == "/AHx" || filter == "/ASCIIHexDecode")
            {
                int marker = text.IndexOf('>', data);
                if (marker >= 0) end = marker + 1;
            }
            else if (filter == "/A85" || filter == "/ASCII85Decode")
            {
                int marker = text.IndexOf("~>", data, StringComparison.Ordinal);
                if (marker >= 0) end = marker + 2;
            }

            else if (filter == "/DCT" || filter == "/DCTDecode") end = EndOfJpeg(text, data);
            else if (filter == "/Fl" || filter == "/FlateDecode") end = EndOfFlate(text, data);
            else if (filter == "/RL" || filter == "/RunLengthDecode")
            {
                for (int at = data; at < text.Length;)
                {
                    int n = text[at++];
                    if (n == 128) { end = at; break; }
                    at = checked(at + (n < 128 ? n + 1 : 1));
                }
            }

            if (end >= 0)
            {
                i = end;
                if (i >= text.Length || !White(text[i])) throw BadStream();
                while (i < text.Length && White(text[i])) i++;
                if (!ImageTerminator(text, i)) throw BadStream();
                i += 2;
                return;
            }

            // Several filters and named color spaces are legal here. An EI byte pattern inside
            // compressed pixels must never be interpreted as a text or graphics operator.
            int only = -1;
            for (int at = data; (at = text.IndexOf("EI", at, StringComparison.Ordinal)) >= 0; at += 2)
            {
                if (!White(text[at - 1]) || !ImageTerminator(text, at)) continue;
                if (only >= 0) throw new InvalidDataException(Lang.T(
                    "Could not identify the end of an inline image on this page.", "无法确定此页内嵌图像的边界。"));
                only = at;
            }
            if (only < 0) throw BadStream();
            i = only + 2;
        }

        // JPEG marker segments have explicit lengths; entropy-coded data escapes FF as FF 00.
        private static int EndOfJpeg(string text, int at)
        {
            if (at + 1 >= text.Length || text[at] != 255 || text[at + 1] != 216) return -1;
            at += 2;
            bool entropy = false;
            while (at < text.Length)
            {
                if (entropy) while (at < text.Length && text[at] != 255) at++;
                if (at >= text.Length || text[at++] != 255) return -1;
                while (at < text.Length && text[at] == 255) at++;
                if (at >= text.Length) return -1;
                int marker = text[at++];
                if (marker == 217) return at;
                if (marker == 0 || marker == 1 || (marker >= 208 && marker <= 215)) continue;
                if (at + 1 >= text.Length) return -1;
                int length = text[at] * 256 + text[at + 1];
                if (length < 2 || length > text.Length - at) return -1;
                at += length;
                entropy = marker == 218;
            }
            return -1;
        }

        private sealed class DeflateInput : Stream
        {
            private readonly string text;
            internal int Next { get; private set; }
            internal DeflateInput(string text, int start) { this.text = text; Next = start; }
            // DeflateStream otherwise reads ahead past the checksum and into subsequent PDF operators.
            public override int Read(byte[] buffer, int offset, int count)
            {
                if (count == 0 || Next == text.Length) return 0;
                buffer[offset] = (byte)text[Next++];
                return 1;
            }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => text.Length;
            public override long Position { get => Next; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        private static int EndOfFlate(string text, int at)
        {
            if (at + 2 >= text.Length || (text[at] & 15) != 8 || (text[at + 1] & 32) != 0 ||
                (text[at] * 256 + text[at + 1]) % 31 != 0) return -1;
            int start = at + 2;
            using (var raw = new DeflateInput(text, start))
            using (var inflate = new DeflateStream(raw, CompressionMode.Decompress, true))
            {
                var buffer = new byte[8192];
                uint a = 1, b = 0;
                int count;
                long expanded = 0;
                while ((count = inflate.Read(buffer, 0, buffer.Length)) > 0)
                {
                    expanded += count;
                    if (expanded > 256L * 1024 * 1024) throw BadStream();
                    for (int i = 0; i < count; i++)
                    {
                        a = (a + buffer[i]) % 65521;
                        b = (b + a) % 65521;
                    }
                }
                int end = raw.Next;
                if (end > text.Length - 4 || text[end] != (b >> 8) || text[end + 1] != (b & 255) ||
                    text[end + 2] != (a >> 8) || text[end + 3] != (a & 255)) throw BadStream();
                return end + 4;
            }
        }

        private static bool ImageTerminator(string text, int i) =>
            i + 1 < text.Length && text[i] == 'E' && text[i + 1] == 'I' &&
            (i + 2 == text.Length || Delimiter(text[i + 2]));

        internal static InvalidDataException BadStream() => new InvalidDataException(Lang.T(
            "Could not isolate this text in the original page stream.", "无法在原页面内容流中定位这段文字。"));
    }
}
