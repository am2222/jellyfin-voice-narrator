using System.Net.Mime;
using Jellyfin.Plugin.VoiceNarrator.Tts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.VoiceNarrator.Api;

/// <summary>Lists each engine's voices for the settings page.</summary>
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("VoiceNarrator")]
[Produces(MediaTypeNames.Application.Json)]
public class VoicesController : ControllerBase
{
    private readonly IHttpClientFactory _httpClientFactory;

    /// <summary>Initializes a new instance of the <see cref="VoicesController"/> class.</summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    public VoicesController(IHttpClientFactory httpClientFactory) => _httpClientFactory = httpClientFactory;

    /// <summary>Gets the voices an engine offers (for Typecast and ElevenLabs, the ones the saved API key can use).</summary>
    /// <param name="engine">gemini, openai, typecast or elevenlabs.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The voices, or an error message.</returns>
    [HttpGet("Voices/{engine}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyList<VoiceOption>>> GetVoices([FromRoute] string engine, CancellationToken ct)
    {
        try
        {
            using var http = _httpClientFactory.CreateClient(nameof(VoicesController));
            return Ok(await VoiceCatalog.ListAsync(engine, http, Plugin.Instance!.Configuration, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is EngineUnavailableException or HttpRequestException or ArgumentException)
        {
            return BadRequest(ex.Message);
        }
    }
}
