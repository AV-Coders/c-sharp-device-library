using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AVCoders.Core;

namespace AVCoders.Display;

public class BarcoPulseConnector(string name) : SyncStatus(name, AVEndpointType.Encoder)
{
    internal void SetSignal(bool active, string resolution)
    {
        InputConnectionStatus = active ? ConnectionState.Connected : ConnectionState.Disconnected;
        InputResolution = resolution;
    }

    internal void Reset()
    {
        InputConnectionStatus = ConnectionState.Unknown;
        InputResolution = string.Empty;
    }
}

public class BarcoPulse : Display
{
    public const ushort DefaultPort = 9090;
    public const int AccessPermissionErrorCode = -32001;
    public const string PassCodeIssueKey = "pass-code";
    public const string UnreadableReplyIssueKey = "unreadable-reply";
    public const string UnmatchedErrorIssueKey = "unmatched-error";
    public const string SubscribeAction = "subscribe";
    public static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(5);

    public static readonly IReadOnlyDictionary<Input, string> DefaultSources = new Dictionary<Input, string>
    {
        { Input.Sdi, "SDI" },
        { Input.Hdmi1, "HDMI" }
    }.AsReadOnly();

    private const string AccessIssuePrefix = "access-permission-";
    private const string MaskedPassCode = "***";
    private const string NoPassCodeNote = "(no pass code is set)";
    private const string PassCodeNote = "(a pass code is set)";
    private const string UnmatchedRequest = "a request no longer awaiting a reply";
    private const string NoSignal = "No signal";
    private const string JsonRpcVersion = "2.0";

    private const string AuthenticateMethod = "authenticate";
    private const string PowerOnMethod = "system.poweron";
    private const string PowerOffMethod = "system.poweroff";
    private const string SetMethod = "property.set";
    private const string GetMethod = "property.get";
    private const string SubscribeMethod = "property.subscribe";
    private const string ChangedMethod = "property.changed";
    private const string SystemState = "system.state";
    private const string MainSource = "image.window.main.source";

    private const string OnState = "on";
    private const string ConditioningState = "conditioning";
    private const string DeconditioningState = "deconditioning";
    private const string StandbyState = "standby";
    private const string EcoState = "eco";
    private const string ReadyState = "ready";

    private const string JsonRpcField = "jsonrpc";
    private const string MethodField = "method";
    private const string ParamsField = "params";
    private const string IdField = "id";
    private const string ResultField = "result";
    private const string ErrorField = "error";
    private const string CodeField = "code";
    private const string PropertyField = "property";
    private const string ValueField = "value";
    private const string PassCodeField = "code";
    private const string ActiveField = "active";
    private const string NameField = "name";

    private enum RequestKind
    {
        Authenticate,
        Subscribe,
        Read,
        Reread,
        Control
    }

    private sealed record BarcoRequest(int Id, RequestKind Kind, string Subject, string Property, ControlCommand? Control);

    private static readonly ControlCommand PowerCommand = new(PowerAction);
    private static readonly ControlCommand InputCommand = new(InputAction);
    private static readonly ControlCommand SubscribeCommand = new(SubscribeAction);

    public IReadOnlyDictionary<Input, BarcoPulseConnector> Connectors { get; }

    private readonly int? _passCode;
    private readonly IReadOnlyDictionary<Input, string> _sources;
    private readonly IReadOnlyDictionary<string, Input> _inputsBySource;
    private readonly IReadOnlyDictionary<string, BarcoPulseConnector> _signals;
    private readonly SentCommandTracker<BarcoRequest> _sent;
    private readonly ITimer _missedReplyCheck;
    private string _unparsed = string.Empty;
    private int _nextId;

    public BarcoPulse(CommunicationClient client, string name, Input? defaultInput, int? passCode = null, IReadOnlyDictionary<Input, string>? sources = null)
        : this(client, name, defaultInput, passCode, sources, null)
    {
    }

