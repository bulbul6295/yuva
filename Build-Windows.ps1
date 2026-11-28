[CmdletBinding()]
param([string] $ConfigPath = (Join-Path $PSScriptRoot 'client-ui\yuva.config.example.json'))

$ErrorActionPreference = 'Stop'
$config = (Resolve-Path -LiteralPath $ConfigPath).Path
$native = Join-Path $PSScriptRoot 'client-core'
$build = Join-Path $native 'build'
$output = Join-Path $PSScriptRoot 'dist\windows'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere)) {
    throw 'Install Visual Studio with Desktop development with C++ and Windows SDK.'
}

$studio = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $studio) { throw 'The Visual Studio x64 C++ toolchain was not found.' }
$cmake = Join-Path $studio 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe'
if (-not (Test-Path -LiteralPath $cmake)) { $cmake = (Get-Command cmake -ErrorAction Stop).Source }

& $cmake -S $native -B $build -A x64
if ($LASTEXITCODE -ne 0) { throw 'CMake configuration failed.' }
& $cmake --build $build --config Release
if ($LASTEXITCODE -ne 0) { throw 'Native build failed.' }

$project = Join-Path $PSScriptRoot 'client-ui\Yuva.csproj'
$publish = Join-Path $PSScriptRoot 'client-ui\obj\package'
& dotnet publish $project -c Release -r win-x64 --self-contained -o $publish `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw '.NET publish failed.' }

New-Item -ItemType Directory -Path $output -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $publish 'Yuva.exe') -Destination $output -Force
foreach ($file in @('Yuva.Core.dll', 'Yuva.Watchdog.exe')) {
    Copy-Item -LiteralPath (Join-Path $build "Release\$file") -Destination $output -Force
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Update-Yuva.ps1') -Destination $output -Force
Copy-Item -LiteralPath $config -Destination (Join-Path $output 'yuva.config.json') -Force
$clientHash = (Get-FileHash -LiteralPath (Join-Path $output 'Yuva.exe') -Algorithm SHA256).Hash
Set-Content -LiteralPath (Join-Path $output 'Yuva.sha256') -Value $clientHash -Encoding ascii
Write-Output $output
