using System.Text;
using AVCoders.Core;
using AVCoders.MediaPlayer;

namespace AVCoders.Display;

public class PhilipsSICP : Display, ISetTopBox
{
    public const ushort DefaultPort = 5000;
    public static readonly SerialSpec DefaultSpec = new (SerialBaud.Rate9600, SerialParity.None,
        SerialDataBits.DataBits8, SerialStopBits.Bits1, SerialProtocol.Rs232);

    private readonly byte _monitorId;
    private readonly byte _groupId;
    private readonly List<byte> _gather = [];
    private const int MinimumResponseLength = 6;
    private const int CommandIndex = 3;
    private const int DataIndex = 4;
    private const byte PollGroup = 0x00;
    private const byte CommunicationControl = 0x00;
    private const byte Acknowledged = 0x06;
    private const byte NotAcknowledged = 0x15;
    private const byte NotAvailable = 0x18;
    private const byte MiscellaneousGet = 0x0F;
    private const byte SerialCodeGet = 0x15;
    private const byte PowerStateGet = 0x19;
    private const byte KeypadLockGet = 0x1B;
    private const byte RemoteControlLockGet = 0x1D;
    private const byte TemperatureGet = 0x2F;
    private const byte VolumeGet = 0x45;
    private const byte MuteGet = 0x46;
    private const byte IpParameterGet = 0x82;
    private const byte WakeOnLanGet = 0x9C;
    private const byte ModelInfoGet = 0xA1;
    private const byte PlatformInfoGet = 0xA2;
    private const byte ColdStartPowerGet = 0xA4;
    private const byte CurrentSourceGet = 0xAD;
    private const byte ChannelNumberGet = 0xC1;
    private const byte ChannelSet = 0xC2;
    private const byte ChannelStep = 0xC3;
    private const byte AdvancedPowerManagementGet = 0xD1;
    private const byte RemoteControlSimulation = 0xFE;
    private const byte ModelNumberField = 0x00;
    private const byte FirmwareVersionField = 0x01;
    private const byte BuildDateField = 0x02;
    private const byte SicpVersionField = 0x00;
    private const byte PlatformLabelField = 0x01;
    private const byte PlatformVersionField = 0x02;
    private const byte OperatingHoursField = 0x02;
    private const byte IpAddressField = 0x01;
    private const byte MacAddressField = 0x06;
    private const byte StaticIp = 0x01;
    private const byte StepUp = 0x01;
    private const byte StepDown = 0x00;
    private const byte Reserved = 0x00;
    private const int MaxChannel = 9999;
    private const int IpParameterIndex = 6;
    private const int IpParameterValueIndex = 7;
    private const int IpParameterLength = 12;
    private const int IpAddressGroupLength = 3;
    private const int MacAddressGroupLength = 2;
    private const int OperatingHoursLength = 2;
    private const int SettingLength = 1;
    private const int ChannelNumberLength = 2;
    private static readonly Version RemoteControlSimulationVersion = new(2, 10);
    private const int PollsPerHealthRead = 5;
    private const int MaxIdentityReadsPerPoll = 5;
    private const int MaxMissedReplies = 3;
    private const string NotReadYet = "Not read yet: read while the display is off";
    private const string DecidingReadNotReadYet = "Not read yet";
    private const string TunerFitted = "Yes";
    private static readonly TimeSpan CommandSpacing = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ConnectedPollDelay = TimeSpan.FromSeconds(1);

