using System.Net.WebSockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ControlMenu.Tests.TestHelpers;

/// <summary>
/// A real web host on 127.0.0.1 that lets callers in as ws-scrcpy-web 0.5.13 does: its start page hands
/// out a token as a cookie, and its API and its WebSockets want that cookie back.
/// </summary>
internal sealed class FakeWsScrcpyWeb : IAsyncDisposable
{
    public sealed record Request(string Method, string PathAndQuery, string? Cookie);

    private readonly WebApplication _app;
    private readonly List<Request> _requests = [];

    /// <summary>Another one is a restart; null is an old version that knows none.</summary>
    public string? Token { get; set; } = "first-token";
    public bool RequiresSignIn { get; set; }
    /// <summary>No token is ever the right one.</summary>
    public bool RefusesAll { get; set; }
    /// <summary>What the API answers.</summary>
    public string Json { get; set; } = "null";
    /// <summary>What happens on a WebSocket that got in.</summary>
    public Func<WebSocket, Task> OnSocket { get; set; } = socket => CloseAsync(socket, WebSocketCloseStatus.NormalClosure);

    public string Url { get; }

    public IReadOnlyList<Request> Requests { get { lock (_requests) return [.. _requests]; } }

    private FakeWsScrcpyWeb(WebApplication app)
    {
        _app = app;
        app.UseWebSockets();
        app.Run(AnswerAsync);
        app.Start();
        Url = app.Urls.Single();
    }

    public static FakeWsScrcpyWeb Start()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        return new FakeWsScrcpyWeb(builder.Build());
    }

    private async Task AnswerAsync(HttpContext context)
    {
        var cookie = context.Request.Headers.Cookie.FirstOrDefault();
        lock (_requests) _requests.Add(new Request(context.Request.Method, context.Request.Path + context.Request.QueryString, cookie));

        var allowed = !RefusesAll && (Token is null || context.Request.Cookies["ws_scrcpy_token"] == Token);
        if (context.WebSockets.IsWebSocketRequest)
        {
            if (!allowed) { context.Response.StatusCode = StatusCodes.Status403Forbidden; return; }
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            if (RequiresSignIn) await CloseAsync(socket, (WebSocketCloseStatus)4401);
            else await OnSocket(socket);
        }
        else if (context.Request.Path.StartsWithSegments("/api"))
        {
            context.Response.StatusCode = !allowed ? StatusCodes.Status403Forbidden
                : RequiresSignIn ? StatusCodes.Status401Unauthorized : StatusCodes.Status200OK;
            if (context.Response.StatusCode == StatusCodes.Status200OK) await context.Response.WriteAsync(Json);
        }
        else
        {
            if (Token is not null) context.Response.Headers.SetCookie = $"ws_scrcpy_token={Token}; Path=/; SameSite=Strict; HttpOnly";
            await context.Response.WriteAsync("<html></html>");
        }
    }

    public static Task SendAsync(WebSocket socket, string json) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);

    /// <summary>Closes as ws-scrcpy-web does: the connection stays until the other side has read it.</summary>
    public static async Task CloseAsync(WebSocket socket, WebSocketCloseStatus status)
    {
        try { await socket.CloseAsync(status, null, CancellationToken.None); }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { /* it hung up without an answer */ }
    }

    public async ValueTask DisposeAsync()
    {
        // Not StopAsync first: that would wait for a WebSocket that a test left open.
        using var now = new CancellationTokenSource();
        now.Cancel();
        await _app.StopAsync(now.Token);
        await _app.DisposeAsync();
    }
}
