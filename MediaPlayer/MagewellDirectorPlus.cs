using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;
using AVCoders.Core;

namespace AVCoders.MediaPlayer;

public enum MagewellAudioState
{
    Unknown = -1,
    AlwaysOn = 0,
    AlwaysOff = 1,
    AudioFollowVideo = 2
}

public enum MagewellSwitchEffect
{
    Cut = 0,
    Fade = 1
}

public record MagewellScene(string Uuid, string Name);

public record MagewellStreamDestination(long Id, string Name, bool IsConfigured);

public class MagewellDirectorAudioChannel : VolumeControl
{
    private const int MinDb = -40;
    private const int MaxDb = 10;
    private const double PercentPerDb = 100.0 / (MaxDb - MinDb);

    internal const string SetStatePath = "/V1.0/volume/setState";
    internal const string SetVolumePath = "/V1.0/volume/setVolume";
    public readonly int AudioType;
    public event EventHandler<MagewellAudioState>? AudioStateChanged;

    private readonly RestComms _restClient;
    private MagewellAudioState _audioState = MagewellAudioState.Unknown;
    private MagewellAudioState _unmutedState = MagewellAudioState.Unknown;

    internal MagewellDirectorAudioChannel(string name, VolumeType type, int audioType, RestComms restClient)
        : base(name, type)
    {
        AudioType = audioType;
        _restClient = restClient;
    }

    public bool SupportsFollowVideo { get; private set; }

    public MagewellAudioState AudioState
    {
        get => _audioState;
        private set
        {
            if (_audioState == value)
                return;
            _audioState = value;
            if (value != MagewellAudioState.AlwaysOff)
                _unmutedState = value;
            MuteState = value == MagewellAudioState.AlwaysOff ? MuteState.On : MuteState.Off;
            AddEvent(EventType.Volume, $"Audio state: {value}");
            AudioStateChanged?.Invoke(this, value);
        }
    }

    public override void SetLevel(int percentage) =>
        SendLevel(MinDb + (int)Math.Round(percentage / PercentPerDb, MidpointRounding.AwayFromZero));

    public override void LevelUp(int amount) =>
        SendLevel(MinDb + (int)Math.Ceiling((Volume + amount) / PercentPerDb));

    public override void LevelDown(int amount) =>
        SendLevel(MinDb + (int)Math.Floor((Volume - amount) / PercentPerDb));

    public override void SetAudioMute(MuteState state) =>
        SetAudioState(state == MuteState.On ? MagewellAudioState.AlwaysOff : UnmutedState());

    public override void ToggleAudioMute() =>
        SetAudioMute(MuteState == MuteState.On ? MuteState.Off : MuteState.On);

    public void SetAudioState(MagewellAudioState state)
    {
        _ = _restClient.Get(new Uri($"{SetStatePath}?type={AudioType}&state={(int)state}", UriKind.Relative));
        AudioState = state;
    }

    internal void Update(int levelDb, MagewellAudioState state, bool supportsFollowVideo)
    {
        SupportsFollowVideo = supportsFollowVideo;
        Volume = PercentFromDb(levelDb);
        AudioState = state;
    }

    private MagewellAudioState UnmutedState() => _unmutedState switch
    {
        MagewellAudioState.Unknown when SupportsFollowVideo => MagewellAudioState.AudioFollowVideo,
        MagewellAudioState.Unknown => MagewellAudioState.AlwaysOn,
        _ => _unmutedState
    };

    private void SendLevel(int levelDb)
    {
        var clampedDb = Math.Clamp(levelDb, MinDb, MaxDb);
        _ = _restClient.Get(new Uri($"{SetVolumePath}?type={AudioType}&volume={clampedDb}", UriKind.Relative));
        Volume = PercentFromDb(clampedDb);
    }

    private static int PercentFromDb(int levelDb) => (int)Math.Round((levelDb - MinDb) * PercentPerDb);
}

