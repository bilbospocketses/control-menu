using ControlMenu.Common.Access;
using ControlMenu.Common.Paths;
using ControlMenu.Launcher.Data;
using Xunit;

namespace ControlMenu.Launcher.Tests.Data;

/// <summary>
/// What the launcher does to the data folders, and in which order. Nobody may lose their own data, so
/// the order is the point: first the own rights, proven, and only then the inherited ones go.
/// </summary>
public sealed class DataFoldersTests
{
    private const string Root = "/data-root";
    private static readonly string[] All = ["config", "keys", "logs", "dependencies", "jellyfin-backups", "temp", "control"];

    private readonly Access _access = new();
    private readonly List<string> _infos = [];
    private readonly List<string> _errors = [];
    private readonly List<string> _told = [];

    private static string At(string name) => Path.Combine(Root, name);

    private bool Prepare(IDataPathResolver? paths = null) =>
        new DataFolders(paths ?? new VelopackPaths(), _access, _infos.Add, _errors.Add).Prepare(_told.Add);

    private sealed class VelopackPaths : IDataPathResolver
    {
        public string GetInstallRoot() => "/program";
        public string GetCurrentDir() => "/program/current";
        public string GetDataRoot() => Root;
        public string GetConfigDir() => At("config");
        public string GetDbPath() => Path.Combine(At("config"), "controlmenu.db");
        public string GetAppConfigPath() => Path.Combine(At("config"), "app-config.json");
        public string GetDependenciesDir() => At("dependencies");
        public string GetLogsDir() => At("logs");
        public string GetKeysDir() => At("keys");
        public string GetJellyfinBackupsDir() => At("jellyfin-backups");
    }

    /// <summary>A stand-in for Windows' lists that writes down each step.</summary>
    private sealed class Access : IFolderAccess
    {
        public Dictionary<string, FolderRights> Folders { get; } = [];
        public Dictionary<string, FileOwner> Owners { get; } = [];
        public List<string> Steps { get; } = [];
        public string? Failing { get; set; }
        /// <summary>How an owner fails to be read. Windows says "access denied" with an <see cref="UnauthorizedAccessException"/>.</summary>
        public Exception OwnerFailure { get; set; } = new IOException("made up");
        /// <summary>Adding goes through, but the list does not show it.</summary>
        public bool AddingHasNoEffect { get; set; }
        /// <summary>Answers of <see cref="CanWrite"/>, in order; afterwards always yes.</summary>
        public Queue<bool> Writes { get; } = new();

        public bool IsElevated { get; set; }
        public bool Exists(string path) => Folders.ContainsKey(path) || Owners.ContainsKey(path);

        public FileOwner OwnerOf(string path) =>
            Failing == $"owner {Name(path)}" ? throw OwnerFailure
            : Folders.TryGetValue(path, out var rights) ? rights.Owner : Owners[path];

        public void CreateForMe(string folder)
        {
            Step("create", folder);
            Folders[folder] = new FolderRights(FileOwner.Me, HasThree: true, Inherits: false);
        }

        public FolderRights Read(string folder)
        {
            Step("read", folder);
            return Folders[folder];
        }

        public void AddThree(string folder)
        {
            Step("add", folder);
            if (!AddingHasNoEffect) Folders[folder] = Folders[folder] with { HasThree = true };
        }

        public void DropInherited(string folder)
        {
            Step("drop", folder);
            Folders[folder] = Folders[folder] with { Inherits = false };
        }

        public void RestoreInherited(string folder)
        {
            Step("restore", folder);
            Folders[folder] = Folders[folder] with { Inherits = true };
        }

        public bool CanWrite(string folder)
        {
            Step("write", folder);
            return !Writes.TryDequeue(out var can) || can;
        }

        private void Step(string what, string folder)
        {
            var step = $"{what} {Name(folder)}";
            Steps.Add(step);
            if (step == Failing) throw new IOException("made up");
        }

        private static string Name(string path) => Path.GetFileName(path);
    }

