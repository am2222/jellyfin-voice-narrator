using Jellyfin.Plugin.VoiceNarrator.Configuration;

namespace Jellyfin.Plugin.VoiceNarrator.Narration;

/// <summary>One narrator's voice on each engine (ElevenLabs voices come from the configuration).</summary>
/// <param name="Gemini">Gemini prebuilt voice.</param>
/// <param name="OpenAi">OpenAI voice.</param>
/// <param name="Typecast">Typecast voice id.</param>
public sealed record VoiceSet(string Gemini, string OpenAi, string Typecast);

/// <summary>A delivery style plus the per-engine settings that produce it.</summary>
/// <param name="Name">Mood name.</param>
/// <param name="Genres">Genres (lowercase) that select this mood.</param>
/// <param name="Direction">Plain-English acting direction (OpenAI, which takes it as a separate instruction).</param>
/// <param name="FemaleByDefault">Whether "match the mood" picks a woman's voice.</param>
/// <param name="Male">A man's voice on each engine.</param>
/// <param name="Female">A woman's voice on each engine.</param>
/// <param name="ElevenTag">ElevenLabs v3 audio tag.</param>
/// <param name="TypecastPreset">Typecast emotion preset.</param>
/// <param name="TypecastIntensity">Typecast emotion intensity (0-2).</param>
public sealed record Mood(
    string Name,
    string[] Genres,
    string Direction,
    bool FemaleByDefault,
    VoiceSet Male,
    VoiceSet Female,
    string ElevenTag,
    string TypecastPreset,
    double TypecastIntensity)
{
    /// <summary>Gets all moods; the last one is the default.</summary>
    public static IReadOnlyList<Mood> All { get; } =
    [
        new("scary", ["horror", "thriller", "mystery"],
            "Read this like a ghost story told by a campfire: slow, low, hushed and ominous, with tense pauses.",
            false,
            new("Charon", "onyx", "tc_6af54d6a6b24a08feffb40b4"), // Typecast Ozzie
            new("Achernar", "sage", "tc_68f04250d96385a3aa5e8865"), // Typecast Donatella
            "[whispers]", "whisper", 1.3),
        new("action", ["action", "adventure", "war", "western", "science fiction", "sci-fi", "sci-fi & fantasy", "action & adventure"],
            "Read this like an epic movie-trailer narrator: deep, intense and punchy, building energy to the end.",
            false,
            new("Fenrir", "ash", "tc_6a867e6bd49b8f6a07db59da"), // Typecast Hades
            new("Kore", "nova", "tc_684a5a7ba2ce934624b59c6e"), // Typecast Nia
            "[dramatic]", "toneup", 1.3),
        new("happy", ["comedy", "family", "animation", "music", "musical", "kids"],
            "Read this brightly and playfully, smiling as you speak, with light comic timing.",
            true,
            new("Puck", "verse", "tc_675932accd1349e1c9aa0c3f"), // Typecast Oliver
            new("Zephyr", "coral", "tc_647861f227e0958adca41762"), // Typecast Carmen
            "[cheerful]", "happy", 1.2),
        new("romantic", ["romance"],
            "Read this softly and tenderly, unhurried and a little wistful.",
            true,
            new("Enceladus", "ballad", "tc_68f0422cc863e7c17af5183d"), // Typecast Lorenzo
            new("Aoede", "shimmer", "tc_68f04250d96385a3aa5e8865"), // Typecast Donatella
            "[softly]", "tonedown", 1.0),
        new("dramatic", ["crime", "history", "documentary"], // plain "drama" is too common to decide; it falls through to this default
            "Read this like a prestige drama trailer: serious, measured and grounded.",
            false,
            new("Orus", "echo", "tc_6af54d6a6b24a08feffb40b4"), // Typecast Ozzie
            new("Gacrux", "sage", "tc_67a440ec1e05bd5665857efd"), // Typecast Margot
            "[serious]", "tonedown", 1.1),
    ];

    /// <summary>Picks the mood for a set of genres.</summary>
    /// <param name="genres">Item genres.</param>
    /// <returns>The mood.</returns>
    public static Mood For(IEnumerable<string> genres)
    {
        // Metadata lists the main genre first, so the first genre with a mood decides.
        foreach (var g in genres)
        {
            var key = g.Trim().ToLowerInvariant();
            var mood = All.FirstOrDefault(m => m.Genres.Contains(key));
            if (mood is not null)
            {
                return mood;
            }
        }

        return All[^1];
    }

    /// <summary>Whether the narrator is a woman, from <see cref="PluginConfiguration.NarratorVoice"/>.</summary>
    /// <param name="c">Configuration.</param>
    /// <returns>True for a woman's voice.</returns>
    public bool IsFemale(PluginConfiguration c) => c.NarratorVoice?.Trim().ToLowerInvariant() switch
    {
        "male" => false,
        "female" => true,
        _ => FemaleByDefault,
    };

    /// <summary>The narrator's voice on each engine.</summary>
    /// <param name="c">Configuration.</param>
    /// <returns>The voices.</returns>
    public VoiceSet Voices(PluginConfiguration c)
    {
        var female = IsFemale(c);
        var mood = female ? Female : Male;
        static string Pick(string chosen, string fallback) => string.IsNullOrWhiteSpace(chosen) ? fallback : chosen.Trim();
        return new VoiceSet(
            Pick(female ? c.GeminiFemaleVoice : c.GeminiMaleVoice, mood.Gemini),
            Pick(female ? c.OpenAiFemaleVoice : c.OpenAiMaleVoice, mood.OpenAi),
            Pick(female ? c.TypecastFemaleVoice : c.TypecastMaleVoice, mood.Typecast));
    }

    /// <summary>Describes the voices that would read this mood, so a change of voice re-voices the title.</summary>
    /// <param name="c">Configuration.</param>
    /// <returns>A stable description.</returns>
    public string VoiceKey(PluginConfiguration c)
    {
        var gender = IsFemale(c) ? "female" : "male";
        var v = Voices(c);
        var mood = IsFemale(c) ? Female : Male;
        var defaults = new PluginConfiguration();
        var defaultEleven = IsFemale(c) ? defaults.ElevenLabsFemaleVoiceId : defaults.ElevenLabsVoiceId;

        // Unchanged voices keep the old key, so upgrading doesn't re-voice every title.
        return v == mood && ElevenLabsVoice(c) == defaultEleven
            ? gender
            : $"{gender}|{v.Gemini}|{v.OpenAi}|{v.Typecast}|{ElevenLabsVoice(c)}";
    }

    /// <summary>The ElevenLabs voice id.</summary>
    /// <param name="c">Configuration.</param>
    /// <returns>The voice id.</returns>
    public string ElevenLabsVoice(PluginConfiguration c) => IsFemale(c) ? c.ElevenLabsFemaleVoiceId : c.ElevenLabsVoiceId;
}
