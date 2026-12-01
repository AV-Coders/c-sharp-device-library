using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using AVCoders.Core;

namespace AVCoders.Lighting;

public record CasambiScene(string Name, int Id, IReadOnlyList<int> UnitIds) : LightPreset(Name);

public record CasambiGroup(string Name, int Id, IReadOnlyList<int> UnitIds);

public record CasambiUnit(string Name, int Id, string Type, int GroupId, string Address, string FirmwareVersion, string FixtureId);

public delegate void CasambiSceneListHandler(IReadOnlyList<CasambiScene> scenes);

public delegate void CasambiGroupListHandler(IReadOnlyList<CasambiGroup> groups);

public delegate void CasambiUnitListHandler(IReadOnlyList<CasambiUnit> units);

public class CasambiNetwork : DeviceBase
{
    public const string Host = "door.casambi.com";
    public const string WebSocketPath = "/v1/bridge/";
    public const ushort Port = 443;
    public const string RestProtocol = "https";
    public const string WebSocketProtocol = "wss";
    public static readonly TimeSpan PingInterval = TimeSpan.FromMinutes(4);
    public static readonly TimeSpan LoginRetryInterval = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan RejectedLoginRetryInterval = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan GatewayWait = TimeSpan.FromSeconds(30);

    internal const int MinimumLevel = 0;
    internal const int MaximumLevel = 100;
    internal const double PercentScale = 100.0;

    private const string ApiKeyHeader = "X-Casambi-Key";
    private const string SessionHeader = "X-Casambi-Session";
    private const string JsonContentType = "application/json";
    private const int Wire = 1;
    private const int FrontendClientType = 1;
    private const int MissedPingsBeforeIssue = 3;
    private const string NoWireStatus = "none";
    private const string NoReply = "no reply";
    private const string GroupUnitIdProperty = "id";
    private const string GroupUnitIdPropertyInNetwork = "0";

    private const string OpenWireSucceed = "openWireSucceed";
    private const string KeyAuthenticateFailed = "keyAuthenticateFailed";
    private const string KeyAuthorizeFailed = "keyAuthorizeFailed";
    private const string InvalidSession = "invalidSession";
    private const string TooManyWires = "tooManyWires";
    private const string OneWirePerNetwork = "Only one wire allowed per network!";
    private const string TooManyWiresOpened = "Too many wires opened!";
    private const string InvalidValueType = "invalidValueType";
    private const string InvalidData = "invalidData";
    private const string UnitChanged = "unitChanged";
    private const string PeerChanged = "peerChanged";
    private const string NetworkUpdated = "networkUpdated";
    private const string Pong = "pong";

    private const string LoginIssueKey = "login";
    private const string SessionIssueKey = "session";
    private const string ApiKeyIssueKey = "api-key";
    private const string WireIssueKey = "wire";
    private const string GatewayIssueKey = "gateway";
    private const string InventoryIssueKey = "inventory";
    private const string RejectedCommandIssueKey = "rejected-command";
    private const string WireStatusIssueKey = "wire-status";
    private const string PingIssueKey = "unanswered-ping";

    private const string NetworkIdLabel = "Network ID";
    private const string NetworkNameLabel = "Network Name";
    private const string GatewayLabel = "Gateway";
    private const string RevisionLabel = "Revision";
    private const string GradeLabel = "Grade";
    private const string NetworkTypeLabel = "Network Type";
    private const string TimezoneLabel = "Timezone";
    private const string WireStatusLabel = "Wire Status";
    private const string PeerLabel = "Last Peer Change";

    private readonly RestComms _restClient;
    private readonly WebSocketClient _webSocket;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<int, CasambiLight> _lights = new();
    private readonly object _loginLock = new();
    private readonly string _networkId;
    private readonly Uri _sessionUri;
    private readonly Uri _networkUri;
    private readonly ITimer _pingTimer;
    private string _apiKey;
    private string _email;
    private string _password;
    private string _sentEmail = string.Empty;
    private ITimer? _loginTimer;
    private ITimer? _inventoryTimer;
    private ITimer? _gatewayTimer;
    private bool _loggingIn;
    private bool _loginChanged;
    private long _lastLoginReply;
    private volatile string? _sessionId;
    private volatile bool _socketHeld;
    private volatile bool _wireOpen;
    private volatile bool _gatewayWaitStarted;
    private volatile bool _gatewaySeen;
    private volatile bool _awaitingPong;
    private volatile bool _inventoryLoaded;
    private volatile bool _inventoryReplied;
    private volatile string _lastSent = string.Empty;
    private volatile string _lastWireStatus = NoWireStatus;
    private volatile IReadOnlyList<CasambiScene> _scenes = [];
    private volatile IReadOnlyList<CasambiGroup> _groups = [];
    private volatile IReadOnlyList<CasambiUnit> _units = [];

