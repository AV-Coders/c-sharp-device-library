using System.Text;
using AVCoders.Core;
using AVCoders.MediaPlayer;

namespace AVCoders.Display;

public class SamsungMdc : Display, ISetTopBox
{
    public static readonly ushort DefaultPort = 1515;
    private readonly byte _displayId;
    private List<byte> _gather = [];
    private static readonly Dictionary<Input, byte> InputDictionary = new Dictionary<Input, byte>
    {
        { Input.Hdmi1, 0x21 },
        { Input.Hdmi2, 0x23 },
        { Input.Hdmi3, 0x31 },
        { Input.Hdmi4, 0x33 },
        { Input.DvbtTuner, 0x40 }
    };
    private readonly Dictionary<MuteState, byte> _muteDictionary;

    private const byte Header = 0xAA;
    private const byte ReplyHeader = 0xFF;
    private const int MinimumReplyLength = 8;
    private const int DisplayIdIndex = 2;
    private const int AcknowledgementIndex = 4;
    private const int CommandIndex = 5;
    private const int DataIndex = 6;
    private const byte LastSingleDisplayId = 0xFD;
    private const byte NotAcknowledged = 0x4E;
    private const byte SerialNumberCommand = 0x0B;
    private const byte ErrorStatusCommand = 0x0D;
    private const byte SoftwareVersionCommand = 0x0E;
    private const byte ModelNumberCommand = 0x10;
    private const byte PowerControlCommand = 0x11;
    private const byte VolumeControlCommand = 0x12;
    private const byte MuteControlCommand = 0x13;
    private const byte InputControlCommand = 0x14;
    private const byte NetworkCommand = 0x1B;
    private const byte AutoPowerCommand = 0x33;
    private const byte RemoteControlCommand = 0x36;
    private const byte PanelLockCommand = 0x5F;
    private const byte DeviceNameCommand = 0x67;
    private const byte AllKeysLockCommand = 0x77;
    private const byte PanelOnTimeCommand = 0x83;
    private const byte ModelNameCommand = 0x8A;
    private const byte VirtualRemoteCommand = 0xB0;
    private const byte NetworkStandbyCommand = 0xB5;
    private const byte AutoPowerOffCommand = 0xC6;
    private const byte NoSignalPowerOffCommand = 0xCA;
    private const byte NetworkConfigurationSubCommand = 0x82;
    private const byte IpModeSubCommand = 0x85;
    private const byte AutoPowerOffSubCommand = 0x81;
    private const byte NoSignalPowerOffSubCommand = 0xA1;
    private const byte NoData = 0x00;
    private const byte DataLength1 = 0x01;
    private const int ErrorStatusLength = 6;
    private const int ModelNumberLength = 3;
    private const int NetworkConfigurationLength = 16;
    private const int AddressLength = 4;
    private const int SettingLength = 1;
    private const int MaximumPanelOnTimeLength = 4;
    private const int PanelOnTimeUnitsPerHour = 6;
    private const byte StatusNormal = 0x00;
    private const byte StatusError = 0x01;
    private const byte BrightnessSensorNotFitted = 0x00;
    private const byte BrightnessSensorNormal = 0x02;
    private const byte FanNotFitted = 0x02;
    private const int PollsPerHealthRead = 5;
    private const int MaxIdentityReadsPerPoll = 5;
    private const int MaxMissedReplies = 3;
    private const string NoReply = "no reply";
    private const string NotReadYet = "Not read yet: read while the display is off";
    private const string DecidingReadNotReadYet = "Not read yet";
    private const byte TvTunerSupported = 0x00;
    private static readonly TimeSpan CommandSpacing = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan CommandReplyWindow = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ChannelDigitSpacing = TimeSpan.FromMilliseconds(250);

    private readonly byte[] _pollPowerCommand;
    private readonly byte[] _pollInputCommand;
    private readonly byte[] _pollVolumeCommand;
    private readonly byte[] _pollMuteCommand;
    private const string UnansweredVolumeIssueKey = "unanswered-volume";
    private const string LampErrorIssueKey = "lamp-error";
    private const string TemperatureErrorIssueKey = "temperature-error";
    private const string BrightnessSensorErrorIssueKey = "brightness-sensor-error";
    private const string FanErrorIssueKey = "fan-error";
    private const string SerialLabel = "Serial Number";
    private const string SoftwareVersionLabel = "Software Version";
    private const string ModelLabel = "Model";
    private const string LampLabel = "Lamp";
    private const string TemperatureLabel = "Temperature";
    private const string BrightnessSensorLabel = "Brightness Sensor";
    private const string SignalLabel = "Signal";
    private const string FanLabel = "Fan";
    private const string PanelOnTimeLabel = "Panel On Time";
    private const string PanelTypeLabel = "Panel Type";
    private const string ModelCodeLabel = "Model Code";
    private const string TvTunerLabel = "TV Tuner";
    private const string IpAddressLabel = "IP Address";
    private const string SubnetMaskLabel = "Subnet Mask";
    private const string GatewayLabel = "Gateway";
    private const string DnsServerLabel = "DNS Server";

