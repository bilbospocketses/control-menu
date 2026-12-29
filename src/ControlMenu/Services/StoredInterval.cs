namespace ControlMenu.Services;

/// <summary>An interval out of the settings, in seconds.</summary>
internal static class StoredInterval
{
    /// <param name="stored">What the settings hold. No number, or one that is no interval, counts as the default.</param>
    /// <param name="zeroIsOff">True where the page offers 0 as "disabled": then it is given back as it is.</param>
    public static int Read(string? stored, int defaultSeconds, bool zeroIsOff) =>
        int.TryParse(stored, out var seconds) && (seconds > 0 || (seconds == 0 && zeroIsOff)) ? seconds : defaultSeconds;
}
