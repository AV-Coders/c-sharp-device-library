using AVCoders.Core;
using AVCoders.Core.Tests;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace AVCoders.Motor.Tests;

public class ScreenTechnicsConnectTest
{
    private const int MoveSeconds = 2;
    private const string LowerReply = "  133,    1,    1\r\n9999\r\n";
    private const string RaiseReply = "  130,    1,    1\r\n9999\r\n";
    private const string StatusChange = "9999\r\n";
    private static readonly TimeSpan ConnectedSettleTime = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ReversePause = TimeSpan.FromSeconds(1);
    private static readonly Actor Presser = new(ActorKind.Panel, "192.0.2.40", "ScreenTechnicsConnectTest", "LECTERN-PANEL", "connection-1");
    private readonly FakeTimeProvider _time = new();
    private readonly ScreenTechnicsConnect _motor;
    private readonly Mock<TcpClient> _mockClient = TestFactory.CreateTcpClient(ScreenTechnicsConnect.DefaultPort);

    public ScreenTechnicsConnectTest()
    {
        _motor = new ScreenTechnicsConnect("Projector Screen", _mockClient.Object, RelayAction.Lower, 1, MoveSeconds, _time);
    }

    private async Task Connect()
    {
        var sends = Sends();
        await Task.Run(() => _mockClient.Object.ConnectionStateHandlers?.Invoke(ConnectionState.Connected));
        await Wait.UntilAsync(_time, ConnectedSettleTime, () => Sends() > sends, "The queued command was never sent after connecting");
    }

    private int Sends() => _mockClient.Invocations.Count(invocation => invocation.Method.Name == nameof(TcpClient.Send));

    private int Disconnects() => _mockClient.Invocations.Count(invocation => invocation.Method.Name == nameof(TcpClient.Disconnect));

    private List<string> Sent() => _mockClient.Invocations
        .Where(invocation => invocation.Method.Name == nameof(TcpClient.Send))
        .Select(invocation => (string)invocation.Arguments[0])
        .ToList();

    private void ConnectionStateIs(ConnectionState state) =>
        typeof(CommunicationClient).GetProperty(nameof(CommunicationClient.ConnectionState))!
            .SetValue(_mockClient.Object, state);

    private void DesiredConnectionStateIs(ConnectionState state) =>
        typeof(CommunicationClient).GetProperty(nameof(CommunicationClient.DesiredConnectionState))!
            .SetValue(_mockClient.Object, state);

    private void ConnectionReasonIs(ConnectionReason reason) =>
        typeof(CommunicationClient).GetProperty(nameof(CommunicationClient.ConnectionReason))!
            .SetValue(_mockClient.Object, reason);

    private ScreenTechnicsConnect AScreenOnAClientThatFollowsItsRequests()
    {
        _mockClient.Setup(x => x.Connect()).Callback(() =>
        {
            DesiredConnectionStateIs(ConnectionState.Connected);
            ConnectionStateIs(ConnectionState.Connecting);
        });
        _mockClient.Setup(x => x.Disconnect()).Callback(() =>
        {
            DesiredConnectionStateIs(ConnectionState.Disconnected);
            ConnectionStateIs(ConnectionState.Disconnecting);
            ConnectionStateIs(ConnectionState.Disconnected);
        });
        return new ScreenTechnicsConnect("Projector Screen", _mockClient.Object, RelayAction.Lower, 1, MoveSeconds, _time);
    }

    private async Task ConnectsAndSendsTheQueuedCommand()
    {
        var sends = Sends();
        await Task.Run(() => ConnectionStateIs(ConnectionState.Connected));
        await Wait.UntilAsync(_time, ConnectedSettleTime, () => Sends() > sends, "The queued command was never sent after connecting");
    }

    private Task DisconnectsAfterTheMove() =>
        Wait.UntilAsync(_time, TimeSpan.FromSeconds(MoveSeconds), () => _mockClient.Object.DesiredConnectionState == ConnectionState.Disconnected,
            "The client was never disconnected after the move");

