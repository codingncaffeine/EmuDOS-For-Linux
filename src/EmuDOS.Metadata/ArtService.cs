namespace EmuDOS.Metadata;

/// <summary>
/// Fetches and stores box art for a game into its gamebox media folder. ScreenScraper is the
/// primary source; the libretro thumbnail collection and SteamGridDB (when configured) fill in games
/// it doesn't have.
/// </summary>
public sealed class ArtService(
    ScreenScraperClient screenScraper, LibretroThumbnailsClient? libretro = null, SteamGridDbClient? steamGridDb = null)
{
    public const string BoxFrontFileName = "box-front.png";

    /// <summary>The 3D box render, stored alongside the 2D <see cref="BoxFrontFileName"/>.</summary>
    public const string Box3DFileName = "box-3d.png";

    /// <summary>
    /// Fetch a game's box cover and save it as <c>box-front.png</c> in <paramref name="mediaDir"/>.
    /// Returns the saved path, or null if no art was found from any source.
    /// </summary>
    public async Task<string?> FetchBoxFrontAsync(
        string gameName, string mediaDir, CancellationToken cancellationToken = default)
    {
        byte[]? bytes = null;
        HttpRequestException? unreachable = null;
        foreach (var source in new Func<string, CancellationToken, Task<byte[]?>>[]
                 { FromScreenScraperAsync, FromLibretroAsync, FromSteamGridDbAsync })
        {
            try
            {
                bytes = await source(gameName, cancellationToken);
                if (IsUsable(bytes))
                    break;
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                unreachable = new HttpRequestException("The art service took too long to answer.", ex);
            }
            catch (HttpRequestException ex)
            {
                unreachable = ex; // the next source may answer
            }
        }

        if (!IsUsable(bytes) && unreachable is not null)
            throw unreachable; // "couldn't ask" is not "has none"
        if (!IsUsable(bytes))
            return null;

        Directory.CreateDirectory(mediaDir);
        var path = Path.Combine(mediaDir, BoxFrontFileName);
        await File.WriteAllBytesAsync(path, bytes!, cancellationToken);
        return path;
    }

    /// <summary>The searches for the cover picker, one per source, so that each can be shown as soon as it
    /// answers.</summary>
    public IReadOnlyList<Task<IReadOnlyList<CoverChoice>>> SearchCovers(string text, CancellationToken cancellationToken)
    {
        const int perSource = 30;
        var searches = new List<Task<IReadOnlyList<CoverChoice>>>
        {
            Task.Run(() => screenScraper.ListCoversAsync(text, perSource, cancellationToken), cancellationToken),
        };
        if (libretro is not null)
            searches.Add(Task.Run(() => libretro.ListCoversAsync(text, perSource, cancellationToken), cancellationToken));
        if (steamGridDb is not null)
            searches.Add(Task.Run(() => steamGridDb.ListCoversAsync(text, perSource, cancellationToken), cancellationToken));
        return searches;
    }

    /// <summary>Download an image from the cover picker, or null when it can't be had.</summary>
    public Task<byte[]?> DownloadCoverAsync(string url, CancellationToken cancellationToken = default) =>
        screenScraper.DownloadAsync(url, cancellationToken);

    /// <summary>
    /// Fetch a game's 3D box render and save it as <c>box-3d.png</c> in <paramref name="mediaDir"/>.
    /// ScreenScraper-only (no SteamGridDB 3D). Returns the saved path, or null if none was found.
    /// </summary>
    public async Task<string?> FetchBox3DAsync(
        string gameName, string mediaDir, CancellationToken cancellationToken = default)
    {
        var url = await screenScraper.FindBox3DUrlAsync(gameName, cancellationToken);
        var bytes = url is null ? null : await screenScraper.DownloadAsync(url, cancellationToken);
        if (!IsUsable(bytes))
            return null;

        Directory.CreateDirectory(mediaDir);
        var path = Path.Combine(mediaDir, Box3DFileName);
        await File.WriteAllBytesAsync(path, bytes!, cancellationToken);
        return path;
    }

    /// <summary>Fetch descriptive metadata (genre, year, developer, …) from ScreenScraper, or null.</summary>
    public Task<Core.Model.GameMetadata?> FetchMetadataAsync(string gameName, CancellationToken cancellationToken = default)
        => screenScraper.FetchMetadataAsync(gameName, cancellationToken);

    /// <summary>Resolve a lookup term to ScreenScraper's canonical game name (for the manual rename), or null.</summary>
    public Task<string?> ResolveNameAsync(string gameName, CancellationToken cancellationToken = default)
        => screenScraper.ResolveNameAsync(gameName, cancellationToken);

    /// <summary>Fetch a game's gameplay video snap from ScreenScraper and save it to
    /// <paramref name="destPath"/> (an .mp4). Returns true on success. ScreenScraper-only — SteamGridDB
    /// has no video.</summary>
    public async Task<bool> FetchSnapAsync(string gameName, string destPath, CancellationToken cancellationToken = default)
    {
        var url = await screenScraper.FindVideoUrlAsync(gameName, cancellationToken);
        var bytes = url is null ? null : await screenScraper.DownloadAsync(url, cancellationToken);
        if (bytes is not { Length: > 1000 })
            return false;

        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
        await File.WriteAllBytesAsync(destPath, bytes, cancellationToken);
        return true;
    }

    /// <summary>Download the available extras (clear logo, marquee, fanart, screenshot, maps) for a
    /// game into <paramref name="extrasDir"/>, named <c>&lt;type&gt;.&lt;ext&gt;</c>. Returns how many
    /// were saved. ScreenScraper-only.</summary>
    public async Task<int> FetchExtrasAsync(string gameName, string extrasDir, CancellationToken cancellationToken = default)
    {
        var extras = await screenScraper.FindExtrasAsync(gameName, cancellationToken);
        if (extras.Count == 0)
            return 0;

        Directory.CreateDirectory(extrasDir);
        int saved = 0;
        foreach (var (type, url, format) in extras)
        {
            var bytes = await screenScraper.DownloadAsync(url, cancellationToken);
            if (!IsUsable(bytes))
                continue;
            await File.WriteAllBytesAsync(Path.Combine(extrasDir, $"{type}.{format}"), bytes!, cancellationToken);
            saved++;
        }
        return saved;
    }

    private async Task<byte[]?> FromScreenScraperAsync(string gameName, CancellationToken cancellationToken)
    {
        var url = await screenScraper.FindBoxArtUrlAsync(gameName, cancellationToken);
        return url is null ? null : await screenScraper.DownloadAsync(url, cancellationToken);
    }

    private Task<byte[]?> FromLibretroAsync(string gameName, CancellationToken cancellationToken) =>
        libretro?.FetchBoxFrontAsync(gameName, cancellationToken) ?? Task.FromResult<byte[]?>(null);

    private async Task<byte[]?> FromSteamGridDbAsync(string gameName, CancellationToken cancellationToken)
    {
        if (steamGridDb is null)
            return null;
        var url = await steamGridDb.FindBoxArtUrlAsync(gameName, cancellationToken);
        return url is null ? null : await steamGridDb.DownloadAsync(url, cancellationToken);
    }

    private static bool IsUsable(byte[]? bytes) => bytes is { Length: > 1000 };
}
