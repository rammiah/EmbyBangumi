using System.Text.RegularExpressions;

namespace EmbyBangumi;

public static class MetadataText
{
    // Keep spaces between Latin words, but remove indentation inside CJK prose.
    const string Cjk = @"[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}\p{IsCJKSymbolsandPunctuation}\p{IsHalfwidthandFullwidthForms}“”‘’…]";
    static readonly Regex Breaks = new(@"<br\s*/?>|&nbsp;|&#(?:160|xA0);|[\u200B\uFEFF]", RegexOptions.IgnoreCase);
    static readonly Regex Spaces = new(@"\s+");
    static readonly Regex BetweenCjk = new("(?<=" + Cjk + ") (?=" + Cjk + ")");

    public static string Clean(string value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        var line = Spaces.Replace(Breaks.Replace(value, " "), " ").Trim();
        return BetweenCjk.Replace(line, "");
    }
}