    private void Replies(string reply) => _mockClient.Object.ResponseHandlers?.Invoke(reply);

    private Task TheReplyTimesOut() => Task.Run(() => _time.Advance(ScreenTechnicsConnect.ReplyTimeout));

    [Fact]
    public async Task Raise_SendsTheCommand()
    {
        _motor.Raise();
        await Connect();

        _mockClient.Verify(x => x.Send("30 1\r"));
    }

    [Fact]
    public async Task Lower_SendsTheCommand()
    {
        _motor.Lower();
        await Connect();

        _mockClient.Verify(x => x.Send("33 1\r"));
    }

    [Fact]
    public async Task Stop_SendsTheCommand()
    {
        _motor.Stop();
        await Connect();

        _mockClient.Verify(x => x.Send("36 1\r"));
    }

    [Fact]
    public async Task QueuedMessage_IsSentUnderTheEnqueuersTriggerId()
    {
        string? sentUnder = null;
        _mockClient.Setup(x => x.Send("30 1\r")).Callback(() => sentUnder = Trigger.Id);
        var raise = Trigger.Start();
        _motor.Raise();

        Trigger.Start();
        await Connect();

        Assert.Equal(raise, sentUnder);
    }

    [Fact]
    public async Task QueuedMessage_EnqueuedWithNoTriggerId_IsSentUnderTheConnectionEventsTriggerId()
    {
        string? sentUnder = null;
        _mockClient.Setup(x => x.Send("30 1\r")).Callback(() => sentUnder = Trigger.Id);
        Assert.Null(Trigger.Id);
        _motor.Raise();

        var connected = Trigger.Start();
        await Connect();

        Assert.Equal(connected, sentUnder);
    }

    [Fact]
    public async Task Client_DisconnectsAfterMoveTime()
    {
        _motor.Stop();

        await Wait.UntilAsync(_time, TimeSpan.FromSeconds(MoveSeconds), () => Disconnects() == 2,
            "The client was never disconnected after the move");
        _mockClient.Verify(x => x.Disconnect(), Times.Exactly(2));
    }

    [Fact]
    public async Task Client_DisconnectAfterAPersonsMove_IsMadeWithNoPerson()
    {
        var connectedBy = new List<Actor?>();
        var disconnectedBy = new List<Actor?>();
        _mockClient.Setup(x => x.Connect()).Callback(() => connectedBy.Add(Actor.Current));
        _mockClient.Setup(x => x.Disconnect()).Callback(() => disconnectedBy.Add(Actor.Current));

        AsAPerson.Run(Presser, _motor.Lower);

        await Wait.UntilAsync(_time, TimeSpan.FromSeconds(MoveSeconds), () => disconnectedBy.Count == 1,
            "The client was never disconnected after the move");
        Assert.Equal([Presser], connectedBy);
        Assert.Equal([Actor.System(_motor.Name)], disconnectedBy);
    }

    [Fact]
    public async Task Client_DisconnectFailingAfterTheMove_IsRecordedAsAnError()
    {
        var failure = new InvalidOperationException("The socket is gone");
        _mockClient.Setup(x => x.Disconnect()).Throws(failure);
        _motor.Stop();

        await Wait.UntilAsync(_time, TimeSpan.FromSeconds(MoveSeconds), () => _motor.Errors.Any(),
            "The failed disconnect was never recorded");

        Assert.Same(failure, Assert.Single(_motor.Errors).Exception);
    }

    [Fact]
    public void Client_ConnectsOnCommand()
    {
        _motor.Stop();
        _mockClient.Verify(x => x.Connect(), Times.Once);
    }

