#Requires -RunAsAdministrator
<#
  Detach only the local RLE AUDIO USB test ports and stop only our RleUsbAudio helper.
  Stop RLE's virtual-soundcard routing first so Windows returns to a physical DAC.
#>
$ErrorActionPreference = 'Stop'
$usbip = Join-Path $env:ProgramFiles 'USBip\usbip.exe'
if (Test-Path -LiteralPath $usbip) {
    $portText = (& $usbip port 2>&1 | Out-String)
    foreach ($m in [regex]::Matches($portText, '(?ms)Port\s+(\d+):.*?->\s*usbip://127\.0\.0\.1:3240/')) {
        & $usbip detach -p $m.Groups[1].Value
    }
}
Get-Process RleUsbAudio -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host 'RLE AUDIO USB test helper stopped.';
