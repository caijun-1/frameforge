$ErrorActionPreference = 'Stop'

# Portable single-file app: download the exe into the tools folder only.
# No registry entries and no shortcuts. Chocolatey auto-generates a
# "FrameForge" shim for the exe that lives in tools.
$toolsDir = Split-Path -Parent $MyInvocation.MyCommand.Definition

$packageArgs = @{
  packageName   = $env:ChocolateyPackageName
  fileFullPath  = Join-Path $toolsDir 'FrameForge.exe'
  url           = 'https://github.com/caijun-1/frameforge/releases/download/v1.7.3/FrameForge.exe'
  checksum      = '731F8787ECA723CC7F3A29431364EA0105B6D3404A5AA6C89F468CC0EF518DFD'
  checksumType  = 'sha256'
}

Get-ChocolateyWebFile @packageArgs