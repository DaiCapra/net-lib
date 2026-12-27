using System.Globalization;
using System.Text;

namespace Artmann.Net.Server
{
    // Where a text's characters begin and how many columns they take in a window: an emoji is two chars, and like
    // Chinese or Japanese it is drawn two columns wide.
    internal static class TextColumns
    {
        // First and last of the characters drawn wide. Those below U+2E80 and U+1F300 are the ones that Unicode's
        // EastAsianWidth.txt lists as wide (W).
        private static readonly (int first, int last)[] Wide =
        [
            (0x1100, 0x115F), (0x231A, 0x231B), (0x2329, 0x232A), (0x23E9, 0x23EC), (0x23F0, 0x23F0),
            (0x23F3, 0x23F3), (0x25FD, 0x25FE), (0x2614, 0x2615), (0x2630, 0x2637), (0x2648, 0x2653),
            (0x267F, 0x267F), (0x268A, 0x268F), (0x2693, 0x2693), (0x26A1, 0x26A1), (0x26AA, 0x26AB),
            (0x26BD, 0x26BE), (0x26C4, 0x26C5), (0x26CE, 0x26CE), (0x26D4, 0x26D4), (0x26EA, 0x26EA),
            (0x26F2, 0x26F3), (0x26F5, 0x26F5), (0x26FA, 0x26FA), (0x26FD, 0x26FD), (0x2705, 0x2705),
            (0x270A, 0x270B), (0x2728, 0x2728), (0x274C, 0x274C), (0x274E, 0x274E), (0x2753, 0x2755),
            (0x2757, 0x2757), (0x2795, 0x2797), (0x27B0, 0x27B0), (0x27BF, 0x27BF), (0x2B1B, 0x2B1C),
            (0x2B50, 0x2B50), (0x2B55, 0x2B55), (0x2E80, 0x303E), (0x3041, 0xA4CF), (0xAC00, 0xD7A3),
            (0xF900, 0xFAFF), (0xFE30, 0xFE6F), (0xFF00, 0xFF60), (0xFFE0, 0xFFE6), (0x1F004, 0x1F004),
            (0x1F0CF, 0x1F0CF), (0x1F18E, 0x1F18E), (0x1F191, 0x1F19A), (0x1F200, 0x1F202), (0x1F210, 0x1F23B),
            (0x1F240, 0x1F248), (0x1F250, 0x1F251), (0x1F260, 0x1F265), (0x1F300, 0x1FAFF), (0x20000, 0x3FFFD),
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