public class MagewellDirectorPlus : Recorder
{
    public const ushort DefaultPort = 80;
    public const string SwitchSceneAction = "switch scene";
    public const string TakePreviewAction = "take preview";
    public const string QuickSwitchAction = "quick switch";
    public const string FadeToBlackAction = "fade to black";
    public const string FreezeAction = "freeze";
    public const string StreamAction = "stream";
    public const string StopAllStreamsAction = "stop all streams";
    public static readonly TimeSpan RecordingSpaceThreshold = TimeSpan.FromHours(1);

    private const string StateMachinePath = "/mwapi/statemachine";
    private const string DeviceInfoPath = "/mwapi/device/get-device-info";
    private const string SummaryPath = "/mwapi/device/get-summary-info";
    private const string MixerPath = "/V1.0/volume/getConfig";
    private const string SceneListPath = "/V1.0/scene/getSceneList";
    private const string StreamListPath = "/V1.0/stream/getStreamServersList";
    private const string SwitchScenePath = "/V1.0/scene/switchByUUID";
    private const string PreviewToProgramPath = "/V1.0/scene/previewToPGM";
    private const string QuickSwitchPath = "/V1.0/scene/setQuickSwitch";
    private const string FadeToBlackOnPath = "/V1.0/scene/toggleOnFTB";
    private const string FadeToBlackOffPath = "/V1.0/scene/toggleOffFTB";
    private const string FreezePath = "/V1.0/scene/freeze";
    private const string UnfreezePath = "/V1.0/scene/unfreeze";
    private const string StreamActionPath = "/V1.0/stream/actionById";
    private const string StopAllStreamsPath = "/V1.0/stream/stopAll";
    private const string RecordStartPath = "/V1.0/record/start";
    private const string RecordStopPath = "/V1.0/record/stop";
    private const string StreamIdParameter = "id";
    private const string AudioTypeParameter = "type";
    private const string JsonContentType = "application/json";
    private const string EmptyRequest = "{}";
    private const int GetterSuccess = 0;
    private const int QuickSwitchOnMode = 0;
    private const int PollFailuresBeforeIssue = 3;
    private const int RecordingStatePollsBeforeIssue = 5;
    private const double MegabytesPerGigabyte = 1000;

    private const int ProgramAudioType = 0x0003;
    private const int MonitorAudioType = 0x0001;
    private const int Mic1AudioType = 0x0200;
    private const int Mic2AudioType = 0x0202;
    private const int Hdmi1AudioType = 0x0700;
    private const int Hdmi2AudioType = 0x0800;
    private const int Hdmi3AudioType = 0x0802;
    private const int Hdmi4AudioType = 0x0803;
    private const int BgmAudioType = 0x0603;

    private const string PollIssueKey = "unanswered-poll";
    private const string RecordingStateIssueKey = "recording-state";
    private const string RecordingErrorIssueKey = "recording-error";
    private const string RecordingSpaceIssueKey = "recording-space";
    private const string StreamingErrorIssueKey = "streaming-error";
    private const string TemperatureIssueKey = "temperature";
    private const string FanIssueKey = "fan";
    private const string CpuIssueKey = "cpu";
    private const string GpuIssueKey = "gpu";
    private const string MemoryIssueKey = "memory";
    private const string FileDescriptorIssueKey = "file-descriptors";
    private const string FirmwareUpdateIssueKey = "firmware-update";
    private const string MemoryNode = "memInfo";
    private const string FileDescriptorsNode = "fd";
    private const string BatteryNode = "battery";

    private static readonly TimeSpan StatePollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MixerPollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DevicePollInterval = TimeSpan.FromSeconds(30);
    private static readonly Uri StateMachineUri = new(StateMachinePath, UriKind.Relative);
    private static readonly Uri DeviceInfoUri = new(DeviceInfoPath, UriKind.Relative);
    private static readonly Uri SummaryUri = new(SummaryPath, UriKind.Relative);
    private static readonly Uri MixerUri = new(MixerPath, UriKind.Relative);
    private static readonly Uri SceneListUri = new(SceneListPath, UriKind.Relative);
    private static readonly Uri StreamListUri = new(StreamListPath, UriKind.Relative);
    private static readonly Dictionary<string, string> CommandActions = new()
    {
        { RecordStartPath, RecordAction },
        { RecordStopPath, StopAction },
        { SwitchScenePath, SwitchSceneAction },
        { PreviewToProgramPath, TakePreviewAction },
        { QuickSwitchPath, QuickSwitchAction },
        { FadeToBlackOnPath, FadeToBlackAction },
        { FadeToBlackOffPath, FadeToBlackAction },
        { FreezePath, FreezeAction },
        { UnfreezePath, FreezeAction },
        { StreamActionPath, StreamAction },
        { StopAllStreamsPath, StopAllStreamsAction },
        { MagewellDirectorAudioChannel.SetVolumePath, VolumeAction },
        { MagewellDirectorAudioChannel.SetStatePath, MuteAction }
    };

