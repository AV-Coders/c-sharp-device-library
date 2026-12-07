using AVCoders.Core;
using AVCoders.Core.Tests;
using AVCoders.MediaPlayer;
using Moq;

namespace AVCoders.Display.Tests;

public class SamsungMdcRemoteTest : SamsungPollBench
{
    private const byte VirtualRemote = 0xB0;
    private const byte MenuKey = 0x1A;

    private static byte[] RemoteKey(byte key) => [0xAA, VirtualRemote, 0x00, 0x01, key, (byte)(VirtualRemote + 0x01 + key)];

    private static readonly RemoteButton[] Unsupported =
    [
        RemoteButton.Subtitle, RemoteButton.Next, RemoteButton.Previous, RemoteButton.Guide, RemoteButton.Eject, RemoteButton.TopMenu,
        RemoteButton.PopupMenu, RemoteButton.PowerOn
    ];
    private static readonly RemoteButton[] ChannelButtons = [RemoteButton.ChannelUp, RemoteButton.ChannelDown];

    private async Task ReadTheModelNumber(byte tvTuner)
    {
        _powerReply = PowerOnReply;
        _replies[0x10] = Reply(0x10, 0x02, 0x6B, tvTuner);
        await Wait.UntilAsync(_time, PollStep, () => TimesSent(Query(0x10)) == 1, "The model number was not read");
        _mockClient.Invocations.Clear();
        _replies.Clear();
    }

    private List<byte[]> SentSinceRead() =>
        _mockClient.Invocations.Where(i => i.Method.Name == nameof(TcpClient.Send)).Select(i => (byte[])i.Arguments[0]).ToList();

    [Theory]
    [InlineData(RemoteButton.Button1, new byte[] { 0xAA, 0xB0, 0x00, 0x01, 0x04, 0xB5 })]
    [InlineData(RemoteButton.Enter, new byte[] { 0xAA, 0xB0, 0x00, 0x01, 0x68, 0x19 })]
    [InlineData(RemoteButton.PowerOff, new byte[] { 0xAA, 0xB0, 0x00, 0x01, 0x98, 0x49 })]
    [InlineData(RemoteButton.Blue, new byte[] { 0xAA, 0xB0, 0x00, 0x01, 0x16, 0xC7 })]
    public void SendIRCode_SendsTheVirtualRemoteKey(RemoteButton button, byte[] frame)
    {
        _samsungMdc.SendIRCode(button);

        _mockClient.Verify(x => x.Send(frame), Times.Once);
    }

    [Fact]
    public void SupportedButtons_BeforeTheModelNumberIsRead_AreEveryButtonWithAVirtualRemoteKeyExceptTheChannelButtons()
    {
        Assert.Equal(Enum.GetValues<RemoteButton>().Except(Unsupported).Except(ChannelButtons).OrderBy(b => b),
            _samsungMdc.SupportedButtons.OrderBy(b => b));
    }

    [Fact]
    public async Task SupportedButtons_GivenAModelNumberWithoutATvTuner_LeaveOutTheChannelButtons()
    {
        await ReadTheModelNumber(0x01);

        Assert.Equal(Enum.GetValues<RemoteButton>().Except(Unsupported).Except(ChannelButtons).OrderBy(b => b),
            _samsungMdc.SupportedButtons.OrderBy(b => b));
    }

    [Fact]
    public async Task SupportedButtons_GivenAModelNumberWithATvTuner_AreEveryButtonWithAVirtualRemoteKey()
    {
        await ReadTheModelNumber(0x00);

        Assert.Equal(Enum.GetValues<RemoteButton>().Except(Unsupported).OrderBy(b => b), _samsungMdc.SupportedButtons.OrderBy(b => b));
        Assert.Equal("Yes", Detail("TV Tuner"));
    }

    [Fact]
    public async Task ChannelFunctions_GivenAModelNumberWithoutATvTuner_SendNothing_AndAddErrors()
    {
        await ReadTheModelNumber(0x01);

        _samsungMdc.ChannelUp();
        _samsungMdc.SendIRCode(RemoteButton.ChannelDown);
        _samsungMdc.SetChannel(709);

        Assert.Empty(SentSinceRead());
        Assert.Equal(
        [
            "ChannelUp needs a TV tuner, the display's TV Tuner read is No", "ChannelDown needs a TV tuner, the display's TV Tuner read is No",
            "SetChannel needs a TV tuner, the display's TV Tuner read is No"
        ], _samsungMdc.Events.Where(e => e.Type == EventType.Error).Select(e => e.Info));
        Assert.Empty(_samsungMdc.GetIssues());
    }

