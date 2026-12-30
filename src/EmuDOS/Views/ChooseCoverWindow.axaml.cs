using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using EmuDOS.Metadata;

namespace EmuDOS.Views;

/// <summary>A cover in the picker, shown once its picture has arrived.</summary>
public sealed record CoverItem(CoverChoice Choice, Bitmap Picture)
{
    public string Title => Choice.Title;
    public string Source => Choice.Source;
}

/// <summary>Shows the covers every art source has for a title and lets the user pick one.
/// <see cref="ShowAsync"/> returns the chosen image, or null if cancelled.</summary>
public partial class ChooseCoverWindow : Window
{
    private readonly ArtService? _art;
    private readonly ObservableCollection<CoverItem> _covers = [];
    private CancellationTokenSource _search = new();
    private bool _downloading;

    public ChooseCoverWindow() => InitializeComponent();

    private ChooseCoverWindow(ArtService art, string title) : this()
    {
        _art = art;
        Title = $"Choose cover — {title}";
        SearchBox.Text = title;
        Covers.ItemsSource = _covers;
        Opened += (_, _) => _ = SearchAsync();
        Closed += (_, _) =>
        {
            _search.Cancel();
            ClearCovers();
        };
    }

    public static Task<byte[]?> ShowAsync(Window owner, ArtService art, string title) =>
        new ChooseCoverWindow(art, title).ShowDialog<byte[]?>(owner);

    private async Task SearchAsync()
    {
        var text = SearchBox.Text?.Trim();
        if (_art is null || string.IsNullOrEmpty(text))
            return;

        _search.Cancel();
        var search = _search = new CancellationTokenSource();
        ClearCovers();
        StatusText.Text = "Searching…";

        using var slots = new SemaphoreSlim(4);
        var results = await Task.WhenAll(_art.SearchCovers(text, search.Token).Select(async source =>
        {
            try
            {
                var choices = await source;
                await Task.WhenAll(choices.Select(choice => AddAsync(choice, slots, search.Token)));
                return true;
            }
            catch (Exception)
            {
                return false; // this source is unreachable; the others may answer
            }
        }));

        if (search.IsCancellationRequested)
            return;
        var missed = results.Contains(false) ? " Not every source could be reached." : "";
        StatusText.Text = (_covers.Count == 0 ? "No covers found. Try a shorter title." : $"{_covers.Count} covers found.") + missed;
    }

    private async Task AddAsync(CoverChoice choice, SemaphoreSlim slots, CancellationToken ct)
    {
        await slots.WaitAsync(ct);
        try
        {
            var picture = await Task.Run(async () =>
            {
                var bytes = await _art!.DownloadCoverAsync(choice.ThumbnailUrl, ct);
                return bytes is null ? null : Bitmap.DecodeToHeight(new MemoryStream(bytes), 380);
            }, ct);
            if (picture is null)
                return;
            if (ct.IsCancellationRequested)
                picture.Dispose();
            else
                _covers.Add(new CoverItem(choice, picture));
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // one picture that can't be read; the rest still show
        }
        finally
        {
            slots.Release();
        }
    }

    private async Task UseAsync()
    {
        if (_art is null || _downloading || Covers.SelectedItem is not CoverItem item)
            return;

        _downloading = true;
        UseButton.IsEnabled = false;
        StatusText.Text = "Downloading the cover…";
        byte[]? image = null;
        try
        {
            image = await _art.DownloadCoverAsync(item.Choice.Url, _search.Token);
        }
        catch (Exception)
        {
            // reported below
        }
        _downloading = false;

        if (image is not null)
        {
            Close(image);
            return;
        }
        StatusText.Text = "That cover couldn't be downloaded. Try again or pick another.";
        UseButton.IsEnabled = Covers.SelectedItem is not null;
    }

    private void ClearCovers()
    {
        var old = _covers.ToList();
        _covers.Clear();
        foreach (var item in old)
            item.Picture.Dispose();
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        UseButton.IsEnabled = !_downloading && Covers.SelectedItem is not null;

    private void OnSearch(object? sender, RoutedEventArgs e) => _ = SearchAsync();
    private void OnUse(object? sender, RoutedEventArgs e) => _ = UseAsync();
    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        _ = SearchAsync();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            Close(null);
    }
}
