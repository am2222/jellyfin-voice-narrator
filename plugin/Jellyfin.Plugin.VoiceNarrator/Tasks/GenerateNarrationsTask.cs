using Jellyfin.Plugin.VoiceNarrator.Narration;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.VoiceNarrator.Tasks;

/// <summary>Scheduled task: narrate movies/series that don't have an up-to-date narration.</summary>
public sealed class GenerateNarrationsTask : IScheduledTask
{
    private readonly NarrationService _service;
    private readonly ILogger<GenerateNarrationsTask> _logger;

    /// <summary>Initializes a new instance of the <see cref="GenerateNarrationsTask"/> class.</summary>
    /// <param name="service">Narration service.</param>
    /// <param name="logger">Logger.</param>
    public GenerateNarrationsTask(NarrationService service, ILogger<GenerateNarrationsTask> logger)
    {
        _service = service;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Generate voice narrations";

    /// <inheritdoc />
    public string Key => "VoiceNarratorGenerate";

    /// <inheritdoc />
    public string Description => "Writes a mood-matched spoken intro (genres, ratings, cast, plot) for each movie and series and plays it as the theme song. Also voices titles requested in Seerr ahead of time.";

    /// <inheritdoc />
    public string Category => "Voice Narrator";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance!.Configuration;
        var items = _service.GetCandidates(config);
        var unavailable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int created = 0, failed = 0;
        var noEngine = false;

        for (var i = 0; i < items.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress.Report(100.0 * i / Math.Max(1, items.Count));
            if (config.MaxItemsPerRun > 0 && created >= config.MaxItemsPerRun)
            {
                _logger.LogInformation("Reached {Max} narrations for this run; the rest wait for the next run", config.MaxItemsPerRun);
                break;
            }

            try
            {
                var outcome = await _service.NarrateAsync(items[i], config, unavailable, force: false, cancellationToken).ConfigureAwait(false);
                if (outcome == NarrationOutcome.Created)
                {
                    created++;
                }
                else if (outcome == NarrationOutcome.NoEngine)
                {
                    _logger.LogWarning("No voice engine available (all out of quota or not configured); stopping until the next run");
                    noEngine = true;
                    break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                _logger.LogError(ex, "Narration failed for {Name}", items[i].Name);
            }
        }

        _logger.LogInformation("Voice narrations: {Created} created, {Failed} failed, {Total} items checked", created, failed, items.Count);

        // Seerr requests that haven't arrived yet: voice them now so they're ready on arrival.
        if (!noEngine)
        {
            var (pregenerated, _) = await _service.PregenerateRequestsAsync(config, unavailable, cancellationToken).ConfigureAwait(false);
            if (pregenerated > 0)
            {
                _logger.LogInformation("Pre-generated {Count} narrations for Seerr requests", pregenerated);
            }
        }
        progress.Report(100);
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return
        [
            new TaskTriggerInfo { Type = TaskTriggerInfoType.DailyTrigger, TimeOfDayTicks = TimeSpan.FromHours(3).Ticks },
        ];
    }
}
