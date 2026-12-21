# ezgmhub

[English](README.md) | 한국어

**가볍고 빠른 Windows 네이티브 게임 허브, 인게임 퀵 메뉴 오버레이 및 핸드헬드 성능 컴패니언.**

`ezgmhub` (`v0.0.2`)는 네이티브 .NET 8 WPF/WebView2 호스트와 빠른 React + TypeScript UI를 결합한 게이밍 허브입니다. 통합 게임 라이브러리, 실시간 성능 HUD, 녹화·인스턴트 리플레이, 컨트롤러 중심 탐색, 안전한 PawnIO 기반 하드웨어 제어를 일반 Windows PC와 AMD Ryzen 핸드헬드에서 모두 제공합니다.

---

## 0.0.2 변경 사항

퀵 메뉴를 닫으면 20초 뒤에 해당 화면의 메모리를 해제합니다. 홈을 트레이에 숨기거나 최소화하면 약 30초 뒤에 대기 중인 홈 화면도 해제합니다. 다시 열 때는 마지막으로 선택한 게임을 복원하느라 잠시 시간이 걸릴 수 있습니다. 설정이나 검색창을 열어 두었거나 요청을 처리 중이면 화면을 메모리에 유지합니다.

라이브러리 버튼을 홈 상단으로 옮겼습니다. 인스턴트 리플레이 저장 오류를 수정하고, 녹화 파일을 내보내지 못하면 원본을 남기도록 했습니다. 복원을 예약하기 전에 백업 파일도 검사합니다.

