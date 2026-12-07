using System.Net;
using System.Text.Json;
using AVCoders.Core;
using AVCoders.MediaPlayer;

namespace AVCoders.Display;

public record SonyApp(string Title, string Uri, string Icon);

public class SonyRest : Display, ISetTopBox
{
    private const string JsonContentType = "application/json";
    private const string XmlContentType = "text/xml";
    private const string IdField = "id";
    private const string ResultField = "result";
    private const string ErrorField = "error";
    private const int PollsPerHealthRead = 5;
    private const int MaxMissedReplies = 3;
    private const string NoReply = "no reply";
    private const int SystemInformationId = 1001;
    private const int FirmwareId = 1002;
    private const int NetworkId = 1003;
    private const int PowerSavingId = 1004;
    private const int WakeOnLanId = 1005;
    private const int InputStatusId = 1006;
    private static readonly TimeSpan ChannelDigitSpacing = TimeSpan.FromMilliseconds(250);
    private static readonly int[] RejectionCodes = [12, 14, 15, 404, 501];
    private static readonly HttpStatusCode[] RejectionStatuses = [HttpStatusCode.NotFound, HttpStatusCode.NotImplemented];
    private static readonly HttpStatusCode[] CredentialStatuses = [HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden];

    private static readonly Uri SystemUri = new("/sony/system", UriKind.Relative);
    private static readonly Uri AvContentUri = new("/sony/avContent", UriKind.Relative);
    private static readonly Uri AudioUri = new("/sony/audio", UriKind.Relative);
    private static readonly Uri IrccUri = new("/sony/ircc", UriKind.Relative);

    private static readonly IReadOnlyDictionary<string, string> SoapActionHeader = new Dictionary<string, string>
    {
        { "SOAPACTION", "\"urn:schemas-sony-com:service:IRCC:1#X_SendIRCC\"" }
    };

    private static readonly SonyRead SystemInformationRead = new("system information", SystemUri, "getSystemInformation", SystemInformationId, "1.0", "[]",
        "system-information-read", ["Model", "Serial Number", "MAC Address", "Product Name", "Generation"]);
    private static readonly SonyRead FirmwareRead = new("firmware version", SystemUri, "getSystemInformation", FirmwareId, "1.7", "[]", "firmware-read", ["Firmware"]);
    private static readonly SonyRead NetworkRead =
        new("network settings", SystemUri, "getNetworkSettings", NetworkId, "1.0", "[{\"netif\": \"\"}]", "network-read", ["Network"]);
    private static readonly SonyRead PowerSavingRead =
        new("power saving mode", SystemUri, "getPowerSavingMode", PowerSavingId, "1.0", "[]", "power-saving-read", ["Power Saving"]);
    private static readonly SonyRead WakeOnLanRead = new("Wake-on-LAN mode", SystemUri, "getWolMode", WakeOnLanId, "1.0", "[]", "wake-on-lan-read", ["Wake-on-LAN"]);
    private static readonly SonyRead InputStatusRead =
        new("input status", AvContentUri, "getCurrentExternalInputsStatus", InputStatusId, "1.1", "[]", "input-status-read", ["Input Signals"]);
    private static readonly SonyRead[] ConnectionReads = [SystemInformationRead, FirmwareRead, NetworkRead, PowerSavingRead, WakeOnLanRead];
    private static readonly SonyRead[] Reads = [..ConnectionReads, InputStatusRead];
    private static readonly string[] SystemInformationFields = ["model", "serial", "macAddr", "name", "generation"];

    private static readonly Dictionary<string, string> PowerSavingModes = new()
    {
        { "off", "Off" },
        { "low", "Low" },
        { "high", "High" },
        { "pictureOff", "Picture off" },
    };

