using Jellyfin.Plugin.VoiceNarrator.Narration;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.VoiceNarrator.Tasks;

/// <summary>Manual task: delete all narrations and restore original theme songs.</summary>
public sealed class RemoveNarrationsTask : IScheduledTask
{
    private readonly NarrationService _service;
    private readonly ILogger<RemoveNarrationsTask> _logger;

    /// <summary>Initializes a new instance of the <see cref="RemoveNarrationsTask"/> class.</summary>
    /// <param name="service">Narration service.</param>
    /// <param name="logger">Logger.</param>
    public RemoveNarrationsTask(NarrationService service, ILogger<RemoveNarrationsTask> logger)
    {
        _service = service;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Remove voice narrations";

    /// <inheritdoc />
    public string Key => "VoiceNarratorRemove";

    /// <inheritdoc />
    public string Description => "Deletes every generated narration and puts the original theme songs back. Run this before uninstalling.";

    /// <inheritdoc />
    public string Category => "Voice Narrator";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var all = new Configuration.PluginConfiguration { IncludeMovies = true, IncludeSeries = true };
        var items = _service.GetCandidates(all);
        var removed = 0;
        for (var i = 0; i < items.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress.Report(100.0 * i / Math.Max(1, items.Count));
            try
            {
                if (await _service.RemoveAsync(items[i], cancellationToken).ConfigureAwait(false))
                {
                    removed++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Could not remove narration for {Name}", items[i].Name);
            }
        }

        _logger.LogInformation("Removed {Removed} voice narrations", removed);
        progress.Report(100);
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => [];
}
