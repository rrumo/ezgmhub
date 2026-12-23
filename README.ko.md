<h1 align="center"><img src="src/frontend/public/favicon.svg" width="38" height="38" align="absmiddle" alt=""> ezgmhub</h1>

<p align="center">
  <strong>Windows 휴대용 게임기와 PC를 위한 게임 런처입니다.</strong><br>
  Steam, Epic, GOG, Xbox, EA, Ubisoft, Battle.net 라이브러리를 찾고, 게임 중 빠른 메뉴를 열고, 직전 30초를 저장할 수 있습니다.
</p>

<p align="center">
  <a href="https://github.com/rrumo/ezgmhub/releases/latest"><img src="https://img.shields.io/github/v/release/rrumo/ezgmhub?label=release" alt="최신 릴리스"></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/rrumo/ezgmhub" alt="MIT 라이선스"></a>
  <a href="https://github.com/rrumo/ezgmhub/actions/workflows/windows.yml"><img src="https://github.com/rrumo/ezgmhub/actions/workflows/windows.yml/badge.svg?branch=main" alt="Windows 빌드"></a>
</p>

<p align="center">
  <a href="https://github.com/rrumo/ezgmhub/releases/latest"><strong>최신 릴리스 다운로드</strong></a> ·
  <a href="https://rrumo.github.io/ezgmhub/">소개 페이지</a> ·
  <a href="https://github.com/rrumo/ezgmhub/releases/download/v0.0.2/ezgmhub_v0.0.2.zip">v0.0.2 ZIP</a> ·
  <a href="docs/controls.ko.md">조작법</a> ·
  <a href="README.md">English</a>
</p>

<p align="center">
  <a href="docs/images/home-ko.png"><img src="docs/images/home-ko.png" width="74%" alt="게임 목록과 플레이 시간, 게임패드 조작법이 보이는 홈 화면"></a><a href="docs/images/sidebar-ko.png"><img src="docs/images/sidebar-ko.png" width="25.1%" alt="게임 성능과 기기 설정을 보여 주는 빠른 메뉴"></a>
  <br><sub>홈과 빠른 메뉴의 데모 화면입니다. 플레이 시간과 센서 수치는 예시이며 게임 이미지의 권리는 각 권리자에게 있습니다.</sub>
</p>

## 주요 기능

- **게임패드 중심 라이브러리.** Steam과 Epic Games를 먼저 검색한 뒤 GOG, Ubisoft Connect, Xbox, EA, Battle.net에서 설치한 게임도 찾습니다. 설치 방식에 따라 일부 게임은 목록에 나타나지 않을 수 있습니다. 게임 실행에 필요한 원래 런처와 계정은 그대로 사용합니다.
- **게임 중 빠른 메뉴.** `Ctrl + Alt + A`로 빠른 메뉴를 엽니다. 오디오 출력 장치를 바꾸거나 화상 키보드를 열 수 있습니다. HUD를 켜면 화면에 초당 프레임 수와 프레임 시간이 표시됩니다.
- **게임별 TDP 최적화.** 호환 기기에서는 자동 최적화가 게임별로 배터리 사용 시와 전원 연결 시의 전력 한도를 따로 학습합니다.
- **즉시 리플레이.** FFmpeg를 설치하고 **캡처 → 리플레이 버퍼**를 켠 뒤 `Ctrl + Alt + S`로 저장합니다. 기본 저장 구간은 30초입니다.

## 처음 실행하기

