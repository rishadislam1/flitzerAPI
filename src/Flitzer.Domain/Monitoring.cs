namespace Flitzer.Domain;

public enum MonitorKind
{
    /// <summary>One request: uptime and response time.</summary>
    Request,

    /// <summary>A shared collection or folder, with its tests.</summary>
    Collection,
}

public enum MonitorState
{
    Unknown,
    Up,
    Down,
}

public enum RunStatus
{
    Queued,
    Running,
    Passed,
    Failed,

    /// <summary>The run could not be carried out as configured, or no worker carried it out.</summary>
    Error,
}

public enum RunTrigger
{
    Schedule,
    Manual,
}

public enum AlertKind
{
    Failure,
    Recovery,
}

public class ApiMonitor
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public required string Name { get; set; }
    public MonitorKind Kind { get; set; }
    public bool Paused { get; set; }
    public int IntervalMinutes { get; set; }
    public DateTimeOffset NextRunAt { get; set; }

    public Guid? CollectionId { get; set; }
    public Guid? EnvironmentId { get; set; }

    public string Method { get; set; } = "GET";
    public string Url { get; set; } = "";

    /// <summary>A JSON array of name and value. Secrets are written as {{name}} references.</summary>
    public string Headers { get; set; } = "[]";

    public string? Body { get; set; }
    public int? ExpectedStatus { get; set; }
    public int? MaxResponseMs { get; set; }

    /// <summary>Consecutive failures before the monitor counts as down.</summary>
    public int FailureThreshold { get; set; } = 1;

    /// <summary>Members who are emailed when it goes down or comes back.</summary>
    public Guid[] AlertUserIds { get; set; } = [];

    /// <summary>Encrypted name and value pairs. The key is held outside the database.</summary>
    public string? SecretsCipher { get; set; }

    public string[] SecretNames { get; set; } = [];

    /// <summary>The only hosts contacted when the monitor holds secrets.</summary>
    public string[] AllowedHosts { get; set; } = [];

    public MonitorState State { get; set; }
    public int ConsecutiveFailures { get; set; }
    public DateTimeOffset? LastAlertAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class MonitorRun
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid MonitorId { get; set; }
    public Guid WorkspaceId { get; set; }
    public RunStatus Status { get; set; }
    public RunTrigger Trigger { get; set; }
    public DateTimeOffset QueuedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>After this the worker is taken to be gone.</summary>
    public DateTimeOffset? LeaseUntil { get; set; }

    public int? DurationMs { get; set; }
    public int? ResponseMs { get; set; }
    public int? HttpStatus { get; set; }
    public int Total { get; set; }
    public int Failed { get; set; }
    public string? Error { get; set; }

    /// <summary>The worker's JSON report: requests, tests and script logs.</summary>
    public string? Report { get; set; }
}

public class AlertDelivery
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkspaceId { get; set; }
    public Guid MonitorId { get; set; }
    public Guid UserId { get; set; }
    public AlertKind Kind { get; set; }
    public required string Subject { get; set; }
    public required string Body { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public string? Error { get; set; }
}
