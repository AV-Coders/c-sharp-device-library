using AVCoders.Core;
using AVCoders.Core.Tests;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace AVCoders.Motor.Tests;

public class MotoluxBlindTransmitterTest
{
    private const int MoveSeconds = 30;
    private static readonly TimeSpan MoveTime = TimeSpan.FromSeconds(MoveSeconds);
    private readonly Mock<SerialClient> _mockClient = TestFactory.CreateSerialClient();
    private readonly MotoluxBlindTransmitter _device;

    public MotoluxBlindTransmitterTest()
    {
        _device = new MotoluxBlindTransmitter("Blind", '\u0002', '\u0010', RelayAction.Lower, 30, _mockClient.Object);
    }

    [Fact]
    public async Task Raise_ReturnsToNoneOnceTheMoveTimeHasPassed()
    {
        var time = new FakeTimeProvider();
        var motor = new MotoluxBlindTransmitter("Blind", '\u0002', '\u0010', RelayAction.Lower, MoveSeconds, _mockClient.Object, time);

        motor.Raise();
        await Task.Run(() => time.Advance(MoveTime - TimeSpan.FromTicks(1)));
        Assert.Equal(RelayAction.Raise, motor.CurrentMoveAction);

        await Task.Run(() => time.Advance(TimeSpan.FromTicks(1)));
        Assert.Equal(RelayAction.None, motor.CurrentMoveAction);
    }

    [Fact]
    public async Task LowerBeforeTheRaiseHasEnded_StaysOnLowerUntilTheLowerHasEnded()
    {
        var time = new FakeTimeProvider();
        var motor = new MotoluxBlindTransmitter("Blind", '\u0002', '\u0010', RelayAction.Lower, MoveSeconds, _mockClient.Object, time);

        motor.Raise();
        await Task.Run(() => time.Advance(MoveTime / 2));
        motor.Lower();
        await Task.Run(() => time.Advance(MoveTime - TimeSpan.FromTicks(1)));
        Assert.Equal(RelayAction.Lower, motor.CurrentMoveAction);

        await Task.Run(() => time.Advance(TimeSpan.FromTicks(1)));
        Assert.Equal(RelayAction.None, motor.CurrentMoveAction);
    }

    [Fact]
    public void CommunicationClient_IsTheSerialClient()
    {
        Assert.Same(_mockClient.Object, _device.CommunicationClient);
    }

    [Fact]
    public void RaiseLowerAndStop_SetTheCurrentMoveAction()
    {
        _device.Raise();
        Assert.Equal(RelayAction.Raise, _device.CurrentMoveAction);

        _device.Lower();
        Assert.Equal(RelayAction.Lower, _device.CurrentMoveAction);

        _device.Stop();
        Assert.Equal(RelayAction.None, _device.CurrentMoveAction);
    }

    [Fact]
    public void Lower_SendsTheCommand_AndShowsSendOnlyWhileConnected()
    {
        typeof(CommunicationClient).GetProperty(nameof(CommunicationClient.ConnectionState))!
            .SetValue(_mockClient.Object, ConnectionState.Connected);

        _device.Lower();

        char[] expectedPayload = ['\u009a', '\u0002', '\u0000', '\u0002', '\u000a', '\u00EE', '\u00E4'];

        _mockClient.Verify(x => x.Send(expectedPayload));
        Assert.Equal(CommunicationState.SendOnly, _device.CommunicationState);
    }

    [Fact]
    public void Raise_SendsTheCommand()
    {
        _device.Raise();

        char[] expectedPayload = ['\u009a', '\u0002', '\u0000', '\u0002', '\u000a', '\u00DD', '\u00d7'];
        
        _mockClient.Verify(x => x.Send(expectedPayload));
    }

    [Fact]
    public void Stop_SendsTheCommand()
    {
        _device.Stop();
        char[] expectedPayload = ['\u009a', '\u0002', '\u0000', '\u0002', '\u000a', '\u00CC', '\u00c6'];
        
        _mockClient.Verify(x => x.Send(expectedPayload));
    }

    [Theory]
    [InlineData('\u0000', 0x00, 0x00)]
    [InlineData('\u0001', 0x01, 0x00)]
    [InlineData('\u0002', 0x02, 0x00)]
    [InlineData('\u0008', 0x80, 0x00)]
    [InlineData('\u0009', 0x00, 0x01)]
    [InlineData('\u0010', 0x00, 0x02)]
    [InlineData('\u0012', 0x00, 0x08)]
    [InlineData('\u0016', 0x00, 0x80)]
    public void GetIdBytes_ReturnsTheCorrectValue(char input, char expectedLow, char expectedHigh)
    {
        (char actualLow, char actualHigh) = _device.GetIdBytes(input);
        
        Assert.Equal(expectedLow, actualLow);
        Assert.Equal(expectedHigh, actualHigh);
    }
}