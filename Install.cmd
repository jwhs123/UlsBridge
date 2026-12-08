@echo off
rem Double-click to install UlsBridge. Asks for administrator rights, then runs Install.ps1.
powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process powershell -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -NoExit -File \"%~dp0Install.ps1\"'"
