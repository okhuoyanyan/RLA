# RLE AUDIO USB：USB/IP 虚拟声卡试验（2026-12-19）

这是替代自签内核音频驱动的路线：用户态程序通过 USB/IP 导出一个标准 USB Audio Class 1.0 设备，Windows 用自带的 `usbaudio.sys` 将其枚举成普通音频端点。不安装自签内核音频驱动，**不需要 testsigning / 测试模式**。

## 已验证

- 传输驱动：官方 [usbip-win2 v0.9.8.1](https://github.com/vadimgrn/usbip-win2/releases/tag/v.0.9.8.1) 安装器 `USBip-0.9.8.1-x64.exe`（SHA-256 `38CAD6D4432B52D5BB9409D9AD03B72FDFFC4ADA4CD3A48FBECA1A2752A8518A`），Authenticode Valid（Cloudyne Systems / OSSign 开源签名计划）。
- 内核文件：`usbip2_ude.sys`、`usbip2_filter.sys` 的签名均为 **Microsoft Windows Hardware Compatibility Publisher**；`usbip2_ude`、`usbip2_filter` 服务 RUNNING。
- 虚拟设备：`driver/tools/RleUsbAudio/RleUsbAudio.exe -headless -cables 1 -buffer-ms 250`，通过 `usbip.exe attach -r 127.0.0.1 -b 1-1` 接入后，Windows 内置 `usbaudio.sys` 只枚举 **`扬声器 (RLE AUDIO USB 01)`**。UAC1 描述符已收敛为纯播放设备：移除录音实体/接口和 0x82 Capture 端点，不再暴露虚拟麦克风。
- **真实回环**：RLE AUDIO USB 播放 2 s、48 kHz、1 kHz、幅度 0.2 的双声道正弦，WASAPI loopback 读回：左右峰值均 0.2000、有效 RMS −17.0 dBFS、有效 1998 ms、1 kHz 分量 204.75（500 Hz = 0）。
- **RLE 接入**：在 RLE 的「虚拟声卡」页点击启动，状态 `接管运行中`，实际显示 `回环 2ch/48000Hz → 双声道/48000Hz · 已加载当前调音 EQ`。播放 8 s、0.05 幅度、1 kHz 测试音时，输入表 −26.0 dB（与 0.05 峰值一致）、经当前 EQ/前置/限幅后输出表 −38.3 dB。
- 停止后 Windows 默认输出已还原到物理 `USB Audio Device`。

## 用法

1. 安装官方签名的 `usbip-win2`（本机已装）。
2. 管理员 PowerShell 运行 `powershell -ExecutionPolicy Bypass -File driver/usbip/start-rle-usb-audio.ps1`。
3. 打开 RLE → 左侧「虚拟声卡」→ 在「虚拟声卡路线」二选一 → 点击「启动并接管 Windows 声音」。
   - **USB/IP 纯播放（推荐，无需测试模式）**：使用 `RLE AUDIO USB`，采集其播放端点的 WASAPI loopback。
   - **内核虚拟声卡（需测试模式）**：旧自签 RLE AUDIO 内核驱动路线，直接采集其 Capture 端点。
   路线选择保存到设置 `VirtualSoundCardRoute`（`usb` / `kernel`），两套都能自动接管/还原 Windows 默认输出，应用当前调音后送往所选真实 DAC。
4. 点「停止并还原默认」会停止路由并恢复物理 DAC。
5. 不需要虚拟声卡时（管理员）：`driver/usbip/stop-rle-usb-audio.ps1`。

## 未完成 / 限制（必须知道）

- **不是开机自启**：目前需要手动运行启动脚本（管理员）。重新登录/重启后需要再次运行。把启动/接入集成进 RLE 的一次性 UAC 助手还未实现。
- **仅播放**：不需要也不提供可靠虚拟录音。此前 Virtual-Cables 的录音端点直接采集有掉音（上游免费版旧驱动已知问题），现已在描述符层彻底移除，不参与 RLE 的任何路径。
- 上游 `Virtual-Cables`（commit `8a819c29`，2026-07 创建）自标 experimental，还很年轻；`usbip-win2` 本身是成熟项目且已有微软签名，但免费版所用的最新公开驱动就是 0.9.8.1。
- **尚未在关闭 testsigning 并重启后复验**。当前测试签名开关仍为历史自签 RLE 驱动留下的 Yes；签名校验证明 usbip 驱动是微软 WHCP 签名，不依赖测试证书，但正式结论需重启后的实测。
- 尚未测试睡眠/恢复、反复插拔/启停、长时间播放、多个应用并发和安装包在无 RLE 开发环境的普通用户机。
- 链接 URL、端口 127.0.0.1:3240 仅本机；不通过网络转发。

## 2026-12-19 爆音排查与修复

- 旧内核路线原始回环/直接 Capture：连续 20 s 1 kHz 正弦均无 1 ms 缺口、无相邻采样突变。
- 旧桥接直接 Capture → 44100→48000 重采样/20 段 EQ → 写 USB 虚拟设备：20 s 录回/独占抽头 PCM 均无缺口、无突变。
- 对物理 USB DAC：输出为共享模式时，数字回环与转接虚拟输出的实测均干净；旧默认的独占模式无法用 WASAPI 回环数字回录（返回零），且输入缓冲垫 50 ms 口径下出现 20–100 ms 的较大幅度波动。
- 修复：虚拟声卡输出模式的一次性迁移默认改为**共享输出**（`AudioOutputPolicyVersion=2`，旧默认 `BridgePreferExclusive=true` 迁移成 `false`），界面标明“共享输出（推荐 · 稳定不爆音）”；独占仅保留为带爆音风险提示的可选项。同时修正浮点采集秒数按 16-bit 计算的 2 倍虚高问题。
- 该修复来自数字可观测证据与默认策略调整；物理 DAC 独占模式的真实模拟输出无法数字复录，需用户在实际 DAC 上听感确认。

## 源码与许可证

- 修改自 [tarekwasfy01/Virtual-Cables](https://github.com/tarekwasfy01/Virtual-Cables) commit `8a819c29971d30a73955178ac8a3aac00b1a5230`（BSD-2-Clause，Copyright (c) 2026, Tarek Wasfy and AI）。源码副本在 `driver/vendor/virtual-cables/`，许可在 `LICENSE.txt` 与 `LICENSES/`；分发 `RleUsbAudio.exe` 时需附上这些声明。
- 本仓库修改：USB 产品/序列字符串与厂商描述符改为 RLE AUDIO USB/RLE；移除 UAC1 录音路径、保留纯播放描述符；`-headless` 本地集成模式（不打开 GUI）；可选环境变量 `RLE_USB_AUDIO_DUMP` 把写入设备的原始 S16LE PCM 抽头用于诊断。未改上游 USB/IP 协议。RLE 侧接入见 `src/EarLab.App/Services/EarLabSession.cs`、`src/EarLab.App/Views/BridgeView.xaml.cs`。
- 传输驱动 `usbip-win2` 为 BSD-2-Clause；随其官方安装器分发时保留其许可与署名。该驱动通过 OSSign（开源签名倡议）获得微软 WHCP 签名，并非我们自行签名。

## 复验

- `dotnet run --project driver/tools/RleAudioProbe -- --name "RLE AUDIO USB" --loopback`（V `--soft`、`--warmup 4000` 可换幅度/等待）。
- `dotnet run --project driver/tools/RleAudioProbe -- --default` 看 Windows 默认播放端点、音量与静音。
- 驱动文件签名：`Get-AuthenticodeSignature` 查 `C:\Windows\System32\DriverStore\FileRepository\usbip2_*\*.sys`。