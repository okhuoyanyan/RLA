<div align="center">
  <img src="src/EarLab.App/Assets/RLA-256.png" width="96" height="96" alt="RLA" />
  <h1>RLA · 声学工作台</h1>
  <p>测量耳机、对比调音、优化房间摆位，让 Windows 播放的声音也能用上你的 EQ。</p>
  <p>
    <a href="https://github.com/okhuoyanyan/RLA/releases/download/v1.0.9/RLA-v1.0.9-win-x64.zip"><strong>下载 RLA 1.0.9 · Windows x64</strong></a>
    &nbsp; · &nbsp; <a href="https://github.com/okhuoyanyan/RLA/releases/latest">最新版本与校验文件</a>
    &nbsp; · &nbsp; <a href="#耳机检测报告">报告示例</a>
  </p>
  <p>Windows 10 / 11 x64　·　内置 .NET 10 桌面运行时　·　项目保存在本机</p>
</div>

## 第一次使用

从发布页下载 `RLA-v1.0.9-win-x64.zip`，完整解压后双击 `RLA.exe`。请把 `data` 和 `usbip` 两个目录留在程序旁边。耳机和音响测量可以直接使用，虚拟声卡按需启用。

| 想做什么 | 从哪里开始 |
| --- | --- |
| 看耳机的原始声音特点 | 在「耳机工作台」选择设备和校准文件，给项目填上型号，再开始测量。 |
| 用同一段音乐对比调音 | 让 A 保持原声，在 B、C 选择不同目标曲线，在 D 手动调拉条。播放时点击字母切换。 |
| 改善沙发附近的听感 | 在「音响工作台」画出房间、放好音箱和座位，选「听音区 · 5 点」，先做 3D 静音预演。 |
| 让其他播放器使用 RLA 的调音 | 进入「RLA 虚拟声卡」，选好实际出声的设备和方案，再启动接管。 |

**项目和预设**　耳机、音响工作台各有四套独立方案。新测量完成后，A/B/C/D 共用本次测量，初始都保留原声。切换时自动记住各自设置。要跨电脑使用或长期留档，请在「项目文件」中保存整个项目。

