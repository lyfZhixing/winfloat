# WinFloat for Windows — 产品规格、系统架构与 UI 交互开发文档

> **文档用途**：本规格书面向 AI Coding Agent 与 Windows 客户端开发者，提供可直接落地的产品背景、技术选型、分层架构、核心接口契约、Win32/WGC 底层约束、现代化 UI 交互规范与分阶段实施清单。阅读本文档后可直接初始化工程并按 Milestone 推进编码。
>
> **来源**：https://share.gemini.google/rgysJ99x99F0
>
> **已确认决策（2026-12-11 对齐）**：
> - **UI 框架**：WinUI 3 + Win2D（修正原标题误写 `WPF` 的问题）
> - **目标框架**：`net10.0-windows10.0.19041.0`（直接匹配本机 `.NET SDK 10.0.404`）
> - **项目命名**：统一使用 `WinFloat`（原文档代号 `FloatView`，配置路径 `%LocalAppData%\WinFloat\settings.json`）
> - **解决方案结构**：4 个项目（`WinFloat.Core` / `WinFloat.Interop` / `WinFloat.Rendering` / `WinFloat.App`），采集实现放在 `WinFloat.Rendering`
> - **跨虚拟桌面**：`WS_EX_TOOLWINDOW` + `IVirtualDesktopPinnedApps` COM（带版本检测与静默回退，默认方案）

## 1. 项目背景与产品定位

### 1.1 核心痛点

在多 AI Coding Agent 并行开发（如同时运行多个 Codex、Claude Code、Cursor、终端构建/测试任务或长耗时脚本）的日常工作流中，开发者面临高频的「状态观测割裂」问题：

- **频繁切换打断心流**：需要反复 `Alt + Tab` 或切换虚拟桌面，只为确认某个 Agent 是否执行完毕、是否卡在工具审批/确认弹窗、或是否出现报错。
- **窗口空间利用率低**：直接分屏会把完整 IDE/终端的侧边栏、菜单栏都摊在屏幕上，真正需要盯着的往往只是**输出日志区、进度条或确认卡片**这一小块区域。
- **现有 Windows 工具体验粗糙**：PowerToys 的 *Crop and Lock* 带有笨重的原生标题栏、无法调节内容透明度、不支持帧率控制与定格冻结、且缺乏多悬浮窗统一管理与跨虚拟桌面常驻体验。

### 1.2 产品目标

构建一款面向 Windows 10/11 的**原生级、现代化画中画（Picture-in-Picture）悬浮观测工具（项目代号：FloatView）**。核心体验对标 macOS 平台的 iFloat，并针对 Windows 多 Agent 盯屏场景深度优化：

- **任意局部画中画**：将任意窗口或窗口内的特定区域（如单个 Agent 的任务输出区）变成独立、轻量、置顶且跨虚拟桌面的悬浮视窗。
- **看时隐形、调时直达**：常态观看下无标题栏、无边框、支持仅内容半透明叠放；鼠标悬停才平滑淡入现代化 Fluent 胶囊工具栏。
- **极致低性能开销**：全链路基于 `Windows.Graphics.Capture` (WGC) + `Win2D` (Direct3D 11) 硬件零拷贝，支持 **1 / 5 / 15 / 30 / 60 fps** 独立限帧——同时盯 4–5 个 Agent 窗口（设为 1–5 fps）对 CPU/GPU 几乎无感。
- **只读观测边界**：画中画专注于「观看 + 快捷回跳源窗口」，不侵入源进程窗口树（避免 Reparent 模式引发 Electron/UWP 白屏或崩溃），保证 100% 稳定。

### 1.3 MVP 范围与扩展路线

| 阶段 | 包含功能 | 核心目标 |
| --- | --- | --- |
| **Phase 1 (MVP — 本期开发)** | 系统托盘常驻、全局快捷键、全屏透明选窗/拉框遮罩、Window 与 Region 捕获模式、无边框圆角悬浮窗、独立置顶与跨虚拟桌面、5 档帧率与暂停冻结、纯内容透明度、悬停胶囊工具栏、等比缩放、双击跳回源窗口、全局一键显隐（老板键）、JSON 配置持久化 | 跑通多 Agent 盯屏的完整高频闭环，达到日常主力可用水准 |
| **Phase 2 (预留扩展)** | Display（整块显示器）捕获模式、点击穿透（Click-through）、DWM Thumbnail 超低功耗后端、多悬浮窗工作区预设保存、右键快捷截屏/OCR、区域动态微调 | 依托 `ICaptureSource` 抽象平滑扩展，不重构核心代码 |

## 2. 技术选型与工程环境

### 2.1 技术栈清单

