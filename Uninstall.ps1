# Removes UlsBridge: the converter, its autostart entry and the helper queue.
# The real ULS printer, its driver and UCP are not touched.
param([string]$Source = 'LightBurn to ULS')
$ErrorActionPreference = 'Stop'
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) { throw 'Administrator rights are needed. Use Uninstall.cmd.' }

Get-Process UlsBridge -ErrorAction SilentlyContinue | Stop-Process -Force
Remove-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name 'UlsBridge' -ErrorAction SilentlyContinue
$helper = Get-Printer -Name $Source -ErrorAction SilentlyContinue
if ($helper) {
    if ($helper.PortName -ne 'nul:') { throw "`"$Source`" is not a UlsBridge helper queue (its port is $($helper.PortName)); not removing it." }
    Remove-Printer -Name $Source
}
$installDir = Join-Path $env:ProgramData 'UlsBridge'
Start-Sleep -Milliseconds 500
if (Test-Path $installDir) { Remove-Item $installDir -Recurse -Force }
Write-Host 'UlsBridge removed.'
