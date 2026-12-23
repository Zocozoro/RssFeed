@echo off
title RSS reader (close this window to stop)
cd /d "%~dp0src\RssFeed"
dotnet run -c Release --no-launch-profile -- --open
if errorlevel 1 pause
