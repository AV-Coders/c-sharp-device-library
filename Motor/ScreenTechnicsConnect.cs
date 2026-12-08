using AVCoders.Core;

namespace AVCoders.Motor;

public class ScreenTechnicsConnect : Motor
{
    public static readonly ushort DefaultPort = 3001;
    public static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ConnectedSettleTime = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ReversePause = TimeSpan.FromSeconds(1);
    private const int RaiseCommand = 30;
    private const int LowerCommand = 33;
    private const int StopCommand = 36;
    private const int ReplyOffset = 100;
    private const int MaxMessageLength = 80;
    private static readonly char[] LineEnds = ['\r', '\n'];
    private static readonly char[] Delimiters = [',', ' ', '\t'];
    private readonly TcpClient _client;
    private readonly int _moduleId;
    private readonly TimeProvider _timeProvider;
    private readonly SentCommandTracker<int> _sent;
    private readonly ITimer _unansweredCheck;
    private readonly object _lock = new();
    private readonly object _moveLock = new();
    private record QueuedMessage(int Command, string? TriggerId);
    private QueuedMessage? _queuedMessage;
    private string _received = string.Empty;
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
        _sent = new SentCommandTracker<int>(ReplyTimeout, _timeProvider);
        _unansweredCheck = _timeProvider.CreateTimer(_ => ReportUnanswered(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        DisconnectsBetweenCommands = true;
        _client.Disconnect();
        _client.ConnectionStateHandlers += ConnectionStateHandlers;
        _client.ResponseHandlers += HandleResponse;
    }

    private void HandleResponse(string response)
    {
        string[] lines;
        string? dropped = null;
        lock (_lock)
        {
            _received += response;
            var end = _received.LastIndexOfAny(LineEnds);
            lines = end < 0 ? [] : _received[..end].Split(LineEnds, StringSplitOptions.RemoveEmptyEntries);
            _received = _received[(end + 1)..];
            if (_received.Length > MaxMessageLength)
            {
                dropped = _received;
                _received = string.Empty;
            }
        }
        foreach (var line in lines)
            HandleLine(line);
        if (dropped != null)
            using (PushProperties())
                LogWarning("Dropped {Length} characters from the module with no line end: {Received}", dropped.Length, dropped);
    }

    private void HandleLine(string line)
    {
        var fields = line.Split(Delimiters, StringSplitOptions.RemoveEmptyEntries);
        if (!int.TryParse(fields.FirstOrDefault(), out var reply))
            return;
        if (_sent.TakeReply(command => command + ReplyOffset == reply) is not { } answered)
            return;
        using (Trigger.Resume(answered.TriggerId))
            CommunicationState = CommunicationState.Okay;
    }

    private void ScheduleUnansweredCheck()
    {
        lock (_lock)
            _unansweredCheck.Change(_sent.TimeUntilNextMiss() ?? Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private void ReportUnanswered()
    {
        using (PushProperties())
        {
            try
            {
                foreach (var missed in _sent.TakeMissed())
                    ReportMissed(missed);
            }
            catch (Exception e)
            {
                LogException(e, "Reporting a command the module didn't answer failed");
            }
            ScheduleUnansweredCheck();
        }
    }

    private void ReportMissed(SentCommand<int> missed)
    {
        Audit.RecordOutcome(missed.TriggerId, AuditOutcomeKind.NoReply, Name,
            $"No reply to {missed.Command} {_moduleId} within {ReplyTimeout.TotalSeconds} s");
        using (Trigger.Resume(missed.TriggerId))
            ReplyMissed();
    }

    private void ConnectionStateHandlers(ConnectionState connectionState)
    {
        if (connectionState != ConnectionState.Connected)
            return;
        lock (_lock)
            _received = string.Empty;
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
                SendToTheModule(queued.Command);
            }
            catch (Exception e)
            {
                LogException(e, "Sending the queued command after connecting failed");
            }
        }
    }

    private void SendToTheModule(int command)
    {
        _sent.Add(command);
        ScheduleUnansweredCheck();
        _client.Send($"{command} {_moduleId}\r");
    }

    private void Send(int command)
    {
        Guid thisConnectionKeepAlive = Guid.NewGuid();
        lock (_moveLock)
        {
            _currentConnectionKeepAlive = thisConnectionKeepAlive;
            if (_client.ConnectionState == ConnectionState.Connected)
            {
                SendToTheModule(command);
            }
            else
            {
                _queuedMessage = new QueuedMessage(command, Trigger.Id);
                _client.Connect();
            }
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
        lock (_moveLock)
        {
            if (_currentConnectionKeepAlive != thisConnectionKeepAlive)
                return;
            CurrentMoveAction = RelayAction.None;
            if (Interlocked.Exchange(ref _queuedMessage, null) is { } unsent)
                ReportUnsent(unsent);
            Actor.Current = Actor.System(Name);
            _client.Disconnect();
        }
    }

    private void ReportUnsent(QueuedMessage unsent)
    {
        var reason = _client.ConnectionReason?.Description ?? $"The connection to {_client.Host}:{_client.Port} never came up";
        ReportCommunicationError($"The command {unsent.Command} {_moduleId} was not sent. {reason}");
    }

    // The module stops, rather than reverses, a screen sent the opposite direction mid-move.
    private void Reverse(RelayAction direction, int moveCommand)
    {
        LogVerbose("Screen technics will Stop before reversing");
        Send(StopCommand);
        _pendingReversal = direction;
        _ = MoveAfterTheReversePause(moveCommand, _currentConnectionKeepAlive);
    }

    private async Task MoveAfterTheReversePause(int moveCommand, Guid stopKeepAlive)
    {
        using (PushProperties("MoveAfterTheReversePause"))
        {
            try
            {
                await Task.Delay(ReversePause, _timeProvider);
                if (_currentConnectionKeepAlive != stopKeepAlive)
                    return;
                _pendingReversal = RelayAction.None;
                Send(moveCommand);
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
                Reverse(RelayAction.Raise, RaiseCommand);
            else
                Send(RaiseCommand);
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
                Reverse(RelayAction.Lower, LowerCommand);
            else
                Send(LowerCommand);
            CurrentMoveAction = RelayAction.Lower;
            LogVerbose("Screen technics will Lower");
        }
    }

    public override void Stop()
    {
        using (PushProperties("Stop"))
        {
            Send(StopCommand);
            _pendingReversal = RelayAction.None;
            CurrentMoveAction = RelayAction.None;
            LogVerbose("Screen technics will Stop");
        }
    }
}
