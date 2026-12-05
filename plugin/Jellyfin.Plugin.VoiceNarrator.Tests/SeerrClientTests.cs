using System.Net;
using System.Text;
using Jellyfin.Plugin.VoiceNarrator.Configuration;
using Jellyfin.Plugin.VoiceNarrator.Narration;
using Jellyfin.Plugin.VoiceNarrator.Seerr;
using Xunit;

namespace Jellyfin.Plugin.VoiceNarrator.Tests;

public class SeerrClientTests
{
    // Shapes follow seerr-api.yml (MediaRequest, MediaInfo, MovieDetails, TvDetails).
    private const string Requests = """
    {"pageInfo":{"pages":1},"results":[
      {"id":1,"status":2,"type":"movie","media":{"tmdbId":603,"status":3,"mediaType":"movie"}},
      {"id":2,"status":1,"type":"tv","media":{"tmdbId":1399,"status":2,"mediaType":"tv"}},
      {"id":3,"status":2,"type":"movie","media":{"tmdbId":550,"status":5,"mediaType":"movie"}},
      {"id":4,"status":3,"type":"movie","media":{"tmdbId":13,"status":2,"mediaType":"movie"}},
      {"id":5,"status":2,"type":"movie","media":{"tmdbId":603,"status":3,"mediaType":"movie"}}
    ]}
    """;

    private const string Movie = """
    {"id":603,"title":"The Matrix","releaseDate":"1999-03-30","tagline":"Welcome to the Real World.",
     "overview":"A hacker learns the truth.","genres":[{"id":28,"name":"Action"},{"id":878,"name":"Science Fiction"}],
     "voteAverage":8.2,"runtime":136,
     "credits":{"cast":[{"name":"Laurence Fishburne","order":1},{"name":"Keanu Reeves","order":0}],
                "crew":[{"name":"Lana Wachowski","job":"Director"},{"name":"Lilly Wachowski","job":"Director"},{"name":"Joel Silver","job":"Producer"}]},
     "releases":{"results":[{"iso_3166_1":"DE","release_dates":[{"certification":"16"}]},
                            {"iso_3166_1":"US","release_dates":[{"certification":""},{"certification":"R"}]}]}}
    """;

    private const string Tv = """
    {"id":1399,"name":"Game of Thrones","firstAirDate":"2011-04-17","overview":"Seven kingdoms.",
     "genres":[{"name":"Drama"}],"voteAverage":8.4,"createdBy":[{"name":"David Benioff"}],
     "credits":{"cast":[{"name":"Emilia Clarke","order":0}],"crew":[]},
     "contentRatings":{"results":[{"iso_3166_1":"US","rating":"TV-MA"}]}}
    """;

    private static SeerrClient Client(out List<string> calls)
    {
        var log = new List<string>();
        calls = log;
        var handler = new StubHandler(req =>
        {
            log.Add(req.RequestUri!.PathAndQuery);
            Assert.Equal("secret", req.Headers.GetValues("X-Api-Key").Single());
            var path = req.RequestUri!.AbsolutePath;
            return path switch
            {
                "/api/v1/request" => Requests,
                "/api/v1/movie/603" => Movie,
                "/api/v1/tv/1399" => Tv,
                _ => throw new InvalidOperationException(path),
            };
        });
        return new SeerrClient(new HttpClient(handler), "http://seerr:5055/", "secret");
    }

    [Fact]
    public async Task Upcoming_SkipsAvailableDeclinedAndDuplicates()
    {
        var upcoming = await Client(out var calls).GetUpcomingAsync(500, CancellationToken.None);
        Assert.Equal(["movie-603", "tv-1399"], upcoming.Select(u => u.Key));
        Assert.StartsWith("/api/v1/request?take=50&skip=0", calls[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task MovieDetails_MapToSubject()
    {
        var s = await Client(out _).GetSubjectAsync(new SeerrRequestedMedia("movie", 603), CancellationToken.None);
        Assert.Equal("The Matrix", s.Title);
        Assert.Equal(1999, s.Year);
        Assert.False(s.IsSeries);
        Assert.Equal("R", s.OfficialRating);
        Assert.Equal(["Lana Wachowski", "Lilly Wachowski"], s.Directors);
        Assert.Equal(["Keanu Reeves", "Laurence Fishburne"], s.Cast);
        Assert.Equal(8.2f, s.CommunityRating);
        Assert.Equal("action", Mood.For(s.Genres).Name);

        var text = ScriptBuilder.Build(s, new PluginConfiguration());
        Assert.StartsWith("Welcome to the Real World. ... The Matrix, 1999. ... An action and science fiction film, directed by Lana Wachowski and Lilly Wachowski, starring Keanu Reeves and Laurence Fishburne.", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TvDetails_UseCreatorsAndContentRating()
    {
        var s = await Client(out _).GetSubjectAsync(new SeerrRequestedMedia("tv", 1399), CancellationToken.None);
        Assert.True(s.IsSeries);
        Assert.Equal("Game of Thrones", s.Title);
        Assert.Equal(2011, s.Year);
        Assert.Equal("TV-MA", s.OfficialRating);
        Assert.Equal(["David Benioff"], s.Directors);
    }

    [Fact]
    public void Store_RoundTripsAndPrunes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "narrator-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new PregeneratedStore(dir);
            store.Save("movie-603", new PregeneratedEntry("The Matrix", "text", "action", "typecast", "mp3", DateTime.UtcNow), new Tts.SpeechAudio([1, 2, 3], "mp3"));
            var got = store.TryGet("movie-603");
            Assert.NotNull(got);
            Assert.Equal([1, 2, 3], got!.Value.Audio.Data);
            Assert.Equal(0, store.Prune(TimeSpan.FromDays(1)));
            File.SetLastWriteTimeUtc(Path.Combine(dir, "movie-603.json"), DateTime.UtcNow.AddDays(-200));
            Assert.Equal(1, store.Prune(TimeSpan.FromDays(180)));
            Assert.False(store.Contains("movie-603"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(respond(request), Encoding.UTF8, "application/json") });
    }
}
