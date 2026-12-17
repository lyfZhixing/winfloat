<p align="center">
  <a href="README.md">简体中文</a> | <a href="README.en.md">English</a> | <a href="README.zh-TW.md">繁體中文</a> | <a href="README.ja.md">日本語</a> | <strong>한국어</strong>
</p>

# WinFloat

**WinFloat**는 Windows 10/11용 경량 항상 위(Always-on-Top) 플로팅 뷰 유틸리티입니다. 원하는 창이나 창 내부의 특정 영역을 테두리 없는 둥근 모서리의 실시간 PIP(Picture-in-Picture) 플로팅 창으로 띄울 수 있습니다(`Windows.Graphics.Capture` + `Win2D` 하드웨어 제로 카피 렌더링).

<p align="center">
  <a href="https://www.bilibili.com/video/BV1XdC1zCE6z" target="_blank">
    <img src="https://img.shields.io/badge/Bilibili-%EC%86%8C%EA%B0%9C%20%EC%98%81%EC%83%81%20%EB%B3%B4%EA%B8%B0-FB7299?style=for-the-badge&logo=bilibili&logoColor=white" alt="Bilibili에서 소개 영상 보기" />
  </a>
</p>

<p align="center">
  <a href="https://www.bilibili.com/video/BV1XdC1zCE6z" target="_blank">
    <img src="docs/assets/winfloat-01-hero-overview.gif" alt="WinFloat 플로팅 PIP 개요 (클릭하여 Bilibili에서 소개 영상 보기)" width="800" />
  </a><br/>
  <sub>▶ <a href="https://www.bilibili.com/video/BV1XdC1zCE6z" target="_blank">클릭하여 Bilibili에서 WinFloat 전체 소개 영상 보기 (BV1XdC1zCE6z)</a></sub>
</p>

---

## 애니메이션 데모

| 빠른 영역 선택 오버레이 | 백그라운드 유지 · 화면 멈춤 방지 |
| :---: | :---: |
| <img src="docs/assets/winfloat-02-region-picker.gif" alt="영역 선택 오버레이" width="400" /> | <img src="docs/assets/winfloat-03-keepalive-vs-freeze.gif" alt="백그라운드 유지 비교" width="400" /> |
| `Ctrl+Shift+F` 드래그 캡처 · 8방향 핸들 · `16:9` 고정 | 듀얼 백그라운드 유지 (모던 창 가장자리 / 기존 GDI 화면 내 최하단) |

| 실제 투명도 & 더블클릭 원본 복원 | 멀티 에이전트 모니터링 & 보스 키 |
| :---: | :---: |
| <img src="docs/assets/winfloat-04-opacity-and-wake.gif" alt="콘텐츠 투명도 및 더블클릭 복원" width="400" /> | <img src="docs/assets/winfloat-05-multi-agent-bosskey.gif" alt="멀티 뷰 모니터링 및 보스 키" width="400" /> |
| `Ctrl+휠` 순수 콘텐츠 투명도 · 더블클릭으로 원본 창 이동 | 뷰별 독립 `CanvasDevice` · 1–240 FPS · `Ctrl+Shift+H` |

<p align="center">
  <img src="docs/assets/winfloat-06-tech-architecture.gif" alt="WinFloat 네이티브 제로 카피 아키텍처" width="680" /><br/>
  <sub>네이티브 제로 카피 아키텍처: .NET 10 + WinUI 3 + WGC + Win2D · 5개 언어 · GitHub / Gitee 선택 업데이트</sub>
</p>

---

## 주요 기능

