using System.Net.Http.Json;
using System.Text.Json;
using Jellyfin.Plugin.VoiceNarrator.Configuration;

namespace Jellyfin.Plugin.VoiceNarrator.Tts;

/// <summary>A voice offered in the settings.</summary>
/// <param name="Id">Value to store (voice name or id).</param>
/// <param name="Name">Display name.</param>
/// <param name="Gender">"male", "female" or "neutral".</param>
/// <param name="Description">Short description.</param>
public sealed record VoiceOption(string Id, string Name, string Gender, string Description);

/// <summary>The voices each engine offers: fixed lists for Gemini and OpenAI, the account's voices for Typecast and ElevenLabs.</summary>
public static class VoiceCatalog
{
    /// <summary>Gets Gemini's prebuilt voices.</summary>
    public static IReadOnlyList<VoiceOption> Gemini { get; } =
    [
        new("Achernar", "Achernar", "female", "soft"), new("Achird", "Achird", "male", "friendly"),
        new("Algenib", "Algenib", "male", "gravelly"), new("Algieba", "Algieba", "male", "smooth"),
        new("Alnilam", "Alnilam", "male", "firm"), new("Aoede", "Aoede", "female", "breezy"),
        new("Autonoe", "Autonoe", "female", "bright"), new("Callirrhoe", "Callirrhoe", "female", "easy-going"),
        new("Charon", "Charon", "male", "informative"), new("Despina", "Despina", "female", "smooth"),
        new("Enceladus", "Enceladus", "male", "breathy"), new("Erinome", "Erinome", "female", "clear"),
        new("Fenrir", "Fenrir", "male", "excitable"), new("Gacrux", "Gacrux", "female", "mature"),
        new("Iapetus", "Iapetus", "male", "clear"), new("Kore", "Kore", "female", "firm"),
        new("Laomedeia", "Laomedeia", "female", "upbeat"), new("Leda", "Leda", "female", "youthful"),
        new("Orus", "Orus", "male", "firm"), new("Puck", "Puck", "male", "upbeat"),
        new("Pulcherrima", "Pulcherrima", "female", "forward"), new("Rasalgethi", "Rasalgethi", "male", "informative"),
        new("Sadachbia", "Sadachbia", "male", "lively"), new("Sadaltager", "Sadaltager", "male", "knowledgeable"),
        new("Schedar", "Schedar", "male", "even"), new("Sulafat", "Sulafat", "female", "warm"),
        new("Umbriel", "Umbriel", "male", "easy-going"), new("Vindemiatrix", "Vindemiatrix", "female", "gentle"),
        new("Zephyr", "Zephyr", "female", "bright"), new("Zubenelgenubi", "Zubenelgenubi", "male", "casual"),
    ];

    /// <summary>Gets OpenAI's speech voices.</summary>
    public static IReadOnlyList<VoiceOption> OpenAi { get; } =
    [
        new("alloy", "Alloy", "neutral", "balanced"), new("ash", "Ash", "male", "clear"),
        new("ballad", "Ballad", "male", "soft, expressive"), new("cedar", "Cedar", "male", "natural"),
        new("coral", "Coral", "female", "warm"), new("echo", "Echo", "male", "resonant"),
        new("fable", "Fable", "male", "British storyteller"), new("marin", "Marin", "female", "natural"),
        new("nova", "Nova", "female", "bright"), new("onyx", "Onyx", "male", "deep"),
        new("sage", "Sage", "female", "calm"), new("shimmer", "Shimmer", "female", "light"),
        new("verse", "Verse", "male", "versatile"),
    ];

    /// <summary>Lists the voices of an engine.</summary>
    /// <param name="engine">gemini, openai, typecast or elevenlabs.</param>
    /// <param name="http">HTTP client.</param>
    /// <param name="c">Configuration (for API keys).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Voices, sorted by name.</returns>
    public static async Task<IReadOnlyList<VoiceOption>> ListAsync(string engine, HttpClient http, PluginConfiguration c, CancellationToken ct)
        => engine.ToLowerInvariant() switch
        {
            "gemini" => Gemini,
            "openai" => OpenAi,
            "typecast" => await TypecastAsync(http, c, ct).ConfigureAwait(false),
            "elevenlabs" => await ElevenLabsAsync(http, c, ct).ConfigureAwait(false),
            _ => throw new ArgumentException($"Unknown engine {engine}", nameof(engine)),
        };

    /// <summary>Reads Typecast's voice list (only voices that work with the model the plugin uses).</summary>
    /// <param name="json">Response of GET /v3/voices.</param>
    /// <returns>Voices.</returns>
    public static IReadOnlyList<VoiceOption> ParseTypecast(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<VoiceOption>();
        foreach (var v in doc.RootElement.EnumerateArray())
        {
            var models = v.TryGetProperty("models", out var m) ? m.EnumerateArray().Select(x => x.GetProperty("version").GetString()).ToList() : [];
            if (!models.Contains(TypecastEngine.Model))
            {
                continue;
            }

            var name = v.GetProperty("voice_name").TryGetProperty("eng", out var eng) ? eng.GetString() : v.GetProperty("voice_id").GetString();
            var uses = v.TryGetProperty("use_cases", out var u) && u.ValueKind == JsonValueKind.Array
                ? string.Join(", ", u.EnumerateArray().Select(x => x.GetString()).Take(2))
                : string.Empty;
            var age = v.TryGetProperty("age", out var a) ? a.GetString()?.Replace('_', ' ') : null;
            list.Add(new(
                v.GetProperty("voice_id").GetString()!,
                name ?? "?",
                v.TryGetProperty("gender", out var g) ? g.GetString() ?? "neutral" : "neutral",
                string.Join(", ", new[] { age, uses }.Where(x => !string.IsNullOrEmpty(x)))));
        }

        return list.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Reads ElevenLabs' voice list.</summary>
    /// <param name="json">Response of GET /v2/voices.</param>
    /// <returns>Voices.</returns>
    public static IReadOnlyList<VoiceOption> ParseElevenLabs(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("voices").EnumerateArray().Select(v =>
        {
            var labels = v.TryGetProperty("labels", out var l) && l.ValueKind == JsonValueKind.Object ? l : default;
            string? Label(string k) => labels.ValueKind == JsonValueKind.Object && labels.TryGetProperty(k, out var x) ? x.GetString() : null;
            var fullName = v.GetProperty("name").GetString() ?? "?";
            var dash = fullName.IndexOf(" - ", StringComparison.Ordinal);
            return new VoiceOption(
                v.GetProperty("voice_id").GetString()!,
                dash > 0 ? fullName[..dash] : fullName,
                Label("gender") ?? "neutral",
                dash > 0 ? fullName[(dash + 3)..] : string.Join(", ", new[] { Label("age"), Label("accent") }.Where(x => !string.IsNullOrEmpty(x))));
        }).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static async Task<IReadOnlyList<VoiceOption>> TypecastAsync(HttpClient http, PluginConfiguration c, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.typecast.ai/v3/voices");
        req.Headers.Add("X-API-KEY", EngineHttp.Require(c.TypecastApiKey, "Typecast API key"));
        using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return ParseTypecast(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IReadOnlyList<VoiceOption>> ElevenLabsAsync(HttpClient http, PluginConfiguration c, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.elevenlabs.io/v2/voices?page_size=100");
        req.Headers.Add("xi-api-key", EngineHttp.Require(c.ElevenLabsApiKey, "ElevenLabs API key"));
        using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return ParseElevenLabs(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }
}
