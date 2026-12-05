namespace Jellyfin.Plugin.VoiceNarrator.Narration;

/// <summary>A delivery style plus the per-engine settings that produce it.</summary>
/// <param name="Name">Mood name.</param>
/// <param name="Genres">Genres (lowercase) that select this mood.</param>
/// <param name="Direction">Plain-English acting direction (Gemini, OpenAI).</param>
/// <param name="GeminiVoice">Gemini prebuilt voice.</param>
/// <param name="OpenAiVoice">OpenAI voice.</param>
/// <param name="ElevenTag">ElevenLabs v3 audio tag.</param>
/// <param name="TypecastVoice">Typecast voice id.</param>
/// <param name="TypecastPreset">Typecast emotion preset.</param>
/// <param name="TypecastIntensity">Typecast emotion intensity (0-2).</param>
public sealed record Mood(
    string Name,
    string[] Genres,
    string Direction,
    string GeminiVoice,
    string OpenAiVoice,
    string ElevenTag,
    string TypecastVoice,
    string TypecastPreset,
    double TypecastIntensity)
{
    /// <summary>Gets all moods; the last one is the default.</summary>
    public static IReadOnlyList<Mood> All { get; } =
    [
        new("scary", ["horror", "thriller", "mystery"],
            "Read this like a ghost story told by a campfire: slow, low, hushed and ominous, with tense pauses.",
            "Charon", "onyx", "[whispers]", "tc_6af54d6a6b24a08feffb40b4", "whisper", 1.3),
        new("action", ["action", "adventure", "war", "western", "science fiction", "sci-fi", "sci-fi & fantasy", "action & adventure"],
            "Read this like an epic movie-trailer narrator: deep, intense and punchy, building energy to the end.",
            "Fenrir", "ash", "[dramatic]", "tc_6a867e6bd49b8f6a07db59da", "toneup", 1.3),
        new("happy", ["comedy", "family", "animation", "music", "musical", "kids"],
            "Read this brightly and playfully, smiling as you speak, with light comic timing.",
            "Puck", "coral", "[cheerful]", "tc_647861f227e0958adca41762", "happy", 1.2),
        new("romantic", ["romance"],
            "Read this softly and tenderly, unhurried and a little wistful.",
            "Aoede", "shimmer", "[softly]", "tc_68f04250d96385a3aa5e8865", "tonedown", 1.0),
        new("dramatic", ["crime", "history", "documentary"], // plain "drama" is too common to decide; it falls through to this default
            "Read this like a prestige drama trailer: serious, measured and grounded.",
            "Orus", "sage", "[serious]", "tc_6af54d6a6b24a08feffb40b4", "tonedown", 1.1),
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
}