    private static readonly PhilipsRead ModelNumberRead = new("model number", [ModelInfoGet, ModelNumberField], "model-read", "Model");
    private static readonly PhilipsRead FirmwareRead = new("firmware version", [ModelInfoGet, FirmwareVersionField], "firmware-read", "Firmware");
    private static readonly PhilipsRead BuildDateRead = new("build date", [ModelInfoGet, BuildDateField], "build-date-read", "Build Date");
    private static readonly PhilipsRead SerialRead = new("serial number", [SerialCodeGet], "serial-read", "Serial Number");
    private static readonly PhilipsRead TemperatureRead = new("temperature", [TemperatureGet], "temperature-read", "Temperature");
    private static readonly PhilipsRead SicpVersionRead = new("SICP version", [PlatformInfoGet, SicpVersionField], "sicp-version-read", "SICP Version");
    private static readonly PhilipsRead ChannelNumberRead = new("channel number", [ChannelNumberGet], "tuner-read", "Tuner");
    private static readonly PhilipsRead PlatformLabelRead = new("platform label", [PlatformInfoGet, PlatformLabelField], "platform-read", "Platform");
    private static readonly PhilipsRead PlatformVersionRead =
        new("platform version", [PlatformInfoGet, PlatformVersionField], "platform-version-read", "Platform Version");
    private static readonly PhilipsRead OperatingHoursRead =
        new("operating hours", [MiscellaneousGet, OperatingHoursField], "operating-hours-read", "Operating Hours");
    private static readonly PhilipsRead IpAddressRead = new("IP address", [IpParameterGet, IpAddressField], "ip-address-read", "IP Address");
    private static readonly PhilipsRead MacAddressRead = new("MAC address", [IpParameterGet, MacAddressField], "mac-address-read", "MAC Address");
    private static readonly PhilipsRead ColdStartPowerRead = new("power state at cold start", [ColdStartPowerGet], "cold-start-power-read",
        "Power At Cold Start", new Dictionary<byte, string> { { 0x00, "Power Off" }, { 0x01, "Forced On" }, { 0x02, "Last Status" } });
    private static readonly PhilipsRead AdvancedPowerManagementRead = new("advanced power management", [AdvancedPowerManagementGet],
        "advanced-power-management-read", "Advanced Power Management", new Dictionary<byte, string>
        {
            { 0x00, "Off" },
            { 0x01, "On" },
            { 0x02, "Mode 1 (TCP off / WOL on)" },
            { 0x03, "Mode 2 (TCP on / WOL off)" },
        });
    private static readonly PhilipsRead WakeOnLanRead = new("Wake on LAN", [WakeOnLanGet], "wake-on-lan-read", "Wake on LAN",
        new Dictionary<byte, string> { { 0x00, "Off" }, { 0x01, "On" } });
    private static readonly PhilipsRead RemoteControlLockRead = new("remote control lock", [RemoteControlLockGet], "remote-control-lock-read",
        "Remote Control Lock", new Dictionary<byte, string>
        {
            { 0x01, "Unlock all" },
            { 0x02, "Lock all" },
            { 0x03, "Lock all but Power" },
            { 0x04, "Lock all but Volume" },
            { 0x05, "Primary (Master)" },
            { 0x06, "Secondary (Daisy chain PD)" },
            { 0x07, "Lock all except Power & Volume" },
        });
    private static readonly PhilipsRead KeypadLockRead = new("keypad lock", [KeypadLockGet], "keypad-lock-read", "Keypad Lock",
        new Dictionary<byte, string>
        {
            { 0x01, "Unlock all" },
            { 0x02, "Lock all" },
            { 0x03, "Lock all but Power" },
            { 0x04, "Lock all but Volume" },
            { 0x07, "Lock all except Power & Volume" },
        });
    private static readonly PhilipsRead[] IdentityReads =
    [
        ModelNumberRead, FirmwareRead, BuildDateRead, SerialRead, SicpVersionRead, ChannelNumberRead, PlatformLabelRead, PlatformVersionRead,
        IpAddressRead, MacAddressRead, ColdStartPowerRead, AdvancedPowerManagementRead, WakeOnLanRead, RemoteControlLockRead, KeypadLockRead
    ];
    private static readonly PhilipsRead[] OffReads = [..IdentityReads, TemperatureRead, OperatingHoursRead];
    private static readonly PhilipsRead[] DecidingReads = [SicpVersionRead, ChannelNumberRead];
    // SICP V2.10 p.10-11: model and platform information reports don't say which field they answer
    private static readonly byte[] FieldlessReports = [ModelInfoGet, PlatformInfoGet];
    private static readonly RemoteButton[] ChannelButtons = [RemoteButton.ChannelUp, RemoteButton.ChannelDown];

