using Flitzer.Domain;
using Microsoft.EntityFrameworkCore;

namespace Flitzer.Application;

public class WorkspaceService(IAppDb db, WorkspaceAccess access, Audit audit, TimeProvider clock)
{
    public async Task<List<WorkspaceResponse>> ListAsync(Guid userId, CancellationToken ct)
    {
        var rows = await (
            from workspace in db.Workspaces
            join seat in db.Seats on workspace.Id equals seat.WorkspaceId
            where seat.UserId == userId && workspace.DeletedAt == null
            orderby workspace.Name
            select new { workspace, seat.Role, Used = db.Seats.Count(s => s.WorkspaceId == workspace.Id) })
            .ToListAsync(ct);
        return [.. rows.Select(r => Response(new Membership(r.workspace, r.Role), r.Used))];
    }

    public async Task<WorkspaceResponse> GetAsync(Guid userId, Guid id, CancellationToken ct)
    {
        var membership = await access.RequireAsync(userId, id, Permission.ViewWorkspace, ct);
        return Response(membership, await db.Seats.CountAsync(s => s.WorkspaceId == id, ct));
    }

    /// <summary>The creator takes the first seat as owner.</summary>
    public async Task<WorkspaceResponse> CreateAsync(Guid userId, CreateWorkspaceRequest request, CancellationToken ct)
    {
        if (request.OrganizationId is { } organizationId
            && !await db.Organizations.AnyAsync(o => o.Id == organizationId && o.OwnerId == userId, ct))
        {
            throw new NotFoundException("There is no such organization.");
        }

        var now = clock.GetUtcNow();
        var workspace = new Workspace
        {
            OrganizationId = request.OrganizationId,
            Name = Text.Required(request.Name, "name"),
            Description = request.Description?.Trim() ?? "",
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Workspaces.Add(workspace);
        db.Seats.Add(new WorkspaceSeat
        {
            WorkspaceId = workspace.Id,
            SeatNo = 1,
            UserId = userId,
            Role = WorkspaceRole.Owner,
            CreatedAt = now,
        });
        audit.Add("workspace.created", userId, workspace.Id);
        await db.SaveChangesAsync(ct);
        return Response(new Membership(workspace, WorkspaceRole.Owner), 1);
    }

    public async Task<WorkspaceResponse> UpdateSettingsAsync(Guid userId, Guid id, WorkspaceSettingsRequest request, CancellationToken ct)
    {
        var membership = await access.RequireAsync(userId, id, Permission.ManageWorkspace, ct);
        var workspace = membership.Workspace;
        workspace.Name = Text.Required(request.Name, "name");
        workspace.Description = request.Description.Trim();
        workspace.EditorsManageEnvironments = request.EditorsManageEnvironments!.Value;
        workspace.InvitationDays = request.InvitationDays!.Value;
        workspace.UpdatedAt = clock.GetUtcNow();
        audit.Add("workspace.settings_changed", userId, id);
        await db.SaveChangesAsync(ct);
        return Response(membership, await db.Seats.CountAsync(s => s.WorkspaceId == id, ct));
    }

    public async Task DeleteAsync(Guid userId, Guid id, CancellationToken ct)
    {
        var membership = await access.RequireAsync(userId, id, Permission.ManageWorkspace, ct);
        membership.Workspace.DeletedAt = clock.GetUtcNow();
        audit.Add("workspace.deleted", userId, id);
        await db.SaveChangesAsync(ct);
    }

    private static WorkspaceResponse Response(Membership membership, int seatsUsed)
    {
        var w = membership.Workspace;
        return new(w.Id, w.OrganizationId, w.Name, w.Description, w.EditorsManageEnvironments, w.InvitationDays,
            membership.Role, membership.Permissions, seatsUsed, Seats.Limit, w.CreatedAt);
    }
}
