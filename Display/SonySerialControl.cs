using AVCoders.Core;
using AVCoders.MediaPlayer;

namespace AVCoders.Display;

public class SonySerialControl : Display, ISetTopBox
{
    public static readonly SerialBaud DefaultBaud = SerialBaud.Rate9600;
    public static readonly SerialDataBits DefaultBits = SerialDataBits.DataBits8;
    public static readonly SerialParity DefaultParity = SerialParity.None;
    public static readonly SerialStopBits DefaultStopBits = SerialStopBits.Bits1;

    private const char HeaderControl = '\u008C';
    private const char HeaderQuery = '\u0083';
    private const char HeaderAnswer = '\u0070';

    private const char Category = '\u0000';
    private const char FunctionPower = '\u0000';
    private const char FunctionInput = '\u0002';
    private const char FunctionVolume = '\u0005';
    private const char FunctionMute = '\u0006';
    private const char FunctionSircs = '\u0067';
    private const char Length2IncludingChecksum = '\u0002';
    private const char Length3IncludingChecksum = '\u0003';
    private const char Direct = '\u0001';

    // 8c+00+00+02 = 8e
    private readonly char[] _powerOnCommand = [HeaderControl, Category, FunctionPower, Length2IncludingChecksum, '\u0001', '\u008f'
    ];
    private readonly char[] _powerOffCommand = [HeaderControl, Category, FunctionPower, Length2IncludingChecksum, '\u0000', '\u008e'
    ];

    // 8c + 00+05+03+1 = 95
    private readonly char[] _volumeHeader = [HeaderControl, Category, FunctionVolume, Length3IncludingChecksum, Direct];
    private readonly char _volumeHeaderChecksum = '\u0095';

    private static readonly Dictionary<Input, char[]> InputDictionary = new ()
    {
        // 8c+00+02+03+04 = 95
        { Input.Hdmi1, [HeaderControl, Category, FunctionInput, Length3IncludingChecksum, '\u0004', '\u0001', '\u0096']
        },
        { Input.Hdmi2, [HeaderControl, Category, FunctionInput, Length3IncludingChecksum, '\u0004', '\u0002', '\u0097']
        },
        { Input.Hdmi3, [HeaderControl, Category, FunctionInput, Length3IncludingChecksum, '\u0004', '\u0003', '\u0098']
        },
        { Input.Hdmi4, [HeaderControl, Category, FunctionInput, Length3IncludingChecksum, '\u0004', '\u0004', '\u0099']
        },
    };

    private static readonly TimeSpan ChannelDigitSpacing = TimeSpan.FromMilliseconds(250);

    private static readonly Dictionary<RemoteButton, (char Category, char Data)> RemoteButtonMap = new()
    {
        { RemoteButton.Button1, ('\u0001', '\u0000') },
        { RemoteButton.Button2, ('\u0001', '\u0001') },
        { RemoteButton.Button3, ('\u0001', '\u0002') },
        { RemoteButton.Button4, ('\u0001', '\u0003') },
        { RemoteButton.Button5, ('\u0001', '\u0004') },
        { RemoteButton.Button6, ('\u0001', '\u0005') },
        { RemoteButton.Button7, ('\u0001', '\u0006') },
        { RemoteButton.Button8, ('\u0001', '\u0007') },
        { RemoteButton.Button9, ('\u0001', '\u0008') },
        { RemoteButton.Button0, ('\u0001', '\u0009') },
        { RemoteButton.Enter, ('\u0001', '\u0065') },
        { RemoteButton.Up, ('\u0001', '\u0074') },
        { RemoteButton.Down, ('\u0001', '\u0075') },
        { RemoteButton.Left, ('\u0001', '\u0034') },
        { RemoteButton.Right, ('\u0001', '\u0033') },
        { RemoteButton.Back, ('\u0097', '\u0023') },
        { RemoteButton.VolumeUp, ('\u0001', '\u0012') },
        { RemoteButton.VolumeDown, ('\u0001', '\u0013') },
        { RemoteButton.Mute, ('\u0001', '\u0014') },
        { RemoteButton.Power, ('\u0001', '\u0015') },
        { RemoteButton.ChannelUp, ('\u0001', '\u0010') },
        { RemoteButton.ChannelDown, ('\u0001', '\u0011') },
        { RemoteButton.Home, ('\u0001', '\u0060') },
        { RemoteButton.Menu, ('\u0097', '\u0036') },
        { RemoteButton.Display, ('\u0001', '\u003A') },
        { RemoteButton.Subtitle, ('\u00A4', '\u0010') },
    };

