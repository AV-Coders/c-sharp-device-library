using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AVCoders.Core;
using AVCoders.MediaPlayer;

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

public class BarcoPulse : Display, ISetTopBox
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
    private const string NotReadYet = "Not read yet: read while the projector is off";
    private const int PollsPerHealthRead = 5;
    private const int MaxMissedReplies = 3;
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
    private const string KeyMethod = "keydispatcher.sendclickevent";
    private const string ModelNameProperty = "system.modelname";
    private const string SerialNumberProperty = "system.serialnumber";
    private const string ArticleNumberProperty = "system.articlenumber";
    private const string FirmwareProperty = "system.firmwareversion";
    private const string AlarmStateProperty = "environment.alarmstate";
    private const string IlluminationStateProperty = "illumination.state";
    private const string ListCountersMethod = "statistics.listcounters";
    private const string AlarmInfoMethod = "environment.getalarminfo";

    private const string AlarmStateLabel = "Alarm State";
    private const string IlluminationLabel = "Illumination";
    private const string AlarmsLabel = "Alarms";
    private const string NoAlarms = "None";
    private const string AlarmOk = "Ok";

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
    private const string KeyField = "key";
    private const string UnitField = "unit";
    private const string SeverityField = "severity";
    private const string SourceField = "source";
    private const string DescriptionField = "description";
    private const string CustomMessageField = "custommessage";

    private enum RequestKind
    {
        Authenticate,
        Subscribe,
        Read,
        Reread,
        Control,
        RemoteKey,
        DetailSubscribe,
        DetailRead,
        PolledRead
    }

    private sealed record BarcoRequest(int Id, RequestKind Kind, string Subject, string Property, ControlCommand? Control, BarcoRead? Read, int Connection);

    private sealed record BarcoRead(string Name, string Method, string? Property, string IssueKey, string Label)
    {
        public string Subject => Property == null ? Method : $"{Method} {Property}";
    }

    private static readonly ControlCommand PowerCommand = new(PowerAction);
    private static readonly ControlCommand InputCommand = new(InputAction);
    private static readonly ControlCommand SubscribeCommand = new(SubscribeAction);

    private static readonly string[] LiveDetailProperties = [AlarmStateProperty, IlluminationStateProperty];

    private static readonly Dictionary<string, string> DetailLabels = new()
    {
        { AlarmStateProperty, AlarmStateLabel },
        { IlluminationStateProperty, IlluminationLabel },
        { AlarmInfoMethod, AlarmsLabel },
    };

    private static readonly BarcoRead ModelRead = new("model name", GetMethod, ModelNameProperty, "model-read", "Model");
    private static readonly BarcoRead SerialRead = new("serial number", GetMethod, SerialNumberProperty, "serial-read", "Serial Number");
    private static readonly BarcoRead ArticleRead = new("article number", GetMethod, ArticleNumberProperty, "article-number-read", "Article Number");
    private static readonly BarcoRead FirmwareRead = new("firmware version", GetMethod, FirmwareProperty, "firmware-read", "Firmware");
    private static readonly BarcoRead CountersRead = new("counters", ListCountersMethod, null, "counters-read", "Counters");
    private static readonly BarcoRead[] IdentityReads = [ModelRead, SerialRead, ArticleRead, FirmwareRead];

    private static readonly Dictionary<string, DetailTone> AlarmTones = new()
    {
        { AlarmOk, DetailTone.Normal },
        { "Warning", DetailTone.Warning },
        { "Alert", DetailTone.Error },
        { "Error", DetailTone.Error },
        { "Fatal", DetailTone.Error },
    };

    private static readonly string[] UnitlessCounters = ["none", "number"];

    private static readonly Dictionary<RemoteButton, string> RemoteButtonMap = new()
    {
        { RemoteButton.Button1, "RC_1" },
        { RemoteButton.Button2, "RC_2" },
        { RemoteButton.Button3, "RC_3" },
        { RemoteButton.Button4, "RC_4" },
        { RemoteButton.Button5, "RC_5" },
        { RemoteButton.Button6, "RC_6" },
        { RemoteButton.Button7, "RC_7" },
        { RemoteButton.Button8, "RC_8" },
        { RemoteButton.Button9, "RC_9" },
        { RemoteButton.Button0, "RC_0" },
        { RemoteButton.Enter, "RC_OK" },
        { RemoteButton.Up, "RC_UP" },
        { RemoteButton.Down, "RC_DOWN" },
        { RemoteButton.Left, "RC_LEFT" },
        { RemoteButton.Right, "RC_RIGHT" },
        { RemoteButton.Back, "RC_BACK" },
        { RemoteButton.Menu, "RC_MENU" },
        { RemoteButton.PowerOn, "RC_POWER_ON" },
        { RemoteButton.PowerOff, "RC_POWER_OFF" },
    };

    public IReadOnlyDictionary<Input, BarcoPulseConnector> Connectors { get; }

    private readonly int? _passCode;
    private readonly IReadOnlyDictionary<Input, string> _sources;
    private readonly IReadOnlyDictionary<string, Input> _inputsBySource;
    private readonly IReadOnlyDictionary<string, BarcoPulseConnector> _signals;
    private readonly SentCommandTracker<BarcoRequest> _sent;
    private readonly ITimer _missedReplyCheck;
    private readonly object _readsLock = new();
    private readonly HashSet<BarcoRead> _owedIdentity = [..IdentityReads];
    private readonly Dictionary<BarcoRead, int> _missedReplies = new();
    private bool _countersUnsupported;
    private int _polls;
    private int _connection;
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
        foreach (var read in IdentityReads)
            SetDetail(read.Label, NotReadYet);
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
            foreach (var property in LiveDetailProperties)
                RemoveDetail(DetailLabels[property]);
            RemoveDetail(AlarmsLabel);
            return;
        }

        lock (_readsLock)
        {
            _connection++;
            _owedIdentity.UnionWith(IdentityReads);
            _missedReplies.Clear();
            _countersUnsupported = false;
            _polls = 0;
        }
        if (_passCode is { } passCode)
            Send(RequestKind.Authenticate, AuthenticateMethod, new JsonObject { [PassCodeField] = passCode }, AuthenticateMethod, string.Empty, null);
        string[] properties = [.._signals.Keys, SystemState, MainSource];
        Send(RequestKind.Subscribe, SubscribeMethod,
            new JsonObject { [PropertyField] = new JsonArray(properties.Select(property => (JsonNode)property).ToArray()) }, SubscribeMethod, string.Empty,
            SubscribeCommand);
        foreach (var property in properties)
            Read(RequestKind.Read, property);

        Send(RequestKind.DetailSubscribe, SubscribeMethod,
            new JsonObject { [PropertyField] = new JsonArray(LiveDetailProperties.Select(property => (JsonNode)property).ToArray()) },
            $"{SubscribeMethod} {string.Join(' ', LiveDetailProperties)}", string.Empty, null);
        foreach (var property in LiveDetailProperties)
            Read(RequestKind.DetailRead, property);
    }

    private void Read(RequestKind kind, string property) =>
        Send(kind, GetMethod, new JsonObject { [PropertyField] = property }, $"{GetMethod} {property}", property, null);

    private void SendRead(BarcoRead read) =>
        Send(RequestKind.PolledRead, read.Method, read.Property == null ? null : new JsonObject { [PropertyField] = read.Property }, read.Subject,
            read.Property ?? read.Method, null, read);

    private void Send(RequestKind kind, string method, JsonObject? parameters, string subject, string property, ControlCommand? control,
        BarcoRead? read = null)
    {
        var request = new BarcoRequest(Interlocked.Increment(ref _nextId), kind, subject, property, control, read, Volatile.Read(ref _connection));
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
            case RequestKind.RemoteKey:
                ClearCommandIssues(request);
                break;
            case RequestKind.DetailSubscribe:
                break;
            case RequestKind.DetailRead:
                ShowDetail(request.Property, message);
                break;
            case RequestKind.PolledRead:
                ShowPolledRead(request.Read!, request.Connection, message);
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
        if (sent.Command.Read is { } read)
        {
            if (!StopReading(read, sent.Command.Connection))
                return;
            ReportReadRejected(sent.TriggerId, subject, reply);
            SetDetail(read.Label, $"Not supported: {reply}", DetailTone.Normal);
            ResolveIssue(read.IssueKey);
            return;
        }

        if (sent.Command.Kind is RequestKind.DetailSubscribe or RequestKind.DetailRead)
        {
            ReportReadRejected(sent.TriggerId, subject, reply);
            if (DetailLabels.TryGetValue(sent.Command.Property, out var label))
                SetDetail(label, $"Not supported: {reply}", DetailTone.Normal);
            return;
        }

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

    private bool IsFromAnEarlierConnection(BarcoRead read, int connection)
    {
        if (connection == _connection)
            return false;
        LogDebug("Ignored the reply to the {Read} read {Subject}: it was sent before the projector reconnected", read.Name, read.Subject);
        return true;
    }

    private bool ReadAnswered(BarcoRead read, int connection)
    {
        lock (_readsLock)
        {
            if (IsFromAnEarlierConnection(read, connection))
                return false;
            _owedIdentity.Remove(read);
            _missedReplies.Remove(read);
            return true;
        }
    }

    private bool StopReading(BarcoRead read, int connection)
    {
        lock (_readsLock)
        {
            if (IsFromAnEarlierConnection(read, connection))
                return false;
            _owedIdentity.Remove(read);
            _missedReplies.Remove(read);
            if (read == CountersRead)
                _countersUnsupported = true;
            return true;
        }
    }

    private void CountMiss(BarcoRead read, int connection, string reply)
    {
        int missed;
        lock (_readsLock)
        {
            if (IsFromAnEarlierConnection(read, connection))
                return;
            missed = _missedReplies.GetValueOrDefault(read) + 1;
            _missedReplies[read] = missed;
        }
        if (missed < MaxMissedReplies)
        {
            LogInformation("The {Read} read {Subject} got {Reply}, asking again on a later poll ({Missed} of {MaxMissedReplies})",
                read.Name, read.Subject, reply, missed, MaxMissedReplies);
            return;
        }
        RaiseOngoingIssue(read.IssueKey,
            $"The projector did not answer the {read.Name} read {read.Subject} {MaxMissedReplies} times in a row, the last was {reply}",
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
                    Audit.RecordOutcome(missed.TriggerId, AuditOutcomeKind.NoReply, Name,
                        $"No reply to {missed.Command.Subject} within {ReplyTimeout.TotalSeconds} s");
                    if (missed.Command.Kind == RequestKind.Authenticate)
                        PassCodeRefused($"The projector did not answer the pass code within {ReplyTimeout.TotalSeconds} s");
                    else if (missed.Command.Read is { } read)
                        CountMiss(read, missed.Command.Connection, $"no reply within {ReplyTimeout.TotalSeconds} s");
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
            case AlarmStateProperty:
                ShowAlarmState(TextOf(value, value.GetRawText()));
                break;
            case IlluminationStateProperty:
                SetDetail(IlluminationLabel, TextOf(value, value.GetRawText()));
                break;
        }
    }

    private void ShowDetail(string subject, JsonElement message)
    {
        var reply = message.GetRawText();
        if (!message.TryGetProperty(ResultField, out var result))
        {
            SetDetail(DetailLabels[subject], reply);
            return;
        }

        switch (subject)
        {
            case AlarmInfoMethod:
                ShowAlarms(result, reply);
                break;
            case AlarmStateProperty:
                ShowAlarmState(TextOf(result, reply));
                break;
            case IlluminationStateProperty:
                SetDetail(IlluminationLabel, TextOf(result, reply));
                break;
        }
    }

    private void ShowPolledRead(BarcoRead read, int connection, JsonElement message)
    {
        var reply = message.GetRawText();
        var expected = read == CountersRead ? JsonValueKind.Array : JsonValueKind.String;
        if (!message.TryGetProperty(ResultField, out var result) || result.ValueKind != expected)
        {
            CountMiss(read, connection, reply);
            return;
        }
        if (!ReadAnswered(read, connection))
            return;
        if (read == CountersRead)
            ShowCounters(result);
        else
            SetDetail(read.Label, TextOf(result, reply));
        ResolveIssue(read.IssueKey);
    }

    private void ShowAlarmState(string state)
    {
        SetDetail(AlarmStateLabel, state, AlarmTones.GetValueOrDefault(state, DetailTone.Normal));
        if (state == AlarmOk)
            RemoveDetail(AlarmsLabel);
        else
            Send(RequestKind.DetailRead, AlarmInfoMethod, null, AlarmInfoMethod, AlarmInfoMethod, null);
    }

    private void ShowAlarms(JsonElement alarms, string reply)
    {
        if (alarms.ValueKind != JsonValueKind.Array)
        {
            SetDetail(AlarmsLabel, reply);
            return;
        }
        var shown = alarms.EnumerateArray().Select(AlarmText).ToList();
        SetDetail(AlarmsLabel, shown.Count == 0 ? NoAlarms : string.Join("; ", shown));
    }

    private static string AlarmText(JsonElement alarm)
    {
        var text = $"{FieldOf(alarm, SeverityField)}: {FieldOf(alarm, SourceField)}: {FieldOf(alarm, DescriptionField)}";
        var custom = FieldOf(alarm, CustomMessageField);
        return custom == string.Empty ? text : $"{text} ({custom})";
    }

    private void ShowCounters(JsonElement counters)
    {
        RemoveDetail(CountersRead.Label);
        foreach (var counter in counters.EnumerateArray())
        {
            var unit = FieldOf(counter, UnitField);
            var value = counter.TryGetProperty(ValueField, out var number) ? number.GetRawText() : string.Empty;
            SetDetail(FieldOf(counter, NameField), UnitlessCounters.Contains(unit) ? value : $"{value} {unit}");
        }
    }

    private static string FieldOf(JsonElement element, string field) =>
        element.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;

    private static string TextOf(JsonElement value, string raw) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : raw;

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

    protected override Task DoPoll(CancellationToken token)
    {
        if (CommunicationClient.ConnectionState != ConnectionState.Connected || PowerState != PowerState.Off)
            return Task.CompletedTask;
        List<BarcoRead> reads;
        lock (_readsLock)
        {
            reads = IdentityReads.Where(_owedIdentity.Contains).ToList();
            if (_polls++ % PollsPerHealthRead == 0 && !_countersUnsupported)
                reads.Add(CountersRead);
        }
        foreach (var read in reads)
            SendRead(read);
        return Task.CompletedTask;
    }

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

        Send(RequestKind.RemoteKey, KeyMethod, new JsonObject { [KeyField] = key }, $"{KeyMethod} {key}", string.Empty,
            new ControlCommand(RemoteButtonAction, button.ToString()));
        if (button is RemoteButton.PowerOn or RemoteButton.PowerOff)
            DesiredPowerState = PowerState.Unknown;
    }

    public void ChannelUp() => SendIRCode(RemoteButton.ChannelUp);

    public void ChannelDown() => SendIRCode(RemoteButton.ChannelDown);

    public void SetChannel(int channel)
    {
        using (PushProperties("SetChannel"))
            LogWarning("SetChannel is not supported");
        AddEvent(EventType.Error, "SetChannel is not supported");
    }

    public void ToggleSubtitles()
    {
        using (PushProperties("ToggleSubtitles"))
            LogWarning("ToggleSubtitles is not supported");
        AddEvent(EventType.Error, "ToggleSubtitles is not supported");
    }
}