    internal BarcoPulse(CommunicationClient client, string name, Input? defaultInput, int? passCode, IReadOnlyDictionary<Input, string>? sources,
        TimeProvider? timeProvider)
        : base([..(sources ?? DefaultSources).Keys], name, defaultInput, client, CommandStringFormat.Ascii, DefaultPollSeconds, timeProvider)
    {
        _passCode = passCode;
        _sources = sources ?? DefaultSources;
        _inputsBySource = _sources.ToDictionary(source => source.Value, source => source.Key);
        Connectors = _sources.ToDictionary(source => source.Key, source => new BarcoPulseConnector(source.Value));
        _signals = Connectors.Values.ToDictionary(connector => SignalProperty(connector.Name));
        _sent = new SentCommandTracker<BarcoRequest>(ReplyTimeout, TimeProvider);
        _missedReplyCheck = TimeProvider.CreateTimer(_ => CountMissedReplies(), null, ReplyTimeout, ReplyTimeout);
        if (passCode is { } code)
            client.MaskInRequests(PassCodeParams(code), PassCodeParams(MaskedPassCode));
        CommunicationClient.ResponseHandlers += HandleResponse;
        HandleConnectionState(CommunicationClient.ConnectionState);
    }

    protected override void HandleConnectionState(ConnectionState connectionState)
    {
        _sent.Clear();
        if (connectionState != ConnectionState.Connected)
        {
            _unparsed = string.Empty;
            foreach (var connector in Connectors.Values)
            {
                connector.Reset();
                RemoveDetail(connector.Name);
            }
            return;
        }

        if (_passCode is { } passCode)
            Send(RequestKind.Authenticate, AuthenticateMethod, new JsonObject { [PassCodeField] = passCode }, AuthenticateMethod, string.Empty, null);
        string[] properties = [.._signals.Keys, SystemState, MainSource];
        Send(RequestKind.Subscribe, SubscribeMethod,
            new JsonObject { [PropertyField] = new JsonArray(properties.Select(property => (JsonNode)property).ToArray()) }, SubscribeMethod, string.Empty,
            SubscribeCommand);
        foreach (var property in properties)
            Read(RequestKind.Read, property);
    }

    private void Read(RequestKind kind, string property) =>
        Send(kind, GetMethod, new JsonObject { [PropertyField] = property }, $"{GetMethod} {property}", property, null);

    private void Send(RequestKind kind, string method, JsonObject? parameters, string subject, string property, ControlCommand? control)
    {
        var request = new BarcoRequest(Interlocked.Increment(ref _nextId), kind, subject, property, control);
        var message = new JsonObject { [JsonRpcField] = JsonRpcVersion, [MethodField] = method };
        if (parameters != null)
            message[ParamsField] = parameters;
        message[IdField] = request.Id;
        if (_sent.Add(request) is { } dropped)
            LogWarning("Dropped {Subject}: more than {Max} requests awaiting a reply", dropped.Command.Subject, SentCommandTracker<BarcoRequest>.MaxCommands);
        CommunicationClient.Send(message.ToJsonString());
    }

    private void HandleResponse(string response)
    {
        using (PushProperties("HandleResponse"))
        {
            foreach (var message in TakeMessages(response))
            {
                try
                {
                    HandleMessage(message);
                }
                catch (Exception e)
                {
                    LogException(e, $"Handling a message from the projector threw: {message.GetRawText()}");
                }
            }
        }
    }

    private List<JsonElement> TakeMessages(string response)
    {
        var received = Encoding.UTF8.GetBytes(_unparsed + response);
        var messages = new List<JsonElement>();
        var consumed = 0;
        try
        {
            while (true)
            {
                var reader = new Utf8JsonReader(received.AsSpan(consumed), isFinalBlock: false, state: default);
                if (!JsonElement.TryParseValue(ref reader, out var message))
                    break;
                messages.Add(message.Value);
                consumed += (int)reader.BytesConsumed;
            }
            _unparsed = Encoding.UTF8.GetString(received, consumed, received.Length - consumed);
        }
        catch (JsonException e)
        {
            RaiseMomentaryIssue($"Unreadable reply from the projector ({e.Message}): {Encoding.UTF8.GetString(received, consumed, received.Length - consumed)}",
                UnreadableReplyIssueKey);
            _unparsed = string.Empty;
        }
        return messages;
    }

