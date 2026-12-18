using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Flitzer.Domain;

namespace Flitzer.Application;

/// <summary>The "Monitoring" configuration section. The limits are shown to users as they are.</summary>
public class MonitorOptions
{
    /// <summary>Whether this instance queues due runs, sends alerts and prunes history.</summary>
    public bool SchedulerEnabled { get; set; } = true;

    public int SchedulerSeconds { get; set; } = 10;
    public int MinIntervalMinutes { get; set; } = 5;
    public int MaxMonitorsPerWorkspace { get; set; } = 25;
    public int MaxRequestsPerRun { get; set; } = 100;
    public int RequestTimeoutSeconds { get; set; } = 30;
    public int RunTimeoutSeconds { get; set; } = 300;
    public int MaxResponseBytes { get; set; } = 5 * 1024 * 1024;
    public int RetentionDays { get; set; } = 30;
    public int MaxRunsPerMonitor { get; set; } = 10_000;

    /// <summary>The shortest time between two emails about one monitor.</summary>
    public int AlertRepeatMinutes { get; set; } = 15;

    /// <summary>Shared with the workers. Without it no worker can connect.</summary>
    public string? RunnerKey { get; set; }

    /// <summary>Version to base64 key of 32 bytes. Old versions stay to read what they wrote.</summary>
    public Dictionary<string, string> SecretKeys { get; set; } = [];

    public string? SecretKeyVersion { get; set; }
}

public record MonitorLimits(
    int MinIntervalMinutes,
    int MaxMonitorsPerWorkspace,
    int MaxRequestsPerRun,
    int RequestTimeoutSeconds,
    int RunTimeoutSeconds,
    int MaxResponseBytes,
    int RetentionDays,
    int AlertRepeatMinutes,
    bool SecretsAvailable,
    bool EmailAvailable,
    bool WorkersConfigured,
    DateTimeOffset? WorkerLastSeenAt);

public record MonitorHeader(
    [Required, StringLength(200)] string Name,
    [Required(AllowEmptyStrings = true), StringLength(4000)] string Value);

/// <param name="Secrets">Null keeps the stored ones; an empty object removes them.</param>
public record MonitorRequest(
    [Required, StringLength(Limits.Name, MinimumLength = 1)] string Name,
    MonitorKind Kind,
    [Range(1, 10_080)] int IntervalMinutes,
    Guid? CollectionId,
    Guid? EnvironmentId,
    [StringLength(10)] string? Method,
    [StringLength(2000)] string? Url,
    [MaxLength(50)] IReadOnlyList<MonitorHeader>? Headers,
    [StringLength(100_000)] string? Body,
    [Range(100, 599)] int? ExpectedStatus,
    [Range(1, 600_000)] int? MaxResponseMs,
    [Range(1, 10)] int FailureThreshold,
    [MaxLength(5)] IReadOnlyList<Guid>? AlertUserIds,
    Dictionary<string, string>? Secrets,
    [MaxLength(10)] IReadOnlyList<string>? AllowedHosts);

public record MonitorResponse(
    Guid Id,
    string Name,
    MonitorKind Kind,
    bool Paused,
    int IntervalMinutes,
    DateTimeOffset NextRunAt,
    Guid? CollectionId,
    Guid? EnvironmentId,
    string Method,
    string Url,
    IReadOnlyList<MonitorHeader> Headers,
    string? Body,
    int? ExpectedStatus,
    int? MaxResponseMs,
    int FailureThreshold,
    IReadOnlyList<Guid> AlertUserIds,
    IReadOnlyList<string> SecretNames,
    IReadOnlyList<string> AllowedHosts,
    MonitorState State,
    RunSummary? LastRun,
    double? Uptime24h);

public record RunSummary(
    Guid Id,
    RunStatus Status,
    RunTrigger Trigger,
    DateTimeOffset QueuedAt,
    DateTimeOffset? FinishedAt,
    int? DurationMs,
    int? ResponseMs,
    int? HttpStatus,
    int Total,
    int Failed,
    string? Error);

/// <param name="Report">The worker's report; null until it finishes.</param>
public record RunDetail(RunSummary Run, JsonElement? Report);

/// <param name="Uptime">Share of passed runs, 0 to 100. Runs no worker took are not counted.</param>
public record MonitorStats(
    int Days,
    int Runs,
    int Passed,
    double? Uptime,
    int? AverageResponseMs,
    int? P95ResponseMs);

public record AlertResponse(
    DateTimeOffset CreatedAt,
    AlertKind Kind,
    Guid UserId,
    DateTimeOffset? SentAt,
    int Attempts,
    string? Error);

public record JobLimits(int RequestTimeoutMs, int RunTimeoutMs, int MaxRequests, int MaxResponseBytes);

public record JobRequest(
    string Method,
    string Url,
    IReadOnlyList<MonitorHeader> Headers,
    string? Body,
    int? ExpectedStatus);

public record JobItem(Guid Id, string Kind, Guid? ParentId, string Name, int Position, string Content);

/// <summary>Everything a worker needs for one run. It has no other access.</summary>
public record RunnerJob(
    Guid RunId,
    MonitorKind Kind,
    JobLimits Limits,
    int? MaxResponseMs,
    IReadOnlyList<string> AllowedHosts,
    IReadOnlyDictionary<string, string> Secrets,
    JobRequest? Request,
    IReadOnlyList<JobItem> Items,
    Guid? RootId,
    string? Environment);

public record RunnerResult(
    [RegularExpression("passed|failed|error")] string Outcome,
    [Range(0, int.MaxValue)] int DurationMs,
    int? ResponseMs,
    int? HttpStatus,
    [Range(0, 10_000)] int Total,
    [Range(0, 10_000)] int Failed,
    [StringLength(100_000)] string? Error,
    JsonElement Report);
