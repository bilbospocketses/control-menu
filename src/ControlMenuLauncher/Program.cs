using System.Reflection;
using System.Runtime.Versioning;
using ControlMenu.Common.Access;
using ControlMenu.Common.Logging;
using ControlMenu.Common.Paths;
using ControlMenu.Common.Seeding;
using ControlMenu.Common.Update;
using ControlMenu.Launcher.Data;
using ControlMenu.Launcher.Hooks;
using ControlMenu.Launcher.Supervisor;

namespace ControlMenu.Launcher;

internal static class Program
{
    /// <summary>The version this program was built with, without the commit behind the "+".
    /// The release build sets it; the plain assembly version stays at what the project file says.</summary>
    internal static string Version =>
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion.Split('+')[0] ?? "unknown";

    private static int Main(string[] args)
    {
        // Composition root: derive paths first so the logger has somewhere to land.
        IDataPathResolver paths;
        try
        {
            paths = DataPathResolverFactory.CreateFromCurrentProcess();
        }
        catch (Exception ex)
        {
            // Last-resort: write to %TEMP% so we have a paper trail before exiting.
            // main.rs has a similar fallback for resolve_install_root failures.
            var fallbackLog = Path.Combine(Path.GetTempPath(), "ControlMenuLauncher-bootstrap-failure.log");
            try
            {
                File.AppendAllText(fallbackLog, $"{DateTime.UtcNow:o} bootstrap failed: {ex}\n");
            }
            catch
            {
                // Best-effort: if %TEMP% is also unwritable, swallow silently.
            }
            return 1;
        }

        // The log lies in a folder that step 3 makes, or whose rights it sets. Until then the lines wait.
        // If the start ends before that, they are written only if the folder is there: one made at an
        // installation by an administrator or SYSTEM would be theirs, and step 3 leaves the rights of such.
        LauncherLogger.Hold();
        try
        {
            return Run(args, paths);
        }
        finally
        {
            LauncherLogger.WriteHeldWithoutFolder();
        }
    }

