# RL 系列图标资产包（RLP / RLM / RLA）

风格：**现代磨砂玻璃光感风（Frosted Glass & Obsidian Base）**  
双击打开 [preview.html](./preview.html) 可在浏览器中一键切换深/浅背景，查看 16px～256px 全尺寸实景效果。

---

## 目录说明

每个项目目录（`RLP/`、`RLM/`、`RLA/`）内均包含完全一致的软件端 + 网页端全套文件：

| 文件名 | 用途 |
|---|---|
| `<NAME>.ico` | **Windows 软件主图标**（内嵌 16/24/32/48/64/128/256 多分辨率） |
| `<NAME>.icns` | **macOS 软件主图标**（含标准留白与柔和投影，视觉尺寸与原生 App 对齐） |
| `<NAME>-1024.png` | 高清透明圆角矩形（Squircle）母版 PNG（1024×1024） |
| `<NAME>-512.png` / `<NAME>-192.png` | Web PWA (`manifest.json`) / 应用商店 / 启动器图标 |
| `<NAME>-256.png` / `<NAME>-64.png` | 软件内 About 页、快捷方式、状态栏用图 |
| `favicon.ico` | 网页兼容 Favicon（16/32/48） |
| `favicon-32x32.png` / `favicon-16x16.png` | 现代浏览器标签页图标 |
| `apple-touch-icon.png` | iOS / iPadOS 主屏幕图标（180×180 满铺无透明角） |
| `<NAME>.svg` | 轻量纯矢量 SVG 版本（适合现代网页 Favicon、GitHub README 与后续自定义扩展） |

---

## 网页接入示例（HTML `<head>`）

以 `RLA` 为例，将对应目录中的网页图标放入站点的 `public/` 后：

```html
<link rel="icon" href="/favicon.ico" sizes="48x48" />
<link rel="icon" type="image/svg+xml" href="/RLA.svg" />
<link rel="icon" type="image/png" sizes="32x32" href="/favicon-32x32.png" />
<link rel="icon" type="image/png" sizes="16x16" href="/favicon-16x16.png" />
<link rel="apple-touch-icon" sizes="180x180" href="/apple-touch-icon.png" />
```

---

## RL 个人品牌后续扩展规范（适用于未来非音频项目）

当你未来开发新的 `RL*` 项目（例如笔记、代码工具、图片处理、AI 助手等）时，只需严格遵循以下 4 条规范即可 100% 融入同一家族：

1. **统一底板**：深曜石蓝黑渐变（`#222A3C → #141926 → #0D111A`）+ 超椭圆圆角（`n = 4.6`，约 22.5% 圆角）+ 顶部微亮玻璃内描边。
2. **统一品牌位**：左上角安全区内固定放置浅银灰几何 `RL` 标识，不改变位置与字重。
3. **单色系磨砂玻璃主体**：居中放置 1 个代表该工具核心隐喻的多层半透明立体图形（保留约 18% 四周留白）。
4. **专属色盘占位建议（避免撞色）**：
   - `RLP`（Player）：珊瑚橙红（`#FF6B5A → #D91B60`）
   - `RLM`（Music）：电光靛蓝（`#818CF8 → #38F2FF`）
   - `RLA`（Acoustics）：翠绿青光（`#6EE7B7 → #14B8A6`）
   - *未来预留建议*：琥珀金黄（效率/笔记）、紫罗兰品红（AI/创意）、钛银冰灰（底层系统/开发工具）。
