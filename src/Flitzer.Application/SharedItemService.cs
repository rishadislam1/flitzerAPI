using System.Text.Json.Nodes;
using Flitzer.Domain;
using Microsoft.EntityFrameworkCore;

namespace Flitzer.Application;

/// <summary>
/// Names and descriptions of a workspace's collections and environments: a narrow view of the
/// synchronized items, so both always agree.
/// </summary>
public class SharedItemService(IAppDb db, WorkspaceAccess access, SyncService sync, TimeProvider clock)
{
    /// <summary>Keeps a workspace from being filled without end.</summary>
    public const int MaxPerWorkspace = 1000;

    public static ConflictException Stale() =>
        new("version_conflict", "It was changed meanwhile. Read it again and repeat your change.");

    public async Task<List<SharedItemResponse>> ListAsync(Guid userId, Guid workspaceId, SyncKind kind, CancellationToken ct)
    {
        await access.RequireAsync(userId, workspaceId, Permission.ViewWorkspace, ct);
        var items = await db.Items.AsNoTracking()
            .Where(i => i.WorkspaceId == workspaceId && i.Kind == kind && !i.Deleted)
            .OrderBy(i => i.Name)
            .ToListAsync(ct);
        return [.. items.Select(Response)];
    }

    public Task<SharedItemResponse> CreateAsync(Guid userId, Guid workspaceId, SyncKind kind,
        CreateSharedItemRequest request, CancellationToken ct) =>
        WriteAsync(userId, workspaceId, kind, async workspace =>
        {
            if (await db.Items.CountAsync(i => i.WorkspaceId == workspaceId && i.Kind == kind && !i.Deleted, ct)
                >= MaxPerWorkspace)
            {
                throw new ConflictException("too_many", $"A workspace holds at most {MaxPerWorkspace} of these.");
            }

            var item = new SyncItem
            {
                WorkspaceId = workspaceId,
                Id = Guid.CreateVersion7(),
                Kind = kind,
                Name = Text.Required(request.Name, "name"),
                Content = WithDescription("{}", request.Description?.Trim() ?? ""),
                CreatedBy = userId,
                CreatedAt = clock.GetUtcNow(),
            };
            db.Items.Add(item);
            await sync.RecordAsync(userId, workspace, item, ct);
            return item;
        }, ct);

    public Task<SharedItemResponse> UpdateAsync(Guid userId, Guid workspaceId, SyncKind kind, Guid id,
        UpdateSharedItemRequest request, CancellationToken ct) =>
        WriteAsync(userId, workspaceId, kind, async workspace =>
        {
            var item = await FindAsync(workspaceId, kind, id, ct);
            if (item.Version != request.Version)
            {
                throw Stale();
            }

            item.Name = Text.Required(request.Name, "name");
            item.Content = WithDescription(item.Content, request.Description.Trim());
            await sync.RecordAsync(userId, workspace, item, ct);
            return item;
        }, ct);

    public Task DeleteAsync(Guid userId, Guid workspaceId, SyncKind kind, Guid id, CancellationToken ct) =>
        WriteAsync(userId, workspaceId, kind, async workspace =>
        {
            var item = await FindAsync(workspaceId, kind, id, ct);
            await sync.DeleteAsync(userId, workspace, item, ct);
            return item;
        }, ct);

    private Task<SharedItemResponse> WriteAsync(Guid userId, Guid workspaceId, SyncKind kind,
        Func<Workspace, Task<SyncItem>> work, CancellationToken ct) =>
        db.InTransactionAsync(async () =>
        {
            await db.LockWorkspaceAsync(workspaceId, ct);
            var permission = kind == SyncKind.Environment ? Permission.ManageEnvironments : Permission.ManageCollections;
            var membership = await access.RequireAsync(userId, workspaceId, permission, ct);
            var item = await work(membership.Workspace);
            await db.SaveChangesAsync(ct);
            return Response(item);
        }, ct);

    // The workspace is part of the lookup, so an id from another workspace finds nothing.
    private async Task<SyncItem> FindAsync(Guid workspaceId, SyncKind kind, Guid id, CancellationToken ct) =>
        await db.Items.SingleOrDefaultAsync(
            i => i.Id == id && i.WorkspaceId == workspaceId && i.Kind == kind && !i.Deleted, ct)
        ?? throw new NotFoundException();

    private static string WithDescription(string content, string description)
    {
        var json = JsonNode.Parse(content)!.AsObject();
        json["description"] = description;
        return json.ToJsonString();
    }

    private static SharedItemResponse Response(SyncItem i) =>
        new(i.Id, i.Name, JsonNode.Parse(i.Content)!["description"]?.ToString() ?? "", i.Version, i.UpdatedBy,
            i.CreatedAt, i.UpdatedAt);
}
