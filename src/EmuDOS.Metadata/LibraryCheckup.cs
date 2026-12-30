using System.Text.RegularExpressions;
using EmuDOS.Core.Import;

namespace EmuDOS.Metadata;

public enum CheckupKind
{
    /// <summary>The title names another game in the series, or still carries leftovers of a file name.</summary>
    WrongTitle,

    /// <summary>Two or more games have the same title.</summary>
    SameTitle,

    /// <summary>The game holds only its installer so far.</summary>
    NotInstalled,

    /// <summary>There is nothing in it that could be started.</summary>
    NotAGame,
}

/// <summary>What the checkup looks at for one game. <paramref name="Files"/> are paths inside its content folder.</summary>
public sealed record CheckupGame(
    long Id, string Title, string FolderName, IReadOnlyList<string> Files,
    bool HasInstalledProgram = false, bool ProgramIsKnown = false);

/// <summary>Something worth a look. <paramref name="Suggestion"/> is the better title, when there is one;
/// games listed for sharing a title have the same <paramref name="Group"/>.</summary>
public sealed record CheckupFinding(
    CheckupKind Kind, long GameId, string Title, string FolderName, string? Suggestion = null, string? Group = null);

/// <summary>Finds the entries in a library that need the user's attention. It only reports; nothing is changed.</summary>
public static partial class LibraryCheckup
{
    private static readonly HashSet<string> Programs = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".com", ".bat" };

    // Everything the emulator can start or mount without a program next to it.
    private static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase)
    {
        ".iso", ".cue", ".bin", ".img", ".ima", ".chd", ".vhd", ".mdf", ".ccd", ".jrc", ".tc", ".m3u", ".m3u8",
        ".conf", ".zip", ".dosz",
    };

    public static IReadOnlyList<CheckupFinding> Run(IReadOnlyCollection<CheckupGame> games)
    {
        var findings = new List<CheckupFinding>();
        var titles = new Dictionary<long, string>();
        foreach (var game in games)
        {
            var better = BetterTitle(game);
            titles[game.Id] = better ?? game.Title;
            if (better is not null)
                findings.Add(Finding(CheckupKind.WrongTitle, game, better));
        }

        // Compared by the titles they should have: a sequel under its predecessor's name isn't a second copy.
        // Two records of one folder aren't copies either, and removing one would delete the only files.
        foreach (var copies in games.DistinctBy(g => g.FolderName).GroupBy(g => Key(titles[g.Id])).Where(g => g.Key.Length > 0 && g.Count() > 1))
            findings.AddRange(copies.OrderBy(g => g.FolderName, StringComparer.OrdinalIgnoreCase)
                .Select(g => Finding(CheckupKind.SameTitle, g) with { Group = copies.Key }));

        foreach (var game in games)
        {
            var programs = game.Files.Where(f => Programs.Contains(Path.GetExtension(f))).ToList();
            bool hasImage = game.Files.Any(f => Images.Contains(Path.GetExtension(f)));
            if (programs.Count == 0 && !hasImage && !game.HasInstalledProgram)
                findings.Add(Finding(CheckupKind.NotAGame, game));
            else if (!hasImage && !game.HasInstalledProgram && !game.ProgramIsKnown
                     && ExecutableGuesser.Guess(programs, game.Title).Classification == ImportClassification.NeedsInstall)
                findings.Add(Finding(CheckupKind.NotInstalled, game));
        }
        return findings.OrderBy(f => f.Kind).ToList(); // stable, so copies of one game stay together
    }

    /// <summary>The title the game should have, or null when its own is fine.</summary>
    private static string? BetterTitle(CheckupGame game)
    {
        // The folder keeps the name the game was imported under, so it still knows the entry number when
        // a lookup has renamed the game to another one in the series.
        var folder = Tidy(TitleCleaner.Clean(game.FolderName));
        if (TitleMatcher.EntryNumberOf(folder) is { } number and > 1
            && (TitleMatcher.EntryNumberOf(game.Title) ?? 1) != number
            && TitleMatcher.SameSeries(folder, game.Title))
            return folder;

        var tidy = Tidy(game.Title);
        return tidy.Length > 0 && tidy != game.Title && Leftovers().IsMatch(game.Title) ? tidy : null;
    }

    private static string Tidy(string title)
    {
        var text = Version().Replace(title, "");
        text = text.Contains('[') ? text : text.Replace("]", "");
        text = Tag().Replace(text, "");
        text = HungHyphen().Replace(text, ": ");
        return Spaces().Replace(text, " ").Trim().TrimEnd(',', '-').Trim();
    }

    private static string Key(string title) =>
        string.Concat(title.ToLowerInvariant().Where(char.IsLetterOrDigit));

    private static CheckupFinding Finding(CheckupKind kind, CheckupGame game, string? suggestion = null) =>
        new(kind, game.Id, game.Title, game.FolderName, suggestion);

    [GeneratedRegex(@"\s+,|\s\]|\]$|\s+v\d+(\.\d+)+\w?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Leftovers();

    [GeneratedRegex(@"\s+v\d+(\.\d+)+\w?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Version();

    [GeneratedRegex(@"\s*,\s*Compilation\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Tag();

    [GeneratedRegex(@"(?<=\w)-\s+")]
    private static partial Regex HungHyphen();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
