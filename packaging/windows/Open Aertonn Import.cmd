@echo off
if not exist "%~dp0AertonnBroadcast.exe" (
    echo Extract the entire Aertonn ZIP to a folder, then open Import from that folder.
    pause
    exit /b 1
)
start "Aertonn Import" "%~dp0AertonnBroadcast.exe" --import
