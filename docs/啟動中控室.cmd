@echo off
title SCADA
rem Double-click to start. %~dp0 is the folder of this file, so the package works anywhere.
if not exist "%~dp0Start.ps1" (
    echo Please extract the whole ZIP first, then run this file again.
    pause
    exit /b 1
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Start.ps1"
rem Keep the window open on failure so the error can be read.
if not "%errorlevel%"=="0" (
    pause
    exit /b 1
)
