using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.VoiceNarrator.Configuration;
using Jellyfin.Plugin.VoiceNarrator.Tts;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.VoiceNarrator.Narration;

/// <summary>Outcome of narrating one item.</summary>
public enum NarrationOutcome
{
    /// <summary>A new narration was written.</summary>
    Created,

    /// <summary>Already up to date, or not eligible.</summary>
    Skipped,

    /// <summary>Every engine was unavailable (quota / keys).</summary>
    NoEngine,

    /// <summary>An error occurred.</summary>
    Failed,
}

/// <summary>Creates and removes narrations on disk next to the media.</summary>
/// <remarks>
/// Layout in each movie/series folder:
///   theme-music/narration.mp3          the narration (mixed over the original theme if there was one)
///   .voice-narrator/state.json         what was generated (hidden folder: Jellyfin ignores it)
///   .voice-narrator/originals/...      original theme songs, moved here so clients only see the narration.
/// </remarks>
public sealed class NarrationService
{
    /// <summary>Narration file name inside theme-music/.</summary>
    public const string NarrationFileName = "narration.mp3";

    private const string StateDirName = ".voice-narrator";
    private static readonly string[] AudioExtensions = [".mp3", ".m4a", ".aac", ".flac", ".ogg", ".opus", ".wav", ".wma"];
    private static readonly ITtsEngine[] Engines = [new GeminiEngine(), new ElevenLabsEngine(), new TypecastEngine(), new OpenAiEngine()];

    private readonly ILibraryManager _libraryManager;
    private readonly IMediaEncoder _mediaEncoder;
    private readonly IFileSystem _fileSystem;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<NarrationService> _logger;

