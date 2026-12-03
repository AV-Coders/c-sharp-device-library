using Moq;

namespace AVCoders.Core.Tests;

public class DeviceBaseTest
{
    private const int RaceRounds = 200;
    private readonly TestDevice _device;
    private readonly Mock<CommunicationClient> _mockClient = TestFactory.CreateCommunicationClient();

    public DeviceBaseTest()
    {
        _device = new TestDevice("Test Device", _mockClient.Object);
    }

    private class TestDevice(string name, CommunicationClient client) : DeviceBase(name, client)
    {
        public int PowerOnCalls;
        public int PowerOffCalls;

        public void SetDesired(PowerState state) => DesiredPowerState = state;

        public void SetActual(PowerState state) => PowerState = state;

        public void InvokeProcessPowerState() => ProcessPowerState();

        public void SetCommunicationState(CommunicationState state) => CommunicationState = state;

        public void Fail(string reason) => ReportCommunicationError(reason);

        public void Fail(string reason, string issueKey) => ReportCommunicationError(reason, issueKey);

        public void Reject(string? triggerId, string command, string reply) => ReportRejected(triggerId, "The device", command, reply);

        public void Poll() => PollSent();

        public void ReconnectSilent(IpComms client) => ReconnectAfterSilence(client);

        public void SetSendsResponses(bool sendsResponses) => DeviceSendsResponses = sendsResponses;

        public override void PowerOn() => PowerOnCalls++;

        public override void PowerOff() => PowerOffCalls++;
    }

    private class TestClient() : CommunicationClient("Test", "10.0.0.1", 4999, CommandStringFormat.Ascii)
    {
        public override void Send(string message) { }

        public override void Send(byte[] bytes) { }

        public void Drop() => ConnectionState = ConnectionState.Disconnected;

        public void Establish() => ConnectionState = ConnectionState.Connected;

        public void Disconnect()
        {
            DesiredConnectionState = ConnectionState.Disconnected;
            ConnectionState = ConnectionState.Disconnected;
        }
    }

    [Fact]
    public void RequestedDisconnect_SetsNotAttempted_AndResolvesTheCommunicationIssue()
    {
        var client = new TestClient();
        var device = new TestDevice("Test Device", client);
        device.SetCommunicationState(CommunicationState.Error);

        client.Disconnect();

        Assert.Equal(CommunicationState.NotAttempted, device.CommunicationState);
        Assert.Empty(device.GetOngoingIssues());
    }

    [Fact]
    public void RequestedDisconnect_LeavesOtherOngoingIssuesAlone()
    {
        var client = new TestClient();
        var device = new TestDevice("Test Device", client);
        device.SetDesired(PowerState.On);
        device.SetActual(PowerState.Off);
        device.InvokeProcessPowerState();

        client.Disconnect();

        Assert.Single(device.GetOngoingIssues());
    }

    [Fact]
    public void DroppedConnection_ReportsNotConnected_AndResolvesTheCommunicationIssue()
    {
        var client = new TestClient();
        var device = new TestDevice("Test Device", client);
        device.SetCommunicationState(CommunicationState.Error);

        client.Drop();

        Assert.Equal(CommunicationState.NotConnected, device.CommunicationState);
        Assert.Empty(device.GetOngoingIssues());
    }

    [Fact]
    public void Reconnecting_AfterADrop_ReportsUnknownUntilAReply()
    {
        var client = new TestClient();
        var device = new TestDevice("Test Device", client);
        client.Drop();

        client.Establish();

        Assert.Equal(CommunicationState.Unknown, device.CommunicationState);
    }

    [Fact]
    public void ThreeSilentPolls_ReportNotRespondingWithTheCriticalIssue_UntilTheNextReply()
    {
        var client = new TestClient();
        client.Establish();
        var device = new TestDevice("Test Device", client);

        for (var i = 0; i < DeviceBase.MaxSilentPolls; i++)
            device.Poll();
        Assert.Equal(CommunicationState.Unknown, device.CommunicationState);
        device.Poll();

        Assert.Equal(CommunicationState.NotResponding, device.CommunicationState);
        var issue = Assert.Single(device.GetOngoingIssues());
        Assert.Equal(("communication", IssueSeverity.Critical, "No reply to the last 3 polls"), (issue.Key, issue.Severity, issue.Message));

        device.SetCommunicationState(CommunicationState.Okay);

        Assert.Equal(CommunicationState.Okay, device.CommunicationState);
        Assert.Empty(device.GetOngoingIssues());
    }

