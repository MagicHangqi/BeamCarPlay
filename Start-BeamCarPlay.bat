@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

if not exist "bin\BeamCarPlayBridge.exe" (
    echo [BeamCarPlay] Building bridge executable...
    powershell -ExecutionPolicy Bypass -File "bridge\build.ps1"
    if errorlevel 1 (
        echo [BeamCarPlay] Build failed!
        pause
        exit /b 1
    )
)

tasklist /FI "IMAGENAME eq ChairPlay.exe" 2>nul | find /I "ChairPlay.exe" >nul
if errorlevel 1 (
    if exist "vendor\ChairPlay\ChairPlay\ChairPlay.exe" (
        echo [BeamCarPlay] Launching ChairPlay minimized to tray...
        start /min "" "vendor\ChairPlay\ChairPlay\ChairPlay.exe"
    ) else (
        echo [BeamCarPlay] Note: ChairPlay.exe not found in vendor\ChairPlay\ChairPlay\
    )
) else (
    echo [BeamCarPlay] ChairPlay is already running.
)

echo [BeamCarPlay] Starting BeamCarPlay Bridge (http://127.0.0.1:28765/)...
"bin\BeamCarPlayBridge.exe" %*
pause
