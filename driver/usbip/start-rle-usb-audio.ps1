#Requires -RunAsAdministrator
<#
  Start the experimental RLE AUDIO USB virtual playback device.
  Requires the Microsoft-signed usbip-win2 driver to be installed already.
  This is an opt-in helper, not a Windows service or autostart entry.
#>
$ErrorActionPreference = 'Stop'
$usbip = Join-Path $env:ProgramFiles 'USBip\usbip.exe'
if (-not (Test-Path -LiteralPath $usbip)) { throw 'USBip is not installed. Install the signed usbip-win2 package first.' }
$driverDir = Split-Path -Parent $PSScriptRoot
$candidates = @(
    (Join-Path $PSScriptRoot 'RleUsbAudio.exe'),
    (Join-Path $driverDir 'tools\RleUsbAudio\RleUsbAudio.exe')
)
$exe = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $exe) { throw 'RleUsbAudio.exe was not found next to this script or under driver\tools\RleUsbAudio.' }

$running = Get-Process RleUsbAudio -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }
if (-not $running) {
    Start-Process -FilePath $exe -ArgumentList '-headless','-cables','1','-buffer-ms','250' -WindowStyle Hidden
}
$listed = $false
for ($i = 0; $i -lt 25; $i++) {
    Start-Sleep -Milliseconds 200
    $null = & $usbip list -r 127.0.0.1 2>&1
    if ($LASTEXITCODE -eq 0) { $listed = $true; break }
}
if (-not $listed) { throw 'The local RLE AUDIO USB/IP server did not become ready on 127.0.0.1:3240.' }
$portText = (& $usbip port 2>&1 | Out-String)
if ($portText -notmatch 'usbip://127\.0\.0\.1:3240/') {
    & $usbip attach -r 127.0.0.1 -b 1-1
    if ($LASTEXITCODE -ne 0) { throw 'usbip attach failed.' }
    Start-Sleep -Seconds 2
}
Write-Host 'RLE AUDIO USB 01 is attached. Open RLE -> virtual soundcard -> Start, and select your real DAC.';