<#
.SYNOPSIS
    Installs (or removes) the Quill extension into every SQL Server Management Studio found on this machine.

.DESCRIPTION
    Copies the built extension folder (artifacts\ssms\Quill, produced by building src\Quill.Ssms) into
    <SSMS IDE folder>\Extensions\Quill for each SSMS it finds:

        SSMS 17        C:\Program Files (x86)\Microsoft SQL Server\140\Tools\Binn\ManagementStudio
        SSMS 18-20     C:\Program Files (x86)\Microsoft SQL Server Management Studio NN\Common7\IDE
        SSMS 21+       found with vswhere (and C:\Program Files\Microsoft SQL Server Management Studio NN\<channel>\Common7\IDE)

    SSMS 17-20 get the old-style manifest (extension.vsixmanifest, isolated shell "ssms"); SSMS 21 and later get
    the separate VS 2022 SDK build from artifacts\ssms21\Quill (src\Quill.Ssms21), manifest included. Afterwards it touches
    Extensions\extensions.configurationchanged so SSMS rebuilds its package/menu/MEF configuration on the next start,
    and clears the current user's MEF cache for that SSMS version.

    Must run elevated (the SSMS folders are under Program Files) and with SSMS closed.

    For a point-and-click install, use artifacts\Quill-Setup.exe instead (built by src\Quill.Setup); this
    script is for scripting and for installing a build straight from artifacts\ssms\Quill.

.PARAMETER Version
    Only install into these SSMS major versions, e.g. -Version 19 or -Version 17,21. Default: every SSMS found.

.PARAMETER Uninstall
    Remove Extensions\Quill instead of installing.

.PARAMETER Source
    The built extension folder. Default: artifacts\ssms\Quill in the repository this script lives in.

.PARAMETER List
    Only list the SSMS installations found (no admin rights needed) and exit.