    [Fact]
    public async Task CommandQueuedWhileTheQueuedOneIsSent_IsKeptForTheNextConnection()
    {
        _mockClient.Setup(x => x.Send("30 1\r")).Callback(() => _motor.Stop());
        _motor.Raise();

        await Connect();
        _mockClient.Verify(x => x.Send("36 1\r"), Times.Never);
        await Connect();

        _mockClient.Verify(x => x.Send("36 1\r"), Times.Once);
    }

    [Fact]
    public async Task QueuedCommand_IsSentTheSettleTimeAfterConnectingWithoutBlockingTheConnectionHandler()
    {
        _motor.Raise();

        await Task.Run(() => _mockClient.Object.ConnectionStateHandlers?.Invoke(ConnectionState.Connected));
        _time.Advance(ConnectedSettleTime - TimeSpan.FromTicks(1));
        _mockClient.Verify(x => x.Send(It.IsAny<string>()), Times.Never);
        _time.Advance(TimeSpan.FromTicks(1));

        await Wait.UntilAsync(() => Sends() == 1, "The queued command was never sent after the settle time");
        _mockClient.Verify(x => x.Send("30 1\r"));
    }

    [Fact]
    public void Startup_ShowsUnknown()
    {
        var screen = AScreenOnAClientThatFollowsItsRequests();

        Assert.Equal(CommunicationState.Unknown, screen.CommunicationState);
    }

    [Fact]
    public void Startup_OnAClientThatHasAlreadyFailedToConnect_ShowsUnknown()
    {
        DesiredConnectionStateIs(ConnectionState.Connected);
        ConnectionStateIs(ConnectionState.Disconnected);

        var screen = AScreenOnAClientThatFollowsItsRequests();

        Assert.Equal(CommunicationState.Unknown, screen.CommunicationState);
    }

    [Fact]
    public async Task QueuedCommand_SentOnConnection_ShowsUnknownUntilAReply()
    {
        var screen = AScreenOnAClientThatFollowsItsRequests();
        screen.Lower();
        await ConnectsAndSendsTheQueuedCommand();
        Assert.Equal(CommunicationState.Unknown, screen.CommunicationState);

        Replies(LowerReply);

        Assert.Equal(CommunicationState.Okay, screen.CommunicationState);
    }

    [Fact]
    public async Task AReplyToAnotherCommand_LeavesTheState()
    {
        var screen = AScreenOnAClientThatFollowsItsRequests();
        screen.Lower();
        await ConnectsAndSendsTheQueuedCommand();

        Replies(RaiseReply);

        Assert.Equal(CommunicationState.Unknown, screen.CommunicationState);
    }

    [Fact]
    public async Task AStatusChangeAlone_LeavesTheState()
    {
        var screen = AScreenOnAClientThatFollowsItsRequests();
        screen.Lower();
        await ConnectsAndSendsTheQueuedCommand();

        Replies(StatusChange);

        Assert.Equal(CommunicationState.Unknown, screen.CommunicationState);
    }

    [Fact]
    public async Task Okay_IsKeptThroughThePlannedDisconnectAndTheNextConnect()
    {
        var screen = AScreenOnAClientThatFollowsItsRequests();
        screen.Lower();
        await ConnectsAndSendsTheQueuedCommand();
        Replies(LowerReply);

        await DisconnectsAfterTheMove();
        Assert.Equal(CommunicationState.Okay, screen.CommunicationState);
        screen.Raise();
        Assert.Equal(ConnectionState.Connecting, _mockClient.Object.ConnectionState);
        Assert.Equal(CommunicationState.Okay, screen.CommunicationState);
        await ConnectsAndSendsTheQueuedCommand();

        Assert.Equal(CommunicationState.Okay, screen.CommunicationState);
        Assert.Equal(["33 1\r", "30 1\r"], Sent());
    }