| 层级 | 选型 | 选型理由 |
| --- | --- | --- |
| **运行时与语言** | `.NET 10` / `C# 14` | 现代语法、性能优异、与 WinRT/Win32 互操作生态完善 |
| **UI 框架** | `WinUI 3` (`Microsoft.WindowsAppSDK 1.6+`) | Windows 未来主力原生 UI 框架；原生 Fluent Design 质感（Acrylic 亚克力、圆角、平滑过渡动效）；**无 WPF 空域问题（Airspace Issue）**，悬停工具栏可直接叠加在 GPU 视频层上方 |
| **画面捕获** | `Windows.Graphics.Capture` (WGC) | Win10 1903+ 原生支持，可捕获被遮挡窗口（未最小化），直接输出 Direct3D 11 Surface，无额外驱动依赖 |
| **GPU 渲染管线** | `Microsoft.Graphics.Win2D` (`1.3+`) | 底层为 Direct3D 11 + Direct2D；`CanvasDevice` 可直接作为 `IDirect3DDevice` 传入 WGC 做零拷贝；内置高质量硬件缩放、源区域裁剪与内容透明度合成，省去手写 HLSL Shader 与 DXGI SwapChain 样板代码 |
| **系统托盘** | `H.NotifyIcon.WinUI` (`2.*`) | 成熟的 WinUI 3 托盘图标与上下文菜单方案，支持无主窗口后台驻留 |
| **窗口增强** | `WinUIEx` (`2.*`) + 原生 Win32 P/Invoke | 简化 `WindowMessageMonitor`（拦截 `WM_SIZING`）、窗口句柄与扩展样式控制 |
| **全屏拉框遮罩** | 原生 Win32 分层窗口 (`WS_EX_LAYERED`) + GDI+ / D2D | 绕开 WinUI 3 原生 `Window` 不易实现全屏逐像素透明遮罩的历史痛点，毫秒级弹出、跨多屏无缝覆盖 |

### 2.2 系统要求与 `.csproj` 基准配置

- **最低系统版本**：Windows 10 Version 1903 (Build 18362) 及以上（推荐 Windows 11，支持隐藏黄色捕获边框与原生圆角）。
- **分发模式**：Unpackaged（`WindowsPackageType=None`），便于开发调试及后续绿色包/安装包分发。

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net10.0-windows10.0.19041.0</TargetFramework>
    <TargetPlatformMinVersion>10.0.19041.0</TargetPlatformMinVersion>
    <RootNamespace>WinFloat.App</RootNamespace>
    <ApplicationManifest>app.manifest</ApplicationManifest>
    <Platforms>x64;ARM64</Platforms>
    <RuntimeIdentifiers>win-x64;win-arm64</RuntimeIdentifiers>
    <UseWinUI>true</UseWinUI>
    <WindowsPackageType>None</WindowsPackageType>
    <WindowsAppSDKSelfContained>false</WindowsAppSDKSelfContained>
    <EnableMsixTooling>false</EnableMsixTooling>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Microsoft.WindowsAppSDK" Version="1.6.250205002" />
    <PackageReference Include="Microsoft.Graphics.Win2D" Version="1.3.2" />
    <PackageReference Include="H.NotifyIcon.WinUI" Version="2.3.0" />
    <PackageReference Include="WinUIEx" Version="2.5.1" />
  </ItemGroup>
</Project>
```

### 2.3 强制 DPI 清单配置 (`app.manifest`)

必须显式声明 **Per-Monitor V2**，否则在多显示器混合缩放（如 150% + 100%）下，拉框选区与目标窗口裁剪坐标必然错位：

```xml
<application xmlns="urn:schemas-microsoft-com:asm.v3">
  <windowsSettings>
    <dpiAware xmlns="http://schemas.microsoft.com/SMI/2005/WindowsSettings">true/pm</dpiAware>
    <dpiAwareness xmlns="http://schemas.microsoft.com/SMI/2016/WindowsSettings">PerMonitorV2</dpiAwareness>
  </windowsSettings>
