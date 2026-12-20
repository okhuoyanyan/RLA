# RLE AUDIO 自签内核驱动（历史试验，不再作为用户交付路线）

2026-12-18 曾在本机用 **testsigning + 自签测试证书** 加载自建虚拟音频内核驱动，并验证真实环回通过。2026-12-19 用户明确不接受让用户进入测试模式，因此改用无需测试模式的 USB/IP 路线（[driver/usbip/README.md](usbip/README.md)）。本目录仅保留为开发记录和回滚参考，不要用它作为最终用户安装包。

## 历史实测（2026-12-18 重启后）

- `testsigning=Yes`，`lastBoot=12/18/2026 09:27:40`；`RleAudio` 服务 `RUNNING`。
- `ROOT\MEDIA\0000`（MEDIA）与两个音频端点 OK：`扬声器 (RLE AUDIO Virtual Audio Cable)`、`麦克风 (RLE AUDIO Virtual Audio Cable)`。
- `driver/tools/RleAudioProbe` 向 RLE AUDIO Render 播放 2 s、1 kHz、幅度 0.2 双声道正弦，从 Capture 读回 117747 帧；左右峰值均 0.2000 / 有效 RMS −17.0 dBFS / 有效 1998 ms；Goertzel 1 kHz 204.75、500 Hz 0.00。

## 来源与修改

- 复用 GitHub `JannesP/AudioMirror`（commit `a9618d1a`，MIT；衍生自 SysVAD，微软部分 MS-PL）；复制到 [rle-audio](rle-audio) 后改品牌/源码/INF：`RleAudio.sys`、`Root\RleAudio`、`RLE AUDIO Render`、`RLE AUDIO Capture`。
- 在 WDK 26100 下关闭了 `TreatWarningAsError`（旧代码的 `ExAllocatePoolWithTag` 警告）并跳过验证用 InfVerif（本机缺 x86 DLL）。
- 修改：`RingBuffer::m_BufferLock` 构造初始化；`MiniportWaveRTStream` 析构释放 `RingBuffer`；`RleAudio.inf` 友好名改 `RLE 虚拟声卡`。
- WDK 自测试证书 `WDKTestCert Administrator,134419973616049279` 安装到 LocalMachine 的 Root 与 TrustedPublisher。

## 回滚 / 清理

建议先卸载旧自签设备/驱动和测试证书，再重启：

```powershell
pnputil /remove-device "ROOT\MEDIA\0000"
pnputil /delete-driver oem13.inf /uninstall /force
pnputil /delete-driver oem15.inf /uninstall /force
bcdedit /set testsigning off
Get-ChildItem Cert:\LocalMachine\Root, Cert:\LocalMachine\TrustedPublisher |
  Where-Object Thumbprint -eq 'D21EE109F8B5D9D07093AA948FB1DABA4A8E2509' | Remove-Item
```

执行前确认 `oem*.inf` 对应 `rleaudio.inf`；不要删其他设备驱动。当前 `testsigning` 状态以 `bcdedit /enum {current}` 为准。
