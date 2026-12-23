/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's a free software for those who think that it should be free.
*/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DBreeze.Utils
{
    /// <summary>
    /// Set of string processing extensions
    /// </summary>
    public static class StringProcessing
    {
        /// <summary>
        /// Reverses string
        /// </summary>
        /// <param name="input"></param>
        /// <returns></returns>
        public static string ReverseString(this string input)
        {
            return string.Create(input.Length, input, static (dest, source) =>
            {
                source.AsSpan().CopyTo(dest);
                dest.Reverse();
            });
        }

        /// <summary>
        /// Encoding.ASCII.GetBytes
        /// </summary>
        /// <param name="text"></param>
        /// <returns></returns>
        public static byte[] To_AsciiBytes(this string text)
        {
            return Encoding.ASCII.GetBytes(text);
        }

        /// <summary>
        /// Encoding.UTF8.GetBytes
        /// </summary>
        /// <param name="text"></param>
        /// <returns></returns>
        public static byte[] To_UTF8Bytes(this string text)
        {
            return Encoding.UTF8.GetBytes(text);
        }

        /// <summary>
        /// Encoding.Unicode.GetBytes
        /// </summary>
        /// <param name="text"></param>
        /// <returns></returns>
        public static byte[] To_UnicodeBytes(this string text)
        {
            return Encoding.Unicode.GetBytes(text);
        }

        /// <summary>
        /// UTF8.GetString
        /// </summary>
        /// <param name="btText"></param>
        /// <returns></returns>
        public static string UTF8_GetString(this byte[] btText)
        {
            return btText == null ? null : System.Text.Encoding.UTF8.GetString(btText, 0, btText.Length);
        }

        /// <summary>
        /// Unicode.GetString
        /// </summary>
        /// <param name="btText"></param>
        /// <returns></returns>
        public static string Unicode_GetString(this byte[] btText)
        {
            return btText == null ? null : System.Text.Encoding.Unicode.GetString(btText, 0, btText.Length);
        }

        /// <summary>
        /// ASCII.GetString
        /// </summary>
        /// <param name="btText"></param>
        /// <returns></returns>
        public static string Ascii_GetString(this byte[] btText)
        {
            //HERE UTF8 is correct
            return btText == null ? null : System.Text.Encoding.ASCII.GetString(btText, 0, btText.Length);
        }

        /// <summary>
        /// <para>Will efficiently replace multiple string by supplied templates.</para>
        /// var replacements = new Dictionary&lt;string, string&gt;()
        /// {
        ///   {"big","hot"},
        ///   {"mac","dog"}
        /// };       
        /// </summary>
        /// <param name="input"></param>
        /// <param name="replaceWith"></param>
        /// <returns></returns>
        public static string ReplaceMultiple(this string input, Dictionary<string, string> replaceWith)
        {
            if (input == null || replaceWith == null || replaceWith.Count < 1)
                return input;

            // No cached rules: callers can change the dictionary between calls.
            if (replaceWith.Count == 1)
            {
                using var it = replaceWith.GetEnumerator();
                it.MoveNext();
                var rule = it.Current;
                if (rule.Key.Length != 0)
                    return input.Replace(rule.Key, rule.Value, StringComparison.Ordinal);
            }
            if (replaceWith.Count == 2)
            {
                using var it = replaceWith.GetEnumerator();
                it.MoveNext();
                var a = it.Current;
                it.MoveNext();
                var b = it.Current;
                if (a.Key.Length == 1 && b.Key.Length == 1 && a.Value?.Length == 1 && b.Value?.Length == 1)
                {
                    int start = input.AsSpan().IndexOfAny(a.Key[0], b.Key[0]);
                    if (start < 0) return input;
                    return string.Create(input.Length, (input, start, a, b), static (dest, state) =>
                    {
                        state.input.AsSpan(0, state.start).CopyTo(dest);
                        for (int i = state.start; i < dest.Length; i++)
                        {
                            char c = state.input[i];
                            dest[i] = c == state.a.Key[0] ? state.a.Value[0]
                                    : c == state.b.Key[0] ? state.b.Value[0] : c;
                        }
                    });
                }
            }

            replaceWith = replaceWith.OrderByDescending(r => r.Key.Length).ToDictionary(r => r.Key, r => r.Value);

            var regex = new System.Text.RegularExpressions.Regex(String.Join("|", replaceWith.Keys.Select(k => System.Text.RegularExpressions.Regex.Escape(k))));
            return regex.Replace(input, m => replaceWith[m.Value]);
        }
    }
}