</application>
```

## 3. 系统架构设计

### 3.1 四层解耦架构图

核心设计原则：**UI 外壳层不碰 WGC/D3D11 细节，采集层不感知窗口 UI，所有多实例状态由编排层统一管理**。

```mermaid
flowchart TB
    subgraph UI["UI 外壳层 (FloatView.App)"]
        Tray["TrayHost (托盘常驻与全局菜单)"]
        Picker["RegionPickerOverlay (Win32 全屏透明选区遮罩)"]
        FloatWin["FloatingViewWindow (WinUI 3 无边框悬浮窗 + 悬停工具栏)"]
        SettingsWin["SettingsWindow (可选设置页)"]
    end

    subgraph Orchestration["应用编排层 (FloatView.Core)"]
        SessionMgr["FloatingSessionManager (多实例管理 / 错位排布 / BossKey)"]
        Session["FloatingSession (单悬浮窗状态机与生命周期)"]
        HotkeySvc["GlobalHotkeyService (全局热键注册与路由)"]
        ConfigStore["SettingsStore (settings.json 持久化)"]
    end

    subgraph Capture["采集抽象层 (FloatView.Capture)"]
        ICap["ICaptureSource (统一采集接口)"]
        WgcWin["WgcWindowCaptureSource (MVP: 窗口与区域裁剪)"]
        WgcMon["WgcMonitorCaptureSource (Phase 2: 整屏采集)"]
        DwmSrc["DwmThumbnailSource (Phase 2: 极低功耗后端)"]
    end

    subgraph Platform["渲染与系统底层 (FloatView.Rendering & Interop)"]
        SharedDev["SharedGraphicsDevice (全局共享 CanvasDevice 单例)"]
        Renderer["Win2DSwapChainRenderer (裁剪 / 缩放 / 透明度 / 冻结)"]
        Win32["Win32WindowHelper (置顶 / 跨桌面 / 防套娃 / 锁比例 / 窗口嗅探)"]
    end

    Tray --> SessionMgr
    HotkeySvc --> Picker
    HotkeySvc --> SessionMgr
    Picker --> Win32
    Picker --> SessionMgr
    SessionMgr --> Session
    SessionMgr --> ConfigStore
    Session --> FloatWin
    Session --> ICap
    FloatWin --> Renderer
    FloatWin --> Win32
    ICap -.-> WgcWin
    ICap -.-> WgcMon
    ICap -.-> DwmSrc
    WgcWin --> SharedDev
    Renderer --> SharedDev
```

### 3.2 推荐解决方案目录结构

```text
FloatView/
├── FloatView.sln
└── src/
    ├── FloatView.Core/
    │   ├── Models/
    │   │   ├── CaptureMode.cs              # Window / Region / Display
    │   │   ├── SourceState.cs              # Active / Minimized / Closed / AccessDenied
    │   │   ├── NormalizedRect.cs           # 0.0~1.0 归一化裁剪矩形
    │   │   ├── FloatingViewOptions.cs      # 单视图配置（Fps, Opacity, TopMost, AllDesktops, CornerRadius）
    │   │   ├── SelectionResult.cs          # 选区遮罩返回结果（Hwnd, Mode, CropRect, PhysicalSize）
    │   │   └── AppSettings.cs              # 全局配置与快捷键映射
    │   ├── Abstractions/
    │   │   ├── ICaptureSource.cs           # 采集源核心抽象接口
    │   │   ├── ICaptureSourceFactory.cs    # 采集源工厂（便于扩展不同后端）
    │   │   └── ISettingsStore.cs
    │   └── Services/
    │       ├── FloatingSession.cs          # 单个悬浮窗的生命周期与状态协调
    │       ├── FloatingSessionManager.cs   # 多实例集合、错位算法、全部显隐
    │       └── JsonSettingsStore.cs
    ├── FloatView.Interop/
    │   ├── NativeMethods.cs                # User32 / Dwmapi / Shcore P/Invoke 声明
    │   ├── Win32WindowHelper.cs            # 置顶、跨桌面、防套娃、回跳源窗、DPI 坐标换算
    │   ├── WindowEnumerator.cs             # 光标下有效顶层窗口嗅探（排除自身与系统不可见壳窗）
    │   ├── AspectRatioSizer.cs             # WM_SIZING 严格等比缩放算法
    │   ├── GlobalHotkeyService.cs          # RegisterHotKey 隐藏消息窗口封装
    │   └── RegionPickerOverlay.cs          # 原生 Win32 Layered Window 全屏透明拉框选区
    ├── FloatView.Rendering/
    │   ├── SharedGraphicsDevice.cs         # 全局 CanvasDevice 单例与 DeviceLost 重建
    │   ├── WgcWindowCaptureSource.cs       # WGC 窗口捕获、帧率节流、暂停、Win11 去黄框
    │   └── Win2DSwapChainRenderer.cs       # 绑定 CanvasSwapChainPanel，执行零拷贝裁剪渲染
    └── FloatView.App/
        ├── App.xaml / App.xaml.cs          # 启动初始化（无主窗口，仅拉起 TrayHost）
        ├── app.manifest                    # PerMonitorV2 DPI 清单
        ├── Tray/
        │   └── TrayHost.cs                 # H.NotifyIcon 托盘图标与动态菜单构建
        ├── Views/
        │   ├── FloatingViewWindow.xaml     # 无边框圆角悬浮窗 + 悬停胶囊工具栏 + 状态角标
        │   ├── FloatingViewWindow.xaml.cs
        │   └── SettingsWindow.xaml         # 轻量设置窗口（快捷键、默认帧率、自启、主题）
        └── Assets/
            └── app.ico
