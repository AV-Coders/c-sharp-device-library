using AVCoders.Core;
using AVCoders.Display;
using Microsoft.AspNetCore.SignalR;

namespace AVCoders.SignalR.Display.Tests;

public class DisplayUiSignalRTest
{
    private readonly TestDisplay _display;
    private readonly DisplayManager _manager;
    private readonly Mock<IDisplayHub> _groupClient = new();
    private readonly Mock<IHubClients<IDisplayHub>> _hubClients = new();
    private readonly Mock<IHubContext<DisplayHub, IDisplayHub>> _hubContext = new();
    private readonly DisplayUiSignalR _ui;

    public DisplayUiSignalRTest()
    {
        _display = new TestDisplay($"UiDisplay-{Guid.NewGuid()}");
        _manager = new DisplayManager(_display);
        _hubClients.Setup(c => c.Group(It.IsAny<string>())).Returns(_groupClient.Object);
        _hubContext.Setup(h => h.Clients).Returns(_hubClients.Object);

        _ui = new DisplayUiSignalR(_manager, _hubContext.Object);
        _groupClient.Invocations.Clear();
        _hubClients.Invocations.Clear();
    }

    [Fact]
    public async Task ConnectionJoinedBeforeRegistration_ReceivesTheSnapshotWhenTheManagerRegisters()
    {
        var display = new TestDisplay($"LateDisplay-{Guid.NewGuid()}");
        var manager = new DisplayManager(display);
        display.SetPowerStateForTest(PowerState.On);
        display.SetInputForTest(Input.Hdmi2);
        display.SetVolumeForTest(40);
        display.SetAudioMuteForTest(MuteState.On);
        var groupClient = new Mock<IDisplayHub>();
        _hubClients.Setup(c => c.Group(manager.Name)).Returns(groupClient.Object);
        var harness = DisplayHubTestHarness.CreateHub();
        await harness.Hub.JoinGroup(manager.Name);

        _ = new DisplayUiSignalR(manager, _hubContext.Object);

        harness.GroupsMock.Verify(g => g.AddToGroupAsync(
            It.IsAny<string>(), manager.Name, It.IsAny<CancellationToken>()), Times.Once);
        harness.CallerMock.VerifyNoOtherCalls();
        groupClient.Verify(c => c.OnPowerStateChanged(PowerState.On), Times.Once);
        groupClient.Verify(c => c.OnSupportedInputsChanged(
            It.Is<IReadOnlyList<Input>>(inputs => inputs.SequenceEqual(manager.SupportedInputs))), Times.Once);
        groupClient.Verify(c => c.OnInputChanged(Input.Hdmi2), Times.Once);
        groupClient.Verify(c => c.OnVolumeChanged(40), Times.Once);
        groupClient.Verify(c => c.OnAudioMuteChanged(MuteState.On), Times.Once);
        groupClient.VerifyNoOtherCalls();
    }

    public static TheoryData<string, Action<DisplayUiSignalR>, Func<TestDisplay, bool>> PowerCommands => new()
    {
        { "PowerOn", ui => ui.PowerOn(), display => display.DoPowerOnCallCount == 1 },
        { "PowerOff", ui => ui.PowerOff(), display => display.DoPowerOffCallCount == 1 },
    };

    [Theory]
    [MemberData(nameof(PowerCommands))]
    public void PowerCommand_ReachesTheDisplay(string command, Action<DisplayUiSignalR> send, Func<TestDisplay, bool> received)
    {
        send(_ui);

        Assert.True(received(_display), $"{command} did not reach the display");
    }

    [Fact]
    public void DisplayPowerStateChange_NotifiesHubGroup()
    {
        _display.SetPowerStateForTest(PowerState.On);

        _hubClients.Verify(c => c.Group(_manager.Name), Times.AtLeastOnce);
        _groupClient.Verify(c => c.OnPowerStateChanged(PowerState.On), Times.Once);
    }

    [Fact]
    public void DisplayInputChange_NotifiesHubGroup()
    {
        _display.SetInputForTest(Input.Hdmi2);

        _groupClient.Verify(c => c.OnInputChanged(Input.Hdmi2), Times.Once);
    }

    [Fact]
    public void DisplayVolumeChange_NotifiesHubGroup()
    {
        _display.SetVolumeForTest(33);

        _groupClient.Verify(c => c.OnVolumeChanged(33), Times.Once);
    }

    [Fact]
    public void DisplayAudioMuteChange_NotifiesHubGroup()
    {
        _display.SetAudioMuteForTest(MuteState.On);

        _groupClient.Verify(c => c.OnAudioMuteChanged(MuteState.On), Times.Once);
    }

    [Fact]
    public async Task Constructor_RegistersManagerWithHub()
    {
        var hub = DisplayHubTestHarness.CreateHub();
        await hub.JoinGroup(_manager.Name);

        hub.GroupsMock.Verify(g => g.AddToGroupAsync(
            It.IsAny<string>(), _manager.Name, It.IsAny<CancellationToken>()), Times.Once);
        hub.CallerMock.Verify(c => c.OnSupportedInputsChanged(_manager.SupportedInputs), Times.Once);
    }
}
