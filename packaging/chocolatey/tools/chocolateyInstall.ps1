$ErrorActionPreference = 'Stop'

# Portable single-file app: download the exe into the tools folder only.
# No registry entries and no shortcuts. Chocolatey auto-generates a
# "FrameForge" shim for the exe that lives in tools.
$toolsDir = Split-Path -Parent $MyInvocation.MyCommand.Definition

$packageArgs = @{
  packageName   = $env:ChocolateyPackageName
  fileFullPath  = Join-Path $toolsDir 'FrameForge.exe'
  url           = 'https://github.com/caijun-1/frameforge/releases/download/v1.7.2/FrameForge.exe'
  checksum      = '25262C08B304C45342D4D05683C1E64228A6C0E0DCC82CD05A527910C41DEF9C'
  checksumType  = 'sha256'
}

Get-ChocolateyWebFile @packageArgs