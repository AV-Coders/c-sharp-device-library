using System.Net;
using AVCoders.Core;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace AVCoders.Motor.Tests;

public class GrandviewTest
{
    private const int MoveSeconds = 30;
    private static readonly TimeSpan MoveTime = TimeSpan.FromSeconds(MoveSeconds);
    private readonly Mock<RestComms> _mockClient = new("host", (ushort)80, "RestClient");
    private readonly Grandview _screen;

    public GrandviewTest()
    {
        _screen = new Grandview("Screen", _mockClient.Object, RelayAction.Lower, 30);
    }

    [Fact]
    public async Task Raise_ReturnsToNoneOnceTheMoveTimeHasPassed()
    {
        var time = new FakeTimeProvider();
        var motor = new Grandview("Screen", _mockClient.Object, RelayAction.Lower, MoveSeconds, time);

        motor.Raise();
        await Task.Run(() => time.Advance(MoveTime - TimeSpan.FromTicks(1)));
        Assert.Equal(RelayAction.Raise, motor.CurrentMoveAction);

        await Task.Run(() => time.Advance(TimeSpan.FromTicks(1)));
        Assert.Equal(RelayAction.None, motor.CurrentMoveAction);
    }

    [Fact]
    public async Task OnMoveActionChanged_FiresOnStartChangeStopAndMoveEnd()
    {
        var time = new FakeTimeProvider();
        var motor = new Grandview("Screen", _mockClient.Object, RelayAction.Lower, MoveSeconds, time);
        var seen = new List<RelayAction>();
        motor.OnMoveActionChanged += seen.Add;

        motor.Raise();
        motor.Raise();
        motor.Lower();
        await Task.Run(() => time.Advance(MoveTime));

        Assert.Equal([RelayAction.Raise, RelayAction.Lower, RelayAction.None], seen);

        motor.Raise();
        motor.Stop();
        Assert.Equal([RelayAction.Raise, RelayAction.Lower, RelayAction.None, RelayAction.Raise, RelayAction.None], seen);
    }

    [Fact]
    public async Task LowerBeforeTheRaiseHasEnded_StaysOnLowerUntilTheLowerHasEnded()
    {
        var time = new FakeTimeProvider();
        var motor = new Grandview("Screen", _mockClient.Object, RelayAction.Lower, MoveSeconds, time);

        motor.Raise();
        await Task.Run(() => time.Advance(MoveTime / 2));
        motor.Lower();
        await Task.Run(() => time.Advance(MoveTime - TimeSpan.FromTicks(1)));
        Assert.Equal(RelayAction.Lower, motor.CurrentMoveAction);

        await Task.Run(() => time.Advance(TimeSpan.FromTicks(1)));
        Assert.Equal(RelayAction.None, motor.CurrentMoveAction);
    }

    [Fact]
    public void CommunicationClient_IsTheRestClient()
    {
        Assert.Same(_mockClient.Object, _screen.CommunicationClient);
    }

    [Fact]
    public void RaiseLowerAndStop_SetTheCurrentMoveAction()
    {
        _screen.Raise();
        Assert.Equal(RelayAction.Raise, _screen.CurrentMoveAction);

        _screen.Lower();
        Assert.Equal(RelayAction.Lower, _screen.CurrentMoveAction);

        _screen.Stop();
        Assert.Equal(RelayAction.None, _screen.CurrentMoveAction);
    }

    [Fact]
    public void SuccessfulResponse_SetsTheCommunicationStateToOkay()
    {
        _mockClient.Object.HttpResponseHandlers?.Invoke(new HttpResponseMessage(HttpStatusCode.OK));

        Assert.Equal(CommunicationState.Okay, _screen.CommunicationState);
    }

    [Fact]
    public void UnsuccessfulResponse_SetsTheCommunicationStateToError()
    {
        _mockClient.Object.HttpResponseHandlers?.Invoke(new HttpResponseMessage(HttpStatusCode.NotFound));

        Assert.Equal(CommunicationState.Error, _screen.CommunicationState);
    }

    [Fact]
    public void ClientError_SetsTheCommunicationStateToError()
    {
        _mockClient.Object.ConnectionStateHandlers?.Invoke(ConnectionState.Error);

        Assert.Equal(CommunicationState.Error, _screen.CommunicationState);
    }
}
