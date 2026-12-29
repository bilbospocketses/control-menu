using System.Net;

namespace ControlMenu.Modules.Jellyfin.Services;

/// <summary>
/// The address in the settings leads on to another one. It is not followed: .NET takes the header with
/// the API key away at a redirect, and it makes a GET of a POST at a 301 or 302. The message is for the user.
/// </summary>
public sealed class JellyfinRedirectException : HttpRequestException
{
    private JellyfinRedirectException(string message, HttpStatusCode code) : base(message, null, code) { }

    /// <summary>Null if the answer to this request does not lead on.</summary>
    internal static JellyfinRedirectException? For(Uri asked, HttpResponseMessage answer)
    {
        if ((int)answer.StatusCode is not (301 or 302 or 303 or 307 or 308) || answer.Headers.Location is not { } location) return null;

        var target = new Uri(asked, location);
        // Without the path and the query: they can hold what is nobody's business.
        return new(target.Scheme == asked.Scheme && target.Authority == asked.Authority
            ? "Jellyfin's address leads on to another path on the same server. Check the address in Settings > Jellyfin, base path included, then start the job again."
            : $"Jellyfin's address leads on to {target.Scheme}://{target.Authority}. Enter that address in Settings > Jellyfin, then start the job again.",
            answer.StatusCode);
    }
}