    public readonly MagewellDirectorAudioChannel ProgramAudio;
    public readonly MagewellDirectorAudioChannel MonitorAudio;
    public readonly MagewellDirectorAudioChannel Mic1Audio;
    public readonly MagewellDirectorAudioChannel Mic2Audio;
    public readonly MagewellDirectorAudioChannel Hdmi1Audio;
    public readonly MagewellDirectorAudioChannel Hdmi2Audio;
    public readonly MagewellDirectorAudioChannel Hdmi3Audio;
    public readonly MagewellDirectorAudioChannel Hdmi4Audio;
    public readonly MagewellDirectorAudioChannel BgmAudio;
    public readonly IReadOnlyList<MagewellDirectorAudioChannel> AudioChannels;

    public event EventHandler<IReadOnlyList<MagewellScene>>? ScenesChanged;
    public event EventHandler<string>? ProgramSceneChanged;
    public event EventHandler<string>? PreviewSceneChanged;
    public event EventHandler<PowerState>? QuickSwitchStateChanged;
    public event EventHandler<PowerState>? FadeToBlackStateChanged;
    public event EventHandler<PowerState>? FreezeStateChanged;
    public event EventHandler<IReadOnlyList<MagewellStreamDestination>>? StreamDestinationsChanged;
    public event EventHandler<PowerState>? StreamingStateChanged;
    public event EventHandler<TimeSpan>? RecordingTimeChanged;
    public event EventHandler<TimeSpan>? RecordingTimeRemainingChanged;

    private readonly RestComms _restClient;
    private IReadOnlyList<MagewellScene> _scenes = [];
    private string _programSceneUuid = string.Empty;
    private string _previewSceneUuid = string.Empty;
    private PowerState _quickSwitchState = PowerState.Unknown;
    private PowerState _fadeToBlackState = PowerState.Unknown;
    private PowerState _freezeState = PowerState.Unknown;
    private IReadOnlyList<MagewellStreamDestination> _streamDestinations = [];
    private PowerState _streamingState = PowerState.Unknown;
    private TimeSpan _recordingTime = TimeSpan.Zero;
    private TimeSpan _recordingTimeRemaining = TimeSpan.Zero;

    public MagewellDirectorPlus(string name, RestComms restClient) : base(name, restClient)
    {
        _restClient = restClient;

        ProgramAudio = new MagewellDirectorAudioChannel("Program", VolumeType.Speaker, ProgramAudioType, restClient);
        MonitorAudio = new MagewellDirectorAudioChannel("Monitor", VolumeType.Speaker, MonitorAudioType, restClient);
        Mic1Audio = new MagewellDirectorAudioChannel("Mic 1", VolumeType.Microphone, Mic1AudioType, restClient);
        Mic2Audio = new MagewellDirectorAudioChannel("Mic 2", VolumeType.Microphone, Mic2AudioType, restClient);
        Hdmi1Audio = new MagewellDirectorAudioChannel("HDMI 1", VolumeType.LineIn, Hdmi1AudioType, restClient);
        Hdmi2Audio = new MagewellDirectorAudioChannel("HDMI 2", VolumeType.LineIn, Hdmi2AudioType, restClient);
        Hdmi3Audio = new MagewellDirectorAudioChannel("HDMI 3", VolumeType.LineIn, Hdmi3AudioType, restClient);
        Hdmi4Audio = new MagewellDirectorAudioChannel("HDMI 4", VolumeType.LineIn, Hdmi4AudioType, restClient);
        BgmAudio = new MagewellDirectorAudioChannel("BGM", VolumeType.LineIn, BgmAudioType, restClient);
        AudioChannels = [ProgramAudio, MonitorAudio, Mic1Audio, Mic2Audio, Hdmi1Audio, Hdmi2Audio, Hdmi3Audio, Hdmi4Audio, BgmAudio];

        _restClient.HttpResponseHandlers += HandleResponse;
        _restClient.ConnectionStateHandlers += HandleConnectionState;

        var stateWorker = new ThreadWorker(PollState, StatePollInterval);
        var mixerWorker = new ThreadWorker(PollMixer, MixerPollInterval);
        var deviceWorker = new ThreadWorker(PollDevice, DevicePollInterval);
        _ = stateWorker.Restart();
        _ = mixerWorker.Restart();
        _ = deviceWorker.Restart();
    }

