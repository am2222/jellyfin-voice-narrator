using System.Globalization;
using System.Text;
using Jellyfin.Plugin.VoiceNarrator.Configuration;

namespace Jellyfin.Plugin.VoiceNarrator.Narration;

/// <summary>Metadata the narration is written from.</summary>
/// <param name="Title">Title.</param>
/// <param name="Year">Production year.</param>
/// <param name="IsSeries">True for a series, false for a movie.</param>
/// <param name="Tagline">Tagline.</param>
/// <param name="Overview">Plot overview.</param>
/// <param name="Genres">Genres.</param>
/// <param name="CommunityRating">Audience score, 0-10.</param>
/// <param name="CriticRating">Critic score, 0-100.</param>
/// <param name="OfficialRating">Age rating such as PG-13.</param>
/// <param name="RunTimeTicks">Runtime in ticks.</param>
/// <param name="Directors">Directors (or creators).</param>
/// <param name="Cast">Actors in billing order.</param>
public sealed record NarrationSubject(
    string Title,
    int? Year,
    bool IsSeries,
    string? Tagline,
    string? Overview,
    IReadOnlyList<string> Genres,
    float? CommunityRating,
    float? CriticRating,
    string? OfficialRating,
    long? RunTimeTicks,
    IReadOnlyList<string> Directors,
    IReadOnlyList<string> Cast);

/// <summary>Turns item metadata into a short trailer-style script.</summary>
public static class ScriptBuilder
{
    private const string Pause = " ... ";

    // Two-letter rating heads that are part of the rating, not a country code.
    private static readonly HashSet<string> NonCountryPrefixes = ["PG", "TV", "NC"];

    /// <summary>Builds the narration text.</summary>
    /// <param name="s">Subject.</param>
    /// <param name="c">Configuration.</param>
    /// <returns>Script.</returns>
    public static string Build(NarrationSubject s, PluginConfiguration c)
    {
        var inv = CultureInfo.InvariantCulture;
        var parts = new List<string>();

        if (!string.IsNullOrWhiteSpace(s.Tagline))
        {
            parts.Add(EndSentence(s.Tagline!.Trim()));
        }

        parts.Add(s.Year is int y ? $"{s.Title}, {y.ToString(inv)}." : $"{s.Title}.");

        // "A horror and science fiction film, directed by Ridley Scott, starring A, B and C."
        var intro = new StringBuilder();
        var kind = s.IsSeries ? "series" : "film";
        var genres = c.IncludeGenres ? s.Genres.Take(3).Select(g => g.ToLowerInvariant()).ToList() : [];
        intro.Append(genres.Count > 0 ? $"{Article(genres[0])} {JoinAnd(genres)} {kind}" : $"A {kind}");
        if (c.IncludeDirector && s.Directors.Count > 0)
        {
            intro.Append(s.IsSeries ? ", created by " : ", directed by ").Append(JoinAnd(s.Directors.Take(2).ToList()));
        }

        if (c.IncludeCast && c.CastCount > 0 && s.Cast.Count > 0)
        {
            intro.Append(", starring ").Append(JoinAnd(s.Cast.Take(c.CastCount).ToList()));
        }

        if (c.IncludeRuntime && s.RunTimeTicks is long ticks && !s.IsSeries)
        {
            var t = TimeSpan.FromTicks(ticks);
            intro.Append(", running ").Append(t.Hours > 0 ? $"{t.Hours} hour{(t.Hours == 1 ? string.Empty : "s")} {t.Minutes} minutes" : $"{t.Minutes} minutes");
        }

        if (genres.Count > 0 || intro.Length > $"A {kind}".Length)
        {
            parts.Add(intro.Append('.').ToString());
        }

        if (!string.IsNullOrWhiteSpace(s.Overview))
        {
            parts.Add(s.Overview!.Trim());
        }

        if (c.IncludeRatings)
        {
            var scores = new List<string>();
            if (s.CommunityRating is float cr && cr > 0)
            {
                scores.Add($"audiences give it {cr.ToString("0.#", inv)} out of 10");
            }

            if (s.CriticRating is float crit && crit > 0)
            {
                scores.Add($"critics, {crit.ToString("0", inv)} percent");
            }

            var rating = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(s.OfficialRating))
            {
                rating.Append("Rated ").Append(SpellRating(s.OfficialRating!)).Append(scores.Count > 0 ? ". " : ".");
            }

            if (scores.Count > 0)
            {
                var sentence = string.Join("; ", scores);
                rating.Append(char.ToUpperInvariant(sentence[0])).Append(sentence.AsSpan(1)).Append('.');
            }

            if (rating.Length > 0)
            {
                parts.Add(rating.ToString());
            }
        }

        return string.Join(Pause, parts);
    }

    private static string EndSentence(string s) => s.EndsWith('.') || s.EndsWith('!') || s.EndsWith('?') ? s : s + ".";

    private static string Article(string word) => "aeiou".Contains(char.ToLowerInvariant(word[0]), StringComparison.Ordinal) ? "An" : "A";

    private static string JoinAnd(IReadOnlyList<string> items) => items.Count switch
    {
        0 => string.Empty,
        1 => items[0],
        _ => string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1],
    };

    // "PG-13" reads as "P G 13"; "TV-MA" as "T V M A"; country prefixes ("CA-14A", "DE-12") are dropped.
    private static string SpellRating(string r)
    {
        var dash = r.IndexOf('-', StringComparison.Ordinal);
        if (dash == 2 && r.Length > 3 && !NonCountryPrefixes.Contains(r[..2].ToUpperInvariant()))
        {
            r = r[3..];
        }

        var tail = r.Contains('-', StringComparison.Ordinal) ? r[(r.LastIndexOf('-') + 1)..] : r;
        var head = r.Contains('-', StringComparison.Ordinal) ? r[..r.LastIndexOf('-')] : string.Empty;
        string Spell(string x) => x.All(char.IsLetter) && x.Length <= 4 && x.Length > 1 ? string.Join(' ', x.ToCharArray()) : x;
        return head.Length > 0 ? $"{Spell(head)} {Spell(tail)}" : Spell(tail);
    }
}