    private static readonly Dictionary<byte, string> OffOn = new() { { 0x00, "Off" }, { 0x01, "On" } };
    private static readonly Dictionary<byte, string> PanelTypes = new()
    {
        { 0x01, "PDP" },
        { 0x02, "LCD" },
        { 0x03, "DLP" },
        { 0x04, "LED" },
        { 0x05, "CRT" },
        { 0x06, "OLED" },
    };
    private static readonly Dictionary<byte, string> TvTuner = new() { { 0x00, "Yes" }, { 0x01, "No" } };

    private static readonly MdcRead SerialRead = new("serial number", SerialNumberCommand, null, "serial-read", [SerialLabel]);
    private static readonly MdcRead SoftwareVersionRead = new("software version", SoftwareVersionCommand, null, "software-version-read", [SoftwareVersionLabel]);
    private static readonly MdcRead ModelRead = new("model name", ModelNameCommand, null, "model-read", [ModelLabel]);
    private static readonly MdcRead ModelNumberRead = new("model number", ModelNumberCommand, null, "model-number-read",
        [PanelTypeLabel, ModelCodeLabel, TvTunerLabel]);
    private static readonly MdcRead DeviceNameRead = new("device name", DeviceNameCommand, null, "device-name-read", ["Device Name"]);
    private static readonly MdcRead NetworkConfigurationRead = new("network configuration", NetworkCommand, NetworkConfigurationSubCommand,
        "network-configuration-read", [IpAddressLabel, SubnetMaskLabel, GatewayLabel, DnsServerLabel]);
    private static readonly MdcRead IpModeRead = new("IP mode", NetworkCommand, IpModeSubCommand, "ip-mode-read", ["IP Mode"],
        new Dictionary<byte, string> { { 0x00, "Dynamic" }, { 0x01, "Static" } });
    private static readonly MdcRead RemoteControlRead = new("remote control", RemoteControlCommand, null, "remote-control-read", ["Remote Control"],
        new Dictionary<byte, string> { { 0x00, "Disabled" }, { 0x01, "Enabled" } });
    private static readonly MdcRead AllKeysLockRead = new("all keys lock", AllKeysLockCommand, null, "all-keys-lock-read", ["All Keys Lock"], OffOn);
    private static readonly MdcRead PanelLockRead = new("panel lock", PanelLockCommand, null, "panel-lock-read", ["Panel Lock"],
        new Dictionary<byte, string> { { 0x00, "Unlocked" }, { 0x01, "Locked" } });
    private static readonly MdcRead NetworkStandbyRead = new("network standby", NetworkStandbyCommand, null, "network-standby-read", ["Network Standby"], OffOn);
    private static readonly MdcRead AutoPowerRead = new("auto power", AutoPowerCommand, null, "auto-power-read", ["Auto Power"], OffOn);
    private static readonly MdcRead AutoPowerOffRead = new("auto power off", AutoPowerOffCommand, AutoPowerOffSubCommand, "auto-power-off-read",
        ["Auto Power Off"],
        new Dictionary<byte, string> { { 0x00, "Off" }, { 0x01, "4 hours (On)" }, { 0x02, "6 hours" }, { 0x03, "8 hours" }, { 0x04, "16 hours" } });
    private static readonly MdcRead NoSignalPowerOffRead = new("no signal power off", NoSignalPowerOffCommand, NoSignalPowerOffSubCommand,
        "no-signal-power-off-read", ["No Signal Power Off"],
        new Dictionary<byte, string> { { 0x00, "Off" }, { 0x01, "15 min" }, { 0x02, "30 min" }, { 0x03, "60 min" }, { 0x04, "10 min" } });
    private static readonly MdcRead ErrorStatusRead = new("error status", ErrorStatusCommand, null, "error-status-read",
        [LampLabel, TemperatureLabel, BrightnessSensorLabel, SignalLabel, FanLabel]);
    private static readonly MdcRead PanelOnTimeRead = new("panel on time", PanelOnTimeCommand, null, "panel-on-time-read", [PanelOnTimeLabel]);
    private static readonly MdcRead[] IdentityReads =
    [
        SerialRead, SoftwareVersionRead, ModelRead, ModelNumberRead, DeviceNameRead, NetworkConfigurationRead, IpModeRead, RemoteControlRead,
        AllKeysLockRead, PanelLockRead, NetworkStandbyRead, AutoPowerRead, AutoPowerOffRead, NoSignalPowerOffRead
    ];
    private static readonly MdcRead[] OffReads = [..IdentityReads, ErrorStatusRead, PanelOnTimeRead];
    private static readonly RemoteButton[] ChannelButtons = [RemoteButton.ChannelUp, RemoteButton.ChannelDown];