    /// <summary>All folders are there and right already, except the one under test.</summary>
    private void OnlyConfigIs(FileOwner owner, bool hasThree = false, bool inherits = true)
    {
        foreach (var name in All) _access.Folders[At(name)] = new FolderRights(FileOwner.Me, HasThree: true, Inherits: false);
        _access.Folders[At("config")] = new FolderRights(owner, hasThree, inherits);
    }

    private string[] StepsAt(string name) => _access.Steps.Where(s => s.EndsWith(" " + name)).Select(s => s.Split(' ')[0]).ToArray();

    [Fact]
    public void MissingFolders_AreMadeWithTheRights_AndNothingElseIsDoneToThem()
    {
        Assert.True(Prepare());

        Assert.Equal(All.Select(name => $"create {name}"), _access.Steps);
        Assert.Empty(_errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MyOwnFolder_FirstGetsMyRights_ThenTheyAreProven_AndOnlyThenTheInheritedOnesGo(bool elevated)
    {
        OnlyConfigIs(FileOwner.Me);
        _access.IsElevated = elevated;

        Assert.True(Prepare());

        Assert.Equal(["read", "add", "read", "write", "drop", "write"], StepsAt("config"));
        Assert.Equal(new FolderRights(FileOwner.Me, HasThree: true, Inherits: false), _access.Folders[At("config")]);
        Assert.Contains($"{At("config")} is now open to this account and administrators only", Assert.Single(_infos));
        Assert.Empty(_errors);
    }

    [Fact]
    public void TheSecondStart_ReadsEachFolderOnce_AndWritesNothing()
    {
        foreach (var name in All) _access.Folders[At(name)] = new FolderRights(FileOwner.Me, HasThree: false, Inherits: true);
        Prepare();
        _access.Steps.Clear();
        _infos.Clear();

        Assert.True(Prepare());

        Assert.Equal(All.Select(name => $"read {name}"), _access.Steps);
        Assert.Empty(_infos);
    }

    [Theory]
    [InlineData("add config")]
    [InlineData("read config")]
    public void IfAddingFails_WhatIsInheritedStays(string failing)
    {
        OnlyConfigIs(FileOwner.Me);
        _access.Failing = failing;

        Assert.True(Prepare());

        Assert.DoesNotContain("drop config", _access.Steps);
        Assert.True(_access.Folders[At("config")].Inherits);
        Assert.Contains(At("config"), Assert.Single(_errors));
    }

    [Fact]
    public void IfTheListDoesNotShowMyRights_WhatIsInheritedStays()
    {
        OnlyConfigIs(FileOwner.Me);
        _access.AddingHasNoEffect = true;

        Assert.True(Prepare());

        Assert.Equal(["read", "add", "read"], StepsAt("config"));
        Assert.Contains("keeps its old rights", Assert.Single(_errors));
    }

    [Fact]
    public void IfICannotWriteBefore_WhatIsInheritedStays()
    {
        OnlyConfigIs(FileOwner.Me);
        _access.Writes.Enqueue(false);

        Assert.True(Prepare());

        Assert.Equal(["read", "add", "read", "write"], StepsAt("config"));
        Assert.Contains("keeps its old rights", Assert.Single(_errors));
    }

    [Fact]
    public void IfICannotWriteAfterwards_ItInheritsAgain()
    {
        OnlyConfigIs(FileOwner.Me);
        _access.Writes.Enqueue(true);
        _access.Writes.Enqueue(false);

        Assert.True(Prepare());

        Assert.Equal(["read", "add", "read", "write", "drop", "write", "restore"], StepsAt("config"));
        Assert.True(_access.Folders[At("config")].Inherits);
        Assert.Contains("has its old rights again", Assert.Single(_errors));
    }

    /// <summary>As older versions left it when this account installed them: the installer's call of the launcher
    /// made it. If that call ran as an administrator or as SYSTEM, the folder is theirs and keeps its rights
    /// (<see cref="AFolderOfTheAdministrators_KeepsItsRights_AndTheLogSaysWhy"/>).</summary>
    [Fact]
    public void ALogFolderThatIsThereAlready_GetsItsRightsLikeTheOthers()
    {
        _access.Folders[At("logs")] = new FolderRights(FileOwner.Me, HasThree: false, Inherits: true);

        Assert.True(Prepare());

        Assert.Equal(["read", "add", "read", "write", "drop", "write"], StepsAt("logs"));
        Assert.Equal(new FolderRights(FileOwner.Me, HasThree: true, Inherits: false), _access.Folders[At("logs")]);
    }

    /// <summary>Opening it "again" would let accounts in that it kept out before.</summary>
    [Fact]
    public void AFolderThatWasClosedBefore_IsNeverOpened()
    {
        OnlyConfigIs(FileOwner.Me, hasThree: false, inherits: false);
        _access.Writes.Enqueue(true);
        _access.Writes.Enqueue(false);

        Assert.True(Prepare());

        Assert.Equal(["read", "add", "read", "write"], StepsAt("config"));
        Assert.Equal(new FolderRights(FileOwner.Me, HasThree: true, Inherits: false), _access.Folders[At("config")]);
        Assert.Empty(_errors);
    }

    [Fact]
    public void IfItCannotInheritAgain_TheLogSaysThat_AndTheOthersGoOn()
    {
        foreach (var name in All) _access.Folders[At(name)] = new FolderRights(FileOwner.Me, HasThree: false, Inherits: true);
        _access.Writes.Enqueue(true);
        _access.Writes.Enqueue(false);
        _access.Failing = "restore config";

        Assert.True(Prepare());

        var said = Assert.Single(_errors);
        Assert.Contains($"{At("config")} could not be opened again after a failure", said);
        Assert.Contains("made up", said);
        Assert.Contains("this account could no longer write there", said);
        Assert.All(All, name => Assert.False(_access.Folders[At(name)].Inherits));
    }

    [Fact]
    public void IfTakingAwayFails_ItInheritsAgain()
    {
        OnlyConfigIs(FileOwner.Me);
        _access.Failing = "drop config";

        Assert.True(Prepare());

        Assert.Equal("restore", StepsAt("config")[^1]);
        Assert.Contains("has its old rights again: made up", Assert.Single(_errors));
    }

    [Theory]
    [InlineData("config")]
    [InlineData("logs")]
    public void AFolderOfTheAdministrators_KeepsItsRights_AndTheLogSaysWhy(string name)
    {
        OnlyConfigIs(FileOwner.Me, hasThree: true, inherits: false);
        _access.Folders[At(name)] = new FolderRights(FileOwner.Neutral, HasThree: false, Inherits: true);

        Assert.True(Prepare());

        Assert.Equal(["read"], StepsAt(name));
        Assert.Contains($"{At(name)} keeps its old rights, because it belongs to the system or the administrators", Assert.Single(_infos));
        Assert.Empty(_told);
    }

    /// <summary>As after a start as administrator by the same person. The program is the administrators', too,
    /// so their settings may say what it starts.</summary>
    [Theory]
    [InlineData("config")]
    [InlineData("controlmenu.db")]
    public void DataOfTheAdministratorsOrTheSystem_IsNotAnotherAccounts(string theirs)
    {
        OnlyConfigIs(theirs == "config" ? FileOwner.Neutral : FileOwner.Me);
        _access.Owners[new VelopackPaths().GetDbPath()] = theirs == "config" ? FileOwner.Me : FileOwner.Neutral;

        Assert.True(Prepare());

        Assert.Empty(_told);
        Assert.Empty(_errors);
    }

    [Fact]
    public void AFolderOfTheAdministratorsThatIsRightAlready_NeedsNoLine()
    {
        OnlyConfigIs(FileOwner.Neutral, hasThree: true, inherits: false);

        Prepare();

        Assert.Empty(_infos);
    }

    [Fact]
    public void AForeignFolderOfTheOthers_KeepsItsRights_AndTheAppStarts()
    {
        OnlyConfigIs(FileOwner.Me, hasThree: true, inherits: false);
        _access.Folders[At("dependencies")] = new FolderRights(FileOwner.Foreign, HasThree: false, Inherits: true);

        Assert.True(Prepare());

        Assert.Equal(["read"], StepsAt("dependencies"));
        Assert.Contains("belongs to another account", Assert.Single(_infos));
        Assert.Empty(_told);
    }

    [Fact]
    public void OneFolderThatFails_DoesNotKeepTheOthersFromIt()
    {
        foreach (var name in All) _access.Folders[At(name)] = new FolderRights(FileOwner.Me, HasThree: false, Inherits: true);
        _access.Failing = "add keys";

        Assert.True(Prepare());

        Assert.Equal(["keys"], All.Where(name => _access.Folders[At(name)].Inherits));
        Assert.Single(_errors);
    }

    [Fact]
    public void TheDataRoot_AndABackupFolderElsewhere_AreNotAmongThem()
    {
        var folders = new DataFolders(new VelopackPaths(), _access, _infos.Add, _errors.Add).Folders;

        Assert.Equal(All.Select(At), folders);
    }

    [Fact]
    public void WithoutAnInstallation_TheFolderOfTheProgramItselfIsLeftAlone()
    {
        // There the settings lie in the data root.
        var folders = new DataFolders(new DevDataPathResolver(Root), _access, _infos.Add, _errors.Add).Folders;

        Assert.DoesNotContain(Root, folders);
        Assert.Equal(6, folders.Count);
    }

    [Theory]
    [InlineData("config")]
    [InlineData("controlmenu.db")]
    public void DataOfAnotherAccount_IsToldOnce_AndNothingIsChangedOrStarted(string foreign)
    {
        OnlyConfigIs(foreign == "config" ? FileOwner.Foreign : FileOwner.Me);
        _access.Owners[new VelopackPaths().GetDbPath()] = foreign == "config" ? FileOwner.Me : FileOwner.Foreign;

        Assert.False(Prepare());

        Assert.Empty(_access.Steps);
        var told = Assert.Single(_told);
        Assert.Contains("belongs to another Windows account", told);
        Assert.Contains(At("config"), told);
        Assert.Contains("can be used from that account", told);
        // It sends nobody to a start as administrator: the settings in there say which programs are started.
        Assert.EndsWith("Control Menu can be used from that account.", told);
        Assert.DoesNotContain("administrator", told);
        Assert.DoesNotContain("no longer exists", told);
        var logged = Assert.Single(_errors);
        Assert.Contains("belongs to another Windows account", logged);
        Assert.Contains(At("config"), logged);
    }

    [Fact]
    public void DataOfAnotherAccount_AsAdministrator_TheAppStarts_AndNoRightsChange()
    {
        OnlyConfigIs(FileOwner.Foreign);
        _access.IsElevated = true;

        Assert.True(Prepare());

        Assert.Empty(_access.Steps);
        Assert.Empty(_told);
        Assert.Contains("no rights are changed", Assert.Single(_infos));
    }

    [Fact]
    public void AMessageThatCannotBeShown_StillStartsNothing()
    {
        OnlyConfigIs(FileOwner.Foreign);

        var starts = new DataFolders(new VelopackPaths(), _access, _infos.Add, _errors.Add)
            .Prepare(_ => throw new InvalidOperationException("made up"));

        Assert.False(starts);
        Assert.Equal(2, _errors.Count);
    }

    [Fact]
    public void AnOwnerThatCannotBeRead_DoesNotKeepTheAppFromStarting()
    {
        OnlyConfigIs(FileOwner.Me, hasThree: true, inherits: false);
        _access.Failing = "owner config";

        Assert.True(Prepare());

        Assert.Empty(_told);
        Assert.Contains("cannot be read", Assert.Single(_errors));
    }

    [Theory]
    [InlineData("config")]
    [InlineData("controlmenu.db")]
    public void AnOwnerThatThisAccountMayNotRead_CountsAsAnotherAccount(string closed)
    {
        // Once the account that uses the data has closed it, no other account may even read whose it is.
        OnlyConfigIs(FileOwner.Me, hasThree: true, inherits: false);
        _access.Owners[new VelopackPaths().GetDbPath()] = FileOwner.Me;
        _access.Failing = $"owner {closed}";
        _access.OwnerFailure = new UnauthorizedAccessException("made up");

        Assert.False(Prepare());

        Assert.Empty(_access.Steps);
        Assert.EndsWith("Control Menu can be used from that account.", Assert.Single(_told));
        Assert.Equal(2, _errors.Count);
        // So that a support question can tell this from an owner that was read.
        Assert.Contains($"{closed} may not be read by this account (made up), so the data counts as another account's", _errors[0]);
        Assert.Contains("belongs to another Windows account", _errors[1]);
    }

    [Fact]
    public void AnOwnerThatThisAccountMayNotRead_AsAdministrator_TheAppStarts()
    {
        OnlyConfigIs(FileOwner.Me, hasThree: true, inherits: false);
        _access.IsElevated = true;
        _access.Failing = "owner config";
        _access.OwnerFailure = new UnauthorizedAccessException("made up");

        Assert.True(Prepare());

        Assert.Empty(_told);
        Assert.Contains("cannot be read", Assert.Single(_errors));
    }

    [Fact]
    public void FoldersMadeByMyStartAsAdministrator_AreMineInAnOrdinaryStart()
    {
        _access.IsElevated = true;
        Assert.True(Prepare());
        _access.IsElevated = false;
        _access.Steps.Clear();

        Assert.True(Prepare());

        Assert.Empty(_told);
        Assert.Empty(_errors);
        Assert.Equal(All.Select(name => $"read {name}"), _access.Steps);
    }

    [Fact]
    public void TheLauncher_LooksAtTheData_AfterTheGuard_AndBeforeAnythingUsesIt()
    {
        // Read from the source: the launcher's Main cannot be run here.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ControlMenu.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var code = string.Join('\n', File.ReadAllLines(Path.Combine(dir.FullName, "src", "ControlMenuLauncher", "Program.cs"))
            .Select(line => line.Trim()).Where(line => !line.StartsWith("//", StringComparison.Ordinal)));

        int[] places =
        [
            code.IndexOf("SingleInstance.Acquire(", StringComparison.Ordinal),
            code.IndexOf("if (!PrepareData(paths))\n{\ninstance.Dispose();\nreturn 1;\n}", StringComparison.Ordinal),
            code.IndexOf("new OldWriteGrant(", StringComparison.Ordinal),
            code.IndexOf("SeedHydrator.Hydrate(paths.GetCurrentDir(), paths.GetDependenciesDir(), FileOwners.OfThisComputer())", StringComparison.Ordinal),
            code.IndexOf("ChildSupervisor.Run(", StringComparison.Ordinal),
        ];
        Assert.DoesNotContain(-1, places);
        Assert.Equal(places.Order(), places);
        // Nothing before that may make a folder, or fail at it: the user has to be told.
        Assert.DoesNotContain("CreateDirectory", code[..places[1]]);
    }

    [Fact]
    public void TheLauncher_WritesNoLogBeforeTheFolderHasItsRights_AndLosesNoLine()
    {
        // Read from the source: the launcher's Main cannot be run here.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ControlMenu.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var code = string.Join('\n', File.ReadAllLines(Path.Combine(dir.FullName, "src", "ControlMenuLauncher", "Program.cs"))
            .Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith("//", StringComparison.Ordinal)));

        int[] places =
        [
            // However the start ends: a hook, a second launcher, another account's data, an error.
            code.IndexOf("LauncherLogger.Hold();\ntry\n{\nreturn Run(args, paths);\n}\nfinally\n{\nLauncherLogger.WriteHeldWithoutFolder();\n}", StringComparison.Ordinal),
            code.IndexOf("LauncherLogger.Info(", StringComparison.Ordinal),
            code.IndexOf("if (!PrepareData(paths))", StringComparison.Ordinal),
            code.IndexOf("}\nLauncherLogger.WriteHeld();\nif (OperatingSystem.IsWindows())", StringComparison.Ordinal),
            code.IndexOf("new OldWriteGrant(", StringComparison.Ordinal),
            // While the window is open, the computer can be shut down.
            code.IndexOf("LauncherLogger.WriteHeldWithoutFolder();\nMessageWindow.Show(text);", StringComparison.Ordinal),
        ];
        Assert.DoesNotContain(-1, places);
        Assert.Equal(places.Order(), places);
        // This one may make the folder, so it comes once: after the folder has its rights.
        Assert.Single(code.Split("LauncherLogger.WriteHeld()")[1..]);
    }
}
