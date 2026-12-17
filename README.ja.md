<p align="center">
  <a href="README.md">简体中文</a> | <a href="README.en.md">English</a> | <a href="README.zh-TW.md">繁體中文</a> | <strong>日本語</strong> | <a href="README.ko.md">한국어</a>
</p>

# WinFloat

**WinFloat** は Windows 10/11 向けの軽量な最前面フローティングビューツールです。任意のウィンドウまたはウィンドウ内の指定領域を、枠なし・角丸・リアルタイム更新のピクチャーインピクチャー（PiP）小窓として表示できます（`Windows.Graphics.Capture` + `Win2D` によるハードウェア・ゼロコピー描画）。

<p align="center">
  <a href="https://www.bilibili.com/video/BV1XdC1zCE6z" target="_blank">
    <img src="https://img.shields.io/badge/Bilibili-%E7%B4%B9%E4%BB%8B%E5%8B%95%E7%94%BB%E3%82%92%E8%A6%8B%E3%82%8B-FB7299?style=for-the-badge&logo=bilibili&logoColor=white" alt="Bilibili で紹介動画を見る" />
  </a>
</p>

<p align="center">
  <a href="https://www.bilibili.com/video/BV1XdC1zCE6z" target="_blank">
    <img src="docs/assets/winfloat-01-hero-overview.gif" alt="WinFloat フローティング PiP 概要（クリックして Bilibili で紹介動画を見る）" width="800" />
  </a><br/>
  <sub>▶ <a href="https://www.bilibili.com/video/BV1XdC1zCE6z" target="_blank">クリックして Bilibili で WinFloat の紹介動画を見る（BV1XdC1zCE6z）</a></sub>
</p>

---

## アニメーションデモ

| 高速領域選択オーバーレイ | バックグラウンド維持・フリーズ防止 |
| :---: | :---: |
| <img src="docs/assets/winfloat-02-region-picker.gif" alt="領域選択オーバーレイ" width="400" /> | <img src="docs/assets/winfloat-03-keepalive-vs-freeze.gif" alt="バックグラウンド維持比較" width="400" /> |
| `Ctrl+Shift+F` でドラッグ切り抜き・8方向微調整・`16:9` 固定 | デュアル維持モード（モダンアプリ端退避 / 従来 GDI 画面内最背面） |

| 透過表示 & ダブルクリック復元 | マルチビュー監視 & ボスキー |
| :---: | :---: |
| <img src="docs/assets/winfloat-04-opacity-and-wake.gif" alt="コンテンツ透過とダブルクリック復元" width="400" /> | <img src="docs/assets/winfloat-05-multi-agent-bosskey.gif" alt="マルチビュー監視とボスキー" width="400" /> |
| `Ctrl+ホイール` で純コンテンツ透過・ダブルクリックで元窓へ | ビュー毎独立 `CanvasDevice`・1–240 FPS・`Ctrl+Shift+H` |

<p align="center">
  <img src="docs/assets/winfloat-06-tech-architecture.gif" alt="WinFloat ネイティブゼロコピー構成" width="680" /><br/>
  <sub>ネイティブ構成：.NET 10 + WinUI 3 + WGC + Win2D・5 言語対応・GitHub / Gitee 更新ソース選択</sub>
</p>

---

## 主な機能