    private void HandleMessage(JsonElement message)
    {
        if (message.TryGetProperty(MethodField, out var method))
        {
            CommunicationState = CommunicationState.Okay;
            if (method.GetString() == ChangedMethod)
                ApplyChanges(message);
            return;
        }

        var sent = message.TryGetProperty(IdField, out var id) && id.TryGetInt32(out var number) ? _sent.TakeReply(request => request.Id == number) : null;
        using (Trigger.Resume(sent?.TriggerId))
        {
            if (message.TryGetProperty(ErrorField, out var error))
            {
                HandleError(sent, error, message.GetRawText());
                return;
            }

            if (sent?.Command.Control == null)
                CommunicationState = CommunicationState.Okay;
            if (sent == null)
            {
                LogDebug("A reply from the projector matches no request awaiting one: {Reply}", message.GetRawText());
                return;
            }
            HandleResult(sent.Command, message);
        }
    }

    private void ApplyChanges(JsonElement message)
    {
        foreach (var change in message.GetProperty(ParamsField).GetProperty(PropertyField).EnumerateArray())
            foreach (var property in change.EnumerateObject())
                UpdateProperty(property.Name, property.Value, true);
    }

    private void HandleResult(BarcoRequest request, JsonElement message)
    {
        switch (request.Kind)
        {
            case RequestKind.Authenticate when message.TryGetProperty(ResultField, out var accepted) && accepted.ValueKind == JsonValueKind.True:
                LogInformation("The projector accepted the pass code");
                ResolveIssue(PassCodeIssueKey);
                foreach (var issue in GetOngoingIssues().Where(issue => issue.Key.StartsWith(AccessIssuePrefix, StringComparison.Ordinal)))
                    ResolveIssue(issue.Key);
                break;
            case RequestKind.Authenticate:
                PassCodeRefused($"The projector refused the pass code: {message.GetRawText()}");
                break;
            case RequestKind.Subscribe:
            case RequestKind.Control:
                ClearCommandIssues(request);
                break;
            case RequestKind.Read:
                UpdateProperty(request.Property, message.GetProperty(ResultField), true);
                ClearCommandIssues(request);
                break;
            case RequestKind.Reread:
                UpdateProperty(request.Property, message.GetProperty(ResultField), false);
                ClearCommandIssues(request);
                break;
        }
    }

    private void ClearCommandIssues(BarcoRequest request)
    {
        ResolveIssue($"{AccessIssuePrefix}{request.Subject}");
        if (request.Control is { } control)
            ReportCommandAccepted(control);
    }

    private void HandleError(SentCommand<BarcoRequest>? sent, JsonElement error, string reply)
    {
        if (sent == null)
        {
            RaiseMomentaryIssue($"The projector rejected {UnmatchedRequest}: {reply}", UnmatchedErrorIssueKey, IssueSeverity.Minor);
            return;
        }

        var subject = sent.Command.Subject;
        if (sent.Command.Kind == RequestKind.Authenticate)
        {
            Audit.RecordOutcome(sent.TriggerId, AuditOutcomeKind.Rejected, Name, $"{subject} answered {reply}");
            PassCodeRefused($"The projector refused the pass code: {reply}");
            return;
        }

        if (error.TryGetProperty(CodeField, out var code) && code.TryGetInt32(out var number) && number == AccessPermissionErrorCode)
        {
            Audit.RecordOutcome(sent.TriggerId, AuditOutcomeKind.Rejected, Name, $"{subject} answered {reply}");
            RaiseOngoingIssue($"{AccessIssuePrefix}{subject}",
                $"The projector refused {subject} {(_passCode == null ? NoPassCodeNote : PassCodeNote)}: {reply}", IssueSeverity.Critical);
            if (sent.Command.Kind is RequestKind.Read or RequestKind.Reread)
                CommunicationState = CommunicationState.Okay;
        }
        else if (sent.Command.Control is { } control)
            ReportCommandRejected(sent.TriggerId, control, reply);
        else
            ReportReadRejected(sent.TriggerId, subject, reply);

        if (sent.Command.Kind == RequestKind.Control)
            Read(RequestKind.Reread, sent.Command.Property);
    }