    private static int Run(string[] args, IDataPathResolver paths)
    {
        // Phase 3 marker: --print-active-session shortcut goes here, BEFORE
        // LauncherLogger.Info/Info, so service polls don't generate launcher-start
        // log noise. (main.rs:18-43)

        LauncherLogger.Info($"ControlMenuLauncher v{Version} starting");
        LauncherLogger.Info($"argv: [{string.Join(", ", args.Select(a => $"\"{a}\""))}]");

        // Phase 3 marker: elevated_runner::handle(args) dispatch goes here,
        // BEFORE Velopack hook dispatch. (main.rs:58-66)

        // 1. Velopack lifecycle hook dispatch — BEFORE VelopackApp.Build().Run().
        //    Mirrors main.rs:68-75. Catches unknown --veloapp-* flags here too
        //    (Gotcha 4) so VelopackApp.Run() never silently consumes them.
        var hookExit = VelopackHookDispatcher.HandleVelopackHook(args, paths);
        if (hookExit is int hookCode)
        {
            LauncherLogger.Info($"hook handler exiting with code {hookCode}");
            return hookCode;
        }

        // 2. Single-instance guard. Acquired AFTER hook dispatch (hooks are
        //    short-lived single-shots that legitimately race with a running
        //    instance). Mirrors main.rs:110-133.
        //    Windows-only: the guard is a named kernel mutex, and both CurrentMutexName and
        //    Acquire are [SupportedOSPlatform("windows")]. Guarded here rather than marking the
        //    whole launcher Windows-only.
        SingleInstance? instance = null;
        if (OperatingSystem.IsWindows())
        {
            instance = SingleInstance.Acquire(SingleInstance.CurrentMutexName());
            if (instance is null)
            {
                LauncherLogger.Info("another ControlMenuLauncher instance is already running; exiting");
                return 0;
            }

            // 3. Keep the data to this account. After the guard, so that two starts at once do not
            //    change the same lists, and before anything is written or started from there.
            if (!PrepareData(paths))
            {
                instance.Dispose();
                return 1;
            }
        }
        LauncherLogger.WriteHeld();

        if (OperatingSystem.IsWindows())
        {
            // 4. Take back the write access to the program folder that older versions gave to every
            //    account. After the guard, so that two starts at once do not both ask, and before
            //    VelopackApp, which chooses its package folder by whether this one can be written.
            new OldWriteGrant(new WindowsProgramFolder(paths.GetInstallRoot()), paths.GetDataRoot(), Version,
                LauncherLogger.Info, LauncherLogger.Error).TakeBack();
        }

        // Hydrate pre-seeded dependencies from current\seed\dependencies\ into
        // <dataRoot>\dependencies\ (parity with ws-scrcpy-web's seed/node\
        // bootstrap). Idempotent — tools that are there are preserved so
        // user-updated deps survive a Velopack swap of the seed bundle; one that
        // was only copied in part is completed.
        try
        {
            var hydrate = SeedHydrator.Hydrate(paths.GetCurrentDir(), paths.GetDependenciesDir(), FileOwners.OfThisComputer());
            if (hydrate.Copied > 0 || hydrate.Skipped > 0 || hydrate.Pruned > 0)
            {
                LauncherLogger.Info($"seed hydrate: copied={hydrate.Copied} skipped={hydrate.Skipped} pruned={hydrate.Pruned}");
            }
            foreach (var problem in hydrate.Problems)
            {
                LauncherLogger.Error($"seed hydrate: could not copy {problem} (the next start tries again)");
            }
        }
        catch (Exception ex)
        {
            LauncherLogger.Error($"seed hydrate failed (continuing — wizard may fail if deps missing): {ex.Message}");
        }

        // Phase 3 marker: --local-takeover override (post-uninstall handoff)
        // sets is_service_mode = false here. (main.rs:183-194)

        try
        {
            // 5. VelopackApp init. MUST be the first executable code path on
            //    the normal-launch branch per SP3 P2 Contract 5 + Gotcha 1
            //    (auto-apply default true → infinite Update.exe re-fire loop
            //    after a successful apply, because the .nupkg stays in
            //    packages\). Mirror main.rs:135-156.
            //
            //    .NET API: VelopackApp.Build().SetAutoApplyOnStartup(false).Run()
            //    Run() takes NO arguments — the .NET SDK reads argv automatically
            //    via Environment.GetCommandLineArgs(). Context7 confirmed:
            //    `public void Run()` (Velopack 0.0.1298). The Rust `.run()` is
            //    equivalent. Use .SetArgs(args) only if argv override is needed.
            Velopack.VelopackApp.Build()
                .SetAutoApplyOnStartup(false)
                .Run();

            // Phase 2 marker: tray::spawn(is_service_mode) goes here, BEFORE
            // supervisor::run blocking loop. (main.rs:158-196)

            // Kill-on-close Job Object: the supervised child + its grandchildren
            // (go2rtc/adb/scrcpy) die with the launcher, however it ends: normally,
            // for an update, or killed (Servy stop, Task Manager, MSI uninstall).
            // Only the child is in the job. Velopack's Update.exe is started by this
            // process, which is not in it, so it lives on and can do the swap.
            using var job = OperatingSystem.IsWindows() ? JobObject.CreateKillOnClose() : null;

            // 6. Run ControlMenu.exe until it ends, and install a downloaded update
            //    if it asks for that. Phase 3 adds a crash-restart loop.
            return ChildSupervisor.Run(
                new ControlMenuProcess(paths, job),
                new VelopackUpdateInstaller(),
                UpdateNoteFile.In(paths.GetDataRoot()),
                // Blocking on purpose: the supervisor is synchronous, and a console host has no
                // SynchronizationContext to deadlock against.
                () => PreApplyHygiene.RunAsync(paths).GetAwaiter().GetResult());
        }
        finally
        {
            instance?.Dispose();
            LauncherLogger.Info("ControlMenuLauncher exiting");
        }
    }

    /// <returns>False if the data belongs to another account, and the user has been told.</returns>
    [SupportedOSPlatform("windows")]
    private static bool PrepareData(IDataPathResolver paths)
    {
        try
        {
            return new DataFolders(paths, new WindowsFolderAccess(), LauncherLogger.Info, LauncherLogger.Error)
                .Prepare(text =>
                {
                    // The window can stay open for long, and the computer can be shut down meanwhile.
                    LauncherLogger.WriteHeldWithoutFolder();
                    MessageWindow.Show(text);
                });
        }
        catch (Exception ex)
        {
            LauncherLogger.Error($"data folder: its rights could not be looked at (continuing): {ex.Message}");
            return true;
        }
    }
}
