using System.Net.WebSockets;
using System.Text;
using Microsoft.Extensions.Logging;
using WebSocketClient = AVCoders.Core.WebSocketClient;

namespace AVCoders.CommunicationClients;

public class AvCodersWebSocketClient : WebSocketClient
{
    private const int InitialBackoffMs = 1000;
    private const int ReceiveBufferSize = 4096;
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan ConnectedCheckInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan NotConnectedReceiveWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan NotConnectedSendWait = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SendQueueInterval = TimeSpan.FromSeconds(2);
    private readonly Uri _uri;
    private readonly object _socketLock = new();
    private readonly object _handshakeLock = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly LinkedList<QueuedPayload<(byte[] Bytes, string? Message)>> _sendQueue = new();
    private readonly Dictionary<string, string> _headers = new();
    private readonly List<string> _subProtocols = [];
    private ClientWebSocket? _socket;
    private int _reconnectBackoffMs = InitialBackoffMs;
    private int _handshakeVersion;

    public AvCodersWebSocketClient(string host, ushort port, string protocol, string path, string name,
        CommandStringFormat commandStringFormat = CommandStringFormat.Ascii) :
        this(host, port, protocol, path, name, commandStringFormat, null)
    {
    }

    internal AvCodersWebSocketClient(string host, ushort port, string protocol, string path, string name,
        CommandStringFormat commandStringFormat, TimeProvider? timeProvider) :
        base(host, port, name, commandStringFormat, timeProvider ?? TimeProvider.System)
    {
        _uri = new Uri($"{protocol}://{host}:{port}{path}", UriKind.Absolute);
        ConnectionState = ConnectionState.Unknown;
        DesiredConnectionState = ConnectionState.Connected;
        ConnectionStateWorker.Restart();
        ReceiveThreadWorker.Restart();
        SendQueueWorker.Restart();
    }

    public override void AddDefaultHeader(string key, string value)
    {
        lock (_handshakeLock)
            _headers[key] = value;
        ConnectWithNewHandshake();
    }

    public override void RemoveDefaultHeader(string key)
    {
        lock (_handshakeLock)
            _headers.Remove(key);
        ConnectWithNewHandshake();
    }

    public override void AddSubProtocol(string subProtocol)
    {
        lock (_handshakeLock)
            _subProtocols.Add(subProtocol);
        ConnectWithNewHandshake();
    }

    public override void RemoveSubProtocol(string subProtocol)
    {
        lock (_handshakeLock)
            _subProtocols.Remove(subProtocol);
        ConnectWithNewHandshake();
    }

    private void ConnectWithNewHandshake()
    {
        Interlocked.Increment(ref _handshakeVersion);
        if (DesiredConnectionState == ConnectionState.Disconnected)
            return;
        AddEvent(EventType.Connection, "Handshake settings changed, reconnecting");
        _reconnectBackoffMs = InitialBackoffMs;
        if (CurrentSocket() is { } socket)
            Reconnect(socket);
        ConnectionStateWorker.Restart();
    }

    private ClientWebSocket CreateSocket(out int handshakeVersion)
    {
        var socket = new ClientWebSocket();
        lock (_handshakeLock)
        {
            handshakeVersion = Volatile.Read(ref _handshakeVersion);
            foreach (var (key, value) in _headers)
                socket.Options.SetRequestHeader(key, value);
            foreach (var subProtocol in _subProtocols)
                socket.Options.AddSubProtocol(subProtocol);
        }
        return socket;
    }