    [Fact]
    public void ChannelFunctions_BeforeTheModelNumberIsRead_SendNothing()
    {
        _samsungMdc.ChannelUp();
        _samsungMdc.SetChannel(709);

        _mockClient.Verify(x => x.Send(It.IsAny<byte[]>()), Times.Never);
        Assert.Contains(_samsungMdc.Events, e => e.Type == EventType.Error && e.Info == "SetChannel needs a TV tuner, the display's TV Tuner read is Not read yet");
    }

    [Fact]
    public async Task SupportedButtons_AfterTheDisplayReconnects_LeaveOutTheChannelButtons()
    {
        await ReadTheModelNumber(0x00);

        _mockClient.Object.ConnectionStateHandlers!.Invoke(ConnectionState.Connected);

        Assert.DoesNotContain(RemoteButton.ChannelUp, _samsungMdc.SupportedButtons);
    }

    [Theory]
    [InlineData(RemoteButton.Subtitle)]
    [InlineData(RemoteButton.PowerOn)]
    public void SendIRCode_GivenAnUnsupportedButton_SendsNothingAndAddsAnError(RemoteButton button)
    {
        _samsungMdc.SendIRCode(button);

        _mockClient.Verify(x => x.Send(It.IsAny<byte[]>()), Times.Never);
        Assert.Contains(_samsungMdc.Events, e => e.Type == EventType.Error && e.Info == $"Unsupported button - {button}");
    }

    [Fact]
    public void SendIRCode_GivenANak_RaisesTheRejectedRemoteButtonIssue()
    {
        _replies[Key(VirtualRemote, MenuKey)] = Nak(VirtualRemote);

        _samsungMdc.SendIRCode(RemoteButton.Menu);

        Assert.Equal("rejected-command:remote button Menu", Assert.Single(_samsungMdc.GetOngoingIssues()).Key);
    }

    [Fact]
    public void SendIRCode_GivenAnAck_ResolvesTheRejectedRemoteButtonIssue()
    {
        _replies[Key(VirtualRemote, MenuKey)] = Nak(VirtualRemote);
        _samsungMdc.SendIRCode(RemoteButton.Menu);
        _replies[Key(VirtualRemote, MenuKey)] = Reply(VirtualRemote, MenuKey);

        _samsungMdc.SendIRCode(RemoteButton.Menu);

        Assert.Empty(_samsungMdc.GetOngoingIssues());
    }

    [Theory]
    [InlineData(RemoteButton.Power)]
    [InlineData(RemoteButton.PowerOff)]
    public void SendIRCode_GivenAPowerKey_StopsForcingThePowerState(RemoteButton button)
    {
        _samsungMdc.PowerOn();

        _samsungMdc.SendIRCode(button);

        Assert.Equal(PowerState.Unknown, _samsungMdc.DesiredPowerState);
    }

    [Fact]
    public async Task ChannelUpAndDown_WithATvTuner_SendTheChannelKeys()
    {
        await ReadTheModelNumber(0x00);

        _samsungMdc.ChannelUp();
        _samsungMdc.ChannelDown();

        _mockClient.Verify(x => x.Send(RemoteKey(0x12)), Times.Once);
        _mockClient.Verify(x => x.Send(RemoteKey(0x10)), Times.Once);
    }

    [Fact]
    public async Task SetChannel_WithATvTuner_SendsEachDigitKeyInTurn()
    {
        await ReadTheModelNumber(0x00);

        _samsungMdc.SetChannel(709);

        await Wait.UntilAsync(_time, TimeSpan.FromMilliseconds(250), () => SentSinceRead().Count(IsRemoteKey) == 3, "The channel digits were not all sent");
        Assert.Equal([RemoteKey(0x0C), RemoteKey(0x11), RemoteKey(0x0E)], SentSinceRead().Where(IsRemoteKey));
    }

    private static bool IsRemoteKey(byte[] frame) => frame[1] == VirtualRemote;

    [Fact]
    public async Task SetChannel_WithATvTunerGivenANegativeChannel_SendsNothing()
    {
        await ReadTheModelNumber(0x00);

        _samsungMdc.SetChannel(-1);

        Assert.DoesNotContain(SentSinceRead(), IsRemoteKey);
        Assert.Contains(_samsungMdc.Events, e => e.Type == EventType.Error && e.Info == "Channel -1 is negative");
    }

    [Fact]
    public void ToggleSubtitles_SendsNothingAndAddsAnError()
    {
        _samsungMdc.ToggleSubtitles();

        _mockClient.Verify(x => x.Send(It.IsAny<byte[]>()), Times.Never);
        Assert.Contains(_samsungMdc.Events, e => e.Type == EventType.Error && e.Info == "ToggleSubtitles is not supported");
    }
}
