using AVCoders.Core;
using AVCoders.Core.Tests;
using AVCoders.MediaPlayer;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace AVCoders.Display.Tests;

public class SonySerialControlRemoteTest
{
    private readonly FakeTimeProvider _time = new();
    private readonly Mock<SerialClient> _mockClient = TestFactory.CreateSerialClient();
    private readonly List<char[]> _sent = [];
    private readonly SonySerialControl _display;

    public SonySerialControlRemoteTest()
    {
        _mockClient.Setup(x => x.Send(It.IsAny<char[]>())).Callback<char[]>(frame =>
        {
            lock (_sent)
                _sent.Add(frame);
        });
        _display = new SonySerialControl(_mockClient.Object, "Test display", Input.Hdmi1, _time);
    }

    private static char[] Frame(params byte[] bytes) => bytes.Select(b => (char)b).ToArray();

    private static char[] Sircs(byte category, byte data, byte checksum) => Frame(0x8C, 0x00, 0x67, 0x03, category, data, checksum);

    private List<char[]> Sent()
    {
        lock (_sent)
            return _sent.ToList();
    }

    [Theory]
    [InlineData(RemoteButton.Enter, new byte[] { 0x8C, 0x00, 0x67, 0x03, 0x01, 0x65, 0x5C })]
    [InlineData(RemoteButton.Button1, new byte[] { 0x8C, 0x00, 0x67, 0x03, 0x01, 0x00, 0xF7 })]
    [InlineData(RemoteButton.Button9, new byte[] { 0x8C, 0x00, 0x67, 0x03, 0x01, 0x08, 0xFF })]
    [InlineData(RemoteButton.Button0, new byte[] { 0x8C, 0x00, 0x67, 0x03, 0x01, 0x09, 0x00 })]
    [InlineData(RemoteButton.Back, new byte[] { 0x8C, 0x00, 0x67, 0x03, 0x97, 0x23, 0xB0 })]
    [InlineData(RemoteButton.Menu, new byte[] { 0x8C, 0x00, 0x67, 0x03, 0x97, 0x36, 0xC3 })]
    [InlineData(RemoteButton.Home, new byte[] { 0x8C, 0x00, 0x67, 0x03, 0x01, 0x60, 0x57 })]
    [InlineData(RemoteButton.Display, new byte[] { 0x8C, 0x00, 0x67, 0x03, 0x01, 0x3A, 0x31 })]
    [InlineData(RemoteButton.Up, new byte[] { 0x8C, 0x00, 0x67, 0x03, 0x01, 0x74, 0x6B })]
    [InlineData(RemoteButton.Right, new byte[] { 0x8C, 0x00, 0x67, 0x03, 0x01, 0x33, 0x2A })]
    [InlineData(RemoteButton.VolumeUp, new byte[] { 0x8C, 0x00, 0x67, 0x03, 0x01, 0x12, 0x09 })]
    [InlineData(RemoteButton.Mute, new byte[] { 0x8C, 0x00, 0x67, 0x03, 0x01, 0x14, 0x0B })]
    [InlineData(RemoteButton.Power, new byte[] { 0x8C, 0x00, 0x67, 0x03, 0x01, 0x15, 0x0C })]
    public void SendIRCode_SendsTheSircsFrameFromTheCodeList(RemoteButton button, byte[] frame)
    {
        _display.SendIRCode(button);

        Assert.Equal([Frame(frame)], Sent());
    }

    [Fact]
    public void ToggleSubtitles_SendsTheCcKey_WithTheSummedChecksumRatherThanTheListsPrinted92()
    {
        _display.ToggleSubtitles();

        Assert.Equal([Sircs(0xA4, 0x10, 0xAA)], Sent());
    }

    [Fact]
    public void ChannelUpAndDown_SendTheChProgKeys()
    {
        _display.ChannelUp();
        _display.ChannelDown();

        Assert.Equal([Sircs(0x01, 0x10, 0x07), Sircs(0x01, 0x11, 0x08)], Sent());
    }

    [Fact]
    public async Task SetChannel_SendsEachDigitKey_250msApart()
    {
        _display.SetChannel(709);

        Assert.Equal([Sircs(0x01, 0x06, 0xFD)], Sent());
        await Wait.UntilAsync(_time, TimeSpan.FromMilliseconds(250), () => Sent().Count == 3, "Not every digit was sent");
        Assert.Equal([Sircs(0x01, 0x06, 0xFD), Sircs(0x01, 0x09, 0x00), Sircs(0x01, 0x08, 0xFF)], Sent());
    }

    [Fact]
    public void SetChannel_GivenANegativeChannel_SendsNothing_AndAddsAnErrorEvent()
    {
        _display.SetChannel(-1);

        Assert.Empty(Sent());
        Assert.Contains(_display.Events, e => e.Type == EventType.Error);
    }

    [Fact]
    public void SendIRCode_GivenAnUnsupportedButton_SendsNothing_AndAddsAnErrorEvent()
    {
        _display.SendIRCode(RemoteButton.Play);

        Assert.Empty(Sent());
        Assert.Contains(_display.Events, e => e.Type == EventType.Error && e.Info == "Unsupported button - Play");
        Assert.DoesNotContain(RemoteButton.Play, _display.SupportedButtons);
    }

    [Fact]
    public void SendIRCode_GivenPower_LeavesTheDesiredPowerStateUnknown()
    {
        _display.PowerOn();

        _display.SendIRCode(RemoteButton.Power);

        Assert.Equal(PowerState.Unknown, _display.DesiredPowerState);
    }
}
