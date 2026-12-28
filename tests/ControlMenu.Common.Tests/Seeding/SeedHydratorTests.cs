using ControlMenu.Common.Seeding;
using ControlMenu.Common.Tests.Access;
using Xunit;

namespace ControlMenu.Common.Tests.Seeding;

public class SeedHydratorTests : IDisposable
{
    private readonly string _root;
    private readonly string _currentDir;
    private readonly string _seedDir;
    private readonly string _dataRoot;
    private readonly string _depsDir;
    private readonly StandInOwners _owners = new();

    public SeedHydratorTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "cm-seed-test-" + Guid.NewGuid().ToString("N"));
        _currentDir = Path.Combine(_root, "install", "current");
        _seedDir = Path.Combine(_currentDir, "seed", "dependencies");
        _dataRoot = Path.Combine(_root, "data");
        _depsDir = Path.Combine(_dataRoot, "dependencies");
        Directory.CreateDirectory(_seedDir);
        Directory.CreateDirectory(_dataRoot);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private void Seed(string leaf, string relPath, string content)
    {
        var path = Path.Combine(_seedDir, leaf, relPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    [Fact]
    public void Hydrate_FreshDataRoot_CopiesAllSeedDirs()
    {
        Seed("platform-tools", "adb.exe", "ADB-BINARY");
        Seed("platform-tools", "AdbWinApi.dll", "DLL");
        Seed("go2rtc", "go2rtc.exe", "GO2RTC");

        var result = SeedHydrator.Hydrate(_currentDir, _depsDir, _owners);

        Assert.Equal(2, result.Copied);
        Assert.Equal(0, result.Skipped);
        Assert.Equal("ADB-BINARY", File.ReadAllText(Path.Combine(_depsDir, "platform-tools", "adb.exe")));
        Assert.Equal("DLL", File.ReadAllText(Path.Combine(_depsDir, "platform-tools", "AdbWinApi.dll")));
        Assert.Equal("GO2RTC", File.ReadAllText(Path.Combine(_depsDir, "go2rtc", "go2rtc.exe")));
    }

    [Fact]
    public void Hydrate_ExistingDataRootEntry_LeavesItAlone()
    {
        Seed("platform-tools", "adb.exe", "SEED-VERSION");
        // User-updated entry already in dataRoot — must not be overwritten.
        var userDir = Path.Combine(_depsDir, "platform-tools");
        Directory.CreateDirectory(userDir);
        File.WriteAllText(Path.Combine(userDir, "adb.exe"), "USER-VERSION");

        var result = SeedHydrator.Hydrate(_currentDir, _depsDir, _owners);

        Assert.Equal(0, result.Copied);
        Assert.Equal(1, result.Skipped);
        Assert.Equal("USER-VERSION", File.ReadAllText(Path.Combine(_depsDir, "platform-tools", "adb.exe")));
    }

    [Fact]
    public void Hydrate_NoSeedDir_NoOps()
    {
        // Dev mode: no seed/ inside current/. Should silently no-op.
        Directory.Delete(_seedDir, recursive: true);
        Directory.Delete(Path.Combine(_currentDir, "seed"), recursive: true);

        var result = SeedHydrator.Hydrate(_currentDir, _depsDir, _owners);

        Assert.Equal(0, result.Copied);
        Assert.Equal(0, result.Skipped);
    }

    [Fact]
    public void Hydrate_PartialOverlap_OnlyMissingLeavesCopied()
    {
        Seed("platform-tools", "adb.exe", "SEED-ADB");
        Seed("go2rtc", "go2rtc.exe", "SEED-GO2RTC");
        // Only platform-tools is already present
        Directory.CreateDirectory(Path.Combine(_depsDir, "platform-tools"));
        File.WriteAllText(Path.Combine(_depsDir, "platform-tools", "adb.exe"), "USER-ADB");

        var result = SeedHydrator.Hydrate(_currentDir, _depsDir, _owners);

        Assert.Equal(1, result.Copied);    // go2rtc
        Assert.Equal(1, result.Skipped);   // platform-tools
        Assert.Equal("USER-ADB", File.ReadAllText(Path.Combine(_depsDir, "platform-tools", "adb.exe")));
        Assert.Equal("SEED-GO2RTC", File.ReadAllText(Path.Combine(_depsDir, "go2rtc", "go2rtc.exe")));
    }

    [Fact]
    public void Hydrate_NestedDirectoriesInSeed_AreCopiedRecursively()
    {
        Seed("fake-tool", "fake-tool.exe", "EXE");
        Seed("fake-tool", "lib/sub/data.bin", "NESTED");

        SeedHydrator.Hydrate(_currentDir, _depsDir, _owners);

        Assert.True(File.Exists(Path.Combine(_depsDir, "fake-tool", "lib", "sub", "data.bin")));
        Assert.Equal("NESTED", File.ReadAllText(Path.Combine(_depsDir, "fake-tool", "lib", "sub", "data.bin")));
    }

    // A tool of the kind we bundle, its own program (tool.exe) not last by name.
    private static readonly string[] ToolFiles = ["a.xml", "lib.dll", "tool.exe", "other.exe", "sub/more.dll", "z.xml"];

    private void SeedTool()
    {
        foreach (var name in ToolFiles) Seed("tool", name, "bundled " + name);
    }

    private string InTool(string name) => Path.Combine(_depsDir, "tool", name);

    private void Put(string name, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(InTool(name))!);
        File.WriteAllText(InTool(name), content);
    }

    private Dictionary<string, string> FilesInTool() =>
        Directory.GetFiles(Path.Combine(_depsDir, "tool"), "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(Path.Combine(_depsDir, "tool"), f).Replace('\\', '/'), File.ReadAllText);

    private static Dictionary<string, string> WholeTool => ToolFiles.ToDictionary(n => n, n => "bundled " + n);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Hydrate_CompletesATool_WhoseCopyingWasCutOffAfterAnyFile(int files)
    {
        // What an earlier version left when it was ended while it copied.
        SeedTool();
        Directory.CreateDirectory(Path.Combine(_depsDir, "tool"));
        foreach (var name in ToolFiles[..files]) Put(name, "bundled " + name);

        SeedHydrator.Hydrate(_currentDir, _depsDir, _owners);

        Assert.Equal(WholeTool, FilesInTool());
    }

    [Theory]
    [InlineData()]
    [InlineData("a.xml", "lib.dll", "other.exe")] // left of an older version, without its own program
    [InlineData("lib.dll", "sub/more.dll")]
    public void Hydrate_CompletesATool_WhenItIsItselfCutOffAtAnyFile(params string[] olderFiles)
    {
        SeedTool();
        for (var placed = 0; placed <= ToolFiles.Length; placed++)
        {
            if (Directory.Exists(_depsDir)) Directory.Delete(_depsDir, recursive: true);
            foreach (var name in olderFiles) Put(name, "older " + name);
            // As ToolFileExchange leaves it: the first ones are in place, the others lie there as .cm-new.
            var files = SeedHydrator.FilesInOrder(Path.Combine(_seedDir, "tool"));
            for (var i = 0; i < files.Count; i++)
                Put(files[i].Name + (i < placed ? "" : ".cm-new"), File.ReadAllText(files[i].Source));

            SeedHydrator.Hydrate(_currentDir, _depsDir, _owners);

            Assert.True(WholeTool.OrderBy(f => f.Key).SequenceEqual(FilesInTool().OrderBy(f => f.Key)), $"cut off after {placed} files");
        }
    }

    [Fact]
    public void FilesInOrder_PutsTheToolsOwnProgramLast_AndTheOtherProgramsBeforeIt()
    {
        SeedTool();

        var names = SeedHydrator.FilesInOrder(Path.Combine(_seedDir, "tool")).Select(f => f.Name.Replace('\\', '/')).ToList();

        Assert.Equal(["a.xml", "z.xml"], names[..2].Order());
        Assert.Equal(["lib.dll", "sub/more.dll"], names[2..4].Order());
        Assert.Equal(["other.exe", "tool.exe"], names[4..]);
    }

    [Fact]
    public void Hydrate_LeavesAnUpdatedToolAlone_WhoseFilesHaveOtherNamesOrAreFewer()
    {
        SeedTool();
        Put("tool.exe", "newer");
        Put("lib.dll", "newer");
        Put("lib-2.dll", "newer"); // no other.exe and no sub/more.dll any more

        var result = SeedHydrator.Hydrate(_currentDir, _depsDir, _owners);

        Assert.Equal((0, 1), (result.Copied, result.Skipped));
        Assert.Equal(new() { ["tool.exe"] = "newer", ["lib.dll"] = "newer", ["lib-2.dll"] = "newer" }, FilesInTool());
    }

    [Theory]
    [InlineData("tool.exe", "bundled to")]
    [InlineData("tool.exe", "bundled \0\0\0\0\0\0\0\0")] // full length, the rest never written
    [InlineData("tool.exe", "bundled \0\0")]
    [InlineData("tool.exe", "")]
    [InlineData("lib.dll", "bundled li")]
    [InlineData("lib.dll", "bund\0\0\0\0\0\0\0\0\0\0\0")]
    [InlineData("z.xml", "b")]
    [InlineData("z.xml", "")]
    [InlineData("sub/more.dll", "")]
    public void Hydrate_CompletesATool_WhoseCopyingWasCutOffInsideAFile(string name, string content)
    {
        SeedTool();
        foreach (var file in ToolFiles) Put(file, file == name ? content : "bundled " + file);

        var result = SeedHydrator.Hydrate(_currentDir, _depsDir, _owners);

        Assert.Equal(1, result.Copied);
        Assert.Equal(WholeTool, FilesInTool());
    }

    [Theory]
    [InlineData("newer")]
    [InlineData("bundled 2.0.exe")]           // begins like ours
    [InlineData("bundled tool.ex2")]          // as long as ours
    [InlineData("bundled tool.exe and more")] // ours is the beginning of it
    public void Hydrate_LeavesANewerProgramAlone_WhateverTheOtherFilesAre(string newer)
    {
        SeedTool();
        Put("tool.exe", newer);
        Put("lib.dll", "bundled li");
        Put("z.xml", "");

        var result = SeedHydrator.Hydrate(_currentDir, _depsDir, _owners);

        Assert.Equal((0, 1), (result.Copied, result.Skipped));
        Assert.Equal(new() { ["tool.exe"] = newer, ["lib.dll"] = "bundled li", ["z.xml"] = "" }, FilesInTool());
    }

    [Theory]
    [InlineData("bundled other.exe", 0)]
    [InlineData("bundled o", 1)] // cut: only this one is copied again
    public void Hydrate_LeavesFilesOfTheUserAlone_BesideOurProgram(string otherExe, int copied)
    {
        SeedTool();
        foreach (var name in ToolFiles) Put(name, "bundled " + name);
        Put("a.xml", "my own settings");
        Put("lib.dll", "newer");
        Put("other.exe", otherExe);

        var result = SeedHydrator.Hydrate(_currentDir, _depsDir, _owners);

        Assert.Equal(copied, result.Copied);
        Assert.Equal(new Dictionary<string, string>(WholeTool) { ["a.xml"] = "my own settings", ["lib.dll"] = "newer" }, FilesInTool());
    }

    [Theory]
    [InlineData(20_000, 20_000, false)] // whole: ends in zeros, as ours does
    [InlineData(20_000, 15_000, true)]
    [InlineData(12_000, 12_000, true)]
    [InlineData(9_000, 20_000, true)]
    [InlineData(5_000, 20_000, true)]
    [InlineData(0, 20_000, true)]
    public void Hydrate_SeesACut_AlsoInALargeFileThatItselfEndsInZeros(int written, int length, bool cut)
    {
        // Ours: 12,000 bytes, then 8,000 zeros.
        var ours = new byte[20_000];
        for (var i = 0; i < 12_000; i++) ours[i] = (byte)(i % 251 + 1);
        Seed("tool", "tool.exe", "");
        File.WriteAllBytes(Path.Combine(_seedDir, "tool", "tool.exe"), ours);
        var theirs = new byte[length];
        ours.AsSpan(0, Math.Min(written, length)).CopyTo(theirs);
        Put("tool.exe", "");
        File.WriteAllBytes(InTool("tool.exe"), theirs);

        var result = SeedHydrator.Hydrate(_currentDir, _depsDir, _owners);

        Assert.Equal(cut ? 1 : 0, result.Copied);
        Assert.Equal(ours, File.ReadAllBytes(InTool("tool.exe")));
    }

    [Fact]
    public void Hydrate_PutsAHalfToolBackAsItWas_WhenOneFileCannotGetItsName_AndTriesAgainAtTheNextStart()
    {
        SeedTool();
        Seed("other-tool", "other-tool.exe", "OTHER");
        Put("lib.dll", "older");
        Directory.CreateDirectory(InTool("tool.exe")); // the last file cannot be renamed to this

        var result = SeedHydrator.Hydrate(_currentDir, _depsDir, _owners); // an exception here would be a failed start

        Assert.StartsWith("tool: ", Assert.Single(result.Problems));
        Assert.Equal(new() { ["lib.dll"] = "older" }, FilesInTool());
        Assert.True(File.Exists(Path.Combine(_depsDir, "other-tool", "other-tool.exe")));

        Directory.Delete(InTool("tool.exe"));
        Assert.Empty(SeedHydrator.Hydrate(_currentDir, _depsDir, _owners).Problems);
        Assert.Equal(WholeTool, FilesInTool());
    }

    [Fact]
    public void Hydrate_FillsAToolWithoutItsOwnProgram_FromTheBundleOnly_AndKeepsOtherFiles()
    {
        SeedTool();
        Put("lib.dll", "another version");
        Put("mine.txt", "mine");

        SeedHydrator.Hydrate(_currentDir, _depsDir, _owners);

        Assert.Equal(new Dictionary<string, string>(WholeTool) { ["mine.txt"] = "mine" }, FilesInTool());
    }

    [Fact]
    public void Hydrate_LeavesAnUpdatedToolAlone_ThatHasAllProgramsButNotEveryOtherFile()
    {
        SeedTool();
        foreach (var name in ToolFiles[1..5]) Put(name, "newer " + name);

        var result = SeedHydrator.Hydrate(_currentDir, _depsDir, _owners);

        Assert.Equal((0, 1), (result.Copied, result.Skipped));
        Assert.Equal(ToolFiles[1..5].ToDictionary(n => n, n => "newer " + n), FilesInTool());
    }

    [Fact]
    public void Hydrate_CopiesTheOtherTools_WhenOneCannotBeCopied_AndTriesThatOneAgain()
    {
        SeedTool();
        Seed("a-first", "first.exe", "FIRST");
        Seed("z-last", "last.exe", "LAST");
        var closed = Path.Combine(_seedDir, "tool", "tool.exe");
        FileStream? inUse = null;
        if (OperatingSystem.IsWindows()) inUse = new FileStream(closed, FileMode.Open, FileAccess.Read, FileShare.None);
        else File.SetUnixFileMode(closed, UnixFileMode.None);

        using (inUse)
            Assert.StartsWith("tool: ", Assert.Single(SeedHydrator.Hydrate(_currentDir, _depsDir, _owners).Problems));
        Assert.False(Directory.Exists(Path.Combine(_depsDir, "tool"))); // as it was
        Assert.True(File.Exists(Path.Combine(_depsDir, "a-first", "first.exe")));
        Assert.True(File.Exists(Path.Combine(_depsDir, "z-last", "last.exe")));

        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        SeedHydrator.Hydrate(_currentDir, _depsDir, _owners);
        Assert.Equal(WholeTool, FilesInTool());
    }

    [Fact]
    public void Hydrate_PrunesRetiredScrcpyLeaf_FromDataRoot()
    {
        // An existing install hydrated scrcpy/ before it was retired. Hydrate must
        // delete it on launch so the ~40MB is reclaimed.
        var scrcpyDir = Path.Combine(_depsDir, "scrcpy");
        Directory.CreateDirectory(Path.Combine(scrcpyDir, "lib"));
        File.WriteAllText(Path.Combine(scrcpyDir, "scrcpy.exe"), "OLD");
        File.WriteAllText(Path.Combine(scrcpyDir, "lib", "SDL2.dll"), "OLD");

        var result = SeedHydrator.Hydrate(_currentDir, _depsDir, _owners);

        Assert.Equal(1, result.Pruned);
        Assert.False(Directory.Exists(scrcpyDir));
    }

    [Fact]
    public void Hydrate_AToolWithAFileOfAnotherAccount_IsLeftAsItIs_AndTheOthersAreCopied()
    {
        Seed("go2rtc", "go2rtc.exe", "NEW");
        Seed("platform-tools", "adb.exe", "ADB");
        var foreign = Path.Combine(_depsDir, "go2rtc", "version.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(foreign)!);
        File.WriteAllText(foreign, "FOREIGN");
        _owners.Foreign.Add(foreign);

        var result = SeedHydrator.Hydrate(_currentDir, _depsDir, _owners);

        Assert.Equal([foreign], Directory.GetFiles(Path.Combine(_depsDir, "go2rtc")));
        Assert.Equal("FOREIGN", File.ReadAllText(foreign));
        Assert.Equal("ADB", File.ReadAllText(Path.Combine(_depsDir, "platform-tools", "adb.exe")));
        Assert.Contains(foreign, Assert.Single(result.Problems));
        Assert.Equal(1, result.Copied);
    }

    [Fact]
    public void Hydrate_AForeignDependenciesFolder_GetsNothing()
    {
        Seed("platform-tools", "adb.exe", "ADB");
        Directory.CreateDirectory(_depsDir);
        _owners.Foreign.Add(_depsDir);

        var result = SeedHydrator.Hydrate(_currentDir, _depsDir, _owners);

        Assert.Empty(Directory.GetFileSystemEntries(_depsDir));
        Assert.Equal(0, result.Copied);
    }

    [Fact]
    public void Hydrate_ARetiredToolWithAFileOfAnotherAccount_IsNotPruned()
    {
        var foreign = Path.Combine(_depsDir, "scrcpy", "SDL2.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(foreign)!);
        File.WriteAllText(foreign, "FOREIGN");
        _owners.Foreign.Add(foreign);

        var result = SeedHydrator.Hydrate(_currentDir, _depsDir, _owners);

        Assert.Equal(0, result.Pruned);
        Assert.True(File.Exists(foreign));
    }

    [Fact]
    public void Hydrate_NoRetiredLeaf_PrunesNothing()
    {
        Seed("platform-tools", "adb.exe", "ADB");

        var result = SeedHydrator.Hydrate(_currentDir, _depsDir, _owners);

        Assert.Equal(0, result.Pruned);
    }
}
