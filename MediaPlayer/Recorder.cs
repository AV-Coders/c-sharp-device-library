using AVCoders.Core;

namespace AVCoders.MediaPlayer;

public abstract class Recorder : MediaPlayer
{
    public const string RecordAction = "record";
    public const string PauseAction = "pause";
    public const string StopAction = "stop";
    public const string MarkerAction = "marker";

    public event EventHandler<TransportState>? TransportStateChanging;
    public StringHandler? TimestampHandlers;

    protected Recorder(string name, CommunicationClient comms)
        : base(name, comms)
    {
    }

    public void SetRecordState(TransportState desiredState)
    {
        switch (desiredState)
        {
            case TransportState.Recording:
                Record();
                break;
            case TransportState.RecordingPaused:
                Pause();
                break;
            case TransportState.Stopped:
                Stop();
                break;
        }
    }

    public void Record()
    {
        if (TransportState != TransportState.Recording)
            TransportStateChanging?.Invoke(this, TransportState.Recording);
        DesiredTransportState = TransportState.Recording;
        DoRecord();
    }

    public void Pause()
    {
        if (TransportState is TransportState.Recording or TransportState.PreparingToRecord)
        {
            TransportStateChanging?.Invoke(this, TransportState.RecordingPaused);
            DesiredTransportState = TransportState.RecordingPaused;
        }
        if (DesiredTransportState is TransportState.Playing)
        {
            TransportStateChanging?.Invoke(this, TransportState.Paused);
            DesiredTransportState = TransportState.Paused;
        }
        DoPause();
    }

    public void Stop()
    {
        if (TransportState != TransportState.Stopped)
            TransportStateChanging?.Invoke(this, TransportState.Stopped);
        DesiredTransportState = TransportState.Stopped;
        DoStop();
    }

    public abstract void AddMarker();

    protected abstract void DoRecord();
    protected abstract void DoPause();
    protected abstract void DoStop();

}