    [Fact]
    public async Task AConnectionThatNeverComesUp_ShowsErrorWithACriticalIssueFromThePlannedDisconnect_UntilTheNextReply()
    {
        var screen = AScreenOnAClientThatFollowsItsRequests();
        screen.Lower();
        ConnectionReasonIs(new ConnectionReason(ConnectionReasonCategory.TimedOut, "The connection to host:3001 timed out", null, _time.GetUtcNow()));
        ConnectionStateIs(ConnectionState.Disconnected);
        Assert.Equal(CommunicationState.NotConnected, screen.CommunicationState);

        await DisconnectsAfterTheMove();

        Assert.Equal(CommunicationState.Error, screen.CommunicationState);
        var issue = Assert.Single(screen.GetOngoingIssues());
        Assert.Equal(("communication", IssueSeverity.Critical, "The command 33 1 was not sent. The connection to host:3001 timed out"),
            (issue.Key, issue.Severity, issue.Message));

        screen.Raise();
        await ConnectsAndSendsTheQueuedCommand();
        Assert.Equal(CommunicationState.Error, screen.CommunicationState);
        Replies(RaiseReply);

        Assert.Equal(CommunicationState.Okay, screen.CommunicationState);
        Assert.Empty(screen.GetOngoingIssues());
        Assert.Equal(["30 1\r"], Sent());
    }

    [Fact]
    public async Task AnotherFailedConnect_KeepsTheErrorAndUpdatesItsIssueAtThePlannedDisconnect()
    {
        var screen = AScreenOnAClientThatFollowsItsRequests();
        screen.Lower();
        ConnectionStateIs(ConnectionState.Disconnected);
        await DisconnectsAfterTheMove();

        screen.Raise();
        ConnectionStateIs(ConnectionState.Disconnected);
        Assert.Equal(CommunicationState.Error, screen.CommunicationState);
        await DisconnectsAfterTheMove();

        Assert.Equal(CommunicationState.Error, screen.CommunicationState);
        var issue = Assert.Single(screen.GetOngoingIssues());
        Assert.Equal("The command 30 1 was not sent. The connection to host:3001 never came up", issue.Message);
    }

    [Fact]
    public async Task ThreeUnansweredCommands_ShowNotRespondingWhenTheThirdReplyTimesOut()
    {
        var screen = AScreenOnAClientThatFollowsItsRequests();
        for (var i = 1; i < DeviceBase.MaxSilentPolls; i++)
        {
            screen.Stop();
            await ConnectsAndSendsTheQueuedCommand();
            await TheReplyTimesOut();
            await DisconnectsAfterTheMove();
        }
        screen.Stop();
        await ConnectsAndSendsTheQueuedCommand();
        Assert.Equal(CommunicationState.Unknown, screen.CommunicationState);

        await TheReplyTimesOut();

        Assert.Equal(CommunicationState.NotResponding, screen.CommunicationState);
        var issue = Assert.Single(screen.GetOngoingIssues());
        Assert.Equal(("communication", IssueSeverity.Critical, "No reply to the last 3 commands"), (issue.Key, issue.Severity, issue.Message));
    }

    [Fact]
    public async Task AReplyThatTimesOut_IsWrittenOntoTheAuditEntryOfThePressThatSentIt()
    {
        var target = $"Projector Screen-{Guid.NewGuid()}";
        var screen = AScreenOnAClientThatFollowsItsRequests();
        Trigger.Start();
        Audit.Record(target, "Lower");
        screen.Lower();
        Trigger.Start();
        await ConnectsAndSendsTheQueuedCommand();

        await TheReplyTimesOut();

        var outcome = Assert.Single(Assert.Single(Audit.GetEntries(), entry => entry.Target == target).Outcomes);
        Assert.Equal((AuditOutcomeKind.NoReply, "Projector Screen", "No reply to 33 1 within 5 s"), (outcome.Kind, outcome.Source, outcome.Detail));
    }

