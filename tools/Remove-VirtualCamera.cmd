@echo off
setlocal
set "CAMPLAY_EXECUTABLE=%~dp0Camplay.exe"
if not exist "%CAMPLAY_EXECUTABLE%" (
    echo Camplay.exe was not found beside this script.
    pause
    exit /b 1
)
powershell.exe -NoProfile -Command "try { $p = Start-Process -FilePath $env:CAMPLAY_EXECUTABLE -ArgumentList '--remove-camera' -Verb RunAs -WindowStyle Hidden -Wait -PassThru -ErrorAction Stop; exit $p.ExitCode } catch { exit 1 }"
if errorlevel 1 (
    echo Camplay could not remove the camera. Close OBS and try again.
    pause
    exit /b 1
)
echo Camplay Virtual Camera was removed. Reopen OBS to refresh the device list.
pause
