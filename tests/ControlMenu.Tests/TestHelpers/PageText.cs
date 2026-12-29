using System.Text.RegularExpressions;
using Bunit;
using Microsoft.AspNetCore.Components;

namespace ControlMenu.Tests.TestHelpers;

/// <summary>What a person reads on a page.</summary>
internal static class PageText
{
    /// <summary>Stands on two pages, in the same words.</summary>
    public const string NameNeedsAnEntry =
        "If the address uses a name instead of localhost or an IP address, add that name to allowedHosts in ws-scrcpy-web's "
        + "config.json. Until you do, ws-scrcpy-web refuses the connection (error 403).";

    /// <summary>The text without its elements, with single blanks as a browser shows it.</summary>
    public static string Of<T>(IRenderedComponent<T> cut) where T : IComponent =>
        Regex.Replace(string.Concat(cut.Nodes.Select(n => n.TextContent)), @"\s+", " ");
}
