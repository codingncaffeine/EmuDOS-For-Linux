using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EmuDOS.Core.Model;
using EmuDOS.Services;

namespace EmuDOS.ViewModels;

/// <summary>The library: the imported games plus drop-to-import. Status is surfaced only
/// while importing/downloading or on a problem — otherwise the shelf has the whole window.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly AppServices _services;

    [ObservableProperty]
    private string _status = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _showStatus;

    [ObservableProperty]
    private bool _updateAvailable;

    [ObservableProperty]
    private string _updateMessage = string.Empty;

    private AppUpdate? _pendingUpdate;

    [ObservableProperty]
    private bool _isEditMode;

    partial void OnIsEditModeChanged(bool value)
    {
        if (value)
            Report("Edit mode — drag boxes onto the shelves, then Ctrl+S to save the layout.", busy: false);
        else
            ClearStatus();
    }

    public MainViewModel(AppServices services)
    {
        _services = services;
        MigrateFlatMedia();
        LoadLibrary();
        StartAutoCloudSync();
        StartControllerMonitor();
    }

    private EmuDOS.Core.Input.ControllerMonitor? _controllers;

    // Announce controller connect/disconnect (with the SDL3 friendly name) in the bottom status bar.
    private void StartControllerMonitor()
    {
        _controllers = new EmuDOS.Core.Input.ControllerMonitor(_services.Paths.CoresDir);
        _controllers.Connected += name => Ui(() => Report($"{name} connected", busy: false));
        _controllers.Disconnected += name => Ui(() => Report($"{name} disconnected", busy: false));
        _controllers.Start();
    }

    // Cloud-sync's own status line (separate from the shared Status so launch art/metadata messages
    // don't clobber it). Empty = hidden.
    [ObservableProperty] private string _cloudSyncStatus = "";

    // If connected to GitHub, sync saves in the background at launch — never on the UI thread.
    private void StartAutoCloudSync()
    {
        var s = _services.Settings;
        if (string.IsNullOrEmpty(s.GitHubToken))
            return;

        string token = s.GitHubToken, login = s.GitHubLogin, repo = s.GitHubRepo;
        var gameboxesDir = _services.Paths.GameboxesDir;
        var dbPath = Path.Combine(_services.Paths.DataRoot, "library.db");
        var key = string.IsNullOrEmpty(s.CloudEncryptionPassphrase)
            ? null : EmuDOS.Metadata.CloudCrypto.DeriveKey(s.CloudEncryptionPassphrase);
        var log = _services.CloudLog;
        var gh = new EmuDOS.Metadata.GitHubSyncService(log.Info);
        var progress = new Progress<string>(msg => Ui(() => CloudSyncStatus = $"☁ {msg}"));

        _ = Task.Run(async () =>
        {
            try
            {
                log.Info("Auto-sync at launch starting…");
                Ui(() => CloudSyncStatus = "☁ Syncing saves…");
                var r = await gh.SyncAsync(token, login, repo, gameboxesDir, dbPath, progress, encKey: key);
                Ui(() => CloudSyncStatus = r.Ok
                    ? $"☁ Saves synced — {r.Uploaded} uploaded, {r.Downloaded} downloaded"
                    : $"☁ Cloud sync failed: {r.Error}");
                if (r.Ok)
                {
                    await Task.Delay(TimeSpan.FromSeconds(6));
                    Ui(() => { if (CloudSyncStatus.StartsWith("☁ Saves synced")) CloudSyncStatus = ""; });
                }
            }
            catch (Exception ex)
            {
                log.Info($"Auto-sync error: {ex.Message}");
                Ui(() => CloudSyncStatus = $"☁ Cloud sync failed: {ex.Message}");
            }
        });
    }

    private static void Ui(Action action) => Dispatcher.UIThread.Post(action);

    // One-time move of legacy flat screenshots/videos into each game's per-game media folders.
    private void MigrateFlatMedia()
    {
        try
        {
            // Only the app's own old default folders: a folder the user chose in Preferences is where
            // they want captures to stay, so nothing is ever moved out of it.
            var p = _services.Paths;
            var marker = Path.Combine(p.DataRoot, ".media-migrated");
            var games = _services.Library.GetGames().Select(g => (g.Title, g.GameboxPath));
            EmuDOS.Core.Library.MediaMigration.Run(marker, p.ScreenshotsDir, p.VideosDir, games);
        }
        catch { /* migration is best-effort; capture already writes per-game */ }
    }

    public ObservableCollection<GameTile> Games { get; } = [];

    // ── Library filter (Ctrl+F) ───────────────────────────────────────────────────────────────
    private const string AllGenres = "All genres";
    private const string AllYears = "All years";
    private readonly List<GameTile> _allTiles = [];
    private Dictionary<long, GameMetadata?>? _metaCache;

    [ObservableProperty] private bool _isFilterOpen;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _selectedGenre = AllGenres;
    [ObservableProperty] private string _selectedDecade = AllYears;
    [ObservableProperty] private bool _favoritesOnly;

    public ObservableCollection<string> Genres { get; } = [];
    public ObservableCollection<string> Decades { get; } = [];

    partial void OnSearchTextChanged(string value) => ApplyFilter();
    partial void OnSelectedGenreChanged(string value) => ApplyFilter();
    partial void OnSelectedDecadeChanged(string value) => ApplyFilter();
    partial void OnFavoritesOnlyChanged(bool value) => ApplyFilter();

    public void LoadLibrary()
    {
        _allTiles.Clear();
        Games.Clear();
        var use3D = _services.Settings.Use3DBoxes;
        foreach (var game in _services.Library.GetGames())
        {
            var style = _services.Store.ReadState(game.GameboxPath).BoxStyle;
            var tile = new GameTile(game, style, use3D);
            _allTiles.Add(tile);
            Games.Add(tile);
        }
        _metaCache = null; // genre/year cache is rebuilt next time the filter opens
    }

    /// <summary>Toggle the filter box; building the genre/year choices the first time it's needed.</summary>
    public void ToggleFilter()
    {
        IsFilterOpen = !IsFilterOpen;
        if (IsFilterOpen)
            EnsureFilterChoices();
        else
            ClearFilter();
    }

    public void ClearFilter()
    {
        SearchText = "";
        SelectedGenre = AllGenres;
        SelectedDecade = AllYears;
        FavoritesOnly = false;
        ApplyFilter();
    }

    // Read each game's metadata once (genre/year live in metadata.json) and collect the dropdown choices.
    private void EnsureFilterChoices()
    {
        if (_metaCache is not null)
            return;
        _metaCache = new Dictionary<long, GameMetadata?>();
        var genres = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var decades = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var tile in _allTiles)
        {
            var md = _services.Store.ReadMetadata(tile.Game.GameboxPath);
            _metaCache[tile.Id] = md;
            if (!string.IsNullOrWhiteSpace(md?.Genre))
                genres.Add(md.Genre.Trim());
            if (DecadeOf(md) is { } d)
                decades.Add(d);
        }
        Genres.Clear();
        Genres.Add(AllGenres);
        foreach (var g in genres) Genres.Add(g);
        Decades.Clear();
        Decades.Add(AllYears);
        foreach (var d in decades) Decades.Add(d);
    }

    private static string? DecadeOf(GameMetadata? md)
    {
        var year = md?.Year;
        if (year is null || year.Length < 4 || !int.TryParse(year.AsSpan(0, 4), out var y))
            return null;
        return $"{y / 10 * 10}s";
    }

    private void ApplyFilter()
    {
        Games.Clear();
        foreach (var tile in _allTiles)
            if (Matches(tile))
                Games.Add(tile);
    }

    private bool Matches(GameTile tile)
    {
        if (!string.IsNullOrWhiteSpace(SearchText)
            && !tile.Title.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;
        if (FavoritesOnly && !tile.Game.IsFavorite)
            return false;

        var md = _metaCache?.GetValueOrDefault(tile.Id);
        if (SelectedGenre != AllGenres
            && !string.Equals(md?.Genre?.Trim(), SelectedGenre, StringComparison.OrdinalIgnoreCase))
            return false;
        if (SelectedDecade != AllYears && DecadeOf(md) != SelectedDecade)
            return false;
        return true;
    }

    /// <summary>Show a transient status (import/download/problem).</summary>
    public void Report(string message, bool busy)
    {
        Status = message;
        IsBusy = busy;
        ShowStatus = true;
    }

    /// <summary>Hide the status bar (idle).</summary>
    public void ClearStatus()
    {
        IsBusy = false;
        ShowStatus = false;
    }

    /// <summary>If enabled, check GitHub for a newer release and surface it in the bottom bar.</summary>
    public async Task CheckForUpdatesAsync()
    {
        if (!_services.Settings.CheckForUpdates)
            return;
        var release = await UpdateService.LatestReleaseAsync().ConfigureAwait(true);
        if (release is { IsNewer: true })
        {
            _pendingUpdate = release;
            UpdateMessage = release.Kind == UpdateService.InstallKind.PackageManaged
                ? $"Update available — EmuDOS {release.Tag.TrimStart('v', 'V')} (update it with your package manager)"
                : $"Update available — EmuDOS {release.Tag.TrimStart('v', 'V')} (click to install)";
            UpdateAvailable = true;
        }
    }

    /// <summary>Open the releases page for the pending update. (The full in-place self-updater — tarball
    /// self-replace / .deb pkexec, mirroring the Emutastic flow — lands in Phase 4/5.)</summary>
    [RelayCommand]
    private Task InstallUpdateAsync()
    {
        if (_pendingUpdate is null)
            return Task.CompletedTask;
        try { Process.Start(new ProcessStartInfo(UpdateService.ReleasesUrl) { UseShellExecute = true }); }
        catch { /* manual fallback only */ }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Handle a drop: MT-32 ROMs and SoundFonts are installed into the system folder
    /// (Boxer-style "just drop the BIOS in"); everything else is imported as a game.
    /// </summary>
    public async Task HandleDropAsync(IEnumerable<string> paths)
    {
        var installed = new List<string>();
        var toImport = new List<string>();

        foreach (var path in paths)
        {
            if (File.Exists(path) && Core.Audio.SystemFileInstaller.IsSystemFile(path))
            {
                Install(path, installed);
            }
            else if (Directory.Exists(path) && await Task.Run(() => Core.Import.CollectionScanner.Items(path)) is not null)
            {
                // A folder of games: each game imports on its own (ImportPathsAsync expands it), and
                // ROMs/SoundFonts kept beside them still install.
                foreach (var file in await Task.Run(() => SystemFilesIn(path).ToList()))
                    Install(file, installed);
                toImport.Add(path);
            }
            else if (Directory.Exists(path))
            {
                // Look inside the folder for ROMs/SoundFonts (e.g. a dropped "MT-32 ROMs" folder).
                // Only recognised ROMs (by size) install; if none, it's a normal game folder.
                int before = installed.Count;
                foreach (var file in SystemFilesIn(path))
                    Install(file, installed);

                if (installed.Count == before)
                    toImport.Add(path);
            }
            else
            {
                toImport.Add(path);
            }
        }

        if (installed.Count > 0)
        {
            var ready = _services.SystemFiles.HasMt32 ? " MT-32 is ready." : string.Empty;
            Report($"Installed {string.Join(", ", installed.Distinct())}.{ready}", busy: false);
            _services.SystemLog.Info($"Drop complete: {installed.Count} file(s). HasMt32={_services.SystemFiles.HasMt32}");
        }

        if (toImport.Count > 0)
            await ImportPathsAsync(toImport);
    }

    private void Install(string file, List<string> installed)
    {
        var description = _services.SystemFiles.Install(file);
        if (description is not null)
        {
            installed.Add(description);
            _services.SystemLog.Info($"Installed {description}  <-  {file}");
        }
        else
        {
            _services.SystemLog.Info($"Ignored (not a recognised ROM/SoundFont size): {file}");
        }
    }

    private static IEnumerable<string> SystemFilesIn(string directory)
    {
        IEnumerable<string> Find(string pattern)
        {
            try { return Directory.EnumerateFiles(directory, pattern, SearchOption.AllDirectories); }
            catch { return []; }
        }

        return Find("*.rom").Concat(Find("*.sf2"));
    }

    /// <summary>Import each dropped path and refresh the shelf. A bundle of disc images sharing a
    /// base name (e.g. "Game (Disc 1/2/3)") becomes one multi-disc game; everything else imports
    /// individually.</summary>
    public async Task ImportPathsAsync(IEnumerable<string> paths)
    {
        await _services.CatalogReady; // the built-in catalog is installed before the first match
        // The core is also what trial boots run on: fetch it now, as the first launch would, so the very
        // first imports get them. A failed download only means this import guesses without trying.
        if (!_services.Downloads.IsInstalled(Core.Downloads.AssetManifest.DosBoxPure))
        {
            Report("Downloading DOSBox Pure core…", busy: true);
            var core = await Task.Run(() => _services.Downloads.DownloadAsync(Core.Downloads.AssetManifest.DosBoxPure));
            if (!core.Success)
                _services.SystemLog.Info($"Core download before import failed: {core.Error}");
        }
        // A dropped folder of games imports game by game; a cue's .bin tracks go in with the cue.
        var dropped = paths.ToList();
        var all = await Task.Run(() => Core.Import.CollectionScanner.Expand(dropped));
        var isDisc = (string p) => File.Exists(p) && Core.Import.ImportPipeline.IsDiscFile(p);
        var discFiles = Core.Import.ImportPipeline.WithoutCueTracks(all.Where(isDisc)).ToHashSet();
        var singles = all.Where(p => !isDisc(p)).ToList();
        var discSets = new List<IReadOnlyList<string>>();
        foreach (var set in Core.Import.ImportPipeline.GroupDiscSets(discFiles))
        {
            if (set.Count >= 2) discSets.Add(set);
            else singles.Add(set[0]); // a lone disc imports the normal single-disc way
        }

        bool hadError = false;
        var imported = new List<Core.Import.ImportResult>();
        string? discSetHint = null;
        var total = discSets.Count + singles.Count;
        var index = 0;
        string Progress(string what) => total > 1 ? $"Importing {++index} of {total}: {what}…" : $"Importing {what}…";

        foreach (var set in discSets)
        {
            Report(Progress($"{set.Count}-disc game"), busy: true);
            var result = await _services.Import.ImportDiscSetAsync(set);
            if (result.Success && result.GameboxPath is not null)
            {
                _services.Library.UpsertFromGamebox(result.GameboxPath);
                imported.Add(result);
                discSetHint = $"Imported {result.Title} ({set.Count} discs) — open it to install, swapping discs from the in-game menu.";
            }
            else
            {
                _services.SystemLog.Info($"Import failed (disc set, {set.Count} discs): {result.Error}");
                Report($"Couldn't import discs: {result.Error}", busy: false);
                hadError = true;
            }
        }

        foreach (var path in singles)
        {
            var name = Path.GetFileName(path.TrimEnd('\\', '/'));
            Report(Progress(name), busy: true);
            var result = await _services.Import.ImportAsync(path);
            if (result.Success && result.GameboxPath is not null)
            {
                _services.Library.UpsertFromGamebox(result.GameboxPath);
                imported.Add(result);
                _services.SystemLog.Info($"Imported [{path}]: {Core.Import.ImportSummary.Describe(result)}");
            }
            else
            {
                _services.SystemLog.Info($"Import failed for '{name}' [{path}]: {result.Error}");
                Report($"Couldn't import {name}: {result.Error}", busy: false);
                hadError = true;
            }
        }

        LoadLibrary();
        if (hadError)
        {
            // Leave the error on screen — don't run the art sweep, which would overwrite it.
            IsBusy = false;
            return;
        }

        // What import made of each game: recognised by the catalog, or which program it guessed —
        // so the user knows when Choose program… is needed.
        var summary = imported.Count == 1 && discSetHint is not null ? discSetHint
            : imported.Count > 0 ? Core.Import.ImportSummary.Describe(imported)
            : null;
        if (summary is not null)
            Report(summary, busy: false);
        else
            ClearStatus();

        await FetchMissingArtAsync();

        // The art sweep reports its own progress and clears the bar; put the import summary back.
        if (summary is not null)
            Report(summary, busy: false);
    }

    public bool HasSelection => Games.Any(g => g.IsSelected);

    public void SelectAll()
    {
        foreach (var tile in Games)
            tile.IsSelected = true;
    }

    public void ClearSelection()
    {
        foreach (var tile in Games)
            tile.IsSelected = false;
    }

    /// <summary>
    /// Remove the given games from the library and delete their gameboxes. Box art is preserved
    /// in the art cache so re-importing the same game restores the cover without a download.
    /// </summary>
    public void DeleteGames(IEnumerable<GameTile> tiles)
    {
        foreach (var tile in tiles.ToList())
        {
            _services.ArtCache.Stash(tile.Title, tile.BoxFrontPath); // safety net
            _services.ArtCache.StashMetadata(tile.Title, Path.Combine(tile.Game.GameboxPath, "metadata.json"));
            try { _services.Library.Remove(tile.Id); }
            catch { /* keep going */ }
            try
            {
                if (Directory.Exists(tile.Game.GameboxPath))
                    Directory.Delete(tile.Game.GameboxPath, recursive: true);
            }
            catch { /* leave the folder if locked; index row is gone */ }
        }

        LoadLibrary();
    }

    /// <summary>Set a game's box art from dropped image bytes (re-encoded to PNG).</summary>
    public void SetBoxArt(GameTile tile, byte[] imageBytes)
    {
        try
        {
            Directory.CreateDirectory(tile.MediaDir);
            File.WriteAllBytes(tile.BoxFrontPath, ToPng(imageBytes) ?? imageBytes);
            tile.LoadCover();
            _services.ArtCache.Stash(tile.Title, tile.BoxFrontPath);
            Report($"Box art set for {tile.Title}.", busy: false);
        }
        catch (Exception ex)
        {
            Report($"Couldn't set box art: {ex.Message}", busy: false);
        }
    }

    /// <summary>Set the cover the user picked, and show it even where the 3D box was shown before.</summary>
    public void ChooseBoxArt(GameTile tile, byte[] imageBytes)
    {
        SetBoxArt(tile, imageBytes);
        if (tile.Shows3D)
            SetGameBoxStyle(tile, BoxStyle.TwoD);
    }

    // Normalize whatever was dropped (JPG/GIF/BMP/…) to PNG so box-front.png is always a real PNG.
    // Avalonia's Bitmap.Save always writes PNG, so decode-then-save re-encodes any input format.
    private static byte[]? ToPng(byte[] bytes)
    {
        try
        {
            using var input = new MemoryStream(bytes);
            using var bmp = new Bitmap(input);
            using var output = new MemoryStream();
            bmp.Save(output, PngBitmapEncoderOptions.Default);
            return output.ToArray();
        }
        catch
        {
            return null; // unsupported format — fall back to the raw bytes
        }
    }

    /// <summary>Manual override: look the game up on ScreenScraper by a user-supplied term, rename it to
    /// the matched canonical title (the gamebox profile is the source of truth), and refresh its
    /// metadata + art under that name. For the handful the automatic match can't reach (e.g. titles SS's
    /// search only returns with an apostrophe).</summary>
    public async Task RenameFromScreenScraperAsync(GameTile tile, string lookupTerm)
    {
        Report($"Looking up “{lookupTerm}” on ScreenScraper…", busy: true);
        try
        {
            var canonical = await _services.Art.ResolveNameAsync(lookupTerm);
            if (string.IsNullOrWhiteSpace(canonical))
            {
                Report($"No ScreenScraper match for “{lookupTerm}”.", busy: false);
                return;
            }

            var root = tile.Game.GameboxPath;
            _services.Store.WriteProfile(root, _services.Store.ReadProfile(root) with { Title = canonical });
            tile.RefreshFrom(_services.Library.UpsertFromGamebox(root));

            // Refresh details + art under the corrected name, overwriting any wrong auto-match.
            var md = await _services.Art.FetchMetadataAsync(canonical);
            if (md is not null && !md.IsEmpty)
            {
                _services.Store.WriteMetadata(root, md);
                _services.ArtCache.StashMetadata(canonical, Path.Combine(root, "metadata.json"));
            }
            var art = await _services.Art.FetchBoxFrontAsync(canonical, tile.MediaDir);
            if (art is not null)
            {
                _services.ArtCache.Stash(canonical, tile.BoxFrontPath);
                tile.LoadCover();
            }

            Report($"Renamed to “{canonical}”.", busy: false);
        }
        catch (Exception ex)
        {
            Report($"Rename failed: {ex.Message}", busy: false);
        }
    }

    public GameTile? TileFor(long gameId) => _allTiles.FirstOrDefault(t => t.Id == gameId);

    /// <summary>Give a game a new title. The cover that belongs to it follows in the background.</summary>
    public bool Rename(GameTile tile, string title)
    {
        try
        {
            var root = tile.Game.GameboxPath;
            _services.Store.WriteProfile(root, _services.Store.ReadProfile(root) with { Title = title });
            tile.RefreshFrom(_services.Library.UpsertFromGamebox(root));
        }
        catch (Exception ex)
        {
            Report($"Rename failed: {ex.Message}", busy: false);
            return false;
        }
        _ = DownloadArtAsync(tile);
        return true;
    }

    /// <summary>Re-fetch box art for a single game (overwrites only on success).</summary>
    public async Task DownloadArtAsync(GameTile tile)
    {
        Report($"Fetching art for {tile.Title}…", busy: true);
        try
        {
            var path = await _services.Art.FetchBoxFrontAsync(tile.Title, tile.MediaDir);
            if (path is not null)
            {
                tile.LoadCover();
                _services.ArtCache.Stash(tile.Title, tile.BoxFrontPath);
                Report($"Art updated for {tile.Title}.", busy: false);
            }
            else
            {
                Report($"No art found for {tile.Title}.", busy: false);
            }
            await EnsureMetadataAsync(tile);
        }
        catch (Exception ex)
        {
            Report($"Art fetch failed: {ex.Message}", busy: false);
        }
    }

    // Ensure descriptive metadata exists: reuse the gamebox's, else the retained cache, else fetch
    // from ScreenScraper. Stored as the gamebox metadata.json (truth) + cached so it survives delete.
    // Off the UI thread; never touches UI.
    private async Task EnsureMetadataAsync(GameTile tile)
    {
        try
        {
            var root = tile.Game.GameboxPath;
            if (_services.Store.ReadMetadata(root) is not null)
                return;
            if (_services.ArtCache.TryRestoreMetadata(tile.Title, root))
                return;
            var md = await _services.Art.FetchMetadataAsync(tile.Title);
            if (md is not null && !md.IsEmpty)
            {
                _services.Store.WriteMetadata(root, md);
                _services.ArtCache.StashMetadata(tile.Title, Path.Combine(root, "metadata.json"));
                AdoptCanonicalName(tile, root, md.Name);
            }
        }
        catch { /* metadata is a convenience; never block on it */ }
    }

    // Auto-correct the game's title to ScreenScraper's canonical name when it differs (the gamebox
    // profile is the source of truth), turning ugly imported names into proper ones. The DB upsert +
    // tile refresh run on the UI thread so concurrent backfill renames don't contend on the index.
    private void AdoptCanonicalName(GameTile tile, string root, string? canonical)
    {
        if (string.IsNullOrWhiteSpace(canonical) || string.Equals(tile.Title, canonical, StringComparison.Ordinal))
            return;
        try
        {
            var profile = _services.Store.ReadProfile(root);
            _services.Store.WriteProfile(root, profile with { Title = canonical });
            OnUI(() =>
            {
                var updated = _services.Library.UpsertFromGamebox(root);
                tile.RefreshFrom(updated);
            });
        }
        catch { /* rename is best-effort; the metadata still landed */ }
    }

    /// <summary>Once per library: look up again every game that shows the same cover as a game with
    /// another title, and replace its cover, 3D box, details and video. A game keeps what it has when no
    /// other cover is found.</summary>
    public async Task RepairSharedCoversAsync()
    {
        if (_services.Settings.SharedCoversRepaired)
            return;

        var tiles = Games.ToList();
        var shared = await Task.Run(() => Core.Library.SharedCovers.Find(tiles, t => t.Title, t => t.BoxFrontPath));
        var failed = 0;
        var replaced = 0;
        if (shared.Count > 0)
        {
            await Task.Run(_services.ArtCache.RemoveSharedCovers);
            Report("Correcting covers shared by several games…", busy: true);
            await RunArtBatchAsync(shared, async tile =>
            {
                try
                {
                    if (await ReplaceCoverAsync(tile))
                        Interlocked.Increment(ref replaced);
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref failed);
                    _services.SystemLog.Info($"Shared covers: {tile.Title}: {ex.Message}");
                }
            }, static () => { });
            ClearStatus();
        }

        _services.SystemLog.Info($"Shared covers: {shared.Count} games checked, {replaced} replaced, {failed} failed.");
        if (failed > 0)
            return; // offline or the service is down: try again at the next start
        _services.Settings.SharedCoversRepaired = true;
        _services.SettingsStore.Save(_services.Settings);
    }

    // Look a game up again and replace everything the old match brought. False when nothing changed.
    private async Task<bool> ReplaceCoverAsync(GameTile tile)
    {
        var title = tile.Title;
        var before = await File.ReadAllBytesAsync(tile.BoxFrontPath);
        if (await _services.Art.FetchBoxFrontAsync(title, tile.MediaDir) is null)
            return false;
        _services.ArtCache.Stash(title, tile.BoxFrontPath);
        var after = await File.ReadAllBytesAsync(tile.BoxFrontPath);
        if (before.SequenceEqual(after))
            return false;

        if (tile.Has3D && await _services.Art.FetchBox3DAsync(title, tile.MediaDir) is null)
            File.Delete(tile.Box3DPath); // it shows the other game
        var video = Path.Combine(_services.Paths.SnapsDir, Views.MainWindow.SnapKeyFor(tile) + ".mp4");
        if (File.Exists(video))
            File.Delete(video);

        var root = tile.Game.GameboxPath;
        if (await _services.Art.FetchMetadataAsync(title) is { IsEmpty: false } md)
        {
            _services.Store.WriteMetadata(root, md);
            _services.ArtCache.StashMetadata(title, Path.Combine(root, "metadata.json"));
            AdoptCanonicalName(tile, root, md.Name);
        }
        OnUI(tile.LoadCover);
        return true;
    }

    public async Task FetchMissingArtAsync()
    {
        var pending = Games.Where(t => t.Cover is null).ToList();
        if (pending.Count == 0)
        {
            Report("All games have art.", busy: false);
            return;
        }

        var total = pending.Count;
        var done = 0;
        await RunArtBatchAsync(pending, async tile =>
        {
            // On disk already, or restorable from the cache (e.g. a re-imported game) — no network.
            if (File.Exists(tile.BoxFrontPath) || _services.ArtCache.TryRestore(tile.Title, tile.MediaDir))
            {
                OnUI(tile.LoadCover);
                return;
            }

            var path = await _services.Art.FetchBoxFrontAsync(tile.Title, tile.MediaDir);
            if (path is not null)
            {
                _services.ArtCache.Stash(tile.Title, tile.BoxFrontPath);
                OnUI(tile.LoadCover);
            }
            await EnsureMetadataAsync(tile);
        }, () =>
        {
            var n = Interlocked.Increment(ref done);
            if (n % 5 == 0 || n == total)
                OnUI(() => Report($"Fetching box art… ({n} of {total})", busy: true));
        });

        _services.SystemLog.Info($"Box art: {pending.Count(t => File.Exists(t.BoxFrontPath))} of {total} missing covers found.");
        ClearStatus();
    }

    /// <summary>Background backfill of descriptive metadata (genre/year/developer/description) for the
    /// whole library, so the game card is already populated when opened — the user never waits on it.
    /// Silent, off the UI thread, throttled to the ScreenScraper thread allowance. Per-game work is a
    /// no-op when metadata already exists (gamebox or cache), so it's cheap to run over everything.</summary>
    public Task FetchMissingMetadataAsync() =>
        RunArtBatchAsync(Games.ToList(), EnsureMetadataAsync, static () => { });

    /// <summary>Run an art-fetch action over many games concurrently, capped to the ScreenScraper
    /// account's allowed thread count (1 for free/anonymous — so it stays sequential there).</summary>
    private async Task RunArtBatchAsync(
        IReadOnlyList<GameTile> tiles, Func<GameTile, Task> fetch, Action onEach)
    {
        var threads = Math.Max(1, _services.Settings.ScreenScraperMaxThreads);
        using var sem = new SemaphoreSlim(threads, threads);
        var tasks = tiles.Select(async tile =>
        {
            await sem.WaitAsync();
            try { await fetch(tile); }
            catch { /* network/art hiccup — skip this one, keep going */ }
            finally { onEach(); sem.Release(); }
        });
        await Task.WhenAll(tasks);
    }

    // Marshal a UI-touching action (Cover/status changes) onto the dispatcher when called from a
    // background fetch task; runs inline when already on the UI thread.
    private static void OnUI(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }

    /// <summary>Download the 3D box render for a single game and switch that game to showing it.</summary>
    public async Task Download3DArtAsync(GameTile tile)
    {
        Report($"Fetching 3D box for {tile.Title}…", busy: true);
        try
        {
            var path = await _services.Art.FetchBox3DAsync(tile.Title, tile.MediaDir);
            if (path is not null)
            {
                // Downloading 3D = the user wants 3D for this game: persist the override and show it.
                SetGameBoxStyle(tile, BoxStyle.ThreeD);
                Report($"3D box downloaded for {tile.Title}.", busy: false);
            }
            else
            {
                Report($"No 3D box found for {tile.Title}.", busy: false);
            }
        }
        catch (Exception ex)
        {
            Report($"3D box fetch failed: {ex.Message}", busy: false);
        }
    }

    /// <summary>Download 3D box renders for every game that doesn't have one yet, switching the shelf
    /// to 3D so each box appears as it arrives (games without a 3D box fall back to their 2D cover).</summary>
    public async Task FetchAll3DArtAsync()
    {
        var pending = Games.Where(t => !t.Has3D).ToList();
        if (pending.Count == 0)
        {
            // Nothing to fetch, but still honour the intent: show 3D where we have it.
            SetGlobalBoxStyle(use3D: true);
            return;
        }

        // Flip to 3D up front so each downloaded box switches over live during the run.
        SetGlobalBoxStyle(use3D: true);

        var total = pending.Count;
        var got = 0;
        var done = 0;
        await RunArtBatchAsync(pending, async tile =>
        {
            var path = await _services.Art.FetchBox3DAsync(tile.Title, tile.MediaDir);
            if (path is not null)
            {
                Interlocked.Increment(ref got);
                OnUI(tile.LoadCover);
            }
        }, () =>
        {
            var n = Interlocked.Increment(ref done);
            if (n % 5 == 0 || n == total)
                OnUI(() => Report($"Fetching 3D boxes… ({n} of {total})", busy: true));
        });

        Report($"Downloaded {got} 3D box{(got == 1 ? "" : "es")}; showing 3D boxes.", busy: false);
    }

    /// <summary>Re-apply the current global box style to every tile (e.g. after Preferences changed it).
    /// Reads the saved setting; does not write or report.</summary>
    public void ReapplyBoxStyle()
    {
        var use3D = _services.Settings.Use3DBoxes;
        foreach (var tile in Games)
            tile.ApplyStyle(tile.StyleOverride, use3D);
    }

    /// <summary>Set the global default box style and re-apply it to every game on the shelf.</summary>
    public void SetGlobalBoxStyle(bool use3D)
    {
        _services.Settings.Use3DBoxes = use3D;
        _services.SettingsStore.Save(_services.Settings);
        foreach (var tile in Games)
            tile.ApplyStyle(tile.StyleOverride, use3D);
        Report($"Showing {(use3D ? "3D" : "2D")} boxes.", busy: false);
    }

    /// <summary>Override (or clear) the box style for a single game, persisted to its state.json.</summary>
    public void SetGameBoxStyle(GameTile tile, BoxStyle style)
    {
        var path = tile.Game.GameboxPath;
        var state = _services.Store.ReadState(path) with { BoxStyle = style };
        _services.Store.WriteState(path, state);
        tile.ApplyStyle(style, _services.Settings.Use3DBoxes);
    }
}
