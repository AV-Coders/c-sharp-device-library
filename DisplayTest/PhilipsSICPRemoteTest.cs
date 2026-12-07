using AVCoders.Core;
using AVCoders.Core.Tests;
using AVCoders.MediaPlayer;
using Moq;

namespace AVCoders.Display.Tests;

public class PhilipsSICPRemoteTest() : PhilipsPollBench(captureLogs: false)
{
    private static readonly byte[] ManualPowerOnKey = [0x07, 0x01, 0x00, 0xFE, 0xBE, 0x00, 0x46];
    private static readonly byte[] ManualOkKey = [0x07, 0x01, 0x00, 0xFE, 0x5C, 0x00, 0xA4];
    private static readonly byte[] ManualVolumeUpKey = [0x07, 0x01, 0x00, 0xFE, 0x10, 0x00, 0xE8];

    private async Task ReadTheSicpVersion(params byte[][] report)
    {
        _powerReply = ManualPowerOnReport;
        Answer(SicpVersionQuery, report);
        await UntilSent(ChannelQuery);
        _mockClient.Invocations.Clear();
    }

    private async Task ReadTheChannelNumber(params byte[][] report)
    {
        _powerReply = ManualPowerOnReport;
        Answer(ChannelQuery, report);
        await UntilSent(ChannelQuery);
        _mockClient.Invocations.Clear();
    }

    private static readonly RemoteButton[] ChannelButtons = [RemoteButton.ChannelUp, RemoteButton.ChannelDown];
    private static readonly byte[] ChannelStepUp = [0x06, 0x01, 0x00, 0xC3, 0x01, 0xC5];
    private static readonly byte[] ChannelStepDown = [0x06, 0x01, 0x00, 0xC3, 0x00, 0xC4];

    [Fact]
    public void SupportedButtons_BeforeTheSicpVersionAndChannelNumberAreRead_AreNone()
    {
        Assert.Empty(_display.SupportedButtons);
    }

    [Fact]
    public async Task SupportedButtons_AfterAChannelNumberIsRead_AreTheChannelButtons_AndTheTunerShowsYes()
    {
        await ReadTheChannelNumber(ManualChannelNumberReport);

        Assert.Equal(ChannelButtons, _display.SupportedButtons);
        Assert.Equal("Yes", Detail("Tuner"));
    }

    [Theory]
    [InlineData(RemoteButton.ChannelUp)]
    [InlineData(RemoteButton.ChannelDown)]
    public async Task SendIRCode_GivenAChannelButtonWithATuner_SendsTheChannelStep(RemoteButton button)
    {
        await ReadTheChannelNumber(ManualChannelNumberReport);

        _display.SendIRCode(button);

        _mockClient.Verify(x => x.Send(button == RemoteButton.ChannelUp ? ChannelStepUp : ChannelStepDown), Times.Once);
    }

    [Fact]
    public async Task ChannelFunctions_GivenTheChannelNumberReadIsNotAvailable_SendNothing_AndAddErrors()
    {
        await ReadTheChannelNumber(ManualNotAvailable);

        _display.ChannelUp();
        _display.ChannelDown();
        _display.SendIRCode(RemoteButton.ChannelUp);
        _display.SetChannel(99);

        _mockClient.Verify(x => x.Send(It.IsAny<byte[]>()), Times.Never);
        Assert.Empty(_display.SupportedButtons);
        string tuner = $"Not supported: {Convert.ToHexString(ManualNotAvailable)}";
        Assert.Equal(tuner, Detail("Tuner"));
        Assert.Equal(
        [
            $"ChannelUp needs a tuner, the display's tuner read is {tuner}", $"ChannelDown needs a tuner, the display's tuner read is {tuner}",
            $"ChannelUp needs a tuner, the display's tuner read is {tuner}", $"SetChannel needs a tuner, the display's tuner read is {tuner}"
        ], _display.Events.Where(e => e.Type == EventType.Error).Select(e => e.Info));
        Assert.Empty(_display.GetIssues());
    }

