# UlsBridge installer. Run Install.cmd (it asks for administrator rights), or from an
# elevated Windows PowerShell:  powershell -ExecutionPolicy Bypass -File Install.ps1
#
#   -Target       name of the ULS printer to send jobs to (auto-detected if there is only one)
#   -Source       name of the helper queue to create (default "LightBurn to ULS")
#   -NoAutostart  do not register the converter to start at login
param(
    [string]$Target,
    [string]$Source = 'LightBurn to ULS',
    [switch]$NoAutostart
)
$ErrorActionPreference = 'Stop'
$installDir = Join-Path $env:ProgramData 'UlsBridge'
$exe = Join-Path $installDir 'UlsBridge.exe'

if ($PSVersionTable.PSVersion.Major -gt 5) {
    throw 'Run this with Windows PowerShell 5.1 (powershell.exe), not PowerShell 7 (pwsh.exe).'
}
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) { throw 'Administrator rights are needed to add a printer queue. Use Install.cmd.' }

# --- 1. find the ULS printer -------------------------------------------------------------
if (-not $Target) {
    $uls = @(Get-Printer | Where-Object {
        $_.Name -ne $Source -and $_.PortName -ne 'nul:' -and
        ((Get-PrinterDriver -Name $_.DriverName -ErrorAction SilentlyContinue).Manufacturer -match 'Universal Laser')
    })
    if ($uls.Count -eq 0) {
        throw 'No Universal Laser Systems printer found. Install the ULS driver / UCP first, or pass -Target "printer name".'
    }
    if ($uls.Count -eq 1) { $Target = $uls[0].Name }
    else {
        Write-Host 'More than one ULS printer found:'
        for ($i = 0; $i -lt $uls.Count; $i++) { Write-Host ("  {0}. {1}" -f ($i + 1), $uls[$i].Name) }
        $n = [int](Read-Host 'Type the number of the laser to use')
        $Target = $uls[$n - 1].Name
    }
}
$targetPrinter = Get-Printer -Name $Target
Write-Host "Laser printer : $Target  (driver: $($targetPrinter.DriverName))"

# --- 2. build the converter from source ---------------------------------------------------
New-Item -ItemType Directory -Force -Path $installDir | Out-Null
Get-Process UlsBridge -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
$srcFile = Join-Path $PSScriptRoot 'UlsBridge.cs'
$code = Get-Content $srcFile -Raw
if (Test-Path $exe) { Remove-Item $exe -Force }
Add-Type -TypeDefinition $code -OutputAssembly $exe -OutputType WindowsApplication
if (-not (Test-Path $exe)) { throw 'Building UlsBridge.exe failed.' }
if ((Resolve-Path $srcFile).Path -ne (Join-Path $installDir 'UlsBridge.cs')) { Copy-Item $srcFile $installDir -Force }
Set-Content (Join-Path $installDir 'UlsBridge.ini') "source=$Source`r`ntarget=$Target`r`nsnap=1`r`nsettings=laser`r`nmanual=auto" -Encoding Unicode
Write-Host "Converter     : $exe"

# --- 3. helper queue: same driver as the laser, goes nowhere, stays paused ----------------
$helper = Get-Printer -Name $Source -ErrorAction SilentlyContinue
if (-not $helper) {
    Add-Printer -Name $Source -DriverName $targetPrinter.DriverName -PortName 'nul:' `
        -Comment "Print here instead of $Target. UlsBridge converts the job and passes it on."
} elseif ($helper.DriverName -ne $targetPrinter.DriverName) {
    Set-Printer -Name $Source -DriverName $targetPrinter.DriverName
}
$filter = "Name='" + $Source.Replace("'", "''") + "'"
Get-CimInstance Win32_Printer -Filter $filter | Invoke-CimMethod -MethodName Pause | Out-Null
Write-Host "Helper queue  : $Source  (paused on purpose - leave it paused)"

# --- 4. start at login, and start now (as the logged-in user, not as administrator) -------
if (-not $NoAutostart) {
    New-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name 'UlsBridge' `
        -Value ('"' + $exe + '"') -PropertyType String -Force | Out-Null
    Write-Host 'Autostart     : on (all users of this PC)'
}
Start-Process explorer.exe -ArgumentList ('"' + $exe + '"')

Write-Host ''
Write-Host 'Done. In LightBurn use File > Print (keep colors) and choose' -NoNewline
Write-Host " `"$Source`"." -ForegroundColor Green
Write-Host "The job shows up in UCP a second or two later, exactly as if it had been printed to $Target."
