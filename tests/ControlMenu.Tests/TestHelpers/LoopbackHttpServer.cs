using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ControlMenu.Tests.TestHelpers;

/// <summary>
/// A real HTTP server on 127.0.0.1 that gives every request the same answer and counts them. For
/// what a mocked handler cannot show: whether the registered client follows a redirect.
/// </summary>
internal sealed class LoopbackHttpServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly byte[] _response;
    private int _requests;

    public LoopbackHttpServer(string statusLine, string extraHeaders = "", string body = "")
    {
        _response = Encoding.UTF8.GetBytes(
            $"HTTP/1.1 {statusLine}\r\n{extraHeaders}Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}");
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = ServeAsync();
    }

    public int Port { get; }

    /// <summary>Requests received. Counted before the answer is sent, so once the client's call has
    /// returned, every request that led to its result is in here.</summary>
    public int Requests => Volatile.Read(ref _requests);

    private async Task ServeAsync()
    {
        try
        {
            while (true)
            {
                using var client = await _listener.AcceptTcpClientAsync();
                using var stream = client.GetStream();
                await ReadRequestAsync(stream);
                Interlocked.Increment(ref _requests);
                await stream.WriteAsync(_response);
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException)
        {
            // Disposed: the test is over.
        }
    }

    // The body is read too: closing a socket with unread data resets it and loses the answer.
    private static async Task ReadRequestAsync(NetworkStream stream)
    {
        using var reader = new StreamReader(stream, Encoding.Latin1, leaveOpen: true);
        var length = 0;
        while (await reader.ReadLineAsync() is { Length: > 0 } line)
        {
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                length = int.Parse(line["Content-Length:".Length..]);
        }
        // A read of nothing would still wait for data that a GET never sends.
        if (length > 0) await reader.ReadBlockAsync(new char[length]);
    }

    public void Dispose() => _listener.Stop();
}
