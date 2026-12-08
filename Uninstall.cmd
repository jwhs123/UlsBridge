@echo off
rem Double-click to remove UlsBridge. Asks for administrator rights, then runs Uninstall.ps1.
powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process powershell -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -NoExit -File \"%~dp0Uninstall.ps1\"'"
