using System.Net;
using System.Net.WebSockets;

namespace ControlMenu.Services.Network;

/// <summary>ws-scrcpy-web is there, but does not let Control Menu in. The message is for the user.</summary>
public sealed class WsScrcpyRefusedException(string message) : Exception(message);

/// <summary>
/// Calls ws-scrcpy-web. Since 0.5.13 its API and its WebSockets want a token back that its start page hands
/// out as a cookie. It is a new one at each of its starts, so a refusal is a reason to fetch it once more.
/// </summary>
public class WsScrcpyAccess(IHttpClientFactory httpFactory, WsScrcpyService wsScrcpy)
{
    public const string HttpClientName = "ws-scrcpy-web";
    private const string TokenStart = "ws_scrcpy_token=";

    private readonly Lock _lock = new();

    // With the address it came from: no other one ever gets it.
    private (string Address, string Cookie)? _known;

    /// <summary>Any answer but a refusal is the caller's to judge.</summary>
    /// <exception cref="WsScrcpyRefusedException"/>
    /// <exception cref="HttpRequestException">Nobody is there.</exception>
    public async Task<HttpResponseMessage> GetAsync(string path, CancellationToken ct = default)
    {
        var address = await wsScrcpy.GetBaseUrlAsync(ct);
        for (var lastTry = false; ; lastTry = true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address + path);
            if (await CookieAsync(address, fetchAgain: lastTry, ct) is { } cookie) request.Headers.Add("Cookie", cookie);
            var response = await httpFactory.CreateClient(HttpClientName).SendAsync(request, ct);
            if (!IsRefusal(response.StatusCode)) return response;

            response.Dispose();
            ThrowIfFinal(address, response.StatusCode, lastTry);
        }
    }

    /// <summary>Connected. The caller disposes it.</summary>
    /// <exception cref="WsScrcpyRefusedException"/>
    /// <exception cref="HttpRequestException">Nobody is there.</exception>
    /// <exception cref="WebSocketException">The connection failed for another reason.</exception>
    public virtual async Task<ClientWebSocket> ConnectAsync(string pathAndQuery, CancellationToken ct = default)
    {
        var address = await wsScrcpy.GetBaseUrlAsync(ct);
        var target = new UriBuilder(address + pathAndQuery);
        target.Scheme = target.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ? "wss" : "ws";

        for (var lastTry = false; ; lastTry = true)
        {
            var cookie = await CookieAsync(address, fetchAgain: lastTry, ct);
            var ws = new ClientWebSocket();
            try
            {
                // A ws-scrcpy-web that stops answering in the middle of a scan answers no pings either; without
                // this the scan would wait for it for ever.
                ws.Options.KeepAliveTimeout = TimeSpan.FromSeconds(15);
                ws.Options.CollectHttpResponseDetails = true;
                if (cookie is not null) ws.Options.SetRequestHeader("Cookie", cookie);
                await ws.ConnectAsync(target.Uri, ct);
                return ws;
            }
            catch (WebSocketException) when (IsRefusal(ws.HttpStatusCode))
            {
                ws.Dispose();
                ThrowIfFinal(address, ws.HttpStatusCode, lastTry);
            }
            catch
            {
                ws.Dispose();
                throw;
            }
        }
    }

    private static bool IsRefusal(HttpStatusCode status) => status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;

    /// <summary>401 is the sign-in, which no token helps with.</summary>
    private static void ThrowIfFinal(string address, HttpStatusCode refusal, bool lastTry)
    {
        if (lastTry || refusal == HttpStatusCode.Unauthorized) throw new WsScrcpyRefusedException(RefusalText(address));
    }

    internal static string RefusalText(string address) =>
        $"ws-scrcpy-web at {address} does not let Control Menu in. If sign-in is switched on there, "
        + "Control Menu cannot search for devices or read their details through it yet.";

    /// <summary>The cookie to send there, or null for an old version, which has none.</summary>
    private async Task<string?> CookieAsync(string address, bool fetchAgain, CancellationToken ct)
    {
        lock (_lock)
        {
            if (!fetchAgain && _known is { } known && known.Address == address) return known.Cookie;
        }

        using var response = await httpFactory.CreateClient(HttpClientName).GetAsync(address + "/", ct);
        var cookie = response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.Select(v => v.Split(';')[0].Trim()).FirstOrDefault(v => v.StartsWith(TokenStart, StringComparison.Ordinal))
            : null;
        lock (_lock) _known = cookie is null ? null : (address, cookie);
        return cookie;
    }
}
