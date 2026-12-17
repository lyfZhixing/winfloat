<p align="center">
  <strong>简体中文</strong> | <a href="README.en.md">English</a> | <a href="README.zh-TW.md">繁體中文</a> | <a href="README.ja.md">日本語</a> | <a href="README.ko.md">한국어</a>
</p>

# WinFloat

**WinFloat** 是一款面向 Windows 10/11 的轻量级置顶悬浮视窗工具，可将任意窗口或窗口内的局部区域变成独立、无边框、圆角、可实时刷新的画中画悬浮窗（基于 `Windows.Graphics.Capture` + `Win2D` 硬件零拷贝渲染）。

<p align="center">
  <a href="https://www.bilibili.com/video/BV1XdC1zCE6z" target="_blank">
    <img src="https://img.shields.io/badge/Bilibili-%E8%A7%82%E7%9C%8B%E4%BB%8B%E7%BB%8D%E8%A7%86%E9%A2%91-FB7299?style=for-the-badge&logo=bilibili&logoColor=white" alt="观看 B 站介绍视频" />
  </a>
</p>

<p align="center">
  <a href="https://www.bilibili.com/video/BV1XdC1zCE6z" target="_blank">
    <img src="docs/assets/winfloat-01-hero-overview.gif" alt="WinFloat 悬浮画中画概览（点击前往 B 站观看完整介绍视频）" width="800" />
  </a><br/>
  <sub>▶ <a href="https://www.bilibili.com/video/BV1XdC1zCE6z" target="_blank">点击前往 B 站观看 WinFloat 完整功能介绍视频（BV1XdC1zCE6z）</a></sub>
</p>

---

## 动画演示

| 极速框选 · 全屏选区遮罩 | 后台保活 · 告别静帧截图 |
| :---: | :---: |
| <img src="docs/assets/winfloat-02-region-picker.gif" alt="极速框选局部区域" width="400" /> | <img src="docs/assets/winfloat-03-keepalive-vs-freeze.gif" alt="后台保活防静帧对比" width="400" /> |
| `Ctrl+Shift+F` 拖拽抠图 · 8 向手柄微调 · `16:9` 锁定 | 双模式后台保活（现代窗口边缘收纳 / 传统 GDI 屏内沉底） |

| 真透明 & 一键唤醒源窗 | 多 Agent 盯屏 & 老板键 |
| :---: | :---: |
| <img src="docs/assets/winfloat-04-opacity-and-wake.gif" alt="纯内容真透明与双击唤醒" width="400" /> | <img src="docs/assets/winfloat-05-multi-agent-bosskey.gif" alt="多悬浮窗并行盯屏与老板键" width="400" /> |
| `Ctrl+滚轮` 纯内容真透明 · 双击直达/收回源窗口 | 多浮窗独立 `CanvasDevice` · 1–240 FPS · `Ctrl+Shift+H` |

<p align="center">
  <img src="docs/assets/winfloat-06-tech-architecture.gif" alt="WinFloat 原生零拷贝技术架构" width="680" /><br/>
  <sub>原生零拷贝架构：.NET 10 + WinUI 3 + WGC + Win2D · 5 国语言 · GitHub / Gitee 双源可选更新</sub>
</p>

---

## 核心功能

