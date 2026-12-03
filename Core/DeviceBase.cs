namespace AVCoders.Core;

public abstract class DeviceBase : LogBase, IDevice, ICommunicationDevice
{
    public CommunicationStateHandler? CommunicationStateHandlers;
    public PowerStateHandler? PowerStateHandlers;
    public PowerStateHandler? DesiredPowerStateHandlers;
    public event Action<PowerState>? OnPowerStateChanged;
    public event Action<PowerState>? OnDesiredPowerStateChanged;
    public event Action<CommunicationState>? OnCommunicationStateChanged;

    public readonly CommunicationClient CommunicationClient;
    CommunicationClient IHasCommunicationClient.CommunicationClient => CommunicationClient;
    protected const string PowerStateIssueKey = "power-state";
    protected const string CommunicationIssueKey = "communication";
    public const string RejectedCommandIssueKey = "rejected-command";
    public const int MaxSilentPolls = 3;
    private const string DefaultCommunicationError = "Device communication error";

    private PowerState _powerState = PowerState.Unknown;
    private PowerState _desiredPowerState = PowerState.Unknown;
    private CommunicationState _communicationState = CommunicationState.Unknown;
    private readonly object _stateLock = new();
    private readonly Queue<Action> _stateNotifications = new();
    private bool _notifying;
    private int _unansweredPolls;
    private bool _reconnectingAfterSilence;
    private bool _deviceSendsResponses = true;

    public PowerState PowerState
    {
        get => _powerState;
        protected set
        {
            if (value == _powerState)
                return;
            _powerState = value;
            AddEvent(EventType.Power, value.ToString());
            PowerStateHandlers?.Invoke(PowerState);
            OnPowerStateChanged?.Invoke(PowerState);
        }
    }

    public PowerState DesiredPowerState
    {
        get => _desiredPowerState;
        protected set
        {
            if (value == _desiredPowerState)
                return;
            _desiredPowerState = value;
            AddEvent(EventType.Power, $"Desired power state is now {value.ToString()}");
            DesiredPowerStateHandlers?.Invoke(value);
            OnDesiredPowerStateChanged?.Invoke(value);
        }
    }

    public CommunicationState CommunicationState
    {
        get => _communicationState;
        protected set => SetCommunicationState(value, CommunicationIssueKey, DefaultCommunicationError);
    }

    protected void ReportCommunicationError(string reason) =>
        SetCommunicationState(CommunicationState.Error, CommunicationIssueKey, reason);

    protected void ReportCommunicationError(string reason, string issueKey) =>
        SetCommunicationState(CommunicationState.Error, issueKey, reason);

    protected void ReportRejected(string? triggerId, string rejectedBy, string command, string reply)
    {
        CommunicationState = CommunicationState.Okay;
        using (Trigger.Resume(triggerId))
            RaiseMomentaryIssue($"{rejectedBy} rejected {command} with {reply}", RejectedCommandIssueKey);
        Audit.RecordOutcome(triggerId, AuditOutcomeKind.Rejected, Name, $"{command} answered {reply}");
    }

    public bool DeviceSendsResponses
    {
        get => _deviceSendsResponses;
        protected set
        {
            lock (_stateLock)
            {
                if (value == _deviceSendsResponses)
                    return;
                _deviceSendsResponses = value;
                if (!value)
                    _unansweredPolls = 0;
            }
            FollowConnectionState(CommunicationClient.ConnectionState);
        }
    }

    protected void PollSent()
    {
        lock (_stateLock)
        {
            if (!_deviceSendsResponses || _communicationState is CommunicationState.NotConnected or CommunicationState.NotAttempted or CommunicationState.Error)
                return;
            if (_unansweredPolls++ < MaxSilentPolls)
                return;
            ApplyCommunicationState(CommunicationState.NotResponding, CommunicationIssueKey, $"No reply to the last {MaxSilentPolls} polls");
        }
        NotifyStateChanges();
    }

    protected void ReconnectAfterSilence(IpComms client)
    {
        lock (_stateLock)
            _reconnectingAfterSilence = true;
        client.Reconnect();
    }

    private void SetCommunicationState(CommunicationState value, string issueKey, string reason)
    {
        lock (_stateLock)
            ApplyCommunicationState(value, issueKey, reason);
        NotifyStateChanges();
    }