    private static readonly Dictionary<RemoteButton, byte> RemoteButtonMap = new()
    {
        { RemoteButton.Button0, 0x00 },
        { RemoteButton.Button1, 0x01 },
        { RemoteButton.Button2, 0x02 },
        { RemoteButton.Button3, 0x03 },
        { RemoteButton.Button4, 0x04 },
        { RemoteButton.Button5, 0x05 },
        { RemoteButton.Button6, 0x06 },
        { RemoteButton.Button7, 0x07 },
        { RemoteButton.Button8, 0x08 },
        { RemoteButton.Button9, 0x09 },
        { RemoteButton.Back, 0x0A },
        { RemoteButton.Mute, 0x0D },
        { RemoteButton.Display, 0x0F },
        { RemoteButton.VolumeUp, 0x10 },
        { RemoteButton.VolumeDown, 0x11 },
        { RemoteButton.FastForward, 0x28 },
        { RemoteButton.Rewind, 0x2B },
        { RemoteButton.Play, 0x2C },
        { RemoteButton.Pause, 0x30 },
        { RemoteButton.Stop, 0x31 },
        { RemoteButton.Menu, 0x40 },
        { RemoteButton.Home, 0x54 },
        { RemoteButton.Up, 0x58 },
        { RemoteButton.Down, 0x59 },
        { RemoteButton.Left, 0x5A },
        { RemoteButton.Right, 0x5B },
        { RemoteButton.Enter, 0x5C },
        { RemoteButton.Red, 0x6D },
        { RemoteButton.Green, 0x6E },
        { RemoteButton.Yellow, 0x6F },
        { RemoteButton.Blue, 0x70 },
        { RemoteButton.PowerOn, 0xBE },
        { RemoteButton.PowerOff, 0xBF },
    };

    private readonly object _readsLock = new();
    private readonly object _sendLock = new();
    private readonly HashSet<PhilipsRead> _owedIdentity = [..IdentityReads];
    private readonly Dictionary<PhilipsRead, int> _missedReplies = new();
    private readonly SentCommandTracker<PhilipsCommand> _sent;
    private readonly ITimer _connectedPollStart;
    private bool _temperatureUnsupported;
    private bool _operatingHoursUnsupported;
    private volatile bool _remoteControlSimulation;
    private volatile bool _tuner;
    private int _polls;

    private static readonly Dictionary<Input, byte> InputMap = new Dictionary<Input, byte>
    {
        { Input.Hdmi1, 0x0d},
        { Input.Hdmi2, 0x06},
        { Input.Hdmi3, 0x0F},
        { Input.Hdmi4, 0x19},
    };

    public PhilipsSICP(CommunicationClient client, byte monitorId, byte groupId, string name, Input? defaultInput, int pollTime = 23) :
        this(client, monitorId, groupId, name, defaultInput, pollTime, null)
    {
    }

