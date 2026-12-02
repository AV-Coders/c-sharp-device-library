using System.Collections.Concurrent;
using AVCoders.Core.Health;

namespace AVCoders.Core.Tests;

[Collection("LogBaseIssues")]
public class HealthManagerTest : IDisposable
{
    private readonly HealthManager _manager;
    private readonly List<LogBase> _created = [];
    private IReadOnlyList<SourcedIssue> _ongoing = [];

    public HealthManagerTest()
    {
        _manager = new HealthManager(() => _ongoing);
    }

    public void Dispose() => _created.ForEach(LogBaseRegistry.Deregister);

    private class TestDevice(string name) : LogBase(name)
    {
        public void Ongoing(string key, string message) => RaiseOngoingIssue(key, message);

        public void Resolve(string key) => ResolveIssue(key);
    }

    private class TestClient(string name) : CommunicationClient(name, "host", 23, CommandStringFormat.Ascii)
    {
        public void Report(ConnectionState state) => ConnectionState = state;

        public override void Send(string message) { }

        public override void Send(byte[] bytes) { }
    }

    private T Created<T>(T instance) where T : LogBase
    {
        _created.Add(instance);
        return instance;
    }

    private SourcedIssue OngoingIssue(string source, IssueSeverity severity) =>
        OngoingIssue(Created(new TestDevice(source)), severity);

    private static SourcedIssue OngoingIssue(LogBase source, IssueSeverity severity) =>
        new(source, new Issue(Guid.NewGuid(), "communication", "Device communication error",
            IssueStatus.Ongoing, severity, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 1, null));

    private TestClient OfflineClient(string name)
    {
        var client = Created(new TestClient(name));
        client.Report(ConnectionState.Disconnected);
        return client;
    }

    [Fact]
    public void OngoingCriticalIssue_WhileHealthy_DerivesDegraded()
    {
        _ongoing = [OngoingIssue("Qsys", IssueSeverity.Critical)];
        _manager.SetLifecycleState(AppHealthState.Healthy);

        Assert.Equal(AppHealthState.Degraded, _manager.CurrentState);
        Assert.Equal(nameof(AppHealthState.Degraded), _manager.GetSnapshot().State);
    }

    [Fact]
    public void OngoingMajorIssue_WhileHealthy_DerivesDegraded()
    {
        _ongoing = [OngoingIssue("Dsp", IssueSeverity.Major)];
        _manager.SetLifecycleState(AppHealthState.Healthy);

        Assert.Equal(AppHealthState.Degraded, _manager.CurrentState);
    }

    [Fact]
    public void OngoingMinorIssue_StaysHealthy()
    {
        _ongoing = [OngoingIssue("Dsp", IssueSeverity.Minor)];
        _manager.SetLifecycleState(AppHealthState.Healthy);

        Assert.Equal(AppHealthState.Healthy, _manager.CurrentState);
    }

    [Fact]
    public void OngoingIssueCleared_ReturnsToHealthy()
    {
        _manager.SetLifecycleState(AppHealthState.Healthy);
        _ongoing = [OngoingIssue("PDU 1", IssueSeverity.Critical)];
        Assert.Equal(AppHealthState.Degraded, _manager.CurrentState);

        _ongoing = [];

        Assert.Equal(AppHealthState.Healthy, _manager.CurrentState);
    }

    [Fact]
    public void OngoingIssue_WhileBootError_DoesNotMaskState()
    {
        _ongoing = [OngoingIssue("Qsys", IssueSeverity.Critical)];
        _manager.SetLifecycleState(AppHealthState.BootError);

        Assert.Equal(AppHealthState.BootError, _manager.CurrentState);
    }

    [Fact]
    public void GetSnapshot_MapsOngoingIssues()
    {
        _ongoing = [OngoingIssue("Occupancy Sensor", IssueSeverity.Minor), OngoingIssue("Qsys", IssueSeverity.Critical)];

        var issues = _manager.GetSnapshot().Issues;

        Assert.Equal(2, issues.Count);
        Assert.Equal("Qsys", issues[0].Source);
        Assert.Equal(nameof(IssueSeverity.Critical), issues[0].Severity);
        Assert.Equal("communication", issues[0].Key);
        Assert.Equal("Device communication error", issues[0].Message);
        Assert.Equal("Occupancy Sensor", issues[1].Source);
    }

