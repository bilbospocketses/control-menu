using System.Globalization;

namespace ControlMenu.Services;

/// <summary>What the two pages take as the port of the mail server.</summary>
internal static class MailPort
{
    public const string Refused = "The port must be a number from 1 to 65535.";

    public static bool Exists(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && Exists(port);

    public static bool Exists(int port) => port is >= 1 and <= 65535;
}
