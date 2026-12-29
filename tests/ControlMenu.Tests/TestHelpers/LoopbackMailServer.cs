using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace ControlMenu.Tests.TestHelpers;

/// <summary>
/// A real mail server on 127.0.0.1 that offers STARTTLS, takes any login after it and keeps what it
/// is given. Its certificate is its own, made anew for each server, so nothing trusts it by itself.
/// </summary>
internal sealed class LoopbackMailServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly ConcurrentQueue<(bool Encrypted, string Command)> _commands = new();

    public LoopbackMailServer()
    {
        Certificate = CreateCertificate();
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = ServeAsync();
    }

    public int Port { get; }

    public X509Certificate2 Certificate { get; }

    /// <summary>Every command so far, and whether it came through TLS. Noted before it is answered,
    /// so once the client's call has returned, every command that led to its result is in here.</summary>
    public IReadOnlyList<(bool Encrypted, string Command)> Commands => [.. _commands];

    /// <summary>The last message as it came over the wire, null before the first.</summary>
    public string? Message { get; private set; }

    private async Task ServeAsync()
    {
        try
        {
            while (true)
            {
                using var client = await _listener.AcceptTcpClientAsync();
                try
                {
                    await TalkAsync(client.GetStream());
                }
                catch (Exception ex) when (ex is IOException or AuthenticationException)
                {
                    // The client hung up, for one because it does not trust the certificate.
                }
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // Disposed: the test is over.
        }
    }

    private async Task TalkAsync(Stream stream)
    {
        var encrypted = false;
        await AnswerAsync(stream, "220 ready");
        while (await ReadLineAsync(stream) is { } line)
        {
            _commands.Enqueue((encrypted, line));
            switch (line.Split(' ')[0].ToUpperInvariant())
            {
                case "EHLO":
                    await AnswerAsync(stream, encrypted ? "250-hello\r\n250 AUTH PLAIN" : "250-hello\r\n250 STARTTLS");
                    break;
                case "STARTTLS":
                    await AnswerAsync(stream, "220 go ahead");
                    var tls = new SslStream(stream);
                    await tls.AuthenticateAsServerAsync(Certificate);
                    stream = tls;
                    encrypted = true;
                    break;
                case "AUTH":
                    await AnswerAsync(stream, "235 welcome");
                    break;
                case "DATA":
                    await AnswerAsync(stream, "354 go ahead");
                    var message = new StringBuilder();
                    while (await ReadLineAsync(stream) is { } text && text != ".")
                        message.Append(text).Append("\r\n");
                    Message = message.ToString();
                    await AnswerAsync(stream, "250 taken");
                    break;
                case "QUIT":
                    await AnswerAsync(stream, "221 bye");
                    return;
                default:
                    await AnswerAsync(stream, "250 fine");
                    break;
            }
        }
    }

    private static async Task AnswerAsync(Stream stream, string answer) =>
        await stream.WriteAsync(Encoding.ASCII.GetBytes(answer + "\r\n"));

    // Byte by byte: a reader with a buffer would swallow the start of the TLS handshake.
    private static async Task<string?> ReadLineAsync(Stream stream)
    {
        var line = new List<byte>();
        var one = new byte[1];
        while (await stream.ReadAsync(one) == 1)
        {
            if (one[0] == '\n') return Encoding.UTF8.GetString([.. line]).TrimEnd('\r');
            line.Add(one[0]);
        }
        return null;
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(3072);
        var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        // By way of a PFX: a server on Windows cannot use a key that exists only in memory.
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
    }

    public void Dispose()
    {
        _listener.Stop();
        Certificate.Dispose();
    }
}
