using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Jellyfin.Plugin.VoiceNarrator.Configuration;
using Jellyfin.Plugin.VoiceNarrator.Narration;

namespace Jellyfin.Plugin.VoiceNarrator.Tts;

/// <summary>Synthesized speech. Format is "mp3" or "pcm24k" (raw s16le, 24 kHz, mono).</summary>
/// <param name="Data">Audio bytes.</param>
/// <param name="Format">Audio format.</param>
public sealed record SpeechAudio(byte[] Data, string Format);

/// <summary>The engine cannot be used right now: no key, out of credits, or rate-limited.</summary>
public sealed class EngineUnavailableException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="EngineUnavailableException"/> class.</summary>
    /// <param name="message">Reason.</param>
    public EngineUnavailableException(string message)
        : base(message)
    {
    }
}

/// <summary>A text-to-speech provider.</summary>
public interface ITtsEngine
{
    /// <summary>Gets the engine name used in EngineOrder.</summary>
    string Name { get; }

    /// <summary>Synthesizes speech.</summary>
    /// <param name="http">HTTP client.</param>
    /// <param name="text">Script.</param>
    /// <param name="mood">Mood.</param>
    /// <param name="c">Configuration.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Audio.</returns>
    Task<SpeechAudio> SynthesizeAsync(HttpClient http, string text, Mood mood, PluginConfiguration c, CancellationToken ct);
}

/// <summary>Shared HTTP helpers.</summary>
internal static class EngineHttp
{
    public static string Require(string? value, string what) =>
        string.IsNullOrWhiteSpace(value) ? throw new EngineUnavailableException($"{what} not set") : value.Trim();

    public static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpRequestMessage req, string engine, CancellationToken ct)
    {
        var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.IsSuccessStatusCode)
        {
            return resp;
        }

        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var status = resp.StatusCode;
        var code = (int)status;
        resp.Dispose();
        var snippet = body.Length > 300 ? body[..300] : body;
        if (code is 401 or 402 or 403 or 429 || body.Contains("quota", StringComparison.OrdinalIgnoreCase))
        {
            throw new EngineUnavailableException($"{engine} HTTP {code}: {snippet}");
        }

        throw new HttpRequestException($"{engine} HTTP {code}: {snippet}", null, status);
    }
}

/// <summary>Google Gemini TTS: the mood's voice reads the script; returns raw PCM.</summary>
public sealed class GeminiEngine : ITtsEngine
{
    /// <inheritdoc />
    public string Name => "gemini";

    /// <inheritdoc />
    public async Task<SpeechAudio> SynthesizeAsync(HttpClient http, string text, Mood mood, PluginConfiguration c, CancellationToken ct)
    {
        var key = EngineHttp.Require(c.GeminiApiKey, "Gemini API key");
        var body = new
        {
            // Only the script: Gemini TTS reads prose directions aloud ("Read this like...") and rejects a
            // system instruction, so the mood comes from the voice picked for it.
            contents = new[] { new { parts = new[] { new { text } } } },
            generationConfig = new
            {
                responseModalities = new[] { "AUDIO" },
                speechConfig = new { voiceConfig = new { prebuiltVoiceConfig = new { voiceName = mood.Voices(c).Gemini } } },
            },
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, $"https://generativelanguage.googleapis.com/v1beta/models/{c.GeminiModel}:generateContent")
        {
            Content = JsonContent.Create(body),
        };
        req.Headers.Add("x-goog-api-key", key);
        using var resp = await EngineHttp.SendAsync(http, req, Name, ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct).ConfigureAwait(false);
        var b64 = doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0]
            .GetProperty("inlineData").GetProperty("data").GetString()!;
        return new SpeechAudio(Convert.FromBase64String(b64), "pcm24k");
    }
}

/// <summary>ElevenLabs v3: emotion via inline audio tags.</summary>
public sealed class ElevenLabsEngine : ITtsEngine
{
    /// <inheritdoc />
    public string Name => "elevenlabs";

    /// <inheritdoc />
    public async Task<SpeechAudio> SynthesizeAsync(HttpClient http, string text, Mood mood, PluginConfiguration c, CancellationToken ct)
    {
        var key = EngineHttp.Require(c.ElevenLabsApiKey, "ElevenLabs API key");
        using var req = new HttpRequestMessage(HttpMethod.Post, $"https://api.elevenlabs.io/v1/text-to-speech/{mood.ElevenLabsVoice(c)}?output_format=mp3_44100_128")
        {
            Content = JsonContent.Create(new { text = $"{mood.ElevenTag} {text}", model_id = c.ElevenLabsModel }),
        };
        req.Headers.Add("xi-api-key", key);
        using var resp = await EngineHttp.SendAsync(http, req, Name, ct).ConfigureAwait(false);
        return new SpeechAudio(await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), "mp3");
    }
}

/// <summary>Typecast ssfm-v31: emotion presets.</summary>
public sealed class TypecastEngine : ITtsEngine
{
    /// <summary>The Typecast model used.</summary>
    public const string Model = "ssfm-v31";

    /// <inheritdoc />
    public string Name => "typecast";

    /// <inheritdoc />
    public async Task<SpeechAudio> SynthesizeAsync(HttpClient http, string text, Mood mood, PluginConfiguration c, CancellationToken ct)
    {
        var key = EngineHttp.Require(c.TypecastApiKey, "Typecast API key");
        var body = new
        {
            voice_id = mood.Voices(c).Typecast,
            text = text.Length > 2000 ? text[..2000] : text,
            model = Model,
            language = "eng",
            prompt = new { emotion_type = "preset", emotion_preset = mood.TypecastPreset, emotion_intensity = mood.TypecastIntensity },
            output = new { audio_format = "mp3" },
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.typecast.ai/v1/text-to-speech") { Content = JsonContent.Create(body) };
        req.Headers.Add("X-API-KEY", key);
        using var resp = await EngineHttp.SendAsync(http, req, Name, ct).ConfigureAwait(false);
        return new SpeechAudio(await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), "mp3");
    }
}

/// <summary>OpenAI /audio/speech, or any compatible server (Kokoro-FastAPI, openedai-speech...).</summary>
public sealed class OpenAiEngine : ITtsEngine
{
    /// <inheritdoc />
    public string Name => "openai";

    /// <inheritdoc />
    public async Task<SpeechAudio> SynthesizeAsync(HttpClient http, string text, Mood mood, PluginConfiguration c, CancellationToken ct)
    {
        var isOpenAi = c.OpenAiBaseUrl.Contains("api.openai.com", StringComparison.OrdinalIgnoreCase);
        if (isOpenAi)
        {
            EngineHttp.Require(c.OpenAiApiKey, "OpenAI API key");
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, c.OpenAiBaseUrl.TrimEnd('/') + "/audio/speech")
        {
            Content = JsonContent.Create(new
            {
                model = c.OpenAiModel,
                voice = mood.Voices(c).OpenAi,
                input = text,
                instructions = mood.Direction,
                response_format = "mp3",
            }),
        };
        if (!string.IsNullOrWhiteSpace(c.OpenAiApiKey))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", c.OpenAiApiKey.Trim());
        }

        using var resp = await EngineHttp.SendAsync(http, req, Name, ct).ConfigureAwait(false);
        return new SpeechAudio(await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), "mp3");
    }
}