```

## 4. 核心接口契约与底层实现规范

### 4.1 核心数据模型与接口 (`FloatView.Core`)

```csharp
namespace FloatView.Core.Models;

public enum CaptureMode
{
    Window,
    Region,
    Display // Phase 2
}

public enum SourceState
{
    Active,
    Minimized,
    Closed,
    AccessDenied
}

/// <summary>相对于目标窗口内容尺寸的归一化裁剪区域（取值范围 0.0 ~ 1.0）</summary>
public readonly record struct NormalizedRect(double X, double Y, double Width, double Height)
{
    public static NormalizedRect Full => new(0, 0, 1, 1);

    public NormalizedRect Clamp()
    {
        var x = Math.Clamp(X, 0.0, 1.0);
        var y = Math.Clamp(Y, 0.0, 1.0);
        var w = Math.Clamp(Width, 0.01, 1.0 - x);
        var h = Math.Clamp(Height, 0.01, 1.0 - y);
        return new(x, y, w, h);
    }
}

public sealed class FloatingViewOptions
{
    public int TargetFps { get; set; } = 15;             // 1, 5, 15, 30, 60（多 Agent 场景默认 15fps 最均衡）
    public float ContentOpacity { get; set; } = 1.0f;    // 0.20f ~ 1.0f，仅作用于画面纹理层
    public bool IsAlwaysOnTop { get; set; } = true;
    public bool ShowOnAllDesktops { get; set; } = true;
    public bool IsPaused { get; set; } = false;
    public int CornerRadius { get; set; } = 10;          // 0 / 6 / 10 / 16
}

public sealed record SelectionResult(
    nint TargetHwnd,
    string SourceTitle,
    CaptureMode Mode,
    NormalizedRect CropRect,
    int InitialPhysicalWidth,
    int InitialPhysicalHeight);
```

```csharp
namespace FloatView.Core.Abstractions;

using Microsoft.Graphics.Canvas;
using Windows.Graphics;
using FloatView.Core.Models;

public interface ICaptureSource : IDisposable
{
    nint TargetHwnd { get; }
    string SourceTitle { get; }
    int TargetFps { get; set; }
    bool IsPaused { get; set; }
    NormalizedRect CropRect { get; set; }
    SourceState State { get; }

    /// <summary>
    /// 回调在 WGC 后台线程触发，bitmap 仅在回调同步执行期间有效，不可跨异步持有。
    /// </summary>
    event Action<CanvasBitmap, SizeInt32>? FrameReady;
    event Action<SourceState>? StateChanged;

    void Start();
    void Stop();
}
```

### 4.2 WGC 采集与 Win2D 零拷贝渲染的关键约束

Agent 在实现 `FloatView.Rendering` 时必须严格遵守以下 5 条工程铁律：

1. **全局单 `CanvasDevice` 共享**：所有 `WgcWindowCaptureSource` 和 `Win2DSwapChainRenderer` 共用 `SharedGraphicsDevice.Instance.Device`（通过 `CanvasDevice.GetSharedDevice()` 获取），避免多悬浮窗重复创建 D3D11 Device 造成显存飙升。
2. **`FrameArrived` 必须无条件取出并释放帧**：
   - 即使 `IsPaused == true` 或当前距离上一帧未达到 `1000.0 / TargetFps` 间隔，也**必须**执行 `using var frame = sender.TryGetNextFrame();` 后再 `return`。如果不取帧，WGC 内部 2 帧缓冲池会立刻堵死，恢复后无法继续出帧。
3. **动态尺寸与最小化处理**：
   - 当 `frame.ContentSize != _lastSize` 且宽高均 `> 0` 时，调用 `_framePool.Recreate(...)` 同步重建帧池。
   - 定期（或监听 WinEventHook `EVENT_SYSTEM_MINIMIZESTART` / `EVENT_SYSTEM_MINIMIZEEND`）检测 `IsIconic(TargetHwnd)`，源窗口最小化时触发 `StateChanged(SourceState.Minimized)`，同时渲染器**停止刷新 SwapChain，保留最后一帧画面**。
4. **Win11 去黄框与去光标**：
   - 启动 Session 前检查 `ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsBorderRequired")`，若存在则设 `session.IsBorderRequired = false`。
   - 默认设 `session.IsCursorCaptureEnabled = false`，避免源窗口里的鼠标指针干扰观测。
