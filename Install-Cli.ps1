$ErrorActionPreference = 'Stop'

$project = Join-Path $PSScriptRoot 'src\WinOptimizer.Cli\WinOptimizer.Cli.csproj'
$desktopProject = Join-Path $PSScriptRoot 'src\WinOptimizer.App\WinOptimizer.App.csproj'
$installDirectory = Join-Path $env:LOCALAPPDATA 'Stewardex\cli'
$desktopDirectory = Join-Path $installDirectory 'desktop'
$existingCommand = Get-Command stewardex -ErrorAction SilentlyContinue
$executable = Join-Path $installDirectory 'stewardex.exe'

if ($existingCommand -and $existingCommand.Source -ne $executable) {
    throw "The name 'stewardex' already resolves to $($existingCommand.Definition). Remove the conflicting command from your terminal PATH or profile before installing."
}

dotnet publish $desktopProject -c Release -o $desktopDirectory
if ($LASTEXITCODE -ne 0) {
    throw 'Could not publish Stewardex Desktop.'
}

dotnet publish $project -c Release -o $installDirectory
if ($LASTEXITCODE -ne 0) {
    throw 'Could not publish the Stewardex CLI.'
}
Copy-Item -LiteralPath (Join-Path $installDirectory 'stewardex-cli.exe') -Destination $executable -Force

$userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
if (($userPath -split ';') -notcontains $installDirectory) {
    $updatedPath = ($userPath, $installDirectory | Where-Object { $_ }) -join ';'
    [Environment]::SetEnvironmentVariable('Path', $updatedPath, 'User')
}
if (($env:Path -split ';') -notcontains $installDirectory) {
    $env:Path += ";$installDirectory"
}

Write-Output 'Stewardex installed. Type stewardex to open the desktop prompt or stewardex --help for commands.'