Windows 11 또는 Windows 10 빌드 19041 이상에서 사용할 수 있습니다. x64용 ZIP에 .NET 8이 들어 있습니다. 화면을 표시하려면 [Microsoft Edge WebView2 런타임](https://developer.microsoft.com/microsoft-edge/webview2/)이 필요합니다.

1. 기존 버전이 실행 중이면 작업 표시줄의 알림 영역에서 앱을 종료하세요. [ZIP 파일](https://github.com/rrumo/ezgmhub/releases/download/v0.0.2/ezgmhub_v0.0.2.zip)을 새 폴더에 모두 풀고 `ezgmhub.exe`를 실행하세요.
2. 홈에서 게임을 선택한 뒤 게임패드의 `A` 버튼을 누르세요. 목록에 없는 게임은 실행 파일(`.exe`)이나 바로가기(`.lnk`)를 창에 끌어다 놓으면 추가할 수 있습니다.
3. 게임 중에 `Ctrl + Alt + A`를 누르면 빠른 메뉴가 열립니다. `Ctrl + Alt + H`로 메인 화면을 다시 열 수 있습니다.

> [!NOTE]
> 지원 기기에서는 자동 최적화가 기본으로 켜져 있습니다. 전원에 연결하거나 게임을 시작하면 성능 설정이 바뀔 수 있습니다. 처음 실행할 때 **성능** 메뉴에서 설정을 확인하세요.

## 라이브러리와 빠른 메뉴

**게임 찾기** · ezgmhub는 Steam과 Epic Games를 먼저 검색한 뒤 GOG, Ubisoft Connect, Xbox, EA, Battle.net에서 설치한 게임도 찾습니다. 설치 방식에 따라 일부 게임은 목록에 나타나지 않을 수 있습니다.

**게임 중 설정** · 플레이 중에는 빠른 메뉴에서 오디오 출력 장치를 바꾸거나 화상 키보드를 열 수 있습니다. HUD를 켜면 화면에 초당 프레임 수와 프레임 시간이 표시됩니다. 자동 최적화는 게임별로 배터리 사용 시와 전원 연결 시의 전력 한도를 따로 학습합니다.

**장면 저장** · 스크린샷은 `Ctrl + Alt + P`로 찍습니다. 녹화와 즉시 리플레이에는 FFmpeg가 필요합니다. 직전 장면을 저장하려면 앱을 실행할 때마다 **캡처** 메뉴에서 **리플레이 버퍼**를 먼저 켜세요. 기본 저장 구간은 30초입니다. `Ctrl + Alt + S`로 저장하세요.

## 기기별 지원 범위

| 기능 | 필요한 환경 |
| --- | --- |
| 라이브러리, 검색, 플레이 기록, 스크린샷 | Windows x64와 WebView2. 한국어·영어, 다크·라이트 테마 지원 |
| 게임패드 탐색과 화면 가장자리 제스처 | 각각 XInput 컨트롤러와 터치스크린 |
| 녹화와 리플레이 | [FFmpeg](https://ffmpeg.org/download.html). `ffmpeg.exe`와 `ffprobe.exe`를 앱 폴더의 `tools`에 두거나 Windows `PATH`에 추가 |
| 전력 한도(TDP)와 온도 제어 | 호환되는 AMD Ryzen APU와 [PawnIO](https://github.com/namazso/PawnIO) 또는 호환되는 RyzenAdj 환경 |
| 팬 곡선, 충전 제한, RGB 조명, 본체 버튼 | AYANEO 2 기준. 팬·충전·조명 제어는 펌웨어와 PawnIO 지원 여부에 따라 달라짐 |

화면 확대에는 [Magpie](https://github.com/Blinue/Magpie), FPS 제한에는 RTSS를 연동할 수 있습니다. 게임 실행에 필요한 원래 런처와 계정은 그대로 사용합니다.

## 자주 묻는 질문

<details>
<summary>홈을 다시 열 때 잠시 기다려야 하는 이유</summary>

v0.0.2는 빠른 메뉴를 닫고 20초가 지나면 해당 화면을 메모리에서 해제합니다. 대기 중인 홈 화면도 최소화하거나 트레이로 숨긴 뒤 약 30초가 지나면 해제합니다. 다시 열면 마지막으로 선택한 게임을 복원합니다. 검색이나 설정 화면이 열려 있거나 처리 중인 요청이 있으면 홈을 그대로 유지합니다.

[릴리스 노트](https://github.com/rrumo/ezgmhub/releases/tag/v0.0.2)에서 메모리 측정 조건과 결과를 확인할 수 있습니다.

</details>

<details>
<summary>새 버전으로 바꾸면 설정과 캡처 파일은 어디에 남나요?</summary>

설정과 플레이 기록은 `%LOCALAPPDATA%\ezgmhub`에 남습니다. 기본 캡처 폴더는 Windows의 **동영상 → ezgmhub**입니다. 기존 AYANova 설정이 있고 ezgmhub 설정이 아직 없으면 첫 실행 시 설정과 기록을 한 번 가져옵니다. 원본은 유지합니다.

</details>

## 개발과 참여

데스크톱 앱은 .NET 8, WPF, WebView2로 만들었고 화면은 React와 TypeScript로 구현했습니다. Windows에 .NET 8 SDK, Node.js 22, Python 3.12를 설치한 뒤 저장소 루트에서 아래 명령을 실행하면 배포용 ZIP을 만들고 검사합니다.

```powershell
python -X utf8 scripts/release.py --zip
```

정적 소개 페이지는 [`site/`](site/)에 있으며 `main`에서 [GitHub Pages](https://rrumo.github.io/ezgmhub/)로 게시됩니다.

[기여 가이드](CONTRIBUTING.md) · [버그 제보](https://github.com/rrumo/ezgmhub/issues/new?template=bug_report.yml) · [기능 제안](https://github.com/rrumo/ezgmhub/issues/new?template=feature_request.yml) · [MIT](LICENSE) · [외부 구성 요소와 라이선스](THIRD_PARTY_NOTICES.md)
