using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.VoiceNarrator.Narration;

namespace Jellyfin.Plugin.VoiceNarrator.Seerr;

/// <summary>A requested title that is not in the library yet.</summary>
/// <param name="MediaType">"movie" or "tv".</param>
/// <param name="TmdbId">TMDB id.</param>
public sealed record SeerrRequestedMedia(string MediaType, int TmdbId)
{
    /// <summary>Gets the cache key, e.g. "movie-603".</summary>
    public string Key => $"{MediaType}-{TmdbId}";
}

/// <summary>Minimal Seerr (Overseerr/Jellyseerr) API client: X-Api-Key auth, /api/v1.</summary>
public sealed class SeerrClient
{
    private const int MediaStatusPartiallyAvailable = 4; // this and above: in the library already, blocklisted or deleted.
    private const int RequestDeclined = 3;
    private const int RequestFailed = 4;

    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string _apiKey;

    /// <summary>Initializes a new instance of the <see cref="SeerrClient"/> class.</summary>
    /// <param name="http">HTTP client.</param>
    /// <param name="baseUrl">Seerr URL, e.g. http://seerr:5055.</param>
    /// <param name="apiKey">Seerr API key (Settings → General).</param>
    public SeerrClient(HttpClient http, string baseUrl, string apiKey)
    {
        _http = http;
        _baseUrl = baseUrl.TrimEnd('/');
        _apiKey = apiKey;
    }

    /// <summary>Gets requested titles that are pending or downloading, newest request first.</summary>
    /// <param name="maxRequests">Max requests to scan.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Distinct titles.</returns>
    public async Task<IReadOnlyList<SeerrRequestedMedia>> GetUpcomingAsync(int maxRequests, CancellationToken ct)
    {
        var found = new List<SeerrRequestedMedia>();
        var seen = new HashSet<string>();
        const int Page = 50;
        for (var skip = 0; skip < maxRequests; skip += Page)
        {
            var page = await GetAsync<RequestPage>($"/api/v1/request?take={Page}&skip={skip}&filter=all&sort=added&sortDirection=desc", ct).ConfigureAwait(false);
            foreach (var r in page?.Results ?? [])
            {
                if (r.Media is not { TmdbId: > 0 } m || r.Status is RequestDeclined or RequestFailed || m.Status >= MediaStatusPartiallyAvailable)
                {
                    continue;
                }

                var item = new SeerrRequestedMedia(m.MediaType ?? r.Type ?? "movie", m.TmdbId);
                if (seen.Add(item.Key))
                {
                    found.Add(item);
                }
            }

            if ((page?.Results?.Count ?? 0) < Page)
            {
                break;
            }
        }

        return found;
    }

    /// <summary>Gets narration metadata for a movie or series.</summary>
    /// <param name="media">Requested title.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Subject.</returns>
    public async Task<NarrationSubject> GetSubjectAsync(SeerrRequestedMedia media, CancellationToken ct)
    {
        var d = await GetAsync<Details>($"/api/v1/{media.MediaType}/{media.TmdbId}", ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Seerr returned nothing for {media.Key}");
        var isSeries = media.MediaType == "tv";
        var date = isSeries ? d.FirstAirDate : d.ReleaseDate;
        int? year = date is { Length: >= 4 } && int.TryParse(date.AsSpan(0, 4), out var y) ? y : null;

        string? certification = isSeries
            ? PickRating(d.ContentRatings?.Results?.Select(r => (r.Country, r.Rating)))
            : PickRating(d.Releases?.Results?.Select(r => (r.Country, r.ReleaseDates?.Select(x => x.Certification).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c)))));

        var directors = isSeries
            ? (d.CreatedBy ?? []).Select(c => c.Name).ToList()
            : (d.Credits?.Crew ?? []).Where(c => c.Job == "Director").Select(c => c.Name).ToList();

        return new NarrationSubject(
            (isSeries ? d.Name : d.Title) ?? $"{media.Key}",
            year,
            isSeries,
            d.Tagline,
            d.Overview,
            (d.Genres ?? []).Select(g => g.Name).ToList(),
            d.VoteAverage is > 0 ? (float)d.VoteAverage.Value : null,
            null,
            certification,
            d.Runtime is > 0 ? TimeSpan.FromMinutes(d.Runtime.Value).Ticks : null,
            directors.Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList(),
            (d.Credits?.Cast ?? []).OrderBy(c => c.Order).Select(c => c.Name).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList());
    }

    // US rating if there is one, else the first non-empty rating.
    private static string? PickRating(IEnumerable<(string? Country, string? Rating)>? ratings)
    {
        var list = ratings?.Where(r => !string.IsNullOrWhiteSpace(r.Rating)).ToList() ?? [];
        return (list.FirstOrDefault(r => r.Country == "US").Rating ?? list.FirstOrDefault().Rating)?.Trim();
    }

    private async Task<T?> GetAsync<T>(string path, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, _baseUrl + path);
        req.Headers.Add("X-Api-Key", _apiKey);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<T>(JsonOptions, ct).ConfigureAwait(false);
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

#pragma warning disable SA1600, CS1591 // DTOs mirror the Seerr API.
    public sealed class RequestPage
    {
        public List<MediaRequest>? Results { get; set; }
    }

    public sealed class MediaRequest
    {
        public int Status { get; set; }

        public string? Type { get; set; }

        public MediaInfo? Media { get; set; }
    }

    public sealed class MediaInfo
    {
        public int TmdbId { get; set; }

        public int Status { get; set; }

        public string? MediaType { get; set; }
    }

    public sealed class Details
    {
        public string? Title { get; set; }

        public string? Name { get; set; }

        public string? ReleaseDate { get; set; }

        public string? FirstAirDate { get; set; }

        public string? Tagline { get; set; }

        public string? Overview { get; set; }

        public List<Named>? Genres { get; set; }

        public double? VoteAverage { get; set; }

        public int? Runtime { get; set; }

        public List<Named>? CreatedBy { get; set; }

        public CreditList? Credits { get; set; }

        public Releases? Releases { get; set; }

        public ContentRatings? ContentRatings { get; set; }
    }

    public sealed class Named
    {
        public string Name { get; set; } = string.Empty;
    }

    public sealed class CreditList
    {
        public List<CastMember>? Cast { get; set; }

        public List<CrewMember>? Crew { get; set; }
    }

    public sealed class CastMember
    {
        public string Name { get; set; } = string.Empty;

        public int Order { get; set; }
    }

    public sealed class CrewMember
    {
        public string Name { get; set; } = string.Empty;

        public string? Job { get; set; }
    }

    public sealed class Releases
    {
        public List<CountryRelease>? Results { get; set; }
    }

    public sealed class CountryRelease
    {
        [JsonPropertyName("iso_3166_1")]
        public string? Country { get; set; }

        [JsonPropertyName("release_dates")]
        public List<ReleaseDate>? ReleaseDates { get; set; }
    }

    public sealed class ReleaseDate
    {
        public string? Certification { get; set; }
    }

    public sealed class ContentRatings
    {
        public List<CountryRating>? Results { get; set; }
    }

    public sealed class CountryRating
    {
        [JsonPropertyName("iso_3166_1")]
        public string? Country { get; set; }

        public string? Rating { get; set; }
    }
#pragma warning restore SA1600, CS1591
}
