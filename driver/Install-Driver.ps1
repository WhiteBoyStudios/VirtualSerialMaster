# SPDX-License-Identifier: Artistic-2.0
<#
.SYNOPSIS
    Sets up the virtual-com driver on this PC, so that VirtualSerialMaster can add virtual COM ports.

.DESCRIPTION
    Windows only installs a driver that is signed by someone it trusts, and virtual-com has no publicly trusted
    signature yet. This script makes a certificate for this PC alone, signs the driver with it, deletes the private key
    so that nothing else can ever be signed with it, and then tells Windows to trust the certificate.

    Undo everything with Remove-Driver.ps1.

.PARAMETER Package
    A folder with vcnsvcom.dll and vcnsvcom.inf that you built yourself. Without it, the script downloads virtual-com's
    official release and checks that it is exactly the expected file.

.PARAMETER SignOnly
    Only makes the signed package, in this new folder. Trusts and installs nothing, and needs no administrator rights.

.PARAMETER Yes
    Don't ask before starting.
#>
#Requires -Version 5.1
#Requires -PSEdition Desktop
[CmdletBinding()]
param(
    [string] $Package,
    [string] $SignOnly,
    [switch] $Yes
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue' # Windows PowerShell downloads very slowly while it draws a progress bar.

$version = '1.0.3'
$url = "https://github.com/vcns/virtual-com/releases/download/v$version/vcnsvcom-driver-package-$version.zip"
$zipHash = '0dc2f8a028e3be33beca29f3dfa262ceef5647feee6e9f599d7b7b33c5478bc8'
$subject = 'CN=VirtualSerialMaster driver signing (this PC only)' # Remove-Driver.ps1 looks for the same name.

function Test-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    ([Security.Principal.WindowsPrincipal] $identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-DriverPackage {
    # By file name, not by pnputil's text, which is different in every language.
    @(Get-WindowsDriver -Online | Where-Object { (Split-Path $_.OriginalFileName -Leaf) -eq 'vcnsvcom.inf' })
}

function Remove-Certificate([string] $Thumbprint, [string[]] $Stores) {
    foreach ($store in $Stores) {
        $path = "Cert:\$store\$Thumbprint"
        if (Test-Path $path) { Remove-Item $path }
    }
}

# Signs the driver in $Folder and returns the certificate, whose private key no longer exists by then.
function Protect-Package([string] $Folder, [string] $CatalogFolder) {
    # The key is deleted a few seconds from now, so a long life adds no risk. It keeps the signature from expiring.
    $certificate = New-SelfSignedCertificate -Type Custom -Subject $subject -CertStoreLocation Cert:\CurrentUser\My `
        -KeyExportPolicy NonExportable -KeyLength 3072 -HashAlgorithm SHA256 -KeyUsage DigitalSignature `
        -TextExtension '2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}CA=false' -NotAfter (Get-Date).AddYears(20)
    try {
        # Signing changes the DLL, so the catalog, which lists the files' hashes, has to be made after it.
        Add-Signature "$Folder\vcnsvcom.dll" $certificate
        New-FileCatalog -Path $Folder -CatalogFilePath "$CatalogFolder\vcnsvcom.cat" -CatalogVersion 2.0 | Out-Null
        Move-Item "$CatalogFolder\vcnsvcom.cat" $Folder
        Add-Signature "$Folder\vcnsvcom.cat" $certificate
        if ((Test-FileCatalog -Path $Folder -CatalogFilePath "$Folder\vcnsvcom.cat" -FilesToSkip 'vcnsvcom.cat') -ne 'Valid') {
            throw "The signed catalog doesn't match the driver's files."
        }
    }
    finally {
        Remove-Item "Cert:\CurrentUser\My\$($certificate.Thumbprint)" -DeleteKey
        Remove-Certificate $certificate.Thumbprint 'CurrentUser\CA' # Windows puts a copy here by itself.
    }
    New-Object Security.Cryptography.X509Certificates.X509Certificate2 (, $certificate.RawData)
}

function Add-Signature([string] $File, $Certificate) {
    Set-AuthenticodeSignature -FilePath $File -Certificate $Certificate -HashAlgorithm SHA256 | Out-Null
    # The result's status says "not trusted" at this point, which is right. What matters is who signed the file.
    $signer = (Get-AuthenticodeSignature $File).SignerCertificate
    if (-not $signer -or $signer.Thumbprint -ne $Certificate.Thumbprint) { throw "Couldn't sign $File." }
}

if (-not [Environment]::Is64BitOperatingSystem -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64' -or [Environment]::OSVersion.Version.Build -lt 17763) {
    throw 'The driver needs 64-bit (x64) Windows 10 version 1809 or later, or Windows 11, and 64-bit PowerShell.'
}
if (-not $SignOnly) {
    if (-not (Test-Administrator)) { throw 'Open PowerShell with "Run as administrator" and start this script again.' }
    if (Get-DriverPackage) { throw 'The virtual-com driver is already installed. To set it up again, run Remove-Driver.ps1 first.' }
    if (-not $Yes) {
        Write-Host @'

This will:
  1. Download the virtual-com driver from GitHub, unless you gave a folder with your own build.
  2. Make a certificate on this PC, sign the driver with it, and delete its private key.
  3. Add that certificate to the ones this PC trusts, for all users.
  4. Install the driver.

About step 3: a trusted certificate normally lets its owner sign software that this PC accepts. Because the private key
is deleted, nobody can sign anything more with this one. Remove-Driver.ps1 undoes all of this.

'@
        if ((Read-Host 'Type yes to continue') -ne 'yes') { Write-Host 'Nothing was changed.'; exit 1 }
    }
}

# A new folder of our own. When run as administrator it is under Windows\Temp, where other programs can't change the
# files between the check and the installation.
$base = if ($SignOnly) { $env:TEMP } else { "$env:SystemRoot\Temp" }
$work = Join-Path $base "VirtualSerialMaster-$([Guid]::NewGuid().ToString('N'))"
$signed = Join-Path $work 'package'
New-Item -ItemType Directory $signed | Out-Null
$trusted = $null
$installed = $false
try {
    if ($Package) {
        $source = (Resolve-Path $Package).Path
    }
    else {
        Write-Host "Downloading virtual-com $version..."
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest $url -OutFile "$work\driver.zip" -UseBasicParsing
        if ((Get-FileHash "$work\driver.zip" -Algorithm SHA256).Hash -ne $zipHash) { throw "The downloaded file isn't the expected one, so it wasn't used." }
        $source = Join-Path $work 'download'
        Expand-Archive "$work\driver.zip" $source
    }
    Copy-Item "$source\vcnsvcom.dll", "$source\vcnsvcom.inf" $signed

    Write-Host 'Signing it for this PC...'
    $certificate = Protect-Package $signed $work

    if ($SignOnly) {
        New-Item -ItemType Directory $SignOnly | Out-Null
        Copy-Item "$signed\*" $SignOnly
        [IO.File]::WriteAllBytes((Join-Path (Resolve-Path $SignOnly).Path 'certificate.cer'), $certificate.RawData)
        Write-Host "The signed package is in $SignOnly. Nothing was trusted or installed."
        return
    }

    Write-Host 'Trusting the certificate and installing the driver...'
    [IO.File]::WriteAllBytes("$work\certificate.cer", $certificate.RawData)
    $trusted = $certificate.Thumbprint
    foreach ($store in 'Root', 'TrustedPublisher') {
        Import-Certificate "$work\certificate.cer" -CertStoreLocation "Cert:\LocalMachine\$store" | Out-Null
    }
    $output = pnputil.exe /add-driver "$signed\vcnsvcom.inf"
    if ($LASTEXITCODE -ne 0) { throw "Windows didn't accept the driver (code $LASTEXITCODE).`n$($output -join "`n")" }
    $installed = $true
    Write-Host 'Done. Start VirtualSerialMaster.exe and choose "Add a radio".' -ForegroundColor Green
}
finally {
    if ($trusted -and -not $installed) {
        Remove-Certificate $trusted 'LocalMachine\Root', 'LocalMachine\TrustedPublisher'
        Write-Host 'The driver was not installed, so the certificate was removed again.'
    }
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
