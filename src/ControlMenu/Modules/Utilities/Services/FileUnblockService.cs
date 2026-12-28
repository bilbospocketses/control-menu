using System.Globalization;
using System.Text;
using ControlMenu.Services;

namespace ControlMenu.Modules.Utilities.Services;

public class FileUnblockService : IFileUnblockService
{
    // Each file on its own, so that one that is read-only or in use does not end the run. A
    // subfolder that cannot be read counts as failed too, once. The last line is two numbers:
    // unblocked and failed.
    //
    // -LiteralPath everywhere keeps '[' and ']' in names from being read as wildcards. The script
    // has no double quotes: it is one argument of the command line.
    //
    // trap ends the run where a statement fails as a whole, such as the reading of the folder's name
    // under a company's rules. Without it the script would go on with no folder and count 0 and 0.
    private const string Script =
        "trap { exit 1 }; " +
        "$folder = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{path}')); " +
        "$unblocked = 0; $failed = 0; $unread = @(); " +
        "$files = @(Get-ChildItem -LiteralPath $folder -Recurse -File -ErrorAction SilentlyContinue -ErrorVariable unread); " +
        "$failed += @($unread | ForEach-Object { [string]$_.TargetObject } | Sort-Object -Unique).Count; " +
        "foreach ($file in $files) { " +
        "try { " +
        "if (Get-Item -LiteralPath $file.FullName -Stream Zone.Identifier -ErrorAction SilentlyContinue) { " +
        "Unblock-File -LiteralPath $file.FullName -ErrorAction Stop; $unblocked++ } " +
        "} catch { $failed++ } }; " +
        "'{0} {1}' -f $unblocked, $failed";

    private readonly ICommandExecutor _executor;

    public FileUnblockService(ICommandExecutor executor)
    {
        _executor = executor;
    }

    public bool IsSupported => OperatingSystem.IsWindows();

    public async Task<UnblockResult> UnblockDirectoryAsync(string directoryPath, CancellationToken ct = default)
    {
        if (!Directory.Exists(directoryPath))
            return new UnblockResult(false, ErrorMessage: $"Directory not found: {directoryPath}");

        // PowerShell takes four typographic quotation marks for the straight one, so no quoting
        // makes a name safe inside the script. It goes over as Base64: letters, digits, + / =.
        var encodedPath = Convert.ToBase64String(Encoding.UTF8.GetBytes(directoryPath));

        // -NoProfile: a profile that prints something would mix with the numbers.
        var result = await _executor.ExecuteAsync("powershell",
            ["-NoProfile", "-NonInteractive", "-Command", Script.Replace("{path}", encodedPath)],
            null, ct);

        if (result.ExitCode != 0)
        {
            var error = result.StandardError.Trim();
            return new UnblockResult(false, ErrorMessage: error.Length > 0
                ? error
                : $"PowerShell ended with code {result.ExitCode} and gave no reason.");
        }

        if (!TryReadCounts(result.StandardOutput, out var unblocked, out var failed))
            return new UnblockResult(false,
                ErrorMessage: "PowerShell gave no readable result, so it is not known which files were unblocked.");

        return failed == 0
            ? new UnblockResult(true, unblocked)
            : new UnblockResult(false, unblocked,
                $"{unblocked} unblocked, {failed} could not be (read-only, in use or no access).", failed);
    }

    private static bool TryReadCounts(string output, out int unblocked, out int failed)
    {
        unblocked = failed = 0;
        var lastLine = output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        return lastLine?.Split(' ') is [var first, var second]
            && int.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out unblocked)
            && int.TryParse(second, NumberStyles.None, CultureInfo.InvariantCulture, out failed);
    }
}
