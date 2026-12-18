namespace Flitzer.Domain;

/// <summary>Groups workspaces for one person. It grants nobody access to anything.</summary>
public class Organization
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid OwnerId { get; set; }
    public required string Name { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class Workspace
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid? OrganizationId { get; set; }
    public required string Name { get; set; }
    public string Description { get; set; } = "";

    /// <summary>Whether editors may manage shared environments, or only the owner.</summary>
    public bool EditorsManageEnvironments { get; set; } = true;

    /// <summary>How long a new invitation can be accepted.</summary>
    public int InvitationDays { get; set; } = 7;

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

/// <summary>One of the five places in a workspace: held by a member or by an invitation.</summary>
public class WorkspaceSeat
{
    public Guid WorkspaceId { get; set; }
    public int SeatNo { get; set; }
    public Guid? UserId { get; set; }
    public Guid? InvitationId { get; set; }
    public WorkspaceRole Role { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class Invitation
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }

    /// <summary>Upper-cased, as Identity normalizes addresses.</summary>
    public required string Email { get; set; }

    public WorkspaceRole Role { get; set; }

    /// <summary>SHA-256 of the token. The token itself is shown once and never stored.</summary>
    public required string TokenHash { get; set; }

    public Guid InvitedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }

    public bool IsPending(DateTimeOffset now) => AcceptedAt is null && RevokedAt is null && ExpiresAt > now;
}

public abstract class SharedItem
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public required string Name { get; set; }
    public string Description { get; set; } = "";

    /// <summary>Goes up with every change, so an edit of an old copy is refused.</summary>
    public int Version { get; set; } = 1;

    public Guid CreatedBy { get; set; }
    public Guid UpdatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

/// <summary>What a shared collection is called. Its requests arrive with synchronization.</summary>
public class SharedCollection : SharedItem;

/// <summary>What a shared environment is called. No variables, so no secrets, are stored.</summary>
public class SharedEnvironment : SharedItem;

/// <summary>One sign-in of one device. Its refresh tokens form a chain.</summary>
public class Session
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    public string DeviceName { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastUsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public class RefreshToken
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid SessionId { get; set; }

    /// <summary>SHA-256 of the token.</summary>
    public required string TokenHash { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Set when it was exchanged. A second use means it was copied.</summary>
    public DateTimeOffset? UsedAt { get; set; }
}

public class AuditEvent
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid? UserId { get; set; }
    public Guid? WorkspaceId { get; set; }
    public required string Action { get; set; }

    /// <summary>The thing acted on, such as a member or a collection.</summary>
    public Guid? SubjectId { get; set; }

    public DateTimeOffset At { get; set; }
}
