using ControlMenu.Common.Update;
using ControlMenu.Launcher.Supervisor;
using Xunit;

namespace ControlMenu.Launcher.Tests.Supervisor;

/// <summary>
/// What the launcher does when the app ends: only exit code 75 installs an update, and a failure to
/// start the installation brings the app back once. The app and the installation are stand-ins.
/// </summary>
public sealed class ChildSupervisorTests : IDisposable
{
    private readonly string _dataRoot = Path.Combine(Path.GetTempPath(), "cm-supervisor-" + Guid.NewGuid().ToString("N"));
    private readonly UpdateNoteFile _notes;

    // Everything that happened, in order.
    private readonly List<string> _events = [];

    public ChildSupervisorTests() => _notes = UpdateNoteFile.In(_dataRoot);

    public void Dispose()
    {
        if (Directory.Exists(_dataRoot)) Directory.Delete(_dataRoot, recursive: true);
        if (File.Exists(_dataRoot)) File.Delete(_dataRoot);
    }

    /// <summary>Ends with the given codes, one per start. One start too many fails the test.</summary>
    private sealed class App(List<string> events, params int[] codes) : IAppProcess
    {
        private int _starts;

        public int RunToExit()
        {
            Assert.True(_starts < codes.Length, "the app was started more often than expected");
            events.Add("app");
            return codes[_starts++];
        }
    }

    private sealed class Installer(List<string> events, string? pending, Exception? failure = null) : IUpdateInstaller
    {
        public Action WhenStarted { get; init; } = () => { };

        public string? InstalledVersion() => "1.3.2";
        public string? PendingVersion() => pending;

        public void StartInstallation()
        {
            events.Add("install");
            WhenStarted();
            if (failure is not null) throw failure;
        }
    }

    private int Run(IAppProcess app, IUpdateInstaller installer) =>
        ChildSupervisor.Run(app, installer, _notes, () => _events.Add("hygiene"));

    private UpdateNote? Note() => _notes.TakeOnce(problem => Assert.Fail(problem));

    [Fact]
    public void ExitCode75_StartsTheInstallationOnce_AndEnds()
    {
        UpdateNote? noteAtStart = null;
        var installer = new Installer(_events, "1.3.3") { WhenStarted = () => noteAtStart = Note() };

        Run(new App(_events, 75), installer);

        Assert.Equal(["app", "hygiene", "install"], _events);
        // It must be there before Update.exe runs: from then on nobody else would write it.
        Assert.Equal(new UpdateNote("1.3.2", "1.3.3"), noteAtStart);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(74)]
    [InlineData(76)]
    [InlineData(-1073741819)] // An access violation, as Windows reports it.
    public void AnyOtherExitCode_IsPassedOn_AndInstallsNothing(int code)
    {
        var result = Run(new App(_events, code), new Installer(_events, "1.3.3"));

        Assert.Equal(code, result);
        Assert.Equal(["app"], _events);
        Assert.Null(Note());
    }

    [Fact]
    public void ExitCode75_WithoutAPackage_StartsTheAppAgain_AndTheNoteSaysWhy()
    {
        var result = Run(new App(_events, 75, 0), new Installer(_events, pending: null));

        Assert.Equal(0, result);
        Assert.Equal(["app", "hygiene", "app"], _events);
        Assert.Equal(new UpdateNote("1.3.2", null, "No downloaded update was found."), Note());
    }

    [Fact]
    public void ExitCode75_WithAnInstallationThatCannotStart_StartsTheAppAgain_AndTheNoteSaysWhy()
    {
        var installer = new Installer(_events, "1.3.3", new FileNotFoundException("Cannot find Update.exe"));

        var result = Run(new App(_events, 75, 0), installer);

        Assert.Equal(0, result);
        Assert.Equal(["app", "hygiene", "install", "app"], _events);
        Assert.Equal(new UpdateNote("1.3.2", "1.3.3", "The installation could not be started: Cannot find Update.exe"), Note());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASecondInstallationThatCannotStart_EndsTheLauncher(bool hasPackage)
    {
        var installer = new Installer(_events, hasPackage ? "1.3.3" : null, new FileNotFoundException("Cannot find Update.exe"));

        Run(new App(_events, 75, 75), installer);

        Assert.Equal(2, _events.Count(e => e == "app"));
        Assert.NotNull(Note()?.Failure);
    }

    [Fact]
    public void LauncherStart_WithAPackageAndANoteThere_StartsTheAppAndNoInstallation()
    {
        // As after a failed update: Update.exe has started the launcher again, and the package is
        // still there. A new installation takes a new click, so it cannot go round.
        var left = new UpdateNote("1.3.2", "1.3.3");
        _notes.Write(left);

        Run(new App(_events, 0), new Installer(_events, "1.3.3"));

        Assert.Equal(["app"], _events);
        Assert.Equal(left, Note());
    }

    [Fact]
    public void AHygieneThatThrows_DoesNotStopTheInstallation()
    {
        ChildSupervisor.Run(new App(_events, 75), new Installer(_events, "1.3.3"), _notes,
            () => throw new InvalidOperationException("made up"));

        Assert.Equal(["app", "install"], _events);
    }

    [Fact]
    public void ANoteThatCannotBeWritten_DoesNotStopTheInstallation()
    {
        File.WriteAllText(_dataRoot, "a file where the folder should be");

        Run(new App(_events, 75), new Installer(_events, "1.3.3"));

        Assert.Equal(["app", "hygiene", "install"], _events);
    }

    [Fact]
    public void TheLauncherLogsTheVersionItWasBuiltWith()
    {
        Assert.Equal(typeof(ChildSupervisor).Assembly.GetName().Version!.ToString(3), Program.Version);
    }
}
