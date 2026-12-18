using Flitzer.Application;
using Microsoft.AspNetCore.Mvc;

namespace Flitzer.Api.Controllers;

[Route("api/v1/workspaces/{workspaceId:guid}/monitors")]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
public class MonitorsController(MonitorService monitors) : ApiController
{
    [HttpGet]
    public Task<List<MonitorResponse>> List(Guid workspaceId, CancellationToken ct) =>
        monitors.ListAsync(UserId, workspaceId, ct);

    [HttpPost, ProducesResponseType<MonitorResponse>(StatusCodes.Status201Created)]
    public async Task<ActionResult<MonitorResponse>> Create(
        Guid workspaceId, MonitorRequest request, CancellationToken ct)
    {
        var made = await monitors.CreateAsync(UserId, workspaceId, request, ct);
        return CreatedAtAction(nameof(Get), new { workspaceId, monitorId = made.Id }, made);
    }

    [HttpGet("{monitorId:guid}")]
    public Task<MonitorResponse> Get(Guid workspaceId, Guid monitorId, CancellationToken ct) =>
        monitors.GetAsync(UserId, workspaceId, monitorId, ct);

    [HttpPut("{monitorId:guid}")]
    public Task<MonitorResponse> Update(
        Guid workspaceId, Guid monitorId, MonitorRequest request, CancellationToken ct) =>
        monitors.UpdateAsync(UserId, workspaceId, monitorId, request, ct);

    [HttpDelete("{monitorId:guid}"), ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid workspaceId, Guid monitorId, CancellationToken ct)
    {
        await monitors.DeleteAsync(UserId, workspaceId, monitorId, ct);
        return NoContent();
    }

    [HttpPost("{monitorId:guid}/pause")]
    public Task<MonitorResponse> Pause(Guid workspaceId, Guid monitorId, CancellationToken ct) =>
        monitors.PauseAsync(UserId, workspaceId, monitorId, true, ct);

    [HttpPost("{monitorId:guid}/resume")]
    public Task<MonitorResponse> Resume(Guid workspaceId, Guid monitorId, CancellationToken ct) =>
        monitors.PauseAsync(UserId, workspaceId, monitorId, false, ct);

    /// <summary>Queues a run now.</summary>
    [HttpPost("{monitorId:guid}/runs")]
    public Task<RunSummary> Run(Guid workspaceId, Guid monitorId, CancellationToken ct) =>
        monitors.RunNowAsync(UserId, workspaceId, monitorId, ct);

    /// <summary>Execution history, newest first.</summary>
    [HttpGet("{monitorId:guid}/runs")]
    public Task<List<RunSummary>> Runs(Guid workspaceId, Guid monitorId, Guid? before, CancellationToken ct) =>
        monitors.RunsAsync(UserId, workspaceId, monitorId, before, ct);

    /// <summary>One run with its test report and logs.</summary>
    [HttpGet("{monitorId:guid}/runs/{runId:guid}")]
    public Task<RunDetail> Report(Guid workspaceId, Guid monitorId, Guid runId, CancellationToken ct) =>
        monitors.RunAsync(UserId, workspaceId, monitorId, runId, ct);

    [HttpGet("{monitorId:guid}/stats")]
    public Task<MonitorStats> Stats(Guid workspaceId, Guid monitorId, CancellationToken ct, int days = 7) =>
        monitors.StatsAsync(UserId, workspaceId, monitorId, days, ct);

    [HttpGet("{monitorId:guid}/alerts")]
    public Task<List<AlertResponse>> Alerts(Guid workspaceId, Guid monitorId, CancellationToken ct) =>
        monitors.AlertsAsync(UserId, workspaceId, monitorId, ct);
}

public class MonitoringController(MonitorService monitors) : ApiController
{
    /// <summary>What this server allows, and what it is set up to do.</summary>
    [HttpGet("api/v1/monitoring/limits")]
    public MonitorLimits Limits() => monitors.Limits();
}
