using Jellyfin.Plugin.VoiceNarrator.Configuration;
using Jellyfin.Plugin.VoiceNarrator.Narration;
using Xunit;

namespace Jellyfin.Plugin.VoiceNarrator.Tests;

public class ScriptBuilderTests
{
    private static NarrationSubject Alien() => new(
        "Alien", 1979, false, "In space, no one can hear you scream.", "The crew of the Nostromo answers a distress signal.",
        ["Horror", "Science Fiction"], 8.2f, 93f, "R", TimeSpan.FromMinutes(117).Ticks,
        ["Ridley Scott"], ["Sigourney Weaver", "Tom Skerritt", "Veronica Cartwright", "Harry Dean Stanton"]);

    [Fact]
    public void FullScript_HasAllParts_InOrder()
    {
        var s = ScriptBuilder.Build(Alien(), new PluginConfiguration());
        Assert.Equal(
            "In space, no one can hear you scream. ... Alien, 1979. ... A horror and science fiction film, directed by Ridley Scott, " +
            "starring Sigourney Weaver, Tom Skerritt and Veronica Cartwright. ... The crew of the Nostromo answers a distress signal. ... " +
            "Rated R. Audiences give it 8.2 out of 10; critics, 93 percent.",
            s);
    }

    [Fact]
    public void Toggles_RemoveParts()
    {
        var c = new PluginConfiguration { IncludeGenres = false, IncludeCast = false, IncludeDirector = false, IncludeRatings = false };
        Assert.Equal(
            "In space, no one can hear you scream. ... Alien, 1979. ... The crew of the Nostromo answers a distress signal.",
            ScriptBuilder.Build(Alien(), c));
    }

    [Fact]
    public void Series_UsesCreatedBy_AndSpellsTvRating()
    {
        var s = Alien() with { IsSeries = true, Title = "Severance", Year = 2022, Tagline = null, Genres = ["Drama", "Mystery"], OfficialRating = "TV-MA", CriticRating = null, Directors = ["Dan Erickson"] };
        var text = ScriptBuilder.Build(s, new PluginConfiguration { IncludeRuntime = true });
        Assert.StartsWith("Severance, 2022. ... A drama and mystery series, created by Dan Erickson, starring", text, StringComparison.Ordinal);
        Assert.EndsWith("Rated T V M A. Audiences give it 8.2 out of 10.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("running", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Runtime_And_AnArticle()
    {
        var s = Alien() with { Genres = ["Action"] };
        var text = ScriptBuilder.Build(s, new PluginConfiguration { IncludeRuntime = true, CastCount = 1 });
        Assert.Contains("An action film, directed by Ridley Scott, starring Sigourney Weaver, running 1 hour 57 minutes.", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CA-14A", "Rated 14A.")]
    [InlineData("DE-12", "Rated 12.")]
    [InlineData("NC-17", "Rated N C 17.")]
    [InlineData("PG-13", "Rated P G 13.")]
    public void OfficialRating_IsSpokenCleanly(string rating, string expected)
    {
        var text = ScriptBuilder.Build(Alien() with { OfficialRating = rating, CommunityRating = null, CriticRating = null }, new PluginConfiguration());
        Assert.EndsWith(expected, text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new[] { "Horror" }, "scary")]
    [InlineData(new[] { "Drama", "Comedy" }, "happy")]
    [InlineData(new[] { "Romance" }, "romantic")]
    [InlineData(new[] { "Western" }, "action")]
    [InlineData(new[] { "Animation", "Comedy", "Sci-Fi & Fantasy" }, "happy")]
    [InlineData(new[] { "Science Fiction", "Horror" }, "action")]
    [InlineData(new[] { "Drama" }, "dramatic")]
    [InlineData(new string[0], "dramatic")]
    public void Mood_FromGenres(string[] genres, string mood) => Assert.Equal(mood, Mood.For(genres).Name);
}
