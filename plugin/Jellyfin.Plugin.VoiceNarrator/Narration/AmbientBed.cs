using System.Globalization;
using System.Text;

namespace Jellyfin.Plugin.VoiceNarrator.Narration;

/// <summary>
/// Background music for titles without a theme song, synthesized by ffmpeg (no files to ship or license).
/// Each mood gets a slow pad; some add a pulse or plucked notes.
/// </summary>
public static class AmbientBed
{
    /// <summary>Returns ffmpeg input arguments (lavfi) for a bed of <paramref name="seconds"/> in the given mood.</summary>
    /// <param name="mood">Mood name.</param>
    /// <param name="seconds">Length in seconds.</param>
    /// <returns>Input arguments.</returns>
    public static IReadOnlyList<string> InputArgs(string mood, double seconds)
        => ["-f", "lavfi", "-i", Source(mood, seconds)];

    /// <summary>Gets the lavfi source graph for a mood.</summary>
    /// <param name="mood">Mood name.</param>
    /// <param name="seconds">Length in seconds.</param>
    /// <returns>The lavfi graph.</returns>
    public static string Source(string mood, double seconds)
    {
        var d = seconds.ToString("0.00", CultureInfo.InvariantCulture);
        var (expr, filters) = mood switch
        {
            // Low minor-second drone that swells slowly, plus a faint high whine.
            "scary" => (Pad([55, 58.27, 82.41], 0.06) + "+" + Swell(0.05) + "*0.025*sin(2*PI*1244.5*t)",
                "tremolo=f=0.25:d=0.35,lowpass=f=900,aecho=0.8:0.75:700|1300:0.35|0.25"),

            // Open fifths driven by a pulse, with a sub hit on every beat.
            "action" => (Pad([73.42, 110, 146.83], 0.07) + "+0.35*sin(2*PI*48*t)*exp(-9*mod(t,0.5))",
                "tremolo=f=4:d=0.25,lowpass=f=1800,aecho=0.8:0.6:250:0.25"),

            // Major chord with a light plucked arpeggio.
            "happy" => (Pad([261.63, 329.63, 392.0], 0.045) + "+" + Arpeggio([523.25, 659.25, 783.99, 659.25], 0.3, 0.09),
                "lowpass=f=4000,aecho=0.8:0.6:300:0.3"),

            // Major-seventh pad, soft and wide.
            "romantic" => (Pad([174.61, 220.0, 261.63, 329.63], 0.045) + "+" + Arpeggio([523.25, 440.0, 659.25, 440.0], 0.9, 0.05),
                "tremolo=f=0.2:d=0.2,lowpass=f=2500,aecho=0.8:0.8:900|1500:0.35|0.25"),

            // Minor chord over a low root, slow swell.
            _ => (Pad([73.42, 146.83, 174.61, 220.0], 0.05),
                "tremolo=f=0.15:d=0.3,lowpass=f=1400,aecho=0.8:0.7:800:0.3"),
        };

        return $"aevalsrc='{expr}':s=44100:d={d},{filters}";
    }

    // Each note is two slightly detuned sines (a cheap chorus), with a slow swell.
    private static string Pad(double[] freqs, double amp)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.Append(amp.ToString(inv)).Append('*').Append(Swell(0.07)).Append("*(");
        for (var i = 0; i < freqs.Length; i++)
        {
            var f = freqs[i].ToString("0.###", inv);
            var f2 = (freqs[i] * 1.004).ToString("0.###", inv);
            sb.Append(i == 0 ? string.Empty : "+").Append($"sin(2*PI*{f}*t)+sin(2*PI*{f2}*t)");
        }

        return sb.Append(')').ToString();
    }

    private static string Swell(double hz)
        => $"(0.7+0.3*sin(2*PI*{hz.ToString(CultureInfo.InvariantCulture)}*t))";

    // Plucked notes cycling through freqs, one every `step` seconds, each decaying quickly.
    private static string Arpeggio(double[] freqs, double step, double amp)
    {
        var inv = CultureInfo.InvariantCulture;
        var s = step.ToString(inv);
        var idx = $"mod(floor(t/{s}),{freqs.Length})";
        var f = freqs[^1].ToString("0.###", inv);
        for (var i = freqs.Length - 2; i >= 0; i--)
        {
            f = $"if(eq({idx},{i}),{freqs[i].ToString("0.###", inv)},{f})";
        }

        // Decay to ~3% by the next note, so the pitch change doesn't click.
        var decay = (3.5 / step).ToString("0.##", inv);
        return $"{amp.ToString(inv)}*sin(2*PI*{f}*t)*exp(-{decay}*mod(t,{s}))";
    }
}