- **任意窗口 / 局部区域框选与微调**：按下快捷键进入全屏选区，单击直接捕获整个窗口，按住拖拽镂空框选局部区域，并支持 8 向手柄拖拽、方向键像素微调与 `16:9` 比例锁定，全面适配高分屏 / 多显示器不同 DPI。
- **多悬浮窗共存 & 硬件零拷贝**：每个悬浮窗独立 `CanvasDevice` 渲染，多浮窗自动平铺不重叠，支持无边框圆角置顶与跨虚拟桌面显示。
- **交互模式（实验性 · 键鼠与中文输入法转发）**：开启交互模式后，可直接在悬浮窗内点击、滚动、复制粘贴与打字（支持微软输入法、微信输入法等 TSF 中文输入法），无需切回源窗口。该功能目前处于实验阶段，可能与部分程序不兼容。
- **后台保活（收纳源窗口）**：一键将源窗口无损收纳至屏幕边缘（隐藏任务栏图标且保持活跃渲染，兼容记事本、VS Code 等带 DWM 边框窗口），避免遮挡、最小化或切换虚拟桌面时画面静帧；异常退出后下次启动自动归位，并按应用记住偏好。
- **帧率同步与自定义 FPS**：支持 **同步源窗口帧率（跟随源 1:1 渲染）**、预设档位（1 / 5 / 15 / 30 / 60 / 120 fps）及 **1–240 fps 自定义填写**，帧率按钮支持鼠标滚轮快切。
- **真透明内容显示**：`Ctrl + 滚轮` 或顶栏滑块实时调节 20%–100% 纯内容透明度（真正穿透显示底层窗口，悬浮工具栏保持清晰可读）。
- **多语言与一键更新**：内置简体中文、繁體中文、English、日本語、한국어 五种语言（首次运行可选，设置中随时切换），并支持 Gitee / GitHub 双源自动检查与一键在线更新。

---

## 快速用法

| 操作 | 说明 |
| --- | --- |
| `Ctrl + Shift + F` | 进入选窗 / 拖拽框选模式（`Esc` 或右键取消，选区后可拖动/缩放/按 `Enter` 确认） |
| `Ctrl + Shift + H` | 老板键：一键隐藏 / 显示全部悬浮窗（隐藏时自动暂停采集省电） |
| 按住左键拖动悬浮窗 | 移动悬浮窗位置（交互模式下可拖动顶部工具栏移动） |
| 拖拽悬浮窗四边 / 四角 | 锁定宽高比等比例缩放 |
| `Ctrl + 鼠标滚轮` | 实时调节悬浮窗纯内容透明度（20%–100%） |
| 点击顶栏帧率按钮 / 滚轮滚动 | 切换「同步源窗口」、预设档位或输入 `1–240` 自定义 FPS |
| 点击顶栏 ⚡ 图标 / 右键菜单 | 开启 / 关闭「后台保活（收纳源窗口）」 |
| 点击顶栏 🖱 图标 / 右键菜单 | 开启 / 关闭「交互模式（转发键鼠与输入法输入）」 |
| **双击悬浮窗画面** / 点击左下角徽标 | 一键唤醒源窗口，再次双击可重新收回后台 |
| 右键悬浮窗 / 系统托盘图标 | 调整圆角、重置 1:1 尺寸、切换语言/主题、检查更新与偏好设置 |

---

## 运行环境与使用方式

- **系统要求**：Windows 10 (19041+) / Windows 11 (x64)
- **直接运行（零依赖）**：前往 [GitHub Releases](https://github.com/lyfZhixing/winfloat/releases) 或 [Gitee Releases](https://gitee.com/lyfZhixing/winfloat/releases) 下载最新独立版压缩包（已内置 .NET 10 与 Windows App SDK 运行时），解压后直接运行 `WinFloat.App.exe` 即可（程序常驻系统托盘，无需额外安装运行环境）。
- **从源码构建**（需安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)）：
  ```powershell
  dotnet publish src/WinFloat.App/WinFloat.App.csproj -c Release -r win-x64 --self-contained true -p:Platform=x64
  ```

---

## 已知说明

- **交互模式（实验阶段）**：交互模式目前仍处于实验阶段，依赖跨窗口消息转发，可能与部分自绘框架、游戏、反作弊或特殊权限程序不兼容。
- **管理员权限窗口**：受 Windows UIPI 安全机制限制，普通权限运行的 WinFloat 无法捕获、转发输入或后台收纳以管理员身份运行的窗口（如需支持，请以管理员身份运行 WinFloat）。
- **更多设计细节**：参见 [DESIGN.md](DESIGN.md)。
