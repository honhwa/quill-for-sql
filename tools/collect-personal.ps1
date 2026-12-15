<#
  Collects the personal extras that Quill Setup offers under "Also set up", into -Out (artifacts\personal).
  The Quill.Setup Release build runs this, so the installer carries this machine's current setup and
  nothing personal is committed to git:

    vsvim\VsVim-<version>.vsix   VsVim for SSMS 21+ (Apache 2.0), pinned and hash-checked, cached in -Cache
    vimrc\<name>                 the rc file VsVim loads from %USERPROFILE% (first of its search list)
    quill\profiles\*.json        Quill formatting profiles (not Default) from %APPDATA%\Quill\profiles, and
    quill\active-profile.txt     the active one when it is among them
    quill\snippets.json          Quill snippets from %APPDATA%\Quill (work SQL may be in them: personal build only)
    ssms\settings.json           the newest SSMS 21+ settings.json (theme, fonts and colors, other options)
    fonts\*.ttf, fonts\fonts.txt per-user fonts named in that settings.json; fonts.txt maps each file to its
                                 registry name ("Name (TrueType)<TAB>file")
    about.txt                    where and when this was collected

  Anything missing is skipped with a message; Setup then just does not offer it.
#>
param(
    [Parameter(Mandatory = $true)] [string] $Out,
    [Parameter(Mandatory = $true)] [string] $Cache
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function Say([string] $text) { Write-Host "collect-personal: $text" }

if (Test-Path -LiteralPath $Out) { Remove-Item -LiteralPath $Out -Recurse -Force }
New-Item -ItemType Directory -Path $Out | Out-Null
$about = @("Collected from $env:COMPUTERNAME on $(Get-Date -Format 'yyyy-MM-dd HH:mm')")

# ---------------------------------------------------------------- VsVim

$vsvimVersion = '2.11.163'
$vsvimHash = 'E5E3A860ED2DE9793B3B22DDAB5B931340B04D9DC54432632F1E2C26CDA4EE0C'
$vsvimUrl = "https://marketplace.visualstudio.com/_apis/public/gallery/publishers/JaredParMSFT/vsextensions/VsVim2022Preview/$vsvimVersion/vspackage"
$vsvimName = "VsVim-$vsvimVersion.vsix"
$cached = Join-Path $Cache $vsvimName

function HashOf([string] $path) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }

try {
    if (-not (Test-Path -LiteralPath $cached)) {
        New-Item -ItemType Directory -Path $Cache -Force | Out-Null
        $seed = "C:\Temp\vsvim\$vsvimName"
        $tmp = Join-Path $Cache ($vsvimName + '.download')
        if ((Test-Path -LiteralPath $seed) -and (HashOf $seed) -eq $vsvimHash) {
            Copy-Item -LiteralPath $seed -Destination $tmp -Force
        } else {
            Say "downloading VsVim $vsvimVersion from the Visual Studio Marketplace"
            & curl.exe -sSL --compressed --fail -o $tmp $vsvimUrl
            if ($LASTEXITCODE -ne 0) { throw "curl exited with $LASTEXITCODE" }
        }
        if ((HashOf $tmp) -ne $vsvimHash) {
            Remove-Item -LiteralPath $tmp -Force
            throw "the VsVim download does not match its pinned SHA-256"
        }
        Move-Item -LiteralPath $tmp -Destination $cached -Force
    }
    if ((HashOf $cached) -ne $vsvimHash) { throw "$cached does not match its pinned SHA-256" }
    New-Item -ItemType Directory -Path (Join-Path $Out 'vsvim') | Out-Null
    Copy-Item -LiteralPath $cached -Destination (Join-Path $Out "vsvim\$vsvimName")
    $about += "VsVim $vsvimVersion"
    Say "VsVim $vsvimVersion"
} catch {
    Say "no VsVim: $($_.Exception.Message)"
}

# ---------------------------------------------------------------- vimrc

$rc = '.vsvimrc', '_vsvimrc', 'vsvimrc', '.vimrc', '_vimrc', 'vimrc' |
    ForEach-Object { Join-Path $env:USERPROFILE $_ } |
    Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } |
    Select-Object -First 1