    public CasambiSceneListHandler? ScenesChangeHandlers;
    public CasambiGroupListHandler? GroupsChangeHandlers;
    public CasambiUnitListHandler? UnitsChangeHandlers;

    public CasambiNetwork(string name, RestComms restClient, WebSocketClient webSocket, string apiKey, string networkId,
        string email, string password, TimeProvider? timeProvider = null) : base(name, webSocket)
    {
        _restClient = restClient;
        _webSocket = webSocket;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _apiKey = apiKey;
        _networkId = networkId;
        _email = email;
        _password = password;
        _sessionUri = new Uri($"/v1/networks/{Uri.EscapeDataString(networkId)}/session", UriKind.Relative);
        _networkUri = new Uri($"/v1/networks/{Uri.EscapeDataString(networkId)}", UriKind.Relative);
        SetDetail(NetworkIdLabel, networkId);

        _restClient.HttpResponseHandlers += HandleRestResponse;
        _webSocket.ResponseHandlers += HandleMessage;
        _webSocket.ConnectionStateHandlers -= HandleRequestedDisconnect;
        _webSocket.ConnectionStateHandlers += HandleConnectionState;
        _restClient.AddDefaultHeader(ApiKeyHeader, apiKey);
        DropTheSession();
        _webSocket.AddSubProtocol(apiKey);
        using (ExecutionContext.SuppressFlow())
            _pingTimer = _timeProvider.CreateTimer(HandlePingTimer, null, PingInterval, PingInterval);
        Login();
    }

    public IReadOnlyList<CasambiScene> Scenes
    {
        get => _scenes;
        private set
        {
            if (_scenes.Count == value.Count && _scenes.Zip(value).All(pair => pair.First.Id == pair.Second.Id
                    && pair.First.Name == pair.Second.Name && pair.First.UnitIds.SequenceEqual(pair.Second.UnitIds)))
                return;
            _scenes = value;
            ScenesChangeHandlers?.Invoke(value);
        }
    }

    public IReadOnlyList<CasambiGroup> Groups
    {
        get => _groups;
        private set
        {
            if (_groups.Count == value.Count && _groups.Zip(value).All(pair => pair.First.Id == pair.Second.Id
                    && pair.First.Name == pair.Second.Name && pair.First.UnitIds.SequenceEqual(pair.Second.UnitIds)))
                return;
            _groups = value;
            GroupsChangeHandlers?.Invoke(value);
        }
    }

    public IReadOnlyList<CasambiUnit> Units
    {
        get => _units;
        private set
        {
            if (_units.SequenceEqual(value))
                return;
            _units = value;
            UnitsChangeHandlers?.Invoke(value);
        }
    }

    public void Login()
    {
        using (PushProperties())
        {
            lock (_loginLock)
            {
                if (_loggingIn)
                {
                    _loginChanged = true;
                    LogDebug("A login is waiting for its reply, logging in again when it arrives");
                    return;
                }
                SendLogin();
            }
        }
    }

    public void SetCredentials(string email, string password)
    {
        using (PushProperties())
        lock (_loginLock)
        {
            _email = email;
            _password = password;
            AddEvent(EventType.Other, $"Credentials changed, logging in as {email}");
            DropTheSession();
            Login();
        }
    }

    public void SetApiKey(string apiKey)
    {
        using (PushProperties())
        lock (_loginLock)
        {
            DropTheSession();
            _restClient.AddDefaultHeader(ApiKeyHeader, apiKey);
            _webSocket.RemoveSubProtocol(_apiKey);
            _webSocket.AddSubProtocol(apiKey);
            _apiKey = apiKey;
            AddEvent(EventType.Other, "API key changed, logging in");
            Login();
        }
    }