    /// <summary>Initializes a new instance of the <see cref="NarrationService"/> class.</summary>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="mediaEncoder">Media encoder (for ffmpeg paths).</param>
    /// <param name="fileSystem">File system.</param>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="logger">Logger.</param>
    public NarrationService(
        ILibraryManager libraryManager,
        IMediaEncoder mediaEncoder,
        IFileSystem fileSystem,
        IHttpClientFactory httpClientFactory,
        ILogger<NarrationService> logger)
    {
        _libraryManager = libraryManager;
        _mediaEncoder = mediaEncoder;
        _fileSystem = fileSystem;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <summary>Gets the movies and series to consider.</summary>
    /// <param name="c">Configuration.</param>
    /// <returns>Items.</returns>
    public IReadOnlyList<BaseItem> GetCandidates(PluginConfiguration c)
    {
        var kinds = new List<BaseItemKind>();
        if (c.IncludeMovies)
        {
            kinds.Add(BaseItemKind.Movie);
        }

        if (c.IncludeSeries)
        {
            kinds.Add(BaseItemKind.Series);
        }

        if (kinds.Count == 0)
        {
            return [];
        }

        return _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = kinds.ToArray(),
            Recursive = true,
            IsVirtualItem = false,
        });
    }

    /// <summary>Builds the script for an item (used by the generator and for previews).</summary>
    /// <param name="item">Item.</param>
    /// <param name="c">Configuration.</param>
    /// <returns>Script and mood.</returns>
    public (string Script, Mood Mood) BuildScript(BaseItem item, PluginConfiguration c)
    {
        var people = _libraryManager.GetPeople(item);
        var isSeries = item is Series;
        var cast = people.Where(p => p.Type == PersonKind.Actor)
            .OrderBy(p => p.SortOrder ?? int.MaxValue)
            .Select(p => p.Name).Distinct().ToList();
        var directors = people.Where(p => p.Type == (isSeries ? PersonKind.Creator : PersonKind.Director))
            .Select(p => p.Name).Distinct().ToList();

        var subject = new NarrationSubject(
            item.Name,
            item.ProductionYear,
            isSeries,
            item.Tagline,
            item.Overview,
            item.Genres ?? [],
            item.CommunityRating,
            item.CriticRating,
            item.OfficialRating,
            item.RunTimeTicks,
            directors,
            cast);

        return (ScriptBuilder.Build(subject, c), Mood.For(subject.Genres));
    }

    /// <summary>Generates (or refreshes) the narration for one item.</summary>
    /// <param name="item">Movie or series.</param>
    /// <param name="c">Configuration.</param>
    /// <param name="unavailable">Engines found to be out of quota during this run; updated in place.</param>
    /// <param name="force">Regenerate even if up to date.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Outcome.</returns>
    public async Task<NarrationOutcome> NarrateAsync(BaseItem item, PluginConfiguration c, ISet<string> unavailable, bool force, CancellationToken ct)
    {
        if (item is not (Movie or Series))
        {
            return NarrationOutcome.Skipped;
        }

        var folder = item.ContainingFolderPath;
        if (item.IsInMixedFolder || string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            _logger.LogDebug("Skipping {Name}: not in its own folder", item.Name);
            return NarrationOutcome.Skipped;
        }

        var (script, mood) = BuildScript(item, c);
        if (string.IsNullOrWhiteSpace(item.Overview))
        {
            _logger.LogDebug("Skipping {Name}: no overview yet", item.Name);
            return NarrationOutcome.Skipped;
        }

        var stateDir = Path.Combine(folder, StateDirName);
        var statePath = Path.Combine(stateDir, "state.json");
        var originalsDir = Path.Combine(stateDir, "originals");
        var narrationPath = Path.Combine(folder, "theme-music", NarrationFileName);
        var hash = Hash($"{script}|{mood.Name}|{c.MixWithThemeMusic}|{c.LeadInSeconds}|{c.TailSeconds}|{c.MusicVolume}");

        var state = ReadState(statePath);
        if (!force && state?.Hash == hash && File.Exists(narrationPath))
        {
            return NarrationOutcome.Skipped;
        }

        // Original theme songs: ones we already moved aside, or ones the user has in place.
        var backedUp = Directory.Exists(originalsDir) ? AudioFiles(originalsDir, SearchOption.AllDirectories).ToList() : [];
        var inPlace = FindThemeSongs(folder).Where(p => !SamePath(p, narrationPath)).ToList();
        if (inPlace.Count > 0 && !c.MixWithThemeMusic)
        {
            _logger.LogInformation("Skipping {Name}: it has its own theme song and mixing is disabled", item.Name);
            return NarrationOutcome.Skipped;
        }

        var themeSource = backedUp.FirstOrDefault() ?? inPlace.FirstOrDefault();
        if (!c.MixWithThemeMusic)
        {
            themeSource = null;
        }

        // 1. Speech, walking the engine chain.
        SpeechAudio? speech = null;
        string? engineUsed = null;
        foreach (var name in c.EngineOrder.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var engine = Engines.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (engine is null || unavailable.Contains(engine.Name))
            {
                continue;
            }

            try
            {
                using var http = _httpClientFactory.CreateClient(nameof(NarrationService));
                http.Timeout = TimeSpan.FromMinutes(3);
                speech = await engine.SynthesizeAsync(http, script, mood, c, ct).ConfigureAwait(false);
                engineUsed = engine.Name;
                break;
            }
            catch (EngineUnavailableException ex)
            {
                _logger.LogWarning("Voice engine {Engine} unavailable for the rest of this run: {Reason}", engine.Name, ex.Message);
                unavailable.Add(engine.Name);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or KeyNotFoundException or System.Text.Json.JsonException)
            {
                if (ct.IsCancellationRequested)
                {
                    throw;
                }

                _logger.LogWarning(ex, "Voice engine {Engine} failed for {Name}; trying the next one", engine.Name, item.Name);
            }
        }

        if (speech is null)
        {
            return NarrationOutcome.NoEngine;
        }

        // 2. Render to a temp file first, so a failure never leaves the folder half changed.
        var tempOut = Path.Combine(Path.GetTempPath(), $"narration-{Guid.NewGuid():N}.mp3");
        try
        {
            await new AudioMixer(_mediaEncoder.EncoderPath, _mediaEncoder.ProbePath)
                .RenderAsync(speech, themeSource, tempOut, c, ct).ConfigureAwait(false);

            // 3. Move user theme songs aside (once), then put the narration in place.
            Directory.CreateDirectory(originalsDir);
            foreach (var original in inPlace)
            {
                var dest = Path.Combine(originalsDir, Path.GetRelativePath(folder, original));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Move(original, dest, overwrite: true);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(narrationPath)!);
            File.Copy(tempOut, narrationPath, overwrite: true);
            WriteState(statePath, new NarrationState(hash, engineUsed!, mood.Name, themeSource is not null, DateTime.UtcNow, script));
        }
        finally
        {
            File.Delete(tempOut);
        }

        _logger.LogInformation("Narrated {Name} ({Mood}, {Engine}{Mixed})", item.Name, mood.Name, engineUsed, themeSource is null ? string.Empty : ", mixed with theme");
        await RefreshAsync(item, ct).ConfigureAwait(false);
        return NarrationOutcome.Created;
    }

    /// <summary>Removes the narration and puts original theme songs back.</summary>
    /// <param name="item">Item.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>True if something was removed.</returns>
    public async Task<bool> RemoveAsync(BaseItem item, CancellationToken ct)
    {
        var folder = item.ContainingFolderPath;
        if (string.IsNullOrEmpty(folder))
        {
            return false;
        }

        var stateDir = Path.Combine(folder, StateDirName);
        if (!Directory.Exists(stateDir))
        {
            return false;
        }

        var narrationPath = Path.Combine(folder, "theme-music", NarrationFileName);
        if (File.Exists(narrationPath))
        {
            File.Delete(narrationPath);
        }

        var originalsDir = Path.Combine(stateDir, "originals");
        if (Directory.Exists(originalsDir))
        {
            foreach (var file in Directory.EnumerateFiles(originalsDir, "*", SearchOption.AllDirectories))
            {
                var dest = Path.Combine(folder, Path.GetRelativePath(originalsDir, file));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Move(file, dest, overwrite: false);
            }
        }

        Directory.Delete(stateDir, recursive: true);
        var themeDir = Path.Combine(folder, "theme-music");
        if (Directory.Exists(themeDir) && !Directory.EnumerateFileSystemEntries(themeDir).Any())
        {
            Directory.Delete(themeDir);
        }

        _logger.LogInformation("Removed narration from {Name}", item.Name);
        await RefreshAsync(item, ct).ConfigureAwait(false);
        return true;
    }

    private async Task RefreshAsync(BaseItem item, CancellationToken ct)
    {
        try
        {
            // Any refresh re-scans owned extras (theme songs) for file-based items.
            await item.RefreshMetadata(new MetadataRefreshOptions(new DirectoryService(_fileSystem)), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Refresh after narration failed for {Name}; the next library scan will pick it up", item.Name);
        }
    }

    private static IEnumerable<string> FindThemeSongs(string folder)
    {
        // Jellyfin naming: "theme.<ext>" next to the media, or any audio in "theme-music/".
        var rootThemes = AudioFiles(folder, SearchOption.TopDirectoryOnly)
            .Where(p => Path.GetFileNameWithoutExtension(p).Equals("theme", StringComparison.OrdinalIgnoreCase));
        var themeDir = Path.Combine(folder, "theme-music");
        var dirThemes = Directory.Exists(themeDir) ? AudioFiles(themeDir, SearchOption.TopDirectoryOnly) : [];
        return rootThemes.Concat(dirThemes);
    }

    private static IEnumerable<string> AudioFiles(string dir, SearchOption option) =>
        Directory.EnumerateFiles(dir, "*", option)
            .Where(p => AudioExtensions.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase));

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..16];

    private static NarrationState? ReadState(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<NarrationState>(File.ReadAllText(path)) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void WriteState(string path, NarrationState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>What was generated for an item.</summary>
    /// <param name="Hash">Hash of script and mix settings.</param>
    /// <param name="Engine">Engine used.</param>
    /// <param name="Mood">Mood.</param>
    /// <param name="MixedWithTheme">Whether it was mixed over an original theme.</param>
    /// <param name="CreatedUtc">When.</param>
    /// <param name="Script">The narrated text.</param>
    public sealed record NarrationState(string Hash, string Engine, string Mood, bool MixedWithTheme, DateTime CreatedUtc, string Script);
}
