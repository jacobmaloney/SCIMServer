<#
.SYNOPSIS
    Builds the SCIM Connection Tester as one self-contained program and zips it with its plan and instructions.
.DESCRIPTION
    Output: publish\ScimConnectionTester\ (ScimConnectionTester.exe, plan.json, README.txt) and
    publish\ScimConnectionTester.zip at the repository root. publish\ is git-ignored.
    The program needs no .NET install on the machine it is copied to.
.EXAMPLE
    .\src\SCIMServer.ConnectionTester\publish.ps1
    .\src\SCIMServer.ConnectionTester\publish.ps1 -Runtime linux-x64
#>
[CmdletBinding()]
param([string]$Runtime = 'win-x64')

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'SCIMServer.ConnectionTester.csproj'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$out = Join-Path $root 'publish\ScimConnectionTester'
$zip = Join-Path $root 'publish\ScimConnectionTester.zip'

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
dotnet publish $project -c Release -r $Runtime --self-contained true `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o $out -v q -nologo
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

$exe = Get-ChildItem $out -File | Where-Object { $_.BaseName -eq 'ScimConnectionTester' } | Select-Object -First 1
& $exe.FullName --new-plan (Join-Path $out 'plan.json') --no-pause | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Could not write the empty plan.' }

if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip
Get-ChildItem $out | Select-Object Name, Length
Write-Host "Zip: $zip"