    private static readonly Dictionary<RemoteButton, byte> RemoteButtonMap = new()
    {
        { RemoteButton.Button1, 0x04 },
        { RemoteButton.Button2, 0x05 },
        { RemoteButton.Button3, 0x06 },
        { RemoteButton.Button4, 0x08 },
        { RemoteButton.Button5, 0x09 },
        { RemoteButton.Button6, 0x0A },
        { RemoteButton.Button7, 0x0C },
        { RemoteButton.Button8, 0x0D },
        { RemoteButton.Button9, 0x0E },
        { RemoteButton.Button0, 0x11 },
        { RemoteButton.Enter, 0x68 },
        { RemoteButton.Up, 0x60 },
        { RemoteButton.Down, 0x61 },
        { RemoteButton.Left, 0x65 },
        { RemoteButton.Right, 0x62 },
        { RemoteButton.Back, 0x58 },
        { RemoteButton.VolumeUp, 0x07 },
        { RemoteButton.VolumeDown, 0x0B },
        { RemoteButton.Mute, 0x0F },
        { RemoteButton.Power, 0x02 },
        { RemoteButton.PowerOff, 0x98 },
        { RemoteButton.ChannelUp, 0x12 },
        { RemoteButton.ChannelDown, 0x10 },
        { RemoteButton.Play, 0x47 },
        { RemoteButton.Pause, 0x4A },
        { RemoteButton.Stop, 0x46 },
        { RemoteButton.Rewind, 0x45 },
        { RemoteButton.FastForward, 0x48 },
        { RemoteButton.Red, 0x6C },
        { RemoteButton.Green, 0x14 },
        { RemoteButton.Yellow, 0x15 },
        { RemoteButton.Blue, 0x16 },
        { RemoteButton.Menu, 0x1A },
        { RemoteButton.Display, 0x1F },
        { RemoteButton.Home, 0x79 },
    };

    private readonly object _readsLock = new();
    private readonly object _sendLock = new();
    private readonly HashSet<MdcRead> _owedIdentity = [..IdentityReads];
    private readonly Dictionary<MdcRead, int> _missedReplies = new();
    private readonly SentCommandTracker<MdcRead> _sent;
    private readonly SentCommandTracker<MdcCommand> _commands;
    private bool _volumePollPending;
    private volatile bool _poweringOn;
    private bool _errorStatusUnsupported;
    private bool _panelOnTimeUnsupported;
    private volatile bool _tvTuner;
    private int _polls;


    public SamsungMdc(CommunicationClient communicationClient, byte displayId, string name, Input? defaultInput) :
        this(communicationClient, displayId, name, defaultInput, null)
    {
    }

    internal SamsungMdc(CommunicationClient communicationClient, byte displayId, string name, Input? defaultInput, TimeProvider? timeProvider) :
        base(InputDictionary.Keys.ToList(), name, defaultInput, communicationClient, CommandStringFormat.Hex, DefaultPollSeconds, timeProvider)
    {
        _displayId = displayId;
        CommunicationClient.ResponseByteHandlers += HandleResponse;
        _sent = new SentCommandTracker<MdcRead>(CommandSpacing, TimeProvider);
        _commands = new SentCommandTracker<MdcCommand>(CommandReplyWindow, TimeProvider);
        _muteDictionary = new Dictionary<MuteState, byte>
        {
            { MuteState.On, 0x01 },
            { MuteState.Off, 0x00 }
        };

        byte[] pollPowerCommandWithoutChecksum = [0xAA, PowerControlCommand, _displayId, 0x00];
        _pollPowerCommand = [0xAA, 0x11, _displayId, 0x00, GenerateChecksum(pollPowerCommandWithoutChecksum)];
        
        byte[] pollInputCommandWithoutChecksum = [0xAA, InputControlCommand, _displayId, 0x00];
        _pollInputCommand = [0xAA, InputControlCommand, _displayId, 0x00,  GenerateChecksum(pollInputCommandWithoutChecksum)
        ];

        byte[] pollVolumeCommandWithoutChecksum = [0xAA, VolumeControlCommand, _displayId, 0x00];
        _pollVolumeCommand = [0xAA, VolumeControlCommand, _displayId, 0x00, GenerateChecksum(pollVolumeCommandWithoutChecksum)
        ];
        
        byte[] pollMuteCommandWithoutChecksum = [0xAA, MuteControlCommand, _displayId, 0x00];
        _pollMuteCommand = [0xAA, MuteControlCommand, _displayId, 0x00,  GenerateChecksum(pollMuteCommandWithoutChecksum)
        ];

        foreach (var read in OffReads)
        {
            foreach (var label in read.Labels)
                SetDetail(label, read == ModelNumberRead ? DecidingReadNotReadYet : NotReadYet);
        }
    }

