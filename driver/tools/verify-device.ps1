# Run after reboot: verifies RLE AUDIO driver state without changing anything.
$ErrorActionPreference = 'Continue'
$boot = (Get-CimInstance Win32_OperatingSystem).LastBootUpTime
'lastBoot=' + $boot
$ts = (bcdedit /enum '{current}' | Select-String 'testsigning').Line
'testsigning=' + $ts
$dev = Get-PnpDevice -ErrorAction SilentlyContinue | Where-Object { $_.FriendlyName -match 'RLE AUDIO|RLE 虚拟声卡' }
if ($dev) { $dev | Select-Object Status,Class,FriendlyName,InstanceId,Problem | Format-Table -AutoSize } else { 'no RLE virtual audio devices' }
sc.exe query RleAudio
Get-PnpDevice -Class AudioEndpoint -ErrorAction SilentlyContinue | Where-Object { $_.FriendlyName -match 'RLE AUDIO|RLE 虚拟声卡' } | Select-Object Status,Class,FriendlyName,InstanceId | Format-Table -AutoSize
Get-PnpDeviceProperty -InstanceId 'ROOT\MEDIA\0000' -KeyName 'DEVPKEY_Device_ProblemCode' -ErrorAction SilentlyContinue | Select-Object Data | Format-List
