using AVCoders.Core;

namespace AVCoders.Display;

public delegate void InputHandler(Input input);

public abstract class Display : DeviceBase, IVolumeCommands
{
    public const string InputAction = "input";
    public const string ChannelAction = "channel";
    public const string RemoteButtonAction = "remote button";
    public IReadOnlyList<Input> SupportedInputs { get; private set; }
    public readonly CommandStringFormat CommandStringFormat;
    private readonly ForwardingVolumeControl _audio;
    private Input _input = Input.Unknown;
    private Input _desiredInput = Input.Unknown;
    private MuteState _videoMute = MuteState.Unknown;
    public readonly Input? DefaultInput;
    public InputHandler? InputHandlers;
    public InputHandler? DesiredInputHandlers;
    public MuteStateHandler? VideoMuteHandlers;
    public event Action<Input>? OnInputChanged;
    public event Action<Input>? OnDesiredInputChanged;
    public event Action<MuteState>? OnVideoMuteChanged;
    public event Action<IReadOnlyList<Input>>? OnSupportedInputsChanged;
    protected MuteState DesiredAudioMute = MuteState.Unknown;
    protected MuteState DesiredVideoMute = MuteState.Unknown;
    protected const string InputIssueKey = "input";
    protected const int MaxTransitionPolls = 5;
    protected const int DefaultPollSeconds = 23;
    private const int MinVolume = 0;
    private const int MaxVolume = 100;
    private static readonly TimeSpan PollStartDelay = TimeSpan.FromSeconds(1);
    private int _transitionPolls;

    protected readonly ThreadWorker PollWorker;
    private protected readonly TimeProvider TimeProvider;
    private readonly ITimer _pollStartTimer;

    protected Display(List<Input> supportedInputs, string name, Input? defaultInput, CommunicationClient communicationClient, CommandStringFormat commandStringFormat, int pollTime = DefaultPollSeconds)
        : this(supportedInputs, name, defaultInput, communicationClient, commandStringFormat, pollTime, null)
    {
    }

    private protected Display(List<Input> supportedInputs, string name, Input? defaultInput, CommunicationClient communicationClient, CommandStringFormat commandStringFormat, int pollTime, TimeProvider? timeProvider)
        : base(name, communicationClient)
    {
        _audio = new ForwardingVolumeControl(name, VolumeType.Speaker, this);
        _audio.VolumeLevelHandlers += x => AddEvent(EventType.Volume, x.ToString());
        _audio.MuteStateHandlers += x => AddEvent(EventType.Volume, $"Mute: {x.ToString()}");
        SupportedInputs = supportedInputs;
        DefaultInput = defaultInput;
        CommandStringFormat = commandStringFormat;
        TimeProvider = timeProvider ?? TimeProvider.System;
        CommunicationClient.ConnectionStateHandlers -= FollowConnectionState;
        CommunicationClient.ConnectionStateHandlers += x => AddEvent(EventType.Connection, x.ToString());
        CommunicationClient.ConnectionStateHandlers += HandleConnectionState;
        CommunicationClient.ConnectionStateHandlers += FollowConnectionState;
        PollWorker = new ThreadWorker(Poll, TimeSpan.FromSeconds(pollTime), false, TimeProvider);
        _pollStartTimer = TimeProvider.CreateTimer(_ => RestartPolling(), null, PollStartDelay, Timeout.InfiniteTimeSpan);
    }

    public VolumeControl Audio => _audio;

    public int Volume
    {
        get => _audio.Volume;
        protected set => _audio.ReportVolume(value);
    }

    public MuteState MuteState
    {
        get => _audio.MuteState;
        protected set => _audio.ReportMuteState(value);
    }

    public VolumeLevelHandler? VolumeLevelHandlers
    {
        get => _audio.VolumeLevelHandlers;
        set => _audio.VolumeLevelHandlers = value;
    }

    public MuteStateHandler? MuteStateHandlers
    {
        get => _audio.MuteStateHandlers;
        set => _audio.MuteStateHandlers = value;
    }

    public event Action<int>? OnVolumeChanged
    {
        add => _audio.OnVolumeChanged += value;
        remove => _audio.OnVolumeChanged -= value;
    }

    public event Action<MuteState>? OnMuteStateChanged
    {
        add => _audio.OnMuteStateChanged += value;
        remove => _audio.OnMuteStateChanged -= value;
    }

    public virtual bool SupportsLevel => true;

    public virtual bool SupportsMute => true;

    protected abstract void HandleConnectionState(ConnectionState connectionState);

    protected virtual void RestartPolling() => PollWorker.Restart();

    protected void SetSupportedInputs(IReadOnlyList<Input> inputs)
    {
        if (SupportedInputs.SequenceEqual(inputs))
            return;
        SupportedInputs = inputs;
        OnSupportedInputsChanged?.Invoke(inputs);
    }

    public Input Input
    {
        get => _input;
        protected set
        {
            if (_input == value) 
                return;
            _input = value;
            AddEvent(EventType.Input, value.ToString());
            InputHandlers?.Invoke(value);
            OnInputChanged?.Invoke(value);
        }
    }

    public Input DesiredInput
    {
        get => _desiredInput;
        protected set
        {
            if (_desiredInput == value)
                return;
            _desiredInput = value;
            AddEvent(EventType.Input, $"Desired input is now {value.ToString()}");
            DesiredInputHandlers?.Invoke(value);
            OnDesiredInputChanged?.Invoke(value);
        }
    }