    protected override async Task DoPoll(CancellationToken token)
    {
        if (CommunicationClient.ConnectionState != ConnectionState.Connected)
        {
            using (PushProperties("DoPoll"))
                LogDebug("Not polling");
            return;
        }

        PollSent();
        SendPoll(PowerControlCommand, _pollPowerCommand);
        if (PowerState == PowerState.Off)
        {
            await ReadWhileOff(token);
            return;
        }
        if (PowerState != PowerState.On)
            return;

        await Task.Delay(CommandSpacing, TimeProvider, token);
        SendPoll(InputControlCommand, _pollInputCommand);
        await Task.Delay(CommandSpacing, TimeProvider, token);
        if (_volumePollPending)
            RaiseMomentaryIssue("The volume poll was not answered", key: UnansweredVolumeIssueKey,
                escalateAfter: 3);
        _volumePollPending = true;
        SendPoll(VolumeControlCommand, _pollVolumeCommand);
        await Task.Delay(CommandSpacing, TimeProvider, token);
        SendPoll(MuteControlCommand, _pollMuteCommand);
        await ReadModelNumberWhileOn(token);
    }

    private async Task ReadModelNumberWhileOn(CancellationToken token)
    {
        lock (_readsLock)
        {
            if (!_owedIdentity.Contains(ModelNumberRead))
                return;
        }
        await Read(ModelNumberRead, token);
    }

    private async Task ReadWhileOff(CancellationToken token)
    {
        await ReadIdentity(token);
        if (_polls++ % PollsPerHealthRead == 0)
            await ReadHealth(token);
    }

    private async Task ReadIdentity(CancellationToken token)
    {
        List<MdcRead> owed;
        lock (_readsLock)
            owed = IdentityReads.Where(_owedIdentity.Contains).Take(MaxIdentityReadsPerPoll).ToList();
        foreach (var read in owed)
            await Read(read, token);
    }

    private async Task ReadHealth(CancellationToken token)
    {
        if (!_errorStatusUnsupported)
            await Read(ErrorStatusRead, token);
        if (!_panelOnTimeUnsupported)
            await Read(PanelOnTimeRead, token);
    }

    private async Task Read(MdcRead read, CancellationToken token)
    {
        await Task.Delay(CommandSpacing, TimeProvider, token);
        if (_sent.Add(read) is { } dropped)
            LogWarning("Dropped {Command}: more than {Max} commands awaiting a reply", QueryText(dropped.Command), SentCommandTracker<MdcRead>.MaxCommands);
        SendQuery(read);
        await Task.Delay(CommandSpacing, TimeProvider, token);
        CountMissedReplies();
    }

    private void CountMissedReplies()
    {
        using (PushProperties("CountMissedReplies"))
        {
            foreach (var missed in _sent.TakeMissed())
            {
                using (Trigger.Resume(missed.TriggerId))
                    CountMiss(missed.Command, NoReply);
            }
        }
    }

    private void CountMiss(MdcRead read, string result)
    {
        int missed;
        lock (_readsLock)
        {
            missed = _missedReplies.GetValueOrDefault(read) + 1;
            _missedReplies[read] = missed;
        }
        if (missed < MaxMissedReplies)
        {
            LogInformation("The {Read} query {Command} got {Result}, asking again on a later poll ({Missed} of {MaxMissedReplies})",
                read.Name, QueryText(read), result, missed, MaxMissedReplies);
            return;
        }
        RaiseOngoingIssue(read.IssueKey,
            $"The display did not give a real reply to the {read.Name} query {QueryText(read)} {MaxMissedReplies} times in a row, the last was {result}",
            IssueSeverity.Minor);
    }

    private void ReadAnswered(MdcRead read)
    {
        lock (_readsLock)
        {
            _owedIdentity.Remove(read);
            _missedReplies.Remove(read);
        }
    }

    private void SendQuery(MdcRead read)
    {
        byte[] query = read.Sub is { } sub ? [Header, read.Command, _displayId, DataLength1, sub] : [Header, read.Command, _displayId, NoData];
        SendByteArray([..query, GenerateChecksum(query)]);
    }

    private static string QueryText(MdcRead read) => read.Sub is { } sub ? $"0x{read.Command:X2} 0x{sub:X2}" : $"0x{read.Command:X2}";

    private static bool Answers(MdcRead read, byte[] response) =>
        read.Command == response[CommandIndex] && (read.Sub == null || read.Sub == response[DataIndex]);

    private void SendPoll(byte command, byte[] poll) => SendTracked(new MdcCommand(command, null), poll);

    private void SendTracked(MdcCommand command, byte[] bytes)
    {
        Exception? failure = null;
        lock (_sendLock)
        {
            _commands.Add(command);
            try
            {
                CommunicationClient.Send(bytes);
            }
            catch (Exception e)
            {
                _commands.TakeReply(tracked => ReferenceEquals(tracked, command));
                failure = e;
            }
        }
        if (failure != null)
            ReportSendFailure(failure);
    }

    private void SendByteArray(byte[] bytes)
    {
        try
        {
            CommunicationClient.Send(bytes);
        }
        catch (Exception e)
        {
            ReportSendFailure(e);
        }
    }

    private void ReportSendFailure(Exception e)
    {
        LogException(e);
        ReportCommunicationError($"A send failed: {e.Message}");
    }

