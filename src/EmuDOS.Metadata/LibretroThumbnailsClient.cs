using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace EmuDOS.Metadata;

/// <summary>
/// Box art from the libretro thumbnail collection: free, no account. The collection is a plain folder
/// of images named after the games, so its index is read once and matched here.
/// </summary>
public sealed partial class LibretroThumbnailsClient(HttpClient http)
{
    private const string BoxFolder = "https://thumbnails.libretro.com/DOS/Named_Boxarts/";

    private readonly Lock _gate = new();
    private Task<IReadOnlyList<string>>? _index;

    /// <summary>Download the best-fitting box front, or null when the collection doesn't have the game.</summary>
    public async Task<byte[]?> FetchBoxFrontAsync(string gameName, CancellationToken cancellationToken = default)
    {
        var file = BestMatch(gameName, await IndexAsync().WaitAsync(cancellationToken));
        if (file is null)
            return null;
        using var response = await http.GetAsync(BoxFolder + Uri.EscapeDataString(file), cancellationToken);
        return response.IsSuccessStatusCode ? await response.Content.ReadAsByteArrayAsync(cancellationToken) : null;
    }

    /// <summary>The box fronts whose titles fit a search, best first.</summary>
    public async Task<IReadOnlyList<CoverChoice>> ListCoversAsync(string text, int limit, CancellationToken cancellationToken = default) =>
        Matches(text, await IndexAsync().WaitAsync(cancellationToken))
            .Take(limit)
            .Select(file => (Title: TitleOf(file), Url: BoxFolder + Uri.EscapeDataString(file)))
            .Select(x => new CoverChoice("libretro", x.Title, x.Url, x.Url))
            .ToList();

    /// <summary>The files that fit a search: the same game first, then any title holding all its words.</summary>
    public static IEnumerable<string> Matches(string text, IEnumerable<string> files)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return files
            .Select(file => (File: file, Score: TitleMatcher.Score(text, TitleOf(file))))
            .Where(x => x.Score >= TitleMatcher.Accept
                || (words.Length > 0 && words.All(w => x.File.Contains(w, StringComparison.OrdinalIgnoreCase))))
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.File.Length)
            .Select(x => x.File);
    }

    /// <summary>The file whose name fits the title best, or null when none is the same game.</summary>
    public static string? BestMatch(string gameName, IEnumerable<string> files) => files
        .Select(file => (File: file, Score: TitleMatcher.Score(gameName, TitleOf(file))))
        .Where(x => x.Score >= TitleMatcher.Accept)
        .OrderByDescending(x => x.Score)
        .ThenBy(x => x.File.Length)
        .Select(x => x.File)
        .FirstOrDefault();

    // File names can't hold a colon, so "Title: Subtitle" is stored as "Title_ Subtitle".
    private static string TitleOf(string file) => Path.GetFileNameWithoutExtension(file).Replace("_ ", ": ");

    private Task<IReadOnlyList<string>> IndexAsync()
    {
        lock (_gate)
        {
            if (_index is null || _index.IsFaulted || _index.IsCanceled)
                _index = ReadIndexAsync();
            return _index;
        }
    }

    private async Task<IReadOnlyList<string>> ReadIndexAsync()
    {
        var page = await http.GetStringAsync(BoxFolder);
        return FileLink().Matches(page)
            .Select(m => Uri.UnescapeDataString(WebUtility.HtmlDecode(m.Groups[1].Value)))
            .ToList();
    }

    [GeneratedRegex("href=\"([^\"?/]+\\.png)\"")]
    private static partial Regex FileLink();
}
