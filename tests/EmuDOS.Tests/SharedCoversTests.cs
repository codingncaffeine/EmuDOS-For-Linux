using EmuDOS.Core.Library;

namespace EmuDOS.Tests;

public class SharedCoversTests
{
    [Fact]
    public void FindsOneCoverUnderSeveralTitles_ButNotTwoCopiesOfAGame()
    {
        var dir = Directory.CreateTempSubdirectory("emudos-covers").FullName;
        try
        {
            string Cover(string name, string content)
            {
                var path = Path.Combine(dir, name);
                File.WriteAllText(path, content);
                return path;
            }

            (string Title, string Path)[] games =
            [
                ("Quest 1", Cover("a", "same")),
                ("Quest 2", Cover("b", "same")),
                ("Racer", Cover("c", "racer")),
                ("Racer", Cover("d", "racer")),
                ("Puzzle", Cover("e", "puzzle")),
                ("No cover", Path.Combine(dir, "missing")),
                ("No cover either", Path.Combine(dir, "missing too")),
            ];
            var shared = SharedCovers.Find(games, g => g.Title, g => g.Path);
            Assert.Equal(["Quest 1", "Quest 2"], shared.Select(g => g.Title));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