    private void PowerCommand(byte data)
    {
        byte[] commandWithoutChecksum = [Header, PowerControlCommand, _displayId, DataLength1, data];
        byte[] commandWithChecksum =
            [Header, PowerControlCommand, _displayId, DataLength1, data, GenerateChecksum(commandWithoutChecksum)];
        SendTracked(new MdcCommand(PowerControlCommand, new ControlCommand(PowerAction)), commandWithChecksum);
    }

    protected override void DoPowerOn()
    {
        if (PowerState != PowerState.On)
            _poweringOn = true;
        PowerCommand(0x01);
    }

    protected override void DoPowerOff() => PowerCommand(0x00);
    
    private byte GenerateChecksum(byte[] input)
    {
        IEnumerable<byte> source = (input[0] == 0xAA) ? input.Skip(1) : input;

        var value = source.Sum(v => v).ToString("X2");

        var sum = Convert.ToByte(value.Substring(value.Length - 2, 2), 16);

        return sum;
    }

    public void HandleResponse(byte[] response)
    {
        using (PushProperties())
        {
            _gather.AddRange(response);

            while (_gather.Count > 0 && _gather[0] != 0xAA)
            {
                _gather.RemoveAt(0);
            }

            while (_gather.Count > 4 && _gather.Count >= _gather[3] + 5)
            {
                int endIndex = _gather[3] + 5;
                byte[] aResponsePayload = _gather.Take(endIndex).ToArray();
                _gather = _gather.Skip(endIndex).ToList();
                ProcessResponse(aResponsePayload);
            }
        }
    }

    public void ProcessResponse(byte[] response)
    {
        using (PushProperties("ProcessResponse"))
        {
            if (response.Length < MinimumReplyLength)
            {
                LogWarning("The response is too short: {Response}", Convert.ToHexString(response));
                AddEvent(EventType.Error, "The response is too short");
                return;
            }

            if (response[0] != Header || response[1] != ReplyHeader)
            {
                LogWarning("The response does not have the correct header: {Response}", Convert.ToHexString(response));
                AddEvent(EventType.Error, "The response does not have the correct header");
                return;
            }

            if (GenerateChecksum(response[..^1]) != response[^1])
            {
                LogWarning("The response checksum is wrong: {Response}", Convert.ToHexString(response));
                AddEvent(EventType.Error, "The response checksum is wrong");
                return;
            }

            if (!IsFromThisDisplay(response))
            {
                LogDebug("Ignored reply for display {DisplayId}: {Response}", response[DisplayIdIndex], Convert.ToHexString(response));
                return;
            }

            if (response[AcknowledgementIndex] == NotAcknowledged)
            {
                ProcessNak(response);
                return;
            }

            byte command = response[CommandIndex];
            ProcessAcceptance(command);

            if (command is PowerControlCommand or InputControlCommand && _commands.IsAwaitingReply(tracked => tracked.Command == command))
            {
                LogDebug("Ignored the state in {Response}: a newer 0x{Command:X2} command is still waiting for its reply",
                    Convert.ToHexString(response), command);
                return;
            }

            switch (command)
            {
                case PowerControlCommand:
                    PowerState = response[6] switch
                    {
                        0x00 => PowerState.Off,
                        0x01 => PowerState.On,
                        _ => PowerState
                    };
                    ProcessPowerResponse();
                    break;
                case InputControlCommand:
                    var input = response[6] switch
                    {
                        0x21 => Input.Hdmi1,
                        0x22 => Input.Hdmi1,
                        0x23 => Input.Hdmi2,
                        0x24 => Input.Hdmi2,
                        0x31 => Input.Hdmi3,
                        0x32 => Input.Hdmi3,
                        0x33 => Input.Hdmi4,
                        0x34 => Input.Hdmi4,
                        0x40 => Input.DvbtTuner,
                        _ => Input.Unknown
                    };
                    if (input == Input.Unknown && Input != Input.Unknown)
                        LogWarning("Unknown input code 0x{Code:X2} in {Response}", response[6], Convert.ToHexString(response));
                    else if (input == Input.Unknown)
                        LogDebug("Unknown input code 0x{Code:X2} in {Response}", response[6], Convert.ToHexString(response));
                    Input = input;
                    ProcessInputResponse();
                    break;
                case VolumeControlCommand:
                    Volume = response[6];
                    VolumePollAnswered();
                    break;
                case MuteControlCommand:
                    AudioMute = response[6] switch
                    {
                        0x00 => MuteState.Off,
                        0x01 => MuteState.On,
                        _ => MuteState.Unknown
                    };
                    break;
                case SerialNumberCommand:
                case SoftwareVersionCommand:
                case ModelNameCommand:
                case ErrorStatusCommand:
                case PanelOnTimeCommand:
                case ModelNumberCommand:
                case DeviceNameCommand:
                case NetworkCommand:
                case RemoteControlCommand:
                case AllKeysLockCommand:
                case PanelLockCommand:
                case NetworkStandbyCommand:
                case AutoPowerCommand:
                case AutoPowerOffCommand:
                case NoSignalPowerOffCommand:
                    ProcessReadReply(response);
                    break;
            }
        }
    }