    [Fact]
    public void AReplyBetweenPolls_StartsTheSilentCountAgain()
    {
        var client = new TestClient();
        client.Establish();
        var device = new TestDevice("Test Device", client);

        for (var i = 0; i < DeviceBase.MaxSilentPolls; i++)
            device.Poll();
        device.SetCommunicationState(CommunicationState.Okay);
        for (var i = 0; i < DeviceBase.MaxSilentPolls; i++)
            device.Poll();

        Assert.Equal(CommunicationState.Okay, device.CommunicationState);
    }

    [Fact]
    public void AnError_StartsTheSilentCountAgain()
    {
        var client = new TestClient();
        client.Establish();
        var device = new TestDevice("Test Device", client);
        for (var i = 0; i < DeviceBase.MaxSilentPolls; i++)
            device.Poll();

        device.Fail("The device refused the login", "login");
        client.Drop();
        client.Establish();
        for (var i = 0; i < DeviceBase.MaxSilentPolls; i++)
            device.Poll();

        Assert.Equal(CommunicationState.Unknown, device.CommunicationState);
        Assert.Equal("login", Assert.Single(device.GetOngoingIssues()).Key);
    }

    [Fact]
    public void PollsWhileNotConnected_AreNotCounted()
    {
        var client = new TestClient();
        var device = new TestDevice("Test Device", client);
        client.Drop();

        for (var i = 0; i <= DeviceBase.MaxSilentPolls; i++)
            device.Poll();

        Assert.Equal(CommunicationState.NotConnected, device.CommunicationState);
        Assert.Empty(device.GetOngoingIssues());
    }

    [Fact]
    public void ADropWhileNotResponding_KeepsNotResponding()
    {
        var client = new TestClient();
        client.Establish();
        var device = new TestDevice("Test Device", client);
        for (var i = 0; i <= DeviceBase.MaxSilentPolls; i++)
            device.Poll();

        client.Drop();
        client.Establish();

        Assert.Equal(CommunicationState.NotResponding, device.CommunicationState);
        Assert.Single(device.GetOngoingIssues());
    }

    [Fact]
    public void AnOutageTheDriverDidNotCause_StartsTheSilentCountAgain()
    {
        var client = new TestClient();
        client.Establish();
        var device = new TestDevice("Test Device", client);
        for (var i = 0; i < DeviceBase.MaxSilentPolls; i++)
            device.Poll();

        client.Drop();
        client.Establish();
        device.Poll();

        Assert.Equal(CommunicationState.Unknown, device.CommunicationState);
    }

    [Fact]
    public void AReconnectAfterSilence_KeepsTheSilentCount()
    {
        var client = TestFactory.CreateTcpClient();
        client.Setup(x => x.Reconnect()).Callback(() => SetConnection(client.Object, ConnectionState.Disconnected));
        SetConnection(client.Object, ConnectionState.Connected);
        var device = new TestDevice("Test Device", client.Object);
        for (var i = 0; i < DeviceBase.MaxSilentPolls; i++)
            device.Poll();

        device.ReconnectSilent(client.Object);
        SetConnection(client.Object, ConnectionState.Connected);
        device.Poll();

        Assert.Equal(CommunicationState.NotResponding, device.CommunicationState);
    }

    [Fact]
    public void TurningResponsesOff_WhileNotRespondingAndDisconnected_ShowsNotConnected()
    {
        var client = new TestClient();
        client.Establish();
        var device = new TestDevice("Test Device", client);
        for (var i = 0; i <= DeviceBase.MaxSilentPolls; i++)
            device.Poll();
        client.Drop();

        device.SetSendsResponses(false);

        Assert.Equal(CommunicationState.NotConnected, device.CommunicationState);
        Assert.Empty(device.GetOngoingIssues());
    }

