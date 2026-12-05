using System.Globalization;
using Jellyfin.Plugin.VoiceNarrator.Configuration;
using Jellyfin.Plugin.VoiceNarrator.Music;
using Jellyfin.Plugin.VoiceNarrator.Tts;

namespace Jellyfin.Plugin.VoiceNarrator.Narration;

/// <summary>ffmpeg helpers: normalizes narration and mixes it over music with ducking.</summary>
public sealed class AudioMixer
{
    private readonly string _ffmpeg;
    private readonly string _ffprobe;

    /// <summary>Initializes a new instance of the <see cref="AudioMixer"/> class.</summary>
    /// <param name="ffmpegPath">Path to ffmpeg (Jellyfin's bundled one).</param>
    /// <param name="ffprobePath">Path to ffprobe.</param>
    public AudioMixer(string ffmpegPath, string ffprobePath)
    {
        _ffmpeg = ffmpegPath;
        _ffprobe = ffprobePath;
    }

    /// <summary>
    /// Writes the final mp3: narration alone, or over music (the theme song, else a generated bed for
    /// <paramref name="bedMood"/>). With music the file is music, narration, then <see cref="PluginConfiguration.TailSeconds"/>
    /// of music alone, so a client looping the theme song doesn't repeat the voice straight away.
    /// </summary>
    /// <param name="speech">Synthesized speech.</param>
    /// <param name="themePath">Existing theme song, or null.</param>
    /// <param name="bedMood">Mood of the generated bed to use when there is no theme song, or null for none.</param>
    /// <param name="outPath">Output mp3.</param>
    /// <param name="c">Configuration.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Task.</returns>
    public async Task RenderAsync(SpeechAudio speech, string? themePath, string? bedMood, string outPath, PluginConfiguration c, CancellationToken ct)
    {
        var inv = CultureInfo.InvariantCulture;
        var voicePath = Path.Combine(Path.GetTempPath(), $"narrator-{Guid.NewGuid():N}.{(speech.Format == "mp3" ? "mp3" : "pcm")}");
        await File.WriteAllBytesAsync(voicePath, speech.Data, ct).ConfigureAwait(false);
        try
        {
            var voiceIn = speech.Format == "mp3"
                ? new List<string> { "-i", voicePath }
                : new List<string> { "-f", "s16le", "-ar", "24000", "-ac", "1", "-i", voicePath };

            var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y" };
            args.AddRange(voiceIn);

            if (themePath is null && bedMood is null)
            {
                args.AddRange(["-af", "loudnorm=I=-16:TP=-1.5", "-ar", "44100", "-b:a", "192k", outPath]);
            }
            else
            {
                var voiceSeconds = speech.Format == "mp3"
                    ? await ProbeDurationAsync(voicePath, ct).ConfigureAwait(false)
                    : speech.Data.Length / 48000.0;
                var total = c.LeadInSeconds + voiceSeconds + c.TailSeconds;
                var ms = (int)(c.LeadInSeconds * 1000);
                var fadeOut = Math.Min(4, c.TailSeconds);
                var graph =
                    $"[0:a]aformat=sample_rates=44100:channel_layouts=stereo,adelay={ms}|{ms},apad,asplit=2[v][sc];" +
                    $"[1:a]aformat=sample_rates=44100:channel_layouts=stereo,volume={c.MusicVolume.ToString(inv)}[m];" +
                    "[m][sc]sidechaincompress=threshold=0.02:ratio=12:attack=30:release=900[duck];" +
                    $"[duck][v]amix=inputs=2:duration=first:normalize=0,atrim=0:{total.ToString("0.00", inv)}," +
                    $"afade=t=in:d=1.5,afade=t=out:st={(total - fadeOut).ToString("0.00", inv)}:d={fadeOut.ToString("0.00", inv)}," +
                    "loudnorm=I=-16:TP=-1.5[out]";
                args.AddRange(themePath is not null ? ["-stream_loop", "-1", "-i", themePath] : AmbientBed.InputArgs(bedMood!, total));
                args.AddRange(["-filter_complex", graph, "-map", "[out]",
                    "-t", total.ToString("0.00", inv), "-ar", "44100", "-b:a", "192k", outPath]);
            }

            await ProcessRunner.RunAsync(_ffmpeg, args, ct).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(voicePath);
        }
    }

    private async Task<double> ProbeDurationAsync(string path, CancellationToken ct)
    {
        var output = await ProcessRunner.RunAsync(_ffprobe, ["-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", path], ct).ConfigureAwait(false);
        return double.Parse(output.Trim(), CultureInfo.InvariantCulture);
    }
}