    private static readonly Dictionary<MuteState, char[]> MuteDictionary = new()
    {
        { MuteState.On , [HeaderControl, Category, FunctionMute, Length3IncludingChecksum, Direct, '\u0001', '\u0097'] },
        { MuteState.Off, [HeaderControl, Category, FunctionMute, Length3IncludingChecksum, Direct, '\u0000', '\u0096'] }
    };

    private readonly SerialClient _client;

    public SonySerialControl(SerialClient client, string name, Input? defaultInput)
        : this(client, name, defaultInput, null)
    {
    }

    internal SonySerialControl(SerialClient client, string name, Input? defaultInput, TimeProvider? timeProvider)
        : base(InputDictionary.Keys.ToList(), name, defaultInput, client, CommandStringFormat.Hex, DefaultPollSeconds, timeProvider)
    {
        _client = client;
        DeviceSendsResponses = false;
    }

    protected override void HandleConnectionState(ConnectionState connectionState) { }

    protected override void RestartPolling() { }

    protected override Task DoPoll(CancellationToken token) => Task.CompletedTask;

    private void SendCommand(char [] command) => _client.Send(command);

    protected override void DoPowerOn() => SendCommand(_powerOnCommand);

    protected override void DoPowerOff() => SendCommand(_powerOffCommand);

    protected override void DoSetInput(Input input) => SendCommand(InputDictionary[input]);

    protected override void DoSetAudioMute(MuteState state) => SendCommand(MuteDictionary[state]);

    protected override void DoSetVolume(int volume)
    {
        char volumeChar = (char)volume;
        char checksum = (char)(_volumeHeaderChecksum + volumeChar);
        var commandWithoutChecksum = _volumeHeader.Append(volumeChar);
        var command = commandWithoutChecksum.Append(checksum);
        SendCommand(command.ToArray());
    }

    public IReadOnlyCollection<RemoteButton> SupportedButtons => RemoteButtonMap.Keys;

    public void SendIRCode(RemoteButton button)
    {
        if (!RemoteButtonMap.TryGetValue(button, out var key))
        {
            using (PushProperties("SendIRCode"))
                LogWarning("Unsupported button - {UnsupportedRemoteButton}", button.ToString());
            AddEvent(EventType.Error, $"Unsupported button - {button.ToString()}");
            return;
        }

        char[] command = [HeaderControl, Category, FunctionSircs, Length3IncludingChecksum, key.Category, key.Data];
        SendCommand([..command, (char)(command.Sum(c => c) & 0xFF)]);
        if (button == RemoteButton.Power)
            DesiredPowerState = PowerState.Unknown;
    }

    public void ChannelUp() => SendIRCode(RemoteButton.ChannelUp);

    public void ChannelDown() => SendIRCode(RemoteButton.ChannelDown);

    public void SetChannel(int channel)
    {
        if (channel < 0)
        {
            using (PushProperties("SetChannel"))
                LogWarning("Channel {Channel} is negative", channel);
            AddEvent(EventType.Error, $"Channel {channel} is negative");
            return;
        }
        _ = Numberpad.Press(channel, SendIRCode, ChannelDigitSpacing, TimeProvider);
    }

    public void ToggleSubtitles() => SendIRCode(RemoteButton.Subtitle);
}