    public void RecallScene(int sceneId, int level = MaximumLevel)
    {
        using (PushProperties())
        {
            if (level is < MinimumLevel or > MaximumLevel)
            {
                LogWarning("Not recalling scene {SceneId} at level {Level} as it is out of range, must be between {MinimumLevel} and {MaximumLevel}",
                    sceneId, level, MinimumLevel, MaximumLevel);
                return;
            }
            if (_inventoryLoaded && _scenes.All(scene => scene.Id != sceneId))
                LogWarning("Scene {SceneId} is not in network {NetworkId}, its scenes are {SceneIds}",
                    sceneId, _networkId, string.Join(", ", _scenes.Select(scene => scene.Id)));
            if (SendControl($"{{\"wire\":{Wire},\"method\":\"controlScene\",\"id\":{sceneId},\"level\":{Fraction(level)}}}"))
                AddEvent(EventType.Preset, $"Recalled scene {sceneId} at {level}%");
        }
    }

    public void SetGroupLevel(int groupId, int level)
    {
        using (PushProperties())
        {
            if (level is < MinimumLevel or > MaximumLevel)
            {
                LogWarning("Not setting group {GroupId} to level {Level} as it is out of range, must be between {MinimumLevel} and {MaximumLevel}",
                    groupId, level, MinimumLevel, MaximumLevel);
                return;
            }
            if (_inventoryLoaded && _groups.All(group => group.Id != groupId))
                LogWarning("Group {GroupId} is not in network {NetworkId}, its groups are {GroupIds}",
                    groupId, _networkId, string.Join(", ", _groups.Select(group => group.Id)));
            if (SendControl($"{{\"wire\":{Wire},\"method\":\"controlGroup\",\"id\":{groupId},\"level\":{Fraction(level)}}}"))
                AddEvent(EventType.Level, $"Set group {groupId} to {level}%");
        }
    }

    public void SetNetworkLevel(int level)
    {
        using (PushProperties())
        {
            if (level is < MinimumLevel or > MaximumLevel)
            {
                LogWarning("Not setting the network to level {Level} as it is out of range, must be between {MinimumLevel} and {MaximumLevel}",
                    level, MinimumLevel, MaximumLevel);
                return;
            }
            if (SendControl($"{{\"wire\":{Wire},\"method\":\"controlNetwork\",\"level\":{Fraction(level)}}}"))
                AddEvent(EventType.Level, $"Set the network to {level}%");
        }
    }

    public void SetUnitsLevel(IReadOnlyList<int> unitIds, int level)
    {
        using (PushProperties())
        {
            if (level is < MinimumLevel or > MaximumLevel)
            {
                LogWarning("Not setting units {UnitIds} to level {Level} as it is out of range, must be between {MinimumLevel} and {MaximumLevel}",
                    string.Join(", ", unitIds), level, MinimumLevel, MaximumLevel);
                return;
            }
            if (unitIds.Count == 0)
            {
                LogWarning("Not setting units to level {Level}, no unit ids were given", level);
                return;
            }
            var unknown = unitIds.Where(unitId => _units.All(unit => unit.Id != unitId)).ToList();
            if (_inventoryLoaded && unknown.Count > 0)
                LogWarning("Units {UnitIds} are not in network {NetworkId}, its units are {KnownUnitIds}",
                    string.Join(", ", unknown), _networkId, string.Join(", ", _units.Select(unit => unit.Id)));
            if (SendControl($"{{\"wire\":{Wire},\"method\":\"controlUnits\",\"targetControls\":{{\"Dimmer\":{{\"value\":{Fraction(level)}}}}},\"ids\":[{string.Join(",", unitIds)}]}}"))
                AddEvent(EventType.Level, $"Set units {string.Join(", ", unitIds)} to {level}%");
        }
    }

    public override void PowerOn() { }

    public override void PowerOff() { }

    internal void Register(CasambiLight light)
    {
        using (PushProperties())
        {
            if (!_lights.TryAdd(light.UnitId, light))
                LogWarning("Unit {UnitId} is already registered as {Existing}, {Name} will not receive its state",
                    light.UnitId, _lights[light.UnitId].Name, light.Name);
            if (_inventoryLoaded)
                light.HandleInventory(_units);
        }
    }

    internal bool ControlUnit(int unitId, string targetControls)
    {
        using (PushProperties())
            return SendControl($"{{\"wire\":{Wire},\"method\":\"controlUnit\",\"id\":{unitId},\"targetControls\":{targetControls}}}");
    }

    internal static string Fraction(int percent) => Number(percent / PercentScale);

