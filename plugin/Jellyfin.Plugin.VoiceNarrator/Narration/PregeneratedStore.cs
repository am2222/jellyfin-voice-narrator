using System.Text.Json;
using Jellyfin.Plugin.VoiceNarrator.Tts;

namespace Jellyfin.Plugin.VoiceNarrator.Narration;

/// <summary>A narration voiced before the title arrived in the library.</summary>
/// <param name="Title">Title.</param>
/// <param name="Script">Narrated text.</param>
/// <param name="Mood">Mood name.</param>
/// <param name="Engine">Engine that voiced it.</param>
/// <param name="Format">Audio format ("mp3" or "pcm24k").</param>
/// <param name="CreatedUtc">When.</param>
public sealed record PregeneratedEntry(string Title, string Script, string Mood, string Engine, string Format, DateTime CreatedUtc);

/// <summary>
/// Raw speech for requested titles, kept in the plugin data folder (keyed "movie-603" / "tv-1399")
/// until the title shows up in the library. Unmixed, because the theme song is only known on arrival.
/// </summary>
public sealed class PregeneratedStore
{
    private readonly string _dir;

    /// <summary>Initializes a new instance of the <see cref="PregeneratedStore"/> class.</summary>
    /// <param name="dir">Folder.</param>
    public PregeneratedStore(string dir)
    {
        _dir = dir;
    }

    /// <summary>Gets whether an entry exists.</summary>
    /// <param name="key">Key.</param>
    /// <returns>True if present.</returns>
    public bool Contains(string key) => File.Exists(MetaPath(key)) && File.Exists(AudioPath(key));

    /// <summary>Reads an entry.</summary>
    /// <param name="key">Key.</param>
    /// <returns>Entry and audio, or null.</returns>
    public (PregeneratedEntry Entry, SpeechAudio Audio)? TryGet(string key)
    {
        if (!Contains(key))
        {
            return null;
        }

        try
        {
            var entry = JsonSerializer.Deserialize<PregeneratedEntry>(File.ReadAllText(MetaPath(key)));
            return entry is null ? null : (entry, new SpeechAudio(File.ReadAllBytes(AudioPath(key)), entry.Format));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Saves an entry.</summary>
    /// <param name="key">Key.</param>
    /// <param name="entry">Metadata.</param>
    /// <param name="audio">Speech.</param>
    public void Save(string key, PregeneratedEntry entry, SpeechAudio audio)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(AudioPath(key), audio.Data);
        File.WriteAllText(MetaPath(key), JsonSerializer.Serialize(entry, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Deletes an entry.</summary>
    /// <param name="key">Key.</param>
    public void Delete(string key)
    {
        File.Delete(AudioPath(key));
        File.Delete(MetaPath(key));
    }

    /// <summary>Deletes entries older than <paramref name="maxAge"/> (requests that never arrived).</summary>
    /// <param name="maxAge">Max age.</param>
    /// <returns>Number deleted.</returns>
    public int Prune(TimeSpan maxAge)
    {
        if (!Directory.Exists(_dir))
        {
            return 0;
        }

        var n = 0;
        foreach (var meta in Directory.EnumerateFiles(_dir, "*.json"))
        {
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(meta) > maxAge)
            {
                Delete(Path.GetFileNameWithoutExtension(meta));
                n++;
            }
        }

        return n;
    }

    private string MetaPath(string key) => Path.Combine(_dir, key + ".json");

    private string AudioPath(string key) => Path.Combine(_dir, key + ".audio");
}
