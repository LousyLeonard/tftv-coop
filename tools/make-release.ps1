# Builds the coop mod against this PC's game and makes the release zip players install.
# The build that goes into the zip is also installed into TestMod, so what you play is what you release.
#
#   powershell -ExecutionPolicy Bypass -File tools\make-release.ps1               # build + zip only
#   powershell -ExecutionPolicy Bypass -File tools\make-release.ps1 -Publish      # also tag, push and create the GitHub release
#
# Options: -Tag coop-2026.12.14 (default: coop-<date>, with -2, -3... if taken), -GameDir "<Phoenix Point folder>".
# Needs: Visual Studio (MSBuild), git, gh (logged in) for -Publish. Close the game first (the build replaces TestMod).
param(
    [string]$Tag,
    [string]$GameDir = 'D:\SteamLibrary\steamapps\common\Phoenix Point',
    [switch]$Publish
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
Set-Location $repo

function Invoke-Git { $out = & git.exe @args 2>&1; if ($LASTEXITCODE -ne 0) { throw "git $args failed: $out" }; $out }

# ------------------------------------------------------------ checks
if (Get-Process PhoenixPointWin64 -ErrorAction SilentlyContinue) { throw 'Close Phoenix Point first: the build replaces TestMod.' }
$branch = (Invoke-Git rev-parse --abbrev-ref HEAD) | Out-String
if ($branch.Trim() -ne 'coop') { throw "Releases come from the coop branch (this is $($branch.Trim()))." }
$dirty = (Invoke-Git status --porcelain) | Out-String
if ($dirty.Trim()) { throw "Commit or stash your changes first: a release must be a commit.`n$dirty" }
if ($Publish) {
    Invoke-Git fetch -q origin coop | Out-Null
    if (((Invoke-Git rev-list --count 'HEAD..origin/coop') | Out-String).Trim() -ne '0') { throw 'origin/coop has commits you don''t: pull first.' }
}
$commit = ((Invoke-Git rev-parse --short HEAD) | Out-String).Trim()
$existing = ((& git.exe tag --points-at HEAD --list 'coop-*') | Out-String).Trim() -split "`r?`n" | Where-Object { $_ } | Select-Object -First 1
if (-not $Tag -and $existing) {
    $Tag = $existing # this commit is already tagged (e.g. a publish that failed after tagging): release under that tag
}
if (-not $Tag) {
    $base = 'coop-' + (Get-Date -Format 'yyyy.MM.dd')
    $Tag = $base; $n = 2
    # @() each side: a single tag comes back as a string, and string + array would join them as text
    $taken = @(Invoke-Git tag --list "$base*") + @(Invoke-Git ls-remote --tags origin "$base*" | ForEach-Object { (($_ -split 'refs/tags/')[1]) -replace '\^\{\}$', '' })
    while ($taken -contains $Tag) { $Tag = "$base-$n"; $n++ }
}
Write-Host "Release $Tag from $commit"

# ------------------------------------------------------------ MinGit, into Dist\mingit (git-ignored), so TestMod gets it too
$mingit = Join-Path $repo 'Dist\mingit'
if (-not (Test-Path (Join-Path $mingit 'cmd\git.exe'))) {
    Write-Host 'Fetching MinGit (official Git for Windows release)...'
    $release = Invoke-RestMethod 'https://api.github.com/repos/git-for-windows/git/releases/latest' -Headers @{ 'User-Agent' = 'tftv-coop-release' }
    $asset = $release.assets | Where-Object { $_.name -match '^MinGit-[0-9.]+-64-bit\.zip$' } | Select-Object -First 1
    if (-not $asset) { throw 'No MinGit 64-bit zip in the latest Git for Windows release.' }
    $cache = Join-Path $repo 'out\cache'
    New-Item -ItemType Directory -Force $cache | Out-Null
    $zip = Join-Path $cache $asset.name
    if (-not (Test-Path $zip)) {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest $asset.browser_download_url -OutFile $zip -UseBasicParsing
    }
    if ($asset.digest) {
        $hash = 'sha256:' + (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($hash -ne $asset.digest) { Remove-Item $zip; throw "MinGit download doesn't match GitHub's checksum ($hash vs $($asset.digest))." }
    }
    if (Test-Path $mingit) { Remove-Item -Recurse -Force $mingit }
    Expand-Archive $zip $mingit
    Set-Content (Join-Path $mingit 'VERSION.txt') $asset.name
}
$mingitVersion = (Get-Content (Join-Path $mingit 'VERSION.txt') -ErrorAction SilentlyContinue) -join ''

# ------------------------------------------------------------ build (Release), which also installs it into TestMod
$msbuild = Get-ChildItem 'C:\Program Files\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\MSBuild.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $msbuild) { throw 'MSBuild not found: install Visual Studio with ".NET desktop development".' }
Set-Content (Join-Path $repo 'Dist\COOP-BUILD.txt') "tftv-coop $Tag`r`ncommit $commit`r`nbuilt $(Get-Date -Format 'yyyy-MM-dd HH:mm') against $GameDir`r`ngit: $mingitVersion"
& $msbuild.FullName TFTV.sln /t:Rebuild /p:Configuration=Release "/p:GameDir=$GameDir" /m /v:minimal /nologo
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

# ------------------------------------------------------------ zip: one TFTV folder, as it goes into <game>\Mods
$stage = Join-Path $repo 'out\stage'
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
New-Item -ItemType Directory -Force (Join-Path $stage 'TFTV') | Out-Null
Copy-Item (Join-Path $repo 'Dist\*') (Join-Path $stage 'TFTV') -Recurse -Exclude 'desktop.ini', '*.log'
Copy-Item (Join-Path $repo 'README.md') (Join-Path $stage 'TFTV\COOP-README.md')
$zipOut = Join-Path $repo "out\tftv-$Tag.zip"
if (Test-Path $zipOut) { Remove-Item $zipOut }
Compress-Archive (Join-Path $stage 'TFTV') $zipOut
$size = '{0:N1} MB' -f ((Get-Item $zipOut).Length / 1MB)
Write-Host "Zip: $zipOut ($size)"

# the fork (origin), named explicitly: with an upstream remote too, gh would otherwise pick upstream's repo
$originUrl = ((Invoke-Git remote get-url origin) | Out-String).Trim()
if ($originUrl -notmatch 'github\.com[:/](?<repo>[^/]+/[^/]+?)(\.git)?$') { throw "origin isn't a GitHub repo: $originUrl" }
$ghRepo = $Matches.repo

if (-not $Publish) {
    Write-Host "Not published. To publish this build: rerun with -Publish (same commit), or by hand:"
    Write-Host "  git tag $Tag; git push origin $Tag"
    Write-Host "  gh release create $Tag `"$zipOut`" --repo $ghRepo --title `"$Tag`" --notes `"Coop build $commit`" --latest"
    exit 0
}

# ------------------------------------------------------------ publish
$notes = "Coop build of TFTV, commit $commit. Install: see COOP-README.md in the zip, or README.md in the repo.`n`nEveryone in the campaign must run the same build."
if ($Tag -ne $existing) {
    Invoke-Git tag -a $Tag -m "tftv-coop $Tag" | Out-Null
}
Invoke-Git push -q origin $Tag | Out-Null
& gh release create $Tag $zipOut --repo $ghRepo --title $Tag --notes $notes --latest
if ($LASTEXITCODE -ne 0) { throw "gh release create failed. The tag $Tag is pushed to $ghRepo; rerun this script on the same commit to retry." }
Write-Host "Published $Tag."