    private static readonly Dictionary<RemoteButton, string> RemoteButtonMap = new()
    {
        { RemoteButton.Button1, "AAAAAQAAAAEAAAAAAw==" },
        { RemoteButton.Button2, "AAAAAQAAAAEAAAABAw==" },
        { RemoteButton.Button3, "AAAAAQAAAAEAAAACAw==" },
        { RemoteButton.Button4, "AAAAAQAAAAEAAAADAw==" },
        { RemoteButton.Button5, "AAAAAQAAAAEAAAAEAw==" },
        { RemoteButton.Button6, "AAAAAQAAAAEAAAAFAw==" },
        { RemoteButton.Button7, "AAAAAQAAAAEAAAAGAw==" },
        { RemoteButton.Button8, "AAAAAQAAAAEAAAAHAw==" },
        { RemoteButton.Button9, "AAAAAQAAAAEAAAAIAw==" },
        { RemoteButton.Button0, "AAAAAQAAAAEAAAAJAw==" },
        { RemoteButton.Enter, "AAAAAQAAAAEAAABlAw==" },
        { RemoteButton.Up, "AAAAAQAAAAEAAAB0Aw==" },
        { RemoteButton.Down, "AAAAAQAAAAEAAAB1Aw==" },
        { RemoteButton.Left, "AAAAAQAAAAEAAAA0Aw==" },
        { RemoteButton.Right, "AAAAAQAAAAEAAAAzAw==" },
        { RemoteButton.Subtitle, "AAAAAgAAAJcAAAAoAw==" },
        { RemoteButton.Back, "AAAAAgAAAJcAAAAjAw==" },
        { RemoteButton.VolumeUp, "AAAAAQAAAAEAAAASAw==" },
        { RemoteButton.VolumeDown, "AAAAAQAAAAEAAAATAw==" },
        { RemoteButton.Mute, "AAAAAQAAAAEAAAAUAw==" },
        { RemoteButton.Power, "AAAAAQAAAAEAAAAVAw==" },
        { RemoteButton.PowerOff, "AAAAAQAAAAEAAAAvAw==" },
        { RemoteButton.ChannelUp, "AAAAAQAAAAEAAAAQAw==" },
        { RemoteButton.ChannelDown, "AAAAAQAAAAEAAAARAw==" },
        { RemoteButton.Play, "AAAAAgAAAJcAAAAaAw==" },
        { RemoteButton.Pause, "AAAAAgAAAJcAAAAZAw==" },
        { RemoteButton.Stop, "AAAAAgAAAJcAAAAYAw==" },
        { RemoteButton.Rewind, "AAAAAgAAAJcAAAAbAw==" },
        { RemoteButton.FastForward, "AAAAAgAAAJcAAAAcAw==" },
        { RemoteButton.Next, "AAAAAgAAAJcAAAA9Aw==" },
        { RemoteButton.Previous, "AAAAAgAAAJcAAAA8Aw==" },
        { RemoteButton.Home, "AAAAAQAAAAEAAABgAw==" },
        { RemoteButton.Red, "AAAAAgAAAJcAAAAlAw==" },
        { RemoteButton.Green, "AAAAAgAAAJcAAAAmAw==" },
        { RemoteButton.Yellow, "AAAAAgAAAJcAAAAnAw==" },
        { RemoteButton.Blue, "AAAAAgAAAJcAAAAkAw==" },
        { RemoteButton.Menu, "AAAAAgAAAJcAAAA2Aw==" },
        { RemoteButton.Display, "AAAAAQAAAAEAAAA6Aw==" },
    };

    private readonly RestComms _restComms;
    private readonly object _readsLock = new();
    private readonly HashSet<SonyRead> _owedReads = [..ConnectionReads];
    private readonly HashSet<SonyRead> _repliedReads = [];
    private readonly Dictionary<SonyRead, int> _missedReplies = new();
    private bool _inputStatusUnsupported;
    private int _polls;

    private static readonly Dictionary<Input, int> InputDictionary = new()
    {
        { Input.Hdmi1, 1 },
        { Input.Hdmi2, 2 },
        { Input.Hdmi3, 3 },
        { Input.Hdmi4, 4 }
    };

    private static readonly Dictionary<MuteState, string> MuteValues = new()
    {
        { MuteState.On, "true" },
        { MuteState.Off, "false" }
    };

    public SonyRest(string name, Input? defaultInput, RestComms communicationClient, string preSharedKey, int pollTime = 23) :
        this(name, defaultInput, communicationClient, preSharedKey, pollTime, null)
    {
    }

    internal SonyRest(string name, Input? defaultInput, RestComms communicationClient, string preSharedKey, int pollTime, TimeProvider? timeProvider) :
        base(InputDictionary.Keys.ToList(), name, defaultInput, communicationClient, CommandStringFormat.Ascii, pollTime, timeProvider)
    {
        _restComms = communicationClient;
        _restComms.AddDefaultHeader("X-Auth-PSK", preSharedKey);
        _restComms.ResponseHandlers += HandleResponse;
        _restComms.HttpResponseHandlers += HandleHttpResponse;
        DeviceSendsResponses = false;
    }

    protected override void HandleConnectionState(ConnectionState connectionState)
    {
        if (connectionState != ConnectionState.Error)
            return;
        lock (_readsLock)
        {
            _owedReads.UnionWith(ConnectionReads);
            _missedReplies.Clear();
            _inputStatusUnsupported = false;
        }
        _polls = 0;
    }

    protected override async Task DoPoll(CancellationToken token)
    {
        List<SonyRead> reads;
        lock (_readsLock)
        {
            reads = ConnectionReads.Where(_owedReads.Contains).ToList();
            if (_polls++ % PollsPerHealthRead == 0 && !_inputStatusUnsupported)
                reads.Add(InputStatusRead);
        }
        foreach (var read in reads)
        {
            if (!await Read(read))
                return;
        }
    }

