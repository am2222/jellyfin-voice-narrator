using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.VoiceNarrator.Configuration;

/// <summary>
/// Plugin configuration.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets the engines to try, in order, comma separated (gemini, elevenlabs, typecast, openai).</summary>
    public string EngineOrder { get; set; } = "gemini,elevenlabs,typecast,openai";

    /// <summary>Gets or sets the Gemini API key.</summary>
    public string GeminiApiKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the Gemini TTS model.</summary>
    public string GeminiModel { get; set; } = "gemini-3.8-flash-tts";

    /// <summary>Gets or sets the ElevenLabs API key.</summary>
    public string ElevenLabsApiKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the ElevenLabs voice id.</summary>
    public string ElevenLabsVoiceId { get; set; } = "JBFqnCBsd6RMkjVDRZzb";

    /// <summary>Gets or sets the ElevenLabs model.</summary>
    public string ElevenLabsModel { get; set; } = "eleven_v3";

    /// <summary>Gets or sets the Typecast API key.</summary>
    public string TypecastApiKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the OpenAI (or OpenAI-compatible) API key. May be empty for local servers.</summary>
    public string OpenAiApiKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the OpenAI-compatible base URL (e.g. a local Kokoro-FastAPI at http://host:8880/v1).</summary>
    public string OpenAiBaseUrl { get; set; } = "https://api.openai.com/v1";

    /// <summary>Gets or sets the OpenAI-compatible speech model.</summary>
    public string OpenAiModel { get; set; } = "gpt-4o-mini-tts";

    /// <summary>Gets or sets a value indicating whether to narrate movies.</summary>
    public bool IncludeMovies { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether to narrate series.</summary>
    public bool IncludeSeries { get; set; } = true;

    /// <summary>Gets or sets the max number of new narrations per run (protects free quotas). 0 = unlimited.</summary>
    public int MaxItemsPerRun { get; set; } = 10;

    /// <summary>Gets or sets a value indicating whether to mention genres.</summary>
    public bool IncludeGenres { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether to mention ratings (community score, critics, age rating).</summary>
    public bool IncludeRatings { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether to mention the director.</summary>
    public bool IncludeDirector { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether to mention the cast.</summary>
    public bool IncludeCast { get; set; } = true;

    /// <summary>Gets or sets how many cast members to mention.</summary>
    public int CastCount { get; set; } = 3;

    /// <summary>Gets or sets a value indicating whether to mention the runtime.</summary>
    public bool IncludeRuntime { get; set; } = false;

    /// <summary>Gets or sets a value indicating whether to voice titles requested in Seerr before they arrive.</summary>
    public bool PregenerateRequests { get; set; } = true;

    /// <summary>Gets or sets the Seerr URL (as reachable from the Jellyfin server).</summary>
    public string SeerrUrl { get; set; } = "http://seerr:5055";

    /// <summary>Gets or sets the Seerr API key (Seerr → Settings → General).</summary>
    public string SeerrApiKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the max requested titles to voice per run.</summary>
    public int MaxPregeneratePerRun { get; set; } = 5;

    /// <summary>Gets or sets a value indicating whether to mix the narration over an existing theme song.</summary>
    public bool MixWithThemeMusic { get; set; } = true;

    /// <summary>Gets or sets the seconds of music before the voice starts.</summary>
    public double LeadInSeconds { get; set; } = 3;

    /// <summary>Gets or sets the seconds of music after the voice ends.</summary>
    public double TailSeconds { get; set; } = 5;

    /// <summary>Gets or sets the theme music volume (0-1) before ducking.</summary>
    public double MusicVolume { get; set; } = 0.8;
}
