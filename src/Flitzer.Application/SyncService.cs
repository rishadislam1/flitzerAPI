using System.Text.Json;
using Flitzer.Domain;
using Microsoft.EntityFrameworkCore;

namespace Flitzer.Application;

/// <summary>
/// Synchronization of shared items. Devices pull what changed since their cursor and push what
/// they changed, naming the version they started from. Nothing depends on a notification arriving.
/// </summary>
public class SyncService(IAppDb db, WorkspaceAccess access, TimeProvider clock)
{
    public const int MaxItems = 5000;
    public const int KeptVersions = 50;
    public const int PageSize = 200;

    // A page also ends here, so a pull of large requests stays a reasonable size.
    private const int PageCharacters = 4_000_000;

    public async Task<PullResponse> PullAsync(Guid userId, Guid workspaceId, long since, CancellationToken ct)
    {
        await access.RequireAsync(userId, workspaceId, Permission.ViewWorkspace, ct);
        var rows = await db.Items.AsNoTracking()
            .Where(i => i.WorkspaceId == workspaceId && i.Seq > since)
            .OrderBy(i => i.Seq)
            .Take(PageSize + 1)
            .ToListAsync(ct);

        var taken = 0;
        var characters = 0;
        while (taken < Math.Min(rows.Count, PageSize) && characters < PageCharacters)
        {
            characters += rows[taken++].Content.Length;
        }

        var page = rows[..taken];
        return new PullResponse(page.Count > 0 ? page[^1].Seq : since, rows.Count > taken, [.. page.Select(Response)]);
    }

    public Task<PushResponse> PushAsync(Guid userId, Guid workspaceId, PushRequest request, CancellationToken ct) =>
        db.InTransactionAsync(async () =>
        {
            // One writer per workspace at a time: change numbers are then committed in order.
            await db.LockWorkspaceAsync(workspaceId, ct);
            var membership = await access.RequireAsync(userId, workspaceId, Permission.ViewWorkspace, ct);
            var results = new List<ChangeResult>();
            foreach (var change in request.Changes)
            {
                results.Add(await ApplyAsync(userId, membership, change, ct));
                await db.SaveChangesAsync(ct);
            }

            return new PushResponse(results);
        }, ct);

    private async Task<ChangeResult> ApplyAsync(Guid userId, Membership membership, ItemChange change, CancellationToken ct)
    {
        var workspace = membership.Workspace;
        var id = change.Id!.Value;
        var kind = change.Kind!.Value;
        ChangeResult Reject(string code) => new(id, ChangeStatus.Rejected, code, null);

        var needed = kind == SyncKind.Environment ? Permission.ManageEnvironments : Permission.ManageCollections;
        if (!membership.Permissions.Contains(needed))
        {
            return Reject("not_permitted");
        }

        var item = await db.Items.FirstOrDefaultAsync(i => i.WorkspaceId == workspace.Id && i.Id == id, ct);
        if (item is not null && item.Kind != kind)
        {
            return Reject("wrong_kind");
        }

        if (item is not null && item.Version != change.BaseVersion)
        {
            // A repeat of a change that did arrive, for example after a lost answer, is not a conflict.
            return Same(item, change)
                ? new(id, ChangeStatus.Applied, null, Response(item))
                : new(id, ChangeStatus.Conflict, "version_conflict", Response(item));
        }

        if (item is null && change.Deleted)
        {
            return new(id, ChangeStatus.Applied, null, null);
        }

        if (!change.Deleted)
        {
            if (string.IsNullOrWhiteSpace(change.Name) || !IsObject(change.Content))
            {
                return Reject("invalid_item");
            }

            if (await PlacementErrorAsync(workspace.Id, id, kind, change.ParentId, ct) is { } error)
            {
                return Reject(error);
            }
        }

        if (item is null)
        {
            if (await db.Items.CountAsync(i => i.WorkspaceId == workspace.Id && !i.Deleted, ct) >= MaxItems)
            {
                return Reject("too_many");
            }

            item = new SyncItem
            {
                WorkspaceId = workspace.Id,
                Id = id,
                Kind = kind,
                Name = change.Name,
                CreatedBy = userId,
                CreatedAt = clock.GetUtcNow(),
            };
            db.Items.Add(item);
        }

        if (change.Deleted)
        {
            await DeleteAsync(userId, workspace, item, ct);
        }
        else
        {
            item.ParentId = change.ParentId;
            item.Name = change.Name;
            item.Position = change.Position!.Value;
            item.Content = change.Content;
            item.Deleted = false;
            await RecordAsync(userId, workspace, item, ct);
        }

        return new(id, ChangeStatus.Applied, null, Response(item));
    }

    /// <summary>Deletes an item and everything inside it, leaving markers for other devices.</summary>
    internal async Task DeleteAsync(Guid userId, Workspace workspace, SyncItem item, CancellationToken ct)
    {
        var live = await db.Items
            .Where(i => i.WorkspaceId == workspace.Id && !i.Deleted && i.ParentId != null)
            .ToListAsync(ct);
        var doomed = new List<SyncItem> { item };
        for (var next = 0; next < doomed.Count; next++)
        {
            doomed.AddRange(live.Where(i => i.ParentId == doomed[next].Id && !doomed.Contains(i)));
        }

        foreach (var each in doomed)
        {
            each.Deleted = true;
            await RecordAsync(userId, workspace, each, ct);
        }
    }

