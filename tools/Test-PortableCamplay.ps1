param([string]$CameraMatch, [string]$MicrophoneMatch)

$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent $PSScriptRoot
$probeFolder = Join-Path $workspace ('.build/portable-test-' + [guid]::NewGuid())
New-Item -ItemType Directory -Path $probeFolder -Force | Out-Null
$app = Join-Path $probeFolder 'Camplay.exe'
$report = Join-Path $probeFolder 'devices.json'
Copy-Item -LiteralPath (Join-Path $workspace 'dist/Camplay/Camplay.exe') -Destination $app
$probe = Start-Process -FilePath $app -ArgumentList ('--device-report "' + $report + '"') -WindowStyle Hidden -PassThru
if (-not $probe.WaitForExit(15000) -or $probe.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $report)) {
    throw 'Camplay.exe could not enumerate devices when copied by itself.'
}
$devices = Get-Content -Raw -LiteralPath $report | ConvertFrom-Json
if ($CameraMatch -and -not ($devices.Cameras -match $CameraMatch)) { throw "Expected a camera matching $CameraMatch." }
if ($MicrophoneMatch -and -not ($devices.Microphones -match $MicrophoneMatch)) { throw "Expected a microphone matching $MicrophoneMatch." }
$devices | ConvertTo-Json -Compress