    private void ProcessAcceptance(byte command)
    {
        var sent = _commands.TakeReply(tracked => tracked.Command == command);
        if (sent != null && !IsPowerSet(sent.Command) && !_commands.IsAwaitingReply(IsPowerSet))
            _poweringOn = false;
        if (sent?.Command.Control is not { } control)
        {
            CommunicationState = CommunicationState.Okay;
            return;
        }
        using (Trigger.Resume(sent.TriggerId))
        using (PushProperties())
            ReportCommandAccepted(control);
    }

    private void ProcessReadReply(byte[] response)
    {
        var sent = _sent.TakeReply(read => Answers(read, response));
        if (sent == null)
        {
            LogDebug("Ignored a reply that no read of ours is waiting for: {Response}", Convert.ToHexString(response));
            return;
        }
        if (!_commands.IsAwaitingReply(IsPowerSet))
            _poweringOn = false;

        using (Trigger.Resume(sent.TriggerId))
        {
            switch (response[CommandIndex])
            {
                case SerialNumberCommand:
                case SoftwareVersionCommand:
                case ModelNameCommand:
                case DeviceNameCommand:
                    ShowText(sent.Command, response);
                    break;
                case ErrorStatusCommand:
                    ShowErrorStatus(response);
                    break;
                case PanelOnTimeCommand:
                    ShowPanelOnTime(response);
                    break;
                case ModelNumberCommand:
                    ShowModelNumber(response);
                    break;
                case NetworkCommand when sent.Command == NetworkConfigurationRead:
                    ShowNetworkConfiguration(response);
                    break;
                default:
                    ShowSetting(sent.Command, response);
                    break;
            }
        }
    }

    private void ProcessNak(byte[] response)
    {
        switch (response[CommandIndex])
        {
            case SerialNumberCommand:
            case SoftwareVersionCommand:
            case ModelNameCommand:
            case ErrorStatusCommand:
            case PanelOnTimeCommand:
            case ModelNumberCommand:
            case DeviceNameCommand:
            case NetworkCommand:
            case RemoteControlCommand:
            case AllKeysLockCommand:
            case PanelLockCommand:
            case NetworkStandbyCommand:
            case AutoPowerCommand:
            case AutoPowerOffCommand:
            case NoSignalPowerOffCommand:
                ProcessReadNak(response);
                break;
            default:
                ProcessCommandNak(response);
                break;
        }
    }

    private void ProcessCommandNak(byte[] response)
    {
        byte command = response[CommandIndex];
        string raw = Convert.ToHexString(response);
        var sent = _commands.TakeReply(tracked => tracked.Command == command);
        if (sent == null)
        {
            ReportRejected(null, "The display", $"command 0x{command:X2}", raw);
            return;
        }
        if (sent.Command.Control is { } control)
        {
            if (command == InputControlCommand && (PowerState != PowerState.On || _poweringOn))
            {
                IgnoreInputNakWhileWaking(sent.TriggerId, control, raw);
                return;
            }
            using (Trigger.Resume(sent.TriggerId))
            using (PushProperties())
                ReportCommandRejected(sent.TriggerId, control, raw);
            return;
        }
        if (command == VolumeControlCommand)
            VolumePollAnswered();
        ReportReadRejected(sent.TriggerId, $"0x{command:X2}", raw);
    }

    private void IgnoreInputNakWhileWaking(string? triggerId, ControlCommand control, string raw)
    {
        CommunicationState = CommunicationState.Okay;
        using (Trigger.Resume(triggerId))
        using (PushProperties())
            LogDebug("Ignored the input NAK {Response}: power is {PowerState}, powering on is {PoweringOn}", raw, PowerState, _poweringOn);
        Audit.RecordOutcome(triggerId, AuditOutcomeKind.Rejected, Name, $"{control} answered {raw}");
    }

    private static bool IsPowerSet(MdcCommand command) => command is { Command: PowerControlCommand, Control: not null };

    private void VolumePollAnswered()
    {
        _volumePollPending = false;
        ResolveIssue(UnansweredVolumeIssueKey);
    }

    private void ProcessReadNak(byte[] response)
    {
        CommunicationState = CommunicationState.Okay;
        var sent = _sent.TakeReply(read => Answers(read, response));
        if (sent == null)
        {
            LogDebug("Ignored a NAK that no read of ours is waiting for: {Response}", Convert.ToHexString(response));
            return;
        }

        using (Trigger.Resume(sent.TriggerId))
        {
            switch (response[CommandIndex])
            {
                case ErrorStatusCommand:
                    _errorStatusUnsupported = true;
                    break;
                case PanelOnTimeCommand:
                    _panelOnTimeUnsupported = true;
                    break;
            }
            ShowNotSupported(sent.Command, response);
        }
    }

    private void ShowNotSupported(MdcRead read, byte[] response)
    {
        ReadAnswered(read);
        string raw = Convert.ToHexString(response);
        LogInformation("The display does not support the {Read} query {Command}: {Response}", read.Name, QueryText(read), raw);
        foreach (var label in read.Labels)
            SetDetail(label, $"Not supported: {raw}", DetailTone.Normal);
        ResolveIssue(read.IssueKey);
    }