    [Fact]
    public void TurningResponsesOff_StartsTheSilentCountAgain()
    {
        var client = new TestClient();
        client.Establish();
        var device = new TestDevice("Test Device", client);
        for (var i = 0; i < DeviceBase.MaxSilentPolls; i++)
            device.Poll();

        device.SetSendsResponses(false);
        for (var i = 0; i <= DeviceBase.MaxSilentPolls; i++)
            device.Poll();
        device.SetSendsResponses(true);
        device.Poll();

        Assert.Equal(CommunicationState.Unknown, device.CommunicationState);
    }

    [Fact]
    public async Task AReplyRacingAPoll_LeavesTheIssueAndTheLastNotificationMatchingTheState()
    {
        for (var round = 0; round < RaceRounds; round++)
        {
            var client = new TestClient();
            client.Establish();
            var device = new TestDevice("Test Device", client);
            var announced = new List<CommunicationState>();
            device.CommunicationStateHandlers += state =>
            {
                lock (announced)
                    announced.Add(state);
            };
            for (var i = 0; i < DeviceBase.MaxSilentPolls; i++)
                device.Poll();
            using var start = new Barrier(2);

            await Task.WhenAll(
                Task.Run(() =>
                {
                    start.SignalAndWait();
                    device.Poll();
                }),
                Task.Run(() =>
                {
                    start.SignalAndWait();
                    device.SetCommunicationState(CommunicationState.Okay);
                }));

            var issueRaised = device.GetOngoingIssues().Any(issue => issue.Key == "communication");
            Assert.Equal(device.CommunicationState == CommunicationState.NotResponding, issueRaised);
            Assert.Equal(device.CommunicationState, announced[^1]);
        }
    }

    private static void SetConnection(CommunicationClient client, ConnectionState state) =>
        typeof(CommunicationClient).GetProperty(nameof(CommunicationClient.ConnectionState))!.SetValue(client, state);

    [Fact]
    public void ADeviceThatSendsNoResponses_ShowsSendOnlyWhileConnected_AndNeverNotResponding()
    {
        var client = new TestClient();
        client.Establish();
        var device = new TestDevice("Test Device", client);

        device.SetSendsResponses(false);
        for (var i = 0; i <= DeviceBase.MaxSilentPolls; i++)
            device.Poll();
        device.SetCommunicationState(CommunicationState.Okay);

        Assert.Equal(CommunicationState.SendOnly, device.CommunicationState);
        Assert.Empty(device.GetOngoingIssues());

        client.Drop();
        Assert.Equal(CommunicationState.NotConnected, device.CommunicationState);

        client.Establish();
        Assert.Equal(CommunicationState.SendOnly, device.CommunicationState);
    }

    [Fact]
    public void ADeviceThatStartsSendingResponses_LeavesSendOnly()
    {
        var client = new TestClient();
        client.Establish();
        var device = new TestDevice("Test Device", client);
        device.SetSendsResponses(false);

        device.SetSendsResponses(true);

        Assert.Equal(CommunicationState.Unknown, device.CommunicationState);
    }

    [Fact]
    public void ReportCommunicationError_RaisesTheCriticalCommunicationIssueWithTheReason()
    {
        _device.Fail("Malformed response 90-61");

        Assert.Equal(CommunicationState.Error, _device.CommunicationState);
        var issue = Assert.Single(_device.GetOngoingIssues());
        Assert.Equal(("communication", IssueSeverity.Critical, "Malformed response 90-61"), (issue.Key, issue.Severity, issue.Message));
    }

    [Fact]
    public void ReportCommunicationError_WithANewReason_UpdatesTheIssueText()
    {
        _device.Fail("Malformed response 90-61");

        _device.Fail("Bad checksum in 21FF");

        Assert.Equal("Bad checksum in 21FF", Assert.Single(_device.GetOngoingIssues()).Message);
    }

    [Fact]
    public void ReportCommunicationError_UnderAnotherKey_RaisesOnlyThatIssue()
    {
        _device.Fail("Malformed response 90-61");

        _device.Fail("Login refused", "login");

        Assert.Equal(CommunicationState.Error, _device.CommunicationState);
        var issue = Assert.Single(_device.GetOngoingIssues());
        Assert.Equal(("login", IssueSeverity.Critical, "Login refused"), (issue.Key, issue.Severity, issue.Message));
    }

