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

        public void RejectCommand(string? triggerId, ControlCommand command, string reply) => ReportCommandRejected(triggerId, command, reply);

        public void AcceptCommand(ControlCommand command) => ReportCommandAccepted(command);

        public void RaiseIssue(string key, IssueSeverity severity) => RaiseOngoingIssue(key, $"The {key} is wrong", severity);

        public void Resolve(string key) => ResolveIssue(key);

        public void Poll() => PollSent();

        public void MissAReply() => ReplyMissed();

        public void ReconnectSilent(IpComms client) => ReconnectAfterSilence(client);

        public void SetSendsResponses(bool sendsResponses) => DeviceSendsResponses = sendsResponses;

        public void DisconnectBetweenCommands() => DisconnectsBetweenCommands = true;

        public override void PowerOn() => PowerOnCalls++;

        public override void PowerOff() => PowerOffCalls++;
    }

    private class TestClient() : CommunicationClient("Test", "10.0.0.1", 4999, CommandStringFormat.Ascii)
    {
        public override void Send(string message) { }

        public override void Send(byte[] bytes) { }

        public void Drop() => ConnectionState = ConnectionState.Disconnected;

        public void Establish() => ConnectionState = ConnectionState.Connected;

        public void Connect()
        {
            DesiredConnectionState = ConnectionState.Connected;
            ConnectionState = ConnectionState.Connecting;
        }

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
    public void ThreeMissedReplies_ReportNotRespondingWithTheCriticalIssueOnTheThird_UntilTheNextReply()
    {
        var client = new TestClient();
        client.Establish();
        var device = new TestDevice("Test Device", client);

        for (var i = 1; i < DeviceBase.MaxSilentPolls; i++)
            device.MissAReply();
        Assert.Equal(CommunicationState.Unknown, device.CommunicationState);
        device.MissAReply();

        Assert.Equal(CommunicationState.NotResponding, device.CommunicationState);
        var issue = Assert.Single(device.GetOngoingIssues());
        Assert.Equal(("communication", IssueSeverity.Critical, "No reply to the last 3 commands"), (issue.Key, issue.Severity, issue.Message));

        device.SetCommunicationState(CommunicationState.Okay);

        Assert.Equal(CommunicationState.Okay, device.CommunicationState);
        Assert.Empty(device.GetOngoingIssues());
    }

    [Fact]
    public void AReplyBetweenMissedReplies_StartsTheCountAgain()
    {
        var client = new TestClient();
        client.Establish();
        var device = new TestDevice("Test Device", client);

        for (var i = 1; i < DeviceBase.MaxSilentPolls; i++)
            device.MissAReply();
        device.SetCommunicationState(CommunicationState.Okay);
        for (var i = 1; i < DeviceBase.MaxSilentPolls; i++)
            device.MissAReply();

        Assert.Equal(CommunicationState.Okay, device.CommunicationState);
    }

    [Fact]
    public void MissedRepliesWhileNotConnectedOrSendOnly_AreNotCounted()
    {
        var client = new TestClient();
        var device = new TestDevice("Test Device", client);
        client.Drop();
        for (var i = 0; i < DeviceBase.MaxSilentPolls; i++)
            device.MissAReply();
        Assert.Equal(CommunicationState.NotConnected, device.CommunicationState);

        client.Establish();
        device.SetSendsResponses(false);
        for (var i = 0; i < DeviceBase.MaxSilentPolls; i++)
            device.MissAReply();

        Assert.Equal(CommunicationState.SendOnly, device.CommunicationState);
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
    public void ADeviceThatDisconnectsBetweenCommands_KeepsOkayThroughItsOwnDisconnectAndConnect()
    {
        var client = new TestClient();
        var device = new TestDevice("Test Device", client);
        device.DisconnectBetweenCommands();
        client.Connect();
        client.Establish();
        device.SetCommunicationState(CommunicationState.Okay);

        client.Disconnect();
        Assert.Equal(CommunicationState.Okay, device.CommunicationState);
        client.Connect();
        Assert.Equal(CommunicationState.Okay, device.CommunicationState);
        client.Establish();

        Assert.Equal(CommunicationState.Okay, device.CommunicationState);
    }

    [Fact]
    public void ADeviceThatDisconnectsBetweenCommands_KeepsTheSilentCountThroughItsOwnDisconnectAndConnect()
    {
        var client = new TestClient();
        var device = new TestDevice("Test Device", client);
        device.DisconnectBetweenCommands();
        client.Connect();
        client.Establish();
        for (var i = 0; i < DeviceBase.MaxSilentPolls; i++)
            device.Poll();

        client.Disconnect();
        client.Connect();
        client.Establish();
        Assert.Equal(CommunicationState.Unknown, device.CommunicationState);
        device.Poll();

        Assert.Equal(CommunicationState.NotResponding, device.CommunicationState);
        var issue = Assert.Single(device.GetOngoingIssues());
        Assert.Equal(("communication", IssueSeverity.Critical), (issue.Key, issue.Severity));
    }

    [Fact]
    public void ADeviceThatDisconnectsBetweenCommands_ShowsNotConnectedAfterAFailedConnect_AndStartsTheSilentCountAgain()
    {
        var client = new TestClient();
        var device = new TestDevice("Test Device", client);
        device.DisconnectBetweenCommands();
        client.Connect();
        client.Establish();
        for (var i = 0; i < DeviceBase.MaxSilentPolls; i++)
            device.Poll();

        client.Drop();
        Assert.Equal(CommunicationState.NotConnected, device.CommunicationState);
        client.Establish();
        device.Poll();

        Assert.Equal(CommunicationState.Unknown, device.CommunicationState);
    }

    [Fact]
    public void ADeviceThatDisconnectsBetweenCommands_KeepsAnErrorAndItsIssueThroughAFailedConnect_UntilTheNextReply()
    {
        var client = new TestClient();
        var device = new TestDevice("Test Device", client);
        device.DisconnectBetweenCommands();
        device.Fail("The command was not sent");

        client.Disconnect();
        client.Connect();
        client.Drop();
        Assert.Equal(CommunicationState.Error, device.CommunicationState);
        Assert.Single(device.GetOngoingIssues());
        client.Establish();
        Assert.Equal(CommunicationState.Error, device.CommunicationState);
        device.SetCommunicationState(CommunicationState.Okay);

        Assert.Equal(CommunicationState.Okay, device.CommunicationState);
        Assert.Empty(device.GetOngoingIssues());
    }

    [Fact]
    public void DisconnectingBetweenCommands_SetAfterARequestedDisconnect_ShowsUnknown()
    {
        var client = new TestClient();
        var device = new TestDevice("Test Device", client);
        client.Disconnect();

        device.DisconnectBetweenCommands();

        Assert.Equal(CommunicationState.Unknown, device.CommunicationState);
    }

    [Fact]
    public void DisconnectingBetweenCommands_SetAfterAFailedConnect_ShowsUnknown()
    {
        var client = new TestClient();
        client.Connect();
        client.Drop();
        var device = new TestDevice("Test Device", client);

        device.DisconnectBetweenCommands();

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
    public void ReportCommandRejected_RaisesAnOngoingMajorIssueForThatCommand_ShowsDegraded_AndRecordsTheRejection()
    {
        var target = $"Device-{Guid.NewGuid()}";
        var triggerId = Trigger.Start();
        Audit.Record(target, "Recall", "Narrow");
        _device.SetCommunicationState(CommunicationState.Okay);

        _device.RejectCommand(triggerId, new ControlCommand("recall preset", "Narrow"), "ERR 2");

        Assert.Equal(CommunicationState.Degraded, _device.CommunicationState);
        var issue = Assert.Single(_device.GetIssues());
        Assert.Equal(("rejected-command:recall preset Narrow", IssueStatus.Ongoing, IssueSeverity.Major, "Test Device rejected recall preset Narrow with ERR 2"),
            (issue.Key, issue.Status, issue.Severity, issue.Message));
        var outcome = Assert.Single(Assert.Single(Audit.GetEntries(), entry => entry.Target == target).Outcomes);
        Assert.Equal((AuditOutcomeKind.Rejected, "recall preset Narrow answered ERR 2"), (outcome.Kind, outcome.Detail));
    }

    [Fact]
    public void ReportCommandRejected_BeforeAnyReply_SetsTheStateFromUnknown()
    {
        _device.RejectCommand(null, new ControlCommand("power"), "ERR 3");

        Assert.Equal(CommunicationState.Degraded, _device.CommunicationState);
        Assert.Equal("rejected-command:power", Assert.Single(_device.GetOngoingIssues()).Key);
    }

    [Fact]
    public void ReportCommandRejected_Again_KeepsOneIssue()
    {
        _device.RejectCommand(null, new ControlCommand("recall preset", "Narrow"), "ERR 2");

        _device.RejectCommand(null, new ControlCommand("recall preset", "Narrow"), "ERR 2");

        Assert.Single(_device.GetIssues());
    }

    [Fact]
    public void ReportCommandAccepted_ForAnotherTargetOrAReply_LeavesTheIssueOpen()
    {
        _device.RejectCommand(null, new ControlCommand("recall preset", "Narrow"), "ERR 2");

        _device.AcceptCommand(new ControlCommand("recall preset", "Wide"));
        _device.SetCommunicationState(CommunicationState.Okay);

        Assert.Equal("rejected-command:recall preset Narrow", Assert.Single(_device.GetOngoingIssues()).Key);
        Assert.Equal(CommunicationState.Degraded, _device.CommunicationState);
    }

    [Fact]
    public void ReportCommandAccepted_ForThatCommand_ResolvesTheIssueAndShowsOkay()
    {
        _device.RejectCommand(null, new ControlCommand("recall preset", "Narrow"), "ERR 2");

        _device.AcceptCommand(new ControlCommand("recall preset", "Narrow"));

        Assert.Empty(_device.GetOngoingIssues());
        Assert.Equal(CommunicationState.Okay, _device.CommunicationState);
    }

    [Fact]
    public void SetRejectionSeverity_BeforeARejection_RaisesItAtThatSeverity()
    {
        _device.SetRejectionSeverity("recall preset", IssueSeverity.Minor);

        _device.RejectCommand(null, new ControlCommand("recall preset", "Narrow"), "ERR 2");

        Assert.Equal(IssueSeverity.Minor, Assert.Single(_device.GetOngoingIssues()).Severity);
        Assert.Equal(CommunicationState.Okay, _device.CommunicationState);
    }

    [Fact]
    public void SetRejectionSeverity_WithOpenRejections_UpdatesThatActionsIssuesOnly()
    {
        _device.RejectCommand(null, new ControlCommand("recall preset", "Narrow"), "ERR 2");
        _device.RejectCommand(null, new ControlCommand("recall preset", "Wide"), "ERR 2");
        _device.RejectCommand(null, new ControlCommand("power"), "ERR 3");

        _device.SetRejectionSeverity("recall preset", IssueSeverity.Critical);

        Assert.Equal([
            ("rejected-command:recall preset Narrow", IssueSeverity.Critical),
            ("rejected-command:recall preset Wide", IssueSeverity.Critical),
            ("rejected-command:power", IssueSeverity.Major)
        ], _device.GetOngoingIssues().Select(issue => (issue.Key, issue.Severity)));
    }

    [Fact]
    public void SetRejectionSeverity_ToMinorWithTheOnlyRejectionOpen_ShowsOkay()
    {
        _device.RejectCommand(null, new ControlCommand("recall preset", "Narrow"), "ERR 2");

        _device.SetRejectionSeverity("recall preset", IssueSeverity.Minor);

        Assert.Equal(IssueSeverity.Minor, Assert.Single(_device.GetOngoingIssues()).Severity);
        Assert.Equal(CommunicationState.Okay, _device.CommunicationState);
    }

    [Theory]
    [InlineData(IssueSeverity.Major)]
    [InlineData(IssueSeverity.Critical)]
    public void AMajorOrCriticalIssue_ShowsDegradedThroughReplies_UntilItResolves(IssueSeverity severity)
    {
        var announced = new List<CommunicationState>();
        _device.CommunicationStateHandlers += announced.Add;
        _device.SetCommunicationState(CommunicationState.Okay);

        _device.RaiseIssue("input", severity);
        _device.SetCommunicationState(CommunicationState.Okay);

        Assert.Equal(CommunicationState.Degraded, _device.CommunicationState);
        Assert.True(_device.IsAnswering());

        _device.Resolve("input");

        Assert.Equal(CommunicationState.Okay, _device.CommunicationState);
        Assert.Equal([CommunicationState.Okay, CommunicationState.Degraded, CommunicationState.Okay], announced);
    }

    [Fact]
    public void AMinorIssue_LeavesOkay()
    {
        _device.SetCommunicationState(CommunicationState.Okay);

        _device.RaiseIssue("input", IssueSeverity.Minor);

        Assert.Equal(CommunicationState.Okay, _device.CommunicationState);
    }

    [Fact]
    public void AnIssueRaisedBeforeTheFirstReply_ShowsDegradedFromThatReply()
    {
        _device.RaiseIssue("input", IssueSeverity.Major);
        Assert.Equal(CommunicationState.Unknown, _device.CommunicationState);

        _device.SetCommunicationState(CommunicationState.Okay);

        Assert.Equal(CommunicationState.Degraded, _device.CommunicationState);
    }

    [Fact]
    public void CommunicationFaults_ShowOverDegraded()
    {
        var client = new TestClient();
        client.Establish();
        var device = new TestDevice("Test Device", client);
        device.SetCommunicationState(CommunicationState.Okay);
        device.RaiseIssue("input", IssueSeverity.Major);

        for (var i = 0; i <= DeviceBase.MaxSilentPolls; i++)
            device.Poll();
        Assert.Equal(CommunicationState.NotResponding, device.CommunicationState);
        Assert.False(device.IsAnswering());

        device.SetCommunicationState(CommunicationState.Okay);
        Assert.Equal(CommunicationState.Degraded, device.CommunicationState);
        Assert.DoesNotContain(device.GetOngoingIssues(), issue => issue.Key == "communication");

        device.Fail("Malformed response 90-61");
        Assert.Equal(CommunicationState.Error, device.CommunicationState);

        client.Drop();
        Assert.Equal(CommunicationState.NotConnected, device.CommunicationState);
    }

    [Fact]
    public void ADeviceThatSendsNoResponses_ShowsDegradedInsteadOfSendOnly_UntilTheIssueResolves()
    {
        var client = new TestClient();
        client.Establish();
        var device = new TestDevice("Test Device", client);
        device.SetSendsResponses(false);

        device.RaiseIssue("input", IssueSeverity.Major);
        Assert.Equal(CommunicationState.Degraded, device.CommunicationState);
        Assert.False(device.IsAnswering());

        device.Resolve("input");
        Assert.Equal(CommunicationState.SendOnly, device.CommunicationState);
    }

    [Fact]
    public void TurningResponsesOff_ResolvesTheOpenRejections_AndShowsSendOnly()
    {
        var client = new TestClient();
        client.Establish();
        var device = new TestDevice("Test Device", client);
        device.RejectCommand(null, new ControlCommand("recall preset", "Narrow"), "ERR 2");
        device.RejectCommand(null, new ControlCommand("power"), "ERR 3");
        var announced = new List<CommunicationState>();
        device.CommunicationStateHandlers += announced.Add;

        device.SetSendsResponses(false);

        Assert.Empty(device.GetOngoingIssues());
        Assert.Equal(CommunicationState.SendOnly, device.CommunicationState);
        Assert.Equal([CommunicationState.SendOnly], announced);
    }

    [Fact]
    public void TurningResponsesOffFromNotRespondingWithOpenRejections_AnnouncesOnlySendOnly()
    {
        var client = new TestClient();
        client.Establish();
        var device = new TestDevice("Test Device", client);
        device.RejectCommand(null, new ControlCommand("power"), "ERR 3");
        for (var i = 0; i <= DeviceBase.MaxSilentPolls; i++)
            device.Poll();
        Assert.Equal(CommunicationState.NotResponding, device.CommunicationState);
        var announced = new List<CommunicationState>();
        device.CommunicationStateHandlers += announced.Add;

        device.SetSendsResponses(false);

        Assert.Equal([CommunicationState.SendOnly], announced);
        Assert.Empty(device.GetOngoingIssues());
    }

    [Fact]
    public void RecoveringFromNotRespondingThroughTheAcceptingReply_AnnouncesOkayOnly()
    {
        var client = new TestClient();
        client.Establish();
        var device = new TestDevice("Test Device", client);
        device.RejectCommand(null, new ControlCommand("power"), "ERR 3");
        for (var i = 0; i <= DeviceBase.MaxSilentPolls; i++)
            device.Poll();
        Assert.Equal(CommunicationState.NotResponding, device.CommunicationState);
        var announced = new List<CommunicationState>();
        device.CommunicationStateHandlers += announced.Add;

        device.AcceptCommand(new ControlCommand("power"));

        Assert.Equal([CommunicationState.Okay], announced);
        Assert.Empty(device.GetOngoingIssues());
    }

    [Fact]
    public void ACommandRejectedWhileAnotherChangeIsBeingDelivered_AnnouncesOnlyDegraded()
    {
        var announced = new List<CommunicationState>();
        _device.CommunicationStateHandlers += state =>
        {
            announced.Add(state);
            if (state == CommunicationState.Error)
                _device.RejectCommand(null, new ControlCommand("power"), "ERR 3");
        };

        _device.Fail("Malformed response 90-61");

        Assert.Equal([CommunicationState.Error, CommunicationState.Degraded], announced);
        Assert.Equal("rejected-command:power", Assert.Single(_device.GetOngoingIssues()).Key);
    }

    [Fact]
    public void ARejectionWhileTheDeviceSendsNoResponses_IsIgnored()
    {
        var client = new TestClient();
        client.Establish();
        var device = new TestDevice("Test Device", client);
        device.SetSendsResponses(false);

        device.RejectCommand(null, new ControlCommand("power"), "ERR 3");

        Assert.Empty(device.GetIssues());
        Assert.Equal(CommunicationState.SendOnly, device.CommunicationState);
    }

    [Fact]
    public void Degraded_IsSentAsSeven()
    {
        Assert.Equal(7, (int)CommunicationState.Degraded);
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
