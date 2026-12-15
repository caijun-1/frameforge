$ErrorActionPreference = 'Stop'

# Portable single-file app: download the exe into the tools folder only.
# No registry entries and no shortcuts. Chocolatey auto-generates a
# "FrameForge" shim for the exe that lives in tools.
$toolsDir = Split-Path -Parent $MyInvocation.MyCommand.Definition

$packageArgs = @{
  packageName   = $env:ChocolateyPackageName
  fileFullPath  = Join-Path $toolsDir 'FrameForge.exe'
  url           = 'https://github.com/caijun-1/frameforge/releases/download/v1.7.4/FrameForge.exe'
  checksum      = '7F8930DFEACF261D24324D2235D710D5A20C0C4DBC752E04A4C9A5B39451CA3A'
  checksumType  = 'sha256'
}

Get-ChocolateyWebFile @packageArgs