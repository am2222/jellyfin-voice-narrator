using Jellyfin.Plugin.VoiceNarrator.Configuration;
using Jellyfin.Plugin.VoiceNarrator.Narration;
using Xunit;

namespace Jellyfin.Plugin.VoiceNarrator.Tests;

public class NarrationOrderTests
{
    private static NarrationSubject Alien() => new(
        "Alien", 1979, false, "In space, no one can hear you scream.", "The crew of the Nostromo answers a distress signal.",
        ["Horror", "Science Fiction"], 8.2f, 93f, "R", TimeSpan.FromMinutes(117).Ticks,
        ["Ridley Scott"], ["Sigourney Weaver", "Tom Skerritt", "Veronica Cartwright"]);

    private static string Build(string order) => ScriptBuilder.Build(Alien(), new PluginConfiguration { NarrationOrder = order });

    [Fact]
    public void NameGenreYear()
        => Assert.Equal("Alien. ... A horror and science fiction film. ... Released in 1979.", Build("name -> genre -> year"));

    [Fact]
    public void NameYearDescriptionCast()
        => Assert.Equal(
            "Alien, 1979. ... The crew of the Nostromo answers a distress signal. ... Starring Sigourney Weaver, Tom Skerritt and Veronica Cartwright.",
            Build("name, year, description, cast"));

    [Fact]
    public void AdjacentDetails_JoinIntoOneSentence()
        => Assert.Equal(
            "Directed by Ridley Scott, a horror and science fiction film, starring Sigourney Weaver, Tom Skerritt and Veronica Cartwright.",
            Build("director, genres, cast"));

    [Fact]
    public void ScoresBeforeRating_StaySeparate()
        => Assert.Equal("Audiences give it 8.2 out of 10; critics, 93 percent. ... Rated R.", Build("scores, rating"));

    [Fact]
    public void Series_YearOnItsOwn()
    {
        var got = ScriptBuilder.Build(Alien() with { IsSeries = true }, new PluginConfiguration { NarrationOrder = "overview, year" });
        Assert.Equal("The crew of the Nostromo answers a distress signal. ... First aired in 1979.", got);
    }

    [Theory]
    [InlineData("")]
    [InlineData("nonsense, words")]
    public void EmptyOrUnknown_UsesTheDefault(string order)
        => Assert.Equal(ScriptBuilder.ParseOrder(ScriptBuilder.DefaultOrder), ScriptBuilder.ParseOrder(order));

    [Fact]
    public void Parse_AcceptsArrowsAliasesAndRepeats()
        => Assert.Equal(["title", "genres", "year"], ScriptBuilder.ParseOrder("Name->Ganra=>YEAR, name"));

    [Fact]
    public void MissingData_IsSkippedQuietly()
    {
        var got = ScriptBuilder.Build(Alien() with { Tagline = null, Directors = [] }, new PluginConfiguration { NarrationOrder = "tagline, title, director, cast" });
        Assert.Equal("Alien. ... Starring Sigourney Weaver, Tom Skerritt and Veronica Cartwright.", got);
    }
}
