# Installs both apps for the current user. With -PresentMon it also sets up the frame rate recorder,
# which asks for administrator permission.
param([switch]$PresentMon)

$ErrorActionPreference = 'Stop'

$project = Join-Path $PSScriptRoot 'src\DiskSteward.Cli\DiskSteward.Cli.csproj'
$desktopProject = Join-Path $PSScriptRoot 'src\DiskSteward.App\DiskSteward.App.csproj'
$installDirectory = Join-Path $env:LOCALAPPDATA 'DiskSteward\cli'
$legacyDirectory = Join-Path $env:LOCALAPPDATA 'Stewardex\cli'
$desktopDirectory = Join-Path $installDirectory 'desktop'
$existingCommand = Get-Command disksteward -ErrorAction SilentlyContinue
$executable = Join-Path $installDirectory 'disksteward.exe'

if ($existingCommand -and $existingCommand.Source -ne $executable) {
    throw "The name 'disksteward' already resolves to $($existingCommand.Definition). Remove the conflicting command from your terminal PATH or profile before installing."
}

dotnet publish $desktopProject -c Release -o $desktopDirectory
if ($LASTEXITCODE -ne 0) {
    throw 'Could not publish Disk Steward Desktop.'
}

dotnet publish $project -c Release -o $installDirectory
if ($LASTEXITCODE -ne 0) {
    throw 'Could not publish the Disk Steward CLI.'
}
Copy-Item -LiteralPath (Join-Path $installDirectory 'disksteward-cli.exe') -Destination $executable -Force

# The command used to be called stewardex. Drop its PATH entry so the old copy stops answering;
# its files are left in place for the user to delete.
$userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
$entries = @($userPath -split ';' | Where-Object { $_ -and $_ -ne $legacyDirectory })
if ($entries -notcontains $installDirectory) {
    $entries += $installDirectory
}
$updatedPath = $entries -join ';'
if ($updatedPath -ne $userPath) {
    [Environment]::SetEnvironmentVariable('Path', $updatedPath, 'User')
}
$env:Path = (@($env:Path -split ';' | Where-Object { $_ -and $_ -ne $legacyDirectory }) + $installDirectory |
    Select-Object -Unique) -join ';'

Write-Output 'Disk Steward installed. Type disksteward to open the desktop prompt or disksteward --help for commands.'
if (Test-Path -LiteralPath $legacyDirectory) {
    Write-Output "The old stewardex command was removed from PATH. You can delete $legacyDirectory."
}
if ($PresentMon) { & (Join-Path $PSScriptRoot 'Install-PresentMon.ps1') }
