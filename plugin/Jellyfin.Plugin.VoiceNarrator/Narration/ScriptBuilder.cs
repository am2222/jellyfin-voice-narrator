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

    /// <summary>The parts, in the default order: today's trailer-style narration.</summary>
    public const string DefaultOrder = "tagline, title, year, genres, director, cast, runtime, overview, rating, scores";

    // Names people may use for each part.
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["tagline"] = "tagline", ["slogan"] = "tagline",
        ["title"] = "title", ["name"] = "title",
        ["year"] = "year", ["date"] = "year",
        ["genres"] = "genres", ["genre"] = "genres", ["ganra"] = "genres",
        ["director"] = "director", ["directors"] = "director", ["creator"] = "director", ["creators"] = "director",
        ["cast"] = "cast", ["actors"] = "cast", ["starring"] = "cast",
        ["runtime"] = "runtime", ["length"] = "runtime", ["duration"] = "runtime",
        ["overview"] = "overview", ["description"] = "overview", ["plot"] = "overview", ["summary"] = "overview", ["story"] = "overview",
        ["rating"] = "rating", ["age"] = "rating", ["certification"] = "rating",
        ["scores"] = "scores", ["score"] = "scores", ["points"] = "scores", ["ratings"] = "scores",
    };

    // Parts that join into one "A horror film, directed by X, starring Y" sentence when next to each other.
    private static readonly HashSet<string> Descriptive = ["genres", "director", "cast", "runtime"];

    /// <summary>Reads a narration order such as "title -> year -> overview -> cast".</summary>
    /// <param name="order">Part names separated by commas, arrows or spaces; empty for the default.</param>
    /// <returns>Known part names, in order, without repeats.</returns>
    public static IReadOnlyList<string> ParseOrder(string? order)
    {
        var parts = (string.IsNullOrWhiteSpace(order) ? DefaultOrder : order)
            .Split([',', '>', '|', ';', ' ', '\n', '\t', '-', '='], StringSplitOptions.RemoveEmptyEntries)
            .Select(p => Aliases.TryGetValue(p.Trim(), out var name) ? name : null)
            .OfType<string>()
            .Distinct()
            .ToList();
        return parts.Count > 0 ? parts : ParseOrder(DefaultOrder);
    }

    /// <summary>Builds the narration text.</summary>
    /// <param name="s">Subject.</param>
    /// <param name="c">Configuration.</param>
    /// <returns>Script.</returns>
    public static string Build(NarrationSubject s, PluginConfiguration c)
    {
        var inv = CultureInfo.InvariantCulture;

        // Each part's words, or null when there is nothing to say (or it is turned off).
        string? Text(string part) => part switch
        {
            "tagline" => string.IsNullOrWhiteSpace(s.Tagline) ? null : EndSentence(s.Tagline!.Trim()),
            "title" => s.Title,
            "year" => s.Year?.ToString(inv),
            "genres" => c.IncludeGenres && s.Genres.Count > 0 ? JoinAnd(s.Genres.Take(3).Select(g => g.ToLowerInvariant()).ToList()) : null,
            "director" => c.IncludeDirector && s.Directors.Count > 0 ? JoinAnd(s.Directors.Take(2).ToList()) : null,
            "cast" => c.IncludeCast && c.CastCount > 0 && s.Cast.Count > 0 ? JoinAnd(s.Cast.Take(c.CastCount).ToList()) : null,
            "runtime" => c.IncludeRuntime && !s.IsSeries && s.RunTimeTicks is long ticks ? Duration(TimeSpan.FromTicks(ticks)) : null,
            "overview" => string.IsNullOrWhiteSpace(s.Overview) ? null : s.Overview!.Trim(),
            "rating" => c.IncludeRatings && !string.IsNullOrWhiteSpace(s.OfficialRating) ? SpellRating(s.OfficialRating!) : null,
            "scores" => c.IncludeRatings ? Scores(s) : null,
            _ => null,
        };

        var present = ParseOrder(c.NarrationOrder).Select(p => (Part: p, Text: Text(p))).Where(x => x.Text is not null).ToList();
        var sentences = new List<string>();
        for (var i = 0; i < present.Count; i++)
        {
            var (part, text) = present[i];
            string? Next(string name) => i + 1 < present.Count && present[i + 1].Part == name ? present[i + 1].Text : null;

            if (part == "title" && Next("year") is { } year)
            {
                sentences.Add($"{text}, {year}.");
                i++;
            }
            else if (part == "year")
            {
                sentences.Add(s.IsSeries ? $"First aired in {text}." : $"Released in {text}.");
            }
            else if (Descriptive.Contains(part))
            {
                // "A horror and science fiction film, directed by Ridley Scott, starring A, B and C."
                var sb = new StringBuilder();
                for (; i < present.Count && Descriptive.Contains(present[i].Part); i++)
                {
                    var first = sb.Length == 0;
                    var t = present[i].Text!;
                    sb.Append(first ? string.Empty : ", ").Append(present[i].Part switch
                    {
                        "genres" => $"{(first ? Article(t) : Article(t).ToLowerInvariant())} {t} {(s.IsSeries ? "series" : "film")}",
                        "director" => (s.IsSeries ? "created by " : "directed by ") + t,
                        "cast" => "starring " + t,
                        _ => "running " + t,
                    });
                }

                i--;
                sentences.Add(char.ToUpperInvariant(sb[0]) + sb.ToString(1, sb.Length - 1) + ".");
            }
            else if (part == "rating")
            {
                // "Rated R. Audiences give it 8.2 out of 10." reads as one beat.
                sentences.Add(Next("scores") is { } scores ? $"Rated {text}. {scores}" : $"Rated {text}.");
                if (Next("scores") is not null)
                {
                    i++;
                }
            }
            else
            {
                sentences.Add(part == "title" ? EndSentence(text!) : text!);
            }
        }

        return string.Join(Pause, sentences);
    }

    private static string? Scores(NarrationSubject s)
    {
        var inv = CultureInfo.InvariantCulture;
        var scores = new List<string>();
        if (s.CommunityRating is float cr && cr > 0)
        {
            scores.Add($"audiences give it {cr.ToString("0.#", inv)} out of 10");
        }

        if (s.CriticRating is float crit && crit > 0)
        {
            scores.Add($"critics, {crit.ToString("0", inv)} percent");
        }

        if (scores.Count == 0)
        {
            return null;
        }

        var sentence = string.Join("; ", scores);
        return char.ToUpperInvariant(sentence[0]) + sentence[1..] + ".";
    }

    private static string Duration(TimeSpan t) =>
        t.Hours > 0 ? $"{t.Hours} hour{(t.Hours == 1 ? string.Empty : "s")} {t.Minutes} minutes" : $"{t.Minutes} minutes";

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
