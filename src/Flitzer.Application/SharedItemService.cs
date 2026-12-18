using Flitzer.Domain;
using Microsoft.EntityFrameworkCore;

namespace Flitzer.Application;

/// <summary>Names and descriptions of what a workspace shares.</summary>
public class SharedItemService(IAppDb db, WorkspaceAccess access, Audit audit, TimeProvider clock)
{
    /// <summary>Keeps a workspace from being filled without end.</summary>
    public const int MaxPerWorkspace = 1000;

    public Task<List<SharedItemResponse>> ListCollectionsAsync(Guid userId, Guid workspaceId, CancellationToken ct) =>
        ListAsync(db.Collections, userId, workspaceId, ct);

    public Task<List<SharedItemResponse>> ListEnvironmentsAsync(Guid userId, Guid workspaceId, CancellationToken ct) =>
        ListAsync(db.Environments, userId, workspaceId, ct);

    public Task<SharedItemResponse> CreateCollectionAsync(Guid userId, Guid workspaceId, CreateSharedItemRequest request, CancellationToken ct) =>
        CreateAsync(db.Collections, "collection", Permission.ManageCollections, userId, workspaceId, request,
            name => new SharedCollection { Name = name }, ct);

    public Task<SharedItemResponse> CreateEnvironmentAsync(Guid userId, Guid workspaceId, CreateSharedItemRequest request, CancellationToken ct) =>
        CreateAsync(db.Environments, "environment", Permission.ManageEnvironments, userId, workspaceId, request,
            name => new SharedEnvironment { Name = name }, ct);

    public Task<SharedItemResponse> UpdateCollectionAsync(Guid userId, Guid workspaceId, Guid id, UpdateSharedItemRequest request, CancellationToken ct) =>
        UpdateAsync(db.Collections, "collection", Permission.ManageCollections, userId, workspaceId, id, request, ct);

    public Task<SharedItemResponse> UpdateEnvironmentAsync(Guid userId, Guid workspaceId, Guid id, UpdateSharedItemRequest request, CancellationToken ct) =>
        UpdateAsync(db.Environments, "environment", Permission.ManageEnvironments, userId, workspaceId, id, request, ct);

    public Task DeleteCollectionAsync(Guid userId, Guid workspaceId, Guid id, CancellationToken ct) =>
        DeleteAsync(db.Collections, "collection", Permission.ManageCollections, userId, workspaceId, id, ct);

    public Task DeleteEnvironmentAsync(Guid userId, Guid workspaceId, Guid id, CancellationToken ct) =>
        DeleteAsync(db.Environments, "environment", Permission.ManageEnvironments, userId, workspaceId, id, ct);

    public static ConflictException Stale() =>
        new("version_conflict", "It was changed meanwhile. Read it again and repeat your change.");

    private async Task<List<SharedItemResponse>> ListAsync<T>(DbSet<T> set, Guid userId, Guid workspaceId, CancellationToken ct)
        where T : SharedItem
    {
        await access.RequireAsync(userId, workspaceId, Permission.ViewWorkspace, ct);
        var items = await set.AsNoTracking()
            .Where(i => i.WorkspaceId == workspaceId && i.DeletedAt == null)
            .OrderBy(i => i.Name)
            .ToListAsync(ct);
        return [.. items.Select(Response)];
    }

    private async Task<SharedItemResponse> CreateAsync<T>(DbSet<T> set, string kind, Permission permission, Guid userId,
        Guid workspaceId, CreateSharedItemRequest request, Func<string, T> make, CancellationToken ct)
        where T : SharedItem
    {
        await access.RequireAsync(userId, workspaceId, permission, ct);
        if (await set.CountAsync(i => i.WorkspaceId == workspaceId && i.DeletedAt == null, ct) >= MaxPerWorkspace)
        {
            throw new ConflictException("too_many", $"A workspace holds at most {MaxPerWorkspace} of these.");
        }

        var item = make(Text.Required(request.Name, "name"));
        item.WorkspaceId = workspaceId;
        item.Description = request.Description?.Trim() ?? "";
        item.CreatedBy = item.UpdatedBy = userId;
        item.CreatedAt = item.UpdatedAt = clock.GetUtcNow();
        set.Add(item);
        audit.Add($"{kind}.created", userId, workspaceId, item.Id);
        await db.SaveChangesAsync(ct);
        return Response(item);
    }

    private async Task<SharedItemResponse> UpdateAsync<T>(DbSet<T> set, string kind, Permission permission, Guid userId,
        Guid workspaceId, Guid id, UpdateSharedItemRequest request, CancellationToken ct)
        where T : SharedItem
    {
        await access.RequireAsync(userId, workspaceId, permission, ct);
        var item = await FindAsync(set, workspaceId, id, ct);
        if (item.Version != request.Version)
        {
            throw Stale();
        }

        item.Name = Text.Required(request.Name, "name");
        item.Description = request.Description.Trim();
        item.Version++;
        item.UpdatedBy = userId;
        item.UpdatedAt = clock.GetUtcNow();
        audit.Add($"{kind}.updated", userId, workspaceId, id);
        // Version is a concurrency token: a change made meanwhile fails the save.
        await db.SaveChangesAsync(ct);
        return Response(item);
    }

    private async Task DeleteAsync<T>(DbSet<T> set, string kind, Permission permission, Guid userId, Guid workspaceId,
        Guid id, CancellationToken ct)
        where T : SharedItem
    {
        await access.RequireAsync(userId, workspaceId, permission, ct);
        var item = await FindAsync(set, workspaceId, id, ct);
        item.DeletedAt = clock.GetUtcNow();
        item.Version++;
        audit.Add($"{kind}.deleted", userId, workspaceId, id);
        await db.SaveChangesAsync(ct);
    }

    // The workspace is part of the lookup, so an id from another workspace finds nothing.
    private static async Task<T> FindAsync<T>(DbSet<T> set, Guid workspaceId, Guid id, CancellationToken ct)
        where T : SharedItem =>
        await set.SingleOrDefaultAsync(i => i.Id == id && i.WorkspaceId == workspaceId && i.DeletedAt == null, ct)
        ?? throw new NotFoundException();

    private static SharedItemResponse Response(SharedItem i) =>
        new(i.Id, i.Name, i.Description, i.Version, i.UpdatedBy, i.CreatedAt, i.UpdatedAt);
}