5. **纯内容透明度渲染**：
   - 绝不使用 `WS_EX_LAYERED` 或整个 Window 的 Opacity 来做内容透明（那会让悬停工具栏一起变透明导致看不清）。
   - 透明度由 `Win2DSwapChainRenderer` 在 `ds.DrawImage(bitmap, dstRect, srcRect, contentOpacity, CanvasImageInterpolation.HighQualityCubic)` 中直接作为绘制参数传入，背景清屏使用 `Colors.Transparent`（配合窗口底色半透明亚克力或深色微透底板）。

### 4.3 Win32 窗口能力与消息拦截规范 (`FloatView.Interop`)

每个 `FloatingViewWindow` 创建并拿到 `hwnd` 后，需按序应用以下 Win32 特性：

| 特性 | 实现方式 | 说明与注意事项 |
| --- | --- | --- |
| **无边框 + 置顶** | `AppWindow.Presenter` 转为 `OverlappedPresenter`，调用 `SetBorderAndTitleBar(false, false)`，`IsResizable = true`，`IsAlwaysOnTop = options.IsAlwaysOnTop` | 保留原生边缘缩放能力，同时彻底去掉标题栏 |
| **跨所有虚拟桌面 + 隐藏任务栏** | `SetWindowLongPtr(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TOOLWINDOW)`；关闭跨桌面时移除 `WS_EX_TOOLWINDOW`（或使用 `IVirtualDesktopPinnedApps`） | 原网页表格中因 `|` 字符导致渲染拆列，语义为按位或 `WS_EX_TOOLWINDOW` |
| **防递归套娃** | `SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE)` (`0x00000011`) | 悬浮窗自身和拉框遮罩均需调用，防止捕获屏幕/窗口时拍到自己 |
| **Win11 圆角** | `DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ...)` | 跟随用户圆角选项（直角 / 小圆角 / 默认圆角） |
| **严格等比缩放** | `WinUIEx.WindowMessageMonitor` 监听 `WM_SIZING` (`0x0214`) | 根据当前裁剪区 `aspect = srcW / srcH` 修正 `LPARAM` 指向的 `RECT`：拖动左右边时修正高度，拖动上下边或四角时按主导边联动修正另一边，并限制最小尺寸（如最小宽 160px / 最小高 90px） |
| **任意处拖动** | 当指针在画布非按钮区域按下左键时，调用 `ReleaseCapture()` + `SendMessage(hwnd, WM_NCLBUTTONDOWN, HTCAPTION, 0)` | 原生拖动体验，自带系统多屏 DPI 自动适配，比手动算鼠标偏移平滑得多 |
| **回跳源窗口** | `if (IsIconic(srcHwnd)) ShowWindow(srcHwnd, SW_RESTORE); SetForegroundWindow(srcHwnd);` | 双击悬浮窗标题栏或点击「源已最小化」徽章时触发 |

### 4.4 跨多屏物理坐标 -> 窗口归一化裁剪坐标换算规则

`RegionPickerOverlay` 覆盖整个虚拟桌面（`GetSystemMetrics(SM_XVIRTUALSCREEN / SM_YVIRTUALSCREEN / SM_CXVIRTUALSCREEN / SM_CYVIRTUALSCREEN)`），全部使用**物理像素**：

1. 用户在屏幕上拉出物理矩形 `selRect`（确保 `Left < Right` 且 `Top < Bottom`）。
2. 取 `selRect` 中心点 `centerPt`，用 `WindowEnumerator` 查找该点下方最顶层的**有效用户窗口 `targetHwnd`**（排除本进程所有窗口、不可见窗口、`DWMWA_CLOAKED != 0` 的后台虚拟桌面窗口、以及 `Progman`/`WorkerW` 桌面底层窗口）。
3. 调用 `DwmGetWindowAttribute(targetHwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT winRect)` 获取源窗口不含不可见阴影的真实物理边界（比 `GetWindowRect` 准确得多）。
4. 将 `selRect` 与 `winRect` 求交集得到 `clippedRect`，计算归一化坐标：
   - `X = (clippedRect.Left - winRect.Left) / (double)winRect.Width`
   - `Y = (clippedRect.Top - winRect.Top) / (double)winRect.Height`
   - `Width = clippedRect.Width / (double)winRect.Width`
   - `Height = clippedRect.Height / (double)winRect.Height`
5. 调用 `.Clamp()` 防止越界。

## 5. 现代化 UI 与交互设计规范

### 5.1 整体视觉语言

- **风格定位**：原生 **Windows 11 Fluent Design**，克制、现代、低视觉噪音，默认跟随系统深浅色模式（支持在设置中手动切换 Light / Dark / System）。
- **材质与圆角**：悬停胶囊工具栏与状态角标使用 `AcrylicBackgroundFillColorDefaultBrush`（毛玻璃亚克力材质）+ `1px` 微弱描边（`CardStrokeColorDefaultBrush`），悬浮窗默认圆角 `10px`，工具栏胶囊圆角 `8px`。
- **图标体系**：统一使用 Windows 11 原生 `Segoe Fluent Icons`（`FontIcon`），无需引入额外图标库。
- **动效节奏**：悬停淡入 `120ms`（EaseOut），淡出 `180ms`（EaseIn）；所有开关状态变化均带清晰的视觉高亮（如置顶激活、暂停冻结高亮为琥珀色/主题色）。

