using AVCoders.Core;
using AVCoders.Core.Tests;
using Moq;

namespace AVCoders.Display.Tests;

public class DummyDisplay : Display
{
    private readonly CommunicationClient _client;
    public DummyDisplay(CommunicationClient client, List<Input> supportedInputs) 
        : base(supportedInputs, "dummy", Input.Hdmi1, client, CommandStringFormat.Unknown) { _client = client; }
    protected override Task DoPoll(CancellationToken token) => PollWorker.Stop();

    protected override void DoPowerOn() => _client.Send("Power On");
    protected override void DoPowerOff() => _client.Send("Power Off");
    protected override void DoSetInput(Input input) => _client.Send($"Input {input.ToString()}");
    protected override void DoSetVolume(int volume) => _client.Send($"Volume {volume}");
    protected override void DoSetAudioMute(MuteState state) => _client.Send($"Mute {state.ToString()}");
    protected override void HandleConnectionState(ConnectionState connectionState) { }

    public void PowerOffResponse()
    {
        PowerState = PowerState.Off;
        ProcessPowerResponse();
    }

    public void PowerOnResponse()
    {
        PowerState = PowerState.On;
        ProcessPowerResponse();
    }

    public void InputHdmi2Response()
    {
        Input = Input.Hdmi2;
        ProcessInputResponse();
    }

    public void InputHdmi1Response()
    {
        Input = Input.Hdmi1;
        ProcessInputResponse();
    }

    public void CommunicationErrorResponse() => CommunicationState = CommunicationState.Error;

    public void VideoMuteResponse(MuteState state) => VideoMute = state;
}

public class DisplayTest
{
    private readonly DummyDisplay _display;
    private readonly Mock<TcpClient> _mockClient = TestFactory.CreateTcpClient();

    public DisplayTest()
    {
        _display = new DummyDisplay(_mockClient.Object, [Input.Hdmi1]);
    }

    private class TestClient() : CommunicationClient("Test", "10.0.0.1", 4999, CommandStringFormat.Ascii)
    {
        public override void Send(string message) { }

        public override void Send(byte[] bytes) { }

        public void Drop() => ConnectionState = ConnectionState.Disconnected;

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
        var display = new DummyDisplay(client, [Input.Hdmi1]);
        display.CommunicationErrorResponse();

        client.Disconnect();

        Assert.Equal(CommunicationState.NotAttempted, display.CommunicationState);
        Assert.Empty(display.GetOngoingIssues());
    }

    [Fact]
    public void NewDisplay_IsNotAttempted_WithOneDriverStateEvent_AndNoIssues()
    {
        var display = new DummyDisplay(new TestClient(), [Input.Hdmi1]);

        Assert.Equal(CommunicationState.NotAttempted, display.CommunicationState);
        var driverState = Assert.Single(display.Events, e => e.Type == EventType.DriverState);
        Assert.Equal("NotAttempted", driverState.Info);
        Assert.Empty(display.GetIssues());
    }

    [Fact]
    public void RequestedDisconnect_LogsTheConnectionEvent_BeforeTheNotAttemptedEvent()
    {
        var client = new TestClient();
        var display = new DummyDisplay(client, [Input.Hdmi1]);
        display.CommunicationErrorResponse();

        client.Disconnect();

        var events = display.Events
            .Where(e => e.Type is EventType.Connection or EventType.DriverState)
            .Select(e => $"{e.Type} {e.Info}");
        Assert.Equal(["DriverState NotAttempted", "DriverState Error", "Connection Disconnected", "DriverState NotAttempted"], events);
    }

    [Fact]
    public void CommunicationError_RaisesACriticalCommunicationIssue()
    {
        _display.CommunicationErrorResponse();

        var issue = Assert.Single(_display.GetOngoingIssues(), i => i.Key == "communication");
        Assert.Equal(IssueSeverity.Critical, issue.Severity);
    }

    [Fact]
    public void SetVolumeAndMute_LogVolumeEventsOnTheDisplay()
    {
        _display.SetVolume(40);
        _display.SetAudioMute(MuteState.On);

        Assert.Equal(["40", "Mute: On"], _display.Events.Where(e => e.Type == EventType.Volume).Select(e => e.Info));
        Assert.Equal(
            _display.Audio.Events.Where(e => e.Type == EventType.Volume).Select(e => e.Info),
            _display.Events.Where(e => e.Type == EventType.Volume).Select(e => e.Info));
    }

    [Fact]
    public void DroppedConnection_LeavesTheCommunicationStateAlone()
    {
        var client = new TestClient();
        var display = new DummyDisplay(client, [Input.Hdmi1]);
        display.CommunicationErrorResponse();

        client.Drop();

        Assert.Equal(CommunicationState.Error, display.CommunicationState);
    }

    [Fact]
    public void ProcessPowerResponse_ForcesThePowerState()
    {
        _display.PowerOn();

        _display.PowerOffResponse();

        _mockClient.Verify(x => x.Send("Power On"), Times.Exactly(2));
    }

    [Fact]
    public void ProcessPowerResponse_ForcingPowerOn_KeepsTheDesiredInput()
    {
        var display = new DummyDisplay(_mockClient.Object, [Input.Hdmi1, Input.Hdmi2]);
        display.PowerOn();
        display.SetInput(Input.Hdmi2);

        display.PowerOffResponse();

        _mockClient.Verify(x => x.Send("Power On"), Times.Exactly(2));
        Assert.Equal(Input.Hdmi2, display.DesiredInput);
    }

