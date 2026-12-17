<p align="center">
  <a href="README.md">简体中文</a> | <strong>English</strong> | <a href="README.zh-TW.md">繁體中文</a> | <a href="README.ja.md">日本語</a> | <a href="README.ko.md">한국어</a>
</p>

# WinFloat

**WinFloat** is a lightweight always-on-top floating view utility for Windows 10/11. Turn any window—or any cropped region of a window—into a borderless, rounded, real-time picture-in-picture floating overlay powered by hardware zero-copy `Windows.Graphics.Capture` + `Win2D` rendering.

<p align="center">
  <a href="https://www.bilibili.com/video/BV1XdC1zCE6z" target="_blank">
    <img src="https://img.shields.io/badge/Bilibili-Watch%20Promo%20Video-FB7299?style=for-the-badge&logo=bilibili&logoColor=white" alt="Watch Promo Video on Bilibili" />
  </a>
</p>

<p align="center">
  <a href="https://www.bilibili.com/video/BV1XdC1zCE6z" target="_blank">
    <img src="docs/assets/winfloat-01-hero-overview.gif" alt="WinFloat Floating PiP Overview (Click to watch full video on Bilibili)" width="800" />
  </a><br/>
  <sub>▶ <a href="https://www.bilibili.com/video/BV1XdC1zCE6z" target="_blank">Click to watch the full WinFloat demo video on Bilibili (BV1XdC1zCE6z)</a></sub>
</p>

---

## Live Demos

| Instant Region Picker Overlay | Background Keep-Alive vs. Freeze |
| :---: | :---: |
| <img src="docs/assets/winfloat-02-region-picker.gif" alt="Region Picker Overlay" width="400" /> | <img src="docs/assets/winfloat-03-keepalive-vs-freeze.gif" alt="Background Keep-Alive" width="400" /> |
| `Ctrl+Shift+F` drag-to-crop · 8 handles · `16:9` lock | Dual-mode keep-alive (2px edge anchor / in-screen bottom for GDI) |

| True Transparency & Double-Click Wake | Multi-Agent Monitoring & Boss Key |
| :---: | :---: |
| <img src="docs/assets/winfloat-04-opacity-and-wake.gif" alt="True Transparency and Quick Wake" width="400" /> | <img src="docs/assets/winfloat-05-multi-agent-bosskey.gif" alt="Multi-Agent Monitoring and Boss Key" width="400" /> |
| `Ctrl+Wheel` content opacity · double-click to wake/re-stash | Dedicated `CanvasDevice` per view · 1–240 FPS · `Ctrl+Shift+H` |

<p align="center">
  <img src="docs/assets/winfloat-06-tech-architecture.gif" alt="WinFloat Native Zero-Copy Architecture" width="680" /><br/>
  <sub>Native Zero-Copy Stack: .NET 10 + WinUI 3 + WGC + Win2D · 5 Languages · GitHub / Gitee Updates</sub>
</p>

---

## Key Features

- **Window & Region Capture with Post-Drag Editing**: Press the global hotkey to enter full-screen selection—single-click to pin an entire window, or drag to crop a region with 8 resize handles, pixel-level arrow-key nudging, `16:9` aspect lock, and dynamic per-monitor DPI scaling (including 4K/5K displays).
- **Multi-View & Hardware Zero-Copy**: Each floating view uses its own dedicated `CanvasDevice` for smooth multi-window capture, automatic non-overlapping tiling, rounded corners, always-on-top pinning, and cross-virtual-desktop visibility.
- **Interactive Mode (Experimental · Mouse, Keyboard & CJK IME Forwarding)**: Click, scroll, copy/paste, and type directly inside the floating view (with support for Microsoft IME, WeChat IME, and other TSF input methods) without switching back to the source window. This feature is currently experimental and may not be compatible with all applications.
- **Background Keep-Alive (Source Window Stashing)**: Stash the source window safely at the screen edge (hidden from the taskbar while keeping DWM/Chromium/WinUI rendering active) so it never freezes when covered, minimized, or on another virtual desktop. Automatically restores windows on crash recovery and remembers preferences per app.
- **Source Frame Sync & Custom FPS**: Sync 1:1 with the source window's own frame rate (**Follow Source**), pick presets (`1 / 5 / 15 / 30 / 60 / 120 fps`), or enter any custom cap (`1–240 fps`). Mouse wheel scrolling on the FPS button switches modes instantly.
- **True Content Transparency**: Adjust content opacity (`20%–100%`) via `Ctrl + Wheel` or the toolbar slider with genuine see-through window compositing while keeping the hover toolbar crisp and opaque.
- **Multi-Language & One-Click Updates**: Built-in Simplified Chinese, Traditional Chinese, English, Japanese, and Korean UI (selectable on first launch or anytime in Settings), plus automatic GitHub / Gitee dual-mirror update checks and in-place self-updating.

---

## Quick Controls

| Action | Description |
| --- | --- |
| `Ctrl + Shift + F` | Open window / region selection overlay (`Esc` or right-click to cancel, `Enter` to confirm) |
| `Ctrl + Shift + H` | Boss Key: hide / show all floating views (pauses capture while hidden) |
| Drag floating view | Move window (drag top toolbar when in Interactive Mode) |
| Drag edges / corners | Aspect-ratio-locked resizing |
| `Ctrl + Mouse Wheel` | Adjust true content opacity (`20%–100%`) |
| Click / scroll FPS button | Switch between Source Frame Sync, presets, or custom FPS (`1–240`) |
| Toolbar ⚡ / Context menu | Toggle Background Keep-Alive (stash source window) |
| Toolbar 🖱 / Context menu | Toggle Interactive Mode (forward mouse, wheel & keyboard/IME input) |
| **Double-click view** / badge | Wake and bring source window to front; double-click again to re-stash |
| Right-click view / tray icon | Corner radius, 1:1 size reset, language & theme, updates, and Settings |

---

## Requirements & Installation

- **OS**: Windows 10 (19041+) / Windows 11 (x64)
- **Standalone Download (Zero Dependencies)**: Download the latest standalone zip from [GitHub Releases](https://github.com/lyfZhixing/winfloat/releases) or [Gitee Releases](https://gitee.com/lyfZhixing/winfloat/releases) (bundles .NET 10 & Windows App SDK runtime), extract, and run `WinFloat.App.exe` directly. The app resides in the system tray.
- **Build from Source** (requires [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)):
  ```powershell
  dotnet publish src/WinFloat.App/WinFloat.App.csproj -c Release -r win-x64 --self-contained true -p:Platform=x64
  ```

---

## Known Notes

- **Interactive Mode (Experimental)**: Interactive Mode is still experimental and relies on cross-window message forwarding, so it may be incompatible with some custom UI frameworks, games, anti-cheat software, or specialized apps.
- **Elevated (Administrator) Windows**: Due to Windows UIPI restrictions, a standard-privilege WinFloat instance cannot capture, forward input to, or stash elevated windows. Restart WinFloat as Administrator if you need to capture elevated apps.
- **Architecture & Design**: See [DESIGN.md](DESIGN.md).
