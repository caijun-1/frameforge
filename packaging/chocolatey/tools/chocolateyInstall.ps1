$ErrorActionPreference = 'Stop'

# Portable single-file app: download the exe into the tools folder only.
# No registry entries and no shortcuts. Chocolatey auto-generates a
# "FrameForge" shim for the exe that lives in tools.
$toolsDir = Split-Path -Parent $MyInvocation.MyCommand.Definition

$packageArgs = @{
  packageName   = $env:ChocolateyPackageName
  fileFullPath  = Join-Path $toolsDir 'FrameForge.exe'
  url           = 'https://github.com/caijun-1/frameforge/releases/download/v1.7.2.1/FrameForge.exe'
  checksum      = 'D3A3540B86D85FD598654EBC0E97A105B5839AA362436E6559FD3BF57382D6D8'
  checksumType  = 'sha256'
}

Get-ChocolateyWebFile @packageArgs