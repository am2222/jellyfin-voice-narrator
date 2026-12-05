using System.Diagnostics;

namespace Jellyfin.Plugin.VoiceNarrator.Music;

/// <summary>Runs ffmpeg, ffprobe and yt-dlp.</summary>
internal static class ProcessRunner
{
    /// <summary>Runs a program and returns its standard output; throws if it fails or times out.</summary>
    /// <param name="exe">Program path.</param>
    /// <param name="args">Arguments.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <param name="timeout">Optional time limit.</param>
    /// <returns>Standard output.</returns>
    public static async Task<string> RunAsync(string exe, IEnumerable<string> args, CancellationToken ct, TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeout is { } t)
        {
            cts.CancelAfter(t);
        }

        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {exe}");
        var stdout = p.StandardOutput.ReadToEndAsync(cts.Token);
        var stderr = p.StandardError.ReadToEndAsync(cts.Token);
        try
        {
            await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            p.Kill(entireProcessTree: true);
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            throw new TimeoutException($"{Path.GetFileName(exe)} took longer than {timeout}");
        }

        if (p.ExitCode != 0)
        {
            throw new InvalidOperationException($"{Path.GetFileName(exe)} exited {p.ExitCode}: {(await stderr.ConfigureAwait(false)).Trim()}");
        }

        return await stdout.ConfigureAwait(false);
    }
}
