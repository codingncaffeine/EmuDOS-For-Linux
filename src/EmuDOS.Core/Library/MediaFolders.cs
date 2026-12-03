namespace EmuDOS.Core.Library;

/// <summary>
/// Where in-game captures (screenshots, videos) are saved and found. A folder the user chose in
/// Preferences wins; otherwise each capture goes to the game's own gamebox <c>media/</c> folder.
/// The old global default folder (<c>AppPaths.ScreenshotsDir</c>/<c>VideosDir</c>) counts as "not
/// chosen": Preferences writes it back verbatim when the user never changed the field.
/// Captures are named "<c>{FileStem(title)} {yyyy-MM-dd HH-mm-ss}.ext</c>", which is how a shared
/// folder's files are matched back to their game.
/// </summary>
public static class MediaFolders
{
    /// <summary>The folder a new capture is written to.</summary>
    public static string ForCapture(string? chosenFolder, string appDefaultFolder, string gameboxFolder) =>
        IsChosen(chosenFolder, appDefaultFolder) ? Expand(chosenFolder!) : gameboxFolder;

    /// <summary>True when the user picked a folder of their own.</summary>
    public static bool IsChosen(string? chosenFolder, string appDefaultFolder)
    {
        if (string.IsNullOrWhiteSpace(chosenFolder))
            return false;
        return !string.Equals(Normalize(Expand(chosenFolder)), Normalize(appDefaultFolder), StringComparison.Ordinal);
    }

    /// <summary>A game's captures: everything in its gamebox folder, plus the files in the chosen
    /// folder (when there is one) whose name starts with the game's file stem. Newest first.</summary>
    public static IReadOnlyList<string> ListForGame(string? chosenFolder, string appDefaultFolder,
                                                    string gameboxFolder, string title, string extension)
    {
        var files = new List<string>();
        if (Directory.Exists(gameboxFolder))
            files.AddRange(Directory.EnumerateFiles(gameboxFolder, "*" + extension));
        if (IsChosen(chosenFolder, appDefaultFolder))
        {
            var dir = Expand(chosenFolder!);
            var prefix = FileStem(title) + " ";
            if (Directory.Exists(dir))
                files.AddRange(Directory.EnumerateFiles(dir, "*" + extension)
                    .Where(f => Path.GetFileName(f).StartsWith(prefix, StringComparison.Ordinal)));
        }
        return files.Distinct(StringComparer.Ordinal)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ToList();
    }

    /// <summary>The title with characters the file system rejects replaced by '_'.</summary>
    public static string FileStem(string title) =>
        string.Concat(title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();

    /// <summary>A capture file name for <paramref name="title"/> at <paramref name="when"/>.</summary>
    public static string FileName(string title, DateTime when, string extension) =>
        $"{FileStem(title)} {when:yyyy-MM-dd HH-mm-ss}{extension}";

    // "~" and "~/x" are the home folder; a typed path may carry them even though Browse never does.
    private static string Expand(string path)
    {
        path = path.Trim();
        if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal))
            path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..];
        return path;
    }

    private static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