    [Fact]
    public void ChannelFunctions_BeforeTheChannelNumberIsRead_SendNothing()
    {
        _display.ChannelUp();
        _display.SetChannel(99);

        _mockClient.Verify(x => x.Send(It.IsAny<byte[]>()), Times.Never);
        Assert.Contains(_display.Events, e => e.Type == EventType.Error && e.Info == $"SetChannel needs a tuner, the display's tuner read is {DecidingReadNotReadYet}");
    }

    [Fact]
    public void SendIRCode_BeforeTheSicpVersionIsRead_SendsNothingAndAddsAnError()
    {
        _display.SendIRCode(RemoteButton.Enter);

        _mockClient.Verify(x => x.Send(It.IsAny<byte[]>()), Times.Never);
        Assert.Contains(_display.Events,
            e => e.Type == EventType.Error && e.Info == $"Remote keys need SICP 2.10 or later, the display's SICP version is {DecidingReadNotReadYet}");
    }

    [Fact]
    public async Task SupportedButtons_AfterSicpVersion2_10_AndAChannelNumber_AreTheRemoteControlSimulationKeysAndTheChannelButtons()
    {
        Answer(ChannelQuery, ManualChannelNumberReport);
        await ReadTheSicpVersion(Text(0xA2, "2.10"));

        var unsupported = new[]
        {
            RemoteButton.Subtitle, RemoteButton.Power, RemoteButton.Next, RemoteButton.Previous, RemoteButton.Guide, RemoteButton.Eject,
            RemoteButton.TopMenu, RemoteButton.PopupMenu
        };
        Assert.Equal(Enum.GetValues<RemoteButton>().Except(unsupported).OrderBy(b => b), _display.SupportedButtons.OrderBy(b => b));
    }

    [Theory]
    [InlineData(RemoteButton.PowerOn)]
    [InlineData(RemoteButton.Enter)]
    [InlineData(RemoteButton.VolumeUp)]
    public async Task SendIRCode_AfterSicpVersion2_10_SendsTheManualsExample(RemoteButton button)
    {
        await ReadTheSicpVersion(Text(0xA2, "2.10"));

        _display.SendIRCode(button);

        byte[] frame = button switch
        {
            RemoteButton.PowerOn => ManualPowerOnKey,
            RemoteButton.Enter => ManualOkKey,
            _ => ManualVolumeUpKey
        };
        _mockClient.Verify(x => x.Send(frame), Times.Once);
    }

    [Theory]
    [InlineData("V2.08")]
    [InlineData("2.09")]
    [InlineData("unknown")]
    public async Task SendIRCode_GivenAnOlderOrUnreadableSicpVersion_SendsNothing(string version)
    {
        await ReadTheSicpVersion(Text(0xA2, version));

        _display.SendIRCode(RemoteButton.Enter);

        Assert.Empty(_display.SupportedButtons);
        _mockClient.Verify(x => x.Send(It.Is<byte[]>(frame => frame[3] == 0xFE)), Times.Never);
    }

    [Fact]
    public async Task SupportedButtons_GivenASicpVersionWithTheLetterV_AreOffered()
    {
        await ReadTheSicpVersion(Text(0xA2, "V2.11"));

        Assert.Contains(RemoteButton.Enter, _display.SupportedButtons);
    }

    [Fact]
    public async Task SendIRCode_GivenTheSicpVersionReadIsNotAvailable_SendsNothingAndShowsNotSupported()
    {
        await ReadTheSicpVersion(ManualNotAvailable);

        _display.SendIRCode(RemoteButton.Enter);

        Assert.Empty(_display.SupportedButtons);
        Assert.Equal($"Not supported: {Convert.ToHexString(ManualNotAvailable)}", Detail("SICP Version"));
        Assert.Empty(_display.GetIssues());
    }

