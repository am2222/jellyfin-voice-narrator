using System.Globalization;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.VoiceNarrator.Music;

/// <summary>
/// Finds a stretch of music near the end of a movie (usually the end-credits score) and extracts it.
/// Loudness is measured every quarter second: speech flickers between words, music is smoother, and
/// silent credits are skipped. If no stretch is smooth enough, there is no credits music.
/// </summary>
public static partial class CreditsMusic
{
    /// <summary>Length of the extracted music, in seconds.</summary>
    public const double ClipSeconds = 60;

    private const double FrameSeconds = 0.25;
    private const double SearchSeconds = 600;
    private const double MaxSilentFraction = 0.2;
    private const double MaxFlicker = 1.7;
    private const double SilenceBelowLoudestDb = 24;

    /// <summary>Finds and extracts credits music to <paramref name="outPath"/> (m4a).</summary>
    /// <param name="ffmpeg">ffmpeg path.</param>
    /// <param name="mediaPath">Movie file.</param>
    /// <param name="durationSeconds">Movie length.</param>
    /// <param name="outPath">Output path.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Where the clip starts in the movie, or null if no music was found.</returns>
    public static async Task<double?> ExtractAsync(string ffmpeg, string mediaPath, double durationSeconds, string outPath, CancellationToken ct)
    {
        var regionStart = Math.Max(0, durationSeconds - Math.Min(SearchSeconds, durationSeconds * 0.25));
        var levels = await MeasureAsync(ffmpeg, mediaPath, regionStart, ct).ConfigureAwait(false);
        var pick = Pick(levels);
        if (pick is null)
        {
            return null;
        }

        var start = regionStart + pick.Value;
        var inv = CultureInfo.InvariantCulture;
        await ProcessRunner.RunAsync(
            ffmpeg,
            ["-hide_banner", "-loglevel", "error", "-y", "-ss", start.ToString("0.00", inv), "-i", mediaPath, "-t", ClipSeconds.ToString(inv),
             "-vn", "-ac", "2", "-af", "afade=t=in:d=2,afade=t=out:st=" + (ClipSeconds - 2).ToString(inv) + ":d=2",
             "-c:a", "aac", "-b:a", "160k", outPath],
            ct,
            TimeSpan.FromMinutes(5)).ConfigureAwait(false);
        return start;
    }

    /// <summary>
    /// Picks the smoothest non-silent stretch of <see cref="ClipSeconds"/> from quarter-second loudness levels (dB).
    /// </summary>
    /// <param name="levels">RMS level of each quarter second.</param>
    /// <returns>Offset in seconds from the first level, or null when nothing looks like music.</returns>
    public static double? Pick(IReadOnlyList<double> levels)
    {
        var w = (int)(ClipSeconds / FrameSeconds);
        var tailFrames = (int)(10 / FrameSeconds); // the very end is often silence or a logo
        if (levels.Count < w + tailFrames)
        {
            return null;
        }

        var loudest = levels.OrderByDescending(x => x).ElementAt(levels.Count / 10);
        var silence = loudest - SilenceBelowLoudestDb;
        (double Score, int Start)? best = null;
        for (var s = 0; s + w <= levels.Count - tailFrames; s += (int)(5 / FrameSeconds))
        {
            var win = levels.Skip(s).Take(w).ToList();
            var silent = win.Count(x => x < silence) / (double)w;
            var sounding = win.Where(x => x >= silence).ToList();
            if (silent > MaxSilentFraction || sounding.Count < 2)
            {
                continue;
            }

            var flicker = sounding.Zip(sounding.Skip(1), (a, b) => Math.Abs(a - b)).Average();
            if (flicker > MaxFlicker)
            {
                continue;
            }

            var score = flicker + (silent * 3);
            if (best is null || score < best.Value.Score)
            {
                best = (score, s);
            }
        }

        return best is null ? null : best.Value.Start * FrameSeconds;
    }

    private static async Task<List<double>> MeasureAsync(string ffmpeg, string mediaPath, double start, CancellationToken ct)
    {
        var inv = CultureInfo.InvariantCulture;
        var output = await ProcessRunner.RunAsync(
            ffmpeg,
            ["-hide_banner", "-loglevel", "error", "-ss", start.ToString("0.00", inv), "-i", mediaPath, "-vn",
             "-af", "aresample=8000,aformat=channel_layouts=mono,asetnsamples=n=2000,astats=metadata=1:reset=1,ametadata=print:key=lavfi.astats.Overall.RMS_level:file=-",
             "-f", "null", "-"],
            ct,
            TimeSpan.FromMinutes(5)).ConfigureAwait(false);
        return LevelRegex().Matches(output)
            .Select(m => m.Groups[1].Value == "-inf" ? -120.0 : double.Parse(m.Groups[1].Value, inv))
            .ToList();
    }

    [GeneratedRegex(@"RMS_level=(\S+)")]
    private static partial Regex LevelRegex();
}
