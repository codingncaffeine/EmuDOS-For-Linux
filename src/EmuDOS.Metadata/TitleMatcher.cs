using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace EmuDOS.Metadata;

/// <summary>
/// Decides how well a game title from an art service fits a title in the library. Spelling,
/// punctuation, articles, Roman numerals and dump tags don't matter; sequel numbers do. A title is
/// never matched to a different entry in the same series.
/// </summary>
public static partial class TitleMatcher
{
    /// <summary>The lowest score that counts as the same game.</summary>
    public const double Accept = 0.75;

    private const double SimilarWord = 0.7;

    private static readonly HashSet<string> Ignored = new(StringComparer.Ordinal)
    {
        "the", "a", "an", "of", "and", "in", "dos", "cd", "rom", "cdrom", "enhanced", "version",
        "episode", "ep", "chapter", "part", "volume", "vol",
    };

    // A bundle is not the game it is named after.
    private static readonly HashSet<string> Bundle = new(StringComparer.Ordinal)
    {
        "collection", "compilation", "anthology", "trilogy", "pack",
    };

    private static readonly Dictionary<string, string> Roman = new(StringComparer.Ordinal)
    {
        ["i"] = "1", ["ii"] = "2", ["iii"] = "3", ["iv"] = "4", ["v"] = "5",
        ["vi"] = "6", ["vii"] = "7", ["viii"] = "8", ["ix"] = "9", ["x"] = "10",
    };

    private sealed record Parts(string[] Base, string[] Subtitle, string? Number)
    {
        public string[] All => [.. Base, .. Subtitle];
    }

    /// <summary>How well <paramref name="candidate"/> fits <paramref name="wanted"/>, from 0 to 1.</summary>
    public static double Score(string wanted, string candidate)
    {
        var w = Split(wanted);
        var c = Split(candidate);
        if (w.All.Length == 0 || c.All.Length == 0)
            return 0;

        double full = Similarity(w.All, c.All);
        double bases = Similarity(w.Base, c.Base);
        double subtitles = w.Subtitle.Length > 0 && c.Subtitle.Length > 0 ? Similarity(w.Subtitle, c.Subtitle) : 0;

        // The first game in a series is often listed without its number.
        bool sameNumber = w.Number == c.Number || (w.Number ?? "1") == (c.Number ?? "1");
        if (!sameNumber)
        {
            // One side may leave the number out when the subtitle already says which entry it is.
            bool subtitleSettlesIt = (w.Number is null || c.Number is null)
                && (subtitles >= 0.85 || (c.Subtitle.Length > 0 && full >= 0.95));
            return subtitleSettlesIt ? 0.9 * Math.Max(full, bases) : 0;
        }

        double score = full;
        if (w.Subtitle.Length == 0 || c.Subtitle.Length == 0)
        {
            // One side has no subtitle, so the main titles decide, unless the wanted title holds words
            // the candidate lacks while the candidate's subtitle says something else.
            bool saysSomethingElse = c.Subtitle.Length > 0 && w.All.Any(word => !c.All.Any(other => Likeness(word, other) > 0));
            if (!saysSomethingElse)
                score = Math.Max(score, 0.95 * bases);
        }
        else if (subtitles < 0.5)
        {
            // Two different subtitles are two different games, unless they carry the same number.
            score = w.Number is not null && w.Number == c.Number ? Math.Max(score, 0.85 * bases) : 0;
        }

        if (w.All.Any(Bundle.Contains) != c.All.Any(Bundle.Contains))
            score *= 0.8;
        // "3D" or "2000" in only one of the titles is a different game too, though a weaker sign.
        if (HasDigits(w.All) != HasDigits(c.All))
            score *= 0.8;
        return score;
    }

    /// <summary>The entry number a title carries ("Quest III" is 3), or null.</summary>
    public static int? EntryNumberOf(string title) => Split(title).Number is { } n ? int.Parse(n, CultureInfo.InvariantCulture) : null;

    /// <summary>Whether two titles belong to the same series, whatever their entry.</summary>
    public static bool SameSeries(string a, string b) => Similarity(Split(a).Base, Split(b).Base) >= 0.9;

    /// <summary>What to search for, most specific first: services find little when a title holds dump
    /// tags, a differently written number or a missing apostrophe, so the later terms ask for the
    /// whole series and <see cref="Score"/> picks the entry.</summary>
    public static IReadOnlyList<string> SearchTerms(string title)
    {
        var clean = Clean(title);
        var main = LeadingArticle().Replace(BeforeSubtitle(clean), "");
        var series = Spaces().Replace(NumberWord().Replace(EntryNumber().Replace(main, " "), " "), " ").Trim();

        var terms = new List<string>();
        void Add(string term)
        {
            term = term.Trim(' ', '-', ':', ',', '.');
            if (term.Length >= 3 && !terms.Contains(term, StringComparer.OrdinalIgnoreCase))
                terms.Add(term);
        }

        Add(series);
        Add(Possessive().Replace(series, "$1's"));
        Add(main);
        Add(clean);
        Add(Plurals().Replace(series, "")); // the services match whole words: "Tunnels" finds no "Tunnel"
        // Last resort for misspelled names: the longest word that may be spelled right.
        foreach (var word in Words().Matches(series).Select(m => m.Value)
                     .Where(x => x.Length >= 4 && !Ignored.Contains(x.ToLowerInvariant()))
                     .OrderByDescending(x => x.Length).Take(2))
        {
            Add(word);
            Add(Plurals().Replace(word, ""));
        }
        return terms;
    }

