$ErrorActionPreference = 'Stop'

# Portable single-file app: download the exe into the tools folder only.
# No registry entries and no shortcuts. Chocolatey auto-generates a
# "FrameForge" shim for the exe that lives in tools.
$toolsDir = Split-Path -Parent $MyInvocation.MyCommand.Definition

$packageArgs = @{
  packageName   = $env:ChocolateyPackageName
  fileFullPath  = Join-Path $toolsDir 'FrameForge.exe'
  url           = 'https://github.com/caijun-1/frameforge/releases/download/v1.7.5/FrameForge.exe'
  checksum      = '3139E21E5D4CF563AB546549E5D9A577879B9BEF90EE7C218983F17B656F099E'
  checksumType  = 'sha256'
}

Get-ChocolateyWebFile @packageArgs