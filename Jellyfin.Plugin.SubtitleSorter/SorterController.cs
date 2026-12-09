namespace Jellyfin.Plugin.SubtitleSorter.Test;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

public sealed class InspectRequest
{
    public string Path { get; set; } = string.Empty;
    public bool BrokenLinks { get; set; }
    public bool Repair { get; set; }
}

[ApiController]
[Route("SubtitleSorterTest")]
[Authorize(Policy = MediaBrowser.Common.Api.Policies.RequiresElevation)]
public sealed class SorterController : ControllerBase
{
    [HttpGet("Report")]
    public ActionResult Report()
    {
        var plugin = Plugin.Instance;
        return plugin == null ? StatusCode(503) : Ok(new { Running = plugin.IsRunning, Report = plugin.LastReport });
    }

    [HttpPost("Inspect")]
    public async Task<ActionResult> Inspect([FromBody] InspectRequest request, CancellationToken token)
    {
        if (request.Repair && !request.BrokenLinks) return BadRequest("Repair requires broken-link inspection mode.");
        try
        {
            var plugin = Plugin.Instance;
            if (plugin == null) return StatusCode(503);
            return Ok(await plugin.Inspect(request.Path, request.BrokenLinks, request.Repair, token).ConfigureAwait(false));
        }
        catch (ArgumentException ex) { return BadRequest(ex.Message); }
        catch (InvalidOperationException ex) { return Conflict(ex.Message); }
    }
}
