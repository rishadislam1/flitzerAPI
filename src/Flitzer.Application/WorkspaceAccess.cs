using Flitzer.Domain;
using Microsoft.EntityFrameworkCore;

namespace Flitzer.Application;

public record Membership(Workspace Workspace, WorkspaceRole Role)
{
    public IReadOnlyList<Permission> Permissions =>
        Domain.Permissions.For(Role, Workspace.EditorsManageEnvironments);
}

/// <summary>
/// Every use of a workspace starts here. The role is read from the database each time, never from
/// the token, so a removed member loses access at once.
/// </summary>
public class WorkspaceAccess(IAppDb db)
{
    /// <summary>
    /// Refuses with "not found" for people outside the workspace, so ids reveal nothing, and with
    /// "forbidden" for members whose role does not allow it.
    /// </summary>
    public async Task<Membership> RequireAsync(Guid userId, Guid workspaceId, Permission permission, CancellationToken ct)
    {
        var found = await (
            from workspace in db.Workspaces
            join seat in db.Seats on workspace.Id equals seat.WorkspaceId
            where workspace.Id == workspaceId && workspace.DeletedAt == null && seat.UserId == userId
            select new { workspace, seat.Role }).SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();

        var membership = new Membership(found.workspace, found.Role);
        return membership.Permissions.Contains(permission)
            ? membership
            : throw new ForbiddenException("not_permitted", "Your role in this workspace does not allow this.");
    }
}
