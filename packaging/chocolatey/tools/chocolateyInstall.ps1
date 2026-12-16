$ErrorActionPreference = 'Stop'

# Portable single-file app: download the exe into the tools folder only.
# No registry entries and no shortcuts. Chocolatey auto-generates a
# "FrameForge" shim for the exe that lives in tools.
$toolsDir = Split-Path -Parent $MyInvocation.MyCommand.Definition

$packageArgs = @{
  packageName   = $env:ChocolateyPackageName
  fileFullPath  = Join-Path $toolsDir 'FrameForge.exe'
  url           = 'https://github.com/caijun-1/frameforge/releases/download/v1.7.5/FrameForge.exe'
  checksum      = 'AED92933B35E40911326A47BD12EF25AC6E6F177BE1F114A6E3D066638C70073'
  checksumType  = 'sha256'
}

Get-ChocolateyWebFile @packageArgs