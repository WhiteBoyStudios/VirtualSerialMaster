# SPDX-License-Identifier: Artistic-2.0
<#
.SYNOPSIS
    Builds the programs and puts everything a user needs in out\VirtualSerialMaster, and in a zip beside it.
#>
#Requires -Version 5.1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$folder = "$root/out/VirtualSerialMaster"
[xml] $props = Get-Content "$root/Directory.Build.props"
$version = $props.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if (Test-Path $folder) { Remove-Item $folder -Recurse }

foreach ($project in 'Desktop', 'Cli') {
    dotnet publish "$root/src/VirtualSerialMaster.$project" -c Release -r win-x64 --self-contained -o $folder `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none
    if ($LASTEXITCODE -ne 0) { throw "Building $project failed." }
}
foreach ($name in 'driver', 'docs', 'licences/virtual-com') { New-Item -ItemType Directory "$folder/$name" -Force | Out-Null }
Copy-Item "$root/driver/*.ps1" "$folder/driver"
Copy-Item "$root/docs/*.md" "$folder/docs"
Copy-Item "$root/README.md", "$root/LICENSE", "$root/THIRD-PARTY-NOTICES.md" $folder
Copy-Item "$root/third_party/licences/*" "$folder/licences" -Recurse
Copy-Item "$root/third_party/virtual-com/LICENSE", "$root/third_party/virtual-com/NOTICE" "$folder/licences/virtual-com"

$zip = "$root/out/VirtualSerialMaster-$version-win-x64.zip"
Compress-Archive $folder $zip -Force
Write-Host "Made $folder and $zip"