### 5.2 核心交互状态机

```mermaid
stateDiagram-v2
    [*] --> TrayIdle: 程序启动（托盘静默驻留）
    TrayIdle --> Picking: 按全局快捷键 / 点托盘新建
    Picking --> TrayIdle: 按 Esc 或右键取消
    Picking --> WatchingIdle: 单击选窗 或 拖拽拉框确认

    state FloatingView {
        WatchingIdle --> WatchingHover: 鼠标移入 (延迟 100ms)
        WatchingHover --> WatchingIdle: 鼠标移出 (延迟 200ms)
        WatchingHover --> PausedFrozen: 点击暂停 / 快捷键
        PausedFrozen --> WatchingHover: 点击恢复
        WatchingIdle --> SourceDegraded: 源窗口最小化 / 关闭
        SourceDegraded --> WatchingIdle: 源窗口恢复
    }

    FloatingView --> TrayIdle: 关闭最后一个悬浮窗
```

### 5.3 五大界面详细交互规格

#### 界面 1：全屏透明选区遮罩 (`RegionPickerOverlay`)

- **视觉表现**：
  - 覆盖所有显示器的半透明暗色遮罩（`rgba(0, 0, 0, 0.22)`）。
  - 光标移过任意窗口时，实时用 `2px` 系统强调色（Accent Color）虚线/实线框高亮该窗口边界，并在框体左上角浮现一个小巧的胶囊标签显示窗口标题（如 `Zed — shenbi-gateway`、`Windows Terminal`）。
  - 拖拽拉框时，选区内部**完全镂空透明**（保持 100% 原画面清晰度），四周保持暗色遮罩，选区右下角实时显示物理像素尺寸（如 `420 × 260`）。
  - 屏幕顶部中央浮现极简一行操作提示：`单击选择窗口 · 拖拽框选区域 · Esc / 右键取消`。
- **交互规则**：
  - 鼠标移动距离 `< 8px` 即松手：判定为**单击**，直接以 `Window` 模式捕获高亮窗口。
  - 拖拽矩形宽高均 `>= 40px` 后松手：判定为**拉框**，立即以 `Region` 模式创建悬浮窗并自动绑定中心点下方窗口。
  - 拖拽矩形过小（`< 40px`）：视为误操作，忽略并保持在选区模式。
  - 按 `Esc` 或点击鼠标右键：立即关闭遮罩，恢复原状。

#### 界面 2：悬浮画中画窗口 (`FloatingViewWindow`)

- **初始尺寸与多窗自动错位**：
  - 新建悬浮窗的默认宽度取 `Math.Clamp(选区逻辑宽度, 240, 480)`，高度按选区严格等比计算。
  - 若屏幕上已存在其他悬浮窗，新窗口自动在上一个活跃悬浮窗的右下角错位偏移 `(+28px, +28px)`（超出当前显示器工作区时回绕到左上角安全区），方便同时排布多个 Agent 观测窗。
- **常态（Idle）**：
  - 画面 100% 铺满圆角容器，**零标题栏、零边框、零常驻按钮**。
  - 四边与四角保留 `6px` 隐形缩放热区。
- **悬停（Hover）**：
  - 鼠标进入窗口后启动 `100ms` 定时器，到期后将顶部胶囊工具栏 `Opacity` 过渡至 `1.0` 且 `IsHitTestVisible = true`；鼠标离开后启动 `200ms` 定时器淡出至 `0`（防鼠标划过时误触发闪烁）。
  - **顶部胶囊工具栏布局（单行、紧凑、高信息密度）**：
    - **左侧**：截断显示的源窗口标题（字体 12px，最多占可用宽度的 45%）。**双击标题区域直接激活并切回源窗口**（多 Agent 场景下看到某个 Agent 卡住或需要审批时，双击即可一秒直达操作）。
    - **右侧 6 个核心控件**：
      1. **暂停 / 恢复按钮**：点击切换冻结最后一帧；冻结状态下按钮呈高亮色，并在画面左下角常驻极小 `PAUSED` 微标（即使移开鼠标也知道画面已暂停，避免误以为 Agent 卡死）。
      2. **帧率切换按钮**：显示当前帧率（如 `15fps`），点击弹出轻量 `MenuFlyout` 选择 `1 / 5 / 15 / 30 / 60 fps`（或支持鼠标滚轮快速切换）。
      3. **透明度按钮**：点击弹出紧凑 `Flyout` 滑块（`20%` – `100%`），拖动时实时预览纯内容透明效果。
      4. **置顶开关（ToggleButton）**：默认开启，独立控制当前悬浮窗 `IsAlwaysOnTop`。
      5. **跨桌面开关（ToggleButton）**：默认开启，独立控制当前悬浮窗是否在所有虚拟桌面可见。
      6. **关闭按钮**：仅关闭当前悬浮窗并释放其 WGC 会话，不影响源窗口。
