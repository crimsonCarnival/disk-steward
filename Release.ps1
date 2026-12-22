# Publishes a GitHub release of Disk Steward from this PC. Run from the repository root:
#   .\Release.ps1 1.2.0
# Tests, tags master as v1.2.0 (MinVer stamps the version from the tag), publishes both apps into
# dist\disk-steward, zips them and creates the release with the GitHub CLI. Needs gh signed in.
param([Parameter(Mandatory)][string]$Version)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
function Invoke-Checked { & $args[0] $args[1..($args.Count - 1)]; if ($LASTEXITCODE) { throw "$($args -join ' ') failed" } }

if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Use MAJOR.MINOR.PATCH, for example 1.2.0." }
$tag = "v$Version"
if (git status --porcelain) { throw 'Commit or stash your changes first.' }
if ((git branch --show-current) -ne 'master') { throw 'Release from master.' }
Invoke-Checked git fetch -q origin
if ((git rev-parse HEAD) -ne (git rev-parse origin/master)) { throw 'master differs from origin/master. Push or pull first.' }
if (git tag --list $tag) { throw "$tag already exists." }

Invoke-Checked dotnet test DiskSteward.slnx -c Release
Invoke-Checked git tag -a $tag -m "Disk Steward $Version"
try {
    if (Test-Path dist) { Remove-Item -Recurse -Force dist }
    Invoke-Checked dotnet publish src/DiskSteward.Cli -c Release -o dist/disk-steward/cli
    Invoke-Checked dotnet publish src/DiskSteward.App -c Release -o dist/disk-steward/desktop
    $stamped = (Get-Item dist/disk-steward/desktop/DiskSteward.exe).VersionInfo.ProductVersion
    if ($stamped -notmatch "^$([regex]::Escape($Version))(\+|$)") { throw "Built $stamped, expected $Version." }
    Copy-Item Install-PresentMon.ps1 dist/disk-steward
    $zip = "dist/disk-steward-$Version-win.zip"
    Compress-Archive -Path dist/disk-steward -DestinationPath $zip
}
catch { git tag -d $tag | Out-Null; throw }

Invoke-Checked git push -q origin $tag
Invoke-Checked gh release create $tag $zip --verify-tag --generate-notes --title "Disk Steward $tag" `
    --notes "Needs the .NET 10 Desktop Runtime. Unzip anywhere, keep cli and desktop side by side, and run desktop\DiskSteward.exe or cli\disksteward-cli.exe. The exe is not code-signed, so SmartScreen may warn. To record frame rates, first run: powershell -ExecutionPolicy Bypass -File .\Install-PresentMon.ps1"
Write-Output "Released $tag. dist\disk-steward holds the same build."
