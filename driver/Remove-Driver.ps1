# SPDX-License-Identifier: Artistic-2.0
<#
.SYNOPSIS
    Undoes Install-Driver.ps1: removes every virtual port, the virtual-com driver and the certificate made for it.

.DESCRIPTION
    Choose "Exit and stop sharing" in VirtualSerialMaster first, and close the programs that use its ports. Your saved
    radios stay in %AppData%\VirtualSerialMaster. Safe to run more than once.

.PARAMETER Vsm
    Where vsm.exe is, if it isn't in the folder above this script.

.PARAMETER Yes
    Don't ask before starting.
#>
#Requires -Version 5.1
#Requires -PSEdition Desktop
#Requires -RunAsAdministrator
[CmdletBinding()]
param(
    [string] $Vsm = (Join-Path (Split-Path $PSScriptRoot -Parent) 'vsm.exe'),
    [switch] $Yes
)

$ErrorActionPreference = 'Stop'
$subject = 'CN=VirtualSerialMaster driver signing (this PC only)'

function Get-DriverPackage {
    @(Get-WindowsDriver -Online | Where-Object { (Split-Path $_.OriginalFileName -Leaf) -eq 'vcnsvcom.inf' })
}

function Get-VirtualPort {
    @(Get-CimInstance Win32_PnPEntity | Where-Object PNPDeviceID -like 'ROOT\VCNSVCOM\*')
}

if (Get-Process VirtualSerialMaster, vsm -ErrorAction SilentlyContinue) {
    throw 'VirtualSerialMaster is running. Right-click its icon near the clock, choose "Exit and stop sharing", and try again.'
}
$ports = Get-VirtualPort
if ($ports -and -not (Test-Path $Vsm)) { throw "Couldn't find vsm.exe at $Vsm. Give its place with -Vsm." }

if (-not $Yes) {
    if ($ports) {
        Write-Host 'These virtual ports will be removed, along with the driver and its certificate:'
        $ports | ForEach-Object { Write-Host "  $($_.Name)" }
    }
    else {
        Write-Host 'The virtual-com driver and its certificate will be removed. There are no virtual ports.'
    }
    Write-Host 'Other programs that use the virtual-com driver will stop working too.'
    if ((Read-Host 'Type yes to continue') -ne 'yes') { Write-Host 'Nothing was changed.'; exit 1 }
}

if ($ports) {
    & $Vsm remove-all-ports
    if ($LASTEXITCODE -ne 0) { throw 'Not every port could be removed. Close the programs that use them and try again.' }
}
foreach ($driver in Get-DriverPackage) {
    $output = pnputil.exe /delete-driver $driver.Driver /uninstall
    if ($LASTEXITCODE -notin 0, 3010) { throw "Windows couldn't remove the driver (code $LASTEXITCODE).`n$($output -join "`n")" }
}
if (Get-DriverPackage) { throw 'The driver is still there. Restart Windows and run this script again.' }

# Windows leaves this behind, pointing at a file that is gone.
$leftover = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\VcnsVcom'
if (Test-Path $leftover) { Remove-Item $leftover -Recurse }

foreach ($store in 'LocalMachine\Root', 'LocalMachine\TrustedPublisher', 'CurrentUser\CA') {
    Get-ChildItem "Cert:\$store" | Where-Object Subject -eq $subject | Remove-Item
}
Write-Host 'The virtual ports, the driver and its certificate are gone.' -ForegroundColor Green
