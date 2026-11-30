using AVCoders.Core;

namespace AVCoders.Motor;

public abstract class Motor : DeviceBase
{
    private readonly Action _powerOnAction;
    private readonly Action _powerOffAction;
    protected readonly int MoveSeconds;
    protected Guid CurrentMoveId;
    private RelayAction _currentMoveAction = RelayAction.None;
    public event Action<RelayAction>? OnMoveActionChanged;

    public RelayAction CurrentMoveAction
    {
        get => _currentMoveAction;
        protected set
        {
            if (_currentMoveAction == value)
                return;
            _currentMoveAction = value;
            OnMoveActionChanged?.Invoke(value);
        }
    }

    private readonly TimeProvider _timeProvider;
    private CancellationTokenSource _cancellationTokenSource = new ();

    protected Motor(string name, RelayAction powerOnAction, int moveSeconds, CommunicationClient? communicationClient = null) 
        : this(name, powerOnAction, moveSeconds, communicationClient, null)
    {
    }

    internal Motor(string name, RelayAction powerOnAction, int moveSeconds, CommunicationClient? communicationClient, TimeProvider? timeProvider)
        : base(name, communicationClient ?? CommunicationClient.None)
    {
        MoveSeconds = moveSeconds;
        CurrentMoveId = Guid.Empty;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _powerOnAction = powerOnAction == RelayAction.Raise ? Raise : Lower;
        _powerOffAction = powerOnAction == RelayAction.Raise ? Lower : Raise;
    }

    ~Motor()
    {
        _cancellationTokenSource.Cancel();
        _cancellationTokenSource.Dispose();
    }

    protected void CreateMoveTimer(Guid moveId, Action? completeAction = null)
    {
        var cancellation = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _cancellationTokenSource, cancellation);
        previous.Cancel();
        previous.Dispose();
        _ = EndTheMove(moveId, completeAction, cancellation.Token);
    }

    private async Task EndTheMove(Guid moveId, Action? completeAction, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(MoveSeconds), _timeProvider, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        using (PushProperties())
        {
            LogVerbose("Move timer event, move id {MoveId}, current move: {CurrentMoveId}", moveId, CurrentMoveId);
            CurrentMoveId = Guid.Empty;
            CurrentMoveAction = RelayAction.None;
            try
            {
                completeAction?.Invoke();
            }
            catch (Exception e)
            {
                LogException(e, "The action at the end of the move failed");
            }
        }
    }

    public abstract void Raise();

    public abstract void Lower();

    public abstract void Stop();

    public override void PowerOn() => _powerOnAction.Invoke();

    public override void PowerOff() => _powerOffAction.Invoke();

}