    public IReadOnlyList<MagewellScene> Scenes
    {
        get => _scenes;
        private set
        {
            if (_scenes.SequenceEqual(value))
                return;
            _scenes = value;
            ScenesChanged?.Invoke(this, value);
        }
    }

    public string ProgramSceneUuid
    {
        get => _programSceneUuid;
        private set
        {
            if (_programSceneUuid == value)
                return;
            _programSceneUuid = value;
            AddEvent(EventType.Input, $"Program: {value}");
            ProgramSceneChanged?.Invoke(this, value);
        }
    }

    public string PreviewSceneUuid
    {
        get => _previewSceneUuid;
        private set
        {
            if (_previewSceneUuid == value)
                return;
            _previewSceneUuid = value;
            AddEvent(EventType.Input, $"Preview: {value}");
            PreviewSceneChanged?.Invoke(this, value);
        }
    }

    public PowerState QuickSwitchState
    {
        get => _quickSwitchState;
        private set
        {
            if (_quickSwitchState == value)
                return;
            _quickSwitchState = value;
            AddEvent(EventType.Other, $"Quick switch: {value}");
            QuickSwitchStateChanged?.Invoke(this, value);
        }
    }

    public PowerState FadeToBlackState
    {
        get => _fadeToBlackState;
        private set
        {
            if (_fadeToBlackState == value)
                return;
            _fadeToBlackState = value;
            AddEvent(EventType.VideoMute, $"Fade to black: {value}");
            FadeToBlackStateChanged?.Invoke(this, value);
        }
    }

    public PowerState FreezeState
    {
        get => _freezeState;
        private set
        {
            if (_freezeState == value)
                return;
            _freezeState = value;
            AddEvent(EventType.VideoMute, $"Freeze: {value}");
            FreezeStateChanged?.Invoke(this, value);
        }
    }

    public IReadOnlyList<MagewellStreamDestination> StreamDestinations
    {
        get => _streamDestinations;
        private set
        {
            if (_streamDestinations.SequenceEqual(value))
                return;
            _streamDestinations = value;
            StreamDestinationsChanged?.Invoke(this, value);
        }
    }

    public PowerState StreamingState
    {
        get => _streamingState;
        private set
        {
            if (_streamingState == value)
                return;
            _streamingState = value;
            AddEvent(EventType.Transport, $"Streaming: {value}");
            StreamingStateChanged?.Invoke(this, value);
        }
    }

    public TimeSpan RecordingTime
    {
        get => _recordingTime;
        private set
        {
            if (_recordingTime == value)
                return;
            _recordingTime = value;
            RecordingTimeChanged?.Invoke(this, value);
        }
    }

    public TimeSpan RecordingTimeRemaining
    {
        get => _recordingTimeRemaining;
        private set
        {
            if (_recordingTimeRemaining == value)
                return;
            _recordingTimeRemaining = value;
            RecordingTimeRemainingChanged?.Invoke(this, value);
        }
    }

    public void SwitchScene(string sceneUuid, MagewellSwitchEffect effect) =>
        SendCommand($"{SwitchScenePath}?uuid={Uri.EscapeDataString(sceneUuid)}&switchEffect={(int)effect}");

