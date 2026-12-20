# 校准文件使用规范（ARTA / REW）与本项目处理

日期：2026-12-16。对应校准原件：`calibration/26121302.txt`（481 点，20–20,000 Hz 两列，第二列约 −0.878…+0.647 dB，SHA-256 `DF9A363D41D686AA7337B11C6316D8FAB8A2935CF1BC956BADDD3623A142CCF2`）。

## 商家给出的信息

商家答复：该校准是 **ARTA 和 REW 通用，直接导入即可，不需要其他设置**。同时提供了官方 ARTA 教学视频（本机规划文档中也记录为 [199元人工耳 ARTA 软件耳机曲线测试教程](https://www.bilibili.com/video/BV1L3krzNE95/)，约 3 分 09 秒）。

## 视频里实际怎么用

观看该视频画面（约 00:48–01:03）确认步骤：

1. 在 ARTA 主窗口点上方麦克风图标旁的 **FR compensation**（频响补偿）。
2. 弹出 `Frequency response for compensation` 窗口，点 **Load**，文件类型选 **Text files (*.txt)**，选择两列文本 `校准.txt`，窗口里显示该频响曲线。
3. 勾选 **Use for frequency response compensation**，再点 **OK**。没有要求反转、改符号或额外设置。
4. 之后用 Sweep / smoothed FR 查看测量曲线；讲解者也提醒平滑与高频尖峰对佩戴/插入深度敏感。

视频里演示的是“校准.txt”，而本套装交付的数值文件为 `26121302.txt`；两者格式一致（频率 Hz + dB 两列、纯文本、无表头）。

## 官方文档对方向与格式的说明

### ARTA

官方手册 *ARTA Handbook Version 2.4* 第 5.3 节（PDF 第 51–52 页）：

- 补偿文件是普通 ASCII 两列：第一列频率 Hz，第二列幅值 dB；文本文件可加载（教程中直接选 *.txt）。
- **“It is important that you enter the frequency response and not the already corrected values.”** 即文件保存的是麦克风/人工耳自身的频响，不是已经反向后的修正量。
- 勾选 `Use FR Compensation` 后应用补偿；其含义是把测得的麦克风响应从结果中去掉（手册第 55–56 页也用 `Subtract Overlay` 计算并导出补偿文件）。

来源：<https://www.artalabs.hr/AppNotes/ARTA%20Handbook%20Version%202.4%20English.pdf>（本机已下载核对，2026-12-16）。

### REW

REW 官方帮助 `Cal Files Preferences` 的 *Calibration File Format* 明确写明：

> “It should contain the actual gain (and optionally phase) response of the meter or microphone at the frequencies given, **these will then be subtracted from subsequent measurements**.”

- 两列文本（空格、Tab、逗号分隔），频率 Hz、增益 dB，频率递增；可以没有表头；只读取以数字开头的行。
- `26121302.txt` 每行都是数字开头的 `频率 数值`，因此可直接被 REW 当作麦克风/表校准文件加载。
- 没有 `Sens Factor` / `Sensitivity` 行，说明它是**相对频响**校准，不提供绝对 SPL 灵敏度；本软件只做频响曲线的相对比较，正好适用。

来源：<https://www.roomeqwizard.com/help/help_en-GB/html/calfiles.html>（本机已下载核对，2026-12-16）。

## 结论与本项目的处理

1. `26121302.txt` 是 ARTA/REW 通用的两列频响校准文件，第二列是被测人工耳/麦克风链路的自身响应（dB），**直接导入**。
2. 使用时软件从测量到的原始响应中**减去**第二列：`校准后曲线 = 原始测量曲线 − 校准文件第二列`。这与 ARTA 的 FR compensation 和 REW 的 mic cal 语义一致。
3. 本项目先前默认“+ 叠加第二列”是错误的默认；现已改为固定按 ARTA/REW 标准扣除，界面不再要求用户选择方向。旧版 `+` 方向下生成的拟合与导出件已作废并重建。
4. 文件是相对频响校准，不把它当作绝对声压级或相位校准；本软件也不假设文件绑定到某具体 DAC/增益，只需按同一测量链路导入使用。
5. 用户文档与界面只保留一句：“校准文件按 ARTA/REW 规范直接导入，无需方向设置。”

## 代码位置

- `src/EarLab.App/Services/EarLabSession.cs`：`AppSettings.CalibrationInvert` 默认 `true`（`CalibrationProfile.Invert = true` 表示测量值 − 校准值），构造与载入工程时强制标准方向；旧版 SchemaVersion 1 工程迁移时重算曲线并作废旧 EQ/基准。
- `src/EarLab.App/Views/MeasurementView.xaml(.cs)`、`ProjectsView.xaml(.cs)`：移除方向切换按钮与复杂说明，只保留导入操作和简短状态。
- `src/EarLab.Dsp/Calibration.cs`：`CalibrationCurve.Apply` 在 `Invert=true` 时执行 `measured + correction × (−1)`。
