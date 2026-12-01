using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;

namespace AVCoders.CommunicationClients.Tests;

public class AvCodersWebSocketClientTest : IDisposable
{
    private const string Path = "/api/socket/";
    private const string SubProtocol = "test-protocol";
    private const int LargerThanTheReceiveBuffer = 10000;
    private static readonly TimeSpan AbandonedCloseTimeout = TimeSpan.FromSeconds(5);
    private readonly ConnectTimeoutClock _time = new() { ConnectTimeouts = ConnectTimeouts.Never };
    private AvCodersWebSocketClient? _client;

    public void Dispose()
    {
        try { _client?.Disconnect(); } catch { }
    }

    private AvCodersWebSocketClient CreateClient(ushort port, string name) =>
        _client = new AvCodersWebSocketClient("127.0.0.1", port, "ws", Path, name, CommandStringFormat.Ascii, _time);

    private AvCodersWebSocketClient CreateClientThatCannotConnect(out ushort port, string name)
    {
        port = TestNetwork.GetFreePort();
        _time.ConnectTimeouts = ConnectTimeouts.AtOnce;
        return CreateClient(port, name);
    }

    private static TcpListener StartListener(out ushort port)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        port = (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
        return listener;
    }

    private TcpListener ListenOn(ushort port)
    {
        _time.ConnectTimeouts = ConnectTimeouts.Never;
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        return listener;
    }

    private async Task<TestWebSocketConnection> AcceptAsync(TcpListener listener) =>
        await TestWebSocketServer.UpgradeAsync(await TestNetwork.AcceptAsync(listener, _time));

    private async Task<TestWebSocketConnection> AcceptConnectedAsync(TcpListener listener)
    {
        var serverSide = await AcceptAsync(listener);
        await UntilConnected("client never connected");
        return serverSide;
    }

    private Task UntilConnected(string failureMessage) =>
        TestNetwork.UntilAsync(_time, () => _client!.ConnectionState == ConnectionState.Connected, failureMessage);

    private Task UntilTheFirstAttemptFailed() =>
        Wait.UntilAsync(() => _client!.ConnectionState == ConnectionState.Disconnected, "the first connection attempt never failed");