    [Fact]
    public async Task AnAcknowledgementSplitAcrossReads_ShowsOkayOnceItsLineEnds()
    {
        var screen = AScreenOnAClientThatFollowsItsRequests();
        screen.Lower();
        await ConnectsAndSendsTheQueuedCommand();

        Replies(LowerReply[..9]);
        Assert.Equal(CommunicationState.Unknown, screen.CommunicationState);
        Replies(LowerReply[9..]);

        Assert.Equal(CommunicationState.Okay, screen.CommunicationState);
    }

    [Fact]
    public async Task AnAcknowledgementInTime_RecordsNoMissedReply()
    {
        var screen = AScreenOnAClientThatFollowsItsRequests();
        for (var i = 0; i < DeviceBase.MaxSilentPolls; i++)
        {
            screen.Lower();
            await ConnectsAndSendsTheQueuedCommand();
            Replies(LowerReply);
            await DisconnectsAfterTheMove();
            await TheReplyTimesOut();
        }

        Assert.Equal(CommunicationState.Okay, screen.CommunicationState);
        Assert.Empty(screen.GetOngoingIssues());
    }

    [Fact]
    public async Task Reverse_MidMove_StopsThenMovesTheOtherWayAfterThePause()
    {
        ConnectionStateIs(ConnectionState.Connected);
        _motor.Raise();

        _motor.Lower();
        Assert.Equal(["30 1\r", "36 1\r"], Sent());
        _time.Advance(ReversePause - TimeSpan.FromTicks(1));
        Assert.Equal(["30 1\r", "36 1\r"], Sent());
        _time.Advance(TimeSpan.FromTicks(1));

        await Wait.UntilAsync(() => Sent().Count == 3, "The move was never sent after the reverse pause");
        Assert.Equal(["30 1\r", "36 1\r", "33 1\r"], Sent());
        Assert.Equal(RelayAction.Lower, _motor.CurrentMoveAction);
    }

    [Fact]
    public async Task SameDirection_MidMove_SendsOnlyTheCommand()
    {
        ConnectionStateIs(ConnectionState.Connected);
        _motor.Lower();

        _motor.Lower();

        await Wait.UntilAsync(_time, TimeSpan.FromSeconds(MoveSeconds), () => Disconnects() == 2,
            "The client was never disconnected after the move");
        Assert.Equal(["33 1\r", "33 1\r"], Sent());
    }

    [Fact]
    public async Task Reverse_AfterTheTravelTime_SendsOnlyTheCommand()
    {
        ConnectionStateIs(ConnectionState.Connected);
        _motor.Raise();
        await Wait.UntilAsync(_time, TimeSpan.FromSeconds(MoveSeconds), () => _motor.CurrentMoveAction == RelayAction.None,
            "The move never ended");

        _motor.Lower();

        await Wait.UntilAsync(_time, TimeSpan.FromSeconds(MoveSeconds), () => Disconnects() == 3,
            "The client was never disconnected after the second move");
        Assert.Equal(["30 1\r", "33 1\r"], Sent());
    }

    [Fact]
    public async Task Reverse_WhileConnecting_SendsTheStopOnConnectingThenTheMoveUnderTheReversingTriggerId()
    {
        var sentUnder = new List<(string Message, string? TriggerId)>();
        _mockClient.Setup(x => x.Send(It.IsAny<string>())).Callback<string>(message => sentUnder.Add((message, Trigger.Id)));
        _motor.Raise();
        var reverse = Trigger.Start();
        _motor.Lower();

        Trigger.Start();
        ConnectionStateIs(ConnectionState.Connected);

        await Wait.UntilAsync(_time, ConnectedSettleTime, () => sentUnder.Count == 2,
            "The stop and the move were never sent after connecting");
        Assert.Equal([("36 1\r", reverse), ("33 1\r", reverse)], sentUnder);
    }

