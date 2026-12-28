namespace ControlMenu.Tests.Scripts;

/// <summary>
/// The real script on a made-up MSI: a database with only the table that says where the files go. Each
/// step runs in its own pwsh, because Windows Installer keeps an MSI open in the process that used it.
/// </summary>
public sealed partial class MsiFolderTests
{
    // As vpk 1.2.0 packs it.
    private static readonly string[] AsPacked =
    [
        "INSTALLFOLDER>TARGETDIR>vc5kxvrv|Control Menu",
        "PACKAGES_DIR>INSTALLFOLDER>packages",
        "TARGETDIR>>SourceDir",
    ];

    private static readonly string[] AsReleased =
    [
        "INSTALLFOLDER>ProgramFiles64Folder>CONTROLM|ControlMenu",
        "PACKAGES_DIR>INSTALLFOLDER>packages",
        "ProgramFiles64Folder>TARGETDIR>.",
        "TARGETDIR>>SourceDir",
    ];

    [Fact]
    public void AnMsiAsVpkPacksIt_GetsTheProgramFolder_AndNothingElseChanges()
    {
        MakeMsi(AsPacked);

        AssertPatched();

        Assert.Equal(AsReleased, Rows());
    }

    [Fact]
    public void AnMsiThatHasItAlready_StaysAsItIs()
    {
        MakeMsi(AsPacked);
        AssertPatched();

        AssertPatched();

        Assert.Equal(AsReleased, Rows());
    }

    [Fact]
    public void AnMsiWithoutTheFolder_IsRefused_AndLeftAsItIs()
    {
        // As if a later vpk gave the folder another name.
        string[] rows = ["APPFOLDER>TARGETDIR>vc5kxvrv|Control Menu", "TARGETDIR>>SourceDir"];
        MakeMsi(rows);

        var (exitCode, output, error) = RunScript(Msi);

        Assert.Equal("", output);
        Assert.Contains($"{Msi} has not got its default folder", error);
        Assert.Contains("INSTALLFOLDER is ''", error);
        Assert.Equal(1, exitCode);
        Assert.Equal(rows, Rows());
    }

    [Fact]
    public void TheCheck_RefusesAnMsiAsVpkPacksIt_AndChangesNothing()
    {
        MakeMsi(AsPacked);

        var (exitCode, output, error) = RunScript(Msi, "-Check");

        Assert.Equal("", output);
        Assert.Contains($"{Msi} has not got its default folder", error);
        Assert.Equal(1, exitCode);
        Assert.Equal(AsPacked, Rows());
    }

    [Theory]
    [InlineData()]
    [InlineData("-Check")]
    public void AFileThatIsNoMsi_IsRefused_AndLeftAsItIs(params string[] more)
    {
        File.WriteAllText(Msi, "not an installer at all");

        var (exitCode, output, error) = RunScript([Msi, .. more]);

        Assert.Equal("", output);
        Assert.Contains($"{Msi} has not got its default folder", error);
        Assert.Contains("OpenDatabase", error); // the file itself was refused, not something before it
        Assert.Equal(1, exitCode);
        Assert.Equal("not an installer at all", File.ReadAllText(Msi));
    }

    private void AssertPatched()
    {
        AssertSays($"{Msi} is changed", RunScript(Msi));
        AssertSays($@"{Msi} installs to C:\Program Files\ControlMenu by default", RunScript(Msi, "-Check"));
    }

    private static void AssertSays(string text, (int ExitCode, string Output, string Error) run)
    {
        Assert.Equal("", run.Error);
        Assert.Equal(text, run.Output.TrimEnd());
        Assert.Equal(0, run.ExitCode);
    }

    private void MakeMsi(string[] rows)
    {
        // 3: a new file, written at Commit.
        var inserts = rows.Select(row => row.Split('>'))
            .Select(row => $"Do-Sql \"INSERT INTO Directory (Directory, Directory_Parent, DefaultDir) VALUES ('{row[0]}', '{row[1]}', '{row[2]}')\"");
        Installer(
            "3",
            "Do-Sql 'CREATE TABLE Directory (Directory CHAR(72) NOT NULL, Directory_Parent CHAR(72), DefaultDir CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY Directory)'; "
            + string.Join("; ", inserts) + "; $db.Commit()");
    }

    /// <summary>The table, sorted, each row as in the texts above.</summary>
    private string[] Rows() =>
        Installer(
            "0",
            "$view = $db.OpenView('SELECT Directory, Directory_Parent, DefaultDir FROM Directory'); $view.Execute(); "
            + "while ($null -ne ($row = $view.Fetch())) { \"$($row.StringData(1))>$($row.StringData(2))>$($row.StringData(3))\" }")
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Order(StringComparer.Ordinal).ToArray();

    private string Installer(string mode, string commands)
    {
        var (exitCode, output, error) = Pwsh(
            [
                "-NoProfile", "-NonInteractive", "-Command",
                "$ErrorActionPreference = 'Stop'; "
                + "function Do-Sql([string]$sql) { $view = $db.OpenView($sql); $view.Execute(); $view.Close() }; "
                + $"$db = (New-Object -ComObject WindowsInstaller.Installer).OpenDatabase('{Msi.Replace("'", "''")}', {mode}); "
                + commands,
            ]);
        Assert.Equal("", error);
        Assert.Equal(0, exitCode);
        return output;
    }
}
