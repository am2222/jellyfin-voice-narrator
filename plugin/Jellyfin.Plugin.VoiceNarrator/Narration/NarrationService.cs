using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.VoiceNarrator.Configuration;
using Jellyfin.Plugin.VoiceNarrator.Music;
using Jellyfin.Plugin.VoiceNarrator.Seerr;
using Jellyfin.Plugin.VoiceNarrator.Tts;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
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
        var state = ReadState(statePath);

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

        // Music under the voice: the theme song it has, else its theme song downloaded (ThemerrDB),
        // else music from its own end credits, else your own file for the mood, else a generated bed.
        string? bedMood = null;
        if (themeSource is null && c.BackgroundForTitlesWithoutTheme)
        {
            themeSource = await FindTitleMusicAsync(item, Path.Combine(stateDir, "music"), c, ct).ConfigureAwait(false)
                ?? UserMusicFor(c.BackgroundMusicFolder, mood.Name);
            bedMood = themeSource is null ? mood.Name : null;
        }

        var speechHash = Hash($"{script}|{mood.Name}|{(mood.IsFemale(c) ? "female" : "male")}");
        var hash = Hash($"{speechHash}|{Path.GetFileName(themeSource)}|{bedMood}|{c.LeadInSeconds}|{c.TailSeconds}|{c.MusicVolume}");
        if (!force && state?.Hash == hash && File.Exists(narrationPath))
        {
            return NarrationOutcome.Skipped;
        }

        // 1. Speech: the voice kept from last time if the script is unchanged (a remix costs no quota),
        //    a voice made before the title arrived (first narration only), else the engine chain.
        SpeechAudio? speech = null;
        string? engineUsed = null;
        string? pregenKey = state is null ? PregenKey(item) : null;
        if (!force && state?.SpeechHash == speechHash && state.SpeechFile is { } kept
            && File.Exists(Path.Combine(stateDir, kept)))
        {
            speech = new SpeechAudio(await File.ReadAllBytesAsync(Path.Combine(stateDir, kept), ct).ConfigureAwait(false), Path.GetExtension(kept).TrimStart('.'));
            engineUsed = state.Engine;
            pregenKey = null;
            _logger.LogInformation("Remixing {Name} with the voice it already has", item.Name);
        }
        else if (pregenKey is not null && Store.TryGet(pregenKey) is { } pre)
        {
            speech = pre.Audio;
            engineUsed = pre.Entry.Engine + " (pre-generated from Seerr request)";
            script = pre.Entry.Script;
            _logger.LogInformation("Using the voice pre-generated for {Name} when it was requested", item.Name);
        }
        else
        {
            pregenKey = null;
            (speech, engineUsed) = await SynthesizeAsync(script, mood, c, unavailable, item.Name, ct).ConfigureAwait(false);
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
                .RenderAsync(speech, themeSource, bedMood, tempOut, c, ct).ConfigureAwait(false);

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

            // Keep the bare voice so later mix changes don't need the voice service again.
            var speechFile = "speech." + speech.Format;
            foreach (var old in Directory.EnumerateFiles(stateDir, "speech.*"))
            {
                File.Delete(old);
            }

            await File.WriteAllBytesAsync(Path.Combine(stateDir, speechFile), speech.Data, ct).ConfigureAwait(false);
            WriteState(statePath, new NarrationState(hash, engineUsed!, mood.Name, themeSource is not null, DateTime.UtcNow, script, speechHash, speechFile));
            if (pregenKey is not null)
            {
                Store.Delete(pregenKey);
            }
        }
        finally
        {
            File.Delete(tempOut);
        }

        var music = themeSource is not null ? ", over " + Path.GetFileName(themeSource) : bedMood is not null ? ", over generated music" : string.Empty;
        _logger.LogInformation("Narrated {Name} ({Mood}, {Engine}{Music})", item.Name, mood.Name, engineUsed, music);
        await RefreshAsync(item, ct).ConfigureAwait(false);
        return NarrationOutcome.Created;
    }

    /// <summary>Voices titles requested in Seerr that are not in the library yet.</summary>
    /// <param name="c">Configuration.</param>
    /// <param name="unavailable">Engines out of quota during this run; updated in place.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Number voiced, and whether every engine was unavailable.</returns>
    public async Task<(int Created, bool NoEngine)> PregenerateRequestsAsync(PluginConfiguration c, ISet<string> unavailable, CancellationToken ct)
    {
        if (!c.PregenerateRequests || string.IsNullOrWhiteSpace(c.SeerrUrl) || string.IsNullOrWhiteSpace(c.SeerrApiKey))
        {
            return (0, false);
        }

        var pruned = Store.Prune(TimeSpan.FromDays(180));
        if (pruned > 0)
        {
            _logger.LogInformation("Deleted {Count} pre-generated narrations for requests that never arrived", pruned);
        }

        using var http = _httpClientFactory.CreateClient(nameof(NarrationService));
        http.Timeout = TimeSpan.FromMinutes(3);
        var seerr = new SeerrClient(http, c.SeerrUrl, c.SeerrApiKey.Trim());
        IReadOnlyList<SeerrRequestedMedia> upcoming;
        try
        {
            upcoming = await seerr.GetUpcomingAsync(500, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            _logger.LogWarning(ex, "Could not read requests from Seerr at {Url}", c.SeerrUrl);
            return (0, false);
        }

        var created = 0;
        foreach (var media in upcoming)
        {
            ct.ThrowIfCancellationRequested();
            if (c.MaxPregeneratePerRun > 0 && created >= c.MaxPregeneratePerRun)
            {
                break;
            }

            if (Store.Contains(media.Key) || InLibrary(media))
            {
                continue;
            }

            try
            {
                var subject = await seerr.GetSubjectAsync(media, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(subject.Overview))
                {
                    continue;
                }

                var script = ScriptBuilder.Build(subject, c);
                var mood = Mood.For(subject.Genres);
                var (speech, engine) = await SynthesizeAsync(script, mood, c, unavailable, subject.Title, ct).ConfigureAwait(false);
                if (speech is null)
                {
                    return (created, true);
                }

                Store.Save(media.Key, new PregeneratedEntry(subject.Title, script, mood.Name, engine!, speech.Format, DateTime.UtcNow), speech);
                created++;
                _logger.LogInformation("Pre-generated narration for requested {Title} ({Mood}, {Engine})", subject.Title, mood.Name, engine);
            }
            catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or InvalidOperationException)
            {
                _logger.LogWarning(ex, "Could not pre-generate narration for {Key}", media.Key);
            }
        }

        return (created, false);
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

    private PregeneratedStore Store => new(Path.Combine(Plugin.Instance!.DataFolderPath, "pregenerated"));

    private static string? PregenKey(BaseItem item) =>
        item.TryGetProviderId(MetadataProvider.Tmdb, out var tmdb) && int.TryParse(tmdb, out var id)
            ? new SeerrRequestedMedia(item is Series ? "tv" : "movie", id).Key
            : null;

    private bool InLibrary(SeerrRequestedMedia media) =>
        _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [media.MediaType == "tv" ? BaseItemKind.Series : BaseItemKind.Movie],
            Recursive = true,
            HasAnyProviderId = new Dictionary<string, string> { [nameof(MetadataProvider.Tmdb)] = media.TmdbId.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            Limit = 1,
        }).Count > 0;

    private async Task<(SpeechAudio? Speech, string? Engine)> SynthesizeAsync(
        string script, Mood mood, PluginConfiguration c, ISet<string> unavailable, string title, CancellationToken ct)
    {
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
                return (await engine.SynthesizeAsync(http, script, mood, c, ct).ConfigureAwait(false), engine.Name);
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

                _logger.LogWarning(ex, "Voice engine {Engine} failed for {Name}; trying the next one", engine.Name, title);
            }
        }

        return (null, null);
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

    /// <summary>
    /// The title's own music, fetched once and kept in <paramref name="dir"/>: its theme song from ThemerrDB,
    /// else a clip of its end credits. When neither works, that is remembered for 30 days.
    /// </summary>
    private async Task<string?> FindTitleMusicAsync(BaseItem item, string dir, PluginConfiguration c, CancellationToken ct)
    {
        if (Directory.Exists(dir))
        {
            var kept = AudioFiles(dir, SearchOption.TopDirectoryOnly).FirstOrDefault(p =>
                Path.GetFileNameWithoutExtension(p) switch
                {
                    "theme" => c.DownloadThemeSongs,
                    "credits" => c.UseCreditsMusic,
                    _ => false,
                });
            if (kept is not null)
            {
                return kept;
            }

            var noneMarker = Path.Combine(dir, "none");
            if (File.Exists(noneMarker) && DateTime.UtcNow - File.GetLastWriteTimeUtc(noneMarker) < TimeSpan.FromDays(30))
            {
                return null;
            }
        }

        Directory.CreateDirectory(dir);
        if (c.DownloadThemeSongs && item.TryGetProviderId(MetadataProvider.Tmdb, out var tmdb) && int.TryParse(tmdb, out var tmdbId))
        {
            try
            {
                using var http = _httpClientFactory.CreateClient(nameof(NarrationService));
                var downloader = new ThemeDownloader(http, Path.Combine(Plugin.Instance!.DataFolderPath, "tools"), c.YtDlpPath);
                if (await downloader.LookupAsync(item is Series, tmdbId, ct).ConfigureAwait(false) is { } video)
                {
                    var file = await downloader.DownloadAsync(video, dir, ct).ConfigureAwait(false);
                    _logger.LogInformation("Downloaded the theme song for {Name}", item.Name);
                    return file;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("Could not download the theme song for {Name}: {Error}", item.Name, ex.Message);
            }
        }

        if (c.UseCreditsMusic && item is Movie && File.Exists(item.Path) && item.RunTimeTicks is > 0)
        {
            var file = Path.Combine(dir, "credits.m4a");
            try
            {
                var at = await CreditsMusic.ExtractAsync(_mediaEncoder.EncoderPath, item.Path, item.RunTimeTicks.Value / (double)TimeSpan.TicksPerSecond, file, ct).ConfigureAwait(false);
                if (at is not null)
                {
                    _logger.LogInformation("Using music from the end credits of {Name} ({Minutes:0.0} min before the end)", item.Name, ((item.RunTimeTicks.Value / (double)TimeSpan.TicksPerSecond) - at.Value) / 60);
                    return file;
                }

                _logger.LogInformation("No music found in the end credits of {Name}", item.Name);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                File.Delete(file);
                _logger.LogWarning("Could not read the end credits of {Name}: {Error}", item.Name, ex.Message);
            }
        }

        await File.WriteAllTextAsync(Path.Combine(dir, "none"), string.Empty, ct).ConfigureAwait(false);
        return null;
    }

    private static string? UserMusicFor(string folder, string mood)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return null;
        }

        var files = AudioFiles(folder, SearchOption.TopDirectoryOnly).ToList();
        string? Named(string name) => files.FirstOrDefault(p => Path.GetFileNameWithoutExtension(p).Equals(name, StringComparison.OrdinalIgnoreCase));
        return Named(mood) ?? Named("default");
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
    /// <param name="MixedWithTheme">Whether it was mixed over a theme song or music file.</param>
    /// <param name="CreatedUtc">When.</param>
    /// <param name="Script">The narrated text.</param>
    /// <param name="SpeechHash">Hash of script and mood, which the kept voice matches.</param>
    /// <param name="SpeechFile">The kept voice, inside the state folder.</param>
    public sealed record NarrationState(string Hash, string Engine, string Mood, bool MixedWithTheme, DateTime CreatedUtc, string Script, string? SpeechHash = null, string? SpeechFile = null);
}