    internal static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private bool SendControl(string message)
    {
        if (!_wireOpen)
        {
            LogWarning("Not sending {Command}, the wire is not open: the socket is {ConnectionState}, the last wire status is {WireStatus} and there is {Session}",
                message, _webSocket.ConnectionState, _lastWireStatus, _sessionId == null ? "no session" : "a session");
            return false;
        }
        _lastSent = message;
        _webSocket.Send(message);
        return true;
    }

    private void SendLogin()
    {
        _loggingIn = true;
        _loginChanged = false;
        _sentEmail = _email;
        ArmLoginTimer(LoginRetryInterval);
        _ = _restClient.Post(_sessionUri,
            $"{{\"email\":{JsonSerializer.Serialize(_email)},\"password\":{JsonSerializer.Serialize(_password)}}}", JsonContentType);
    }

    private void DropTheSession()
    {
        lock (_loginLock)
        {
            _sessionId = null;
            Interlocked.Exchange(ref _inventoryTimer, null)?.Dispose();
            if (_webSocket.DesiredConnectionState == ConnectionState.Disconnected)
                return;
            _socketHeld = true;
            _webSocket.Disconnect();
        }
    }

    private bool Blocked() => GetOngoingIssues().Any(issue =>
        issue.Key is LoginIssueKey or ApiKeyIssueKey or SessionIssueKey or WireIssueKey);

    private void ArmLoginTimer(TimeSpan dueTime)
    {
        ITimer timer;
        using (ExecutionContext.SuppressFlow())
            timer = _timeProvider.CreateTimer(HandleLoginTimer, null, dueTime, Timeout.InfiniteTimeSpan);
        Interlocked.Exchange(ref _loginTimer, timer)?.Dispose();
    }

    private void HandleLoginTimer(object? state)
    {
        using (Trigger.Begin())
        using (PushProperties())
        {
            try
            {
                string? unanswered;
                lock (_loginLock)
                {
                    unanswered = _loggingIn ? _sentEmail : null;
                    SendLogin();
                }
                if (unanswered != null)
                    ReportLoginFailure($"Casambi answered the login for {unanswered} at {_restClient.Host}{_sessionUri} with {NoReply}. Trying again every {LoginRetryInterval.TotalSeconds} s");
            }
            catch (Exception e)
            {
                LogException(e, "Logging in to Casambi failed");
            }
        }
    }

    private void HandleInventoryTimer(object? state)
    {
        using (Trigger.Begin())
        using (PushProperties())
        {
            try
            {
                if (_sessionId == null)
                    return;
                if (!_inventoryReplied)
                    RaiseOngoingIssue(InventoryIssueKey, $"Casambi answered the read of network {_networkId} with {NoReply}");
                ReadInventory();
            }
            catch (Exception e)
            {
                LogException(e, "Reading the Casambi network failed");
            }
        }
    }

    private void HandlePingTimer(object? state)
    {
        using (Trigger.Begin())
        using (PushProperties())
        {
            try
            {
                if (_webSocket.ConnectionState != ConnectionState.Connected)
                    return;
                if (!_wireOpen)
                {
                    OpenWire();
                    return;
                }
                if (_awaitingPong)
                {
                    RaiseMomentaryIssue("Casambi did not answer the last ping, reconnecting", PingIssueKey, escalateAfter: MissedPingsBeforeIssue);
                    _awaitingPong = false;
                    _webSocket.Reconnect();
                    return;
                }
                _awaitingPong = true;
                _webSocket.Send($"{{\"method\":\"ping\",\"wire\":{Wire}}}");
            }
            catch (Exception e)
            {
                LogException(e, "Sending the Casambi ping failed");
            }
        }
    }

    private void HandleGatewayTimer(object? state)
    {
        using (Trigger.Begin())
        using (PushProperties())
        {
            try
            {
                if (!_wireOpen || _gatewaySeen)
                    return;
                RaiseOngoingIssue(GatewayIssueKey,
                    $"The wire to network {_networkId} opened but Casambi sent no unitChanged or online peerChanged within {GatewayWait.TotalSeconds} s: no Casambi gateway is online on site",
                    IssueSeverity.Critical);
                CommunicationState = CommunicationState.Error;
            }
            catch (Exception e)
            {
                LogException(e, "Reporting the missing Casambi gateway failed");
            }
        }
    }

