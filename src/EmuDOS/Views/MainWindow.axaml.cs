using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Controls.Primitives;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EmuDOS.Controls;
using EmuDOS.Core.Downloads;
using EmuDOS.Core.Engine.DosBoxPure;
using EmuDOS.Core.Library;
using EmuDOS.Core.Model;
using EmuDOS.Services;
using EmuDOS.ViewModels;

namespace EmuDOS.Views;

/// <summary>Interaction logic for MainWindow.axaml — the library shelf.</summary>
/// <remarks>
/// Phase 2 scope: the shelf renders, games import (drop), art downloads, and the per-game/library
/// context actions for art, box style, favorites, and deletion work. Launching a game and the
/// secondary windows (detail card, Manage, Preferences, manual, cheats) are routed to a status note
/// and wired in Phases 3–4.
/// </remarks>
public partial class MainWindow : Window
{
    private GameTile? _dragTile;
    private ShelfPanel? _dragPanel;
    private Point _grabOffset;
    private bool _didDrag;

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        // Click anywhere in the app (the shelf) to dismiss an open detail card — same as its ✕/Esc.
        // Tunnel so it fires before the box handlers; the card is a separate window, so clicks inside
        // it don't reach here. The card opens on pointer-release, so this press-time close never races
        // it (clicking a different box closes the old card, then release opens the new one).
        AddHandler(PointerPressedEvent, OnGlobalPointerPressed, RoutingStrategies.Tunnel);
    }

    /// <summary>Show the bookcase in the wood finish chosen in Preferences.</summary>
    public void ApplyShelfFinish() => Bookcase.Finish = ShelfFinish.Named(Services.Settings.ShelfFinish);

    /// <summary>Reopen at the size the window had when it was last closed.</summary>
    public void RestoreSize()
    {
        var settings = Services.Settings;
        if (settings.WindowWidth >= MinWidth && settings.WindowHeight >= MinHeight)
        {
            Width = settings.WindowWidth;
            Height = settings.WindowHeight;
        }
        if (settings.WindowMaximized)
            WindowState = WindowState.Maximized;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel)
            return;

        var settings = Services.Settings;
        settings.WindowMaximized = WindowState is WindowState.Maximized or WindowState.FullScreen;
        if (WindowState == WindowState.Normal)
            (settings.WindowWidth, settings.WindowHeight) = (ClientSize.Width, ClientSize.Height);
        try { Services.SettingsStore.Save(settings); }
        catch (Exception ex) { Services.SystemLog.Info($"Couldn't save the window size: {ex.Message}"); }
    }

    private void OnGlobalPointerPressed(object? sender, PointerPressedEventArgs e) => _openCard?.Close();

    private MainViewModel? Vm => DataContext as MainViewModel;

    private AppServices Services => ((App)Application.Current!).Services;

    // ── Library-wide actions (right-click empty shelf) ───────────────────────────────────────
    private void OnPreferences(object? sender, RoutedEventArgs e) => OpenPreferences(null);

    /// <summary>Opens the tabbed Preferences. Pass a tile to land on its per-game "Game Options" tab.</summary>
    private void OpenPreferences(GameTile? game)
    {
        var prefs = new PreferencesWindow(Services, game);
        prefs.Show(this);
    }

    private void OnLibraryCheckup(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null)
            new LibraryCheckupWindow(Vm, Services, tile => _ = LaunchGameAsync(tile)).Show(this);
    }

    private async void OnDownloadMissingArt(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.FetchMissingArtAsync();
    }

    private async void OnDownload3DArtAll(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.FetchAll3DArtAsync();
    }

    private void OnCloseFilter(object? sender, RoutedEventArgs e) => Vm?.ToggleFilter();

    // ── Keyboard shortcuts ───────────────────────────────────────────────────────────────────
    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is null)
            return;

        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (e.Key == Key.F2)
        {
            Vm.IsEditMode = !Vm.IsEditMode;
            e.Handled = true;
        }
        else if (e.Key == Key.S && ctrl)
        {
            SaveLayout();
            e.Handled = true;
        }
        else if (e.Key == Key.A && ctrl)
        {
            Vm.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.F && ctrl)
        {
            Vm.ToggleFilter();
            if (Vm.IsFilterOpen)
                this.FindControl<TextBox>("FilterSearch")?.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            DeleteSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (Vm.IsFilterOpen)
                Vm.ToggleFilter(); // close + clear the filter
            else
                Vm.ClearSelection();
        }
    }

    // ── Box pointer interactions (select / open / edit-mode drag) ────────────────────────────
    private void OnBoxPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Vm?.IsEditMode != true || sender is not Control fe || fe.DataContext is not GameTile tile)
            return;
        if (!e.GetCurrentPoint(fe).Properties.IsLeftButtonPressed)
            return;

        _dragPanel = fe.GetVisualAncestors().OfType<ShelfPanel>().FirstOrDefault();
        if (_dragPanel is null)
            return;

        _dragTile = tile;
        _grabOffset = e.GetPosition(fe);
        _didDrag = false;
        e.Pointer.Capture(fe);
        e.Handled = true;
    }

    private void OnBoxPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragTile is null || _dragPanel is null
            || !e.GetCurrentPoint(_dragPanel).Properties.IsLeftButtonPressed)
            return;

        var p = e.GetPosition(_dragPanel);
        _dragTile.ManualLeft = p.X - _grabOffset.X;
        _dragTile.ManualBottom = p.Y - _grabOffset.Y + _dragTile.BoxHeight;
        _didDrag = true;
        _dragPanel.InvalidateArrange();
    }

    private void OnBoxPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        e.Pointer.Capture(null);

        if (Vm?.IsEditMode == true && _dragTile is not null && _dragPanel is not null && _didDrag)
        {
            // Full freedom — no snapping on either axis (the calibration captures exact placement).
            _dragPanel.InvalidateArrange();
            _dragTile = null;
            _dragPanel = null;
            e.Handled = true;
            return;
        }

        _dragTile = null;
        _dragPanel = null;

        if (e.InitialPressMouseButton != MouseButton.Left)
            return; // right-click is handled by ContextRequested
        if (Vm?.IsEditMode == true || sender is not Control { DataContext: GameTile tile })
            return;

        // Ctrl+click toggles selection (for delete); a plain click opens the game card.
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            tile.IsSelected = !tile.IsSelected;
            e.Handled = true;
            return;
        }

        Vm?.ClearSelection();
        OpenGameCard(tile);
    }

    // ── Hover video preview (Trinitron monitor popup) ────────────────────────────────────────
    private SnapPlayer? _hoverPlayer;
    private DispatcherTimer? _hoverTimer;
    private GameTile? _hoverTile;
    private Control? _hoverElement;
    private readonly HashSet<long> _noSnap = [];

    private void OnBoxPointerEntered(object? sender, PointerEventArgs e)
    {
        if (Vm is null || Vm.IsEditMode || _openCard is not null)
            return;
        if (sender is not Control { DataContext: GameTile tile } element)
            return;
        _hoverTile = tile;
        _hoverElement = element;
        _hoverTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        _hoverTimer.Tick -= OnHoverTick;
        _hoverTimer.Tick += OnHoverTick;
        _hoverTimer.Stop();
        _hoverTimer.Start();
    }

    private void OnBoxPointerExited(object? sender, PointerEventArgs e)
    {
        if (sender is Control { DataContext: GameTile tile } && tile == _hoverTile)
        {
            _hoverTimer?.Stop();
            _hoverTile = null;
            HideHoverPreview();
        }
    }

    private void OnHoverTick(object? sender, EventArgs e)
    {
        _hoverTimer?.Stop();
        if (_hoverTile is { } tile && _hoverElement is { } element)
            ShowHoverPreview(tile, element);
    }

    private async void ShowHoverPreview(GameTile tile, Control element)
    {
        if (_noSnap.Contains(tile.Id) || _openCard is not null)
            return;
        var services = Services;
        var snapPath = Path.Combine(services.Paths.SnapsDir, SnapKeyFor(tile) + ".mp4");
        if (!File.Exists(snapPath))
        {
            // Fetch once in the background; the preview shows next hover (don't block or spam SS).
            try { await services.Art.FetchSnapAsync(tile.Title, snapPath); } catch { }
            if (!File.Exists(snapPath))
                _noSnap.Add(tile.Id);
            return;
        }
        if (_hoverTile != tile)
            return;

        if (_hoverPlayer is null)
        {
            _hoverPlayer = new SnapPlayer(Dispatcher.UIThread);
            _hoverPlayer.FrameDrawn += () => HoverVideo.InvalidateVisual();
        }
        HoverVideo.Source = _hoverPlayer.Bitmap;
        HoverPopup.PlacementTarget = element;
        HoverPopup.Placement = PlacementMode.Right;
        _hoverPlayer.Play(snapPath, onFirstFrame: () => { if (_hoverTile == tile) HoverPopup.IsOpen = true; });
    }

    private void HideHoverPreview()
    {
        HoverPopup.IsOpen = false;
        _hoverPlayer?.Stop();
    }

    internal static string SnapKeyFor(GameTile tile)
    {
        var id = string.IsNullOrWhiteSpace(tile.Game.CanonicalId) ? tile.Title : tile.Game.CanonicalId!;
        return string.Concat(id.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
    }

    // ── The per-game detail card ─────────────────────────────────────────────────────────────
    private GameDetailWindow? _openCard;

    /// <summary>Open the per-game detail card (Play launches; ★ favorites; "…" has the rest). The
    /// overflow actions that need a not-yet-ported window route to a status note until that window
    /// lands (tracked in notes/PHASE4-BACKLOG.md).</summary>
    private void OpenGameCard(GameTile tile)
    {
        _openCard?.Close();
        _hoverTimer?.Stop();
        HideHoverPreview(); // a card takes over — no hover monitor behind it
        var services = Services;

        var overflow = new List<(string, Action)>
        {
            ("Manage…", () => OpenManage(tile)),
            ("Rename from ScreenScraper…", () => RenameFromScreenScraper(tile)),
            ("Cheats… (preview)", () => new CheatWindow().Show(this)),
            ("Game preferences…", () => OpenPreferences(tile)),
            ("Open in DOS", () => _ = LaunchGameAsync(tile, bootToDos: true)),
            ("Launch parameters…", () => EditLaunchParameters(tile)),
            ("Read manual", () => _ = OpenManualAsync(tile)),
        };

        var executables = BuildExecutableList(tile);
        if (executables.Count > 0)
            overflow.Add(("Choose program…", () => ChooseProgram(tile, executables)));

        _openCard = new GameDetailWindow(tile, services, () => _ = LaunchGameAsync(tile), overflow);
        _openCard.Closed += (s, _) => { if (ReferenceEquals(_openCard, s)) _openCard = null; };
        _openCard.Show(this);
    }

    // ── Per-game right-click menu ────────────────────────────────────────────────────────────
    private void OnBoxContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control { DataContext: GameTile tile } element)
            return;
        e.Handled = true; // suppress the library menu underneath

        var menu = new ContextMenu();

        menu.Items.Add(Item("▶  Play", () => _ = LaunchGameAsync(tile)));

        var favorite = Item(tile.IsFavorite ? "♥  Favorited" : "♡  Favorite", () =>
        {
            tile.IsFavorite = !tile.IsFavorite;
            Services.Library.SetFavorite(tile.Id, tile.IsFavorite);
        });
        menu.Items.Add(favorite);

        menu.Items.Add(new Separator());
        menu.Items.Add(Item("⚙  Preferences", () => OpenPreferences(tile)));
        menu.Items.Add(Item("🛠  Manage…", () => OpenManage(tile)));
        menu.Items.Add(Item("📂  Open game folder", () =>
        {
            try { Process.Start(new ProcessStartInfo(tile.Game.GameboxPath) { UseShellExecute = true }); }
            catch { /* folder may have been removed */ }
        }));
        menu.Items.Add(Item("🖥  Open in DOS", () => _ = LaunchGameAsync(tile, bootToDos: true)));
        var exeList = BuildExecutableList(tile);
        if (exeList.Count > 0)
            menu.Items.Add(Item("🎮  Choose program…", () => ChooseProgram(tile, exeList)));

        menu.Items.Add(new Separator());
        menu.Items.Add(Item("🎨  Choose cover…", () => _ = ChooseCoverAsync(tile)));
        menu.Items.Add(Item("🖼  Download box art", () => _ = Vm?.DownloadArtAsync(tile)));
        menu.Items.Add(Item("🧊  Download 3D box art", () => _ = Vm?.Download3DArtAsync(tile)));
        menu.Items.Add(Item("📁  Set box art from file…", () => _ = SetCustomArtAsync(tile)));

        var boxStyle = new MenuItem { Header = "🎴  Box style" };
        foreach (var (label, style) in new[]
                 {
                     ("Default (follow global)", BoxStyle.Default),
                     ("2D box", BoxStyle.TwoD),
                     ("3D box", BoxStyle.ThreeD),
                 })
        {
            var captured = style;
            boxStyle.Items.Add(new MenuItem
            {
                Header = label,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = tile.StyleOverride == style,
                Command = new RelayAction(() => Vm?.SetGameBoxStyle(tile, captured)),
            });
        }
        menu.Items.Add(boxStyle);
        menu.Items.Add(Item("✏  Rename from ScreenScraper…", () => RenameFromScreenScraper(tile)));
        menu.Items.Add(Item("📖  Read manual", () => _ = OpenManualAsync(tile)));

        // A disc game can take extra discs — each joins dosbox_pure's start menu to mount as D:.
        if (IsDiscGame(tile))
        {
            var addDisc = new MenuItem { Header = "💿  Add disc" };
            addDisc.Items.Add(Item("From a disc image…", () => _ = AddDiscFromImagesAsync(tile)));
            addDisc.Items.Add(Item("From a folder…", () => _ = AddDiscFromFolderAsync(tile)));
            menu.Items.Add(addDisc);
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(Item("🗑  Delete", () => DeleteGamesConfirmed(new[] { tile })));

        menu.Open(element);
    }

    private static MenuItem Item(string header, Action onClick) =>
        new() { Header = header, Command = new RelayAction(onClick) };

    // ── Add disc (extra CDs for a disc game) ─────────────────────────────────────────────────
    private static readonly string[] DiscExtensions = [".iso", ".cue", ".bin", ".chd"];

    private static bool IsDiscGame(GameTile tile)
    {
        var content = Path.Combine(tile.Game.GameboxPath, "content");
        if (!Directory.Exists(content))
            return false;
        try
        {
            return Directory.EnumerateFiles(content)
                .Any(f => DiscExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()));
        }
        catch { return false; }
    }

    /// <summary>Copy chosen disc image(s) into the gamebox content so they join the disc-swap menu.</summary>
    private async Task AddDiscFromImagesAsync(GameTile tile)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = $"Add disc(s) to {tile.Title}",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("Disc images") { Patterns = ["*.iso", "*.cue", "*.bin", "*.chd"] },
                new FilePickerFileType("All files") { Patterns = ["*"] },
            ],
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count == 0)
            return;

        try
        {
            var content = Path.Combine(tile.Game.GameboxPath, "content");
            Directory.CreateDirectory(content);

            // A .bin is mounted via its .cue, so don't double-copy a .bin that a selected .cue brings.
            var cueBins = paths
                .Where(f => f.EndsWith(".cue", StringComparison.OrdinalIgnoreCase))
                .SelectMany(cue => EmuDOS.Core.Import.ImportPipeline.CueReferencedFiles(cue).Select(Path.GetFileName))
                .OfType<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            int added = 0;
            var udf = new List<string>();
            foreach (var path in paths)
            {
                if (path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) && cueBins.Contains(Path.GetFileName(path)))
                    continue; // its .cue will copy it

                CopyDiscWithSidecars(path, content);
                added++;
                if (path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) && !EmuDOS.Core.Import.ImportPipeline.IsIso9660(path))
                    udf.Add(Path.GetFileNameWithoutExtension(path));
            }

            var msg = $"Added {added} disc{(added == 1 ? "" : "s")} to {tile.Title} — launch it and swap discs from the start menu.";
            if (udf.Count > 0)
                msg += $"  ⚠ {string.Join(", ", udf)} isn't a standard ISO9660 CD (e.g. UDF) and likely won't mount.";
            Vm?.Report(msg, busy: false);
        }
        catch (Exception ex)
        {
            Vm?.Report($"Couldn't add disc: {ex.Message}", busy: false);
        }
    }

    // Copy a disc image into the box; for a .cue, bring the track files it references along.
    private static void CopyDiscWithSidecars(string source, string content)
    {
        File.Copy(source, Path.Combine(content, Path.GetFileName(source)), overwrite: true);
        if (!source.EndsWith(".cue", StringComparison.OrdinalIgnoreCase))
            return;
        var sourceDir = Path.GetDirectoryName(source) ?? string.Empty;
        foreach (var track in EmuDOS.Core.Import.ImportPipeline.CueReferencedFiles(source))
        {
            var trackPath = Path.Combine(sourceDir, track);
            if (File.Exists(trackPath))
                File.Copy(trackPath, Path.Combine(content, Path.GetFileName(track)), overwrite: true);
        }
    }

    // Build an ISO9660 image from a folder (e.g. files extracted from a rip the emulator can't read,
    // via xorriso) and attach it as a disc. Useful for getting loose game files onto a mountable disc.
    private async Task AddDiscFromFolderAsync(GameTile tile)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = $"Pick a folder to turn into a disc for {tile.Title}",
            AllowMultiple = false,
        });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } folder)
            return;

        var name = SafeDiscName(Path.GetFileName(folder.TrimEnd('\\', '/')));
        var content = Path.Combine(tile.Game.GameboxPath, "content");
        Directory.CreateDirectory(content);
        var isoPath = Path.Combine(content, name + ".iso");

        Vm?.Report($"Building a disc image from {Path.GetFileName(folder)}… this can take a minute.", busy: true);
        try
        {
            await Task.Run(() => EmuDOS.Core.Import.IsoBuilder.BuildFromFolder(folder, isoPath, name));
            Vm?.Report($"Added {name}.iso to {tile.Title} — launch it and INSERT the disc from the menu (F10).", busy: false);
        }
        catch (Exception ex)
        {
            try { if (File.Exists(isoPath)) File.Delete(isoPath); } catch { /* leave a locked partial */ }
            Vm?.Report($"Couldn't build the disc image: {ex.Message}", busy: false);
        }
    }

    private static string SafeDiscName(string raw)
    {
        var cleaned = new string(raw.Where(c => !Path.GetInvalidFileNameChars().Contains(c)).ToArray()).Trim();
        return cleaned.Length == 0 ? "disc" : cleaned;
    }

    private async Task ChooseCoverAsync(GameTile tile)
    {
        if (await ChooseCoverWindow.ShowAsync(this, Services.Art, tile.Title) is { } image)
            Vm?.ChooseBoxArt(tile, image);
    }

    private async Task SetCustomArtAsync(GameTile tile)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = $"Choose box art for {tile.Title}",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.gif", "*.bmp", "*.webp"] },
            ],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path)
            return;
        try { Vm?.SetBoxArt(tile, File.ReadAllBytes(path)); }
        catch (Exception ex) { Vm?.Report($"Couldn't set box art: {ex.Message}", busy: false); }
    }

    // ── Manual / rename / launch parameters ──────────────────────────────────────────────────

    /// <summary>Open the game's manual. Downloads it on first use; then shell-opens the system PDF
    /// handler (WebView2 has no Linux equivalent — that's the locked porting decision).</summary>
    private async Task OpenManualAsync(GameTile tile)
    {
        if (Vm is null)
            return;
        var services = Services;
        var manual = FindManual(tile, services);
        if (manual is null)
        {
            Vm.Report($"Downloading manual for {tile.Title}…", busy: true);
            try
            {
                var dir = Path.Combine(services.Paths.ManualsDir, SanitizeName(tile.Title));
                manual = await services.Manuals.FetchManualAsync(tile.Title, dir);
            }
            catch (Exception ex) { Vm.Report($"Manual download failed: {ex.Message}", busy: false); return; }
            if (manual is null) { Vm.Report($"No manual found for {tile.Title}.", busy: false); return; }
            Vm.ClearStatus();
        }
        try { Process.Start(new ProcessStartInfo(manual) { UseShellExecute = true }); } // xdg-open
        catch (Exception ex) { Vm.Report($"Couldn't open the manual: {ex.Message}", busy: false); }
    }

    // An already-downloaded manual, or one bundled with the game (eXoDOS ships PDFs in the content).
    private static string? FindManual(GameTile tile, AppServices services)
    {
        var dir = Path.Combine(services.Paths.ManualsDir, SanitizeName(tile.Title));
        if (Directory.Exists(dir))
        {
            var downloaded = Directory.EnumerateFiles(dir, "manual.*").FirstOrDefault();
            if (downloaded is not null)
                return downloaded;
        }
        var content = Path.Combine(tile.Game.GameboxPath, "content");
        return Directory.Exists(content)
            ? Directory.EnumerateFiles(content, "*.pdf", SearchOption.AllDirectories).FirstOrDefault()
            : null;
    }

    private static string SanitizeName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name.Trim();
    }

    private async void RenameFromScreenScraper(GameTile tile)
    {
        var value = await TextPromptDialog.ShowAsync(this,
            $"Rename from ScreenScraper — {tile.Title}",
            "Type the game's name to look up. It'll be renamed to ScreenScraper's matched title and its " +
            "art and details refreshed. Use the exact title (e.g. \"King's Quest VI\") for ones the " +
            "automatic match can't find.",
            tile.Title);
        if (string.IsNullOrWhiteSpace(value) || Vm is null)
            return;
        await Vm.RenameFromScreenScraperAsync(tile, value.Trim());
    }

    private async void EditLaunchParameters(GameTile tile)
    {
        var services = Services;
        var profile = services.Store.ReadProfile(tile.Game.GameboxPath);
        var value = await TextPromptDialog.ShowAsync(this,
            $"Launch parameters — {tile.Title}",
            "Command-line arguments passed to the game's program when it starts (e.g. a sound-mode switch some games need). Leave blank for none.",
            profile.Launch.Arguments);
        if (value is null)
            return; // cancelled
        var args = string.IsNullOrWhiteSpace(value) ? null : value;
        var updated = profile with { Launch = profile.Launch with { Arguments = args } };
        services.Store.WriteProfile(tile.Game.GameboxPath, updated);
        Vm?.Report(
            args is null ? $"Cleared launch parameters for {tile.Title}." : $"Launch parameters set: {args}",
            busy: false);
    }

    /// <summary>Open the per-game Manage window (save states, media, extras, notes, display). If the
    /// user picks "Load" on a save state, launch the game restored to it once the window closes.</summary>
    private async void OpenManage(GameTile tile)
    {
        _openCard?.Close();
        var game = Services.Library.GetGame(tile.Id) ?? tile.Game;
        var manage = new ManageGameWindow(Services, game);
        await manage.ShowDialog(this);
        if (manage.StateToLaunch is { } st && Core.Library.SaveStateStore.ReadState(st) is { } data)
            await LaunchGameAsync(tile, loadState: data);
    }

    // ── Smart executable picker (Choose program…) ────────────────────────────────────────────

    private static readonly string[] ExecutableExtensions = [".exe", ".com", ".bat"];

    /// <summary>The programs offered in the picker: ones the user knows about + a content scan +
    /// anything installed on the persisted C: drive, with 3dfx builds floated to the top.</summary>
    private List<string> BuildExecutableList(GameTile tile)
    {
        var executables = OrderedExecutables(
            Services.Store.ReadState(tile.Game.GameboxPath),
            ScanExecutables(Path.Combine(tile.Game.GameboxPath, "content")));
        foreach (var installed in PureSave.ListInstalledExecutables(Path.Combine(tile.Game.GameboxPath, "saves")))
            if (!executables.Contains(installed, StringComparer.OrdinalIgnoreCase))
                executables.Add(installed);
        return executables;
    }

    private async void ChooseProgram(GameTile tile, List<string> executables)
    {
        var services = Services;
        var state = services.Store.ReadState(tile.Game.GameboxPath);
        // Pre-select what we'd launch by default: the remembered exe, else the smart-detected game.
        var current = string.IsNullOrWhiteSpace(state.LastExecutable)
            ? BestGameExecutable(Path.Combine(tile.Game.GameboxPath, "content"), tile.Title)
            : state.LastExecutable;

        var exe = await ChooseProgramDialog.ShowAsync(this, tile.Title, executables, current);
        if (exe is null)
            return;

        if (PureSave.IsInstalledPath(exe))
        {
            // A program installed on the persisted C: drive — pin it via AUTOBOOT.DBP so dosbox_pure
            // boots straight into it with the disc still mounted as D: (CD checks / audio keep working).
            PureSave.SetAutoBoot(Path.Combine(tile.Game.GameboxPath, "saves"), exe);
            await LaunchGameAsync(tile);
        }
        else
        {
            await LaunchGameAsync(tile, executableOverride: exe); // remembers it (unless it's a setup tool)
        }
    }

    /// <summary>A configuration/installer program, not the game — shouldn't become the default launch.</summary>
    private static bool IsSetupLike(string executable) => Core.Import.DosExecutables.IsSetupLike(executable);

    /// <summary>DOS-relative paths of runnable files under the content (minus the DOSBox wrapper).</summary>
    private static List<string> ScanExecutables(string contentDir)
    {
        var found = new List<string>();
        if (!Directory.Exists(contentDir))
            return found;
        try
        {
            foreach (var file in Directory.EnumerateFiles(contentDir, "*.*", SearchOption.AllDirectories))
            {
                if (!ExecutableExtensions.Contains(Path.GetExtension(file).ToLowerInvariant()))
                    continue;
                if (Core.Import.DosExecutables.IsRuntimeHelper(file))
                    continue; // DOS extenders / the DOSBox wrapper aren't launch targets
                found.Add(Path.GetRelativePath(contentDir, file).Replace('/', '\\'));
            }
        }
        catch { /* best-effort scan */ }
        return found;
    }

    /// <summary>The program EmuDOS learned for the game (after an install, or by a trial boot at
    /// import), when it is still in the content.</summary>
    private static string? LearnedProgram(string contentDir, string? installed) =>
        installed is not null && File.Exists(Path.Combine(contentDir, installed.Replace('\\', '/'))) ? installed : null;

    /// <summary>
    /// After a session: when it installed the game (new programs in a folder game's content, or on a
    /// CD game's persisted C: drive), remember the installed program so the next launch starts the
    /// game instead of the installer. The scan runs off the UI thread.
    /// </summary>
    private async Task LearnFromSessionAsync(GameTile tile)
    {
        var services = Services;
        var gameboxPath = tile.Game.GameboxPath;
        try
        {
            var learning = await Task.Run(() =>
            {
                var instance = services.Store.Resolve(gameboxPath);
                var state = services.Store.ReadState(gameboxPath);
                var learned = Core.Import.InstallLearner.Learn(
                    instance.ContentPath, instance.SavePath, instance.Profile, state, services.Resolver);
                if (learned is null)
                    return null;
                if (!learned.PinnedAutoBoot)
                    services.Store.WriteState(gameboxPath, state with { LearnedExecutable = learned.Program });
                if (learned.Profile is { } adopted)
                    services.Store.WriteProfile(gameboxPath, adopted);
                return learned;
            });
            if (learning is null)
                return;
            var program = learning.Program[(learning.Program.LastIndexOfAny(['\\', '/']) + 1)..];
            services.SystemLog.Info($"Learned from the install of '{tile.Title}': {learning.Program} (catalog: {learning.Recognized}).");
            Vm?.Report($"{tile.Title} is installed — it now starts {program}.", busy: false);
        }
        catch (Exception ex)
        {
            services.SystemLog.Error($"Install learning failed for '{tile.Title}': {ex.Message}");
        }
    }

    /// <summary>The most likely game program in the content — the same guesser import uses (title,
    /// known launcher, extender batch, largest program; installers and tools skipped) — or null when
    /// the content holds no game yet (only an installer, or nothing runnable).</summary>
    private static string? BestGameExecutable(string contentDir, string title)
    {
        var (classification, pick) = Core.Import.ExecutableGuesser.Guess(ScanExecutables(contentDir), title, contentDir);
        return classification == Core.Import.ImportClassification.ReadyToPlay && pick is not null
            ? Core.Import.DosExecutables.ResolveBatRedirect(contentDir, pick)
            : null;
    }

    private static List<string> OrderedExecutables(GameUserState state, List<string> scanned)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<string>();
        foreach (var exe in state.KnownExecutables.Concat(scanned))
            if (!string.IsNullOrWhiteSpace(exe) && seen.Add(exe))
                ordered.Add(exe);
        // Float 3dfx/Glide executables to the top (stable sort keeps everything else in order).
        return ordered.OrderByDescending(Is3dfxExecutable).ToList();
    }

    /// <summary>Heuristic: an executable likely built to use a 3dfx/Voodoo (Glide) card.</summary>
    internal static bool Is3dfxExecutable(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        return name.Contains("3dfx") || name.Contains("glide") || name.Contains("voodoo")
            || name.StartsWith("gl") || name.EndsWith("gl");
    }

    private void DeleteSelected() =>
        DeleteGamesConfirmed(Vm?.Games.Where(g => g.IsSelected).ToList() ?? []);

    /// <summary>Confirm, then delete. Box art is preserved on delete, so re-importing restores covers
    /// without a re-download.</summary>
    private async void DeleteGamesConfirmed(IReadOnlyList<GameTile> games)
    {
        if (games.Count == 0)
            return;
        var names = games.Count <= 3
            ? string.Join(", ", games.Select(g => g.Title))
            : $"{games.Count} games";
        if (await ConfirmDialog.ShowAsync(this, "Delete from library",
                $"Remove {names} from your library?\n\nThe box art is kept, so re-importing won't re-download it.",
                "Delete"))
            Vm!.DeleteGames(games);
    }

    // ── Drag-and-drop: a single image onto a box sets its cover; anything else imports ──────────
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp"];
    private static bool IsImageFile(string path) => ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (Vm is null || e.DataTransfer?.Contains(DataFormat.File) != true)
            return;
        var items = e.DataTransfer.TryGetFiles();
        if (items is null)
            return;
        var paths = items.Select(i => i.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)).Cast<string>().ToArray();
        if (paths.Length == 0)
            return;
        e.Handled = true;

        // A single image dropped onto a box sets that box's cover (browser-dragged image URLs are a
        // gap until the Avalonia DataTransfer text/URL formats are wired — notes/PHASE4-BACKLOG.md §A).
        if (paths.Length == 1 && IsImageFile(paths[0]) && TileAt(e.GetPosition(this)) is { } tile)
        {
            Vm.Report($"Adding box art for {tile.Title}…", busy: true);
            try { Vm.SetBoxArt(tile, await File.ReadAllBytesAsync(paths[0])); }
            catch { Vm.Report("Couldn't read the dropped image.", busy: false); }
            return;
        }

        await Vm.HandleDropAsync(paths);
    }

    // The game tile under a point (drop target), or null over empty shelf.
    private GameTile? TileAt(Point p)
    {
        var hit = this.InputHitTest(p) as Visual;
        while (hit is not null)
        {
            if (hit is Control { DataContext: GameTile t })
                return t;
            hit = hit.GetVisualParent();
        }
        return null;
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer?.Contains(DataFormat.File) == true ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    // ── Edit-mode layout calibration (dev) ───────────────────────────────────────────────────
    private sealed record LayoutEntry(string Title, double Left, double Bottom);

    private void SaveLayout()
    {
        if (Vm is null)
            return;
        var placed = Vm.Games
            .Where(t => t.IsManuallyPlaced)
            .Select(t => new LayoutEntry(t.Title, Math.Round(t.ManualLeft!.Value, 1), Math.Round(t.ManualBottom!.Value, 1)))
            .OrderBy(o => o.Bottom).ThenBy(o => o.Left)
            .ToList();
        var path = Path.Combine(Services.Paths.DataRoot, "layout.json");
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(placed, new JsonSerializerOptions { WriteIndented = true }));
            Vm.Report($"Saved {placed.Count} box positions to layout.json.", busy: false);
        }
        catch (Exception ex) { Vm.Report($"Couldn't save layout: {ex.Message}", busy: false); }
    }

    /// <summary>Re-attempt covers for games still missing one (after an art login/key change).</summary>
    public Task RefetchMissingArtAsync() => Vm?.FetchMissingArtAsync() ?? Task.CompletedTask;

    /// <summary>Launch the first game on the shelf — used by the EMUDOS_AUTOPLAY smoke hook.</summary>
    public async Task PlayFirstAsync()
    {
        if (Vm?.Games.Count > 0)
            await LaunchGameAsync(Vm.Games[0]);
    }

    /// <summary>Open the detail card for the first game — used by the EMUDOS_AUTOCARD smoke hook.</summary>
    public void OpenFirstCard()
    {
        if (Vm?.Games.Count > 0)
            OpenGameCard(Vm.Games[0]);
    }

    /// <summary>Open Preferences (first game's tab if any) — used by the EMUDOS_AUTOPREFS smoke hook.</summary>
    public void OpenPreferencesForSmoke() => OpenPreferences(Vm?.Games.Count > 0 ? Vm.Games[0] : null);

    /// <summary>
    /// Boot a game in the EmulatorWindow. Phase 3: downloads the core on first launch, resolves the
    /// gamebox, ensures a bundled CD mounts as D:, and runs on the software path. The smart
    /// executable picker, graduate-installed-game, and 3dfx hardware path are Phase 4 (backlog C/D);
    /// for now the gamebox's imported launch profile is used.
    /// </summary>
    private async Task LaunchGameAsync(GameTile tile, bool bootToDos = false, string? executableOverride = null,
                                       byte[]? loadState = null)
    {
        if (Vm is null)
            return;
        var services = Services;
        try
        {

        // The core is downloaded on demand (never bundled), so fetch it on first launch.
        if (!services.Downloads.IsInstalled(AssetManifest.DosBoxPure))
        {
            Vm.Report("Downloading DOSBox Pure core…", busy: true);
            var dl = await services.Downloads.DownloadAsync(AssetManifest.DosBoxPure);
            if (!dl.Success)
            {
                Vm.Report($"Core download failed: {dl.Error}", busy: false);
                return;
            }
        }

        var instance = services.Store.Resolve(tile.Game.GameboxPath);

        // One-time: a CD game whose whole install ended up in the writable overlay (.pure.zip) gets
        // graduated to a folder layout, so tiny config saves write in place instead of rewriting the
        // entire multi-hundred-MB overlay each time (the ~1s save hitch + cloud-sync bloat).
        if (instance.Profile.SourceMedia == SourceMediaType.Iso)
        {
            Vm.Report($"Optimizing {tile.Title} for faster saves…", busy: true);
            var graduated = await Task.Run(() => PureSave.GraduateInstalledGame(tile.Game.GameboxPath, instance.Profile));
            if (graduated is not null)
            {
                services.Store.WriteProfile(tile.Game.GameboxPath, graduated);
                if (!string.IsNullOrWhiteSpace(graduated.Launch.Executable))
                    services.Store.WriteState(tile.Game.GameboxPath,
                        services.Store.ReadState(tile.Game.GameboxPath).WithExecutable(graduated.Launch.Executable!));
                instance = instance with { Profile = graduated };
                Vm.Report($"Optimized {tile.Title} for faster saves.", busy: false);
            }
        }

        // Ensure a folder game's bundled CD mounts as D: (covers freshly-graduated disc games and any
        // folder game whose mount wasn't set up yet). Persist if it changed so it's a one-time cost.
        var withDisc = Core.Import.ImportPipeline.EnsureBundledDiscMounted(instance.Profile, instance.ContentPath);
        if (!ReferenceEquals(withDisc, instance.Profile))
        {
            services.Store.WriteProfile(tile.Game.GameboxPath, withDisc);
            instance = instance with { Profile = withDisc };
        }

        if (bootToDos)
        {
            // No game launch — configure + drop to the C: prompt so the user can run the game's SETUP.
            instance = instance with { Profile = instance.Profile with { Launch = new LaunchSpec() } };
        }
        else
        {
            // Pick the executable. Order: an explicit Run/picker choice this launch, then a program the
            // user deliberately picked before, then the last program run from DOS, then the curated
            // catalog's program when the content has it, then auto-detect (title / extender-launcher
            // .bat / largest exe), then the configured guess. The detection reads the whole content
            // folder, so it runs off the UI thread.
            var state = services.Store.ReadState(tile.Game.GameboxPath);
            var configured = instance.Profile.Launch.Executable;
            var contentDir = Path.Combine(tile.Game.GameboxPath, "content");
            var title = tile.Title;
            var chosen = executableOverride
                ?? (state.ExecutableIsUserChoice ? state.LastExecutable : null)
                ?? state.LastRunProgram
                ?? await Task.Run(async () =>
                {
                    await services.CatalogReady;
                    return services.Resolver.LaunchExecutable(contentDir, title)
                        ?? LearnedProgram(contentDir, state.LearnedExecutable)
                        ?? BestGameExecutable(contentDir, title);
                })
                ?? configured;

            if (!string.Equals(chosen, configured, StringComparison.OrdinalIgnoreCase))
                instance = instance with
                {
                    Profile = instance.Profile with { Launch = instance.Profile.Launch with { Executable = chosen } },
                };

            // Only an explicit Run-menu pick becomes the new default — and not a one-off setup program.
            if (executableOverride is not null && !IsSetupLike(executableOverride))
                services.Store.WriteState(tile.Game.GameboxPath, state.WithExecutable(executableOverride));
        }

        // Folder games write in-game saves into content/; snapshot a baseline before play so the
        // Manage window and cloud sync can tell saves from the original game files.
        if (instance.Profile.SourceMedia != SourceMediaType.Iso)
            ContentBaseline.CaptureIfMissing(instance.ContentPath, instance.SavePath);

        // 3dfx: the per-game choice overrides the global default (Default = follow global).
        bool hw3dfx = instance.Profile.Machine.Hardware3dfx switch
        {
            Core.Model.Hardware3dfxMode.On => true,
            Core.Model.Hardware3dfxMode.Off => false,
            _ => services.Settings.Hardware3dfx,
        };
        var engine = new DosBoxPureEngine(
            services.Downloads.InstalledPath(AssetManifest.DosBoxPure), services.Paths.SystemDir, hw3dfx);
        services.Library.RecordPlay(tile.Id);
        var emulator = new EmulatorWindow(engine, instance, tile.Id, loadState);
        emulator.Closed += (_, _) => _ = LearnFromSessionAsync(tile);
        emulator.Show();
        Vm.ClearStatus();
        }
        catch (Exception ex)
        {
            services.SystemLog.Info($"Launch failed: {ex}");
            Vm.Report($"Couldn't launch: {ex.Message}", busy: false);
        }
    }
}

/// <summary>Minimal ICommand wrapper so menu items can run a plain Action. (CommunityToolkit's
/// RelayCommand needs a partial-method source generator; this keeps the inline menu wiring simple.)</summary>
internal sealed class RelayAction(Action action) : System.Windows.Input.ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => action();
}