正式版的本机配置与工作进度位于 `%LOCALAPPDATA%\RLA\`。预览版使用独立目录。从预览版转到正式版时，先在预览版保存项目，再到正式版读取项目文件。

## 耳机检测报告

测量前先分清两种曲线。**校准文件**用于补偿人工耳或麦克风的测量偏差。**目标曲线**用于调音，可以留空。报告使用原机实测数据，在所选参考库里寻找最接近的曲线。切换「入耳式 / 头戴式」只影响比较结果，原测量和当前 EQ 都会保留。

| 测量方式 | 适合的设备 | 能看到什么 |
| --- | --- | --- |
| 单耳轮流测试 | 一个夹具、一路麦克风 | 按提示换边。M1 扫频保留有效脉冲时，可分析频响和 3D 瀑布图。 |
| 双耳同步测试 | 两个人工耳、两路独立输入 | 先分左右试音，排查复制通道、反接和串音，再用 M2 粉红噪声同步测量频响。M2 不生成瀑布图。 |

双耳测量完成后可自动打开报告。点击 **复制图片** 或 **复制 HTML** 即可粘贴，也能保存 PNG 长图和内嵌图片的离线 HTML。

- **频响怎么看**　图中的圆点标出一个显著峰谷。下方的数值是整段相对参考的平均偏差。程序根据峰谷宽度、方向和左右耳一致性，从调音拉条库匹配人声和乐器特点。数据充分时显示 2–4 项。
- **瀑布图怎么看**　图线越高，表示该频点在对应时刻的残留越强。记录足够时可覆盖 60 Hz–10 kHz、0–40 ms。程序会用不同时间窗和原始脉冲核对持续余振。还想查看热力图，可打开工作台的「时域 / CSD」。
- **听感如何理解**　这些描述是由测量推算的试听线索。耳塞佩戴、密封程度和人工耳都会影响结果，尤其是 8 kHz 以上。耳机余振和房间混响需要分别解读。

<details>
<summary>展开查看一张由 RLA 生成的报告（模拟数据）</summary>

<p align="center">
  <img src="docs/screenshots/headphone-report-demo.png" width="480" alt="虚构的演示耳机报告，包含频响峰谷、听感倾向、3D 瀑布图和余振解读" />
</p>
</details>

## 音响和房间

在 2D 平面图中设置墙体、家具、音箱和听音位，再切到 3D 检查耳高、音箱朝向和麦克风位置。支持矩形、L 型、自定义多边形房间及从 2.0 到 7.1.4 的多种布局。

| 测点方案 | 适用场景 | 如何使用数据 |
| --- | --- | --- |
| 单点 · 主听位 | 只有一个固定座位，或想快速比较两次摆位 | 使用主听位测量。 |
| 听音区 · 5 / 9 / 25 点 | 需要照顾头部移动范围或多张座椅 | 使用多点平均频响调音。回声和混响分析保留主听位的时间信息。 |
| 主听位 + 四角 | 排查房间角落的低频堆积 | 四角结果可分别查看，调音只使用主听位。 |

静音预演会标出麦克风位置。正式扫频从主听位开始，移动麦克风后逐点确认，失败时可以只重测当前点。完成后可结合低频驻波热力图、第一反射点、回声定位、混响和声道延时调整摆位。

## 调音、播放与虚拟声卡

- 调音台提供 62 条人声与乐器拉条、20 段参数均衡（PEQ）、左右独立修正、等响对比和 ABX 盲听。支持 `Ctrl+Z` 撤销、`Ctrl+Y` 重做。
- 可导出 CSV 频响和 Equalizer APO 配置，也可与 RLPlayer 的 16 个 EQ 槽位互通。RLPlayer 3.6.24 起支持单独写入所选 EQ 槽位，保留播放器当前的 A–D 配置组。
- 虚拟声卡可切换耳机和音响工作台的八套方案。首次启动可能需要管理员权限注册随包提供的 USB/IP 驱动。结束接管时请检查 Windows 默认输出是否已恢复到原设备。

## 从源码构建

在 Windows x64 安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)，在仓库根目录打开 PowerShell。主程序使用仓库内的 USB 音频助手和驱动文件，构建桌面端无需安装 Go。

```powershell
dotnet build EarLab.slnx -c Release
dotnet test EarLab.slnx -c Release --no-build
dotnet publish src/EarLab.App/EarLab.App.csproj -c Release -p:PublishProfile=Release
```

发布结果位于 `dist\RLA\`。测试覆盖频响、衰减、声道识别、多点测量、项目存取和播放切换。自动化测试使用离线数据，实际声卡和驱动还需在对应硬件上验证。

| 目录 | 内容 |
| --- | --- |
| `src/EarLab.App` | WPF 桌面界面、测量流程、报告绘制、播放和虚拟声卡控制 |
| `src/EarLab.Dsp` | 信号处理、曲线拟合、听感拉条、房间几何和测点规划 |
| `tests/EarLab.App.Tests`、`tests/EarLab.Dsp.Tests` | 工作台与算法测试 |
| `data` | 目标曲线库和 OPRA 数据库 |
| `driver/tools/RlaUsbAudio`、`driver/usbip/pkg` | USB 音频助手以及随包提供的 USB/IP 组件 |

## 许可证与致谢

RLA 使用 [GPL-3.0-or-later](LICENSE)。项目使用 NAudio、MathNet.Numerics、Virtual-Cables、usbip-win2、Go、rsrc 和 AutoEq 等开源成果。相关许可见 [驱动及助手许可](driver/licenses/virtual-cables) 和 [AutoEq 许可](data/targets/AutoEq-LICENSE.txt)。

瀑布图判读参考了 [REW 的窗口与时间分辨率说明](https://www.roomeqwizard.com/help/help/html/graph_waterfall.html)、[RTINGS 的耳机瀑布图对照实验](https://www.rtings.com/headphones/learn/research/csd-testing) 和 [Toole 与 Olive 的共振听感研究](https://aes.org/publications/elibrary/elibrary-page/?id=4915)。RLA 的筛选阈值用于提示值得关注的频段，无法直接判定听者能否察觉。
