using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Jellyfin.Plugin.VoiceNarrator.Music;

/// <summary>
/// Downloads a title's theme song: ThemerrDB (a community list of theme songs on YouTube, by TMDB id)
/// gives the video, and yt-dlp fetches its audio. yt-dlp is downloaded and refreshed automatically
/// unless a path is configured, because YouTube changes often and old copies stop working.
/// </summary>
public sealed class ThemeDownloader
{
    private const string ThemerrDb = "https://raw.githubusercontent.com/LizardByte/ThemerrDB/gh-pages";
    private static readonly TimeSpan YtDlpMaxAge = TimeSpan.FromDays(7);
    private static readonly SemaphoreSlim YtDlpLock = new(1, 1);

    private readonly HttpClient _http;
    private readonly string _toolsDir;
    private readonly string _ytDlpPath;

    /// <summary>Initializes a new instance of the <see cref="ThemeDownloader"/> class.</summary>
    /// <param name="http">HTTP client.</param>
    /// <param name="toolsDir">Folder for the downloaded yt-dlp.</param>
    /// <param name="ytDlpPath">A yt-dlp to use instead of downloading one, or empty.</param>
    public ThemeDownloader(HttpClient http, string toolsDir, string ytDlpPath)
    {
        _http = http;
        _toolsDir = toolsDir;
        _ytDlpPath = ytDlpPath;
    }

    /// <summary>Looks up a title's theme song video in ThemerrDB.</summary>
    /// <param name="isSeries">Whether it is a series.</param>
    /// <param name="tmdbId">TMDB id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The YouTube URL, or null if ThemerrDB has none.</returns>
    public async Task<string?> LookupAsync(bool isSeries, int tmdbId, CancellationToken ct)
    {
        var url = $"{ThemerrDb}/{(isSeries ? "tv_shows" : "movies")}/themoviedb/{tmdbId}.json";
        using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return doc.RootElement.TryGetProperty("youtube_theme_url", out var u) && u.GetString() is { Length: > 0 } s ? s : null;
    }

    /// <summary>Downloads the audio of <paramref name="videoUrl"/> as <c>theme.&lt;ext&gt;</c> into <paramref name="dir"/>.</summary>
    /// <param name="videoUrl">YouTube URL.</param>
    /// <param name="dir">Destination folder.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The downloaded file.</returns>
    public async Task<string> DownloadAsync(string videoUrl, string dir, CancellationToken ct)
    {
        var ytDlp = await EnsureYtDlpAsync(ct).ConfigureAwait(false);
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.EnumerateFiles(dir, "theme.*"))
        {
            File.Delete(old);
        }

        // Audio only, as served (m4a or webm): no conversion, so yt-dlp needs no ffmpeg of its own.
        await ProcessRunner.RunAsync(
            ytDlp,
            ["--quiet", "--no-warnings", "--no-playlist", "--no-progress", "--max-filesize", "30M",
             "-f", "bestaudio[ext=m4a]/bestaudio", "-o", Path.Combine(dir, "theme.%(ext)s"), videoUrl],
            ct,
            TimeSpan.FromMinutes(3)).ConfigureAwait(false);

        return Directory.EnumerateFiles(dir, "theme.*").FirstOrDefault(p => !p.EndsWith(".part", StringComparison.Ordinal))
            ?? throw new InvalidOperationException("yt-dlp finished without writing a file");
    }

    private async Task<string> EnsureYtDlpAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(_ytDlpPath))
        {
            return _ytDlpPath;
        }

        var asset = AssetName();
        var path = Path.Combine(_toolsDir, asset);
        await YtDlpLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < YtDlpMaxAge)
            {
                return path;
            }

            Directory.CreateDirectory(_toolsDir);
            var temp = path + ".download";
            using (var resp = await _http.GetAsync($"https://github.com/yt-dlp/yt-dlp/releases/latest/download/{asset}", HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                await using var file = File.Create(temp);
                await resp.Content.CopyToAsync(file, ct).ConfigureAwait(false);
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
            }

            File.Move(temp, path, overwrite: true);
            return path;
        }
        catch when (File.Exists(path))
        {
            return path; // refreshing failed (offline?): the old copy may still work
        }
        finally
        {
            YtDlpLock.Release();
        }
    }

    private static string AssetName()
    {
        if (OperatingSystem.IsWindows())
        {
            return "yt-dlp.exe";
        }

        if (OperatingSystem.IsMacOS())
        {
            return "yt-dlp_macos";
        }

        return RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "yt-dlp_linux_aarch64" : "yt-dlp_linux";
    }
}