    private async Task<(WebSocketMessageType Type, string Text)> ReceiveTextAsync(TestWebSocketConnection serverSide)
    {
        var (type, bytes) = await TestNetwork.AdvanceUntilDone(_time, serverSide.ReceiveAsync(), "No WebSocket message arrived");
        return (type, Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public async Task Client_ConnectsToServer_AndReportsConnected()
    {
        var listener = StartListener(out var port);
        var states = new ConcurrentQueue<ConnectionState>();
        CreateClient(port, "ConnectTestClient").ConnectionStateHandlers += states.Enqueue;

        try
        {
            using var serverSide = await AcceptConnectedAsync(listener);

            Assert.Contains(ConnectionState.Connected, states);
            Assert.Equal(ConnectionState.Connected, _client!.DesiredConnectionState);
            Assert.Null(_client.ConnectionReason);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Connect_SendsThePathInTheHandshake()
    {
        var listener = StartListener(out var port);
        CreateClient(port, "HandshakeTestClient");

        try
        {
            using var serverSide = await AcceptConnectedAsync(listener);

            Assert.StartsWith($"GET {Path} HTTP/1.1\r\n", serverSide.Request);
            Assert.DoesNotContain("Sec-WebSocket-Protocol", serverSide.Request);
            Assert.DoesNotContain("traceparent", serverSide.Request, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task AddSubProtocol_WhileAnAttemptIsInFlight_AbandonsItAndConnectsWithTheSubProtocol()
    {
        var listener = StartListener(out var port);
        CreateClient(port, "InFlightTestClient");
        var states = new ConcurrentQueue<ConnectionState>();
        _client!.ConnectionStateHandlers += states.Enqueue;

        try
        {
            using var unanswered = await TestNetwork.AcceptAsync(listener, _time);
            var firstRequest = await TestWebSocketServer.ReadRequestAsync(unanswered.GetStream());

            _client.AddSubProtocol(SubProtocol);

            using var serverSide = await AcceptConnectedAsync(listener);
            Assert.DoesNotContain("Sec-WebSocket-Protocol", firstRequest);
            Assert.Contains($"\r\nSec-WebSocket-Protocol: {SubProtocol}\r\n", serverSide.Request);
            Assert.Equal(1, states.Count(state => state == ConnectionState.Connected));
            Assert.False(listener.Pending(), "the abandoned attempt was followed by more than one new attempt");
            using var closeTimeout = new CancellationTokenSource(AbandonedCloseTimeout);
            Assert.Equal(0, await unanswered.GetStream().ReadAsync(new byte[1], closeTimeout.Token));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task AddSubProtocol_BeforeTheServerIsUp_ConnectsWithTheSubProtocol()
    {
        CreateClientThatCannotConnect(out var port, "BeforeServerTestClient");
        await UntilTheFirstAttemptFailed();
        _client!.AddSubProtocol(SubProtocol);

        var listener = ListenOn(port);
        try
        {
            using var serverSide = await AcceptConnectedAsync(listener);

            Assert.Contains($"\r\nSec-WebSocket-Protocol: {SubProtocol}\r\n", serverSide.Request);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task AddSubProtocolAndHeader_WhileConnected_ReconnectWithThem_AndReportConnectedAgain()
    {
        var listener = StartListener(out var port);
        CreateClient(port, "ChangeWhileConnectedTestClient");

        try
        {
            using var firstConnection = await AcceptConnectedAsync(listener);
            var connected = 0;
            _client!.ConnectionStateHandlers += state =>
            {
                if (state == ConnectionState.Connected)
                    connected++;
            };

            _client.AddSubProtocol(SubProtocol);
            using var secondConnection = await AcceptConnectedAsync(listener);
            _client.AddDefaultHeader("X-Test-Header", "test-value");
            using var thirdConnection = await AcceptConnectedAsync(listener);

            Assert.Contains($"\r\nSec-WebSocket-Protocol: {SubProtocol}\r\n", secondConnection.Request);
            Assert.DoesNotContain("X-Test-Header", secondConnection.Request);
            Assert.Contains($"\r\nSec-WebSocket-Protocol: {SubProtocol}\r\n", thirdConnection.Request);
            Assert.Contains("\r\nX-Test-Header: test-value\r\n", thirdConnection.Request);
            Assert.Equal(2, connected);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task RemovedSubProtocolAndHeader_AreGoneFromTheNextHandshake()
    {
        var listener = StartListener(out var port);
        CreateClient(port, "RemoveTestClient");

        try
        {
            using var unconfigured = await AcceptConnectedAsync(listener);
            _client!.Disconnect();
            _client.AddSubProtocol(SubProtocol);
            _client.AddDefaultHeader("X-Test-Header", "test-value");
            _client.Connect();

            using var firstConnection = await AcceptConnectedAsync(listener);
            _client.RemoveSubProtocol(SubProtocol);
            using var secondConnection = await AcceptConnectedAsync(listener);
            _client.RemoveDefaultHeader("X-Test-Header");
            using var thirdConnection = await AcceptConnectedAsync(listener);

            Assert.Contains($"\r\nSec-WebSocket-Protocol: {SubProtocol}\r\n", firstConnection.Request);
            Assert.Contains("\r\nX-Test-Header: test-value\r\n", firstConnection.Request);
            Assert.DoesNotContain("Sec-WebSocket-Protocol", secondConnection.Request);
            Assert.Contains("\r\nX-Test-Header: test-value\r\n", secondConnection.Request);
            Assert.DoesNotContain("Sec-WebSocket-Protocol", thirdConnection.Request);
            Assert.DoesNotContain("X-Test-Header", thirdConnection.Request);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task HandshakeChange_WhileDisconnectedOnRequest_IsStoredAndDoesNotConnect()
    {
        var listener = StartListener(out var port);
        CreateClient(port, "ChangeWhileDisconnectedTestClient");

        try
        {
            using var firstConnection = await AcceptConnectedAsync(listener);
            _client!.Disconnect();
            var states = new ConcurrentQueue<ConnectionState>();
            _client.ConnectionStateHandlers += states.Enqueue;

            _client.AddSubProtocol(SubProtocol);
            _client.AddDefaultHeader("X-Test-Header", "test-value");
            _client.RemoveDefaultHeader("X-Test-Header");
            _client.RemoveSubProtocol("never-added");
            await TestNetwork.Advance(_time, TimeSpan.FromSeconds(3));

            Assert.False(listener.Pending(), "the client connected while disconnected on request");
            Assert.Empty(states);
            Assert.Equal(ConnectionState.Disconnected, _client.ConnectionState);

            _client.Connect();
            using var secondConnection = await AcceptConnectedAsync(listener);
            Assert.Contains($"\r\nSec-WebSocket-Protocol: {SubProtocol}\r\n", secondConnection.Request);
            Assert.DoesNotContain("X-Test-Header", secondConnection.Request);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Send_QueuedBeforeAHandshakeChange_GoesOutOnTheConnectionMadeAfterIt()
    {
        CreateClientThatCannotConnect(out var port, "QueueAcrossChangeTestClient");
        _client!.SetQueueTimeout(60);
        _client.Send("queued message");
        await UntilTheFirstAttemptFailed();
        _client.AddSubProtocol(SubProtocol);

        var listener = ListenOn(port);
        try
        {
            using var serverSide = await AcceptAsync(listener);

            Assert.Contains($"\r\nSec-WebSocket-Protocol: {SubProtocol}\r\n", serverSide.Request);
            Assert.Equal((WebSocketMessageType.Text, "queued message"), await ReceiveTextAsync(serverSide));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Send_String_DeliversATextFrame_AndRaisesItsTxWithTheCallersTriggerId()
    {
        var listener = StartListener(out var port);
        CreateClient(port, "TextSendTestClient");
        var sent = new ConcurrentQueue<(string Message, string? TriggerId)>();
        _client!.RequestHandlers += message => sent.Enqueue((message, Trigger.Id));

        try
        {
            using var serverSide = await AcceptConnectedAsync(listener);

            var triggerId = Trigger.Start();
            _client.Send("{\"text\":\"héllo\"}");

            Assert.Equal(("{\"text\":\"héllo\"}", triggerId), Assert.Single(sent));
            Assert.Equal((WebSocketMessageType.Text, "{\"text\":\"héllo\"}"), await ReceiveTextAsync(serverSide));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Send_Bytes_DeliversABinaryFrame()
    {
        var listener = StartListener(out var port);
        CreateClient(port, "BinarySendTestClient");
        var payload = new byte[] { 0x01, 0xAA, 0xFF };

        try
        {
            using var serverSide = await AcceptConnectedAsync(listener);

            _client!.Send(payload);

            var (type, bytes) = await TestNetwork.AdvanceUntilDone(_time, serverSide.ReceiveAsync(), "No WebSocket message arrived");
            Assert.Equal(WebSocketMessageType.Binary, type);
            Assert.Equal(payload, bytes);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Receive_TextFrame_InvokesStringAndByteResponseHandlers()
    {
        var listener = StartListener(out var port);
        CreateClient(port, "TextReceiveTestClient");
        string? response = null;
        byte[]? responseBytes = null;
        _client!.ResponseHandlers += message => response = message;
        _client.ResponseByteHandlers += bytes => responseBytes = bytes;

        try
        {
            using var serverSide = await AcceptConnectedAsync(listener);

            await serverSide.SendTextAsync("{\"text\":\"héllo\"}");

            await Wait.UntilAsync(() => responseBytes != null, "byte response handler never invoked");
            Assert.Equal("{\"text\":\"héllo\"}", response);
            Assert.Equal(Encoding.UTF8.GetBytes("{\"text\":\"héllo\"}"), responseBytes);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Receive_BinaryFrame_HexClient_InvokesStringHandlersWithHexDump()
    {
        var listener = StartListener(out var port);
        _client = new AvCodersWebSocketClient("127.0.0.1", port, "ws", Path, "BinaryReceiveTestClient", CommandStringFormat.Hex, _time);
        string? response = null;
        byte[]? responseBytes = null;
        _client.ResponseHandlers += message => response = message;
        _client.ResponseByteHandlers += bytes => responseBytes = bytes;
        var payload = new byte[] { 0x01, 0xAA, 0xFF };

        try
        {
            using var serverSide = await AcceptConnectedAsync(listener);

            await serverSide.SendBinaryAsync(payload);

            await Wait.UntilAsync(() => responseBytes != null, "byte response handler never invoked");
            Assert.Equal(@"\x01 \xAA \xFF", response);
            Assert.Equal(payload, responseBytes);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Receive_MessageSplitAcrossFrames_ArrivesOnceWhole()
    {
        var listener = StartListener(out var port);
        CreateClient(port, "FragmentTestClient");
        var responses = new ConcurrentQueue<string>();
        _client!.ResponseHandlers += responses.Enqueue;

        try
        {
            using var serverSide = await AcceptConnectedAsync(listener);

            await serverSide.SendTextAsync("{\"first\":", endOfMessage: false);
            await serverSide.SendTextAsync("\"second\",", endOfMessage: false);
            await serverSide.SendTextAsync("\"third\":3}");
            await serverSide.SendTextAsync("next");

            await Wait.UntilAsync(() => responses.Contains("next"), "the message after the fragments never arrived");
            Assert.Equal(["{\"first\":\"second\",\"third\":3}", "next"], responses);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Receive_MessageLargerThanTheReceiveBuffer_ArrivesOnceWhole()
    {
        var listener = StartListener(out var port);
        CreateClient(port, "LargeMessageTestClient");
        var responses = new ConcurrentQueue<string>();
        _client!.ResponseHandlers += responses.Enqueue;
        var large = new string('a', LargerThanTheReceiveBuffer);

        try
        {
            using var serverSide = await AcceptConnectedAsync(listener);

            await serverSide.SendTextAsync(large);

            await Wait.UntilAsync(() => !responses.IsEmpty, "the large message never arrived");
            Assert.Equal([large], responses);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task ServerClose_ReportsDisconnectedWithTheCloseStatus_ThenReconnects()
    {
        var listener = StartListener(out var port);
        CreateClient(port, "ServerCloseTestClient");
        var states = new ConcurrentQueue<ConnectionState>();
        var reasons = new ConcurrentQueue<ConnectionReason?>();

        try
        {
            using var firstConnection = await AcceptConnectedAsync(listener);
            var errorsBeforeTheClose = _client!.Errors.Count;
            _client.ConnectionStateHandlers += states.Enqueue;
            _client.ConnectionReasonHandlers += reasons.Enqueue;

            await firstConnection.CloseAsync(WebSocketCloseStatus.EndpointUnavailable, "idle timeout");
            await Wait.UntilAsync(() => states.Contains(ConnectionState.Disconnected), "the client never reported Disconnected after the close");

            using var secondConnection = await AcceptConnectedAsync(listener);
            Assert.Equal([ConnectionState.Disconnecting, ConnectionState.Disconnected, ConnectionState.Connecting, ConnectionState.Connected], states);
            var reason = reasons.First()!;
            Assert.Equal(ConnectionReasonCategory.ClosedByDevice, reason.Category);
            Assert.Equal($"ws://127.0.0.1:{port}{Path} closed the connection: status 1001 (EndpointUnavailable), description 'idle timeout'", reason.Description);
            Assert.Null(_client.ConnectionReason);
            Assert.Equal(errorsBeforeTheClose, _client.Errors.Count);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Client_Reconnects_AfterServerDropsTheConnection()
    {
        var listener = StartListener(out var port);
        CreateClient(port, "DropTestClient");

        try
        {
            using var firstConnection = await AcceptConnectedAsync(listener);

            firstConnection.DropTcp();
            await Wait.UntilAsync(() => _client!.ConnectionState != ConnectionState.Connected, "the client never noticed the drop");

            using var secondConnection = await AcceptConnectedAsync(listener);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Send_FromAConnectedHandler_ReachesTheServerOnEveryConnect()
    {
        var listener = StartListener(out var port);
        CreateClient(port, "SendOnConnectTestClient").ConnectionStateHandlers += state =>
        {
            if (state == ConnectionState.Connected)
                _client!.Send("opened");
        };

        try
        {
            using var firstConnection = await AcceptAsync(listener);
            Assert.Equal((WebSocketMessageType.Text, "opened"), await ReceiveTextAsync(firstConnection));

            await firstConnection.CloseAsync(WebSocketCloseStatus.NormalClosure, "");

            using var secondConnection = await AcceptAsync(listener);
            Assert.Equal((WebSocketMessageType.Text, "opened"), await ReceiveTextAsync(secondConnection));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Send_WhileDisconnected_QueuesAndDeliversAfterConnect()
    {
        CreateClientThatCannotConnect(out var port, "QueueTestClient");
        _client!.SetQueueTimeout(60);
        var sent = new ConcurrentQueue<(string Message, string? TriggerId)>();
        _client.RequestHandlers += message => sent.Enqueue((message, Trigger.Id));

        var triggerId = Trigger.Start();
        _client.Send("queued message");
        Assert.Empty(sent);
        await UntilTheFirstAttemptFailed();

        var listener = ListenOn(port);
        try
        {
            using var serverSide = await AcceptAsync(listener);
            Assert.Equal((WebSocketMessageType.Text, "queued message"), await ReceiveTextAsync(serverSide));
            await TestNetwork.UntilAsync(_time, () => !sent.IsEmpty, "the queued send never raised its tx");
            Assert.Equal(("queued message", triggerId), Assert.Single(sent));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void Send_WhileDisconnectedOnRequest_IsDroppedNotQueued()
    {
        CreateClientThatCannotConnect(out _, "DropOnRequestTestClient");
        _client!.Disconnect();
        var requests = 0;
        _client.RequestHandlers += _ => requests++;
        _client.RequestByteHandlers += _ => requests++;

        _client.Send("dropped");
        _client.Send("dropped"u8.ToArray());

        Assert.Equal(0, requests);
        Assert.Equal(0, TestNetwork.SendQueueCount(_client));
    }

    [Fact]
    public async Task ConnectTimeout_IsTimedOut()
    {
        CreateClientThatCannotConnect(out var port, "TimeoutTestClient");

        await Wait.UntilAsync(() => _client!.ConnectionReason != null, "the failed attempt never set a reason");

        Assert.Equal(ConnectionReasonCategory.TimedOut, _client!.ConnectionReason!.Category);
        Assert.Equal($"The connection attempt to ws://127.0.0.1:{port}{Path} timed out", _client.ConnectionReason.Description);
        await UntilTheFirstAttemptFailed();
    }

    [Fact]
    public async Task RefusedConnection_ReportsDisconnected_AndIsRefused()
    {
        var port = TestNetwork.GetFreePort();
        CreateClient(port, "RefusedTestClient");

        await Wait.UntilAsync(() => _client!.ConnectionReason != null, "the refused attempt never set a reason");

        Assert.Equal(ConnectionReasonCategory.Refused, _client!.ConnectionReason!.Category);
        Assert.Equal($"127.0.0.1:{port} refused the connection", _client.ConnectionReason.Description);
        Assert.StartsWith("System.Net.WebSockets.WebSocketException: ", _client.ConnectionReason.RawException);
        Assert.Contains(_client.GetIssues(), issue => issue.Key == CommunicationClient.ConnectionIssueKey);
        await UntilTheFirstAttemptFailed();
    }

    [Fact]
    public async Task Disconnect_ClosesTheConnection_AndStaysDisconnected()
    {
        var listener = StartListener(out var port);
        CreateClient(port, "DisconnectTestClient");

        try
        {
            using var serverSide = await AcceptConnectedAsync(listener);
            var errorsBeforeDisconnect = _client!.Errors.Count;
            var serverReceive = serverSide.ReceiveAsync();

            _client.Disconnect();
            _client.Reconnect();
            _client.Send("dropped");

            await Wait.UntilAsync(() => serverReceive.IsCompleted, "the server never saw the connection close");
            await TestNetwork.Advance(_time, TimeSpan.FromSeconds(3));
            Assert.False(listener.Pending(), "the client reconnected after Disconnect");
            Assert.Equal(ConnectionState.Disconnected, _client.ConnectionState);
            Assert.Equal(ConnectionReasonCategory.Requested, _client.ConnectionReason!.Category);
            Assert.Equal(errorsBeforeDisconnect, _client.Errors.Count);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Connect_AfterDisconnect_ResumesAutoReconnect()
    {
        var listener = StartListener(out var port);
        CreateClient(port, "ResumeTestClient");

        try
        {
            using var firstConnection = await AcceptConnectedAsync(listener);
            _client!.Disconnect();

            _client.Connect();
            using var secondConnection = await AcceptConnectedAsync(listener);
            await secondConnection.CloseAsync(WebSocketCloseStatus.NormalClosure, "");

            using var thirdConnection = await AcceptConnectedAsync(listener);
        }
        finally
        {
            listener.Stop();
        }
    }
}