    [Fact]
    public async Task SupportedButtons_AfterTheDisplayReconnects_AreNone_AndTheDecidingReadsShowNotReadYet()
    {
        Answer(ChannelQuery, ManualChannelNumberReport);
        await ReadTheSicpVersion(Text(0xA2, "2.10"));
        Answer(SicpVersionQuery);
        Answer(ChannelQuery);

        _mockClient.Object.ConnectionStateHandlers!.Invoke(ConnectionState.Connected);

        Assert.Empty(_display.SupportedButtons);
        Assert.Equal(DecidingReadNotReadYet, Detail("SICP Version"));
        Assert.Equal(DecidingReadNotReadYet, Detail("Tuner"));
    }

    [Fact]
    public async Task DetailsUpdated_WhenTheSicpVersionIsReadAgainAfterAReconnect_SeesTheRemoteKeys()
    {
        Answer(ChannelQuery, ManualChannelNumberReport);
        await ReadTheSicpVersion(Text(0xA2, "2.10"));
        _mockClient.Object.ConnectionStateHandlers!.Invoke(ConnectionState.Connected);
        var seen = new List<bool>();
        _display.DetailsUpdated += () =>
        {
            if (Detail("SICP Version") != "2.10")
                return;
            lock (seen)
                seen.Add(_display.SupportedButtons.Contains(RemoteButton.Enter));
        };

        await Wait.UntilAsync(_time, PollStep, () => Detail("SICP Version") == "2.10", "The SICP version was not read again");

        lock (seen)
            Assert.True(seen[0]);
    }

    [Fact]
    public async Task SendIRCode_GivenAPowerKey_StopsForcingThePowerState()
    {
        await ReadTheSicpVersion(Text(0xA2, "2.10"));
        _display.PowerOn();

        _display.SendIRCode(RemoteButton.PowerOff);

        Assert.Equal(PowerState.Unknown, _display.DesiredPowerState);
    }

    [Fact]
    public async Task ChannelUpAndDown_WithATuner_SendTheManualsChannelSteps()
    {
        await ReadTheChannelNumber(ManualChannelNumberReport);

        _display.ChannelUp();
        _display.ChannelDown();

        _mockClient.Verify(x => x.Send(ChannelStepUp), Times.Once);
        _mockClient.Verify(x => x.Send(ChannelStepDown), Times.Once);
    }

    [Theory]
    [InlineData(99, new byte[] { 0x07, 0x01, 0x00, 0xC2, 0x00, 0x63, 0xA7 })]
    [InlineData(254, new byte[] { 0x07, 0x01, 0x00, 0xC2, 0x00, 0xFE, 0x3A })]
    [InlineData(1250, new byte[] { 0x07, 0x01, 0x00, 0xC2, 0x04, 0xE2, 0x22 })]
    public async Task SetChannel_WithATuner_SendsTheManualsExample(int channel, byte[] frame)
    {
        await ReadTheChannelNumber(ManualChannelNumberReport);

        _display.SetChannel(channel);

        _mockClient.Verify(x => x.Send(frame), Times.Once);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10000)]
    public async Task SetChannel_WithATunerOutsideTheRange_SendsNothingAndAddsAnError(int channel)
    {
        await ReadTheChannelNumber(ManualChannelNumberReport);

        _display.SetChannel(channel);

        _mockClient.Verify(x => x.Send(It.IsAny<byte[]>()), Times.Never);
        Assert.Contains(_display.Events, e => e.Type == EventType.Error && e.Info == $"Channel {channel} is outside 0-9999");
    }

    [Fact]
    public void ToggleSubtitles_SendsNothingAndAddsAnError()
    {
        _display.ToggleSubtitles();

        _mockClient.Verify(x => x.Send(It.IsAny<byte[]>()), Times.Never);
        Assert.Contains(_display.Events, e => e.Type == EventType.Error && e.Info == "ToggleSubtitles is not supported");
    }
}