- **高频快捷手势**：
  - **左键按住画面任意位置拖动**：移动悬浮窗。
  - **拖拽四边 / 四角**：严格锁定宽高比等比缩放。
  - **`Ctrl + 鼠标滚轮`**：直接调节当前悬浮窗的内容透明度（步进 `5%`，范围 `20%–100%`），并在画面中央短暂浮现 `75%` 胶囊提示（800ms 后淡出）。
  - **右键上下文菜单**：提供次级功能，包括「跳转到源窗口」「重新框选区域」「重置为 1:1 尺寸」「圆角大小（无 / 小 / 中 / 大）」「关闭全部悬浮窗」。

#### 界面 3：异常与降级状态角标

| 触发条件 | 画面行为 | 角标文案与交互 |
| --- | --- | --- |
| **源窗口最小化** | 冻结保留最后一帧（不黑屏） | 左下角常驻毛玻璃小徽章：`源已最小化 · 点击恢复`（点击后恢复源窗口并继续刷新） |
| **源窗口已关闭** | 冻结保留最后一帧（不崩溃） | 左下角常驻毛玻璃小徽章：`源窗口已关闭` + `✕` 关闭按钮 |
| **权限不足 (UIPI)** | 提示无法捕获管理员窗口 | 居中轻量提示：`目标窗口以管理员权限运行，请以管理员身份重启 FloatView 以捕获` |

#### 界面 4：系统托盘 (`TrayHost`)

程序启动后不弹出主窗口，静默驻留任务栏右下角托盘。右键或左键点击托盘图标展示菜单：