    public MuteState AudioMute
    {
        get => MuteState;
        protected set => MuteState = value;
    }

    public MuteState VideoMute
    {
        get => _videoMute;
        protected set
        {
            if (_videoMute == value)
                return;
            _videoMute = value;
            AddEvent(EventType.VideoMute, value.ToString());
            VideoMuteHandlers?.Invoke(value);
            OnVideoMuteChanged?.Invoke(value);
        }
    }

    protected Task Poll(CancellationToken token)
    {
        using (PushProperties("Poll"))
        {
            return DoPoll(token);
        }
    }
    protected abstract Task DoPoll(CancellationToken token);

    protected void ProcessPowerResponse()
    {
        using (PushProperties("ProcessPowerResponse"))
        {
            if (!IsPowerTransitioning())
                _transitionPolls = 0;
            if (PowerState == DesiredPowerState || DesiredPowerState == PowerState.Unknown
                || (IsPowerTransitioning() && ++_transitionPolls <= MaxTransitionPolls))
            {
                ResolveIssue(PowerStateIssueKey);
                return;
            }
            RaiseOngoingIssue(PowerStateIssueKey, $"Power is {PowerState}, should be {DesiredPowerState}");
            LogWarning("{Name} has the incorrect power state - Forcing Power", Name);
            AddEvent(EventType.Power, $"The power state is incorrect, setting to desired power state {DesiredPowerState.ToString()}");
            if (DesiredPowerState == PowerState.Off)
            {
                DoPowerOff();
                PowerState = PowerState.Off;
            }
            else if (DesiredPowerState == PowerState.On)
            {
                DoPowerOn();
                PowerState = PowerState.On;
            }
        }
    }
    
    // Warming and cooling can't be interrupted, so neither is forced or flagged; the first On/Off
    // answer after the transition triggers the force if the state is still wrong. A projector that
    // reports a transition for more than MaxTransitionPolls polls is treated as stuck.
    private bool IsPowerTransitioning() => PowerState is PowerState.Warming or PowerState.Cooling;

    protected void ProcessInputResponse()
    {
        using (PushProperties("ProcessInputResponse"))
        {
            if (Input == DesiredInput || DesiredInput == Input.Unknown)
            {
                ResolveIssue(InputIssueKey);
                return;
            }
            if (!SupportedInputs.Contains(DesiredInput))
            {
                RaiseOngoingIssue(InputIssueKey, $"Desired input {DesiredInput} is not supported by this display", IssueSeverity.Minor);
                return;
            }
            RaiseOngoingIssue(InputIssueKey, $"Input is {Input}, should be {DesiredInput}");
            LogWarning("{Name} has the incorrect input - Forcing Input", Name);
            AddEvent(EventType.Input, $"The input is incorrect, setting to desired input {_desiredInput.ToString()}");
            SetInput(DesiredInput);
        }
    }

    public void TogglePower()
    {
        if (PowerState is PowerState.On or PowerState.Warming)
            PowerOff();
        else
            PowerOn();
    }
    
    public sealed override void PowerOn()
    {
        DoPowerOn();
        PowerState = PowerState.On;
        DesiredPowerState = PowerState.On;
        if(DefaultInput != null)
            DesiredInput = DefaultInput.Value;
    }

    protected abstract void DoPowerOn();

    public sealed override void PowerOff()
    {
        DoPowerOff();
        PowerState = PowerState.Off;
        DesiredPowerState = PowerState.Off;
    }

    protected abstract void DoPowerOff();

    public void SetInput(Input input)
    {
        using (PushProperties("SetInput"))
        {
            if (!SupportedInputs.Contains(input))
            {
                LogWarning("Requested Input {Input} is not available", input);
                AddEvent(EventType.Error, $"Requested Input {input.ToString()} is not available");
                return;
            }
            DoSetInput(input);
            DesiredInput = input;
            Input = input;
        }
    }

    protected abstract void DoSetInput(Input input);

    public virtual void SetVolume(int volume)
    {
        using (PushProperties("SetVolume"))
        {
            if (volume is > MaxVolume or < MinVolume)
            {
                LogWarning("Volume needs to be a value between 0 and 100, it's {Volume}", volume);
                AddEvent(EventType.Error, $"Volume needs to be a value between 0 and 100, it's {volume}");
                return;
            }
            DoSetVolume(volume);
            Volume = volume;
        }
    }

    protected abstract void DoSetVolume(int percentage);

    public virtual void LevelUp(int amount) => SetVolume(Math.Clamp(Volume + amount, MinVolume, MaxVolume));

    public virtual void LevelDown(int amount) => SetVolume(Math.Clamp(Volume - amount, MinVolume, MaxVolume));

    public virtual void SetLevel(int level) => SetVolume(level);

    public virtual void SetAudioMute(MuteState state)
    {
        using (PushProperties("SetAudioMute"))
        {
            if (state is not (MuteState.On or MuteState.Off))
            {
                LogWarning("Audio mute needs to be On or Off, it's {State}", state);
                AddEvent(EventType.Error, $"Audio mute needs to be On or Off, it's {state}");
                return;
            }
            DesiredAudioMute = state;
            DoSetAudioMute(state);
            AudioMute = state;
        }
    }

    protected abstract void DoSetAudioMute(MuteState state);

    public virtual void ToggleAudioMute()
    {
        switch (AudioMute)
        {
            case MuteState.On:
                SetAudioMute(MuteState.Off);
                break;
            default:
                SetAudioMute(MuteState.On);
                break;
        }
    }

}