.PARAMETER RunSetup
    After copying, run "Ssms.exe /setup" for each target (waits up to two minutes). Normally not needed: touching
    extensions.configurationchanged is enough. Use it if the Quill menu does not appear after a restart.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File src\Quill.Ssms\install.ps1
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File src\Quill.Ssms\install.ps1 -Version 19
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File src\Quill.Ssms\install.ps1 -Uninstall
#>
[CmdletBinding()]
param(
    [string[]] $Version,
    [switch] $Uninstall,
    [string] $Source,
    [switch] $RunSetup,
    [switch] $List
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

# "-Version 17,19" arrives as one string when the script is run with powershell -File.
$Versions = @($Version | ForEach-Object { $_ -split '[,;\s]+' } | Where-Object { $_ } | ForEach-Object { [int] $_ })

$ExtensionFolderName = 'Quill'
$NewManifestName = 'ssms21.vsixmanifest.xml'
$FirstNewShellVersion = 21

function Write-Step([string] $text) { Write-Host "  $text" }

# ---------------------------------------------------------------- discovery

$targets = New-Object System.Collections.ArrayList

function Add-Target([int] $major, [string] $ide, [string] $how) {
    if (-not $ide -or -not (Test-Path (Join-Path $ide 'Ssms.exe'))) { return }
    $ide = (Resolve-Path $ide).Path.TrimEnd('\')
    foreach ($t in $targets) { if ($t.Ide -eq $ide) { return } }
    [void] $targets.Add([pscustomobject] @{ Major = $major; Ide = $ide; How = $how })
}

# SSMS 17 (VS 2015 isolated shell, 32-bit)
$pf86 = ${env:ProgramFiles(x86)}
if (-not $pf86) { $pf86 = $env:ProgramFiles }
Add-Target 17 (Join-Path $pf86 'Microsoft SQL Server\140\Tools\Binn\ManagementStudio') 'fixed path'

# SSMS 18, 19, 20 (VS 2017 isolated shell, 32-bit)
foreach ($n in 18..20) {
    Add-Target $n (Join-Path $pf86 "Microsoft SQL Server Management Studio $n\Common7\IDE") 'fixed path'
}

# SSMS 21 and later (VS 2022+ shell, 64-bit) register with the Visual Studio installer.
$vswhere = Join-Path $pf86 'Microsoft Visual Studio\Installer\vswhere.exe'
if (Test-Path $vswhere) {
    try {
        $json = & $vswhere -products * -prerelease -all -format json 2>$null | Out-String
        $instances = @()
        if ($json.Trim()) { $instances = @(ConvertFrom-Json $json) }
        foreach ($i in $instances) {
            # Read properties defensively: incomplete instances (-all) can lack some of them, and strict mode throws.
            $prop = @{}
            foreach ($p in $i.PSObject.Properties) { $prop[$p.Name] = [string] $p.Value }
            $isSsms = ($prop['productId'] -like '*Ssms*') -or ($prop['productPath'] -like '*\Ssms.exe') -or ($prop['displayName'] -like '*Management Studio*')
            if (-not $isSsms) { continue }
            $major = 0
            [void] [int]::TryParse(([string] $prop['installationVersion'] -split '\.')[0], [ref] $major)
            $ide = if ($prop['productPath']) { Split-Path $prop['productPath'] -Parent } elseif ($prop['installationPath']) { Join-Path $prop['installationPath'] 'Common7\IDE' } else { $null }
            Add-Target $major $ide "vswhere ($($prop['displayName']))"
        }
    } catch {
        Write-Host "  (vswhere failed: $($_.Exception.Message); falling back to fixed paths)"
    }
}
foreach ($root in Get-ChildItem -Path $env:ProgramFiles -Directory -Filter 'Microsoft SQL Server Management Studio *' -ErrorAction SilentlyContinue) {
    $major = 0
    if (-not [int]::TryParse(($root.Name -replace '^Microsoft SQL Server Management Studio\s+', ''), [ref] $major)) { continue }
    if ($major -lt $FirstNewShellVersion) { continue }
    foreach ($channel in Get-ChildItem -Path $root.FullName -Directory -ErrorAction SilentlyContinue) {
        Add-Target $major (Join-Path $channel.FullName 'Common7\IDE') 'fixed path'
    }
}

if ($Versions.Count -gt 0) {
    $selected = @($targets | Where-Object { $Versions -contains $_.Major })
} else {
    $selected = @($targets)
}

Write-Host ''
if ($targets.Count -eq 0) {
    Write-Host 'Quill: no SQL Server Management Studio installation found.' -ForegroundColor Yellow
    exit 1
}
Write-Host 'Quill: SSMS installations found:'
foreach ($t in $targets) { Write-Host ("  SSMS {0,-3} {1}  [{2}]" -f $t.Major, $t.Ide, $t.How) }
if ($selected.Count -eq 0) {
    Write-Host "Quill: none of them match -Version $($Versions -join ',')." -ForegroundColor Yellow
    exit 1
}

if ($List) { exit 0 }

# ---------------------------------------------------------------- checks

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host 'Quill: this script must run as Administrator.' -ForegroundColor Red
    Write-Host 'SSMS extensions live under C:\Program Files, which needs elevation to write. Open PowerShell with'
    Write-Host '"Run as administrator" and run:'
    $argText = @(foreach ($k in $PSBoundParameters.Keys) {
        $v = $PSBoundParameters[$k]
        if ($v -is [switch]) { "-$k" } elseif ($v -is [array]) { "-$k $($v -join ',')" } else { "-$k `"$v`"" }
    }) -join ' '
    Write-Host "    powershell -ExecutionPolicy Bypass -File `"$PSCommandPath`" $argText"
    exit 1
}

$running = @(Get-Process -Name 'Ssms' -ErrorAction SilentlyContinue)
if ($running.Count -gt 0) {
    Write-Host "Quill: SSMS is running (pid $(($running | ForEach-Object Id) -join ', ')). Close every SSMS window and run this again." -ForegroundColor Red
    Write-Host 'SSMS locks the extension DLLs while it runs and only picks up extension changes at startup.'
    exit 1
}

if (-not $Uninstall) {
    if (-not $Source) { $Source = Join-Path $PSScriptRoot '..\..\artifacts\ssms\Quill' }
    if (-not (Test-Path (Join-Path $Source 'Quill.Ssms.dll'))) {
        Write-Host "Quill: no build found at $Source" -ForegroundColor Red
        Write-Host 'Build it first (from the repository root, in a Developer prompt or with the full path to MSBuild.exe):'
        Write-Host '    MSBuild.exe src\Quill.Ssms\Quill.Ssms.csproj -restore -p:Configuration=Release'
        exit 1
    }
    $Source = (Resolve-Path $Source).Path
}

# ---------------------------------------------------------------- helpers

function Touch-ConfigurationChanged([string] $extensions) {
    $marker = Join-Path $extensions 'extensions.configurationchanged'
    if (Test-Path $marker) { (Get-Item $marker).LastWriteTime = Get-Date }
    else { New-Item -ItemType File -Path $marker -Force | Out-Null }
    Write-Step "touched $marker"
}

# The MEF part catalog is cached per user; SSMS normally notices new extensions on its own, but a stale cache is the
# most common reason a new editor extension does nothing, and deleting it is harmless (SSMS rebuilds it).
function Clear-MefCache([int] $major) {
    $roots = @(
        (Join-Path $env:LOCALAPPDATA 'Microsoft\SQL Server Management Studio'),
        (Join-Path $env:LOCALAPPDATA 'Microsoft\SSMS')
    )
    foreach ($root in $roots) {
        if (-not (Test-Path $root)) { continue }
        # SSMS 17 keeps its per-user data under its shell version (14.0), later versions under their own (19.0_IsoShell).
        $folder = if ($major -eq 17) { '14.0' } else { "$major.0*" }
        foreach ($dir in Get-ChildItem -Path $root -Directory -Filter $folder -ErrorAction SilentlyContinue) {
            $cache = Join-Path $dir.FullName 'ComponentModelCache'
            if (Test-Path $cache) {
                try {
                    Remove-Item -Recurse -Force $cache
                    Write-Step "cleared MEF cache $cache"
                } catch {
                    Write-Step "could not clear $cache ($($_.Exception.Message))"
                }
            }
        }
    }
}

function Invoke-Setup($target) {
    $exe = Join-Path $target.Ide 'Ssms.exe'
    Write-Step "running `"$exe`" /setup (up to 2 minutes)..."
    $p = Start-Process -FilePath $exe -ArgumentList '/setup' -PassThru
    if ($p.WaitForExit(120000)) { Write-Step "/setup finished (exit code $($p.ExitCode))" }
    else { Write-Step '/setup is still running; leaving it to finish on its own' }
}

# ---------------------------------------------------------------- install / uninstall

$changed = 0
foreach ($t in $selected) {
    Write-Host ''
    $extensions = Join-Path $t.Ide 'Extensions'
    $dest = Join-Path $extensions $ExtensionFolderName

    if ($Uninstall) {
        Write-Host "SSMS $($t.Major): uninstalling from $dest"
        if (Test-Path $dest) {
            Remove-Item -Recurse -Force $dest
            Write-Step 'removed the Quill folder'
            Touch-ConfigurationChanged $extensions
            Clear-MefCache $t.Major
            $changed++
        } else {
            Write-Step 'not installed here; nothing to do'
        }
        continue
    }

    $newShell = $t.Major -ge $FirstNewShellVersion
    Write-Host "SSMS $($t.Major): installing into $dest"
    if (-not (Test-Path $extensions)) { New-Item -ItemType Directory -Path $extensions | Out-Null }
    if (Test-Path $dest) {
        Remove-Item -Recurse -Force $dest
        Write-Step 'removed the previous Quill folder'
    }
    New-Item -ItemType Directory -Path $dest | Out-Null

    # SSMS 21+ need the build against the VS 2022 SDK (src\Quill.Ssms21, laid out in artifacts\ssms21\Quill,
    # manifest included): the SSMS 17-20 build references interop assemblies those shells do not redirect.
    $from = $Source
    $manifestFrom = Join-Path $Source 'extension.vsixmanifest'
    if ($newShell) {
        $from = Join-Path (Split-Path (Split-Path $Source -Parent) -Parent) 'ssms21\Quill'
        if (-not (Test-Path (Join-Path $from 'Quill.Ssms.dll'))) {
            Write-Host "Quill: no SSMS 21+ build found at $from (build src\Quill.Ssms21)" -ForegroundColor Red
            continue
        }
        $manifestFrom = Join-Path $from 'extension.vsixmanifest'
    }
    foreach ($file in Get-ChildItem -Path $from -File) {
        if ($file.Name -eq $NewManifestName -or $file.Name -eq 'extension.vsixmanifest') { continue }
        Copy-Item -Path $file.FullName -Destination $dest
        Write-Step "copied $($file.Name)"
    }
    Copy-Item -Path $manifestFrom -Destination (Join-Path $dest 'extension.vsixmanifest')
    Write-Step "copied the $(if ($newShell) { 'SSMS 21+ build and manifest' } else { 'SSMS 17-20 isolated shell manifest' })"

    Touch-ConfigurationChanged $extensions
    Clear-MefCache $t.Major
    if ($RunSetup) { Invoke-Setup $t }
    $changed++
}

Write-Host ''
if ($Uninstall) {
    Write-Host "Quill: removed from $changed SSMS installation(s). Your settings in $env:APPDATA\Quill were left alone."
} else {
    Write-Host "Quill: installed into $changed SSMS installation(s). Start SSMS and look for the Quill menu next to Tools."
    Write-Host "Log file: $env:APPDATA\Quill\logs\ssms.log"
    Write-Host 'If the menu is missing after a restart, run this script again with -RunSetup.'
}
