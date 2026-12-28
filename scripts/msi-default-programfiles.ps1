# Makes C:\Program Files\ControlMenu the default folder of the MSI that `vpk pack` made.
# Called by .github/workflows/release.yml and scripts/local-pack.ps1 right after the pack, before anything
# signs, attests or uploads the MSI. Then called again with -Check.
#
# Usage: pwsh -NoProfile -File scripts/msi-default-programfiles.ps1 <MSI> [-Check]     (Windows only)
#
# The pages of the installer set that folder too, but a quiet install (/qn) does not show them. vpk 1.2.0 then
# leaves it at what the MSI's Directory table says: "Control Menu" in the root of a drive. So this changes
# the table. VELOPACK_INSTALLDIR=<folder> still wins over it. No page of our installer asks for a folder.
# ApplicationFolderName, which the pages use, is the packId: keep $folder equal to it.
#
# The change is looked at before it is written: an MSI that did not take it is an error, never a release.
# -Check changes nothing and looks at the file itself. It is a call of its own, because Windows Installer
# keeps an MSI open in the process that wrote it.

# So that a mistyped -Check is an error and not a call that changes the MSI.
[CmdletBinding()]
param([string]$Msi, [switch]$Check)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$folder = 'ControlMenu'
# The short name (8 characters at most), then the real one.
$name = "$($folder.ToUpperInvariant().Substring(0, 8))|$folder"
$database = $null

# The first row's texts joined by '>', or '' if there is no such row.
function Read-Row([string]$sql, [int]$columns) {
    $view = $database.OpenView($sql)
    [void]$view.Execute()
    $row = $view.Fetch()
    $texts = if ($null -ne $row) { foreach ($column in 1..$columns) { $row.StringData($column) } }
    [void]$view.Close()
    $texts -join '>'
}

function Invoke-Sql([string]$sql) {
    $view = $database.OpenView($sql)
    [void]$view.Execute()
    [void]$view.Close()
}

function Read-ProgramFiles { Read-Row "SELECT Directory_Parent FROM Directory WHERE Directory='ProgramFiles64Folder'" 1 }

function Assert-Folder {
    $parent = Read-ProgramFiles
    if ($parent -ne 'TARGETDIR') { throw "ProgramFiles64Folder is in '$parent'." }
    $now = Read-Row "SELECT Directory_Parent, DefaultDir FROM Directory WHERE Directory='INSTALLFOLDER'" 2
    if ($now -ne "ProgramFiles64Folder>$name") { throw "INSTALLFOLDER is '$now'." }
}

try {
    if (-not $Msi) { throw 'Name the MSI.' }
    $file = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Msi)
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "$file is not there." }

    try {
        $installer = New-Object -ComObject WindowsInstaller.Installer
        if ($Check) {
            $database = $installer.OpenDatabase($file, 0)   # 0: only read
            Assert-Folder
        }
        else {
            # 1: changes are seen at once here, and written to the file only by Commit.
            $database = $installer.OpenDatabase($file, 1)

            # Windows knows this name and puts the real folder in its place. The row must not be a
            # TEMPORARY one: it would be gone after Commit, and the install would end with error 2705.
            if ((Read-ProgramFiles) -eq '') {
                Invoke-Sql "INSERT INTO Directory (Directory, Directory_Parent, DefaultDir) VALUES ('ProgramFiles64Folder', 'TARGETDIR', '.')"
            }
            Invoke-Sql "UPDATE Directory SET Directory_Parent='ProgramFiles64Folder', DefaultDir='$name' WHERE Directory='INSTALLFOLDER'"

            Assert-Folder
            [void]$database.Commit()
        }
    }
    catch { throw "$file has not got its default folder: $($_.Exception.Message)" }

    Write-Output $(if ($Check) { "$file installs to C:\Program Files\$folder by default" } else { "$file is changed" })
}
catch {
    [Console]::Error.WriteLine("msi-default-programfiles: $($_.Exception.Message)")
    exit 1
}
finally {
    if ($null -ne $database) { [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($database) }
}