    private async Task<bool> Read(SonyRead read)
    {
        lock (_readsLock)
            _repliedReads.Remove(read);
        await _restComms.Post(read.Endpoint, read.Payload, JsonContentType);
        if (_restComms.ConnectionState == ConnectionState.Error)
            return false;
        bool replied;
        lock (_readsLock)
            replied = _repliedReads.Contains(read);
        if (!replied)
            CountMiss(read, NoReply);
        return true;
    }

    protected override void DoPowerOn()
    {
        _restComms.Post(SystemUri, "{\"method\": \"setPowerStatus\",\"id\": 55,\"params\": [{\"status\": true}],\"version\": \"1.0\"}", "application/json");
    }

    protected override void DoPowerOff()
    {
        _restComms.Post(SystemUri, "{\"method\": \"setPowerStatus\",\"id\": 55,\"params\": [{\"status\": false}],\"version\": \"1.0\"}", "application/json");
    }

    protected override void DoSetInput(Input input)
    {
        _restComms.Post(AvContentUri,
            $"{{\"method\": \"setPlayContent\",\"id\": 101,\"params\": [{{\"uri\": \"extInput:hdmi?port={InputDictionary[input]}\"}}],\"version\": \"1.0\"\n}}",
            "application/json");
    }

    protected override void DoSetVolume(int percentage)
    {
        _restComms.Post(AudioUri,
            $"{{\"method\": \"setAudioVolume\",\"id\": 98,\"params\": [{{\"volume\": \"{percentage}\",\"ui\": \"off\",\"target\": \"speaker\"}}],\"version\": \"1.2\"\n}}",
            "application/json");
    }

    protected override void DoSetAudioMute(MuteState state)
    {
        _restComms.Post(AudioUri,
            $"{{\"method\": \"setAudioMute\",\"id\": 601,\"params\": [{{\"status\": {MuteValues[state]}}}],\"version\": \"1.0\"\n}}",
            "application/json");
    }

    private void HandleResponse(string response)
    {
        using (PushProperties("HandleResponse"))
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(response);
            }
            catch (JsonException)
            {
                LogDebug("Ignored a reply that isn't JSON: {Response}", response);
                return;
            }

