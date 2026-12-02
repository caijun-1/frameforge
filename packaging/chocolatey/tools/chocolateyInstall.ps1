$ErrorActionPreference = 'Stop'

# Portable single-file app: download the exe into the tools folder only.
# No registry entries and no shortcuts. Chocolatey auto-generates a
# "FrameForge" shim for the exe that lives in tools.
$toolsDir = Split-Path -Parent $MyInvocation.MyCommand.Definition

$packageArgs = @{
  packageName   = $env:ChocolateyPackageName
  fileFullPath  = Join-Path $toolsDir 'FrameForge.exe'
  url           = 'https://github.com/caijun-1/frameforge/releases/download/v1.7.1.1/FrameForge.exe'
  checksum      = '7C3D0854B32F41FF3667E7A01F2E8A8613361EA230AE11B96047447D7392CCE6'
  checksumType  = 'sha256'
}

Get-ChocolateyWebFile @packageArgs