    [Fact]
    public void ProcessInputResponse_ForcesTheInput()
    {
        _display.SetInput(Input.Hdmi1);
        
        _display.InputHdmi2Response();
        
        _mockClient.Verify(x => x.Send("Input Hdmi1"), Times.Exactly(2));
    }

    [Fact]
    public void ProcessPowerResponse_RaisesAnOngoingIssue_UntilThePowerStateRecovers()
    {
        _display.PowerOn();

        _display.PowerOffResponse();
        var issue = Assert.Single(_display.GetOngoingIssues(), i => i.Key == "power-state");
        Assert.Equal(IssueStatus.Ongoing, issue.Status);

        _display.PowerOnResponse();
        Assert.DoesNotContain(_display.GetOngoingIssues(), i => i.Key == "power-state");
        Assert.Contains(_display.GetIssues(), i => i.Key == "power-state" && i.Status == IssueStatus.Resolved);
    }

    [Fact]
    public void ProcessInputResponse_RaisesAnOngoingIssue_UntilTheInputRecovers()
    {
        var changedCount = 0;
        _display.IssuesChanged += (_, _) => changedCount++;
        _display.SetInput(Input.Hdmi1);

        _display.InputHdmi2Response();
        Assert.Contains(_display.GetOngoingIssues(), i => i.Key == "input");
        Assert.Equal(1, changedCount);

        _display.InputHdmi1Response();
        Assert.DoesNotContain(_display.GetOngoingIssues(), i => i.Key == "input");
        Assert.Equal(2, changedCount);
    }

    [Fact]
    public void SetInput_IgnoresMissingInputs()
    {
        _display.SetInput(Input.Hdmi2);

        _mockClient.Verify(x => x.Send(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void LevelUp_GivenANegativeAmount_StopsAtZero()
    {
        _display.SetVolume(10);

        _display.LevelUp(-50);

        Assert.Equal(0, _display.Volume);
        _mockClient.Verify(x => x.Send("Volume 0"), Times.Once);
    }

    [Fact]
    public void LevelDown_GivenANegativeAmount_StopsAt100()
    {
        _display.SetVolume(90);

        _display.LevelDown(-50);

        Assert.Equal(100, _display.Volume);
        _mockClient.Verify(x => x.Send("Volume 100"), Times.Once);
    }

    [Fact]
    public void SetAudioMute_GivenUnknown_SendsNothingAndKeepsTheMuteState()
    {
        _display.SetAudioMute(MuteState.On);

        _display.SetAudioMute(MuteState.Unknown);

        Assert.Equal(MuteState.On, _display.AudioMute);
        _mockClient.Verify(x => x.Send("Mute Unknown"), Times.Never);
        Assert.Contains(_display.Events, e => e.Type == EventType.Error && e.Info == "Audio mute needs to be On or Off, it's Unknown");
    }

    [Fact]
    public void VideoMute_CallsTheDelegateOncePerChange()
    {
        Mock<MuteStateHandler> videoMuteHandler = new Mock<MuteStateHandler>();
        _display.VideoMuteHandlers += videoMuteHandler.Object;

        _display.VideoMuteResponse(MuteState.On);
        _display.VideoMuteResponse(MuteState.On);

        videoMuteHandler.Verify(x => x.Invoke(MuteState.On), Times.Once);
        Assert.Equal(MuteState.On, _display.VideoMute);
        Assert.Contains(_display.Events, e => e.Type == EventType.VideoMute && e.Info == "On");
    }

    [Fact]
    public void Display_IsADeviceBase()
    {
        Assert.IsAssignableFrom<DeviceBase>(_display);
    }

    [Fact]
    public void Audio_IsNamedAfterTheDisplay()
    {
        Assert.Equal(_display.Name, _display.Audio.Name);
    }

    [Fact]
    public void Audio_IsASpeaker()
    {
        Assert.Equal(VolumeType.Speaker, _display.Audio.Type);
    }

    [Fact]
    public void AudioSetLevel_ReachesTheDriver()
    {
        _display.Audio.SetLevel(30);

        _mockClient.Verify(x => x.Send("Volume 30"), Times.Once);
    }

    [Fact]
    public void AudioSetAudioMute_ReachesTheDriver()
    {
        _display.Audio.SetAudioMute(MuteState.On);

        _mockClient.Verify(x => x.Send("Mute On"), Times.Once);
    }

    [Fact]
    public void Audio_AndTheDisplay_ReportTheSameState()
    {
        _display.SetVolume(25);
        _display.SetAudioMute(MuteState.On);

        Assert.Equal(25, _display.Audio.Volume);
        Assert.Equal(MuteState.On, _display.Audio.MuteState);

        _display.Audio.SetLevel(60);
        _display.Audio.SetAudioMute(MuteState.Off);

        Assert.Equal(60, _display.Volume);
        Assert.Equal(MuteState.Off, _display.AudioMute);
    }

    [Fact]
    public void AudioSaveLevel_AndRestoreLevel_RoundTrip()
    {
        _display.SetVolume(35);
        _display.SetAudioMute(MuteState.Off);
        _display.Audio.SaveLevel();
        _display.SetVolume(80);
        _display.SetAudioMute(MuteState.On);

        _display.Audio.RestoreLevel();

        Assert.Equal(35, _display.Volume);
        Assert.Equal(MuteState.Off, _display.AudioMute);
        _mockClient.Verify(x => x.Send("Volume 35"), Times.Exactly(2));
        _mockClient.Verify(x => x.Send("Mute Off"), Times.Exactly(2));
    }
}