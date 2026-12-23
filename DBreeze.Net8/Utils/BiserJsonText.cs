using System;
using System.Globalization;
using System.Text;

namespace DBreeze.Utils
{
    internal static class BiserJsonText
    {
        // Old readers discard the backslash in \n and \u000A. Keep their wire
        // representation until all consumers have a decoder that understands both.
        private static readonly bool EscapeControls =
            AppContext.TryGetSwitch("DBreeze.Biser.Json.EscapeControlCharacters", out bool enabled) && enabled;

        internal static void Append(StringBuilder target, string value)
        {
            // Append whole runs for long strings. For short identifiers the
            // cost of repeated searches exceeds a single character loop.
            if (!EscapeControls)
            {
                if (value.Length >= 16 && value.AsSpan().IndexOfAny('"', '\\') < 0)
                {
                    target.Append(value);
                    return;
                }
                foreach (char c in value)
                {
                    if (c == '"' || c == '\\') target.Append('\\');
                    target.Append(c);
                }
                return;
            }

            foreach (char c in value)
            {
                if (c < ' ')
                {
                    const string hex = "0123456789ABCDEF";
                    target.Append("\\u00").Append(hex[c >> 4]).Append(hex[c & 15]);
                }
                else
                {
                    if (c == '"' || c == '\\') target.Append('\\');
                    target.Append(c);
                }
            }
        }

        // position is the opening quote. An escaped backslash consumes its
        // partner just like any other escape, so a following quote closes the string.
        private static int EndOfString(string text, int position)
        {
            int start = position + 1;
            while (start < text.Length)
            {
                int next = text.AsSpan(start).IndexOfAny('"', '\\');
                if (next < 0) break;
                start += next;
                if (text[start] == '"') return start;
                start += 2;
            }
            return text.Length;
        }

        internal static int Skip(string text, int position)
        {
            if (text == null) return position + 1;
            int n = text.Length;
            while (++position < n && (text[position] == ',' || IsWhiteSpace(text[position]))) { }
            if (position >= n) return position;
            char open = text[position];
            if (open == '"') return EndOfString(text, position);
            if (open == 'n') return position + 3;
            if (open != '[' && open != '{')
            {
                int end = text.AsSpan(position).IndexOfAny(',', ']', '}');
                return end < 0 ? n : position + end - 1;
            }

            // Only a bracket of the original kind can close this container.
            // Ignore every bracket inside a quoted property name or value.
            char close = open == '[' ? ']' : '}';
            int depth = 1;
            while (++position < n)
            {
                int offset = text.AsSpan(position).IndexOfAny('"', open, close);
                if (offset < 0) break;
                position += offset;
                char c = text[position];
                if (c == '"') position = EndOfString(text, position);
                else if (c == open) depth++;
                else if (--depth == 0) return position;
            }
            return n;
        }

        private static bool IsWhiteSpace(char c) => c == ' ' || c == '\t' || c == '\n' || c == '\r';

        internal static string ReadString(string text, ref int position, StringBuilder buffer)
        {
            buffer.Clear();
            int start = position + 1;
            if (start >= text.Length)
            {
                position = start;
                return string.Empty;
            }
            int first = text.AsSpan(start).IndexOfAny('"', '}');
            if (first < 0)
            {
                position = text.Length;
                return string.Empty;
            }
            position = start + first;
            if (text[position] == '}') return string.Empty;

            start = position + 1;
            bool escaped = false;
            while (true)
            {
                int offset = text.AsSpan(start).IndexOfAny('"', '\\');
                position = offset < 0 ? text.Length : start + offset;
                if (offset < 0 || text[position] == '"')
                {
                    if (!escaped) return text.Substring(start, position - start);
                    return buffer.Append(text, start, position - start).ToString();
                }

                escaped = true;
                buffer.Append(text, start, offset);
                char c = text[++position];
                if (c == 'u' && text.Length - position > 4 &&
                    ushort.TryParse(text.AsSpan(position + 1, 4), NumberStyles.AllowHexSpecifier,
                        CultureInfo.InvariantCulture, out ushort unit))
                {
                    buffer.Append((char)unit);
                    position += 4;
                }
                else
                    buffer.Append(c switch
                    {
                        'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t',
                        _ => c
                    });
                start = position + 1;
            }
        }
    }
}