if ($rc) {
    New-Item -ItemType Directory -Path (Join-Path $Out 'vimrc') | Out-Null
    Copy-Item -LiteralPath $rc -Destination (Join-Path $Out ('vimrc\' + (Split-Path $rc -Leaf)))
    $about += "vimrc: $rc"
    Say "vimrc: $rc"
} else {
    Say "no vimrc in $env:USERPROFILE"
}

# ---------------------------------------------------------------- SSMS settings.json

$ssmsRoot = Join-Path $env:LOCALAPPDATA 'Microsoft\SSMS'
$settings = $null
if (Test-Path -LiteralPath $ssmsRoot) {
    $settings = Get-ChildItem -LiteralPath $ssmsRoot -Directory |
        Where-Object { $_.Name -match '^(\d+)\.0_' -and [int]$Matches[1] -ge 21 -and (Test-Path -LiteralPath (Join-Path $_.FullName 'settings.json')) } |
        Sort-Object @{ Expression = { [int]($_.Name -replace '\..*$', '') }; Descending = $true }, @{ Expression = { (Get-Item -LiteralPath (Join-Path $_.FullName 'settings.json')).LastWriteTime }; Descending = $true } |
        Select-Object -First 1 |
        ForEach-Object { Join-Path $_.FullName 'settings.json' }
}
if ($settings) {
    New-Item -ItemType Directory -Path (Join-Path $Out 'ssms') | Out-Null
    Copy-Item -LiteralPath $settings -Destination (Join-Path $Out 'ssms\settings.json')
    $about += "SSMS settings: $settings"
    Say "SSMS settings: $settings"

    # ------------------------------------------------------------ fonts named in it

    $text = Get-Content -LiteralPath $settings -Raw
    $families = [regex]::Matches($text, '"[^"]+\.font"\s*:\s*"([^"]+)"') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
    $map = @()
    foreach ($family in $families) {
        $first = ($family -split ' ')[0]
        $found = $false
        foreach ($hive in 'HKCU', 'HKLM') {
            $key = "${hive}:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts"
            if (-not (Test-Path $key)) { continue }
            $props = (Get-ItemProperty -Path $key).PSObject.Properties | Where-Object { $_.Name -like "$first*" }
            foreach ($p in $props) {
                $file = [string]$p.Value
                if (-not [System.IO.Path]::IsPathRooted($file)) { $file = Join-Path $env:WINDIR "Fonts\$file" }
                if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { continue }
                $collection = New-Object System.Drawing.Text.PrivateFontCollection
                try {
                    $collection.AddFontFile($file)
                    $match = @($collection.Families | Where-Object { $_.Name -eq $family }).Count -gt 0
                } catch {
                    $match = $false
                } finally {
                    $collection.Dispose()
                }
                if (-not $match) { continue }
                $found = $true
                if ($hive -eq 'HKLM') {
                    # Installed for the whole machine, usually with Windows or an app: not carried.
                    Say "font ${family}: installed machine-wide here, not carried ($file)"
                    continue
                }
                $dir = Join-Path $Out 'fonts'
                if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }
                $leaf = Split-Path $file -Leaf
                Copy-Item -LiteralPath $file -Destination (Join-Path $dir $leaf) -Force
                $map += "$($p.Name)`t$leaf"
                Say "font ${family}: $leaf"
            }
        }
        if (-not $found) { Say "font ${family}: not found in the font registry" }
    }
    if ($map.Count -gt 0) {
        [System.IO.File]::WriteAllLines((Join-Path $Out 'fonts\fonts.txt'), [string[]]$map, (New-Object System.Text.UTF8Encoding $false))
        $about += "fonts: " + (($map | ForEach-Object { ($_ -split "`t")[1] }) -join ', ')
    }
} else {
    Say "no SSMS 21+ settings.json under $ssmsRoot"
}

# ---------------------------------------------------------------- Quill formatting profiles

$quill = Join-Path $env:APPDATA 'Quill'
$profileFiles = @(Get-ChildItem -LiteralPath (Join-Path $quill 'profiles') -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Extension -eq '.json' -and $_.BaseName -ne 'Default' })
if ($profileFiles.Count -gt 0) {
    $dir = Join-Path $Out 'quill\profiles'
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    foreach ($f in $profileFiles) { Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $dir $f.Name) }
    $active = $null
    try { $active = (Get-Content -LiteralPath (Join-Path $quill 'settings.json') -Raw | ConvertFrom-Json).formatting.activeProfile } catch { }
    $names = ($profileFiles | ForEach-Object { $_.BaseName }) -join ', '
    if ($active -and ($profileFiles | Where-Object { $_.BaseName -eq $active })) {
        [System.IO.File]::WriteAllText((Join-Path $Out 'quill\active-profile.txt'), $active, (New-Object System.Text.UTF8Encoding $false))
        $names += " (active: $active)"
    }
    $about += "Quill profiles: $names"
    Say "Quill profiles: $names"
} else {
    Say "no Quill formatting profiles in $quill\profiles"
}

# ---------------------------------------------------------------- Quill snippets

$snippets = Join-Path $quill 'snippets.json'
if (Test-Path -LiteralPath $snippets) {
    $dir = Join-Path $Out 'quill'
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    Copy-Item -LiteralPath $snippets -Destination (Join-Path $dir 'snippets.json')
    $count = ([regex]::Matches((Get-Content -LiteralPath $snippets -Raw), '"shortcut"\s*:')).Count
    $about += "Quill snippets: $count"
    Say "Quill snippets: $count"
} else {
    Say "no Quill snippets.json in $quill"
}

[System.IO.File]::WriteAllLines((Join-Path $Out 'about.txt'), [string[]]$about, (New-Object System.Text.UTF8Encoding $false))
exit 0
