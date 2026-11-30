using AVCoders.Core;

namespace AVCoders.Motor;

public class Grandview : Motor
{
    private readonly RestComms _comms;

    public Grandview(string name, RestComms comms, RelayAction powerOnAction, int moveSeconds) 
        : this(name, comms, powerOnAction, moveSeconds, null)
    {
    }

    internal Grandview(string name, RestComms comms, RelayAction powerOnAction, int moveSeconds, TimeProvider? timeProvider)
        : base(name, powerOnAction, moveSeconds, comms, timeProvider)
    {
        _comms = comms;
        _comms.HttpResponseHandlers += HandleResponse;
        _comms.ConnectionStateHandlers += HandleConnectionState;
    }

    private void HandleResponse(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
        {
            CommunicationState = CommunicationState.Okay;
            return;
        }
        using (PushProperties())
            LogWarning("{Uri} returned {StatusCode} {ReasonPhrase}", response.RequestMessage?.RequestUri, (int)response.StatusCode, response.ReasonPhrase);
        CommunicationState = CommunicationState.Error;
    }

    private void HandleConnectionState(ConnectionState connectionState)
    {
        if (connectionState != ConnectionState.Error)
            return;
        CommunicationState = CommunicationState.Error;
    }

    public override void Raise()
    {
        _comms.Get(new Uri("close.js", UriKind.Relative));
        CurrentMoveAction = RelayAction.Raise;
        CreateMoveTimer(Guid.NewGuid());
    }

    public override void Lower()
    {
        _comms.Get(new Uri("open.js", UriKind.Relative));
        CurrentMoveAction = RelayAction.Lower;
        CreateMoveTimer(Guid.NewGuid());
    }

    public override void Stop()
    {
        _comms.Get(new Uri("stop.js", UriKind.Relative));
        CurrentMoveAction = RelayAction.None;
    }
}