    protected override async Task Receive(CancellationToken token)
    {
        using (PushProperties("Receive"))
        {
            var socket = CurrentSocket();
            if (socket is not { State: WebSocketState.Open })
            {
                await Task.Delay(NotConnectedReceiveWait, TimeProvider, token);
                return;
            }

            try
            {
                using var message = new MemoryStream();
                var buffer = new byte[ReceiveBufferSize];
                WebSocketReceiveResult result;
                do
                {
                    // Cancelling a ClientWebSocket receive aborts the socket, so this
                    // receive ends when the socket is closed, not when the worker stops.
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                    message.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    LogWarning("{Uri} closed the connection: status {CloseStatusCode} ({CloseStatus}), description '{CloseStatusDescription}'",
                        _uri, (int?)result.CloseStatus, result.CloseStatus, result.CloseStatusDescription);
                    SetConnectionReason(ConnectionReasonCategory.ClosedByDevice,
                        $"{_uri} closed the connection: status {(int?)result.CloseStatus} ({result.CloseStatus}), description '{result.CloseStatusDescription}'");
                    Reconnect(socket);
                    return;
                }

                var received = message.ToArray();
                InvokeResponseHandlers(ResponseText(result.MessageType, received), received);
            }
            catch (Exception e)
            {
                if (socket != CurrentSocket())
                {
                    LogDebug("The receive ended, the connection was closed: {ExceptionMessage}", e.Message);
                    return;
                }

                LogException(e, $"Receiving from {_uri} failed");
                Reconnect(socket);
            }
        }
    }

    private string ResponseText(WebSocketMessageType messageType, byte[] received)
    {
        if (messageType == WebSocketMessageType.Text)
            return Encoding.UTF8.GetString(received);
        return CommandStringFormat == CommandStringFormat.Ascii
            ? Encoding.Latin1.GetString(received)
            : ConvertByteArrayToString(received);
    }