    public void TakePreview(MagewellSwitchEffect effect) =>
        SendCommand($"{PreviewToProgramPath}?switchEffect={(int)effect}");

    public void SetQuickSwitch(bool on) =>
        SendCommand($"{QuickSwitchPath}?state={(on ? "On" : "Off")}");

    public void SetFadeToBlack(bool on) =>
        SendCommand(on ? FadeToBlackOnPath : FadeToBlackOffPath);

    public void SetFreeze(bool on) =>
        SendCommand(on ? FreezePath : UnfreezePath);

    public void StartStream(long destinationId) =>
        SendCommand($"{StreamActionPath}?{StreamIdParameter}={destinationId}&start=true");

    public void StopStream(long destinationId) =>
        SendCommand($"{StreamActionPath}?{StreamIdParameter}={destinationId}&start=false");

    public void StopAllStreams() => SendCommand(StopAllStreamsPath);

    public override void PowerOn() { }

    public override void PowerOff() { }

    public override void AddMarker()
    {
        using (PushProperties("AddMarker"))
            LogWarning("The Director Plus can't add a marker");
    }

    protected override void DoRecord() => SendCommand(RecordStartPath);

    protected override void DoStop() => SendCommand(RecordStopPath);

    protected override void DoPause()
    {
        using (PushProperties("DoPause"))
            LogWarning("The Director Plus can't pause a recording");
        if (DesiredTransportState == TransportState.RecordingPaused)
            DesiredTransportState = TransportState.Recording;
    }

    private void SendCommand(string pathAndQuery) => _ = _restClient.Get(new Uri(pathAndQuery, UriKind.Relative));

    private Task PollState(CancellationToken token)
    {
        PollSent();
        return _restClient.Post(StateMachineUri, $"{{\"client\":\"{InstanceUid}\"}}", JsonContentType);
    }

    private Task PollMixer(CancellationToken token) => _restClient.Get(MixerUri);

    private async Task PollDevice(CancellationToken token)
    {
        await _restClient.Post(DeviceInfoUri, EmptyRequest, JsonContentType);
        await _restClient.Post(SummaryUri, EmptyRequest, JsonContentType);
    }

    private void HandleConnectionState(ConnectionState state)
    {
        using (PushProperties("HandleConnectionState"))
        {
            switch (state)
            {
                case ConnectionState.Connected:
                    _ = _restClient.Get(SceneListUri);
                    _ = _restClient.Get(StreamListUri);
                    break;
            }
        }
    }

    private void HandleResponse(HttpResponseMessage response)
    {
        using (PushProperties("HandleResponse"))
        {
            var path = response.RequestMessage!.RequestUri!.AbsolutePath;
            try
            {
                switch (path)
                {
                    case StateMachinePath:
                        HandleStateMachine(response);
                        break;
                    case MixerPath:
                        HandleMixer(response);
                        break;
                    case SceneListPath:
                        HandleSceneList(response);
                        break;
                    case StreamListPath:
                        HandleStreamList(response);
                        break;
                    case DeviceInfoPath:
                        HandleDeviceInfo(response);
                        break;
                    case SummaryPath:
                        HandleSummary(response);
                        break;
                    default:
                        HandleCommandReply(response);
                        break;
                }
            }
            catch (Exception e)
            {
                LogException(e, $"The reply to {path} could not be handled");
            }
        }
    }

    private JsonNode? ReadReply(HttpResponseMessage response)
    {
        var reply = ParseJson(response.Content.ReadAsStringAsync().Result);
        if (response.IsSuccessStatusCode && reply?["status"]?.GetValue<int>() == GetterSuccess)
            return reply;
        var reason = reply?["message"]?.GetValue<string>() ?? "no JSON status";
        RaiseMomentaryIssue(
            $"The {response.RequestMessage!.RequestUri!.AbsolutePath} poll failed: HTTP {(int)response.StatusCode}, {reason}",
            PollIssueKey, escalateAfter: PollFailuresBeforeIssue);
        return null;
    }

