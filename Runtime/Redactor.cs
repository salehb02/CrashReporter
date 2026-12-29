using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace CrashReporting
{
    /// <summary>
    /// Takes personal data out of a text before it leaves the device: phone numbers (also in Persian digits), emails,
    /// access tokens, JSON bodies and the names the game told it to hide.
    /// </summary>
    internal static class Redactor
    {
        private const string Hidden = "***";
        private const int MinHiddenLength = 3;

        // Ends in letters: a graphics driver version can look like "V@0502.0"
        private static readonly Regex Email = new(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)*\.[^\W\d_]{2,}", RegexOptions.CultureInvariant);
        private static readonly Regex Token = new(@"\beyJ[\w-]+(\.[\w-]+)*|(?<=\bBearer\s)\S+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        // Iranian mobile numbers with or without the country code, and any other number in the +… form
        private static readonly Regex Phone = new(
            @"(?<![\w+-])(?:(?:\+|[0۰٠]{2})?[9۹٩][8۸٨][\s-]?|[0۰٠])?[9۹٩]\d{2}[\s-]?\d{3}[\s-]?\d{4}(?![\w-])|\+\d{10,14}(?!\w)",
            RegexOptions.CultureInvariant);

        public static string Redact(string text, IReadOnlyList<string> hiddenTexts)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            text = RemoveJson(text);
            text = Email.Replace(text, Hidden);
            text = Token.Replace(text, Hidden);
            text = Phone.Replace(text, Hidden);

            if (hiddenTexts == null)
                return text;

            foreach (var hidden in hiddenTexts)
            {
                // Shorter ones would hide parts of ordinary words
                if (hidden.Length >= MinHiddenLength)
                    text = Regex.Replace(text, @"(?<!\w)" + Regex.Escape(hidden) + @"(?!\w)", Hidden, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
            }

            return text;
        }

        // {"a":{"b":1}} becomes {...}: request and response bodies can hold anything
        private static string RemoveJson(string text)
        {
            var start = FindJson(text, 0);

            if (start < 0)
                return text;

            var result = new StringBuilder(text.Length);
            var position = 0;

            while (start >= 0)
            {
                result.Append(text, position, start - position).Append("{...}");
                position = FindEnd(text, start);
                start = FindJson(text, position);
            }

            return result.Append(text, position, text.Length - position).ToString();
        }

        private static int FindJson(string text, int from)
        {
            for (var i = text.IndexOf('{', from); i >= 0; i = text.IndexOf('{', i + 1))
            {
                var next = i + 1;

                while (next < text.Length && char.IsWhiteSpace(text[next]))
                    next++;

                if (next < text.Length && (text[next] == '"' || (text[next] == '\\' && next + 1 < text.Length && text[next + 1] == '"')))
                    return i;
            }

            return -1;
        }

        // Past the matching brace, or the end of a text that was cut off
        private static int FindEnd(string text, int start)
        {
            var depth = 0;

            for (var i = start; i < text.Length; i++)
            {
                if (text[i] == '{')
                    depth++;
                else if (text[i] == '}' && --depth == 0)
                    return i + 1;
            }

            return text.Length;
        }
    }
}
