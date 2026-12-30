using EmuDOS.Metadata;

namespace EmuDOS.Tests;

/// <summary>Titles are invented: only their shape matters.</summary>
public class TitleMatcherTests
{
    private static bool Same(string wanted, string candidate) =>
        TitleMatcher.Score(wanted, candidate) >= TitleMatcher.Accept;

    [Theory]
    [InlineData("Baron's Quest 2", "Baron's Quest II : The Lost Crown")]
    [InlineData("Barons Quest 6", "Baron's Quest VI : Home Again")]
    [InlineData("Baron's Quest 1", "Baron's Quest")]
    [InlineData("Baron's Quest 1", "Baron's Quest : The First Crown")]
    [InlineData("Harbor Patrol3", "Harbor Patrol 3 : The Smugglers")]
    [InlineData("Captain Zap Episode 2", "Captain Zap 2 - The World Explodes")]
    [InlineData("Captian Zap Episode 3 Zap Must Go", "Captain Zap 3 : Zap Must Go!")]
    [InlineData("Barons Quest Home Again Tomorrow", "Baron's Quest VI : Home Again, Tomorrow")]
    [InlineData("Sorcery VII - Crusade of the Dark Servant", "Sorcery : Crusade of the Dark Savant")]
    [InlineData("Dim Sun- Wake of the Raider ]", "Dim Sun : Wake of the Raider")]
    [InlineData("Turmoil- Quest for the Seal v1.31", "Turmoil")]
    [InlineData("Star Pilot vB2.3", "Star Pilot")]
    [InlineData("Tunnels 3d", "Tunnel 3-D")]
    [InlineData("Mars Monuments", "Mars Monuments The")]
    [InlineData("MechPilot 2 : Hired Guns", "Mech Pilot 2: Hired Guns")]
    [InlineData("Titan 2000", "Titan 2000")]
    [InlineData("Space Pilot 2", "Space Pilot II : Chapter II - The Revenge")]
    public void SameGame_Matches(string wanted, string candidate) => Assert.True(Same(wanted, candidate));

    [Theory]
    [InlineData("Baron's Quest 2", "Baron's Quest")]
    [InlineData("Baron's Quest 2", "Baron's Quest I : The First Crown")]
    [InlineData("Baron's Quest 2", "Baron's Quest III : Heir Lost")]
    [InlineData("Baron's Quest", "Baron's Quest II : The Lost Crown")]
    [InlineData("Harbor Patrol3", "Harbor Patrol : Open Season")]
    [InlineData("Harbor Patrol : In Pursuit", "Harbor Patrol : Open Season")]
    [InlineData("Harbor Patrol SWAT", "Harbor Patrol : In Pursuit of the Gang")]
    [InlineData("Barons Quest Collection", "Baron's Quest")]
    [InlineData("Titan 2000", "Titan")]
    [InlineData("Titan", "Titan 2000")]
    [InlineData("Captain Zap 1", "Captain Zap 3D")]
    [InlineData("Dungeon Lord", "Maze 3 : The Dungeon Lord")]
    [InlineData("Secret Pilot", "Nine Lives of Secret Pilot Kate")]
    [InlineData("Dragon's Quest", "Baron's Quest")]
    [InlineData("Racer 2", "Racer: Off-Road 2")]
    public void DifferentGame_DoesNotMatch(string wanted, string candidate) => Assert.False(Same(wanted, candidate));

    [Fact]
    public void CloserSpelling_Wins() =>
        Assert.True(TitleMatcher.Score("Cybermencer", "Cybermancer") > TitleMatcher.Score("Cybermencer", "CyberDancer"));

    [Fact]
    public void SearchTerms_AskForTheSeriesFirst()
    {
        Assert.Equal("Barons Quest", TitleMatcher.SearchTerms("Barons Quest 6")[0]);
        Assert.Contains("Baron's Quest", TitleMatcher.SearchTerms("Barons Quest 6"));
        Assert.Equal("Star Pilot", TitleMatcher.SearchTerms("Star Pilot II- The Kin")[0]);
    }
}

public class LibretroThumbnailsTests
{
    private static readonly string[] Files =
    [
        "Baron's Quest.png", "Baron's Quest II_ The Lost Crown.png", "Baron's Quest III - Heir Lost.png",
        "Captain Zap_ Episode 1_ Lift-off.png", "Racer 2097 (1994).png", "Racer 2097.png",
    ];

    [Theory]
    [InlineData("Barons Quest 2", "Baron's Quest II_ The Lost Crown.png")]
    [InlineData("Baron's Quest 3", "Baron's Quest III - Heir Lost.png")]
    [InlineData("Baron's Quest 1", "Baron's Quest.png")]
    [InlineData("Captain Zap 1", "Captain Zap_ Episode 1_ Lift-off.png")]
    [InlineData("Racer 2097", "Racer 2097.png")]
    [InlineData("Baron's Quest 4", null)]
    public void PicksTheRightEntry(string title, string? file) =>
        Assert.Equal(file, LibretroThumbnailsClient.BestMatch(title, Files));

    [Fact]
    public void ThePickerOffersTheWholeSeriesWithTheClosestTitleFirst()
    {
        Assert.Equal(
            ["Baron's Quest.png", "Baron's Quest III - Heir Lost.png", "Baron's Quest II_ The Lost Crown.png"],
            LibretroThumbnailsClient.Matches("Baron's Quest", Files));
        Assert.Empty(LibretroThumbnailsClient.Matches("", Files));
    }
}