    [Fact]
    public void CurrentState_StartsAsInitialising()
    {
        Assert.Equal(AppHealthState.Initialising, _manager.CurrentState);
        Assert.Empty(_manager.GetSnapshot().Errors);
    }

    [Fact]
    public void SetLifecycleState_UpdatesCurrentState()
    {
        _manager.SetLifecycleState(AppHealthState.Healthy);

        Assert.Equal(AppHealthState.Healthy, _manager.CurrentState);
        Assert.Equal(nameof(AppHealthState.Healthy), _manager.GetSnapshot().State);
    }

    [Fact]
    public void SetLifecycleState_HealthyAfterBootError_StaysBootErrorAndRaisesNoEvent()
    {
        _manager.SetLifecycleState(AppHealthState.BootError);
        var eventCount = 0;
        _manager.Changed += _ => eventCount++;

        _manager.SetLifecycleState(AppHealthState.Healthy);

        Assert.Equal(AppHealthState.BootError, _manager.CurrentState);
        Assert.Equal(0, eventCount);
    }

    [Fact]
    public void SetLifecycleState_StoppingAfterBootError_Stops()
    {
        _manager.SetLifecycleState(AppHealthState.BootError);

        _manager.SetLifecycleState(AppHealthState.Stopping);

        Assert.Equal(AppHealthState.Stopping, _manager.CurrentState);
    }

    [Fact]
    public void ReportError_WhileHealthy_DerivesDegraded()
    {
        _manager.SetLifecycleState(AppHealthState.Healthy);

        _manager.ReportError("Dsp", "Connection lost");

        Assert.Equal(AppHealthState.Degraded, _manager.CurrentState);
        var entry = Assert.Single(_manager.GetSnapshot().Errors);
        Assert.Equal("Dsp", entry.Source);
        Assert.Equal("Connection lost", entry.Message);
        Assert.Equal(nameof(HealthErrorSeverity.Error), entry.Severity);
        Assert.True(entry.Active);
    }

    [Fact]
    public void ReportError_WithString_LeavesDetailNull()
    {
        _manager.ReportError("Dsp", "Connection lost");

        var entry = Assert.Single(_manager.GetSnapshot().Errors);
        Assert.Null(entry.Detail);
    }

    [Fact]
    public void ReportError_WithoutTitle_LeavesTitleNull()
    {
        _manager.ReportError("Dsp", "Connection lost");

        var entry = Assert.Single(_manager.GetSnapshot().Errors);
        Assert.Null(entry.Title);
    }

    [Fact]
    public void ReportError_WithTitle_StoresTitle()
    {
        _manager.ReportError("Blu-ray to Crosspoint input 3", "attempt 1", HealthErrorSeverity.Warning, "Phase Raised", "Blu-ray player was turned back on");

        var entry = Assert.Single(_manager.GetSnapshot().Errors);
        Assert.Equal("Phase Raised", entry.Detail);
        Assert.Equal("Blu-ray player was turned back on", entry.Title);
    }

    [Fact]
    public void ReportError_WithException_NamesTheTypeAndCarriesTheStackTrace()
    {
        Exception thrown;
        try
        {
            throw new InvalidOperationException("The bench camera is missing");
        }
        catch (Exception e)
        {
            thrown = e;
        }

        _manager.ReportError("CreateRoom", thrown, HealthErrorSeverity.Fatal);

        var entry = Assert.Single(_manager.GetSnapshot().Errors);
        Assert.Equal("InvalidOperationException: The bench camera is missing", entry.Message);
        Assert.Equal(nameof(HealthErrorSeverity.Fatal), entry.Severity);
        Assert.NotNull(entry.Detail);
        Assert.Contains(nameof(ReportError_WithException_NamesTheTypeAndCarriesTheStackTrace), entry.Detail);
    }

    [Fact]
    public void ReportError_WithException_IncludesInnerExceptionsInDetail()
    {
        var exception = new InvalidDataException("Room creation failed",
            new NullReferenceException("Object reference not set to an instance of an object."));

        _manager.ReportError("CreateRoom", exception, HealthErrorSeverity.Fatal);

        var entry = Assert.Single(_manager.GetSnapshot().Errors);
        Assert.Equal("InvalidDataException: Room creation failed", entry.Message);
        Assert.Contains("NullReferenceException", entry.Detail);
        Assert.Contains("Object reference not set to an instance of an object.", entry.Detail);
    }

