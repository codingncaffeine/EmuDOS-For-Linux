using EmuDOS.Metadata;

namespace EmuDOS.Tests;

public class LibraryCheckupTests
{
    private static CheckupGame Game(long id, string title, string folder, params string[] files) =>
        new(id, title, folder, files.Length > 0 ? files : ["GAME.EXE"]);

    [Theory]
    [InlineData("Star Racer", "Star Racer 2 - Collection", "Star Racer 2 - Collection")]
    [InlineData("Dungeon- The Lost Hall v1.31", "Dungeon- The Lost Hall v1.31", "Dungeon: The Lost Hall")]
    [InlineData("Dungeon ]", "Dungeon ]", "Dungeon")]
    [InlineData("Dungeon Works , Compilation]", "x", "Dungeon Works")]
    public void A_wrong_title_gets_a_better_one(string title, string folder, string expected)
    {
        var finding = Assert.Single(LibraryCheckup.Run([Game(1, title, folder)]));
        Assert.Equal((CheckupKind.WrongTitle, expected), (finding.Kind, finding.Suggestion));
    }

    [Theory]
    [InlineData("Star Racer II", "Star Racer 2")]
    [InlineData("Star Racer", "Star Racer 1")]
    [InlineData("X-Fighter", "XF2")]
    [InlineData("Star Racer [Demo]", "Star Racer")]
    public void A_good_title_is_left_alone(string title, string folder) =>
        Assert.Empty(LibraryCheckup.Run([Game(1, title, folder)]));

    [Fact]
    public void Copies_are_listed_together_but_a_mislabeled_sequel_is_not_a_copy()
    {
        var findings = LibraryCheckup.Run(
            [Game(1, "Star Racer", "Star Racer"), Game(2, "Star Racer", "Star Racer 2"), Game(3, "Star racer", "Star Racer CD")]);

        Assert.Equal([1L, 3L], findings.Where(f => f.Kind == CheckupKind.SameTitle).Select(f => f.GameId));
        Assert.Equal(2, Assert.Single(findings, f => f.Kind == CheckupKind.WrongTitle).GameId);
    }

    [Fact]
    public void Two_records_of_one_folder_are_never_offered_as_copies() =>
        Assert.Empty(LibraryCheckup.Run([Game(1, "Star Racer", "Star Racer"), Game(2, "Star Racer", "Star Racer")]));

    [Fact]
    public void An_entry_without_anything_to_start_is_not_a_game()
    {
        var findings = LibraryCheckup.Run(
            [Game(1, "Sound Files", "Sound Files", "A.ROM", "B.ROM"), Game(2, "Disc Game", "Disc Game", "GAME.CUE", "GAME.BIN")]);
        Assert.Equal((CheckupKind.NotAGame, 1L), (Assert.Single(findings).Kind, findings[0].GameId));
    }

    [Fact]
    public void Only_an_installer_means_not_installed_until_a_program_is_known()
    {
        var game = Game(1, "Star Racer", "Star Racer", "INSTALL.EXE", "DATA.1");
        Assert.Equal(CheckupKind.NotInstalled, Assert.Single(LibraryCheckup.Run([game])).Kind);
        Assert.Empty(LibraryCheckup.Run([game with { HasInstalledProgram = true }]));
        Assert.Empty(LibraryCheckup.Run([game with { ProgramIsKnown = true }]));
    }

    [Fact]
    public void Removing_a_copy_also_clears_the_one_that_is_left()
    {
        static CheckupRow Row(long id, string group) =>
            new(new CheckupFinding(CheckupKind.SameTitle, id, group, group, Group: group), "", "");
        var rows = new[] { Row(1, "a"), Row(2, "a"), Row(3, "b"), Row(4, "b"), Row(5, "b") };
        var list = new CheckupList([new CheckupSection(CheckupKind.SameTitle, "", "", new(rows))]);

        list.Done(rows[0]);
        Assert.Equal([3L, 4L, 5L], list.Sections[0].Rows.Select(r => r.Finding.GameId));
        list.Done(rows[2]);
        Assert.Equal([4L, 5L], list.Sections[0].Rows.Select(r => r.Finding.GameId));
        list.Done(rows[3]);
        Assert.Empty(list.Sections);
    }
}