    private void ShowText(MdcRead read, byte[] response)
    {
        ReadAnswered(read);
        string text = Encoding.UTF8.GetString(response[DataIndex..^1]).TrimEnd('\0');
        SetDetail(read.Labels[0], text.Length == 0 ? Convert.ToHexString(response) : text);
        ResolveIssue(read.IssueKey);
    }

    private void ShowErrorStatus(byte[] response)
    {
        byte[] status = response[DataIndex..^1];
        if (status.Length != ErrorStatusLength)
        {
            CountMiss(ErrorStatusRead, Convert.ToHexString(response));
            return;
        }
        ReadAnswered(ErrorStatusRead);
        ResolveIssue(ErrorStatusRead.IssueKey);

        byte lamp = status[0];
        byte temperatureStatus = status[1];
        byte brightnessSensor = status[2];
        byte sync = status[3];
        int temperature = status[4];
        byte fan = status[5];

        SetDetail(LampLabel, lamp switch
        {
            StatusNormal => "Normal",
            StatusError => "Error",
            _ => Raw(lamp)
        }, lamp == StatusError ? DetailTone.Error : DetailTone.Normal);
        SetDetail(TemperatureLabel, temperatureStatus is StatusNormal or StatusError ? $"{temperature} °C" : $"{temperature} °C, status {Raw(temperatureStatus)}",
            temperatureStatus == StatusError ? DetailTone.Error : DetailTone.Normal);
        SetDetail(BrightnessSensorLabel, brightnessSensor switch
        {
            BrightnessSensorNotFitted => "Not fitted",
            BrightnessSensorNormal => "Normal",
            StatusError => "Error",
            _ => Raw(brightnessSensor)
        }, brightnessSensor == StatusError ? DetailTone.Warning : DetailTone.Normal);
        SetDetail(SignalLabel, sync switch
        {
            StatusNormal => "Present",
            StatusError => "No sync",
            _ => Raw(sync)
        });
        SetDetail(FanLabel, fan switch
        {
            StatusNormal => "Normal",
            StatusError => "Error",
            FanNotFitted => "Not fitted",
            _ => Raw(fan)
        }, fan == StatusError ? DetailTone.Error : DetailTone.Normal);

        if (lamp == StatusError)
            RaiseOngoingIssue(LampErrorIssueKey, "The display reports a lamp error", IssueSeverity.Major);
        else
            ResolveIssue(LampErrorIssueKey);

        if (temperatureStatus == StatusError)
            RaiseOngoingIssue(TemperatureErrorIssueKey, $"The display reports a temperature error at {temperature} °C", IssueSeverity.Major);
        else
            ResolveIssue(TemperatureErrorIssueKey);

        if (brightnessSensor == StatusError)
            RaiseOngoingIssue(BrightnessSensorErrorIssueKey, "The display reports a brightness sensor error", IssueSeverity.Minor);
        else
            ResolveIssue(BrightnessSensorErrorIssueKey);

        if (fan == StatusError)
            RaiseOngoingIssue(FanErrorIssueKey, "The display reports a fan error", IssueSeverity.Major);
        else
            ResolveIssue(FanErrorIssueKey);
    }

    private void ShowPanelOnTime(byte[] response)
    {
        byte[] count = response[DataIndex..^1];
        if (count.Length is 0 or > MaximumPanelOnTimeLength)
        {
            CountMiss(PanelOnTimeRead, Convert.ToHexString(response));
            return;
        }
        ReadAnswered(PanelOnTimeRead);
        long tenMinutePeriods = count.Aggregate(0L, (total, next) => (total << 8) | next);
        SetDetail(PanelOnTimeLabel, $"{tenMinutePeriods / PanelOnTimeUnitsPerHour} h");
        ResolveIssue(PanelOnTimeRead.IssueKey);
    }

    private void ShowModelNumber(byte[] response)
    {
        byte[] data = response[DataIndex..^1];
        if (data.Length != ModelNumberLength)
        {
            CountMiss(ModelNumberRead, Convert.ToHexString(response));
            return;
        }
        ReadAnswered(ModelNumberRead);
        _tvTuner = data[2] == TvTunerSupported;
        SetDetail(PanelTypeLabel, PanelTypes.GetValueOrDefault(data[0], Raw(data[0])));
        SetDetail(ModelCodeLabel, Raw(data[1]));
        SetDetail(TvTunerLabel, TvTuner.GetValueOrDefault(data[2], Raw(data[2])));
        ResolveIssue(ModelNumberRead.IssueKey);
    }

    private void ShowNetworkConfiguration(byte[] response)
    {
        byte[] addresses = response[(DataIndex + 1)..^1];
        if (addresses.Length != NetworkConfigurationLength)
        {
            CountMiss(NetworkConfigurationRead, Convert.ToHexString(response));
            return;
        }
        ReadAnswered(NetworkConfigurationRead);
        var labels = NetworkConfigurationRead.Labels;
        for (int i = 0; i < labels.Length; i++)
            SetDetail(labels[i], string.Join('.', addresses.Skip(i * AddressLength).Take(AddressLength)));
        ResolveIssue(NetworkConfigurationRead.IssueKey);
    }