    private void ApplyCommunicationState(CommunicationState value, string issueKey, string reason)
    {
        if (!_deviceSendsResponses && value is CommunicationState.Okay or CommunicationState.NotResponding)
            return;
        if (value is CommunicationState.Okay or CommunicationState.NotAttempted or CommunicationState.Error)
            _unansweredPolls = 0;
        if (value == _communicationState)
        {
            if (value is CommunicationState.Error or CommunicationState.NotResponding)
                _stateNotifications.Enqueue(() => RaiseCommunicationIssue(issueKey, reason));
            return;
        }
        _communicationState = value;
        _stateNotifications.Enqueue(() => AnnounceCommunicationState(value, issueKey, reason));
    }

    private void NotifyStateChanges()
    {
        lock (_stateLock)
        {
            if (_notifying)
                return;
            _notifying = true;
        }
        while (NextStateNotification() is { } notify)
        {
            try
            {
                notify();
            }
            catch
            {
                lock (_stateLock)
                    _notifying = false;
                NotifyStateChanges();
                throw;
            }
        }
    }

    private Action? NextStateNotification()
    {
        lock (_stateLock)
        {
            if (_stateNotifications.TryDequeue(out var notify))
                return notify;
            _notifying = false;
            return null;
        }
    }

    private void AnnounceCommunicationState(CommunicationState value, string issueKey, string reason)
    {
        AddEvent(EventType.DriverState, value.ToString());
        switch (value)
        {
            case CommunicationState.Error or CommunicationState.NotResponding:
                RaiseCommunicationIssue(issueKey, reason);
                break;
            case CommunicationState.Okay or CommunicationState.NotAttempted or CommunicationState.NotConnected or CommunicationState.SendOnly:
                ResolveIssue(CommunicationIssueKey);
                break;
        }
        CommunicationStateHandlers?.Invoke(value);
        OnCommunicationStateChanged?.Invoke(value);
    }

    private void RaiseCommunicationIssue(string issueKey, string reason)
    {
        if (issueKey != CommunicationIssueKey)
            ResolveIssue(CommunicationIssueKey);
        RaiseOngoingIssue(issueKey, reason, IssueSeverity.Critical);
    }

    protected DeviceBase(string name, CommunicationClient client) : base(name)
    {
        CommunicationClient = client;
        if (client == CommunicationClient.None)
            return;
        client.ConnectionStateHandlers += FollowConnectionState;
        FollowConnectionState(client.ConnectionState);
    }

    protected void FollowConnectionState(ConnectionState connectionState)
    {
        try
        {
            lock (_stateLock)
            {
                switch (connectionState)
                {
                    case ConnectionState.Connected:
                        _reconnectingAfterSilence = false;
                        break;
                    case ConnectionState.Disconnected or ConnectionState.Connecting or ConnectionState.Error when !_reconnectingAfterSilence:
                        _unansweredPolls = 0;
                        break;
                }
                if (FollowedState(connectionState) is { } state)
                    ApplyCommunicationState(state, CommunicationIssueKey, DefaultCommunicationError);
            }
            NotifyStateChanges();
        }
        catch (Exception e)
        {
            LogException(e, "A CommunicationState handler threw an exception");
        }
    }

    private CommunicationState? FollowedState(ConnectionState connectionState)
    {
        if (CommunicationClient.DesiredConnectionState == ConnectionState.Disconnected)
            return CommunicationState.NotAttempted;
        return connectionState switch
        {
            ConnectionState.Connected when !_deviceSendsResponses => CommunicationState.SendOnly,
            ConnectionState.Connected when _communicationState is CommunicationState.NotConnected or CommunicationState.NotAttempted or CommunicationState.SendOnly
                => CommunicationState.Unknown,
            ConnectionState.Disconnected or ConnectionState.Connecting or ConnectionState.Error
                when !_deviceSendsResponses || _communicationState != CommunicationState.NotResponding => CommunicationState.NotConnected,
            _ => null
        };
    }

    protected void ProcessPowerState()
    {
        if (PowerState == DesiredPowerState || DesiredPowerState is not (PowerState.On or PowerState.Off))
        {
            ResolveIssue(PowerStateIssueKey);
            return;
        }

        using (PushProperties("ProcessPowerState"))
        {
            RaiseOngoingIssue(PowerStateIssueKey, $"Power is {PowerState}, should be {DesiredPowerState}");
            switch (DesiredPowerState)
            {
                case PowerState.Off:
                    AddEvent(EventType.Power, "Power state not desired, forcing power Off");
                    PowerOff();
                    break;
                case PowerState.On:
                    AddEvent(EventType.Power, "Power state not desired, forcing power On");
                    PowerOn();
                    break;
            }
        }
    }

    public abstract void PowerOn();

    public abstract void PowerOff();
}