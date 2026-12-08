using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace YoloStudio.Data;

internal static class ProjectDirectoryName
{
    private const int MaxLength = 64;
    private static readonly Lazy<Dictionary<int, string>> Mandarin = new(LoadMandarin);
    private static readonly HashSet<string> ReservedNames = new(StringComparer.Ordinal)
    {
        "aux", "con", "nul", "prn", "com0", "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt0", "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9"
    };

    internal static string FromDisplayName(string name)
    {
        var result = new StringBuilder(MaxLength);
        bool separate = false;
        foreach (Rune rune in name.Normalize(NormalizationForm.FormKD).EnumerateRunes())
        {
            if (rune.IsAscii && char.IsAsciiLetterOrDigit((char)rune.Value))
            {
                if (!Append(result, char.ToLowerInvariant((char)rune.Value).ToString(), separate)) break;
                separate = false;
                continue;
            }

            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark)
                continue;

            // shortcut: Unihan supplies per-character readings. Use phrase data if context-specific readings are needed.
            if (category == UnicodeCategory.OtherLetter && Mandarin.Value.TryGetValue(rune.Value, out string? reading) &&
                !Append(result, reading, separate: true))
                break;
            separate = true;
        }

        string slug = result.Length == 0 ? "project" : result.ToString();
        return ReservedNames.Contains(slug) ? $"project-{slug}" : slug;
    }

    internal static string WithSuffix(string slug, int number)
    {
        if (number == 1) return slug;
        string suffix = "-" + number.ToString(CultureInfo.InvariantCulture);
        return slug[..Math.Min(slug.Length, MaxLength - suffix.Length)].TrimEnd('-') + suffix;
    }

    private static bool Append(StringBuilder result, string text, bool separate)
    {
        bool needsDash = separate && result.Length > 0;
        if (result.Length + text.Length + (needsDash ? 1 : 0) > MaxLength) return false;
        if (needsDash) result.Append('-');
        result.Append(text);
        return true;
    }

    private static Dictionary<int, string> LoadMandarin()
    {
        const string resourceName = "YoloStudio.Data.MandarinPinyin.txt.gz";
        using var resource = typeof(ProjectDirectoryName).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException("Missing Mandarin Pinyin data.");
        using var decompressed = new GZipStream(resource, CompressionMode.Decompress);
        using var reader = new StreamReader(decompressed, Encoding.ASCII);
        var readings = new Dictionary<int, string>();
        while (reader.ReadLine() is { } line)
        {
            int separator = line.IndexOf(' ');
            int code = int.Parse(line.AsSpan(0, separator), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            readings.Add(code, line[(separator + 1)..]);
        }
        return readings;
    }
}