    [Fact]
    public async Task Reverse_ASecondTimeWithinTheFirstMovesTravelTime_ReversesAgain()
    {
        const int travelSeconds = 39;
        var raisedAt = TimeSpan.FromSeconds(20);
        var loweredAgainAt = TimeSpan.FromSeconds(40);
        var motor = new ScreenTechnicsConnect("Projector Screen", _mockClient.Object, RelayAction.Lower, 1, travelSeconds, _time);
        ConnectionStateIs(ConnectionState.Connected);
        await Task.Run(motor.Lower);

        _time.Advance(raisedAt);
        await Task.Run(motor.Raise);
        await Wait.UntilAsync(_time, ReversePause, () => Sent().Count == 3, "The first reversal's move was never sent");

        _time.Advance(loweredAgainAt - raisedAt - ReversePause);
        await Task.Run(motor.Lower);

        await Wait.UntilAsync(_time, ReversePause, () => Sent().Count == 5, "The second reversal's move was never sent");
        Assert.Equal(["33 1\r", "36 1\r", "30 1\r", "36 1\r", "33 1\r"], Sent());
    }

    [Fact]
    public async Task Reverse_KeepsTheConnectionOpenForTheWholeReversedMove()
    {
        ConnectionStateIs(ConnectionState.Connected);
        _motor.Raise();
        _motor.Lower();
        await Wait.UntilAsync(_time, ReversePause, () => Sent().Count == 3, "The move was never sent after the reverse pause");

        _time.Advance(TimeSpan.FromSeconds(MoveSeconds) - TimeSpan.FromTicks(1));
        Assert.Equal(1, Disconnects());
        _time.Advance(TimeSpan.FromTicks(1));

        await Wait.UntilAsync(() => Disconnects() == 2, "The client was never disconnected after the reversed move");
    }

    [Fact]
    public async Task StopDuringTheReversePause_CancelsTheMove()
    {
        ConnectionStateIs(ConnectionState.Connected);
        _motor.Raise();
        _motor.Lower();

        _motor.Stop();

        await Wait.UntilAsync(_time, TimeSpan.FromSeconds(MoveSeconds), () => Disconnects() == 2,
            "The client was never disconnected after the stop");
        Assert.Equal(["30 1\r", "36 1\r", "36 1\r"], Sent());
        Assert.Equal(RelayAction.None, _motor.CurrentMoveAction);
    }

    [Fact]
    public async Task SameDirectionDuringTheReversePause_LeavesTheMovePending()
    {
        ConnectionStateIs(ConnectionState.Connected);
        _motor.Raise();
        _motor.Lower();

        _motor.Lower();
        _time.Advance(ReversePause - TimeSpan.FromTicks(1));
        Assert.Equal(["30 1\r", "36 1\r"], Sent());
        _time.Advance(TimeSpan.FromTicks(1));

        await Wait.UntilAsync(_time, TimeSpan.FromSeconds(MoveSeconds), () => Disconnects() == 2,
            "The client was never disconnected after the reversed move");
        Assert.Equal(["30 1\r", "36 1\r", "33 1\r"], Sent());
    }

    [Fact]
    public async Task Reverse_TheMoveAfterThePause_IsSentByThePresserUnderTheirTriggerId()
    {
        Actor? movedBy = null;
        string? movedUnder = null;
        _mockClient.Setup(x => x.Send("33 1\r")).Callback(() => (movedBy, movedUnder) = (Actor.Current, Trigger.Id));
        ConnectionStateIs(ConnectionState.Connected);
        _motor.Raise();
        var reverse = Trigger.Start();
        AsAPerson.Run(Presser, _motor.Lower);

        Trigger.Start();

        await Wait.UntilAsync(_time, ReversePause, () => movedBy != null, "The move was never sent after the reverse pause");
        Assert.Equal(Presser, movedBy);
        Assert.Equal(reverse, movedUnder);
    }

    [Fact]
    public void CommunicationClient_IsTheTcpClient()
    {
        Assert.Same(_mockClient.Object, _motor.CommunicationClient);
    }
}
