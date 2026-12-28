using System.Text;
using System.Text.RegularExpressions;
using ControlMenu.Modules.Utilities.Services;
using ControlMenu.Services;
using Moq;

namespace ControlMenu.Tests.Modules.Utilities;

public class FileUnblockServiceTests : IDisposable
{
    private readonly Mock<ICommandExecutor> _mockExecutor = new();
    private readonly List<string> _commands = [];
    private readonly string _tempDir;

    public FileUnblockServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "ControlMenu_Test_" + Guid.NewGuid());
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    private FileUnblockService CreateService() => new(_mockExecutor.Object);

    /// <summary>
    /// Lets PowerShell answer with the given result and keeps the command it was given, whichever
    /// of the executor's two forms the service uses.
    /// </summary>
    private void PowerShellAnswers(int exitCode, string output, string error = "")
    {
        var answer = new CommandResult(exitCode, output, error, false);
        _mockExecutor.Setup(e => e.ExecuteAsync("powershell", It.IsAny<string>(), null, default))
            .Callback<string, string?, string?, CancellationToken>((_, args, _, _) => _commands.Add(args!))
            .ReturnsAsync(answer);
        _mockExecutor.Setup(e => e.ExecuteAsync("powershell", It.IsAny<IReadOnlyList<string>>(), null, default))
            .Callback<string, IReadOnlyList<string>, string?, CancellationToken>((_, args, _, _) => _commands.Add(string.Join(' ', args)))
            .ReturnsAsync(answer);
    }

    /// <summary>The path the command carries, read the way PowerShell reads it.</summary>
    private static string PathIn(string command)
    {
        var encoded = Regex.Match(command, @"FromBase64String\('([A-Za-z0-9+/=]+)'\)");
        Assert.True(encoded.Success, $"No encoded path in: {command}");
        return Encoding.UTF8.GetString(Convert.FromBase64String(encoded.Groups[1].Value));
    }

    [Fact]
    public void IsSupported_ReturnsTrue_OnWindows()
    {
        var service = CreateService();
        Assert.Equal(OperatingSystem.IsWindows(), service.IsSupported);
    }

    [Fact]
    public async Task UnblockDirectoryAsync_RunsUnblockFileCommand()
    {
        PowerShellAnswers(0, "0 0");

        var service = CreateService();
        var result = await service.UnblockDirectoryAsync(_tempDir);

        Assert.True(result.Success);
        var command = Assert.Single(_commands);
        Assert.Contains("Unblock-File", command);
        Assert.Equal(_tempDir, PathIn(command));
    }

    [Fact]
    public async Task UnblockDirectoryAsync_ReturnsFileCount()
    {
        PowerShellAnswers(0, "42 0");

        var service = CreateService();
        var result = await service.UnblockDirectoryAsync(_tempDir);

        Assert.True(result.Success);
        Assert.Equal(42, result.FileCount);
    }

    [Fact]
    public async Task UnblockDirectoryAsync_ReturnsFalse_OnError()
    {
        PowerShellAnswers(1, "", "Access denied");

        var service = CreateService();
        var result = await service.UnblockDirectoryAsync(_tempDir);

        Assert.False(result.Success);
        Assert.Equal("Access denied", result.ErrorMessage);
    }

    [Fact]
    public async Task UnblockDirectoryAsync_UsesLiteralPath_SoBracketsAreNotTreatedAsWildcards()
    {
        PowerShellAnswers(0, "0 0");

        var service = CreateService();
        await service.UnblockDirectoryAsync(_tempDir);

        var captured = Assert.Single(_commands);
        // Both the recursive enumeration and the per-file Zone.Identifier check must use
        // -LiteralPath, so a directory or file name containing [ or ] is matched literally
        // instead of being interpreted as a PowerShell wildcard character class.
        Assert.Contains("Get-ChildItem -LiteralPath", captured);
        Assert.Contains("Get-Item -LiteralPath", captured);
        Assert.DoesNotContain("Get-ChildItem '", captured);   // the old wildcard-prone bare-path form
    }

    [Fact]
    public async Task UnblockDirectoryAsync_ReturnsFalse_ForNonExistentDirectory()
    {
        var service = CreateService();
        var result = await service.UnblockDirectoryAsync(@"C:\NonExistent_" + Guid.NewGuid());

        Assert.False(result.Success);
        Assert.Contains("not found", result.ErrorMessage);
    }

    /// <summary>PowerShell ends a quoted text at any of these, not only at the straight one.</summary>
    [Theory]
    [InlineData('\'')]
    [InlineData('\u2018')]
    [InlineData('\u2019')]
    [InlineData('\u201A')]
    [InlineData('\u201B')]
    public async Task UnblockDirectoryAsync_KeepsTheFolderNameOutOfTheCommand(char quote)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_tempDir, $"Tom{quote}s Files")).FullName;
        PowerShellAnswers(0, "0 0");

        await CreateService().UnblockDirectoryAsync(folder);

        var command = Assert.Single(_commands);
        Assert.All(command, c => Assert.InRange(c, ' ', '~'));
        Assert.DoesNotContain("s Files", command);
        Assert.Equal(folder, PathIn(command));
    }

    [Fact]
    public async Task UnblockDirectoryAsync_SaysSo_WhenSomeFilesCouldNotBeUnblocked()
    {
        PowerShellAnswers(0, "2 1");

        var result = await CreateService().UnblockDirectoryAsync(_tempDir);

        Assert.False(result.Success);
        Assert.Equal(2, result.FileCount);
        Assert.Equal(1, result.FailedCount);
        Assert.Contains("2 unblocked, 1 could not be", result.ErrorMessage);
    }

    [Theory]
    [InlineData("")]
    [InlineData("42")]
    [InlineData("two 0")]
    [InlineData("2 0 0")]
    [InlineData("-2 0")]
    public async Task UnblockDirectoryAsync_IsNoSuccess_WhenTheAnswerCannotBeRead(string output)
    {
        PowerShellAnswers(0, output);

        var result = await CreateService().UnblockDirectoryAsync(_tempDir);

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    [Fact]
    public async Task UnblockDirectoryAsync_ReadsTheLastLine()
    {
        PowerShellAnswers(0, "something else\r\n3 0\r\n");

        var result = await CreateService().UnblockDirectoryAsync(_tempDir);

        Assert.True(result.Success);
        Assert.Equal(3, result.FileCount);
    }

    [Fact]
    public async Task UnblockDirectoryAsync_AlwaysGivesAReason_WhenPowerShellFails()
    {
        PowerShellAnswers(5, "", "");

        var result = await CreateService().UnblockDirectoryAsync(_tempDir);

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    /// <summary>
    /// The real script in a real PowerShell, in a folder of this test. Only what exists on Windows
    /// alone is replaced: the mark is the text in the file, "in use" refuses to lose it, and one
    /// subfolder cannot be read.
    /// </summary>
    [Theory]
    [InlineData('\u2018')]
    [InlineData('\u2019')]
    [InlineData('\u201A')]
    [InlineData('\u201B')]
    public async Task Script_CountsEachFileOnItsOwn_AndGoesOnAfterAFailure(char quote)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_tempDir, $"Tom{quote}s [new] Files")).FullName;
        var sub = Directory.CreateDirectory(Path.Combine(folder, "sub")).FullName;
        File.WriteAllText(Path.Combine(folder, "a.txt"), "marked");
        File.WriteAllText(Path.Combine(folder, "b.txt"), "in use");
        File.WriteAllText(Path.Combine(folder, "c.txt"), "clean");
        File.WriteAllText(Path.Combine(sub, "z.txt"), "marked");

        var result = await new FileUnblockService(new StandInPowerShell()).UnblockDirectoryAsync(folder);

        Assert.Equal(2, result.FileCount);
        Assert.Equal(2, result.FailedCount);   // b.txt and the unreadable subfolder
        Assert.False(result.Success);
        Assert.Equal("unblocked", File.ReadAllText(Path.Combine(folder, "a.txt")));
        Assert.Equal("in use", File.ReadAllText(Path.Combine(folder, "b.txt")));
        Assert.Equal("clean", File.ReadAllText(Path.Combine(folder, "c.txt")));
        Assert.Equal("unblocked", File.ReadAllText(Path.Combine(sub, "z.txt")));
    }

    /// <summary>
    /// Where a company's rules hold PowerShell to its restricted language, the script cannot read
    /// the name of the folder. Then it has done nothing, and that is no success with 0 files.
    /// </summary>
    [Fact]
    public async Task Script_ThatCannotReadTheFolderName_IsNoSuccess()
    {
        File.WriteAllText(Path.Combine(_tempDir, "a.txt"), "marked");
        var restricted = new StandInPowerShell("$ExecutionContext.SessionState.LanguageMode = 'ConstrainedLanguage'; ");

        var result = await new FileUnblockService(restricted).UnblockDirectoryAsync(_tempDir);

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.Equal("marked", File.ReadAllText(Path.Combine(_tempDir, "a.txt")));
    }

    /// <summary>Runs the service's own command, with something put before its script.</summary>
    private sealed class StandInPowerShell(string before = StandInPowerShell.StandIns) : ICommandExecutor
    {
        public const string StandIns = """
            function Get-ChildItem {
                [CmdletBinding()] param([string]$LiteralPath, [switch]$Recurse, [switch]$File)
                Microsoft.PowerShell.Management\Get-ChildItem -LiteralPath $LiteralPath -Recurse:$Recurse -File:$File | Sort-Object FullName
                Write-Error -Message 'no access' -TargetObject 'private'
            }
            function Get-Item {
                [CmdletBinding()] param([string]$LiteralPath, [string]$Stream)
                if ([IO.File]::ReadAllText($LiteralPath) -ne 'clean') { 'mark' } else { Write-Error 'no such stream' }
            }
            function Unblock-File {
                [CmdletBinding()] param([string]$LiteralPath)
                if ([IO.File]::ReadAllText($LiteralPath) -eq 'in use') { Write-Error 'in use' }
                else { [IO.File]::WriteAllText($LiteralPath, 'unblocked') }
            }

            """;

        private readonly CommandExecutor _real = new();

        public Task<CommandResult> ExecuteAsync(string command, IReadOnlyList<string> argumentList,
            string? workingDirectory = null, CancellationToken cancellationToken = default)
        {
            Assert.Equal("powershell", command);
            var program = OperatingSystem.IsWindows() ? "powershell" : "pwsh";
            return _real.ExecuteAsync(program, [.. argumentList.SkipLast(1), before + argumentList[^1]],
                workingDirectory, cancellationToken);
        }

        public Task<CommandResult> ExecuteAsync(string command, string? arguments = null,
            string? workingDirectory = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The path must not be part of one command text.");

        public Task<CommandResult> ExecuteAsync(CommandDefinition definition,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