    private static string Clean(string title)
    {
        var s = title.Replace('_', ' ').Replace('’', '\'');
        for (int i = 0; i < 3; i++)
            s = Brackets().Replace(s, " ");
        s = s.Replace("[", " ").Replace("]", " ").Replace("(", " ").Replace(")", " ");
        s = VersionTag().Replace(s, " ");
        s = s.Replace(" 1/2", "½"); // "Quest 4 1/2" is not "Quest 4"
        s = LetterThenDigit().Replace(s, "$1 $2"); // "Quest2"
        return Spaces().Replace(s, " ").Trim(' ', '-', ':', ',');
    }

    private static string BeforeSubtitle(string s) =>
        Separator().Match(s) is { Success: true, Index: > 1 } m ? s[..m.Index] : s;

    private static Parts Split(string title)
    {
        var clean = Clean(title);
        var main = BeforeSubtitle(clean);
        var mainWords = Tokens(main);
        var subWords = Tokens(clean[main.Length..]);

        // The entry number stands in the main title or opens the subtitle ("Quest: Episode 2: Moon"). One
        // further on belongs to the subtitle ("Racer: Off-Road 2" is not "Racer 2").
        var number = mainWords.FirstOrDefault(IsEntryNumber) ?? subWords.Take(1).FirstOrDefault(IsEntryNumber);
        return new Parts(
            mainWords.Where(t => !IsEntryNumber(t)).ToArray(),
            subWords.Where((t, i) => i > 0 || !IsEntryNumber(t)).ToArray(),
            number);
    }

    private static List<string> Tokens(string text)
    {
        var s = Possessives().Replace(text.ToLowerInvariant(), "s").Replace("&", " and ");
        s = DashedDimension().Replace(s, "$1d"); // "3-D"
        s = new string(s.Normalize(NormalizationForm.FormD)
            .Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark).ToArray());
        return Words().Matches(s).Select(m => m.Value)
            .Select(t => Roman.GetValueOrDefault(t, t))
            .Where(t => !Ignored.Contains(t))
            .ToList();
    }

    private static bool IsEntryNumber(string token) => token.Length <= 2 && token.All(char.IsAsciiDigit);

    private static bool HasDigits(string[] words) => words.Any(t => t.Any(char.IsAsciiDigit));

    // Shared words relative to all words, or the likeness of the letters when words are run together
    // ("Star Pilot" and "StarPilot").
    private static double Similarity(string[] a, string[] b)
    {
        if (a.Length == 0 || b.Length == 0)
            return 0;
        double shared = 2.0 * Matched(a, b) / (a.Length + b.Length);
        return string.Concat(a) == string.Concat(b) ? 1 : shared;
    }

    // Each word pairs with its likest free partner; a misspelled pair counts for less than an equal one.
    private static double Matched(string[] a, string[] b)
    {
        var free = b.ToList();
        double matched = 0;
        foreach (var word in a)
        {
            var best = free.OrderByDescending(other => Likeness(word, other)).FirstOrDefault();
            if (best is null || Likeness(word, best) == 0)
                continue;
            free.Remove(best);
            matched += Likeness(word, best);
        }
        return matched;
    }

    // 1 for the same word, less for a likely misspelling (long enough, same first letter, nearly the
    // same letters), 0 for a different word.
    private static double Likeness(string a, string b)
    {
        if (a == b || (Bundle.Contains(a) && Bundle.Contains(b)))
            return 1;
        if (a.Length >= 4 && b.Length >= 4 && (a + "s" == b || b + "s" == a))
            return 0.95;
        if (Math.Min(a.Length, b.Length) < 5 || a[0] != b[0] || a.Any(char.IsAsciiDigit) || b.Any(char.IsAsciiDigit))
            return 0;
        double alike = 1.0 - ((double)Distance(a, b) / Math.Max(a.Length, b.Length));
        return alike >= SimilarWord ? alike : 0;
    }

    private static int Distance(string a, string b)
    {
        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            var current = new int[b.Length + 1];
            current[0] = i;
            for (int j = 1; j <= b.Length; j++)
                current[j] = Math.Min(Math.Min(previous[j], current[j - 1]) + 1,
                    previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            previous = current;
        }
        return previous[b.Length];
    }

    [GeneratedRegex(@"\([^()]*\)|\[[^\[\]]*\]")]
    private static partial Regex Brackets();

    // "v1.31", "vB2.3", "1.021"; a short number such as "3.0" is part of the name.
    [GeneratedRegex(@"\bv[a-z]?\d[\w.]*|\b\d+\.\d{2,}\b", RegexOptions.IgnoreCase)]
    private static partial Regex VersionTag();

    [GeneratedRegex(@"([A-Za-z]{2})(\d)")]
    private static partial Regex LetterThenDigit();

    // ": ", " - " or "Title- Subtitle"; a hyphen inside a word is part of the name.
    [GeneratedRegex(@"\s*:\s*|\s+[-–]\s+|[-–]\s+")]
    private static partial Regex Separator();

    [GeneratedRegex(@"['`]s\b")]
    private static partial Regex Possessives();

    [GeneratedRegex(@"\b(\d)-d\b")]
    private static partial Regex DashedDimension();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Words();

    [GeneratedRegex(@"(?<=\w{4})s\b")]
    private static partial Regex Plurals();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^(the|a|an)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingArticle();

    [GeneratedRegex(@"^(\w+)s\b")]
    private static partial Regex Possessive();

    [GeneratedRegex(@"\b(episode|ep|chapter|part|volume|vol|pack)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NumberWord();

    // A number after the first word and everything behind it: "Quest 6 Heir" -> "Quest".
    [GeneratedRegex(@"(?<=\w\s)(\d{1,2}|viii|vii|vi|iv|ix|iii|ii|v|x|i)\b(?![-.]).*$", RegexOptions.IgnoreCase)]
    private static partial Regex EntryNumber();
}
