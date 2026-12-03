// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 文字"倒置"（180°  旋转）转换：用于趣味彩蛋显示模式。转换会反转字符顺序并将每个可识别字形映射到其旋转后的  Unicode 
// 等价字符，未识别字符保持原样，同时保护格式化标记（占位符、格式说明符、URL、换行）使其在输出中仍可用。
//
// Transforms  text  into  "upside-down"  (180°-rotated)  text,  for  a 
// playful  easter-egg  display  mode.  The  transformation  reverses  the 
// character  order  and  maps  each  recognizable  glyph  to  its  rotated 
// Unicode  equivalent;  unrecognized  characters  are  kept  as-is,  while 
// formatting  tokens  (placeholders,  format  specifiers,  URLs,  line 
// breaks)  are  protected  so  they  remain  functional  in  the  output.
// ============================================================================

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CMCLauncher;

/// <summary>
/// Transforms text into "upside-down" (180°-rotated) text, e.g. for a
/// playful easter-egg display mode.
/// <para>
/// The transformation reverses the character order and maps each
/// recognizable glyph (letters, digits, punctuation) to its rotated
/// Unicode equivalent. Unrecognized characters are kept as-is.
/// Formatting tokens (mustache placeholders, format specifiers, URLs,
/// and line breaks) are protected so they remain functional in the
/// translated output.
/// </para>
/// </summary>
internal static class UpsideDownEnglish
{
    /// <summary>
    /// Source glyphs in upright form, in the same order as
    /// <see cref="Rotated"/>. Index <c>i</c> in this string maps to
    /// index <c>i</c> in <see cref="Rotated"/>.
    /// </summary>
    const string Upright = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789!?.,;()[]<>_";
    /// <summary>
    /// The 180°-rotated Unicode equivalents of <see cref="Upright"/>,
    /// positionally aligned with it.
    /// </summary>
    const string Rotated = "ɐqɔpǝɟƃɥᴉɾʞlɯuodbɹsʇnʌʍxʎz∀𐐒ƆᗡƎℲ⅁HIſꓘ˥WNOԀΌᴚS⊥∩ΛMX⅄Z0ƖᄅƐㄣϛ9ㄥ86¡¿˙'؛)(][><‾";
    /// <summary>
    /// <see cref="Rotated"/> pre-parsed into <see cref="Rune"/>s so that
    /// supplementary-plane glyphs (e.g. 𐐒) are handled as single units.
    /// </summary>
    static readonly Rune[] RotatedGlyphs = Rotated.EnumerateRunes().ToArray();

    // Keep formatting tokens, links, and line breaks usable in the translated text.
    /// <summary>
    /// Matches tokens that must not be rotated:
    /// <list type="bullet">
    /// <item>Mustache delimiters <c>{{</c> / <c>}}</c></item>
    /// <item>Format placeholders like <c>{0}</c>, <c>{1,20}</c>, <c>{0:format}</c></item>
    /// <item>URLs (<c>http://</c> / <c>https://</c>)</item>
    /// <item><c>string.Format</c> specifiers (<c>%s</c>, <c>%d</c>, <c>%1$s</c>, <c>%%</c>)</item>
    /// <item>Line breaks (<c>\r\n</c>, <c>\r</c>, <c>\n</c>)</item>
    /// </list>
    /// The 100 ms match timeout guards against pathological inputs.
    /// </summary>
    static readonly Regex ProtectedTokens = new(
        @"(\{\{|\}\}|\{\d+(?:,\s*-?\d+)?(?::[^{}]*)?\}|https?://[^\s<>()]+|%(?:\d+\$)?[sdf%]|\r\n|[\r\n])",
        RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(100)
    );

    /// <summary>
    /// Transforms the given text into its upside-down (180°-rotated) form.
    /// </summary>
    /// <param name="text">The text to transform. May contain formatting
    /// tokens and URLs, which are preserved verbatim.</param>
    /// <returns>The rotated text. Leading/trailing whitespace of each
    /// segment is preserved; combining characters stay attached to their
    /// base character.</returns>
    public static string Transform(string text)
    {
        // Split into alternating [text, protected-token, text, ...] parts.
        // Even indices are plain text to rotate; odd indices are protected.
        var parts = ProtectedTokens.Split(text);
        for (var i = 0; i < parts.Length; i += 2)
        {
            var part = parts[i];
            // Locate the first non-whitespace character (leading whitespace is kept as-is).
            var start = part.Length - part.TrimStart().Length;
            if (start == part.Length)
                continue; // whitespace-only segment: nothing to rotate
            // Locate the end of the meaningful content (trailing whitespace is kept as-is).
            var end = part.TrimEnd().Length;
            // Parse combining-character boundaries so that diacritics stay
            // attached to their base character when the order is reversed.
            var elements = StringInfo.ParseCombiningCharacters(part[start..end]);
            var result = new StringBuilder(part.Length).Append(part.AsSpan(0, start));
            // Walk the elements in reverse (rotation = reverse + per-glyph map).
            for (var j = elements.Length - 1; j >= 0; j--)
            {
                var offset = start + elements[j];
                var next = j + 1 < elements.Length ? start + elements[j + 1] : end;
                // Try to map the base character to its rotated glyph.
                var glyph = Upright.IndexOf(part[offset]);
                if (glyph >= 0)
                {
                    result.Append(RotatedGlyphs[glyph].ToString());
                    offset++;
                }
                // Append any combining characters / unmapped characters that
                // follow the base character, unchanged.
                result.Append(part.AsSpan(offset, next - offset));
            }
            parts[i] = result.Append(part.AsSpan(end)).ToString();
        }
        return string.Concat(parts);
    }
}