    private void PassCodeRefused(string problem) => RaiseOngoingIssue(PassCodeIssueKey, problem, IssueSeverity.Critical);

    private void CountMissedReplies()
    {
        using (PushProperties("CountMissedReplies"))
        {
            foreach (var missed in _sent.TakeMissed())
            {
                using (Trigger.Resume(missed.TriggerId))
                {
                    Audit.RecordOutcome(missed.TriggerId, AuditOutcomeKind.NoReply, Name,
                        $"No reply to {missed.Command.Subject} within {ReplyTimeout.TotalSeconds} s");
                    if (missed.Command.Kind == RequestKind.Authenticate)
                        PassCodeRefused($"The projector did not answer the pass code within {ReplyTimeout.TotalSeconds} s");
                    else
                        LogWarning("No reply to {Subject} within {Timeout} s", missed.Command.Subject, ReplyTimeout.TotalSeconds);
                }
            }
        }
    }

    private void UpdateProperty(string property, JsonElement value, bool correctTheDevice)
    {
        if (_signals.TryGetValue(property, out var connector))
        {
            UpdateSignal(connector, value);
            return;
        }

        switch (property)
        {
            case SystemState:
                UpdatePowerState(value.GetString() ?? string.Empty, correctTheDevice);
                break;
            case MainSource:
                UpdateInput(value.GetString() ?? string.Empty, correctTheDevice);
                break;
        }
    }

    private void UpdateSignal(BarcoPulseConnector connector, JsonElement signal)
    {
        var active = signal.GetProperty(ActiveField).GetBoolean();
        var resolution = active ? signal.GetProperty(NameField).GetString() ?? string.Empty : string.Empty;
        connector.SetSignal(active, resolution);
        SetDetail(connector.Name, active ? resolution : NoSignal);
    }

    private void UpdatePowerState(string state, bool correctTheDevice)
    {
        PowerState = state switch
        {
            OnState => PowerState.On,
            ConditioningState => PowerState.Warming,
            DeconditioningState => PowerState.Cooling,
            StandbyState or EcoState or ReadyState => PowerState.Off,
            _ => PowerState.Unknown
        };

        if (PowerState == PowerState.Unknown)
        {
            LogWarning("The projector reports its system state as {State}", state);
            return;
        }

        if (correctTheDevice)
            ProcessPowerResponse();
    }

    private void UpdateInput(string source, bool correctTheDevice)
    {
        if (source == string.Empty)
            return;

        Input = _inputsBySource.GetValueOrDefault(source, Input.Unknown);
        if (correctTheDevice)
            ProcessInputResponse();
    }

    private static string SignalProperty(string source) =>
        $"image.connector.{string.Concat(source.Where(c => char.IsAsciiLetterOrDigit(c) || c == '_')).ToLowerInvariant()}.detectedsignal";

    private static string PassCodeParams(JsonNode code) => new JsonObject { [PassCodeField] = code }.ToJsonString();

    protected override void RestartPolling() { }

    protected override Task DoPoll(CancellationToken token) => Task.CompletedTask;

    protected override void DoPowerOn()
    {
        AddEvent(EventType.Power, "Sending power on");
        Send(RequestKind.Control, PowerOnMethod, null, PowerOnMethod, SystemState, PowerCommand);
    }

    protected override void DoPowerOff()
    {
        AddEvent(EventType.Power, "Sending power off");
        Send(RequestKind.Control, PowerOffMethod, null, PowerOffMethod, SystemState, PowerCommand);
    }

    protected override void DoSetInput(Input input)
    {
        AddEvent(EventType.Input, $"Sending input {input}");
        Send(RequestKind.Control, SetMethod, new JsonObject { [PropertyField] = MainSource, [ValueField] = _sources[input] }, $"{SetMethod} {MainSource}",
            MainSource, InputCommand);
    }

    protected override void DoSetVolume(int volume) { }

    protected override void DoSetAudioMute(MuteState state) { }
}