    [Fact]
    public void SettingErrorDirectly_KeepsTheGenericText()
    {
        _device.SetCommunicationState(CommunicationState.Error);

        Assert.Equal("Device communication error", Assert.Single(_device.GetOngoingIssues()).Message);
    }

    [Fact]
    public void ReportRejected_StaysOkay_RaisesAMomentaryIssue_AndRecordsTheRejection()
    {
        var target = $"Device-{Guid.NewGuid()}";
        var triggerId = Trigger.Start();
        Audit.Record(target, "Set", "Level");
        _device.SetCommunicationState(CommunicationState.Okay);

        _device.Reject(triggerId, "SET 1", "ERR 2");

        Assert.Equal(CommunicationState.Okay, _device.CommunicationState);
        var issue = Assert.Single(_device.GetIssues());
        Assert.Equal((DeviceBase.RejectedCommandIssueKey, IssueStatus.Momentary, "The device rejected SET 1 with ERR 2"), (issue.Key, issue.Status, issue.Message));
        var outcome = Assert.Single(Assert.Single(Audit.GetEntries(), entry => entry.Target == target).Outcomes);
        Assert.Equal((AuditOutcomeKind.Rejected, "SET 1 answered ERR 2"), (outcome.Kind, outcome.Detail));
    }

    [Fact]
    public void DesiredPowerState_RaisesHandlersAndEvent()
    {
        var handlerStates = new List<PowerState>();
        var eventStates = new List<PowerState>();
        _device.DesiredPowerStateHandlers += state => handlerStates.Add(state);
        _device.OnDesiredPowerStateChanged += state => eventStates.Add(state);

        _device.SetDesired(PowerState.On);

        Assert.Equal(PowerState.On, _device.DesiredPowerState);
        Assert.Equal([PowerState.On], handlerStates);
        Assert.Equal([PowerState.On], eventStates);
    }

    [Fact]
    public void DesiredPowerState_DoesNotRaiseWhenUnchanged()
    {
        var invocations = 0;
        _device.SetDesired(PowerState.On);
        _device.OnDesiredPowerStateChanged += _ => invocations++;

        _device.SetDesired(PowerState.On);

        Assert.Equal(0, invocations);
    }

    [Fact]
    public void ProcessPowerState_ForcesTheDesiredState()
    {
        _device.SetDesired(PowerState.On);
        _device.SetActual(PowerState.Off);

        _device.InvokeProcessPowerState();

        Assert.Equal(1, _device.PowerOnCalls);
        Assert.Equal(0, _device.PowerOffCalls);
    }

    [Fact]
    public void ProcessPowerState_DoesNothingWhenDesiredIsUnknown()
    {
        _device.SetActual(PowerState.On);

        _device.InvokeProcessPowerState();

        Assert.Equal(0, _device.PowerOnCalls);
        Assert.Equal(0, _device.PowerOffCalls);
    }

    [Theory]
    [InlineData(PowerState.Warming)]
    [InlineData(PowerState.Cooling)]
    [InlineData(PowerState.Rebooting)]
    public void ProcessPowerState_WithATransitionalDesiredState_RaisesNoIssueAndDoesNothing(PowerState desired)
    {
        _device.SetDesired(desired);
        _device.SetActual(PowerState.On);

        _device.InvokeProcessPowerState();

        Assert.Empty(_device.GetOngoingIssues());
        Assert.Equal(0, _device.PowerOnCalls);
        Assert.Equal(0, _device.PowerOffCalls);
    }

    [Fact]
    public void Constructor_OnTheNoneClient_DoesNotSubscribeToIt()
    {
        var before = CommunicationClient.None.ConnectionStateHandlers?.GetInvocationList().Length ?? 0;

        _ = new TestDevice("Test Device", CommunicationClient.None);

        Assert.Equal(before, CommunicationClient.None.ConnectionStateHandlers?.GetInvocationList().Length ?? 0);
    }
}
