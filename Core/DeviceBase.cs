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

    private PowerState _powerState = PowerState.Unknown;
    private PowerState _desiredPowerState = PowerState.Unknown;
    private CommunicationState _communicationState = CommunicationState.Unknown;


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
        protected set
        {
            if (value == _communicationState)
                return;
            
            _communicationState = value;
            AddEvent(EventType.DriverState, value.ToString());
            if (value == CommunicationState.Error)
                RaiseOngoingIssue(CommunicationIssueKey, "Device communication error", IssueSeverity.Critical);
            else if (value is CommunicationState.Okay or CommunicationState.NotAttempted)
                ResolveIssue(CommunicationIssueKey);
            CommunicationStateHandlers?.Invoke(CommunicationState);
            OnCommunicationStateChanged?.Invoke(CommunicationState);
        }
    }

    protected DeviceBase(string name, CommunicationClient client) : base(name)
    {
        CommunicationClient = client;
        if (client != CommunicationClient.None)
            client.ConnectionStateHandlers += HandleRequestedDisconnect;
    }

    protected void HandleRequestedDisconnect(ConnectionState connectionState)
    {
        if (CommunicationClient.DesiredConnectionState != ConnectionState.Disconnected)
            return;
        CommunicationState = CommunicationState.NotAttempted;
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