    [Fact]
    public void ReportError_WarningSeverity_StaysHealthy()
    {
        _manager.SetLifecycleState(AppHealthState.Healthy);

        _manager.ReportError("Dsp", "High latency", HealthErrorSeverity.Warning);

        Assert.Equal(AppHealthState.Healthy, _manager.CurrentState);
        Assert.Single(_manager.GetSnapshot().Errors);
    }

    [Fact]
    public void ResolveError_ReturnsToHealthy()
    {
        _manager.SetLifecycleState(AppHealthState.Healthy);
        var id = _manager.ReportError("Dsp", "Connection lost");

        _manager.ResolveError(id);

        Assert.Equal(AppHealthState.Healthy, _manager.CurrentState);
        var entry = Assert.Single(_manager.GetSnapshot().Errors);
        Assert.False(entry.Active);
    }

    [Fact]
    public void UpdateError_ReplacesTheEntryInPlaceAndRaisesChanged()
    {
        var id = _manager.ReportError("Blu-ray to Crosspoint input 3", "attempt 1", HealthErrorSeverity.Warning);
        var original = Assert.Single(_manager.GetSnapshot().Errors);
        HealthSnapshot? lastSnapshot = null;
        var eventCount = 0;
        _manager.Changed += snapshot =>
        {
            lastSnapshot = snapshot;
            eventCount++;
        };

        _manager.UpdateError(id, "attempt 2", "Phase Raised", "Blu-ray player was turned back on");

        Assert.Equal(1, eventCount);
        var entry = Assert.Single(_manager.GetSnapshot().Errors);
        Assert.Equal(id, entry.Id);
        Assert.Equal(original.Timestamp, entry.Timestamp);
        Assert.Equal("Blu-ray to Crosspoint input 3", entry.Source);
        Assert.Equal("attempt 2", entry.Message);
        Assert.Equal("Phase Raised", entry.Detail);
        Assert.Equal("Blu-ray player was turned back on", entry.Title);
        Assert.Equal(nameof(HealthErrorSeverity.Warning), entry.Severity);
        Assert.True(entry.Active);
        Assert.NotNull(lastSnapshot);
        Assert.Equal(entry, Assert.Single(lastSnapshot.Errors));
    }

    [Fact]
    public void UpdateError_WithoutDetailAndTitle_ClearsThemToNull()
    {
        var id = _manager.ReportError("Blu-ray to Crosspoint input 3", "attempt 1", HealthErrorSeverity.Warning, "Phase Raised", "Blu-ray player was turned back on");

        _manager.UpdateError(id, "attempt 2");

        var entry = Assert.Single(_manager.GetSnapshot().Errors);
        Assert.Equal("attempt 2", entry.Message);
        Assert.Null(entry.Detail);
        Assert.Null(entry.Title);
    }

    [Fact]
    public void UpdateError_UnknownId_DoesNothingAndRaisesNoEvent()
    {
        var eventCount = 0;
        _manager.Changed += _ => eventCount++;

        _manager.UpdateError(Guid.NewGuid(), "attempt 2", "detail", "title");

        Assert.Equal(0, eventCount);
        Assert.Empty(_manager.GetSnapshot().Errors);
    }

    [Fact]
    public void UpdateError_ResolvedEntry_StaysResolvedAndRaisesNoEvent()
    {
        var id = _manager.ReportError("Blu-ray to Crosspoint input 3", "attempt 1", HealthErrorSeverity.Warning, "Phase 1", "Initial title");
        _manager.ResolveError(id);
        var eventCount = 0;
        _manager.Changed += _ => eventCount++;

        _manager.UpdateError(id, "attempt 2", "Phase 2", "Updated title");

        Assert.Equal(0, eventCount);
        var entry = Assert.Single(_manager.GetSnapshot().Errors);
        Assert.Equal("attempt 1", entry.Message);
        Assert.Equal("Phase 1", entry.Detail);
        Assert.Equal("Initial title", entry.Title);
        Assert.False(entry.Active);
    }

    [Fact]
    public void ResolveError_UnknownId_DoesNothingAndRaisesNoEvent()
    {
        _manager.SetLifecycleState(AppHealthState.Healthy);
        var eventCount = 0;
        _manager.Changed += _ => eventCount++;

        _manager.ResolveError(Guid.NewGuid());

        Assert.Equal(0, eventCount);
        Assert.Equal(AppHealthState.Healthy, _manager.CurrentState);
    }

