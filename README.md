<div align="center">
  <img src="src/EarLab.App/Assets/RLA-256.png" width="96" height="96" alt="RLA Logo" />
  <h1>RLA · 声学工作台（RL Acoustics）</h1>
  <p>Windows 本地全链路声学工作台：耳机测量与主观调音 · 2D/3D 房间摆位与声学体检 · 免测试模式虚拟声卡接管</p>
  <p>
    <strong>.NET 10 / WPF</strong> ·
    <strong>自包含零依赖分发</strong> ·
    <strong>免测试模式 USB/IP 虚拟声卡</strong> ·
    <strong>本地优先 · 无账号 / 无遥测</strong>
  </p>
</div>

---

## 简介

**RLA**（RL Acoustics）是与 **RLP（RLPlayer）** 配套的 Windows 本地声学与调音中枢，覆盖从**测量 → 房间/耳机分析 → 直观调音 → 全局接管 Windows 声音**的完整链路：

- 面向普通玩家：不用看懂复杂频响，拖动听感拉杆、摆好房间与家具，就能得到直观建议与好听的声音；
- 面向进阶发烧友：提供专业 20 段 PEQ、时域 / CSD、ETC 回声 X 光、RT60 / T30 / C50、低频驻波热力图、等响 ABX 盲听以及 Equalizer APO / RLP 无缝互通。

---

## 核心功能

### 1. 耳机工作台
- **校准与测量**：支持标准 ARTA / REW 兼容麦克风与人工耳校准文件扣除法、气密性预检、自动音量校准与单耳/双耳同步测量。
- **多维主观听感调音台**：覆盖男/女低中高声部与肥厚/力量/清晰/齿音维度，以及鼓组、贝斯、吉他、键盘、弦乐（小/中/大提琴）、管乐等多维乐器频段拉杆；所拉即所见、所拉即所听。
- **专业 PEQ 与对比**：20 段参数均衡、左右耳独立修正、通道平衡建议、`Ctrl+Z / Ctrl+Y` 撤销重做、顶部 **A/B/C/D 即时自动保存槽**、等响对比与 ABX 盲听对比。
- **检测与导出**：客观测评向「耳机检测报告」、时域 / CSD 分析；支持导出 Equalizer APO（含双耳独立 `Channel: L/R`）、CSV 曲线、Markdown 检测报告，并支持与 **RLP** 播放器 16 组 EQ 双向互通。

### 2. 音响工作台（房间优先设计）
- **主流多声道布局**：支持 `2.0`、`2.1`、`4.0`、`4.1`、`5.1`、`7.1`、`5.1.2`、`7.1.2`、`5.1.4`、`7.1.4` 与虚拟声道映射。
- **交互式 2D 平面 + 3D 空间建模**：
  - 支持标准矩形、四种 L 型与任意自定义多边形（双击改墙长、右键改夹角/增删节点、拖拽自动正交吸附，变形时全员同步平移）；
  - 支持茶几、器材架、书桌、书架、边柜、椅子等家具建模：**4 条边与 4 个角点均可锚定对边无抖动推拉**，并支持长宽高数字直改、L 型凹角越界保护与贴墙自动吸附；
  - 书架 / 柜子 / 器材架真实参与第一反射点射线检测（书架正面标注天然散射、硬质柜面标注吸音防共振）；
  - 明确标定 **天花板吸音云** 与 **地面厚羊毛地毯 / 桌面吸音垫** 第一反射点，3D 视图自带实时 2D 投影标签与色块图例；
  - 3D 支持左键拖动物品、右键旋转、**中键平移**、滚轮缩放、耳切法地板与精确背墙剖视；「皇帝位人耳视角」支持原地转头观察。
- **一键寻优与低频热力图**：综合三角声场、SBIR 边界干涉、层高模态与 **28–95 Hz 低音炮驻波耦合评分**，实时生成联动声源位置的低频声压热力图。
- **声学体检与回声 X 光**：提供扫频倒计时与麦克风摆位指引、ETC 早期反射脉冲与回声椭圆定位、RT60 / T30 / C50、低频拖尾、吸音棉/低频陷阱改造前后裁决、功放延时速查表（天空声道按真实 3D 直线距离计算）。