            using (document)
            {
                var reply = document.RootElement;
                if (ReadOf(reply) is not { } read)
                    return;
                if (reply.TryGetProperty(ErrorField, out var error))
                    HandleError(read, error, response);
                else if (reply.TryGetProperty(ResultField, out var result))
                    ShowResult(read, result, response);
                else
                    CountUnreadableReply(read, response);
            }
        }
    }

    private void HandleHttpResponse(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode || ReadOf(response.RequestMessage) is not { } read)
            return;
        using (PushProperties("HandleHttpResponse"))
        {
            var status = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}";
            if (RejectionStatuses.Contains(response.StatusCode))
                ShowNotSupported(read, status);
            else if (CredentialStatuses.Contains(response.StatusCode))
                MarkReplied(read);
            else
                CountUnreadableReply(read, status);
        }
    }

    private static SonyRead? ReadOf(HttpRequestMessage? request)
    {
        if (request?.Content == null)
            return null;
        try
        {
            using var document = JsonDocument.Parse(request.Content.ReadAsStream());
            return ReadOf(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static SonyRead? ReadOf(JsonElement message) =>
        message.ValueKind == JsonValueKind.Object && message.TryGetProperty(IdField, out var id) && id.TryGetInt32(out var number)
            ? Reads.FirstOrDefault(read => read.Id == number)
            : null;

    private void HandleError(SonyRead read, JsonElement error, string response)
    {
        if (error.ValueKind == JsonValueKind.Array && error.GetArrayLength() > 0 && error[0].TryGetInt32(out var code) && RejectionCodes.Contains(code))
            ShowNotSupported(read, response);
        else
            CountUnreadableReply(read, response);
    }

    private void ShowResult(SonyRead read, JsonElement result, string response)
    {
        try
        {
            var first = result[0];
            switch (read.Id)
            {
                case SystemInformationId:
                    for (var field = 0; field < SystemInformationFields.Length; field++)
                        SetDetail(read.Labels[field], TextOf(first, SystemInformationFields[field], response));
                    break;
                case FirmwareId:
                    SetDetail(read.Labels[0], TextOf(first, "fwVersion", response));
                    break;
                case NetworkId:
                    SetDetail(read.Labels[0], JoinedOr(first.EnumerateArray().Select(NetworkText), response));
                    break;
                case PowerSavingId:
                    var mode = TextOf(first, "mode", response);
                    SetDetail(read.Labels[0], PowerSavingModes.GetValueOrDefault(mode, mode));
                    break;
                case WakeOnLanId:
                    SetDetail(read.Labels[0], first.GetProperty("enabled").GetBoolean() ? "On" : "Off");
                    break;
                case InputStatusId:
                    SetDetail(read.Labels[0], JoinedOr(first.EnumerateArray().Select(InputText), response));
                    break;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException)
        {
            CountUnreadableReply(read, response);
            return;
        }
        ReadAnswered(read);
    }

    private static string TextOf(JsonElement element, string field, string response) =>
        element.GetProperty(field).GetString() is { Length: > 0 } text ? text : response;

    private static string JoinedOr(IEnumerable<string> parts, string response) =>
        string.Join("; ", parts) is { Length: > 0 } joined ? joined : response;

    private static string NetworkText(JsonElement network) =>
        $"{network.GetProperty("netif").GetString()}: {network.GetProperty("ipAddrV4").GetString()}, mask {network.GetProperty("netmask").GetString()}, " +
        $"gateway {network.GetProperty("gateway").GetString()}, DNS {string.Join(", ", network.GetProperty("dns").EnumerateArray().Select(dns => dns.GetString()))}";

    private static string InputText(JsonElement input)
    {
        var status = input.TryGetProperty("status", out var signal) && signal.ValueKind == JsonValueKind.String ? signal.GetString() : null;
        var state = status == "true" ? "signal"
            : !input.GetProperty("connection").GetBoolean() ? "not connected"
            : status == "false" ? "no signal"
            : "connected";
        return $"{input.GetProperty("title").GetString()} {state}";
    }

    private void MarkReplied(SonyRead read)
    {
        lock (_readsLock)
            _repliedReads.Add(read);
    }

    private void ReadAnswered(SonyRead read)
    {
        lock (_readsLock)
        {
            _repliedReads.Add(read);
            _owedReads.Remove(read);
            _missedReplies.Remove(read);
        }
        ResolveIssue(read.IssueKey);
    }

    private void ShowNotSupported(SonyRead read, string response)
    {
        lock (_readsLock)
        {
            _repliedReads.Add(read);
            _owedReads.Remove(read);
            _missedReplies.Remove(read);
            if (read == InputStatusRead)
                _inputStatusUnsupported = true;
        }
        ReportReadRejected(null, $"{read.Name} read {read.Method} v{read.Version}", response);
        foreach (var label in read.Labels)
            SetDetail(label, $"Not supported: {response}", DetailTone.Normal);
        ResolveIssue(read.IssueKey);
    }

    private void CountUnreadableReply(SonyRead read, string response)
    {
        MarkReplied(read);
        CountMiss(read, response);
    }

    private void CountMiss(SonyRead read, string result)
    {
        int missed;
        lock (_readsLock)
        {
            missed = _missedReplies.GetValueOrDefault(read) + 1;
            _missedReplies[read] = missed;
        }
        if (missed < MaxMissedReplies)
        {
            using (PushProperties("CountMiss"))
                LogInformation("The {Read} read {Method} v{Version} got {Result}, asking again on a later poll ({Missed} of {MaxMissedReplies})",
                    read.Name, read.Method, read.Version, result, missed, MaxMissedReplies);
            return;
        }
        RaiseOngoingIssue(read.IssueKey,
            $"The display did not give a real reply to the {read.Name} read {read.Method} v{read.Version} {MaxMissedReplies} times in a row, the last was {result}",
            IssueSeverity.Minor);
    }

    public IReadOnlyCollection<RemoteButton> SupportedButtons => RemoteButtonMap.Keys;

    public void SendIRCode(RemoteButton button)
    {
        if (!RemoteButtonMap.TryGetValue(button, out var code))
        {
            using (PushProperties("SendIRCode"))
                LogWarning("Unsupported button - {UnsupportedRemoteButton}", button.ToString());
            AddEvent(EventType.Error, $"Unsupported button - {button.ToString()}");
            return;
        }

        _restComms.Post(IrccUri,
            "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
            $"<s:Body><u:X_SendIRCC xmlns:u=\"urn:schemas-sony-com:service:IRCC:1\"><IRCCCode>{code}</IRCCCode></u:X_SendIRCC></s:Body></s:Envelope>",
            XmlContentType, SoapActionHeader);
        if (button is RemoteButton.Power or RemoteButton.PowerOff)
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

    private sealed record SonyRead(string Name, Uri Endpoint, string Method, int Id, string Version, string Params, string IssueKey, string[] Labels)
    {
        public string Payload => $"{{\"method\": \"{Method}\",\"id\": {Id},\"params\": {Params},\"version\": \"{Version}\"}}";
    }
}
