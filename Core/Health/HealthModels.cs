namespace AVCoders.Core.Health;

public enum AppHealthState
{
    Initialising,
    Healthy,
    Degraded,
    BootError,
    Stopping
}

public enum HealthErrorSeverity
{
    Warning,
    Error,
    Fatal
}

public record HealthErrorEntry(Guid Id, DateTime Timestamp, string Source, string Message, string Severity, bool Active, string? Detail = null, string? Title = null);

public record HealthIssueEntry(string Source, string Key, string Message, string Severity, DateTime RaisedAtUtc, DateTime LastRaisedAtUtc, int OccurrenceCount);

public record HealthSnapshot(string State, DateTime BootTimeUtc, string? RoomName, string? Build, List<HealthErrorEntry> Errors, List<HealthIssueEntry> Issues);