### 3. RLA 虚拟声卡（免测试模式 · 全自包含）
- **零外部安装**：内置 Go 用户态 UAC1 纯播放服务端 **`RlaUsbAudio.exe`**（`RLA AUDIO USB 01`）与 **微软 WHCP 签名的 `usbip2` 纯驱动包**（`usbip2_ude` + `usbip2_filter`，仅 2.5 MB，不含第三方 GUI / 快捷方式 / 测试模式开关）。
- **一键接管**：点击「启动并接管 Windows 声音」即可自动注册内置驱动（仅首次）、后台启动 `RlaUsbAudio.exe`、挂载虚拟端点、接管 Windows 默认输出并在停止/退出时自动还原原物理 DAC。
- **8 组独立热切槽**：分区显示 **耳机工作台（A / B / C / D）** 与 **音响工作台（A / B / C / D）** 共 8 组方案，点击热切互不覆盖。
- **实时引擎与互通**：默认共享输出（稳定无爆音）、防爆软限幅器、实时立体声电平表、主增益/声道平衡、最小化系统托盘、USB DAC 热插拔自动路由，并支持一键读取 **RLP 播放器 16 组 EQ**。

---

## 开箱使用

发布目录 `dist/RLA/` 已内置：
- **.NET 10 Desktop Runtime**（Windows 11 不预装，本发布包已自包含，无需另装）；
- **内置 USB/IP 纯驱动组件**（`usbip/`，无需单独下载安装 USBip）；
- **标准目标曲线库与 OPRA 数据库**（`data/`）。

用户只需解压并双击 **`RLA.exe`** 即可使用；所有个人配置、工程与测量数据均保存在本机 `%LOCALAPPDATA%\RLA\`（无账号、无云端上传、无遥测）。

---

## 开发与构建

### 环境要求
- Windows 10/11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/)
- （可选，仅修改虚拟声卡 Go 端时需要）Go 1.24+

### 常用命令

```powershell
# 构建
dotnet build src/EarLab.App/EarLab.App.csproj -c Release

# 运行 DSP 单元测试（38 项）
dotnet test tests/EarLab.Dsp.Tests/EarLab.Dsp.Tests.csproj -c Release

# 测试并编译内置 USB/IP 纯播放服务端 RlaUsbAudio.exe
cd driver/vendor/virtual-cables/src
go test ./...
go build -ldflags "-s -w" -o ../../../tools/RlaUsbAudio/RlaUsbAudio.exe ./cmd/virtualcables

# 一键发布自包含正式版到 dist/RLA/
dotnet publish src/EarLab.App/EarLab.App.csproj -p:PublishProfile=Release
```

---

## 目录结构

```text
src/
  EarLab.Dsp/          核心 DSP、EQ 拟合、声学分析、房间几何与寻优算法
  EarLab.App/          WPF 桌面端（耳机工作台 / 音响工作台 / RLA 虚拟声卡）
tests/
  EarLab.Dsp.Tests/    DSP 与房间声学算法单元测试（xUnit）
driver/
  usbip/pkg/           微软 WHCP 签名的 usbip2 纯驱动与 CLI 组件（2.5 MB）
  tools/RlaUsbAudio/   编译后的 Go 用户态 UAC1 纯播放服务端
  vendor/virtual-cables/ 修改后的 USB/IP + UAC1 Go 源码及开源许可证
data/                  内置标准目标曲线与 OPRA 数据库
exports/RL-Icons/RLA/  RLA 官方多尺寸图标资源
```

---

## 开源组件与致谢

- **`usbip-win2`**（BSD-2-Clause）：提供微软 WHCP（经 OSSign 签名）的 `usbip2_ude` / `usbip2_filter` 内核传输驱动。
- **`Virtual-Cables`**（BSD-2-Clause）：用户态 USB/IP 与 UAC1 协议实现基础（本项目已移除录音端点收敛为纯播放并重命名为 `RLA AUDIO USB`）。
- **`Go`**（BSD-3-Clause）与 **`rsrc`**（MIT）
- **`NAudio`**（MIT）与 **`MathNet.Numerics`**（MIT）
- **`AutoEq`** 目标曲线数据（见 `data/targets/AutoEq-LICENSE.txt`）

---

## 许可证

本项目与 RLPlayer（RLP）保持一致，采用 **GPL-3.0-or-later**（GNU General Public License v3.0）开源发布，详见 [LICENSE](LICENSE)。

内含的第三方开源组件（`usbip-win2` BSD-2-Clause、`Virtual-Cables` BSD-2-Clause、`Go` BSD-3-Clause、`rsrc` MIT、`NAudio` MIT、`MathNet.Numerics` MIT 等）均与 GPL-3.0 兼容，并各自保留原版权与许可声明（详见 `driver/vendor/virtual-cables/LICENSE.txt` 与 `LICENSES/`）。
