using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;

namespace AVCoders.CommunicationClients.Tests;

public sealed class TestWebSocketConnection(System.Net.Sockets.TcpClient tcp, WebSocket socket, string request) : IDisposable
{
    private const int ReadBufferSize = 65536;

    public string Request => request;

    public Task SendTextAsync(string text, bool endOfMessage = true) =>
        socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(text)), WebSocketMessageType.Text, endOfMessage, CancellationToken.None);

    public Task SendBinaryAsync(byte[] bytes) =>
        socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Binary, true, CancellationToken.None);

    public Task CloseAsync(WebSocketCloseStatus status, string description) =>
        socket.CloseOutputAsync(status, description, CancellationToken.None);

    public async Task<(WebSocketMessageType Type, byte[] Bytes)> ReceiveAsync()
    {
        var buffer = new byte[ReadBufferSize];
        var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
        return (result.MessageType, buffer[..result.Count]);
    }

    public void DropTcp() => tcp.Close();

    public void Dispose()
    {
        socket.Dispose();
        tcp.Dispose();
    }
}

public static class TestWebSocketServer
{
    private const string AcceptGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private const string EndOfHeaders = "\r\n\r\n";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    public static async Task<TestWebSocketConnection> UpgradeAsync(System.Net.Sockets.TcpClient tcp) =>
        await UpgradeAsync(tcp, await ReadRequestAsync(tcp.GetStream()));

    public static async Task<TestWebSocketConnection> UpgradeAsync(System.Net.Sockets.TcpClient tcp, string request)
    {
        var stream = tcp.GetStream();
        var subProtocol = Header(request, "Sec-WebSocket-Protocol")?.Split(',')[0].Trim();
        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(Header(request, "Sec-WebSocket-Key") + AcceptGuid)));
        var response = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"
                       + $"Sec-WebSocket-Accept: {accept}\r\n"
                       + (subProtocol == null ? "" : $"Sec-WebSocket-Protocol: {subProtocol}\r\n")
                       + "\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response));
        var socket = WebSocket.CreateFromStream(stream, true, subProtocol, Timeout.InfiniteTimeSpan);
        return new TestWebSocketConnection(tcp, socket, request);
    }

    public static async Task<string> ReadRequestAsync(Stream stream)
    {
        var request = new StringBuilder();
        var next = new byte[1];
        using var timeout = new CancellationTokenSource(RequestTimeout);
        while (!request.ToString().EndsWith(EndOfHeaders))
        {
            Assert.Equal(1, await stream.ReadAsync(next, timeout.Token));
            request.Append((char)next[0]);
        }
        return request.ToString();
    }

    private static string? Header(string request, string name) => request
        .Split("\r\n")
        .Where(line => line.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))
        .Select(line => line[(name.Length + 1)..].Trim())
        .FirstOrDefault();
}
