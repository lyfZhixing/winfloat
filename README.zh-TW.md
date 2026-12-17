<p align="center">
  <a href="README.md">简体中文</a> | <a href="README.en.md">English</a> | <strong>繁體中文</strong> | <a href="README.ja.md">日本語</a> | <a href="README.ko.md">한국어</a>
</p>

# WinFloat

**WinFloat** 是一款面向 Windows 10/11 的輕量級置頂懸浮視窗工具，可將任意視窗或視窗內的局部區域變成獨立、無邊框、圓角、可即時更新的畫中畫懸浮視窗（基於 `Windows.Graphics.Capture` + `Win2D` 硬體零拷貝渲染）。

<p align="center">
  <a href="https://www.bilibili.com/video/BV1XdC1zCE6z" target="_blank">
    <img src="https://img.shields.io/badge/Bilibili-%E8%A7%80%E7%9C%8B%E4%BB%8B%E7%B4%B9%E5%BD%B1%E7%89%87-FB7299?style=for-the-badge&logo=bilibili&logoColor=white" alt="觀看 B 站介紹影片" />
  </a>
</p>

<p align="center">
  <a href="https://www.bilibili.com/video/BV1XdC1zCE6z" target="_blank">
    <img src="docs/assets/winfloat-01-hero-overview.gif" alt="WinFloat 懸浮畫中畫總覽（點擊前往 B 站觀看完整介紹影片）" width="800" />
  </a><br/>
  <sub>▶ <a href="https://www.bilibili.com/video/BV1XdC1zCE6z" target="_blank">點擊前往 B 站觀看 WinFloat 完整功能介紹影片（BV1XdC1zCE6z）</a></sub>
</p>

---

## 動畫示範

| 極速框選 · 全螢幕選區遮罩 | 背景保活 · 告別靜止畫面 |
| :---: | :---: |
| <img src="docs/assets/winfloat-02-region-picker.gif" alt="極速框選局部區域" width="400" /> | <img src="docs/assets/winfloat-03-keepalive-vs-freeze.gif" alt="背景保活防靜止對比" width="400" /> |
| `Ctrl+Shift+F` 拖曳框選 · 8 向手把微調 · `16:9` 鎖定 | 雙模式背景保活（現代視窗邊緣收納 / 傳統 GDI 屏內沉底） |

| 真透明 & 一鍵喚醒來源窗 | 多 Agent 盯屏 & 老闆鍵 |
| :---: | :---: |
| <img src="docs/assets/winfloat-04-opacity-and-wake.gif" alt="純內容真透明與雙擊喚醒" width="400" /> | <img src="docs/assets/winfloat-05-multi-agent-bosskey.gif" alt="多懸浮窗並行盯屏與老闆鍵" width="400" /> |
| `Ctrl+滾輪` 純內容真透明 · 雙擊直達/收回來源視窗 | 多懸浮窗獨立 `CanvasDevice` · 1–240 FPS · `Ctrl+Shift+H` |

<p align="center">
  <img src="docs/assets/winfloat-06-tech-architecture.gif" alt="WinFloat 原生零拷貝技術架構" width="680" /><br/>
  <sub>原生零拷貝架構：.NET 10 + WinUI 3 + WGC + Win2D · 5 國語言 · GitHub / Gitee 雙來源可選更新</sub>
</p>

---

## 核心功能