    [Fact]
    public void ReportError_WhileBootError_DoesNotMaskState()
    {
        _manager.SetLifecycleState(AppHealthState.BootError);

        _manager.ReportError("CreateRoom", "Config is not valid", HealthErrorSeverity.Fatal);

        Assert.Equal(AppHealthState.BootError, _manager.CurrentState);
    }

    [Fact]
    public void Changed_FiresOnEachMutatorWithMatchingSnapshot()
    {
        HealthSnapshot? lastSnapshot = null;
        var eventCount = 0;
        _manager.Changed += snapshot =>
        {
            lastSnapshot = snapshot;
            eventCount++;
        };

        _manager.SetLifecycleState(AppHealthState.Healthy);
        var id = _manager.ReportError("Dsp", "Connection lost");
        _manager.ResolveError(id);
        _manager.RoomName = "Court 1";
        _manager.Build = "2026.12.1.1030";
        _manager.SetNotExpectedOnline(new Dictionary<LogBase, CommunicationClient>());

        Assert.Equal(6, eventCount);
        Assert.NotNull(lastSnapshot);
        Assert.Equal(_manager.GetSnapshot().State, lastSnapshot.State);
        Assert.Equal("Court 1", lastSnapshot.RoomName);
        Assert.Equal("2026.12.1.1030", lastSnapshot.Build);
    }

    [Fact]
    public void Changed_ThrowingSubscriber_StillReachesTheOthersAndTheReporterCarriesOn()
    {
        var reached = 0;
        _manager.Changed += _ => throw new InvalidOperationException("The health hub is gone");
        _manager.Changed += _ => reached++;

        var id = _manager.ReportError("Dsp", "Connection lost");

        Assert.Equal(1, reached);
        Assert.Equal(id, Assert.Single(_manager.GetSnapshot().Errors).Id);
    }

    [Fact]
    public void GetSnapshot_CarriesRoomNameAndBuild()
    {
        _manager.RoomName = "Court 1";
        _manager.Build = "2026.12.1.1030";

        var snapshot = _manager.GetSnapshot();

        Assert.Equal("Court 1", snapshot.RoomName);
        Assert.Equal("2026.12.1.1030", snapshot.Build);
        Assert.Equal(_manager.BootTimeUtc, snapshot.BootTimeUtc);
    }

    [Fact]
    public void GetSnapshot_ReturnsACopy()
    {
        _manager.ReportError("Dsp", "Connection lost");

        _manager.GetSnapshot().Errors.Clear();

        Assert.Single(_manager.GetSnapshot().Errors);
    }

    [Fact]
    public void GetSnapshot_ListsActiveErrorsFirst()
    {
        var resolvedId = _manager.ReportError("Dsp", "Old fault");
        _manager.ResolveError(resolvedId);
        _manager.ReportError("Codec", "Current fault");

        var errors = _manager.GetSnapshot().Errors;

        Assert.True(errors[0].Active);
        Assert.Equal("Codec", errors[0].Source);
        Assert.False(errors[1].Active);
    }

    [Fact]
    public void ReportError_CapsResolvedHistoryAt100()
    {
        for (var i = 0; i < 120; i++)
            _manager.ResolveError(_manager.ReportError("Test", $"Error {i}"));

        Assert.Equal(100, _manager.GetSnapshot().Errors.Count);
    }

    [Fact]
    public void ReportError_EvictsResolvedButNeverActiveErrors()
    {
        var ids = new List<Guid>();
        for (var i = 0; i < 50; i++)
            ids.Add(_manager.ReportError("Test", $"Resolved {i}"));
        ids.ForEach(_manager.ResolveError);

        for (var i = 0; i < 120; i++)
            _manager.ReportError("Test", $"Active {i}");

        var errors = _manager.GetSnapshot().Errors;
        Assert.Equal(120, errors.Count);
        Assert.All(errors, e => Assert.True(e.Active));
    }

    [Fact]
    public void ReportAndResolve_AreThreadSafe()
    {
        _manager.SetLifecycleState(AppHealthState.Healthy);

        Parallel.For(0, 1000, i =>
        {
            var id = _manager.ReportError("Test", $"Error {i}");
            if (i % 2 == 0)
                _manager.ResolveError(id);
            _manager.GetSnapshot();
        });

        Assert.Equal(AppHealthState.Degraded, _manager.CurrentState);
    }

