using Flitzer.Domain;
using Microsoft.EntityFrameworkCore;

namespace Flitzer.Application;

public interface IAppDb
{
    DbSet<AppUser> Users { get; }
    DbSet<Organization> Organizations { get; }
    DbSet<Workspace> Workspaces { get; }
    DbSet<WorkspaceSeat> Seats { get; }
    DbSet<Invitation> Invitations { get; }
    DbSet<SyncItem> Items { get; }
    DbSet<ItemRevision> Revisions { get; }
    DbSet<Session> Sessions { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<AuditEvent> AuditEvents { get; }
    DbSet<ApiMonitor> Monitors { get; }
    DbSet<MonitorRun> Runs { get; }
    DbSet<AlertDelivery> Deliveries { get; }

    /// <summary>Marks the oldest waiting run as running, skipping ones another worker is taking.</summary>
    Task<Guid?> ClaimRunAsync(DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken cancellationToken);

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>Runs the work in one transaction, committing when it returns.</summary>
    Task<T> InTransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken);

    /// <summary>Makes other changes to this workspace's seats wait until the transaction ends.</summary>
    Task LockWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken);
}

/// <summary>Encrypts with keys that are not in the database.</summary>
public interface ISecretBox
{
    bool Available { get; }

    string Seal(string text, byte[] context);

    /// <summary>Null when no configured key opens it, or it was sealed for another context.</summary>
    string? Open(string sealed_, byte[] context);
}

public interface IEmailSender
{
    bool Available { get; }

    Task SendAsync(string to, string subject, string body, CancellationToken cancellationToken);
}

public interface IAccessTokens
{
    (string Token, DateTimeOffset ExpiresAt) Issue(AppUser user, Guid sessionId);
}
