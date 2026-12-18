using Flitzer.Application;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Flitzer.Api;

/// <summary>Only the server speaks: it says that a workspace changed, never what is in it.</summary>
public class WorkspaceHub : Hub;

public class SubjectUserId : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection) =>
        connection.User?.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
}

/// <summary>
/// Tells the members of a workspace, looked up at the moment of sending, that they should pull.
/// Someone removed is no longer in the list, so there are no subscriptions to revoke.
/// </summary>
public class WorkspaceNotifier(IHubContext<WorkspaceHub> hub, IAppDb db, ILogger<WorkspaceNotifier> logger)
{
    public async Task ChangedAsync(Guid workspaceId)
    {
        try
        {
            var members = await db.Seats
                .Where(s => s.WorkspaceId == workspaceId && s.UserId != null)
                .Select(s => s.UserId!.Value)
                .ToListAsync();
            await hub.Clients.Users([.. members.Select(m => m.ToString())]).SendAsync("changed", workspaceId);
        }
        catch (Exception exception)
        {
            // The change is saved; devices also pull on their own.
            logger.LogWarning(exception, "Could not notify members");
        }
    }
}

/// <summary>Notifies after any successful change to a workspace.</summary>
public class NotifyMembers(WorkspaceNotifier notifier) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var executed = await next();
        var route = context.RouteData.Values;
        if (!HttpMethods.IsGet(context.HttpContext.Request.Method) && executed.Exception is null
            && Guid.TryParse((route["workspaceId"] ?? route["id"])?.ToString(), out var workspaceId))
        {
            await notifier.ChangedAsync(workspaceId);
        }
    }
}