    private static JsonNode? ParseJson(string body)
    {
        try
        {
            return JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void HandleCommandReply(HttpResponseMessage response)
    {
        var command = CommandFor(response.RequestMessage!.RequestUri!);
        if (response.IsSuccessStatusCode)
            ReportCommandAccepted(command);
        else
            ReportCommandRejected(Trigger.Id, command, $"HTTP {(int)response.StatusCode}");
    }

    private ControlCommand CommandFor(Uri request)
    {
        var action = CommandActions[request.AbsolutePath];
        var query = HttpUtility.ParseQueryString(request.Query);
        return action switch
        {
            StreamAction => new ControlCommand(action, query[StreamIdParameter]!),
            VolumeAction or MuteAction => new ControlCommand(action, AudioChannelName(query[AudioTypeParameter])),
            _ => new ControlCommand(action)
        };
    }

    private string AudioChannelName(string? audioType) =>
        AudioChannels.First(channel => channel.AudioType.ToString(CultureInfo.InvariantCulture) == audioType).Name;

    private void HandleStateMachine(HttpResponseMessage response)
    {
        var reply = ReadReply(response);
        if (reply == null)
        {
            ReportCommunicationError($"Unreadable state reply: HTTP {(int)response.StatusCode}");
            return;
        }

        ResolveIssue(PollIssueKey);
        CommunicationState = CommunicationState.Okay;
        ProgramSceneUuid = reply["lastProgramSceneId"]!.GetValue<string>();
        PreviewSceneUuid = reply["lastPreviewSceneId"]!.GetValue<string>();
        QuickSwitchState = OnOff(reply["switchMode"]!.GetValue<int>() == QuickSwitchOnMode);
        FadeToBlackState = OnOff(reply["ftbEnable"]!.GetValue<bool>());
        FreezeState = OnOff(reply["isSceneFreezed"]!.GetValue<bool>());
        StreamingState = OnOff(reply["streamingStatus"]!.AsArray().Count > 0);
        HandleRecordStatus(reply["recordStatus"]!);
        ReportRecordingState();

        var recordError = reply["recordError"]!.AsArray();
        SetIssue(RecordingErrorIssueKey, recordError.Count > 0,
            $"The recorder reported {recordError.ToJsonString()}", IssueSeverity.Critical);
        var streamingError = reply["streamingError"]!.AsArray();
        SetIssue(StreamingErrorIssueKey, streamingError.Count > 0,
            $"Streaming reported {streamingError.ToJsonString()}", IssueSeverity.Major);
        SetIssue(FirmwareUpdateIssueKey, reply["firmwareUpdating"]!.GetValue<bool>(),
            "A firmware update is in progress", IssueSeverity.Minor);

        if (reply["sceneListChanged"]!.GetValue<bool>() || reply["currentShowChanged"]!.GetValue<bool>())
            _ = _restClient.Get(SceneListUri);
        if (reply["streamServersChanged"]!.GetValue<bool>())
            _ = _restClient.Get(StreamListUri);
    }

    private void HandleRecordStatus(JsonNode recordStatus)
    {
        var recording = recordStatus["recording"]!.GetValue<bool>();
        var wasRecording = TransportState == TransportState.Recording;
        TransportState = recording ? TransportState.Recording : TransportState.Stopped;
        RecordingTime = recording ? TimeSpan.FromSeconds(recordStatus["timeRecording"]!.GetValue<int>()) : TimeSpan.Zero;
        if (recording)
            TimestampHandlers?.Invoke(FormatTimestamp(RecordingTime));
        else if (wasRecording)
            TimestampHandlers?.Invoke(string.Empty);

        var enabledTimeRemaining = recordStatus["record"]!.AsArray()
            .Where(recorder => recorder!["enable"]!.GetValue<bool>())
            .Select(recorder => recorder!["timeRemaining"]!.GetValue<int>())
            .ToList();
        RecordingTimeRemaining = TimeSpan.FromSeconds(enabledTimeRemaining.DefaultIfEmpty(0).Min());
        SetIssue(RecordingSpaceIssueKey,
            enabledTimeRemaining.Count > 0 && RecordingTimeRemaining < RecordingSpaceThreshold,
            $"Less than {RecordingSpaceThreshold.TotalMinutes} minutes of recording time remain", IssueSeverity.Major);
    }

    private void ReportRecordingState()
    {
        if (DesiredTransportState == TransportState.Unknown || DesiredTransportState == TransportState)
        {
            ResolveIssue(RecordingStateIssueKey);
            return;
        }
        RaiseMomentaryIssue($"Recording is {TransportState}, should be {DesiredTransportState}",
            RecordingStateIssueKey, escalateAfter: RecordingStatePollsBeforeIssue);
    }

    private void HandleMixer(HttpResponseMessage response)
    {
        var reply = ReadReply(response);
        if (reply == null)
            return;

        foreach (var audio in reply["audioList"]!.AsArray())
        {
            var info = audio!["audioInfo"]!;
            var type = info["type"]!.GetValue<int>();
            var channel = AudioChannels.FirstOrDefault(candidate => candidate.AudioType == type);
            if (channel == null)
                continue;
            var levelDb = info["volume"]!.GetValue<int>();
            var muted = info["muted"]!.GetValue<int>();
            var state = (MagewellAudioState)muted;
            if (!Enum.IsDefined(state))
            {
                LogWarning("Unknown audio state {Muted} for {Channel}, keeping {AudioState}", muted, channel.Name,
                    channel.AudioState);
                state = channel.AudioState;
            }
            channel.Update(levelDb, state, info["supportAFV"]!.GetValue<bool>());
        }
    }

    private void HandleSceneList(HttpResponseMessage response)
    {
        var reply = ReadReply(response);
        if (reply == null)
            return;

        Scenes = reply["sceneList"]!.AsArray()
            .Select(scene => new MagewellScene(scene!["uuid"]!.GetValue<string>(), scene["name"]!.GetValue<string>()))
            .ToList();
    }

    private void HandleStreamList(HttpResponseMessage response)
    {
        var reply = ReadReply(response);
        if (reply == null)
            return;

        StreamDestinations = reply["serverList"]!.AsArray()
            .Select(server => new MagewellStreamDestination(server!["id"]!.GetValue<long>(),
                server["name"]!.GetValue<string>(), server["isConfigured"]!.GetValue<bool>()))
            .ToList();
    }

    private void HandleDeviceInfo(HttpResponseMessage response)
    {
        var reply = ReadReply(response);
        if (reply == null)
            return;

        SetDetail("Model", reply["productName"]!.GetValue<string>());
        SetDetail("Device name", reply["deviceName"]!.GetValue<string>());
        SetDetail("Serial", reply["serialNumber"]!.GetValue<string>());
        SetDetail("Software", reply["appVersion"]!.GetValue<string>());
        SetDetail("Firmware", reply["firmwareVersion"]!.GetValue<string>());
        SetDetail("Hardware", reply["hardwareVersion"]!.GetValue<string>());
        SetDetail("Time zone", TimeZoneText(reply["timeZone"]!.GetValue<string>(), reply["timeZoneOffset"]!.GetValue<long>()));
    }

    private void HandleSummary(HttpResponseMessage response)
    {
        var reply = ReadReply(response);
        if (reply == null)
            return;

        var temperatureWarning = reply["coreTempWarning"]!.GetValue<bool>();
        var fanWarning = reply["fanSpeedWarning"]!.GetValue<bool>();
        var storageFree = reply["storageFreeSize"]!.GetValue<double>() / MegabytesPerGigabyte;
        var storageSize = reply["storageSize"]!.GetValue<double>() / MegabytesPerGigabyte;
        var cpuWarning = reply["cpuWarning"]!.GetValue<bool>();
        var gpuWarning = reply["gpuWarning"]!.GetValue<bool>();

        SetDetail("Temperature", $"{reply["coreTemp"]!.GetValue<string>()} °C", Tone(temperatureWarning));
        SetDetail("Fan", reply["fanSpeed"]!.GetValue<string>(), Tone(fanWarning));
        SetDetail("Storage free", string.Create(CultureInfo.InvariantCulture, $"{storageFree:0.0} GB of {storageSize:0} GB"));
        SetDetail("Power draw", reply["powerConsumption"]!.GetValue<string>());
        SetDetail("Uptime", UptimeText(TimeSpan.FromSeconds(reply["upTime"]!.GetValue<long>())));
        SetDetail("CPU", $"{reply["cpu"]!.ToJsonString()} %", Tone(cpuWarning));
        SetDetail("GPU", $"{reply["gpuUsage"]!.ToJsonString()} %", Tone(gpuWarning));

        SetIssue(TemperatureIssueKey, temperatureWarning, "Core temperature warning", IssueSeverity.Major);
        SetIssue(FanIssueKey, fanWarning, "Fan speed warning", IssueSeverity.Major);
        SetIssue(CpuIssueKey, cpuWarning, "CPU load warning", IssueSeverity.Minor);
        SetIssue(GpuIssueKey, gpuWarning, "GPU load warning", IssueSeverity.Minor);

        ShowMemory(reply[MemoryNode]);
        ShowFileDescriptors(reply[FileDescriptorsNode]);
        ShowBattery(reply[BatteryNode]);
    }

    private void ShowMemory(JsonNode? memory)
    {
        if (memory == null)
        {
            ShowNotInTheSummary("Memory available", MemoryNode);
            ResolveIssue(MemoryIssueKey);
            return;
        }
        var warning = memory["warning"]!.GetValue<bool>();
        SetDetail("Memory available", $"{memory["avail"]!.ToJsonString()} KB of {memory["total"]!.ToJsonString()} KB", Tone(warning));
        SetIssue(MemoryIssueKey, warning, "Memory warning", IssueSeverity.Minor);
    }

    private void ShowFileDescriptors(JsonNode? fileDescriptors)
    {
        if (fileDescriptors == null)
        {
            ShowNotInTheSummary("File descriptors", FileDescriptorsNode);
            ResolveIssue(FileDescriptorIssueKey);
            return;
        }
        var warning = fileDescriptors["warning"]!.GetValue<bool>();
        SetDetail("File descriptors", $"{fileDescriptors["inUse"]!.ToJsonString()} of {fileDescriptors["total"]!.ToJsonString()} in use", Tone(warning));
        SetIssue(FileDescriptorIssueKey, warning, "File descriptor warning", IssueSeverity.Minor);
    }

    private void ShowBattery(JsonNode? battery)
    {
        if (battery == null)
        {
            ShowNotInTheSummary("Battery", BatteryNode);
            return;
        }
        SetDetail("Battery", BatteryText(battery));
    }

    private void ShowNotInTheSummary(string label, string node) =>
        SetDetail(label, $"Not supported: no \"{node}\" in the summary", DetailTone.Normal);

    private static string UptimeText(TimeSpan uptime) =>
        string.Create(CultureInfo.InvariantCulture, $"{(int)uptime.TotalDays}d {uptime.Hours:00}:{uptime.Minutes:00}:{uptime.Seconds:00}");

    private static string TimeZoneText(string timeZone, long offsetMilliseconds)
    {
        var offset = TimeSpan.FromMilliseconds(offsetMilliseconds);
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        return $"{timeZone} (UTC{sign}{offset:hh\\:mm})";
    }

    private static string BatteryText(JsonNode battery) =>
        $"left {battery["leftBatteryLevel"]!.ToJsonString()}, right {battery["rightBatteryLevel"]!.ToJsonString()}, " +
        (battery["isCharging"]!.GetValue<bool>() ? "charging" : "not charging");

    private void SetIssue(string key, bool active, string message, IssueSeverity severity)
    {
        if (active)
            RaiseOngoingIssue(key, message, severity);
        else
            ResolveIssue(key);
    }

    private static DetailTone Tone(bool warning) => warning ? DetailTone.Warning : DetailTone.Normal;

    private static PowerState OnOff(bool on) => on ? PowerState.On : PowerState.Off;

    private static string FormatTimestamp(TimeSpan time) =>
        $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";
}