    private void HandleConnectionState(ConnectionState connectionState)
    {
        using (PushProperties())
        {
            _wireOpen = false;
            _awaitingPong = false;
            _gatewayWaitStarted = false;
            _gatewaySeen = false;
            _lastWireStatus = NoWireStatus;
            RemoveDetail(WireStatusLabel);
            Interlocked.Exchange(ref _gatewayTimer, null)?.Dispose();
            if (connectionState == ConnectionState.Connected)
            {
                OpenWire();
                return;
            }
            foreach (var light in _lights.Values)
                light.HandleWireClosed();
            if (_webSocket.DesiredConnectionState == ConnectionState.Disconnected && !_socketHeld)
                CommunicationState = CommunicationState.NotAttempted;
            else
                CommunicationState = Blocked() ? CommunicationState.Error : CommunicationState.Unknown;
        }
    }

    // The server closes the socket a few seconds after the connect unless an open message follows it
    private void OpenWire()
    {
        if (_sessionId is not { } sessionId)
        {
            LogDebug("Not opening the wire, there is no session");
            return;
        }
        _webSocket.Send($"{{\"method\":\"open\",\"id\":{JsonSerializer.Serialize(_networkId)},\"session\":{JsonSerializer.Serialize(sessionId)},\"ref\":\"{InstanceUid}\",\"wire\":{Wire},\"type\":{FrontendClientType}}}");
    }

    private void HandleRestResponse(HttpResponseMessage response)
    {
        using (PushProperties())
        {
            var path = response.RequestMessage?.RequestUri?.AbsolutePath;
            if (string.IsNullOrEmpty(path))
            {
                LogWarning("Ignoring a response that does not identify its request");
                return;
            }

            if (path == _sessionUri.OriginalString)
                HandleSessionReply(response);
            else if (path == _networkUri.OriginalString)
                HandleNetworkReply(response);
            else
                LogDebug("Ignoring the reply to {Path}", path);
        }
    }

    private void HandleSessionReply(HttpResponseMessage response)
    {
        lock (_loginLock)
            UseSessionReply(response);
    }

