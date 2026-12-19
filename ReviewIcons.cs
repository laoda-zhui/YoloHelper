using System.Windows.Media;

namespace YoloStudio;

internal static class ReviewIcons
{
    // Segoe MDL2 Assets on Windows 10 can lack the "ignore" glyph.
    internal static string Ignore { get; } = new Typeface("Segoe MDL2 Assets").TryGetGlyphTypeface(out var font)
        && font.CharacterToGlyphMap.ContainsKey(0xED1A) ? "\uED1A" : "\uE711";
}
