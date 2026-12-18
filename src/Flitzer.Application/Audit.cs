using Flitzer.Domain;
using Microsoft.EntityFrameworkCore;

namespace Flitzer.Application;

/// <summary>
/// Records who did what. An event is added to the same unit of work as the change it describes,
/// so one is never saved without the other. It holds ids only: no names, addresses or tokens.
/// </summary>
public class Audit(IAppDb db, TimeProvider clock)
{
    public const int PageSize = 100;

    public void Add(string action, Guid? userId, Guid? workspaceId = null, Guid? subjectId = null) =>
        db.AuditEvents.Add(new AuditEvent
        {
            Action = action,
            UserId = userId,
            WorkspaceId = workspaceId,
            SubjectId = subjectId,
            At = clock.GetUtcNow(),
        });

    public Task<List<AuditEventResponse>> ForWorkspaceAsync(Guid workspaceId, Guid? before, CancellationToken ct) =>
        PageAsync(db.AuditEvents.Where(e => e.WorkspaceId == workspaceId), before, ct);

    public Task<List<AuditEventResponse>> ForAccountAsync(Guid userId, Guid? before, CancellationToken ct) =>
        PageAsync(db.AuditEvents.Where(e => e.UserId == userId && e.WorkspaceId == null), before, ct);

    // Ids are time-ordered (UUID v7), so they page newest first.
    private static Task<List<AuditEventResponse>> PageAsync(IQueryable<AuditEvent> events, Guid? before, CancellationToken ct) =>
        events
            .Where(e => before == null || e.Id.CompareTo(before.Value) < 0)
            .OrderByDescending(e => e.Id)
            .Take(PageSize)
            .Select(e => new AuditEventResponse(e.Id, e.Action, e.UserId, e.SubjectId, e.At))
            .ToListAsync(ct);
}
