# Sets up the frame rate recorder: puts a copy of Intel PresentMon in C:\Program Files\Disk Steward\PresentMon,
# the only place Disk Steward runs it from. Installs PresentMon with winget first when it is missing.
# Asks for administrator permission. Run it again after PresentMon is updated.

$ErrorActionPreference = 'Stop'

# Disk Steward runs PresentMon as administrator, so no other program may be able to change it. winget leaves the
# installing user write access to its file, so that one is only copied. The copy is made by the administrator window in a
# folder only administrators can change, and gets its final name after Intel's signature has been checked.
# The code is passed to that window as text: a script file here could be edited before the window reads it.
$setup = @'
$ErrorActionPreference = 'Stop'
$env:PATH = [Environment]::SystemDirectory
$env:PSModulePath = "$PSHOME\Modules"
try {
    $programFiles = [Environment]::GetFolderPath('ProgramFiles')
    function Find-PresentMon {
        Get-ChildItem "$programFiles\WinGet\Packages\Intel.PresentMon.Console_*\PresentMon*.exe" -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTimeUtc | Select-Object -Last 1
    }
    $source = Find-PresentMon
    if (-not $source) {
        # The winget command on PATH is a file the user can replace, so the one in Windows' own app folder is used.
        # An app registered in developer mode can claim any publisher and run from any folder.
        $installer = Get-AppxPackage Microsoft.DesktopAppInstaller | Where-Object {
            $_.PublisherId -eq '8wekyb3d8bbwe' -and -not $_.IsDevelopmentMode -and $_.InstallLocation -like "$programFiles\WindowsApps\*"
        } | Select-Object -First 1
        if (-not $installer) { exit 2 }
        & (Join-Path $installer.InstallLocation 'winget.exe') install --id Intel.PresentMon.Console --exact --source winget --scope machine --accept-source-agreements --accept-package-agreements | Out-Host
        $source = Find-PresentMon
        if (-not $source) { exit 2 }
    }
    $folder = "$programFiles\Disk Steward\PresentMon"
    [void][IO.Directory]::CreateDirectory($folder)
    $fresh = Join-Path $folder ([Guid]::NewGuid().ToString('N') + '.tmp.exe')
    try {
        [IO.File]::WriteAllBytes($fresh, [IO.File]::ReadAllBytes($source.FullName))
        $signature = Get-AuthenticodeSignature -LiteralPath $fresh
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '(^|, )O=Intel Corporation(,|$)') { exit 3 }
        # The check above also trusts root certificates of the user, which any program of the user can add.
        # This one only trusts those of the computer. The certificates in the file help to build the chain, not to trust it.
        $chain = New-Object Security.Cryptography.X509Certificates.X509Chain $true
        $chain.ChainPolicy.ExtraStore.Import($fresh)
        [void]$chain.ChainPolicy.ApplicationPolicy.Add((New-Object Security.Cryptography.Oid '1.3.6.1.5.5.7.3.3'))
        $chain.ChainPolicy.RevocationMode = 'NoCheck'
        $chain.ChainPolicy.VerificationFlags = 'IgnoreNotTimeValid' # A timestamped signature outlives its certificate.
        if (-not $chain.Build($signature.SignerCertificate)) { exit 3 }
        if (Test-Path -LiteralPath "$folder\PresentMon.exe") { Remove-Item -LiteralPath "$folder\PresentMon.exe" -Force }
        [IO.File]::Move($fresh, "$folder\PresentMon.exe")
    }
    finally { if (Test-Path -LiteralPath $fresh) { Remove-Item -LiteralPath $fresh -Force } }
    exit 0
}
catch { exit 1 }
'@

$powershell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
$encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($setup))
try {
    $process = Start-Process $powershell "-NoLogo -NoProfile -NonInteractive -EncodedCommand $encoded" -Verb RunAs -Wait -PassThru
}
catch {
    Write-Warning 'The frame rate recorder was not set up: administrator permission was not given.'
    return
}
switch ($process.ExitCode) {
    0 { Write-Output 'The frame rate recorder is ready. Its copy of PresentMon is signed by Intel and only administrators can change it.' }
    2 { Write-Warning 'PresentMon could not be installed. Update App Installer from the Microsoft Store and try again.' }
    3 { Write-Warning 'The installed PresentMon is not signed by Intel, so it was not used. Uninstall it from an administrator terminal, then run this again: winget uninstall --id Intel.PresentMon.Console --scope machine' }
    default { Write-Warning 'The frame rate recorder was not set up. Close any program that uses PresentMon and try again.' }
}
