using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace RssFeed;

/// <summary>
/// Decides whether an article mentions a muted phrase. Matching is by whole word, and forgiving
/// about the ways headlines vary: "GTA 6" also catches "GTA6", "GTA-6", "GTA VI" and "GTA 6's".
/// </summary>
public static partial class MuteMatcher
{
    private static readonly Dictionary<string, string> Roman = new()
    {
        ["ii"] = "2", ["iii"] = "3", ["iv"] = "4", ["vi"] = "6", ["vii"] = "7", ["viii"] = "8", ["ix"] = "9",
        ["xi"] = "11", ["xii"] = "12", ["xiii"] = "13", ["xiv"] = "14", ["xv"] = "15", ["xvi"] = "16",
    };

    public static bool Matches(Mute mute, Article article) =>
        Contains(article.TitleTokens, mute.Tokens) ||
        (!mute.HeadlineOnly && article.OtherTokens.Any(t => Contains(t, mute.Tokens)));

    public static bool Contains(string[] text, string[] phrase)
    {
        if (phrase.Length == 0) return false;
        for (var start = 0; start + phrase.Length <= text.Length; start++)
        {
            var i = 0;
            while (i < phrase.Length && Same(text[start + i], phrase[i], i > 0)) i++;
            if (i == phrase.Length) return true;
        }
        return false;
    }

    private static bool Same(string a, string b, bool afterFirst)
    {
        if (a == b) return true;
        // Plurals and possessives: Rockstar / Rockstar's / Rockstars.
        if (a.Length >= 3 && b.Length >= 3 && (a == b + "s" || b == a + "s")) return true;
        // I, V and X are ordinary letters on their own, so only read them as numbers inside a phrase.
        return afterFirst && Single(a) == Single(b);
    }

    private static string Single(string token) => token switch { "i" => "1", "v" => "5", "x" => "10", _ => token };

    public static string[] Tokenize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];

        // Drop possessives first, so "GTA VI's" reads as "GTA VI".
        text = Possessive().Replace(text, "");
        var clean = new StringBuilder(text.Length);
        foreach (var c in text.Replace("™", "").Replace("®", "").Replace("©", "").Normalize(NormalizationForm.FormKD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && c is not ('\'' or '’' or '‘' or 'ʼ' or '\u00AD' or '\u200B'))
                clean.Append(char.ToLowerInvariant(c));

        var tokens = new List<string>();
        var word = new StringBuilder();
        void Flush()
        {
            if (word.Length == 0) return;
            var w = word.ToString();
            tokens.Add(char.IsDigit(w[0]) ? (w.TrimStart('0') is { Length: > 0 } n ? n : "0") : Roman.GetValueOrDefault(w, w));
            word.Clear();
        }

        foreach (var c in clean.ToString().Normalize(NormalizationForm.FormKC))
        {
            if (!char.IsLetterOrDigit(c)) { Flush(); continue; }
            // Chinese and Japanese have no spaces, so each character stands alone.
            if (c is >= '\u3040' and <= '\u30FF' or >= '\u3400' and <= '\u9FFF') { Flush(); tokens.Add(c.ToString()); continue; }
            if (word.Length > 0 && char.IsDigit(word[^1]) != char.IsDigit(c)) Flush();
            word.Append(c);
        }
        Flush();
        return [.. tokens];
    }

    /// <summary>The longest part of the URL path, which often names the game when the headline is coy.</summary>
    public static string Slug(string? link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var uri)
            ? Uri.UnescapeDataString(uri.AbsolutePath).Split('/').MaxBy(s => s.Length) ?? ""
            : "";

    [GeneratedRegex(@"(?<=\w)['’ʼ]s\b", RegexOptions.IgnoreCase)] private static partial Regex Possessive();
}
