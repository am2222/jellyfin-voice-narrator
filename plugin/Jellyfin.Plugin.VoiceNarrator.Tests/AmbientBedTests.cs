using System.Diagnostics;
using Jellyfin.Plugin.VoiceNarrator.Narration;
using Xunit;

namespace Jellyfin.Plugin.VoiceNarrator.Tests;

public class AmbientBedTests
{
    [Theory]
    [InlineData("scary")]
    [InlineData("action")]
    [InlineData("happy")]
    [InlineData("romantic")]
    [InlineData("dramatic")]
    public void Bed_RendersWithFfmpeg(string mood)
    {
        var ffmpeg = new[] { "/opt/homebrew/bin/ffmpeg", "/usr/bin/ffmpeg", "/usr/lib/jellyfin-ffmpeg/ffmpeg" }.FirstOrDefault(File.Exists);
        if (ffmpeg is null)
        {
            return; // no ffmpeg on this machine; the graph is still checked on machines that have one
        }

        var psi = new ProcessStartInfo(ffmpeg) { RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "-hide_banner", "-loglevel", "error" }.Concat(AmbientBed.InputArgs(mood, 2)).Concat(["-f", "null", "-"]))
        {
            psi.ArgumentList.Add(a);
        }

        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, err);
    }

    [Fact]
    public void UnknownMood_FallsBackToDramaticBed()
        => Assert.Equal(AmbientBed.Source("dramatic", 5), AmbientBed.Source("something-else", 5));
}
