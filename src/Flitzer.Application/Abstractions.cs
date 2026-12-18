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
    DbSet<SharedCollection> Collections { get; }
    DbSet<SharedEnvironment> Environments { get; }
    DbSet<Session> Sessions { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<AuditEvent> AuditEvents { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>Runs the work in one transaction, committing when it returns.</summary>
    Task<T> InTransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken);

    /// <summary>Makes other changes to this workspace's seats wait until the transaction ends.</summary>
    Task LockWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken);
}

public interface IAccessTokens
{
    (string Token, DateTimeOffset ExpiresAt) Issue(AppUser user, Guid sessionId);
}