    [Fact]
    public void IsOfflineAndNotExpectedOnline_ListedAndOffline_IsTrue()
    {
        var trolley = OfflineClient("Trolley 1 Codec");
        _manager.SetNotExpectedOnline(new Dictionary<LogBase, CommunicationClient> { [trolley] = trolley });

        Assert.True(_manager.IsOfflineAndNotExpectedOnline(trolley));
    }

    [Fact]
    public void IsOfflineAndNotExpectedOnline_ListedButConnected_IsFalse()
    {
        var trolley = Created(new TestClient("Trolley 1 Codec"));
        trolley.Report(ConnectionState.Connected);
        _manager.SetNotExpectedOnline(new Dictionary<LogBase, CommunicationClient> { [trolley] = trolley });

        Assert.False(_manager.IsOfflineAndNotExpectedOnline(trolley));
    }

    [Fact]
    public void IsOfflineAndNotExpectedOnline_NotListed_IsFalse()
    {
        var codec = OfflineClient("Town Hall Codec");

        Assert.False(_manager.IsOfflineAndNotExpectedOnline(codec));
    }

    [Fact]
    public void NotExpectedOnline_ADeviceIsJudgedByItsClient()
    {
        var display = Created(new TestDevice("Trolley 1 Display"));
        var client = OfflineClient("Trolley 1 Display Comms");
        _manager.SetNotExpectedOnline(new Dictionary<LogBase, CommunicationClient> { [display] = client });

        Assert.True(_manager.IsOfflineAndNotExpectedOnline(display));
        Assert.False(_manager.IsOfflineAndNotExpectedOnline(client));
    }

    [Fact]
    public void NotExpectedOnline_OfflineSourceIssue_StaysHealthyAndIsStillListed()
    {
        var trolley = OfflineClient("Trolley 1 Codec");
        _manager.SetNotExpectedOnline(new Dictionary<LogBase, CommunicationClient> { [trolley] = trolley });
        _ongoing = [OngoingIssue(trolley, IssueSeverity.Critical)];
        _manager.SetLifecycleState(AppHealthState.Healthy);

        Assert.Equal(AppHealthState.Healthy, _manager.CurrentState);
        var snapshot = _manager.GetSnapshot();
        Assert.Equal(nameof(AppHealthState.Healthy), snapshot.State);
        Assert.Equal("Trolley 1 Codec", Assert.Single(snapshot.Issues).Source);
    }

    [Fact]
    public void NotExpectedOnline_ConnectedSourceIssue_DerivesDegraded()
    {
        var trolley = Created(new TestClient("Trolley 1 Codec"));
        trolley.Report(ConnectionState.Connected);
        _manager.SetNotExpectedOnline(new Dictionary<LogBase, CommunicationClient> { [trolley] = trolley });
        _ongoing = [OngoingIssue(trolley, IssueSeverity.Critical)];
        _manager.SetLifecycleState(AppHealthState.Healthy);

        Assert.Equal(AppHealthState.Degraded, _manager.CurrentState);
    }

    [Fact]
    public void NotExpectedOnline_OtherSourcesStillDegrade()
    {
        var trolley = OfflineClient("Trolley 1 Codec");
        _manager.SetNotExpectedOnline(new Dictionary<LogBase, CommunicationClient> { [trolley] = trolley });
        _ongoing = [OngoingIssue(trolley, IssueSeverity.Critical), OngoingIssue("Town Hall Dsp", IssueSeverity.Major)];
        _manager.SetLifecycleState(AppHealthState.Healthy);

        Assert.Equal(AppHealthState.Degraded, _manager.CurrentState);
    }

    [Fact]
    public void Instance_RaisesChangedWhenARegisteredDeviceRaisesAnOngoingIssue()
    {
        var device = Created(new TestDevice("HealthManagerTest Device"));
        var snapshots = new ConcurrentQueue<HealthSnapshot>();
        Action<HealthSnapshot> handler = snapshots.Enqueue;
        HealthManager.Instance.Changed += handler;
        try
        {
            device.Ongoing("communication", "Device communication error");
            device.Resolve("communication");
        }
        finally
        {
            HealthManager.Instance.Changed -= handler;
        }

        Assert.Contains(snapshots, snapshot =>
            snapshot.Issues.Any(issue => issue.Source == "HealthManagerTest Device" && issue.Key == "communication"));
    }
}
