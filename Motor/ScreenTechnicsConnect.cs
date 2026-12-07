using AVCoders.Core;

namespace AVCoders.Motor;

public class ScreenTechnicsConnect : Motor
{
    public static readonly ushort DefaultPort = 3001;
    private static readonly TimeSpan ConnectedSettleTime = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ReversePause = TimeSpan.FromSeconds(1);
    private readonly TcpClient _client;
    private readonly int _moduleId;
    private readonly TimeProvider _timeProvider;
    private record QueuedMessage(string Message, string? TriggerId);
    private QueuedMessage? _queuedMessage;
    private Guid _currentConnectionKeepAlive = Guid.Empty;
    private RelayAction _pendingReversal = RelayAction.None;

    public ScreenTechnicsConnect(string name, TcpClient client, RelayAction powerOnAction,int moduleId = 1, int moveSeconds = 36)
        : this(name, client, powerOnAction, moduleId, moveSeconds, null)
    {
    }

    internal ScreenTechnicsConnect(string name, TcpClient client, RelayAction powerOnAction, int moduleId, int moveSeconds, TimeProvider? timeProvider)
        : base(name, powerOnAction, moveSeconds, client)
    {
        _client = client;
        _moduleId = moduleId;
        _timeProvider = timeProvider ?? TimeProvider.System;
        DeviceSendsResponses = false;
        _client.Disconnect();
        _client.ConnectionStateHandlers += ConnectionStateHandlers;
    }

    private void ConnectionStateHandlers(ConnectionState connectionState)
    {
        if (connectionState != ConnectionState.Connected)
            return;
        if (Interlocked.Exchange(ref _queuedMessage, null) is { } queued)
            _ = SendTheQueuedMessage(queued);
    }

    private async Task SendTheQueuedMessage(QueuedMessage queued)
    {
        using (Trigger.Resume(queued.TriggerId))
        using (PushProperties("SendTheQueuedMessage"))
        {
            try
            {
                await Task.Delay(ConnectedSettleTime, _timeProvider); // You need a slight pause because the device doesn't accept commands when the event is triggered.
                _client.Send(queued.Message);
            }
            catch (Exception e)
            {
                LogException(e, "Sending the queued command after connecting failed");
            }
        }
    }

    private void Send(string message)
    {
        Guid thisConnectionKeepAlive = Guid.NewGuid();
        _currentConnectionKeepAlive = thisConnectionKeepAlive;

        if(_client.ConnectionState == ConnectionState.Connected)
        {
            _client.Send(message);
        }
        else
        {
            _queuedMessage = new QueuedMessage(message, Trigger.Id);
            _client.Connect();
        }

        _ = DisconnectAfterTheMove(thisConnectionKeepAlive);
    }

    private async Task DisconnectAfterTheMove(Guid thisConnectionKeepAlive)
    {
        using (PushProperties("DisconnectAfterTheMove"))
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(MoveSeconds), _timeProvider);
                TryDisconnect(thisConnectionKeepAlive);
            }
            catch (Exception e)
            {
                LogException(e, "Disconnecting the screen after the move failed");
            }
        }
    }

    private void TryDisconnect(Guid thisConnectionKeepAlive)
    {
        if (_currentConnectionKeepAlive != thisConnectionKeepAlive)
            return;
        CurrentMoveAction = RelayAction.None;
        Actor.Current = Actor.System(Name);
        _client.Disconnect();
    }

    // The module stops, rather than reverses, a screen sent the opposite direction mid-move.
    private void Reverse(RelayAction direction, string moveMessage)
    {
        LogVerbose("Screen technics will Stop before reversing");
        Send($"36 {_moduleId}\r");
        _pendingReversal = direction;
        _ = MoveAfterTheReversePause(moveMessage, _currentConnectionKeepAlive);
    }

    private async Task MoveAfterTheReversePause(string moveMessage, Guid stopKeepAlive)
    {
        using (PushProperties("MoveAfterTheReversePause"))
        {
            try
            {
                await Task.Delay(ReversePause, _timeProvider);
                if (_currentConnectionKeepAlive != stopKeepAlive)
                    return;
                _pendingReversal = RelayAction.None;
                Send(moveMessage);
            }
            catch (Exception e)
            {
                LogException(e, "Moving the screen after the reverse pause failed");
            }
        }
    }

    public override void Raise()
    {
        using (PushProperties("Raise"))
        {
            if (_pendingReversal == RelayAction.Raise)
            {
                LogVerbose("Screen technics will Raise after the reverse pause");
                return;
            }
            if (CurrentMoveAction == RelayAction.Lower)
                Reverse(RelayAction.Raise, $"30 {_moduleId}\r");
            else
                Send($"30 {_moduleId}\r");
            CurrentMoveAction = RelayAction.Raise;
            LogVerbose("Screen technics will Raise");
        }
    }

    public override void Lower()
    {
        using (PushProperties("Lower"))
        {
            if (_pendingReversal == RelayAction.Lower)
            {
                LogVerbose("Screen technics will Lower after the reverse pause");
                return;
            }
            if (CurrentMoveAction == RelayAction.Raise)
                Reverse(RelayAction.Lower, $"33 {_moduleId}\r");
            else
                Send($"33 {_moduleId}\r");
            CurrentMoveAction = RelayAction.Lower;
            LogVerbose("Screen technics will Lower");
        }
    }

    public override void Stop()
    {
        using (PushProperties("Stop"))
        {
            Send($"36 {_moduleId}\r");
            _pendingReversal = RelayAction.None;
            CurrentMoveAction = RelayAction.None;
            LogVerbose("Screen technics will Stop");
        }
    }
}