    /// <summary>Numbers a change and keeps a copy of the result. Call with the workspace locked.</summary>
    internal async Task RecordAsync(Guid userId, Workspace workspace, SyncItem item, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        item.Version++;
        item.Seq = ++workspace.ChangeSeq;
        item.UpdatedBy = userId;
        item.UpdatedAt = now;
        db.Revisions.Add(new ItemRevision
        {
            WorkspaceId = workspace.Id,
            ItemId = item.Id,
            Version = item.Version,
            Kind = item.Kind,
            ParentId = item.ParentId,
            Name = item.Name,
            Content = item.Content,
            Deleted = item.Deleted,
            ChangedBy = userId,
            At = now,
        });
        var oldest = item.Version - KeptVersions;
        db.Revisions.RemoveRange(await db.Revisions
            .Where(r => r.WorkspaceId == workspace.Id && r.ItemId == item.Id && r.Version <= oldest)
            .ToListAsync(ct));
    }

    // Walks to the top: the parents must exist, hold things, and not include the item itself.
    private async Task<string?> PlacementErrorAsync(Guid workspaceId, Guid id, SyncKind kind, Guid? parentId, CancellationToken ct)
    {
        if (kind is SyncKind.Collection or SyncKind.Environment)
        {
            return parentId is null ? null : "invalid_parent";
        }

        var seen = new HashSet<Guid> { id };
        var above = parentId;
        while (true)
        {
            if (above is not { } next || !seen.Add(next))
            {
                return "invalid_parent";
            }

            var parent = await db.Items.FirstOrDefaultAsync(i => i.WorkspaceId == workspaceId && i.Id == next, ct);
            if (parent is null || parent.Deleted)
            {
                return "parent_missing";
            }

            if (parent.Kind is not (SyncKind.Collection or SyncKind.Folder))
            {
                return "invalid_parent";
            }

            if (parent.Kind == SyncKind.Collection)
            {
                return null;
            }

            above = parent.ParentId;
        }
    }

    public async Task<List<VersionResponse>> VersionsAsync(Guid userId, Guid workspaceId, Guid itemId, CancellationToken ct)
    {
        await access.RequireAsync(userId, workspaceId, Permission.ViewWorkspace, ct);
        return await (
            from r in db.Revisions
            join u in db.Users on r.ChangedBy equals u.Id
            where r.WorkspaceId == workspaceId && r.ItemId == itemId
            orderby r.Version descending
            select new VersionResponse(r.Version, r.Name, r.ParentId, r.Content, r.Deleted, r.ChangedBy, u.DisplayName, r.At))
            .ToListAsync(ct);
    }

    /// <summary>What members did, newest first. Unlike the audit log, every member may read it.</summary>
    public async Task<List<ActivityResponse>> ActivityAsync(Guid userId, Guid workspaceId, DateTimeOffset? before, CancellationToken ct)
    {
        await access.RequireAsync(userId, workspaceId, Permission.ViewWorkspace, ct);
        var until = before ?? DateTimeOffset.MaxValue;
        var changes = await (
            from r in db.Revisions
            join u in db.Users on r.ChangedBy equals u.Id
            where r.WorkspaceId == workspaceId && r.At < until
            orderby r.At descending
            select new { r.At, r.Version, r.Deleted, r.Kind, r.ItemId, r.Name, r.ChangedBy, u.DisplayName })
            .Take(Audit.PageSize)
            .ToListAsync(ct);
        var people = await (
            from e in db.AuditEvents
            join u in db.Users on e.UserId equals (Guid?)u.Id
            where e.WorkspaceId == workspaceId && e.At < until
                && (e.Action.StartsWith("member.") || e.Action.StartsWith("monitor.") || e.Action.StartsWith("workspace.") || e.Action == "invitation.accepted")
            orderby e.At descending
            select new { e.At, e.Action, e.UserId, u.DisplayName })
            .Take(Audit.PageSize)
            .ToListAsync(ct);

        return
        [
            .. changes
                .Select(c => new ActivityResponse(
                    c.At,
                    $"{c.Kind.ToString().ToLowerInvariant()}.{(c.Deleted ? "deleted" : c.Version == 1 ? "created" : "updated")}",
                    c.ChangedBy, c.DisplayName, c.ItemId, c.Name))
                .Concat(people.Select(p => new ActivityResponse(p.At, p.Action, p.UserId, p.DisplayName, null, null)))
                .OrderByDescending(a => a.At)
                .Take(Audit.PageSize),
        ];
    }

    private static bool Same(SyncItem item, ItemChange change) =>
        change.Deleted
            ? item.Deleted
            : !item.Deleted && item.ParentId == change.ParentId && item.Name == change.Name
                && item.Position == change.Position && item.Content == change.Content;

    private static bool IsObject(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static SyncItemResponse Response(SyncItem i) =>
        new(i.Id, i.Kind, i.ParentId, i.Name, i.Position, i.Content, i.Version, i.Deleted, i.UpdatedBy, i.UpdatedAt);
}
