namespace ControlMenu.Services;

/// <summary>What every page says beside the field of a secret that <see cref="IConfigurationService.IsSecretUnreadableAsync"/> names.</summary>
public static class UnreadableSecret
{
    public static string Notice(string what) =>
        $"The saved {what} cannot be read by this Windows account. Enter it again.";
}
