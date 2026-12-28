namespace ControlMenu.Tests.TestHelpers;

/// <summary>Velopack wants its start called once per process before any of it is used.</summary>
internal static class VelopackInit
{
    private static readonly Lazy<bool> Done = new(() =>
    {
        Velopack.VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        return true;
    });

    public static void Once() => _ = Done.Value;
}
