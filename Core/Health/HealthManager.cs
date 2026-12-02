using Microsoft.Extensions.Logging;

namespace AVCoders.Core.Health;

public class HealthManager
{
    private const int MaxErrorEntries = 100;

    public static HealthManager Instance { get; } = WatchingTheRegistry();

    private readonly Func<IReadOnlyList<SourcedIssue>> _ongoingIssues;
    private readonly object _lock = new();
    private readonly List<HealthErrorEntry> _errors = [];
    private AppHealthState _lifecycleState = AppHealthState.Initialising;
    private string? _roomName;
    private string? _build;
    private IReadOnlyDictionary<LogBase, CommunicationClient> _notExpectedOnline = new Dictionary<LogBase, CommunicationClient>();

    public HealthManager(Func<IReadOnlyList<SourcedIssue>> ongoingIssues)
    {
        _ongoingIssues = ongoingIssues;
    }

    public event Action<HealthSnapshot>? Changed;

    public DateTime BootTimeUtc { get; } = DateTime.UtcNow;

    public string? RoomName
    {
        get { lock (_lock) return _roomName; }
        set
        {
            lock (_lock) _roomName = value;
            RaiseChanged();
        }
    }

    public string? Build
    {
        get { lock (_lock) return _build; }
        set
        {
            lock (_lock) _build = value;
            RaiseChanged();
        }
    }

    public AppHealthState CurrentState
    {
        get
        {
            var degradingIssues = HasDegradingIssues(_ongoingIssues());
            lock (_lock)
                return DeriveState(degradingIssues);
        }
    }

    public void SetLifecycleState(AppHealthState state)
    {
        lock (_lock)
        {
            if (_lifecycleState == AppHealthState.BootError && state == AppHealthState.Healthy)
                return;
            _lifecycleState = state;
        }
        RaiseChanged();
    }

    public void SetNotExpectedOnline(IReadOnlyDictionary<LogBase, CommunicationClient> clientsBySource)
    {
        lock (_lock)
            _notExpectedOnline = clientsBySource;
        RaiseChanged();
    }

    public bool IsOfflineAndNotExpectedOnline(LogBase source)
    {
        lock (_lock)
            return _notExpectedOnline.TryGetValue(source, out var client) && client.ConnectionState != ConnectionState.Connected;
    }

    public Guid ReportError(string source, Exception exception, HealthErrorSeverity severity = HealthErrorSeverity.Error) =>
        ReportError(source, $"{exception.GetType().Name}: {exception.Message}", severity, exception.ToString());

    public Guid ReportError(string source, string message, HealthErrorSeverity severity = HealthErrorSeverity.Error, string? detail = null, string? title = null)
    {
        var entry = new HealthErrorEntry(Guid.NewGuid(), DateTime.UtcNow, source, message, severity.ToString(), true, detail, title);
        lock (_lock)
        {
            _errors.Add(entry);
            if (_errors.Count > MaxErrorEntries)
            {
                var oldestResolved = _errors.FirstOrDefault(e => !e.Active);
                if (oldestResolved != null)
                    _errors.Remove(oldestResolved);
            }
        }
        RaiseChanged();
        return entry.Id;
    }

    public void UpdateError(Guid id, string message, string? detail = null, string? title = null)
    {
        lock (_lock)
        {
            var index = _errors.FindIndex(e => e.Id == id);
            if (index < 0 || !_errors[index].Active)
                return;
            _errors[index] = _errors[index] with { Message = message, Detail = detail, Title = title };
        }
        RaiseChanged();
    }

    public void ResolveError(Guid id)
    {
        lock (_lock)
        {
            var index = _errors.FindIndex(e => e.Id == id);
            if (index < 0 || !_errors[index].Active)
                return;
            _errors[index] = _errors[index] with { Active = false };
        }
        RaiseChanged();
    }

    public HealthSnapshot GetSnapshot()
    {
        var ongoingIssues = _ongoingIssues();
        var issues = ongoingIssues
            .OrderByDescending(sourced => sourced.Issue.Severity)
            .ThenBy(sourced => sourced.Issue.RaisedAt)
            .Select(sourced => new HealthIssueEntry(
                sourced.Source.Name,
                sourced.Issue.Key,
                sourced.Issue.Message,
                sourced.Issue.Severity.ToString(),
                sourced.Issue.RaisedAt.UtcDateTime,
                sourced.Issue.LastRaisedAt.UtcDateTime,
                sourced.Issue.OccurrenceCount))
            .ToList();
        var degradingIssues = HasDegradingIssues(ongoingIssues);
        lock (_lock)
        {
            return new HealthSnapshot(
                DeriveState(degradingIssues).ToString(),
                BootTimeUtc,
                _roomName,
                _build,
                _errors.OrderByDescending(e => e.Active).ThenByDescending(e => e.Timestamp).ToList(),
                issues);
        }
    }

    private bool HasDegradingIssues(IReadOnlyList<SourcedIssue> ongoingIssues) =>
        ongoingIssues.Any(sourced => sourced.Issue.Severity != IssueSeverity.Minor && !IsOfflineAndNotExpectedOnline(sourced.Source));

    private AppHealthState DeriveState(bool degradingIssues)
    {
        if (_lifecycleState == AppHealthState.Healthy &&
            (degradingIssues ||
             _errors.Any(e => e.Active && e.Severity != nameof(HealthErrorSeverity.Warning))))
            return AppHealthState.Degraded;
        return _lifecycleState;
    }

    private void RaiseChanged()
    {
        var handlers = Changed;
        if (handlers == null)
            return;
        var snapshot = GetSnapshot();
        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((Action<HealthSnapshot>)handler)(snapshot);
            }
            catch (Exception e)
            {
                LogBase.LoggerFactory.CreateLogger<HealthManager>().LogError(e, "A health Changed subscriber threw");
            }
        }
    }

    private static HealthManager WatchingTheRegistry()
    {
        var manager = new HealthManager(LogBaseRegistry.GetOngoingIssues);
        LogBaseRegistry.OngoingIssuesChanged += (_, _) => manager.RaiseChanged();
        return manager;
    }
}