- **ウィンドウ / 領域キャプチャと選択後の微調整**：ショートカットで全画面選択オーバーレイを起動。クリックでウィンドウ全体、ドラッグで任意領域を切り抜き可能。8 方向リサイズハンドル、矢印キーによる 1px 微調整、`16:9` 固定、高解像度 / マルチモニターの Per-Monitor DPI 動的スケーリングに対応。
- **複数ビュー同時表示 & ゼロコピー描画**：ビューごとに独立した `CanvasDevice` を使用し、複数表示でも滑らかに動作。自動タイリング配置、角丸、最前面固定、全仮想デスクトップ表示に対応。
- **操作モード（実験的機能 · マウス・キーボード・IME 転送）**：元ウィンドウに切り替えず、フローティングビュー上から直接クリック・スクロール・コピー＆ペースト・文字入力（Microsoft IME や WeChat IME などの TSF 入力に対応）が可能。現在実験段階のため、一部のアプリとは互換性がない場合があります。
- **バックグラウンド維持（元ウィンドウ退避）**：元ウィンドウを画面端に退避し（タスクバーから非表示にしつつ描画を維持）、隠れ・最小化・仮想デスクトップ切替時のフリーズを防止。メモ帳や VS Code などの DWM 枠付きウィンドウにも対応し、異常終了時の自動復元やアプリごとの設定記憶を備えています。
- **フレーム同期 & カスタム FPS**：**元ウィンドウの描画フレームに 1:1 で自動同期**するモードのほか、プリセット（1 / 5 / 15 / 30 / 60 / 120 fps）および **1～240 fps の任意指定**に対応。FPS ボタン上のホイール操作で素早く切替できます。
- **透過コンテンツ表示**：`Ctrl + ホイール` またはツールバースライダーでコンテンツ透明度（20%～100%）をリアルタイム調整。ツールバーを鮮明に保ったまま背面ウィンドウが透けて見えます。
- **多言語対応 & ワンクリック更新**：簡体字中国語・繁体字中国語・英語・日本語・韓国語に対応（初回起動時に選択可能、設定画面からいつでも変更可能）。GitHub / Gitee の自動アップデート確認・自動置換更新に対応。

---

## クイック操作

| 操作 | 説明 |
| --- | --- |
| `Ctrl + Shift + F` | 選択オーバーレイ起動（`Esc` または右クリックでキャンセル、`Enter` で確定） |
| `Ctrl + Shift + H` | ボスキー：すべてのビューを一括表示 / 非表示（非表示中はキャプチャ一時停止） |
| ビューを左ドラッグ | ウィンドウ移動（操作モード時は上部ツールバーをドラッグ） |
| 四辺 / 四隅をドラッグ | アスペクト比を維持してリサイズ |
| `Ctrl + マウスホイール` | コンテンツ透明度を調整（20%～100%） |
| FPS ボタンクリック / ホイール | 元ウィンドウ同期・プリセット・カスタム FPS（1～240）を切替 |
| ツールバー ⚡ / 右クリックメニュー | 「バックグラウンド維持」のオン / オフ |
| ツールバー 🖱 / 右クリックメニュー | 「操作モード（入力転送）」のオン / オフ |
| **ビューをダブルクリック** / バッジ | 元ウィンドウを一時復元（再度ダブルクリックで再退避） |
| 右クリック / タスクトレイ | 角丸サイズ、1:1 リセット、言語・テーマ切替、更新確認、設定 |

---

## 動作環境と使い方

- **対応 OS**：Windows 10 (19041+) / Windows 11 (x64)
- **スタンドアロン版（依存関係不要）**：[GitHub Releases](https://github.com/lyfZhixing/winfloat/releases) または [Gitee Releases](https://gitee.com/lyfZhixing/winfloat/releases) から最新の ZIP をダウンロード（.NET 10 と Windows App SDK ランタイム同梱）、解凍して `WinFloat.App.exe` を起動するだけです（タスクトレイ常駐）。
- **ソースからビルド**（[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) が必要）：
  ```powershell
  dotnet publish src/WinFloat.App/WinFloat.App.csproj -c Release -r win-x64 --self-contained true -p:Platform=x64
  ```

---

## 既知の制限

- **操作モード（実験段階）**：操作モードは現在実験段階であり、ウィンドウ間のメッセージ転送を利用しているため、一部の独自描画アプリ、ゲーム、アンチチート搭載ソフト等では正常に動作しない場合があります。
- **管理者権限ウィンドウ**：Windows UIPI の制限により、一般権限の WinFloat は管理者権限で実行されているウィンドウのキャプチャ・入力転送・バックグラウンド維持を行えません。必要な場合は WinFloat を管理者として実行してください。
- **設計ドキュメント**：[DESIGN.md](DESIGN.md) を参照してください。