- **新建悬浮视图...**（附带快捷键提示 `Ctrl+Shift+F`）
- **隐藏 / 显示全部悬浮窗**（附带快捷键提示 `Ctrl+Shift+H`，无活跃窗口时置灰）
- *（分隔线）*
- **当前悬浮视图列表**（动态生成，每项显示源标题 + 状态图标，子菜单支持「显示/隐藏」「跳回源窗口」「关闭」；若无活跃视图则显示灰态「暂无活跃视图」）
- *（分隔线）*
- **偏好设置...**（打开 `SettingsWindow`）
- **开机自启**（勾选框，读写 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`）
- **退出 FloatView**（销毁所有会话与热键后干净退出）

#### 界面 5：全局快捷键默认映射

| 动作 | 默认快捷键 | 说明 |
| --- | --- | --- |
| 呼出全屏选区遮罩（选窗 / 拉框） | `Ctrl + Shift + F` | 核心高频入口，支持在设置页自定义 |
| 一键隐藏 / 恢复全部悬浮窗（老板键） | `Ctrl + Shift + H` | 临时清屏，不销毁 WGC 会话（隐藏期间自动暂停渲染省电） |

## 6. 配置文件规范 (`settings.json`)

存储路径：`%LocalAppData%\FloatView\settings.json`。启动时加载，若文件不存在或损坏则自动回退默认值并重写。

```json
{
  "version": 1,
  "theme": "System",
  "launchAtStartup": false,
  "defaults": {
    "targetFps": 15,
    "contentOpacity": 1.0,
    "isAlwaysOnTop": true,
    "showOnAllDesktops": true,
    "cornerRadius": 10
  },
  "hotkeys": {
    "startSelection": "Ctrl+Shift+F",
    "toggleAllVisibility": "Ctrl+Shift+H"
  }
}
```

## 7. 给 Coding Agent 的分阶段开发实施清单 (Milestones)

请严格按以下 6 个 Milestone 顺序推进，每个阶段完成编译与自测后再进入下一阶段：

### Milestone 1：工程脚手架与底层基础设施

- **产出文件**：`FloatView.sln`、`FloatView.Core` 全部模型与接口、`FloatView.Interop/NativeMethods.cs`、`Win32WindowHelper.cs`、`app.manifest`。
- **关键要点**：配置好 `net8.0-windows10.0.19041.0` 与 `WindowsPackageType=None`；验证 `dotnet build` 通过且能启动空白托盘进程。

### Milestone 2：WGC 采集源 + Win2D 零拷贝渲染闭环

- **产出文件**：`SharedGraphicsDevice.cs`、`WgcWindowCaptureSource.cs`、`Win2DSwapChainRenderer.cs`、初版 `FloatingViewWindow.xaml(.cs)`。
- **验收标准**：
  - 传入任意记事本/终端 `HWND`，能以无边框圆角悬浮窗实时渲染其画面（包括仅渲染其中一块 `NormalizedRect` 区域）。
  - 切换 `TargetFps`（1 / 5 / 15 / 30 / 60）能肉眼观察到刷新率变化；点击暂停能定格画面且不卡死 FramePool。
  - 在 Win11 上源窗口周围无黄色捕获边框；悬浮窗自身被 `WDA_EXCLUDEFROMCAPTURE` 排除，截屏/套娃不递归。

### Milestone 3：悬浮窗现代 UI 与全套交互打磨

- **产出文件**：完善 `FloatingViewWindow.xaml(.cs)`、`AspectRatioSizer.cs`。
- **验收标准**：
  - 窗口任意处左键可拖动，拖四边/四角严格锁定宽高比等比缩放。
  - 鼠标移入 100ms 淡入毛玻璃胶囊工具栏，移出 200ms 淡出；`Ctrl + 滚轮` 实时调整内容透明度且工具栏本身不透明。
  - 双击标题栏能激活并跳回源窗口；源窗口最小化/关闭时保留最后一帧并显示对应降级徽章。
  - 开启/关闭「置顶」与「跨虚拟桌面」即时生效（切到桌面 2 悬浮窗依然可见）。

### Milestone 4：全屏透明选区遮罩与全局热键

- **产出文件**：`WindowEnumerator.cs`、`RegionPickerOverlay.cs`、`GlobalHotkeyService.cs`。
- **验收标准**：
  - 按 `Ctrl + Shift + F` 在 100ms 内弹出覆盖所有显示器的半透明遮罩（多屏混合 DPI 下无偏移）。
  - 鼠标移动实时高亮光标下顶层窗口边框与标题；单击直接创建 `Window` 悬浮窗；拖拽拉框松手创建 `Region` 悬浮窗并精准绑定底层宿主窗口；`Esc`/右键取消无残留。

### Milestone 5：多实例编排、托盘管理与配置持久化

- **产出文件**：`FloatingSession.cs`、`FloatingSessionManager.cs`、`TrayHost.cs`、`JsonSettingsStore.cs`、`SettingsWindow.xaml(.cs)`。
- **验收标准**：
  - 支持同时开启 5+ 个悬浮窗，新窗自动错位排布；托盘菜单实时列出所有活跃窗口并支持单独显隐与关闭。
  - 按 `Ctrl + Shift + H` 一键隐藏全部悬浮窗（隐藏期间自动暂停 WGC 渲染降低占用），再按原位恢复。
  - 设置项与开机自启正确持久化至 `%LocalAppData%\FloatView\settings.json`。

### Milestone 6：边界加固与性能验证

- **检查项**：
  - 连续开启并关闭 20 次悬浮窗，观察任务管理器内存与 GPU 句柄数无明显泄漏（确认 `CanvasSwapChain`、`Direct3D11CaptureFramePool`、`GraphicsCaptureSession` 全部正确 `Dispose`）。
  - 模拟源窗口被最小化、最大化、跨屏移动、突然强杀进程，确保程序零崩溃。
  - 5 个 15fps 悬浮窗同时运行，验证 CPU 占用保持极低水平（通常 `< 2%`）。

## 8. 已知 Windows 平台边界与开发避坑备忘

1. **后台虚拟桌面 / 遮挡时的源渲染暂停**：Windows 切走虚拟桌面后会通过 `DWMWA_CLOAKED` 隐藏窗口，部分 Chromium/Electron 应用（如浏览器、VS Code）可能会自动触发遮挡降频或暂停重绘。这是操作系统与应用层机制所致，属于预期边界；同桌面下只要源窗口不最小化，被其他窗口覆盖时 WGC 通常可正常持续更新。
2. **UIPI 权限隔离**：普通权限运行的 FloatView 无法直接捕获以管理员身份运行的窗口（如管理员终端），捕获失败时应捕获异常并优雅展示 `SourceState.AccessDenied` 提示。
3. **DRM 受保护内容**：Netflix、部分版权视频播放器启用了硬件保护平面，WGC 捕获到黑屏属于系统安全限制，无需尝试绕过。
4. **WinUI 3 线程模型**：WGC 的 `FrameArrived` 回调运行在后台线程，操作 `CanvasSwapChain` 绘制可在后台线程直接完成（保持高帧率不卡 UI 线程），但任何更新 XAML 控件（如状态角标、标题、关闭窗口）的操作**必须**通过 `DispatcherQueue.TryEnqueue(...)` 切回 UI 线程。
