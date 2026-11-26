param([string]$Generator)

$ErrorActionPreference = 'Stop'
$workspace = $PSScriptRoot
$native = Join-Path $workspace '.build/native'
$dist = Join-Path $workspace 'dist/Camplay'
$publish = Join-Path $workspace '.build/publish'
$configure = @('-S', $workspace, '-B', $native, '-A', 'x64')
if ($Generator) { $configure += @('-G', $Generator) }

& cmake @configure
if ($LASTEXITCODE -ne 0) { throw 'CMake configuration failed.' }
& cmake --build $native --config Release -- /p:TrackFileAccess=false /nodeReuse:false
if ($LASTEXITCODE -ne 0) { throw 'Native build failed.' }
& dotnet publish (Join-Path $workspace 'app/Camplay.csproj') -c Release -r win-x64 -p:SelfContained=false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableSingleFileAnalyzer=false -p:DebugType=none -o $publish
if ($LASTEXITCODE -ne 0) { throw 'Desktop app publish failed.' }
New-Item -ItemType Directory -Path $dist -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $publish 'Camplay.exe') -Destination $dist -Force
Copy-Item -LiteralPath (Join-Path $workspace 'README.md'), (Join-Path $workspace 'tools/Remove-VirtualCamera.cmd') -Destination $dist -Force
Write-Host "Camplay is ready in $dist"