    private void UseSessionReply(HttpResponseMessage response)
    {
        if (!_loggingIn)
        {
            LogDebug("Ignoring a login reply with HTTP {Status}, no login is waiting for one", (int)response.StatusCode);
            return;
        }
        _loggingIn = false;
        if (_loginChanged)
        {
            LogDebug("Discarding the login reply with HTTP {Status}, a login was asked for while it was in flight", (int)response.StatusCode);
            SendLogin();
            return;
        }
        var sentEmail = _sentEmail;

        var body = ReadBody(response);
        if (!response.IsSuccessStatusCode)
        {
            var rejected = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
            var retry = rejected ? RejectedLoginRetryInterval : LoginRetryInterval;
            ArmLoginTimer(retry);
            ReportLoginFailure($"Casambi answered the login for {sentEmail} with HTTP {(int)response.StatusCode} {response.ReasonPhrase}: {body}. Trying again in {retry.TotalSeconds} s");
            return;
        }

        string? sessionId = null;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(_networkId, out var network)
                && network.ValueKind == JsonValueKind.Object
                && network.TryGetProperty("sessionId", out var session)
                && session.ValueKind == JsonValueKind.String)
                sessionId = session.GetString();
        }
        catch (JsonException e)
        {
            LogException(e, $"Unable to parse the login reply {body}");
        }

        if (string.IsNullOrEmpty(sessionId))
        {
            ArmLoginTimer(RejectedLoginRetryInterval);
            ReportLoginFailure($"The reply to the login for {sentEmail} has no sessionId for network {_networkId}: {body}. Trying again in {RejectedLoginRetryInterval.TotalSeconds} s");
            return;
        }

        Interlocked.Exchange(ref _loginTimer, null)?.Dispose();
        _lastLoginReply = _timeProvider.GetTimestamp();
        ResolveIssue(LoginIssueKey);
        if (CommunicationState == CommunicationState.Error && !Blocked())
            CommunicationState = CommunicationState.Unknown;
        _sessionId = sessionId;
        _restClient.AddDefaultHeader(SessionHeader, sessionId);
        AddEvent(EventType.Connection, "Logged in");
        ReadInventory();
        if (_socketHeld)
        {
            _socketHeld = false;
            _webSocket.Connect();
        }
        else if (_wireOpen)
            _webSocket.Reconnect();
        else if (_webSocket.ConnectionState == ConnectionState.Connected)
            OpenWire();
    }

    private void ReportLoginFailure(string message)
    {
        LogError("{Message}", message);
        DropTheSession();
        RaiseOngoingIssue(LoginIssueKey, message, IssueSeverity.Critical);
        CommunicationState = CommunicationState.Error;
    }

    private void ReadInventory()
    {
        _inventoryReplied = false;
        ITimer timer;
        using (ExecutionContext.SuppressFlow())
            timer = _timeProvider.CreateTimer(HandleInventoryTimer, null, LoginRetryInterval, Timeout.InfiniteTimeSpan);
        Interlocked.Exchange(ref _inventoryTimer, timer)?.Dispose();
        _ = _restClient.Get(_networkUri);
    }

    private void HandleNetworkReply(HttpResponseMessage response)
    {
        var body = ReadBody(response);
        var sentSession = response.RequestMessage!.Headers.TryGetValues(SessionHeader, out var values) ? values.FirstOrDefault() : null;
        if (_sessionId is not { } currentSession || sentSession != currentSession)
        {
            LogDebug("Ignoring the HTTP {Status} reply to a network read that was not sent with the current session", (int)response.StatusCode);
            return;
        }
        if (response.StatusCode == HttpStatusCode.Gone)
        {
            HandleRejectedSession($"Casambi answered the network read with HTTP 410 {response.ReasonPhrase}: {body}");
            return;
        }

        _inventoryReplied = true;
        if (!response.IsSuccessStatusCode)
        {
            RaiseOngoingIssue(InventoryIssueKey,
                $"Casambi answered the read of network {_networkId} with HTTP {(int)response.StatusCode} {response.ReasonPhrase}: {body}");
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var network = document.RootElement;
            var units = ReadUnits(network);
            var scenes = ReadScenes(network);
            var groups = ReadGroups(network);
            ShowNetworkDetail(network, "name", NetworkNameLabel);
            ShowNetworkDetail(network, "revision", RevisionLabel);
            ShowNetworkDetail(network, "grade", GradeLabel);
            ShowNetworkDetail(network, "type", NetworkTypeLabel);
            ShowNetworkDetail(network, "timezone", TimezoneLabel);
            if (network.TryGetProperty("gateway", out var gateway))
                SetDetail(GatewayLabel, gateway.ValueKind == JsonValueKind.Object && gateway.TryGetProperty("name", out var gatewayName)
                    ? Text(gatewayName)
                    : gateway.GetRawText());
            else
                RemoveDetail(GatewayLabel);
            Units = units;
            Scenes = scenes;
            Groups = groups;
            _inventoryLoaded = true;
            Interlocked.Exchange(ref _inventoryTimer, null)?.Dispose();
            ResolveIssue(InventoryIssueKey);
            ResolveIssue(SessionIssueKey);
            foreach (var light in _lights.Values)
                light.HandleInventory(units);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            LogException(e, $"Unable to read the network from {body}");
            RaiseOngoingIssue(InventoryIssueKey, $"The reply to the read of network {_networkId} could not be read ({e.Message}): {body}");
        }
    }

    private void ShowNetworkDetail(JsonElement network, string property, string label)
    {
        if (network.TryGetProperty(property, out var value))
            SetDetail(label, Text(value));
    }

    private static List<CasambiUnit> ReadUnits(JsonElement network)
    {
        List<CasambiUnit> units = [];
        if (!network.TryGetProperty("units", out var list))
            return units;
        foreach (var entry in list.EnumerateObject())
        {
            var unit = entry.Value;
            units.Add(new CasambiUnit(TextOf(unit, "name"), unit.GetProperty("id").GetInt32(), TextOf(unit, "type"),
                unit.TryGetProperty("groupId", out var groupId) ? groupId.GetInt32() : 0,
                TextOf(unit, "address"), TextOf(unit, "firmwareVersion"), TextOf(unit, "fixtureId")));
        }
        return units;
    }

    private static List<CasambiScene> ReadScenes(JsonElement network)
    {
        List<CasambiScene> scenes = [];
        if (!network.TryGetProperty("scenes", out var list))
            return scenes;
        foreach (var entry in list.EnumerateObject())
        {
            var scene = entry.Value;
            List<int> unitIds = [];
            if (scene.TryGetProperty("units", out var sceneUnits) && sceneUnits.ValueKind == JsonValueKind.Object)
                foreach (var sceneUnit in sceneUnits.EnumerateObject())
                    unitIds.Add(sceneUnit.Value.GetProperty("id").GetInt32());
            scenes.Add(new CasambiScene(TextOf(scene, "name"), scene.GetProperty("id").GetInt32(), unitIds));
        }
        return scenes;
    }

    // The network example gives a group's units as {"0": 12, "position": 0}, the groups example as {"id": 12, "position": 0}
    private static List<CasambiGroup> ReadGroups(JsonElement network)
    {
        List<CasambiGroup> groups = [];
        if (!network.TryGetProperty("groups", out var list))
            return groups;
        foreach (var entry in list.EnumerateObject())
        {
            var group = entry.Value;
            List<int> unitIds = [];
            if (group.TryGetProperty("units", out var groupUnits) && groupUnits.ValueKind == JsonValueKind.Array)
                foreach (var groupUnit in groupUnits.EnumerateArray())
                {
                    if (groupUnit.TryGetProperty(GroupUnitIdProperty, out var unitId)
                        || groupUnit.TryGetProperty(GroupUnitIdPropertyInNetwork, out unitId))
                        unitIds.Add(unitId.GetInt32());
                }
            groups.Add(new CasambiGroup(TextOf(group, "name"), group.GetProperty("id").GetInt32(), unitIds));
        }
        return groups;
    }

    private static string TextOf(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) ? Text(value) : string.Empty;

    internal static string Text(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();

    private string ReadBody(HttpResponseMessage response)
    {
        try
        {
            return response.Content.ReadAsStringAsync().Result;
        }
        catch (Exception e)
        {
            LogException(e);
            return string.Empty;
        }
    }

    private void HandleRejectedSession(string reason)
    {
        lock (_loginLock)
            RejectTheSession(reason);
    }

    private void RejectTheSession(string reason)
    {
        if (_sessionId == null)
        {
            LogDebug("{Reason}. There is no session to reject", reason);
            return;
        }
        var sinceLogin = _timeProvider.GetElapsedTime(_lastLoginReply);
        DropTheSession();
        if (sinceLogin > LoginRetryInterval)
        {
            LogInformation("{Reason}. The session has expired, logging in again", reason);
            Login();
            return;
        }
        ArmLoginTimer(RejectedLoginRetryInterval);
        var message = $"{reason}. The session is from a login {sinceLogin.TotalSeconds:0} s ago, logging in again in {RejectedLoginRetryInterval.TotalSeconds} s";
        LogError("{Message}", message);
        RaiseOngoingIssue(SessionIssueKey, message, IssueSeverity.Critical);
        CommunicationState = CommunicationState.Error;
    }

    private void HandleMessage(string message)
    {
        using (PushProperties())
        {
            try
            {
                using var document = JsonDocument.Parse(message);
                var data = document.RootElement;
                if (data.ValueKind != JsonValueKind.Object)
                {
                    LogWarning("Ignoring {Message}, it is not a JSON object", message);
                    return;
                }
                if (data.TryGetProperty("wireStatus", out var wireStatus))
                    HandleWireStatus(Text(wireStatus), message);
                else if (data.TryGetProperty("method", out var method))
                    HandleEvent(Text(method), data, message);
                else if (data.TryGetProperty("response", out var response) && Text(response) == Pong)
                    HandlePong();
                else
                    LogWarning("Ignoring {Message}, it has no wireStatus, method or pong response", message);
            }
            catch (JsonException e)
            {
                LogException(e, $"Unable to parse {message}");
            }
        }
    }

    private void HandlePong()
    {
        _awaitingPong = false;
        ResolveIssue(PingIssueKey);
    }

    private void HandleWireStatus(string wireStatus, string message)
    {
        switch (wireStatus)
        {
            case OpenWireSucceed:
                ShowWireStatus(message, DetailTone.Normal);
                HandleWireOpened();
                break;
            case KeyAuthenticateFailed:
            case KeyAuthorizeFailed:
                ShowWireStatus(message, DetailTone.Error);
                _wireOpen = false;
                LogError("Casambi rejected the API key: {Message}", message);
                RaiseOngoingIssue(ApiKeyIssueKey, $"Casambi rejected the API key: {message}", IssueSeverity.Critical);
                CommunicationState = CommunicationState.Error;
                break;
            case InvalidSession:
                ShowWireStatus(message, DetailTone.Error);
                _wireOpen = false;
                HandleRejectedSession($"Casambi answered the open for network {_networkId} with {message}");
                break;
            case TooManyWires:
            case OneWirePerNetwork:
            case TooManyWiresOpened:
                if (_wireOpen)
                {
                    LogInformation("Casambi refused a second open on the wire that is already open: {Message}", message);
                    break;
                }
                ShowWireStatus(message, DetailTone.Error);
                LogError("Casambi refused the wire: {Message}", message);
                RaiseOngoingIssue(WireIssueKey, $"Casambi refused the wire to network {_networkId}: {message}", IssueSeverity.Critical);
                CommunicationState = CommunicationState.Error;
                break;
            case InvalidValueType:
            case InvalidData:
                LogWarning("Casambi answered {Message}, the last message sent was {LastSent}", message, _lastSent);
                RaiseMomentaryIssue($"Casambi answered {message}, the last message sent was {_lastSent}", RejectedCommandIssueKey);
                break;
            default:
                ShowWireStatus(message, DetailTone.Error);
                LogWarning("Casambi sent a wireStatus this driver does not know: {Message}", message);
                RaiseMomentaryIssue($"Casambi sent a wireStatus this driver does not know: {message}", WireStatusIssueKey);
                break;
        }
    }

    private void ShowWireStatus(string message, DetailTone tone)
    {
        _lastWireStatus = message;
        SetDetail(WireStatusLabel, message, tone);
    }

    private void HandleWireOpened()
    {
        _wireOpen = true;
        ResolveIssue(ApiKeyIssueKey);
        ResolveIssue(SessionIssueKey);
        ResolveIssue(WireIssueKey);
        AddEvent(EventType.Connection, "Wire opened");
        if (_gatewaySeen)
        {
            CommunicationState = CommunicationState.Okay;
            return;
        }
        if (GetOngoingIssues().All(issue => issue.Key != GatewayIssueKey))
            CommunicationState = CommunicationState.Unknown;
        if (_gatewayWaitStarted)
            return;
        _gatewayWaitStarted = true;
        ITimer timer;
        using (ExecutionContext.SuppressFlow())
            timer = _timeProvider.CreateTimer(HandleGatewayTimer, null, GatewayWait, Timeout.InfiniteTimeSpan);
        Interlocked.Exchange(ref _gatewayTimer, timer)?.Dispose();
    }

    private void HandleEvent(string method, JsonElement data, string message)
    {
        switch (method)
        {
            case UnitChanged:
                HandleGatewaySeen();
                HandleUnitChanged(data, message);
                break;
            case PeerChanged:
                SetDetail(PeerLabel, message);
                if (data.TryGetProperty("online", out var online) && online.ValueKind == JsonValueKind.True)
                    HandleGatewaySeen();
                break;
            case NetworkUpdated:
                LogInformation("Network {NetworkId} was updated, reading it again and opening the wire again", _networkId);
                AddEvent(EventType.Other, "Network updated");
                ReadInventory();
                OpenWire();
                break;
            default:
                LogWarning("Ignoring the {Method} event this driver does not know: {Message}", method, message);
                break;
        }
    }

    private void HandleGatewaySeen()
    {
        _gatewaySeen = true;
        Interlocked.Exchange(ref _gatewayTimer, null)?.Dispose();
        ResolveIssue(GatewayIssueKey);
        CommunicationState = CommunicationState.Okay;
    }

    private void HandleUnitChanged(JsonElement data, string message)
    {
        if (!data.TryGetProperty("id", out var id) || !id.TryGetInt32(out var unitId))
        {
            LogWarning("Ignoring a unitChanged without a numeric id: {Message}", message);
            return;
        }
        if (_lights.TryGetValue(unitId, out var light))
        {
            light.HandleUnitChanged(data);
            return;
        }
        if (!_inventoryLoaded || _units.Any(unit => unit.Id == unitId))
        {
            LogVerbose("Unit {UnitId} has no light registered: {Message}", unitId, message);
            return;
        }
        LogWarning("Unit {UnitId} ({UnitName}) is not in network {NetworkId}, its units are {UnitIds}: {Message}",
            unitId, data.TryGetProperty("name", out var name) ? Text(name) : string.Empty, _networkId,
            string.Join(", ", _units.Select(unit => unit.Id)), message);
    }
}
