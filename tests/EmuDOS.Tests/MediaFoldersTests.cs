using EmuDOS.Core.Library;

namespace EmuDOS.Tests;

public class MediaFoldersTests
{
    private static string Temp(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "emudos-mediafolders-" + Guid.NewGuid().ToString("N"), name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void A_chosen_folder_receives_the_capture()
    {
        var chosen = Temp("Desktop");
        Assert.Equal(chosen + "/", MediaFolders.ForCapture(chosen + "/", "/data/EmuDOS/Videos", "/box/media/videos"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("/data/EmuDOS/Videos")]
    [InlineData("/data/EmuDOS/Videos/")]
    public void No_choice_or_the_old_default_uses_the_gamebox(string? setting)
    {
        Assert.Equal("/box/media/videos", MediaFolders.ForCapture(setting, "/data/EmuDOS/Videos", "/box/media/videos"));
    }

    [Fact]
    public void A_tilde_folder_expands_to_home()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(home + "/Videos/EmuDOS", MediaFolders.ForCapture("~/Videos/EmuDOS", "/data/EmuDOS/Videos", "/box"));
    }

    [Fact]
    public void Listing_merges_the_gamebox_and_this_games_files_in_the_chosen_folder()
    {
        var box = Temp("videos");
        var chosen = Temp("Desktop");
        const string title = "Terra Nova : Strike Force Centauri";
        var inBox = Path.Combine(box, MediaFolders.FileName(title, new DateTime(2026, 12, 3, 14, 39, 51), ".mp4"));
        var mine = Path.Combine(chosen, MediaFolders.FileName(title, new DateTime(2026, 12, 3, 15, 0, 0), ".mp4"));
        var other = Path.Combine(chosen, MediaFolders.FileName("Terra Nova", new DateTime(2026, 12, 3, 15, 0, 0), ".mp4"));
        var unrelated = Path.Combine(chosen, "holiday.mp4");
        foreach (var f in new[] { inBox, mine, other, unrelated })
            File.WriteAllBytes(f, [0]);
        File.SetLastWriteTimeUtc(inBox, new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(mine, new DateTime(2026, 12, 3, 11, 0, 0, DateTimeKind.Utc));

        var list = MediaFolders.ListForGame(chosen, "/data/EmuDOS/Videos", box, title, ".mp4");

        Assert.Equal([mine, inBox], list);
    }

    [Fact]
    public void Listing_without_a_chosen_folder_is_the_gamebox_only()
    {
        var box = Temp("shots");
        var shot = Path.Combine(box, "X 2026-12-03 10-00-00.png");
        File.WriteAllBytes(shot, [0]);
        Assert.Equal([shot], MediaFolders.ListForGame("", "/data/EmuDOS/Screenshots", box, "X", ".png"));
    }
}