[Windows x64 포터블 ZIP 다운로드](https://github.com/rrumo/ezgmhub/releases/download/v0.0.2/ezgmhub_v0.0.2.zip) 후 기존 앱을 종료하고 새 폴더에 압축을 모두 풀어 `ezgmhub.exe`를 실행하세요. 기존 설정은 `%LOCALAPPDATA%\ezgmhub`에 유지됩니다.

## 주요 기능

- **통합 게임 라이브러리** — Steam, Epic Games, Xbox / Game Pass, GOG, Battle.net, 바탕화면 바로가기의 게임을 자동 탐색합니다. 커스텀 커버·배경, 컬렉션, 플레이 기록, 게임별 프로필, 스포트라이트 빠른 검색을 지원합니다.
- **인게임 퀵 메뉴 및 HUD** — 게임 중 바로 호출할 수 있는 사이드바에서 TDP 프리셋, 배터리 목표 시간, 밝기·볼륨, 블루투스 오디오 전환, 매크로, 가상 키보드·터치패드, Magpie 업스케일링을 제어합니다. ETW/RTSS 기반 경량 FPS·프레임타임 HUD를 내장했습니다.
- **안전한 핸드헬드 성능 제어** — 서명된 **PawnIO** 모듈(및 `libryzenadj.dll` 폴백)을 통해 Ryzen SMU TDP, 팬 커브, 배터리 충전 제한·바이패스, RGB 조명을 제어합니다. 비서명 커널 드라이버(`inpoutx64`)는 제거되었습니다.
- **게임별 오토 튜닝** — 배터리와 AC 전원 환경에 맞춰 게임별 TDP, 주사율, FPS 상한을 학습·적용하며, 절전·최대절전 복귀 후 장치 상태를 자동 복구합니다.
- **캡처 및 인스턴트 리플레이** — 원탭 스크린샷, FFmpeg 하드웨어 가속 녹화(AMD AMF / Intel QSV / x264), 롤링 인스턴트 리플레이 클립 저장을 지원합니다.
- **컨트롤러·터치 최적화** — XInput 컨트롤러 전체 UI 탐색, 바탕화면 자동 마우스 모드(게임 실행 시 자동 게임패드 복귀), 커스텀 매크로, AYANEO 하드웨어 버튼, 터치스크린 엣지 제스처를 지원합니다.

## 디자인 및 다국어 지원

- **모노크롬 다크·라이트 테마** — 게임 콘텐츠에 집중할 수 있는 절제된 모노크롬 다크/라이트 모드를 제공하며, 퀵 메뉴 투명도 조절과 움직임 줄이기(Reduce Motion) 옵션을 지원합니다.
- **영어·한국어(`EN` / `KO`) 즉시 전환** — `Pretendard` 웹폰트를 내장해 핸드헬드와 데스크톱 화면 모두에서 깔끔한 한글·영문 가독성을 유지합니다.

---

## 지원 하드웨어 매트릭스

| 기능 | AYANEO 2 / AMD Ryzen 핸드헬드 | 일반 Windows 10/11 PC |
| :--- | :---: | :---: |
| 통합 게임 라이브러리, 컬렉션, 플레이 기록, 스포트라이트 | 완전 지원 | 완전 지원 |
| 퀵 메뉴 오버레이, HUD(ETW/RTSS), 밝기·볼륨·오디오 | 완전 지원 | 완전 지원 |
| XInput UI 탐색, 데스크톱 마우스 모드, 매크로 | 완전 지원 | 완전 지원 |
| 스크린샷, FFmpeg 영상 녹화 및 인스턴트 리플레이 | 완전 지원 | 완전 지원 |
| Magpie 업스케일링 연동 | 완전 지원 | 완전 지원 |
| 터치 엣지 제스처 및 가상 키보드·터치패드 | 완전 지원 | 터치 지원 PC |
| Ryzen SMU TDP·온도 제한 (PawnIO / `libryzenadj`) | 완전 지원 | 지원 AMD Ryzen APU |
| EC 팬 커브, 충전 제한·바이패스, RGB, 하드웨어 버튼 | 완전 지원 (AYANEO 2 EC) | 자동 비활성화 |

> 핸드헬드가 아닌 PC나 PawnIO가 설치되지 않은 환경에서도 EC/SMU 전용 제어만 안전하게 비활성화되며, 런처와 오버레이 기능은 정상 동작합니다.

---

## 시스템 요구 사항

### 필수 환경
- **OS:** Windows 10 (빌드 19041 이상) 또는 Windows 11 (64비트)
- **.NET 8 Desktop Runtime:** 자체 포함(self-contained) 배포판(`dist/ezgmhub_v<ver>.zip`)에는 내장되어 있으며, 프레임워크 종속 빌드에서만 별도 설치 필요
- **Microsoft Edge WebView2 Runtime:** Windows 11 및 최신 Windows 10에 기본 포함

### 선택 연동 도구
- **[PawnIO](https://github.com/namazso/PawnIO):** Ryzen SMU TDP 및 AYANEO EC 팬·RGB·충전 제어에 권장 (Windows 메모리 무결성 / HVCI 호환)
- **FFmpeg:** 영상 녹화 및 인스턴트 리플레이에 필요 (`PATH` 자동 감지 또는 설정에서 경로 지정)
- **[Magpie](https://github.com/Blinue/Magpie):** FSR, NIS, Lanczos, Anime4K, Nearest 업스케일링 연동
- **RTSS (RivaTuner Statistics Server):** 선택적 프레임 상한 및 텔레메트리 연동

---

## 소스에서 빌드하기

### 사전 준비
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (`net8.0-windows10.0.19041.0`)
- [Node.js 20+](https://nodejs.org/) (`npm` 포함)
- [Python 3.10+](https://www.python.org/) (`scripts/release.py` 실행용)

### 통합 빌드 스크립트 (권장)

```powershell
# 전체 빌드 (React 프론트엔드 + win-x64 자체 포함 .NET 퍼블리시)
python scripts/release.py

# 빌드 후 포터블 ZIP 패키징 -> dist/ezgmhub_v0.0.2.zip
python scripts/release.py --zip
python scripts/verify_release.py dist/ezgmhub_v0.0.2.zip

# 백엔드만 빠르게 재빌드 (npm run build 생략)
python scripts/release.py --skip-frontend

# 프론트엔드만 빌드해 src/EzgmHub.App/wwwroot에 반영
python scripts/release.py --frontend-only

# 빌드 + 자동 QA (--self-test, --diag, --qa-keys, --qa-live)
python scripts/release.py --test --qa-keys --qa-live
```

### 수동 빌드

```powershell
# 1. 프론트엔드 빌드 -> src/EzgmHub.App/wwwroot
cd src/frontend
npm ci
npm run build

# 2. Windows x64 퍼블리시
cd ../EzgmHub.App
dotnet publish EzgmHub.App.csproj -c Release -r win-x64 --self-contained true -o ../../dist/ezgmhub_v0.0.2
```

---

## 기본 조작 및 단축키

### 전역 키보드 단축키

| 동작 | 기본 단축키 |
| :--- | :--- |
| 퀵 메뉴 사이드바 토글 | `Ctrl + Alt + A` |
| 메인 허브 토글 | `Ctrl + Alt + H` |
| 영상 녹화 시작 / 중지 | `Ctrl + Alt + R` |
| 인스턴트 리플레이 저장 | `Ctrl + Alt + S` |
| 스크린샷 캡처 | `Ctrl + Alt + P` |
| 가상 키보드 토글 | `Ctrl + Alt + K` |
| 데스크톱 마우스 모드 토글 | `Ctrl + Alt + M` |

### 게임패드 (XInput)

| 입력 | 기본 동작 |
| :--- | :--- |
| 방향키 / 왼쪽 스틱 | UI 탐색 (데스크톱 마우스 모드에서는 커서 이동) |
| `A` / `B` | 확인 / 뒤로 |
| `LB` / `RB` | 섹션·탭 전환 |
| 바탕화면에서 `LB + RB + Start` 길게 누르기 (0.7초) | 데스크톱 마우스 모드 토글 |

### AYANEO 하드웨어 버튼

| 버튼 | 짧게 누르기 | 길게 누르기 (0.55초) |
| :--- | :--- | :--- |
| `AYA` | 퀵 메뉴 사이드바 토글 | 메인 허브 토글 |
| `Small (Home)` | 바탕화면 보기 | 메인 허브 토글 |
| `LC` | 스크린샷 캡처 | 영상 녹화 시작 / 중지 |
| `RC` | 화상 키보드 토글 | 가상 터치패드 토글 |
| `=` (Equals) | 스포트라이트 열기 | 작업 관리자 열기 |

### 터치 엣지 제스처

| 화면 가장자리 스와이프 | 기본 동작 |
| :--- | :--- |
| 오른쪽 가장자리 | 퀵 메뉴 사이드바 토글 |
| 왼쪽 가장자리 | 뒤로 / 스포트라이트 (게임 중에는 스크린샷) |
| 위쪽 가장자리 | 스포트라이트 열기 |
| 아래쪽 가장자리 | 화상 키보드 토글 |

모든 단축키, 버튼 매핑, 엣지 제스처는 앱 내 **설정(Settings)**에서 변경할 수 있습니다.

---

## 기존 설정에서 마이그레이션하기

- **데이터 및 캡처 경로:** `ezgmhub`는 설정과 로그를 `%LOCALAPPDATA%\ezgmhub\`(`config.json`)에 저장하고, 캡처 파일은 기본적으로 `%USERPROFILE%\Videos\ezgmhub\`에 저장합니다.
- **기존 설정 가져오기:** 이전 로컬 구성(예: `%LOCALAPPDATA%\AYANova\config.json`)을 사용하던 경우, 앱 실행 전 `config.json`을 `%LOCALAPPDATA%\ezgmhub\config.json`으로 복사하면 시작 시 구버전 필드가 자동으로 정리·마이그레이션됩니다.
- **드라이버 전환:** 보안과 HVCI 호환성을 위해 `inpoutx64` 지원은 제거되었습니다. TDP·팬 커브·충전 제한·RGB 제어를 사용하려면 **PawnIO**를 설치하세요.

---

## 기여하기

버그 제보, 기능 제안, 다양한 하드웨어 환경 테스트 피드백을 환영합니다. 개발 환경 구성과 PR 규칙은 [CONTRIBUTING.md](CONTRIBUTING.md)를 참고하세요.

## 라이선스 및 오픈소스 고지

`ezgmhub`는 [MIT 라이선스](LICENSE)로 배포됩니다.
포함되거나 연동되는 서드파티 컴포넌트(PawnIO, RyzenAdj, LibreHardwareMonitor, HidSharp, NAudio, WebView2, TraceEvent, Pretendard, React, Vite, Lucide)의 라이선스와 원본 출처는 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)에서 확인할 수 있습니다.