    internal PhilipsSICP(CommunicationClient client, byte monitorId, byte groupId, string name, Input? defaultInput, int pollTime, TimeProvider? timeProvider) : base(
        InputMap.Keys.ToList(), name, defaultInput, client, CommandStringFormat.Hex, pollTime, timeProvider)
    {
        CommunicationClient.ResponseByteHandlers += HandleResponse;
        _monitorId = monitorId;
        _groupId = groupId;
        _sent = new SentCommandTracker<PhilipsCommand>(CommandSpacing, TimeProvider);
        _connectedPollStart = TimeProvider.CreateTimer(_ => PollWorker.Restart(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        foreach (var read in OffReads)
            SetDetail(read.Label, DecidingReads.Contains(read) ? DecidingReadNotReadYet : NotReadYet);
        if (CommunicationClient.ConnectionState == ConnectionState.Connected)
            HandleConnectionState(ConnectionState.Connected);
    }

    protected override void RestartPolling() { }

    private void HandleResponse(byte[] response)
    {
        using (PushProperties())
        {
            _gather.AddRange(response);
            while (_gather.Count > 0)
            {
                if (_gather[0] < MinimumResponseLength)
                {
                    ReportCommunicationError($"Response too short {Convert.ToHexString(_gather.ToArray())}");
                    LogWarning("The response was too small: {Response}", Convert.ToHexString(_gather.ToArray()));
                    AddEvent(EventType.Error, "The response was too small");
                    _gather.Clear();
                    return;
                }

                if (_gather.Count < _gather[0])
                    return;

                byte[] frame = _gather.GetRange(0, _gather[0]).ToArray();
                _gather.RemoveRange(0, frame.Length);
                ProcessResponse(frame);
            }
        }
    }

    private void ProcessResponse(byte[] response)
    {
        if (GenerateChecksum(response[..^1]) != response[^1])
        {
            ReportCommunicationError($"Bad checksum in {Convert.ToHexString(response)}");
            LogWarning("The response checksum is wrong: {Response}", Convert.ToHexString(response));
            AddEvent(EventType.Error, "The response checksum is wrong");
            return;
        }

        if (response[1] != _monitorId)
        {
            LogDebug("Ignored reply for monitor {MonitorId}: {Response}", response[1], Convert.ToHexString(response));
            return;
        }

        byte code = response[CommandIndex];
        if (code == CommunicationControl)
        {
            ProcessCommunicationControl(response);
            return;
        }

        CommunicationState = CommunicationState.Okay;
        var sent = _sent.TakeReply(command => Answers(command, response));
        using (Trigger.Resume(sent?.TriggerId))
        {
            if (sent?.Command.Read is { } read)
                ShowRead(read, response);
            else
                ProcessReport(response);
        }
    }

    private static bool Answers(PhilipsCommand command, byte[] response) =>
        command.Control == null && command.Data[0] == response[CommandIndex]
        && (command.Data[0] != IpParameterGet || (response.Length > IpParameterIndex && command.Data[1] == response[IpParameterIndex]));

    private void ProcessReport(byte[] response)
    {
        switch (response[CommandIndex])
        {
            case PowerStateGet:
                PowerState = response[4] switch
                {
                    0x01 => PowerState.Off,
                    0x02 => PowerState.On,
                    _ => PowerState
                };
                ProcessPowerResponse();
                break;
            case CurrentSourceGet:
                Input = response[4] switch
                {
                    0x0d => Input.Hdmi1,
                    0x06 => Input.Hdmi2,
                    0x0f => Input.Hdmi3,
                    0x19 => Input.Hdmi4,
                    _ => Input
                };
                ProcessInputResponse();
                break;
            case VolumeGet:
                Volume = response[4];
                break;
            case MuteGet:
                AudioMute = response[4] switch
                {
                    0x00 => MuteState.Off,
                    0x01 => MuteState.On,
                    _ => MuteState.Unknown
                };
                break;
            default:
                LogDebug("Unhandled reply {Response}", Convert.ToHexString(response));
                break;
        }
    }

    private void ProcessCommunicationControl(byte[] response)
    {
        switch (response[DataIndex])
        {
            case Acknowledged:
                ProcessAcceptance();
                break;
            case NotAcknowledged:
            case NotAvailable:
                ProcessRejection(response);
                break;
        }
    }

    private void ProcessAcceptance()
    {
        var sent = _sent.TakeReply(command => command.Control != null);
        if (sent?.Command.Control is not { } control)
        {
            CommunicationState = CommunicationState.Okay;
            return;
        }
        using (Trigger.Resume(sent.TriggerId))
        using (PushProperties())
            ReportCommandAccepted(control);
    }

    private void ProcessRejection(byte[] response)
    {
        var sent = _sent.TakeError();
        if (sent == null)
        {
            CommunicationState = CommunicationState.Okay;
            LogWarning("The display did not accept a command: {Response}", Convert.ToHexString(response));
            return;
        }

        if (sent.Command.Control is { } control)
        {
            using (Trigger.Resume(sent.TriggerId))
            using (PushProperties())
                ReportCommandRejected(sent.TriggerId, control, Convert.ToHexString(response));
            return;
        }

        if (sent.Command.Read is not { } read)
        {
            ReportReadRejected(sent.TriggerId, Convert.ToHexString(sent.Command.Data), Convert.ToHexString(response));
            return;
        }

        CommunicationState = CommunicationState.Okay;
        using (Trigger.Resume(sent.TriggerId))
        {
            Audit.RecordOutcome(sent.TriggerId, AuditOutcomeKind.Rejected, Name, $"{Convert.ToHexString(sent.Command.Data)} answered {Convert.ToHexString(response)}");
            if (response[DataIndex] == NotAcknowledged)
            {
                CountMiss(read, $"a NACK {Convert.ToHexString(response)}");
                return;
            }
            StopReading(read);
            LogInformation("The display does not support the {Read} read {Command}: {Response}",
                read.Name, Convert.ToHexString(read.Data), Convert.ToHexString(response));
            SetDetail(read.Label, $"Not supported: {Convert.ToHexString(response)}", DetailTone.Normal);
            ResolveIssue(read.IssueKey);
        }
    }

    private void ShowRead(PhilipsRead read, byte[] response)
    {
        switch (read.Data[0])
        {
            case TemperatureGet:
                ShowTemperature(response);
                break;
            case MiscellaneousGet:
                ShowOperatingHours(response);
                break;
            case IpParameterGet:
                ShowIpParameter(read, response);
                break;
            case PlatformInfoGet when read == SicpVersionRead:
                ShowSicpVersion(response);
                break;
            case ChannelNumberGet:
                ShowTuner(response);
                break;
            default:
                if (read.Values != null)
                    ShowSetting(read, response);
                else
                    ShowText(read, response);
                break;
        }
    }

    private void ShowText(PhilipsRead read, byte[] response)
    {
        ReadAnswered(read);
        string text = Encoding.Latin1.GetString(response[DataIndex..^1]);
        SetDetail(read.Label, text.Trim('\0', ' ').Length == 0 ? Convert.ToHexString(response) : text);
        ResolveIssue(read.IssueKey);
    }

    private void ShowSicpVersion(byte[] response)
    {
        string version = Encoding.Latin1.GetString(response[DataIndex..^1]).Trim('\0', ' ');
        _remoteControlSimulation = Version.TryParse(version.TrimStart('V', 'v'), out var parsed) && parsed >= RemoteControlSimulationVersion;
        ShowText(SicpVersionRead, response);
    }

    private void ShowTuner(byte[] response)
    {
        if (response[DataIndex..^1].Length != ChannelNumberLength)
        {
            CountMiss(ChannelNumberRead, Convert.ToHexString(response));
            return;
        }
        ReadAnswered(ChannelNumberRead);
        _tuner = true;
        SetDetail(ChannelNumberRead.Label, TunerFitted);
        ResolveIssue(ChannelNumberRead.IssueKey);
    }

    private void ShowOperatingHours(byte[] response)
    {
        byte[] hours = response[DataIndex..^1];
        if (hours.Length != OperatingHoursLength)
        {
            CountMiss(OperatingHoursRead, Convert.ToHexString(response));
            return;
        }
        ReadAnswered(OperatingHoursRead);
        SetDetail(OperatingHoursRead.Label, $"{hours[0] << 8 | hours[1]} h");
        ResolveIssue(OperatingHoursRead.IssueKey);
    }

    private void ShowIpParameter(PhilipsRead read, byte[] response)
    {
        string value = response.Length > IpParameterValueIndex ? Encoding.Latin1.GetString(response[IpParameterValueIndex..^1]) : "";
        bool ipAddress = read == IpAddressRead;
        if (value.Length != IpParameterLength || !value.All(ipAddress ? char.IsAsciiDigit : char.IsAsciiHexDigit))
        {
            CountMiss(read, Convert.ToHexString(response));
            return;
        }
        ReadAnswered(read);
        SetDetail(read.Label, ipAddress
            ? $"{string.Join('.', value.Chunk(IpAddressGroupLength).Select(group => int.Parse(group)))} ({(response[DataIndex] == StaticIp ? "static" : "DHCP")})"
            : string.Join(':', value.Chunk(MacAddressGroupLength).Select(pair => new string(pair))));
        ResolveIssue(read.IssueKey);
    }

    private void ShowSetting(PhilipsRead read, byte[] response)
    {
        byte[] setting = response[DataIndex..^1];
        if (setting.Length != SettingLength)
        {
            CountMiss(read, Convert.ToHexString(response));
            return;
        }
        ReadAnswered(read);
        SetDetail(read.Label, read.Values!.GetValueOrDefault(setting[0], $"0x{setting[0]:X2}"));
        ResolveIssue(read.IssueKey);
    }

    private void ShowTemperature(byte[] response)
    {
        byte[] temperatures = response[DataIndex..^1];
        if (temperatures.Length == 0)
        {
            CountMiss(TemperatureRead, Convert.ToHexString(response));
            return;
        }
        ReadAnswered(TemperatureRead);
        SetDetail(TemperatureRead.Label, string.Join(", ", temperatures.Select(celsius => $"{celsius} °C")));
        ResolveIssue(TemperatureRead.IssueKey);
    }

    private void ReadAnswered(PhilipsRead read)
    {
        lock (_readsLock)
        {
            _owedIdentity.Remove(read);
            _missedReplies.Remove(read);
        }
    }

    private void StopReading(PhilipsRead read)
    {
        ReadAnswered(read);
        if (read == TemperatureRead)
            _temperatureUnsupported = true;
        if (read == OperatingHoursRead)
            _operatingHoursUnsupported = true;
    }

    private void CountMiss(PhilipsRead read, string reply)
    {
        int missed;
        lock (_readsLock)
        {
            missed = _missedReplies.GetValueOrDefault(read) + 1;
            _missedReplies[read] = missed;
        }
        if (missed < MaxMissedReplies)
        {
            LogInformation("The {Read} read {Command} got {Reply}, asking again on a later poll ({Missed} of {MaxMissedReplies})",
                read.Name, Convert.ToHexString(read.Data), reply, missed, MaxMissedReplies);
            return;
        }
        RaiseOngoingIssue(read.IssueKey,
            $"The display did not answer the {read.Name} read {Convert.ToHexString(read.Data)} {MaxMissedReplies} times in a row, the last was {reply}",
            IssueSeverity.Minor);
    }

    private void CountMissedReplies()
    {
        using (PushProperties("CountMissedReplies"))
        {
            foreach (var missed in _sent.TakeMissed())
            {
                using (Trigger.Resume(missed.TriggerId))
                {
                    Audit.RecordOutcome(missed.TriggerId, AuditOutcomeKind.NoReply, Name, $"No reply to {Convert.ToHexString(missed.Command.Data)} within {CommandSpacing.TotalSeconds} s");
                    if (missed.Command.Read is { } read)
                        CountMiss(read, $"no reply within {CommandSpacing.TotalSeconds} s");
                    else
                        LogDebug("No reply to {Command} within {CommandSpacing} s", Convert.ToHexString(missed.Command.Data), CommandSpacing.TotalSeconds);
                }
            }
        }
    }

    protected override void HandleConnectionState(ConnectionState connectionState)
    {
        lock (_sendLock)
            _sent.Clear();
        if (connectionState != ConnectionState.Connected)
            return;
        lock (_readsLock)
        {
            _owedIdentity.UnionWith(IdentityReads);
            _missedReplies.Clear();
        }
        _temperatureUnsupported = false;
        _operatingHoursUnsupported = false;
        _remoteControlSimulation = false;
        _tuner = false;
        foreach (var read in DecidingReads)
            SetDetail(read.Label, DecidingReadNotReadYet);
        _polls = 0;
        _connectedPollStart.Change(ConnectedPollDelay, Timeout.InfiniteTimeSpan);
    }

    protected override async Task DoPoll(CancellationToken token)
    {
        if (CommunicationClient.ConnectionState != ConnectionState.Connected)
            return;

        PollSent();
        CountMissedReplies();
        Query([PowerStateGet]);
        if (PowerState == PowerState.Off)
        {
            await ReadWhileOff(token);
            return;
        }
        if (PowerState != PowerState.On)
            return;
        await Task.Delay(CommandSpacing, TimeProvider, token);
        Query([CurrentSourceGet]);
        await Task.Delay(CommandSpacing, TimeProvider, token);
        Query([VolumeGet]);
        await Task.Delay(CommandSpacing, TimeProvider, token);
        Query([MuteGet]);
        await ReadDecidingReads(token);
    }

    private async Task ReadDecidingReads(CancellationToken token)
    {
        List<PhilipsRead> owed;
        lock (_readsLock)
            owed = DecidingReads.Where(_owedIdentity.Contains).ToList();
        foreach (var read in owed)
        {
            await Task.Delay(CommandSpacing, TimeProvider, token);
            await Read(read, token);
        }
    }

    private async Task ReadWhileOff(CancellationToken token)
    {
        await ReadIdentity(token);
        if (_polls++ % PollsPerHealthRead == 0)
            await ReadHealth(token);
    }

    private async Task ReadIdentity(CancellationToken token)
    {
        List<PhilipsRead> owed;
        lock (_readsLock)
            owed = IdentityReads.Where(_owedIdentity.Contains).Take(MaxIdentityReadsPerPoll).ToList();
        if (owed.Count == 0)
            return;
        await Task.Delay(CommandSpacing, TimeProvider, token);
        HashSet<byte> unanswered = [];
        foreach (var read in owed)
        {
            if (unanswered.Contains(read.Data[0]))
                continue;
            await Read(read, token);
            lock (_readsLock)
            {
                if (FieldlessReports.Contains(read.Data[0]) && _owedIdentity.Contains(read))
                    unanswered.Add(read.Data[0]);
            }
        }
    }

    private async Task ReadHealth(CancellationToken token)
    {
        if (!_temperatureUnsupported)
        {
            await Task.Delay(CommandSpacing, TimeProvider, token);
            await Read(TemperatureRead, token);
        }
        if (!_operatingHoursUnsupported)
        {
            await Task.Delay(CommandSpacing, TimeProvider, token);
            await Read(OperatingHoursRead, token);
        }
    }

    private async Task Read(PhilipsRead read, CancellationToken token)
    {
        Query(read.Data, read);
        await Task.Delay(CommandSpacing, TimeProvider, token);
        CountMissedReplies();
    }

    private void Query(byte[] data, PhilipsRead? read = null) => Send(new PhilipsCommand(data, null, read), PollGroup);

    private void Send(byte[] data, string action) => Send(new PhilipsCommand(data, new ControlCommand(action), null), _groupId);

    private void Send(PhilipsCommand command, byte groupId)
    {
        byte[] data = command.Data;
        byte messageSize = (byte)(data.Length + 4);
        byte[] payload = new byte[messageSize];

        payload[0] = messageSize;
        payload[1] = _monitorId;
        payload[2] = groupId;
        Array.Copy(data, 0, payload, 3, data.Length);

        byte checksum = GenerateChecksum(payload);
        payload[messageSize - 1] = checksum;
        // SICP V2.10 p9: a command addressed to a group (1-254) gets no ACK or report
        lock (_sendLock)
        {
            if (groupId == PollGroup)
                Track(command);
            CommunicationClient.Send(payload);
        }
    }

    private void Track(PhilipsCommand command)
    {
        if (_sent.Add(command) is { } dropped)
            LogWarning("Dropped {Command}: more than {Max} commands awaiting a reply",
                Convert.ToHexString(dropped.Command.Data), SentCommandTracker<PhilipsCommand>.MaxCommands);
    }

    private byte GenerateChecksum(byte[] bytes)
    {
        byte checksum = 0x00;
        foreach (var t in bytes)
        {
            checksum ^= t;
        }

        return checksum;
    }

    protected override void DoPowerOn()
    {
        Send([0x18, 0x02], PowerAction);
    }

    protected override void DoPowerOff()
    {
        Send([0x18, 0x01], PowerAction);
    }

    protected override void DoSetInput(Input input)
    {
        Send([0xAC, InputMap[input], 0x00, 0x01, 0x00], InputAction);
    }

    protected override void DoSetVolume(int percentage)
    {
        Send([0x44, (byte)percentage, (byte)percentage], VolumeAction);
    }

    protected override void DoSetAudioMute(MuteState state)
    {
        Send([0x47, (byte)(state == MuteState.On ? 0x01 : 0x00)], MuteAction);
    }

    public IReadOnlyCollection<RemoteButton> SupportedButtons
    {
        get
        {
            List<RemoteButton> buttons = [];
            if (_tuner)
                buttons.AddRange(ChannelButtons);
            if (_remoteControlSimulation)
                buttons.AddRange(RemoteButtonMap.Keys);
            return buttons;
        }
    }

    public void SendIRCode(RemoteButton button)
    {
        switch (button)
        {
            case RemoteButton.ChannelUp:
                ChannelUp();
                return;
            case RemoteButton.ChannelDown:
                ChannelDown();
                return;
        }
        if (!_remoteControlSimulation)
        {
            string version = Details.First(detail => detail.Label == SicpVersionRead.Label).Value;
            using (PushProperties("SendIRCode"))
                LogWarning("Remote keys need SICP 2.10 or later, the display's SICP version is {SicpVersion}", version);
            AddEvent(EventType.Error, $"Remote keys need SICP 2.10 or later, the display's SICP version is {version}");
            return;
        }
        if (!RemoteButtonMap.TryGetValue(button, out var key))
        {
            using (PushProperties("SendIRCode"))
                LogWarning("Unsupported button - {UnsupportedRemoteButton}", button.ToString());
            AddEvent(EventType.Error, $"Unsupported button - {button.ToString()}");
            return;
        }

        Send(new PhilipsCommand([RemoteControlSimulation, key, Reserved], new ControlCommand(RemoteButtonAction, button.ToString()), null), _groupId);

        if (button is RemoteButton.PowerOn or RemoteButton.PowerOff)
            DesiredPowerState = PowerState.Unknown;
    }

    public void ChannelUp()
    {
        if (!_tuner)
        {
            RefuseWithoutTuner(nameof(ChannelUp));
            return;
        }
        Send(new PhilipsCommand([ChannelStep, StepUp], new ControlCommand(RemoteButtonAction, RemoteButton.ChannelUp.ToString()), null), _groupId);
    }

    public void ChannelDown()
    {
        if (!_tuner)
        {
            RefuseWithoutTuner(nameof(ChannelDown));
            return;
        }
        Send(new PhilipsCommand([ChannelStep, StepDown], new ControlCommand(RemoteButtonAction, RemoteButton.ChannelDown.ToString()), null), _groupId);
    }

    public void SetChannel(int channel)
    {
        if (!_tuner)
        {
            RefuseWithoutTuner(nameof(SetChannel));
            return;
        }
        if (channel is < 0 or > MaxChannel)
        {
            using (PushProperties("SetChannel"))
                LogWarning("Channel {Channel} is outside 0-{MaxChannel}", channel, MaxChannel);
            AddEvent(EventType.Error, $"Channel {channel} is outside 0-{MaxChannel}");
            return;
        }
        Send([ChannelSet, (byte)(channel >> 8), (byte)channel], ChannelAction);
    }

    private void RefuseWithoutTuner(string function)
    {
        string tuner = Details.First(detail => detail.Label == ChannelNumberRead.Label).Value;
        using (PushProperties(function))
            LogWarning("{Function} needs a tuner, the display's tuner read is {Tuner}", function, tuner);
        AddEvent(EventType.Error, $"{function} needs a tuner, the display's tuner read is {tuner}");
    }

    public void ToggleSubtitles()
    {
        using (PushProperties("ToggleSubtitles"))
            LogWarning("ToggleSubtitles is not supported");
        AddEvent(EventType.Error, "ToggleSubtitles is not supported");
    }

    private sealed record PhilipsRead(string Name, byte[] Data, string IssueKey, string Label, IReadOnlyDictionary<byte, string>? Values = null);

    private sealed record PhilipsCommand(byte[] Data, ControlCommand? Control, PhilipsRead? Read);
}
