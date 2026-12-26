using System.Globalization;
using System.Text;

namespace Artmann.Net.Server
{
    // Where a text's characters begin and how many columns they take in a window: an emoji is two chars, and like
    // Chinese or Japanese it is drawn two columns wide.
    internal static class TextColumns
    {
        // First and last of the characters drawn wide.
        private static readonly (int first, int last)[] Wide =
        [
            (0x1100, 0x115F), (0x2E80, 0x303E), (0x3041, 0xA4CF), (0xAC00, 0xD7A3), (0xF900, 0xFAFF),
            (0xFE30, 0xFE6F), (0xFF00, 0xFF60), (0xFFE0, 0xFFE6), (0x1F300, 0x1FAFF), (0x20000, 0x3FFFD),
        ];

        public static int Of(string text)
        {
            var columns = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                columns += Of(rune);
            }

            return columns;
        }

        // Where the character before the index starts.
        public static int Before(string text, int index)
        {
            var isPair = index > 1 && char.IsSurrogatePair(text[index - 2], text[index - 1]);
            return Math.Max(0, index - (isPair ? 2 : 1));
        }

        // Where the character at the index ends.
        public static int After(string text, int index)
        {
            var isPair = index + 1 < text.Length && char.IsSurrogatePair(text[index], text[index + 1]);
            return Math.Min(text.Length, index + (isPair ? 2 : 1));
        }

        private static int Of(Rune rune)
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
            {
                return 0;
            }

            return Wide.Any(range => rune.Value >= range.first && rune.Value <= range.last) ? 2 : 1;
        }
    }
}