    private void ShowSetting(MdcRead read, byte[] response)
    {
        byte[] setting = response[(read.Sub == null ? DataIndex : DataIndex + 1)..^1];
        if (setting.Length != SettingLength)
        {
            CountMiss(read, Convert.ToHexString(response));
            return;
        }
        ReadAnswered(read);
        SetDetail(read.Labels[0], read.Values!.GetValueOrDefault(setting[0], Raw(setting[0])));
        ResolveIssue(read.IssueKey);
    }

    private static string Raw(byte value) => $"0x{value:X2}";

    private bool IsFromThisDisplay(byte[] response) =>
        _displayId > LastSingleDisplayId || response[DisplayIdIndex] == _displayId;

    private void sendCommandWithOneDataLength(byte command, byte data, string action)
    {
        byte[] commandWithoutChecksum = [Header, command, _displayId, DataLength1, data];
        byte[] commandWithChecksum =
            [Header, command, _displayId, DataLength1, data, GenerateChecksum(commandWithoutChecksum)];
        SendTracked(new MdcCommand(command, new ControlCommand(action)), commandWithChecksum);
    }

    protected override void DoSetInput(Input input) => sendCommandWithOneDataLength(InputControlCommand, InputDictionary[input], InputAction);

    protected override void DoSetVolume(int volume) => sendCommandWithOneDataLength(VolumeControlCommand, (byte)volume, VolumeAction);

    protected override void DoSetAudioMute(MuteState state) => sendCommandWithOneDataLength(MuteControlCommand, _muteDictionary[state], MuteAction);
    
    protected override void HandleConnectionState(ConnectionState connectionState)
    {
        _sent.Clear();
        _commands.Clear();
        _volumePollPending = false;
        if (connectionState != ConnectionState.Connected)
            return;
        lock (_readsLock)
        {
            _owedIdentity.UnionWith(IdentityReads);
            _missedReplies.Clear();
        }
        _errorStatusUnsupported = false;
        _panelOnTimeUnsupported = false;
        _tvTuner = false;
        SetDetail(TvTunerLabel, DecidingReadNotReadYet);
        _polls = 0;
    }

    public void ChannelUp() => SendIRCode(RemoteButton.ChannelUp);

    public void ChannelDown() => SendIRCode(RemoteButton.ChannelDown);

    public IReadOnlyCollection<RemoteButton> SupportedButtons => _tvTuner ? RemoteButtonMap.Keys : RemoteButtonMap.Keys.Except(ChannelButtons).ToList();

    public void SendIRCode(RemoteButton button)
    {
        if (!_tvTuner && ChannelButtons.Contains(button))
        {
            RefuseWithoutTuner(button.ToString());
            return;
        }
        if (!RemoteButtonMap.TryGetValue(button, out var key))
        {
            using (PushProperties("SendIRCode"))
                LogWarning("Unsupported button - {UnsupportedRemoteButton}", button.ToString());
            AddEvent(EventType.Error, $"Unsupported button - {button.ToString()}");
            return;
        }

        byte[] command = [Header, VirtualRemoteCommand, _displayId, DataLength1, key];
        SendTracked(new MdcCommand(VirtualRemoteCommand, new ControlCommand(RemoteButtonAction, button.ToString())), [..command, GenerateChecksum(command)]);

        if (button is RemoteButton.Power or RemoteButton.PowerOff)
            DesiredPowerState = PowerState.Unknown;
    }

    public void SetChannel(int channel)
    {
        if (!_tvTuner)
        {
            RefuseWithoutTuner(nameof(SetChannel));
            return;
        }
        if (channel < 0)
        {
            using (PushProperties("SetChannel"))
                LogWarning("Channel {Channel} is negative", channel);
            AddEvent(EventType.Error, $"Channel {channel} is negative");
            return;
        }
        _ = Numberpad.Press(channel, SendIRCode, ChannelDigitSpacing, TimeProvider);
    }

    private void RefuseWithoutTuner(string function)
    {
        string tuner = Details.First(detail => detail.Label == TvTunerLabel).Value;
        using (PushProperties(function))
            LogWarning("{Function} needs a TV tuner, the display's TV Tuner read is {TvTuner}", function, tuner);
        AddEvent(EventType.Error, $"{function} needs a TV tuner, the display's TV Tuner read is {tuner}");
    }

    public void ToggleSubtitles()
    {
        using (PushProperties("ToggleSubtitles"))
            LogWarning("ToggleSubtitles is not supported");
        AddEvent(EventType.Error, "ToggleSubtitles is not supported");
    }

    private sealed record MdcRead(string Name, byte Command, byte? Sub, string IssueKey, string[] Labels, IReadOnlyDictionary<byte, string>? Values = null);

    private sealed record MdcCommand(byte Command, ControlCommand? Control);
}