- **창 / 영역 캡처 및 선택 후 미세 조정**: 전역 단축키로 전체 화면 선택 오버레이를 열고, 클릭으로 창 전체를 선택하거나 드래그로 일부 영역을 잘라낼 수 있습니다. 8방향 크기 조절 핸들, 방향키 1px 미세 이동, `16:9` 비율 고정 및 고해상도(4K/5K)·다중 모니터 Per-Monitor DPI 동적 스케일링을 지원합니다.
- **다중 플로팅 뷰 & 하드웨어 제로 카피**: 각 플로팅 뷰마다 독립된 `CanvasDevice`를 사용하여 여러 창을 동시에 부드럽게 표시하며, 자동 타일 배치, 둥근 모서리, 항상 위 고정 및 모든 가상 데스크톱 표시를 지원합니다.
- **상호작용 모드 (실험적 기능 · 마우스·키보드·IME 입력 전달)**: 원본 창으로 전환하지 않고도 플로팅 뷰 위에서 직접 클릭, 스크롤, 복사/붙여넣기, 텍스트 입력(Microsoft IME, WeChat IME 등 TSF 입력기 지원)이 가능합니다. 현재 실험 단계이며 일부 프로그램과는 호환되지 않을 수 있습니다.
- **백그라운드 유지 (원본 창 보관)**: 원본 창을 화면 가장자리에 안전하게 보관(작업 표시줄에서 숨기되 렌더링 활성 유지)하여 창이 가리거나 최소화되거나 가상 데스크톱을 전환해도 화면이 멈추지 않습니다. 메모장·VS Code 등 DWM 테두리가 있는 창도 완벽 지원하며, 비정상 종료 후 자동 복원 및 앱별 설정 기억 기능을 제공합니다.
- **원본 프레임 동기화 & 사용자 지정 FPS**: **원본 창 프레임과 1:1 동기화(자동 추종)**, 프리셋(`1 / 5 / 15 / 30 / 60 / 120 fps`), **1~240 fps 직접 입력**을 모두 지원하며, FPS 버튼 위에서 마우스 휠로 빠르게 전환할 수 있습니다.
- **실제 콘텐츠 투명도**: `Ctrl + 마우스 휠` 또는 툴바 슬라이더로 콘텐츠 투명도(20%~100%)를 실시간 조절하며, 툴바는 선명하게 유지한 채 뒤쪽 창이 자연스럽게 비쳐 보입니다.
- **다국어 지원 & 원클릭 업데이트**: 간체 중국어, 번체 중국어, English, 日本語, 한국어 5개 언어를 내장(최초 실행 시 선택 가능, 설정에서 언제든 변경 가능)하고 있으며, GitHub / Gitee 자동 업데이트 확인 및 원클릭 설치를 지원합니다.

---

## 빠른 사용법

| 동작 | 설명 |
| --- | --- |
| `Ctrl + Shift + F` | 창 / 영역 선택 오버레이 열기 (`Esc` 또는 우클릭 취소, `Enter` 확정) |
| `Ctrl + Shift + H` | 보스 키: 모든 플로팅 뷰 일괄 숨기기 / 표시 (숨김 중 캡처 일시 정지) |
| 플로팅 뷰 드래그 | 창 위치 이동 (상호작용 모드에서는 상단 툴바를 드래그) |
| 네 변 / 모서리 드래그 | 종횡비 고정 크기 조절 |
| `Ctrl + 마우스 휠` | 실제 콘텐츠 투명도 조절 (20%~100%) |
| FPS 버튼 클릭 / 휠 스크롤 | 원본 프레임 동기화, 프리셋 또는 `1~240` 사용자 지정 FPS 전환 |
| 툴바 ⚡ / 우클릭 메뉴 | '백그라운드 유지(원본 창 보관)' 켜기 / 끄기 |
| 툴바 🖱 / 우클릭 메뉴 | '상호작용 모드(마우스/키보드 입력 전달)' 켜기 / 끄기 |
| **플로팅 뷰 더블클릭** / 배지 | 원본 창 즉시 복원 (다시 더블클릭하면 백그라운드로 재보관) |
| 우클릭 / 시스템 트레이 아이콘 | 모서리 둥글기, 1:1 크기 재설정, 언어/테마 변경, 업데이트 확인 및 설정 |

---

## 시스템 요구 사항 및 실행 방법

- **지원 OS**: Windows 10 (19041+) / Windows 11 (x64)
- **독립 실행형 다운로드(의존성 없음)**: [GitHub Releases](https://github.com/lyfZhixing/winfloat/releases) 또는 [Gitee Releases](https://gitee.com/lyfZhixing/winfloat/releases)에서 최신 ZIP 파일을 내려받아(.NET 10 및 Windows App SDK 런타임 내장) 압축을 푼 뒤 `WinFloat.App.exe`를 실행하세요(시스템 트레이 상주).
- **소스에서 빌드** ([.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 필요):
  ```powershell
  dotnet publish src/WinFloat.App/WinFloat.App.csproj -c Release -r win-x64 --self-contained true -p:Platform=x64
  ```

---

## 알려진 제한 사항

- **상호작용 모드 (실험 단계)**: 상호작용 모드는 현재 실험 단계이며 창 간 메시지 전달 방식에 의존하므로 일부 자체 렌더링 프레임워크, 게임, 안티치트 또는 특수 권한 프로그램과는 호환되지 않을 수 있습니다.
- **관리자 권한 창**: Windows UIPI 보안 정책상 일반 권한으로 실행된 WinFloat는 관리자 권한 창을 캡처하거나 입력 전달·백그라운드 유지를 수행할 수 없습니다. 필요 시 WinFloat를 관리자 권한으로 실행하세요.
- **설계 문서**: [DESIGN.md](DESIGN.md)를 참고하세요.
