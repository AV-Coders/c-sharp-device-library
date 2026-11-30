using AVCoders.Core;

namespace AVCoders.MediaPlayer;

public abstract class MediaPlayer : DeviceBase
{
    public MediaStateHandler? MediaStateHandlers;
    public TransportStateHandler? TransportStateHandlers;
    public TransportStateHandler? DesiredTransportStateHandlers;
    protected int Volume = 0;
    protected MuteState AudioMute = MuteState.Unknown;
    protected MuteState VideoMute = MuteState.Unknown;
    private MediaState _mediaState = MediaState.Unknown;
    private TransportState _transportState = TransportState.Unknown;
    private TransportState _desiredTransportState = TransportState.Unknown;

    protected MediaPlayer(string name, CommunicationClient comms) 
        : base(name, comms)
    {
    }

    public TransportState DesiredTransportState
    {
        get => _desiredTransportState;
        protected set
        {
            if (value == _desiredTransportState)
                return;
            _desiredTransportState = value;
            DesiredTransportStateHandlers?.Invoke(value);
            AddEvent(EventType.Transport, $"Desired transport state is now {value}");
        }
    }

    public MediaState MediaState
    {
        get => _mediaState;
        protected set
        {
            if (value == _mediaState)
                return;
            _mediaState = value;
            MediaStateHandlers?.Invoke(value);
            AddEvent(EventType.Connection, value.ToString());
        }
    }

    public TransportState TransportState
    {
        get => _transportState;
        protected set
        {
            if (value == _transportState)
                return;
            _transportState = value;
            TransportStateHandlers?.Invoke(value);
            AddEvent(EventType.Transport, value.ToString());
        }
    }
}