    protected override async Task CheckConnectionState(CancellationToken token)
    {
        using (PushProperties("CheckConnectionState"))
        {
            if (IsConnected())
            {
                ConnectionState = ConnectionState.Connected;
                await Task.Delay(ConnectedCheckInterval, TimeProvider, token);
                return;
            }

            ConnectionState = ConnectionState.Connecting;

            using var timeout = new CancellationTokenSource(ConnectTimeout, TimeProvider);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token);
            var attempt = CreateSocket(out var handshakeVersion);
            try
            {
                await attempt.ConnectAsync(_uri, cts.Token);
                ClientWebSocket? oldSocket = null;
                bool discarded;
                lock (_socketLock)
                {
                    discarded = token.IsCancellationRequested || handshakeVersion != Volatile.Read(ref _handshakeVersion);
                    if (!discarded)
                    {
                        oldSocket = _socket;
                        _socket = attempt;
                    }
                }

                if (discarded)
                {
                    LogDebug("Discarding the new connection, the connection worker was stopped or the handshake settings changed");
                    attempt.Dispose();
                    ConnectionState = ConnectionState.Disconnected;
                    return;
                }

                oldSocket?.Dispose();

                _reconnectBackoffMs = InitialBackoffMs;
                ConnectionState = ConnectionState.Connected;
                ReceiveThreadWorker.Restart();
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                attempt.Dispose();
                LogDebug("The connection attempt was cancelled, the connection worker was stopped");
                ConnectionState = ConnectionState.Disconnected;
                return;
            }
            catch (Exception e) when (timeout.IsCancellationRequested)
            {
                attempt.Dispose();
                LogException(e, LogLevel.Debug);
                ReportConnectionFailure(ConnectionReasonCategory.TimedOut, $"The connection attempt to {_uri} timed out", e);
                ConnectionState = ConnectionState.Disconnected;
                await WaitWithBackoff(token);
                return;
            }
            catch (Exception e)
            {
                attempt.Dispose();
                LogException(e, $"The connection to {_uri} failed");
                ReportConnectionFailure(e);
                ConnectionState = ConnectionState.Disconnected;
                await WaitWithBackoff(token);
                return;
            }

            await Task.Delay(ConnectedCheckInterval, TimeProvider, token);
        }
    }

    protected override (ConnectionReasonCategory Category, string Description) ExplainConnectionError(Exception e) => e switch
    {
        WebSocketException { InnerException: HttpRequestException inner } => base.ExplainConnectionError(inner),
        WebSocketException w => (ConnectionReasonCategory.Other, $"The WebSocket connection to {_uri} failed: {w.Message}"),
        _ => base.ExplainConnectionError(e)
    };

    private async Task WaitWithBackoff(CancellationToken token)
    {
        var jitter = Random.Shared.Next(-200, 200);
        var delay = Math.Min(_reconnectBackoffMs + jitter, (int)MaxBackoff.TotalMilliseconds);
        _reconnectBackoffMs = Math.Min(_reconnectBackoffMs * 2, (int)MaxBackoff.TotalMilliseconds);
        await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(500, delay)), TimeProvider, token);
    }

    protected override async Task ProcessSendQueue(CancellationToken token)
    {
        if (!IsConnected())
        {
            await Task.Delay(NotConnectedSendWait, TimeProvider, token);
            return;
        }

        while (Dequeue() is { } item)
        {
            using (Trigger.Resume(item.TriggerId))
            {
                var age = (TimeProvider.GetUtcNow() - item.Timestamp).TotalSeconds;
                if (Math.Abs(age) >= QueueTimeout)
                {
                    using (PushProperties("ProcessSendQueue"))
                        LogWarning(
                            "Dropping queued message due to timeout. Age: {Age}s, Timeout: {Timeout}s",
                            age, QueueTimeout);
                    continue;
                }

                var socket = CurrentSocket();
                try
                {
                    await SafeWriteAsync(socket, item.Payload.Bytes, item.Payload.Message, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    using (PushProperties("ProcessSendQueue"))
                        LogDebug("Stopped sending the queue, the send worker was stopped");
                    throw;
                }
                catch (Exception e)
                {
                    LogException(e);
                    lock (_sendQueue)
                        _sendQueue.AddFirst(item with { Timestamp = TimeProvider.GetUtcNow() });
                    Reconnect(socket);
                    break;
                }
                InvokeRequestHandlers(item.Payload.Bytes);
                if (item.Payload.Message != null)
                    InvokeRequestHandlers(item.Payload.Message);
            }
        }

        await Task.Delay(SendQueueInterval, TimeProvider, token);
    }

    private QueuedPayload<(byte[] Bytes, string? Message)>? Dequeue()
    {
        lock (_sendQueue)
        {
            var first = _sendQueue.First;
            if (first == null)
                return null;
            _sendQueue.RemoveFirst();
            return first.Value;
        }
    }

    private bool HasQueuedMessages()
    {
        lock (_sendQueue)
            return _sendQueue.Count > 0;
    }

    public override void Send(string message) => Send(Encoding.UTF8.GetBytes(message), message);

    public override void Send(byte[] bytes) => Send(bytes, null);

    private void Send(byte[] bytes, string? message)
    {
        using (PushProperties("Send"))
        {
            if (DesiredConnectionState == ConnectionState.Disconnected)
            {
                LogDebug("Not sending, the client was disconnected on request");
                return;
            }

            if (!IsConnected() || HasQueuedMessages())
            {
                EnqueueWithCap(bytes, message);
                return;
            }

            var socket = CurrentSocket();
            try
            {
                SafeWriteAsync(socket, bytes, message, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception e)
            {
                LogException(e);
                EnqueueWithCap(bytes, message);
                Reconnect(socket);
                return;
            }
            InvokeRequestHandlers(bytes);
            if (message != null)
                InvokeRequestHandlers(message);
        }
    }

    private void EnqueueWithCap(byte[] bytes, string? message)
    {
        QueuedPayload<(byte[] Bytes, string? Message)>? dropped = null;
        lock (_sendQueue)
        {
            if (_sendQueue.Count >= MaxQueueSize && _sendQueue.First is { } oldest)
            {
                dropped = oldest.Value;
                _sendQueue.RemoveFirst();
            }
            _sendQueue.AddLast(new QueuedPayload<(byte[] Bytes, string? Message)>(TimeProvider.GetUtcNow(), (bytes, message), Trigger.Id, WaitsForTheReconnect()));
        }

        if (dropped == null)
            return;
        using (Trigger.Resume(dropped.TriggerId))
        using (PushProperties("EnqueueWithCap"))
            LogWarning("Send queue full, dropping oldest message. MaxQueueSize: {MaxQueueSize}", MaxQueueSize);
    }

    public override void Connect()
    {
        DesiredConnectionState = ConnectionState.Connected;
        AddEvent(EventType.Connection, "Connect requested");
        lock (_sendQueue)
            _sendQueue.Clear();
        _reconnectBackoffMs = InitialBackoffMs;
        ConnectionStateWorker.Restart();
        ReceiveThreadWorker.Restart();
        SendQueueWorker.Restart();
    }

    public override void Reconnect()
    {
        if (DesiredConnectionState == ConnectionState.Disconnected)
        {
            using (PushProperties("Reconnect"))
                LogDebug("Not reconnecting, the client was disconnected on request");
            return;
        }

        _reconnectBackoffMs = InitialBackoffMs;
        if (ConnectionState == ConnectionState.Connecting)
        {
            using (PushProperties("Reconnect"))
                LogDebug("Not restarting the connection attempt that is already running");
            return;
        }

        if (IsConnected())
            Reconnect(CurrentSocket());
        ConnectionStateWorker.Restart();
    }

    private void Reconnect(ClientWebSocket? failed)
    {
        if (DesiredConnectionState == ConnectionState.Disconnected)
        {
            using (PushProperties("Reconnect"))
                LogDebug("Not reconnecting, the client was disconnected on request");
            return;
        }

        if (!TryTakeSocket(failed))
        {
            using (PushProperties("Reconnect"))
                LogDebug("Not reconnecting, the connection was already closed");
            return;
        }

        ConnectionState = ConnectionState.Disconnecting;
        failed!.Dispose();
        ConnectionState = ConnectionState.Disconnected;
    }

    private bool TryTakeSocket(ClientWebSocket? socket)
    {
        lock (_socketLock)
        {
            if (socket == null || socket != _socket)
                return false;
            _socket = null;
            return true;
        }
    }

    public override void Disconnect()
    {
        DesiredConnectionState = ConnectionState.Disconnected;
        AddEvent(EventType.Connection, "Disconnect requested");
        ConnectionStateWorker.Stop();
        ReceiveThreadWorker.Stop();
        SendQueueWorker.Stop();
        ConnectionState = ConnectionState.Disconnecting;
        ClientWebSocket? socket;
        lock (_socketLock)
        {
            socket = _socket;
            _socket = null;
        }
        socket?.Dispose();
        lock (_sendQueue)
            _sendQueue.Clear();
        ClearConnectionFailures();
        ConnectionState = ConnectionState.Disconnected;
    }

    private bool IsConnected() => CurrentSocket() is { State: WebSocketState.Open };

    private ClientWebSocket? CurrentSocket()
    {
        lock (_socketLock)
            return _socket;
    }

    private async Task SafeWriteAsync(ClientWebSocket? socket, byte[] payload, string? message, CancellationToken token)
    {
        if (socket is not { State: WebSocketState.Open })
            throw new WebSocketException(WebSocketError.InvalidState, $"The connection to {_uri} is not open");
        var messageType = message == null ? WebSocketMessageType.Binary : WebSocketMessageType.Text;

        using var timeout = new CancellationTokenSource(WriteTimeout, TimeProvider);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token);
        try
        {
            await _writeLock.WaitAsync(timeoutCts.Token);
            try
            {
                await socket.SendAsync(new ArraySegment<byte>(payload), messageType, true, timeoutCts.Token);
            }
            finally
            {
                _writeLock.Release();
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException($"Write timed out after {WriteTimeout.TotalSeconds}s");
        }
    }
}
