# Installs both apps for the current user. With -PresentMon it also sets up the frame rate recorder for all users,
# which asks for administrator permission.
param([switch]$PresentMon)

$ErrorActionPreference = 'Stop'

# Disk Steward runs PresentMon as administrator, so no other program may be able to change it. winget leaves the
# installing user write access to the file even in Program Files; this replaces it with a protected copy signed by Intel.
# It is passed to the administrator window as text: a script file here could be edited before that window reads it.
$presentMonSetup = @'
$ErrorActionPreference = 'Stop'
$env:PATH = [Environment]::SystemDirectory
$env:PSModulePath = "$PSHOME\Modules"
try {
    $packages = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'WinGet\Packages'
    function Find-PresentMon {
        Get-ChildItem "$packages\Intel.PresentMon.Console_*\PresentMon*.exe" -ErrorAction SilentlyContinue |
            Where-Object { -not ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) }
    }
    if (-not (Find-PresentMon)) {
        # The winget command on PATH is a file the user can replace, so the one in Windows' own app folder is used.
        $installer = Get-AppxPackage Microsoft.DesktopAppInstaller | Where-Object PublisherId -eq '8wekyb3d8bbwe' | Select-Object -First 1
        if (-not $installer) { exit 2 }
        & (Join-Path $installer.InstallLocation 'winget.exe') install --id Intel.PresentMon.Console --exact --source winget --scope machine --accept-source-agreements --accept-package-agreements | Out-Host
    }
    $files = @(Find-PresentMon)
    if (-not $files) { exit 2 }
    function Protect-Item($path) {
        foreach ($change in @('/setowner', '*S-1-5-32-544'), @('/reset')) {
            & (Join-Path ([Environment]::SystemDirectory) 'icacls.exe') $path @change | Out-Host
            if ($LASTEXITCODE) { exit 3 }
        }
    }
    foreach ($file in $files) {
        Protect-Item $file.DirectoryName
        # A program that already has the file open keeps its access when the permissions change, so a new file takes its place.
        $fresh = Join-Path $file.DirectoryName ([Guid]::NewGuid().ToString('N') + '.exe')
        try {
            [IO.File]::WriteAllBytes($fresh, [IO.File]::ReadAllBytes($file.FullName))
            Protect-Item $fresh
            $signature = Get-AuthenticodeSignature -LiteralPath $fresh
            if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '(^|, )O=Intel Corporation(,|$)') { exit 4 }
            Remove-Item -LiteralPath $file.FullName -Force
            [IO.File]::Move($fresh, $file.FullName)
        }
        finally { if (Test-Path -LiteralPath $fresh) { Remove-Item -LiteralPath $fresh -Force } }
    }
    exit 0
}
catch { exit 1 }
'@

function Install-PresentMon {
    $powershell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($presentMonSetup))
    try {
        $process = Start-Process $powershell "-NoLogo -NoProfile -NonInteractive -EncodedCommand $encoded" -Verb RunAs -Wait -PassThru
    }
    catch {
        Write-Warning 'PresentMon was not set up: administrator permission was not given.'
        return
    }
    switch ($process.ExitCode) {
        0 { Write-Output 'PresentMon is installed, signed by Intel, and only administrators can change it.' }
        2 { Write-Warning 'PresentMon could not be installed. Update App Installer from the Microsoft Store and try again.' }
        3 { Write-Warning 'The permissions of PresentMon could not be changed. Do not record frame rates until this succeeds.' }
        4 { Write-Warning 'PresentMon is not signed by Intel. Do not record frame rates. Uninstall it as administrator, then run this again: winget uninstall --id Intel.PresentMon.Console --scope machine' }
        default { Write-Warning 'PresentMon was not set up because of an unexpected error. Do not record frame rates until this succeeds.' }
    }
}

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
if ($PresentMon) { Install-PresentMon }
