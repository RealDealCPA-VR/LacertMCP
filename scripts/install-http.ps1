<#
.SYNOPSIS
  Installs the Lacerte MCP on the Lacerte PC as an always-on tailnet service
  with its control page (http://<this PC's Tailscale IP>:8767/).

.DESCRIPTION
  Run from an unzipped release folder (the one containing server\ and cli\),
  in PowerShell *as Administrator*, signed in as the Windows user who uses Lacerte:

      powershell -ExecutionPolicy Bypass -File .\install-http.ps1

  What it does (all reversible with -Uninstall):
    1. Copies server\, cli\ and dumper\ to %LOCALAPPDATA%\LacertMCP, merging in the
       writable-field map entries and the field dictionary already built on this PC
       (same rules as `lacerte-mcp update`).
    2. Adds the URL reservation http://+:8767/ for this user (so the server can
       listen on the Tailscale address without running as admin).
    3. Adds a firewall rule: TCP 8767 inbound from the tailnet (100.64.0.0/10) only.
    4. Adds a hidden Startup-folder launcher that runs the server in live mode
       (LACERTE_LIVE=1, --http) at logon and restarts it if it stops. It must run
       in YOUR session: the Lacerte SDK and Intuit sign-in need the desktop.
    5. Starts it now (without elevation, the way Windows starts it at logon) and
       checks http://localhost:8767/healthz.

  Afterwards, in a normal (not Administrator) PowerShell, `lacerte-mcp setup` signs in
  to Lacerte, tells the server to connect and waits until it reports Ready.

  Options (remembered in %LOCALAPPDATA%\LacertMCP\install.json; a re-run without
  them keeps the previous values):
    -DataRoot \\fileserver\Lacerte   where the {YY}Tax\{Module}Data folders live. Not given: the saved
                                      one, without asking (a note says when Lacerte's own settings name
                                      another); on a first install, the folder Lacerte's settings name
                                      (asked when it can't be told). A mapped drive (B:\...) is stored as
                                      its network path (\\server\share\...), with LACERTE_ALLOW_UNC=1.
                                      Lacerte keeping return types in different places: give each
                                      root, separated by ';' (-DataRoot "\\fileserver\Lacerte;C:\Lacerte").
                                      The server only opens clients under these folders. Later changes:
                                      `lacerte-mcp data-root --from-lacerte` (no Administrator needed).
    -Port 8767                        listening port
    -DefaultTaxYear 2025              tax year the server signs in to Lacerte for (written to the launcher as
                                      LACERTE_DEFAULT_TAX_YEAR). Not given: the newest Lacerte year installed
                                      under the data root, looked up again on every run of this installer.
                                      -DefaultTaxYear 0 goes back to that after a year was given.
    -Simulation                       run with built-in sample data instead of live Lacerte
                                      (-Simulation:$false switches a simulation install back to live)
    -LiveDetailWrites                 let agents write detail rows (income, deduction, K-1 amounts) to
                                      real returns. Turn on only after the REGRESSION_CHECKLIST
                                      "FP-2 live items" pass on this PC (-LiveDetailWrites:$false turns it off)
    -AllowSdkCreate                   let agents create real clients through the Lacerte SDK (writes
                                      LACERTE_ALLOW_SDK_CREATE=1). Off by default: on TY2025 SDK-created clients
                                      did not show in Lacerte. Only for an operator-run test on this PC;
                                      -AllowSdkCreate:$false turns it off again
    -RequireApproval                  agents can't write to returns directly; data reaches a return only
                                      through a proposal a person approved (control page Proposals tab or
                                      `lacerte-mcp proposal approve`). -RequireApproval:$false turns it off
    -DictionaryDir D:\LacerteDictionary
                                      keep the field dictionary in this folder instead of in the install (your
                                      user profile). What is recorded is moved there, and updates add the release's
                                      entries to it. Either way the files are encrypted for your Windows account.
                                      -DictionaryDir default moves it back. Later changes:
                                      `lacerte-mcp dictionary location --set <folder>` (no Administrator needed).
    -AllowDowngrade                   install this folder's release even when a NEWER version is installed
                                      (refused without it: an old unzipped release would undo the updates)
    -Uninstall                        remove everything this script added

  To change a setting later (for example -LiveDetailWrites:$false), run the installer of
  the INSTALLED version by its full path: unzip that version's LacertMCP-v<version>.zip to
  a new folder and run  & "<that folder>\install-http.ps1" -LiveDetailWrites:$false
#>
[CmdletBinding()]
param(
    [string]$DataRoot = '',
    [int]$Port = 8767,
    [int]$DefaultTaxYear = 0,
    [switch]$Simulation,
    [switch]$LiveDetailWrites,
    [switch]$AllowSdkCreate,
    [switch]$RequireApproval,
    [string]$DictionaryDir = '',
    [switch]$AllowDowngrade,
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'
$installDir = Join-Path $env:LOCALAPPDATA 'LacertMCP'
$settingsPath = Join-Path $installDir 'install.json'
$startup = [Environment]::GetFolderPath('Startup')
$launcher = Join-Path $startup 'LacertMCP.vbs'
$ruleName = 'Lacerte MCP (tailnet only)'
$taskName = 'LacertMCP auto-update'
$account = "$env:USERDOMAIN\$env:USERNAME"

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# Runs a console tool without $ErrorActionPreference='Stop' turning its stderr into
# a terminating error; returns @{ Code; Output }.
function Invoke-Native([string]$exe, [string[]]$arguments) {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $out = & $exe @arguments 2>&1 | Out-String
        return @{ Code = $LASTEXITCODE; Output = $out.Trim() }
    } catch {
        return @{ Code = -1; Output = $_.Exception.Message }
    } finally {
        $ErrorActionPreference = $prev
    }
}

function Get-LauncherProcesses {
    # The full launcher path, not just the file name (another LacertMCP.vbs elsewhere is not ours).
    Get-CimInstance Win32_Process -Filter "Name='wscript.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -and $_.CommandLine.IndexOf($launcher, [StringComparison]::OrdinalIgnoreCase) -ge 0 }
}

function Write-StopNote([string]$reason) {
    # Round 7: a killed server can't say why it stopped; its next start reads this note
    # (stop-request.json in its data folder) into the activity log. Best effort.
    try {
        $dataDir = if ($env:LACERTE_HTTP_DATA_DIR) { $env:LACERTE_HTTP_DATA_DIR } else { Join-Path $env:APPDATA 'lacerte-mcp' }
        if (-not (Test-Path -LiteralPath $dataDir)) { New-Item -ItemType Directory -Path $dataDir -Force | Out-Null }
        $note = [ordered]@{ reason = $reason; atUtc = (Get-Date).ToUniversalTime().ToString('o'); by = "install-http.ps1 (pid $PID)" }
        [System.IO.File]::WriteAllText((Join-Path $dataDir 'stop-request.json'), ($note | ConvertTo-Json -Compress), (New-Object System.Text.UTF8Encoding($false)))
    } catch { }
}

function Stop-LacertMcp {
    $ids = @()
    Write-StopNote 'install-http.ps1 (installing or reinstalling the server)'
    foreach ($w in @(Get-LauncherProcesses)) {
        Stop-Process -Id $w.ProcessId -Force -ErrorAction SilentlyContinue
        $ids += $w.ProcessId
    }
    $serverDir = (Join-Path $installDir 'server') + '\'
    foreach ($p in @(Get-Process -Name 'LacertMCP.Server' -ErrorAction SilentlyContinue)) {
        if ($p.Path -and $p.Path.StartsWith($serverDir, [StringComparison]::OrdinalIgnoreCase)) {
            Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
            $ids += $p.Id
        }
    }
    # Killed processes release their file locks only once they have exited.
    if ($ids.Count -gt 0) { Wait-Process -Id $ids -Timeout 15 -ErrorAction SilentlyContinue }
}

# Remove-Item, retried: a just-stopped process (or antivirus) can hold a file for a moment.
function Remove-WithRetry([string]$path) {
    for ($i = 1; $i -le 10; $i++) {
        try {
            if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
            return
        } catch {
            if ($i -eq 10) { throw }
            Start-Sleep -Seconds 1
        }
    }
}

# Round 24 -- the field dictionary recorded on this PC (`lacerte-mcp map-diff record`) can hold
# weeks of work. It waits in the install's backups\ folder, not in %TEMP%, until it is merged
# into the release's: when an install stops half-way, the next run merges what is still there.
function Save-FieldDictionary([string]$dictDir, [string]$backupsDir) {
    if (-not (Test-Path -LiteralPath $dictDir)) { return }
    if (-not (Get-ChildItem -LiteralPath $dictDir -Filter *.json | Where-Object { $_.Length -gt 0 })) { return }
    New-Item -ItemType Directory -Force -Path $backupsDir | Out-Null
    $saveTo = Join-Path $backupsDir ('fielddictionary-unmerged-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    Copy-Item -LiteralPath $dictDir -Destination $saveTo -Recurse -Force
}

function Merge-SavedFieldDictionaries([string]$cliExe, [string]$dictDir, [string]$backupsDir) {
    # Newest first: after an interrupted run the newest is the release's own copy, and an
    # entry recorded on this PC on the same day as a shipped one is the one to keep.
    $saves = @(Get-ChildItem -Path $backupsDir -Directory -Filter 'fielddictionary-unmerged-*' -ErrorAction SilentlyContinue | Sort-Object Name -Descending)
    foreach ($save in $saves) {
        $r = Invoke-Native $cliExe @('field-access', 'merge-dictionary', '--from', $save.FullName, '--into', $dictDir)
        if ($r.Output) { $r.Output -split "`r?`n" | ForEach-Object { Write-Host "    $_" } }
        if ($r.Code -eq 0) {
            Remove-Item -LiteralPath $save.FullName -Recurse -Force
        } else {
            Write-Host "The field-dictionary merge failed; the release's dictionary is in use and your recorded entries are saved in $($save.FullName). Running this installer again retries it." -ForegroundColor Yellow
        }
    }
}

# Round 25 -- the dictionary can be kept outside the install: this release's entries are added to it
# there, and -DictionaryDir moves it. A failure leaves it where it was, and the install goes on.
function Set-DictionaryFolder([string]$cliExe, [string]$newFolder, [bool]$hasFolder) {
    $steps = @()
    if ($hasFolder) { $steps += ,@('dictionary', 'merge-release') }
    if ($newFolder -eq 'default') { $steps += ,@('dictionary', 'location', '--default', '--no-restart') }
    elseif ($newFolder) { $steps += ,@('dictionary', 'location', '--set', $newFolder, '--no-restart') }
    foreach ($step in $steps) {
        $r = Invoke-Native $cliExe $step
        if ($r.Output) { $r.Output -split "`r?`n" | ForEach-Object { Write-Host "    $_" } }
        if ($r.Code -ne 0) { Write-Host "The field dictionary's folder was not changed; see the message above, and run 'lacerte-mcp dictionary status'." -ForegroundColor Yellow }
    }
}

# Before -Uninstall deletes the install: every copy of the recorded dictionary goes to $saveTo.
function Backup-FieldDictionary([string]$dictDir, [string]$backupsDir, [string]$saveTo) {
    $copies = @()
    if ((Test-Path -LiteralPath $dictDir) -and (Get-ChildItem -LiteralPath $dictDir -Filter *.json)) { $copies += @{ From = $dictDir; To = $saveTo } }
    foreach ($save in @(Get-ChildItem -Path $backupsDir -Directory -Filter 'fielddictionary-unmerged-*' -ErrorAction SilentlyContinue)) {
        $copies += @{ From = $save.FullName; To = ($saveTo + '-' + $save.Name) }
    }
    foreach ($c in $copies) {
        New-Item -ItemType Directory -Force -Path (Split-Path $c.To) | Out-Null
        Copy-Item -LiteralPath $c.From -Destination $c.To -Recurse -Force
        Write-Host "==> Saved the field dictionary recorded on this PC to $($c.To)"
        Write-Host '    Encrypted files among them can only be read by this Windows account on this PC.'
        Write-Host "    After installing again, bring it back with: & `"$installDir\cli\lacerte-mcp.exe`" field-access merge-dictionary --from `"$($c.To)`" --into `"$dictDir`""
    }
}

if (-not (Test-Admin)) {
    Write-Host 'Please run this in PowerShell opened with "Run as administrator".' -ForegroundColor Red
    exit 1
}

# Settings from the previous install: a re-run without -DataRoot / -Port / -Simulation keeps them.
$saved = $null
if (Test-Path $settingsPath) {
    try { $saved = Get-Content -Raw -LiteralPath $settingsPath | ConvertFrom-Json } catch { $saved = $null }
}
# No install.json yet (installed by an older installer): take the settings from
# the existing launcher's env lines instead, so a re-run doesn't silently switch
# a D:\ or \\server data root back to C:\Lacerte.
if (-not $saved -and (Test-Path $launcher)) {
    try {
        $vbsText = Get-Content -Raw -LiteralPath $launcher
        $fromVbs = @{}
        foreach ($m in [regex]::Matches($vbsText, 'env\("(LACERTE_[A-Z_]+)"\)\s*=\s*"([^"]*)"')) {
            $fromVbs[$m.Groups[1].Value] = $m.Groups[2].Value
        }
        $saved = [pscustomobject]@{
            dataRoot   = $fromVbs['LACERTE_DATA_ROOT']
            port       = if ($fromVbs['LACERTE_HTTP_PORT']) { [int]$fromVbs['LACERTE_HTTP_PORT'] } else { $null }
            simulation = ($fromVbs['LACERTE_SIMULATION'] -eq '1')
            liveDetailWrites = ($fromVbs['LACERTE_LIVE_DETAIL_WRITES'] -eq '1')
            allowSdkCreate = ($fromVbs['LACERTE_ALLOW_SDK_CREATE'] -eq '1')
            requireApproval = ($fromVbs['LACERTE_REQUIRE_APPROVAL'] -eq '1')
            # Only a person can have put a year in a launcher written by an older installer.
            defaultTaxYear = if ($fromVbs['LACERTE_DEFAULT_TAX_YEAR'] -match '^\d{4}$') { [int]$fromVbs['LACERTE_DEFAULT_TAX_YEAR'] } else { $null }
            defaultTaxYearPinned = ($fromVbs['LACERTE_DEFAULT_TAX_YEAR'] -match '^\d{4}$')
        }
    } catch { $saved = $null }
}
$oldPort = if ($saved -and $saved.port) { [int]$saved.port } else { $null }
if (-not $PSBoundParameters.ContainsKey('Port') -and $oldPort) { $Port = $oldPort }
if (-not $PSBoundParameters.ContainsKey('DataRoot') -and $saved -and $saved.dataRoot) { $DataRoot = [string]$saved.dataRoot }
$useSimulation = if ($PSBoundParameters.ContainsKey('Simulation')) { [bool]$Simulation } elseif ($saved) { [bool]$saved.simulation } else { $false }
$useRequireApproval = if ($PSBoundParameters.ContainsKey('RequireApproval')) { [bool]$RequireApproval } elseif ($saved -and $saved.requireApproval) { [bool]$saved.requireApproval } else { $false }
$useDetailWrites = if ($PSBoundParameters.ContainsKey('LiveDetailWrites')) { [bool]$LiveDetailWrites } elseif ($saved -and $saved.liveDetailWrites) { [bool]$saved.liveDetailWrites } else { $false }
$useSdkCreate = if ($PSBoundParameters.ContainsKey('AllowSdkCreate')) { [bool]$AllowSdkCreate } elseif ($saved -and $saved.allowSdkCreate) { [bool]$saved.allowSdkCreate } else { $false }
$dataRootGiven = $PSBoundParameters.ContainsKey('DataRoot') -and $DataRoot
$dataRootSaved = [bool]($saved -and $saved.dataRoot)
if (-not $DataRoot) { $DataRoot = 'C:\Lacerte' }
# The sign-in tax year. A year someone chose (-DefaultTaxYear, now or on an earlier
# run) is kept; otherwise it is looked up after the copy, below.
$maxTaxYear = (Get-Date).ToUniversalTime().Year + 1
$taxYear = $null
$taxYearPinned = $false
if ($PSBoundParameters.ContainsKey('DefaultTaxYear')) {
    if ($DefaultTaxYear -ne 0) {
        if ($DefaultTaxYear -lt 2018 -or $DefaultTaxYear -gt $maxTaxYear) {
            Write-Host "-DefaultTaxYear must be a year from 2018 to $maxTaxYear (or 0 for the newest installed Lacerte year)." -ForegroundColor Red
            exit 1
        }
        $taxYear = $DefaultTaxYear
        $taxYearPinned = $true
    }
} elseif ($saved -and $saved.defaultTaxYearPinned -and $saved.defaultTaxYear) {
    $y = [int]$saved.defaultTaxYear
    if ($y -ge 2018 -and $y -le $maxTaxYear) { $taxYear = $y; $taxYearPinned = $true }
}
if ($Uninstall) {
    Write-Host '==> Stopping the Lacerte MCP'
    Stop-LacertMcp
    if (Test-Path $launcher) { Remove-Item $launcher -Force }
    $r = Invoke-Native 'schtasks.exe' @('/Delete', '/F', '/TN', $taskName)
    if ($r.Code -eq 0) { Write-Host "==> Removed the `"$taskName`" scheduled task" }
    foreach ($p in (@($Port, $oldPort) | Where-Object { $_ } | Select-Object -Unique)) {
        Invoke-Native 'netsh.exe' @('http', 'delete', 'urlacl', "url=http://+:$p/") | Out-Null
    }
    Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    $mapDir = Join-Path $installDir 'server\Schema\FieldAccessMap\base'
    if (Get-ChildItem $mapDir -Filter *.json -ErrorAction SilentlyContinue) {
        $mapBackup = Join-Path $env:APPDATA ("lacerte-mcp\fieldmap-backup-" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
        New-Item -ItemType Directory -Force -Path $mapBackup | Out-Null
        Copy-Item -Path (Join-Path $mapDir '*.json') -Destination $mapBackup -Force
        Write-Host "==> Saved the writable-field map to $mapBackup"
    }
    Backup-FieldDictionary (Join-Path $installDir 'server\Schema\FieldDictionary') (Join-Path $installDir 'backups') `
        (Join-Path $env:APPDATA ('lacerte-mcp\fielddictionary-backup-' + (Get-Date -Format 'yyyyMMdd-HHmmss')))
    if ($saved -and $saved.dictionaryDir) {
        Write-Host "==> Your field dictionary stays in $($saved.dictionaryDir). After installing again, add -DictionaryDir `"$($saved.dictionaryDir)`" to use it."
    }
    Remove-WithRetry $installDir
    Write-Host 'Removed. Your device-access list and activity history are kept in %APPDATA%\lacerte-mcp.' -ForegroundColor Green
    exit 0
}

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcServer = Join-Path $here 'server'
$srcCli = Join-Path $here 'cli'
if (-not (Test-Path (Join-Path $srcServer 'LacertMCP.Server.exe'))) {
    Write-Host "Couldn't find server\LacertMCP.Server.exe next to this script. Run it from the unzipped release folder." -ForegroundColor Red
    exit 1
}
# Run from the install itself, "copy server\ to the install" would first delete the
# very files it is about to copy.
$hereFull = [IO.Path]::GetFullPath($here).TrimEnd('\')
$installFull = [IO.Path]::GetFullPath($installDir).TrimEnd('\')
if ([string]::Equals($hereFull, $installFull, [StringComparison]::OrdinalIgnoreCase)) {
    Write-Host "This is the installed copy ($installDir); the installer must run from the unzipped release folder." -ForegroundColor Red
    Write-Host "Download LacertMCP-v<version>.zip from GitHub, unzip it elsewhere and run its install-http.ps1 -- or just run:" -ForegroundColor Red
    Write-Host "  & '$installDir\cli\lacerte-mcp.exe' update" -ForegroundColor Red
    exit 1
}

# Round 12 -- an older unzipped release (say the one first installed from) would put
# its old version back over the one `lacerte-mcp update` brought in.
function Get-LacertMcpVersion([string]$exe) {
    try {
        $pv = (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion
        if (-not $pv) { return $null }
        return [version](($pv -split '[+ -]')[0])
    } catch { return $null }
}
$installedExe = Join-Path $installDir 'server\LacertMCP.Server.exe'
if ((Test-Path -LiteralPath $installedExe) -and -not $AllowDowngrade) {
    $haveVersion = Get-LacertMcpVersion $installedExe
    $thisVersion = Get-LacertMcpVersion (Join-Path $srcServer 'LacertMCP.Server.exe')
    if ($haveVersion -and $thisVersion -and $thisVersion -lt $haveVersion) {
        Write-Host "This folder holds v$thisVersion, but v$haveVersion is installed: running it would put the older version back. Nothing was changed." -ForegroundColor Red
        Write-Host "Run the v$haveVersion installer instead: unzip LacertMCP-v$haveVersion.zip (GitHub releases) to a new folder and run" -ForegroundColor Red
        Write-Host "  & '<that folder>\install-http.ps1' <options>" -ForegroundColor Red
        Write-Host "Or add -AllowDowngrade to go back to v$thisVersion on purpose." -ForegroundColor Red
        exit 1
    }
}

Write-Host '==> Stopping any running copy'
Stop-LacertMcp

Write-Host "==> Copying to $installDir"
New-Item -ItemType Directory -Force -Path $installDir | Out-Null
# Set this PC's writable-field map aside; it is merged into the release's below.
$mapDir = Join-Path $installDir 'server\Schema\FieldAccessMap\base'
$mapKeep = $null
if ((Test-Path $mapDir) -and (Get-ChildItem $mapDir -Filter *.json)) {
    $mapKeep = Join-Path $env:TEMP ("LacertMCP-fieldmap-" + [guid]::NewGuid().ToString('N'))
    Copy-Item -Path $mapDir -Destination $mapKeep -Recurse -Force
}
# Same for field-dictionary entries recorded on this PC with `lacerte-mcp map-diff record`.
$dictDir = Join-Path $installDir 'server\Schema\FieldDictionary'
$backupsDir = Join-Path $installDir 'backups'
Save-FieldDictionary $dictDir $backupsDir
foreach ($part in 'server', 'cli', 'dumper') {
    if (-not (Test-Path (Join-Path $here $part))) { continue }
    $dest = Join-Path $installDir $part
    Remove-WithRetry $dest
    Copy-Item -Path (Join-Path $here $part) -Destination $dest -Recurse -Force
}
# A fresh copy supersedes any update that was interrupted mid-swap; leaving its
# marker would make the next `lacerte-mcp update` restore that old backup over it.
$pendingMarker = Join-Path $installDir '.update-pending'
if (Test-Path -LiteralPath $pendingMarker) { Remove-WithRetry $pendingMarker }

$cliExe = Join-Path $installDir 'cli\lacerte-mcp.exe'
if ($mapKeep) {
    Write-Host '==> Merging your existing writable-field map into the release''s'
    # One rule, in one place: the same per-entry merge `lacerte-mcp update` uses
    # (curated fixes from the release arrive; entries built on this PC are kept).
    $r = Invoke-Native $cliExe @('field-access', 'merge', '--from', $mapKeep, '--into', $mapDir)
    if ($r.Output) { $r.Output -split "`r?`n" | ForEach-Object { Write-Host "    $_" } }
    if ($r.Code -eq 0) {
        Remove-Item $mapKeep -Recurse -Force
    } else {
        $saveTo = Join-Path $installDir ("backups\fieldmap-" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
        New-Item -ItemType Directory -Force -Path (Split-Path $saveTo) | Out-Null
        Move-Item -LiteralPath $mapKeep -Destination $saveTo
        Write-Host "The field-map merge failed; the release's map is in use and your previous one is saved in $saveTo" -ForegroundColor Yellow
    }
}
Merge-SavedFieldDictionaries $cliExe $dictDir $backupsDir

if (-not $useSimulation) {
    # Where Lacerte itself keeps its data, read from Lacerte's own settings on this PC
    # (the MCP never writes them). Round 5: the first real-data PC kept its data on a
    # file server (a mapped drive), and C:\Lacerte held a stale local copy. Round 6:
    # each return type can be in its own place, so this may print several roots
    # separated by ';' (e.g. the server for Individual, C:\Lacerte for the rest).
    $r = Invoke-Native $cliExe @('data-root', '--lacerte-root')
    $lines = @(if ($r.Output) { $r.Output -split "`r?`n" | Where-Object { $_.Trim() } })
    $lacerteRoot = if ($r.Code -eq 0 -and $lines.Count -gt 0) { $lines[-1].Trim() } else { $null }
    $sameRoot = { param($a, $b) [string]::Equals(([string]$a).TrimEnd('\'), ([string]$b).TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase) }
    if ($lacerteRoot) {
        if ($dataRootGiven) {
            $givenUnc = (Invoke-Native $cliExe @('data-root', '--to-unc', $DataRoot)).Output
            if (-not (& $sameRoot $givenUnc $lacerteRoot)) {
                Write-Host "NOTE: Lacerte's own settings keep its data under $lacerteRoot, not $DataRoot (-DataRoot). Using -DataRoot as given." -ForegroundColor Yellow
            }
        } elseif (-not $dataRootSaved) {
            Write-Host "==> Data root: $lacerteRoot (where Lacerte's settings keep its data)"
            $DataRoot = $lacerteRoot
        } elseif (-not (& $sameRoot $DataRoot $lacerteRoot)) {
            # Round 13: a re-run keeps the saved data root without asking (the office
            # PC added -DataRoot to every re-run to get past this question).
            Write-Host "NOTE: keeping this install's data root $DataRoot (saved in install.json)." -ForegroundColor Yellow
            Write-Host "      Lacerte's own settings keep its data under $lacerteRoot; to use that instead, re-run with -DataRoot `"$lacerteRoot`"." -ForegroundColor Yellow
        }
    } elseif (-not $dataRootGiven -and -not $dataRootSaved) {
        Write-Host "Couldn't tell from Lacerte's settings where it keeps its data:" -ForegroundColor Yellow
        $lines | ForEach-Object { Write-Host "  $_" -ForegroundColor Yellow }
        Write-Host "In Lacerte, Settings > Options > Setup shows the Data Path (for example B:\Lacerte\25TAX\IDATA: the folder above 25TAX is the data root)."
        $answer = Read-Host "The folder that holds Lacerte's {YY}TAX folders (Enter for C:\Lacerte)"
        if ($answer -and $answer.Trim()) { $DataRoot = $answer.Trim().Trim('"') }
    }
    # A mapped drive letter belongs to one Windows sign-in and may not be connected
    # when the server starts at logon: store the network path (\\server\share\...).
    $r = Invoke-Native $cliExe @('data-root', '--to-unc', $DataRoot)
    if ($r.Code -eq 0 -and $r.Output -and -not (& $sameRoot $r.Output $DataRoot)) {
        Write-Host "==> $DataRoot is on a mapped network drive; storing the network path $($r.Output.Trim())"
        $DataRoot = $r.Output.Trim()
    }
}
# Round 6: the data root may name several folders separated by ';' (Lacerte can keep
# each return type in a different place, e.g. Individual on a file server and the
# rest on C:). Each one must open.
$dataRootParts = @($DataRoot -split ';' | ForEach-Object { $_.Trim().Trim('"') } | Where-Object { $_ })
$unreachable = @($dataRootParts | Where-Object { -not (Test-Path -LiteralPath $_) })
if ($unreachable.Count -gt 0) {
    Write-Host "WARNING: the data root $($unreachable -join ' and ') can't be opened from here, so agents won't be able to open the returns under it." -ForegroundColor Yellow
    Write-Host "         Re-run with -DataRoot <the folder that holds the {YY}TAX folders>, e.g. -DataRoot \\fileserver\Lacerte" -ForegroundColor Yellow
}

if (-not $taxYearPinned -and -not $useSimulation) {
    # One rule, in one place: the same lookup `lacerte-mcp register` / `login` and the
    # server use (a {YY}Tax folder that holds that year's OPTION{YY} or Setup{YY} folder).
    $r = Invoke-Native $cliExe @('default-year', '--installed', '--data-root', $DataRoot)
    $found = if ($r.Output) { ($r.Output -split "`r?`n" | Select-Object -First 1).Trim() } else { '' }
    if ($r.Code -eq 0 -and $found -match '^\d{4}$') { $taxYear = [int]$found }
}

if ($oldPort -and $oldPort -ne $Port) {
    Write-Host "==> Removing the old URL reservation http://+:$oldPort/"
    Invoke-Native 'netsh.exe' @('http', 'delete', 'urlacl', "url=http://+:$oldPort/") | Out-Null
}
Write-Host "==> URL reservation http://+:$Port/ for $account"
Invoke-Native 'netsh.exe' @('http', 'delete', 'urlacl', "url=http://+:$Port/") | Out-Null
$r = Invoke-Native 'netsh.exe' @('http', 'add', 'urlacl', "url=http://+:$Port/", "user=$account")
if ($r.Code -ne 0) {
    # Without it the (non-elevated) server can't listen on the tailnet address.
    Write-Host "Couldn't add the URL reservation http://+:$Port/ for $account (netsh exit $($r.Code)):" -ForegroundColor Red
    Write-Host $r.Output -ForegroundColor Red
    exit 1
}

Write-Host '==> Firewall: TCP' $Port 'from the tailnet only'
Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -DisplayName $ruleName -Direction Inbound -Protocol TCP -LocalPort $Port `
    -RemoteAddress 100.64.0.0/10 -Action Allow -Profile Any | Out-Null

Write-Host '==> Startup launcher (runs at logon, restarts on exit)'
$serverExe = Join-Path $installDir 'server\LacertMCP.Server.exe'
$envLines = @()
if ($useSimulation) { $envLines += 'env("LACERTE_SIMULATION") = "1"' } else { $envLines += 'env("LACERTE_LIVE") = "1"' }
$envLines += "env(""LACERTE_HTTP_PORT"") = ""$Port"""
# Always confine the server to the data root, so a remote agent can't point it at any local path.
$envLines += "env(""LACERTE_DATA_ROOT"") = ""$DataRoot"""
if (@($dataRootParts | Where-Object { $_.StartsWith('\\') }).Count -gt 0) { $envLines += 'env("LACERTE_ALLOW_UNC") = "1"' }
if ($useDetailWrites) { $envLines += 'env("LACERTE_LIVE_DETAIL_WRITES") = "1"' }
if ($useSdkCreate) { $envLines += 'env("LACERTE_ALLOW_SDK_CREATE") = "1"' }
if ($useRequireApproval) { $envLines += 'env("LACERTE_REQUIRE_APPROVAL") = "1"' }
# The tax year the server signs in for. `lacerte-mcp register` / `login` read the
# same year from install.json, so the console and the server ask Lacerte for one year.
if ($taxYear) { $envLines += "env(""LACERTE_DEFAULT_TAX_YEAR"") = ""$taxYear""" }
$vbs = @"
' Lacerte MCP launcher, added by install-http.ps1. Delete this file (or run
' install-http.ps1 -Uninstall) to stop it starting at logon.
Set sh = CreateObject("WScript.Shell")
Set env = sh.Environment("PROCESS")
sh.CurrentDirectory = "$installDir"
$($envLines -join "`r`n")
' Restart the server when it exits. If it keeps exiting within a minute of
' starting (5 times in a row), wait 10 minutes between tries instead of 15
' seconds, so a server that can't start doesn't restart 4 times a minute.
fastExits = 0
Do
  startedAt = Now
  sh.Run """$serverExe"" --http", 0, True
  If DateDiff("s", startedAt, Now) < 60 Then
    fastExits = fastExits + 1
  Else
    fastExits = 0
  End If
  If fastExits >= 5 Then
    WScript.Sleep 600000
  Else
    WScript.Sleep 15000
  End If
Loop
"@
# UTF-16 LE with BOM: Windows Script Host reads it, and a non-ASCII profile path
# (an accented user name, say) survives; ASCII would turn those letters into "?".
Set-Content -Path $launcher -Value $vbs -Encoding Unicode

$settings = [ordered]@{ dataRoot = $DataRoot; port = $Port; simulation = [bool]$useSimulation; liveDetailWrites = [bool]$useDetailWrites; allowSdkCreate = [bool]$useSdkCreate; requireApproval = [bool]$useRequireApproval; defaultTaxYear = $taxYear; defaultTaxYearPinned = [bool]$taxYearPinned }
# Round 25 -- the folder the operator keeps the field dictionary in. The server and lacerte-mcp read it here.
if ($saved -and $saved.dictionaryDir) { $settings.dictionaryDir = [string]$saved.dictionaryDir }
$settings | ConvertTo-Json | Set-Content -LiteralPath $settingsPath -Encoding UTF8
Set-DictionaryFolder $cliExe $DictionaryDir ([bool]($saved -and $saved.dictionaryDir))

Write-Host '==> Starting'
# Through Explorer, not Start-Process wscript.exe: from this elevated console that
# would run the launcher (and the server) elevated, and a later non-elevated
# `lacerte-mcp update` could then neither inspect nor stop it. Explorer hands the
# .vbs to the signed-in user's normal shell, exactly as the Startup folder does at logon.
Start-Process -FilePath (Join-Path $env:WINDIR 'explorer.exe') -ArgumentList "`"$launcher`""
$started = $false
for ($i = 0; $i -lt 15 -and -not $started; $i++) {
    Start-Sleep -Seconds 1
    $started = [bool](Get-LauncherProcesses)
}
if (-not $started) {
    Write-Host "Explorer didn't start $launcher (is .vbs still opened by Windows Script Host on this PC?)." -ForegroundColor Red
    Write-Host 'Sign out of Windows and back in to start it from the Startup folder, or run this in a normal (not admin) PowerShell:' -ForegroundColor Red
    Write-Host "  wscript.exe `"$launcher`"" -ForegroundColor Red
    exit 1
}

$ok = $false
for ($i = 0; $i -lt 30; $i++) {
    Start-Sleep -Seconds 1
    try {
        $h = Invoke-WebRequest -UseBasicParsing -Uri "http://localhost:$Port/healthz" -TimeoutSec 5 -ErrorAction Stop
        $ok = $true; $body = $h.Content; break
    } catch {
        if ($_.Exception.Response) { $ok = $true; $body = (New-Object IO.StreamReader($_.Exception.Response.GetResponseStream())).ReadToEnd(); break }
    }
}
if (-not $ok) {
    Write-Host "The server didn't answer on http://localhost:$Port/. To see why, run this in a normal (not admin) PowerShell as the signed-in user:" -ForegroundColor Red
    Write-Host "  & `"$cliExe`" doctor" -ForegroundColor Red
    Write-Host "Its 'Always-on server' row shows the Windows error the server recorded." -ForegroundColor Red
    exit 1
}
$checks = ($body | ConvertFrom-Json).checks
Write-Host ''
foreach ($c in $checks) {
    $color = @{ ok = 'Green'; warn = 'Yellow'; bad = 'Red' }[$c.status]
    Write-Host ("  [{0,-4}] {1}: {2}" -f $c.status, $c.name, $c.summary) -ForegroundColor $color
    if ($c.status -ne 'ok' -and $c.fix) { Write-Host ("         -> {0}" -f $c.fix) }
}
$ip = $null
$tailscale = Join-Path $env:ProgramFiles 'Tailscale\tailscale.exe'
if (Test-Path $tailscale) {
    $r = Invoke-Native $tailscale @('ip', '-4')
    if ($r.Code -eq 0 -and $r.Output) { $ip = ($r.Output -split "`r?`n" | Select-Object -First 1).Trim() }
}
if (-not $ip) { $ip = "<this PC's Tailscale IP>" }
Write-Host ''
Write-Host "Data root: $DataRoot   (the server only opens Lacerte clients under it; 'lacerte-mcp data-root' compares it with Lacerte's settings)"
if ($taxYear -and $taxYearPinned) {
    Write-Host "Sign-in tax year: $taxYear   (set with -DefaultTaxYear; -DefaultTaxYear 0 goes back to the newest installed Lacerte year)"
} elseif ($taxYear) {
    Write-Host "Sign-in tax year: $taxYear   (the newest Lacerte year installed under the data root; re-run this installer after installing a newer Lacerte, or pass -DefaultTaxYear)"
} elseif (-not $useSimulation) {
    Write-Host "Sign-in tax year: not set. No installed Lacerte year was found under $DataRoot, so the server tries last calendar year, then this one. Re-run with -DefaultTaxYear <yyyy> to choose." -ForegroundColor Yellow
}
if ($useDetailWrites) {
    Write-Host 'Detail-row writes: ON (only for Series/Code in the verified field dictionary; re-run with -LiveDetailWrites:$false to turn off)'
} else {
    Write-Host 'Detail-row writes: off (re-run with -LiveDetailWrites after the REGRESSION_CHECKLIST "FP-2 live items" pass)'
}
if ($useSdkCreate) {
    Write-Host 'SDK client creates: ON (for an operator-run test only; re-run with -AllowSdkCreate:$false to turn off)' -ForegroundColor Yellow
}
if ($useRequireApproval) {
    Write-Host 'Approval required: ON (agents write to returns only through approved proposals)'
} else {
    Write-Host 'Approval required: off (re-run with -RequireApproval so agents can only write through approved proposals)'
}
Write-Host ''
Write-Host 'Field writes: only a few built-in fields are writable (none for Corporate, S-Corp or Fiduciary).'
Write-Host 'To allow another field, confirm in Lacerte that it is an input field, then:'
Write-Host "  & '$cliExe' field-access set --module I --table 1 --field <field> --access ReadWrite"
Write-Host '  (the automatic field-map builder is not available yet; re-running this installer or'
Write-Host '   `lacerte-mcp update` keeps the fields you add)'
Write-Host ''
Write-Host 'To update later (no admin needed; keeps your field map):'
Write-Host "  & '$cliExe' update                    # now"
Write-Host "  & '$cliExe' update --schedule daily   # automatically, every night at 03:00"
Write-Host ''
Write-Host 'To sign in to Lacerte and check that everything is ready (normal, not admin, PowerShell):'
Write-Host "  & '$cliExe' setup"
Write-Host ''
Write-Host "Control page:  http://localhost:$Port/   (from other tailnet devices: http://$ip`:$Port/)" -ForegroundColor Green
Write-Host "Agents connect to: http://$ip`:$Port/mcp   (give each device access on the Access tab first)" -ForegroundColor Green