- **任意視窗 / 局部區域框選與微調**：按下快捷鍵進入全螢幕選區，單擊直接擷取整個視窗，按住拖曳鏤空框選局部區域，並支援 8 向手把拖曳、方向鍵像素微調與 `16:9` 比例鎖定，全面動態適配高解析度 / 多螢幕不同 DPI。
- **多懸浮窗共存 & 硬體零拷貝**：每個懸浮窗採用獨立 `CanvasDevice` 渲染，多視窗自動平鋪不重疊，支援無邊框圓角置頂與跨虛擬桌面顯示。
- **互動模式（實驗性 · 鍵鼠與輸入法轉發）**：開啟互動模式後，可直接在懸浮窗內點擊、捲動、複製貼上與打字（支援微軟輸入法、微信輸入法等 TSF 輸入法），無須切回來源視窗。此功能目前仍處於實驗階段，可能與部分程式不相容。
- **背景保活（收納來源視窗）**：一鍵將來源視窗無損收納至螢幕邊緣（隱藏工作列圖示並維持活躍渲染，相容記事本、VS Code 等含 DWM 邊框視窗），避免被遮擋、最小化或切換虛擬桌面時畫面靜止；異常結束後下次啟動自動歸位，並依應用程式記住偏好。
- **幀率同步與自訂 FPS**：支援 **同步來源視窗幀率（跟隨來源 1:1 渲染）**、預設檔位（1 / 5 / 15 / 30 / 60 / 120 fps）及 **1–240 fps 自訂填寫**，幀率按鈕支援滑鼠滾輪快切。
- **真透明內容顯示**：`Ctrl + 滾輪` 或頂欄滑塊即時調整 20%–100% 純內容透明度（真正穿透顯示底層視窗，懸浮工具列維持清晰不透明）。
- **多語言與一鍵更新**：內建簡體中文、繁體中文、English、日本語、한국어 五種語言（首次執行可選，設定中隨時切換），並支援 Gitee / GitHub 雙來源自動檢查與一鍵線上更新。

---

## 快速用法

| 操作 | 說明 |
| --- | --- |
| `Ctrl + Shift + F` | 進入選窗 / 拖曳框選模式（`Esc` 或右鍵取消，選區後可拖曳/縮放/按 `Enter` 確認） |
| `Ctrl + Shift + H` | 老闆鍵：一鍵隱藏 / 顯示全部懸浮窗（隱藏期間自動暫停擷取省電） |
| 按住左鍵拖曳懸浮窗 | 移動懸浮窗位置（互動模式下可拖曳頂部工具列移動） |
| 拖曳懸浮窗四邊 / 四角 | 鎖定長寬比等比例縮放 |
| `Ctrl + 滑鼠滾輪` | 即時調整懸浮窗純內容透明度（20%–100%） |
| 點擊頂欄幀率按鈕 / 滾輪捲動 | 切換「同步來源視窗」、預設檔位或輸入 `1–240` 自訂 FPS |
| 點擊頂欄 ⚡ 圖示 / 右鍵選單 | 開啟 / 關閉「背景保活（收納來源視窗）」 |
| 點擊頂欄 🖱 圖示 / 右鍵選單 | 開啟 / 關閉「互動模式（轉發鍵鼠與輸入法輸入）」 |
| **雙擊懸浮窗畫面** / 點擊左下角徽標 | 一鍵喚醒來源視窗，再次雙擊可重新收回背景 |
| 右鍵懸浮窗 / 系統匣圖示 | 調整圓角、重設 1:1 尺寸、切換語言/佈景主題、檢查更新與偏好設定 |

---

## 執行環境與使用方式

- **系統需求**：Windows 10 (19041+) / Windows 11 (x64)
- **直接執行（零相依）**：前往 [GitHub Releases](https://github.com/lyfZhixing/winfloat/releases) 或 [Gitee Releases](https://gitee.com/lyfZhixing/winfloat/releases) 下載最新獨立版壓縮檔（已內建 .NET 10 與 Windows App SDK 執行階段），解壓縮後直接執行 `WinFloat.App.exe` 即可（常駐系統匣，無需額外安裝任何環境）。
- **從原始碼建置**（需安裝 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)）：
  ```powershell
  dotnet publish src/WinFloat.App/WinFloat.App.csproj -c Release -r win-x64 --self-contained true -p:Platform=x64
  ```

---

## 已知說明

- **互動模式（實驗階段）**：互動模式目前仍處於實驗階段，仰賴跨視窗訊息轉發，可能與部分自繪框架、遊戲、防作弊或特殊權限程式不相容。
- **系統管理員權限視窗**：受 Windows UIPI 安全機制限制，一般權限執行的 WinFloat 無法擷取、轉發輸入或背景收納以系統管理員身分執行的視窗（如需支援，請以系統管理員身分重新啟動 WinFloat）。
- **更多設計細節**：請參閱 [DESIGN.md](DESIGN.md)。
