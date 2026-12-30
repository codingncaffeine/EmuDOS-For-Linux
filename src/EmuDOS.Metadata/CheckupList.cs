using System.Collections.ObjectModel;
using EmuDOS.Core.Engine.DosBoxPure;
using EmuDOS.Core.Import;
using EmuDOS.Core.Library;

namespace EmuDOS.Metadata;

/// <summary>One line of the checkup window, with the button that deals with it.</summary>
public sealed record CheckupRow(CheckupFinding Finding, string Detail, string Action)
{
    public string Title => Finding.Title;
}

/// <summary>The lines about one kind of problem.</summary>
public sealed record CheckupSection(CheckupKind Kind, string Heading, string Explanation, ObservableCollection<CheckupRow> Rows);

/// <summary>What the checkup window shows. It reads the library once; <see cref="Done"/> takes a line off the list.</summary>
public sealed class CheckupList(IEnumerable<CheckupSection> sections)
{
    public ObservableCollection<CheckupSection> Sections { get; } = new(sections);

    /// <summary>Reads every game's content folder, so call it off the UI thread.</summary>
    public static CheckupList Read(IEnumerable<LibraryGame> library, GameboxStore store)
    {
        var games = library.ToDictionary(g => g.Id);
        var sizes = new Dictionary<long, long>();
        var looked = games.Values.Select(g => Look(g, store, sizes)).ToList();
        return new CheckupList(LibraryCheckup.Run(looked)
            .GroupBy(f => f.Kind)
            .Select(group =>
            {
                var (heading, explanation, action) = Texts(group.Key);
                return new CheckupSection(group.Key, heading, explanation, new(group.Select(f =>
                    new CheckupRow(f, Detail(f, games[f.GameId], sizes[f.GameId]), action))));
            }));
    }

    public void Done(CheckupRow row)
    {
        foreach (var section in Sections.ToList())
        {
            // A game that is gone needs nothing else; a renamed or started one may still be listed for another reason.
            bool removed = row.Finding.Kind is CheckupKind.SameTitle or CheckupKind.NotAGame;
            foreach (var other in section.Rows.Where(r => ReferenceEquals(r, row)
                         || (removed && r.Finding.GameId == row.Finding.GameId)).ToList())
                section.Rows.Remove(other);

            // The last copy left is no longer a duplicate.
            if (section.Kind == CheckupKind.SameTitle && row.Finding.Kind == CheckupKind.SameTitle
                && section.Rows.Where(r => r.Finding.Group == row.Finding.Group).ToList() is [var last])
                section.Rows.Remove(last);

            if (section.Rows.Count == 0)
                Sections.Remove(section);
        }
    }

    private static CheckupGame Look(LibraryGame game, GameboxStore store, Dictionary<long, long> sizes)
    {
        var content = new DirectoryInfo(Path.Combine(game.GameboxPath, "content"));
        var files = new List<string>();
        long size = 0;
        try
        {
            if (content.Exists)
                foreach (var file in content.EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    files.Add(Path.GetRelativePath(content.FullName, file.FullName).Replace('/', '\\'));
                    size += file.Length;
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // judged by what could be read
        }
        sizes[game.Id] = size;

        var state = store.ReadState(game.GameboxPath);
        string?[] known = [state.ExecutableIsUserChoice ? state.LastExecutable : null, state.LearnedExecutable, state.LastRunProgram];
        return new CheckupGame(game.Id, game.Title, Path.GetFileName(Path.TrimEndingDirectorySeparator(game.GameboxPath)), files,
            HasInstalledProgram: PureSave.ListInstalledExecutables(Path.Combine(game.GameboxPath, "saves")).Count > 0,
            ProgramIsKnown: known.Any(p => !string.IsNullOrWhiteSpace(p) && !DosExecutables.IsSetupLike(p)));
    }

    private static (string Heading, string Explanation, string Action) Texts(CheckupKind kind) => kind switch
    {
        CheckupKind.WrongTitle => ("Titles to correct",
            "These titles don't match the game they were imported from, or they contain leftovers from a file name. Renaming also looks for a matching cover.",
            "Rename"),
        CheckupKind.SameTitle => ("Games with the same title",
            "These may be copies or different versions of one game. Removing one also deletes its files and saves.",
            "Remove…"),
        CheckupKind.NotInstalled => ("Not installed yet",
            "These games contain only their installer. Start one and complete its setup, and EmuDOS will remember the installed game.",
            "Start"),
        _ => ("Nothing to play",
            "These entries contain no program or disc image that EmuDOS could start.",
            "Remove…"),
    };

    private static string Detail(CheckupFinding finding, LibraryGame game, long size) => finding.Kind switch
    {
        CheckupKind.WrongTitle => $"Rename to “{finding.Suggestion}”",
        CheckupKind.SameTitle => $"Imported as “{finding.FolderName}” · {SizeText(size)} · {PlayedText(game)}",
        _ => $"Imported as “{finding.FolderName}” · {SizeText(size)}",
    };

    private static string SizeText(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        _ => $"{Math.Max(1, bytes >> 10)} KB",
    };

    private static string PlayedText(LibraryGame game) =>
        game.PlayCount == 0 && game.LastPlayed is null ? "never played"
        : game.LastPlayed is { } when ? $"last played {when.ToLocalTime():d}"
        : "played before";
}
