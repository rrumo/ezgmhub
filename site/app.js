(function () {
  var copy = {
    en: {
      skip: "Skip to content",
      navFeatures: "Features",
      navHardware: "Hardware",
      navStart: "Get started",
      kicker: "Windows x64 · English and 한국어",
      heroTitle: "A controller-first game launcher for Windows handhelds and PCs.",
      heroLede: "Scan installed libraries, launch a game with the pad, open the Quick Menu during play, and save the last 30 seconds when FFmpeg is available.",
      ctaDownload: "Download Latest Release",
      ctaGithub: "View on GitHub",
      heroReq: "Requires Windows 11 or Windows 10 build 19041 or later, and the Microsoft Edge WebView2 Runtime. The portable ZIP includes .NET 8.",
      shotCaption: "Home and Quick Menu in demo mode. Playtime and sensor readings are simulated. Game artwork belongs to its respective owners.",
      featuresTitle: "What ezgmhub does",
      featuresLede: "Library scanning, in-game controls, power tuning, and capture stay in one Windows app.",
      featLibTitle: "Controller-first library",
      featLibBody: "Scans Steam and Epic Games first, then GOG, Ubisoft Connect, Xbox, EA, and Battle.net. Detection depends on how each game was installed. Games still use their original launchers and accounts. Missing titles can be added by dropping an .exe or .lnk onto the window.",
      featMenuTitle: "In-game Quick Menu",
      featMenuBody: "Press Ctrl+Alt+A during a game to open the Quick Menu. Switch audio outputs, change brightness and volume, or bring up the on-screen keyboard. Ctrl+Alt+H brings the hub back. The HUD can show FPS and frame times.",
      featTdpTitle: "Per-game power tuning",
      featTdpBody: "On supported AMD Ryzen APUs, Auto Optimization learns separate TDP, frame-cap, and refresh-rate settings for each game on battery and on AC power. Automatic optimization is on by default on supported devices. Review Performance → Auto Optimization on first launch.",
      featReplayTitle: "Instant replay buffer",
      featReplayBody: "Screenshots use Ctrl+Alt+P. Recording and instant replay need FFmpeg. Turn on Capture → Replay Buffer after each launch, then press Ctrl+Alt+S to save the last 30 seconds by default. Replay length can be set from 5 to 300 seconds.",
      hwTitle: "What works on your device",
      hwLede: "Library, search, and screenshots run on Windows x64. Hardware controls depend on the device, firmware, and drivers.",
      hwColFeature: "Feature",
      hwColReq: "Requirements",
      hwLib: "Library, search, play history, and screenshots",
      hwLibReq: "Windows x64 with WebView2. English and Korean, light and dark themes.",
      hwPad: "Controller navigation and edge swipes",
      hwPadReq: "An XInput controller and a touchscreen, respectively.",
      hwRec: "Recording and replay",
      hwRecReq: "FFmpeg. Put ffmpeg.exe and ffprobe.exe in the app’s tools folder or on the Windows PATH.",
      hwTdp: "Power limits (TDP) and thermal controls",
      hwTdpReq: "A supported AMD Ryzen APU with PawnIO or a compatible RyzenAdj setup.",
      hwFan: "Fan curves, charge limits, RGB, and hardware buttons",
      hwFanReq: "Designed around AYANEO 2. Fan, charging, and lighting controls depend on firmware and PawnIO support.",
      hwNote: "Optional integrations include Magpie for upscaling and RTSS for frame limiting.",
      startTitle: "Get started",
      startLede: "Extract the portable ZIP and run ezgmhub.exe. No installer is required.",
      start1: "If ezgmhub is already running, exit it from the system tray. Extract the entire ZIP to a new folder and run ezgmhub.exe.",
      start2: "Select a game on Home and press A. If a game is missing, drop its executable (.exe) or shortcut (.lnk) onto the window.",
      start3: "Press Ctrl+Alt+A in a game to open the Quick Menu. Use Ctrl+Alt+H to bring the hub back.",
      ctaControls: "Default controls",
      homeAlt: "Home screen with the game carousel, playtime, and controller prompts",
      sideAlt: "Quick Menu showing performance, brightness, and volume controls",
      title: "ezgmhub — Controller-first game launcher for Windows handhelds",
      description: "ezgmhub is a controller-first game launcher for Windows handhelds and PCs. Scan Steam, Epic, GOG, Xbox, EA, Ubisoft, and Battle.net libraries, open the Quick Menu in-game, and save instant replays."
    },
    ko: {
      skip: "본문으로 건너뛰기",
      navFeatures: "기능",
      navHardware: "지원 기기",
      navStart: "시작하기",
      kicker: "Windows x64 · 한국어와 English",
      heroTitle: "Windows 휴대용 게임기와 PC를 위한 게임 런처입니다.",
      heroLede: "설치된 라이브러리를 찾고, 게임패드로 실행하고, 플레이 중 빠른 메뉴를 열고, FFmpeg가 있으면 직전 30초를 저장합니다.",
      ctaDownload: "최신 릴리스 다운로드",
      ctaGithub: "GitHub에서 보기",
      heroReq: "Windows 11 또는 Windows 10 빌드 19041 이상과 Microsoft Edge WebView2 런타임이 필요합니다. 휴대용 ZIP에 .NET 8이 들어 있습니다.",
      shotCaption: "홈과 빠른 메뉴의 데모 화면입니다. 플레이 시간과 센서 수치는 예시이며 게임 이미지의 권리는 각 권리자에게 있습니다.",
      featuresTitle: "ezgmhub가 하는 일",
      featuresLede: "라이브러리 검색, 게임 중 조작, 전력 조정, 캡처를 하나의 Windows 앱에서 다룹니다.",
      featLibTitle: "게임패드 중심 라이브러리",
      featLibBody: "Steam과 Epic Games를 먼저 검색한 뒤 GOG, Ubisoft Connect, Xbox, EA, Battle.net에서 설치한 게임도 찾습니다. 설치 방식에 따라 일부 게임은 목록에 나타나지 않을 수 있습니다. 게임 실행에는 원래 런처와 계정이 필요합니다. 목록에 없는 게임은 실행 파일(.exe)이나 바로가기(.lnk)를 창에 끌어다 놓으면 추가할 수 있습니다.",
      featMenuTitle: "게임 중 빠른 메뉴",
      featMenuBody: "게임 중에 Ctrl+Alt+A를 누르면 빠른 메뉴가 열립니다. 오디오 출력 장치를 바꾸거나 밝기와 볼륨을 조절하고, 화상 키보드를 열 수 있습니다. Ctrl+Alt+H로 메인 화면을 다시 엽니다. HUD를 켜면 초당 프레임 수와 프레임 시간이 표시됩니다.",
      featTdpTitle: "게임별 전력 조정",
      featTdpBody: "지원되는 AMD Ryzen APU에서는 자동 최적화가 게임마다 배터리 사용 시와 전원 연결 시의 TDP, 프레임 제한, 주사율을 따로 학습합니다. 지원 기기에서는 자동 최적화가 기본으로 켜져 있습니다. 처음 실행할 때 성능 메뉴에서 설정을 확인하세요.",
      featReplayTitle: "즉시 리플레이 버퍼",
      featReplayBody: "스크린샷은 Ctrl+Alt+P로 찍습니다. 녹화와 즉시 리플레이에는 FFmpeg가 필요합니다. 앱을 실행할 때마다 캡처 메뉴에서 리플레이 버퍼를 켠 뒤 Ctrl+Alt+S로 저장하세요. 기본 저장 구간은 30초이며, 5초에서 300초까지 설정할 수 있습니다.",
      hwTitle: "기기별 지원 범위",
      hwLede: "라이브러리, 검색, 스크린샷은 Windows x64에서 동작합니다. 하드웨어 제어는 기기, 펌웨어, 드라이버에 따라 달라집니다.",
      hwColFeature: "기능",
      hwColReq: "필요한 환경",
      hwLib: "라이브러리, 검색, 플레이 기록, 스크린샷",
      hwLibReq: "Windows x64와 WebView2. 한국어·영어, 다크·라이트 테마 지원.",
      hwPad: "게임패드 탐색과 화면 가장자리 제스처",
      hwPadReq: "각각 XInput 컨트롤러와 터치스크린.",
      hwRec: "녹화와 리플레이",
      hwRecReq: "FFmpeg. ffmpeg.exe와 ffprobe.exe를 앱 폴더의 tools에 두거나 Windows PATH에 추가.",
      hwTdp: "전력 한도(TDP)와 온도 제어",
      hwTdpReq: "호환되는 AMD Ryzen APU와 PawnIO 또는 호환되는 RyzenAdj 환경.",
      hwFan: "팬 곡선, 충전 제한, RGB 조명, 본체 버튼",
      hwFanReq: "AYANEO 2 기준. 팬·충전·조명 제어는 펌웨어와 PawnIO 지원 여부에 따라 달라짐.",
      hwNote: "화면 확대에는 Magpie, FPS 제한에는 RTSS를 연동할 수 있습니다.",
      startTitle: "처음 실행하기",
      startLede: "휴대용 ZIP을 풀고 ezgmhub.exe를 실행하면 됩니다. 설치 프로그램은 필요하지 않습니다.",
      start1: "기존 버전이 실행 중이면 작업 표시줄의 알림 영역에서 앱을 종료하세요. ZIP 파일을 새 폴더에 모두 풀고 ezgmhub.exe를 실행하세요.",
      start2: "홈에서 게임을 선택한 뒤 게임패드의 A 버튼을 누르세요. 목록에 없는 게임은 실행 파일(.exe)이나 바로가기(.lnk)를 창에 끌어다 놓으면 추가할 수 있습니다.",
      start3: "게임 중에 Ctrl+Alt+A를 누르면 빠른 메뉴가 열립니다. Ctrl+Alt+H로 메인 화면을 다시 열 수 있습니다.",
      ctaControls: "기본 조작과 단축키",
      homeAlt: "게임 목록과 플레이 시간, 게임패드 조작법이 보이는 홈 화면",
      sideAlt: "게임 성능과 기기 설정을 보여 주는 빠른 메뉴",
      title: "ezgmhub — Windows 휴대용 게임기와 PC를 위한 게임 런처",
      description: "ezgmhub는 Windows 휴대용 게임기와 PC를 위한 게임 런처입니다. Steam, Epic, GOG, Xbox, EA, Ubisoft, Battle.net 라이브러리를 찾고, 게임 중 빠른 메뉴를 열고, 즉시 리플레이를 저장합니다."
    }
  };

  var shots = {
    en: { home: "assets/home-en.png", side: "assets/sidebar-en.png" },
    ko: { home: "assets/home-ko.png", side: "assets/sidebar-ko.png" }
  };

  function detectLang() {
    var stored = null;
    try { stored = localStorage.getItem("ezgmhub-lang"); } catch (e) {}
    if (stored === "en" || stored === "ko") return stored;
    var nav = (navigator.language || navigator.userLanguage || "en").toLowerCase();
    return nav.indexOf("ko") === 0 ? "ko" : "en";
  }

  function applyLang(lang) {
    var dict = copy[lang] || copy.en;
    document.documentElement.lang = lang;
    document.title = dict.title;
    var meta = document.querySelector('meta[name="description"]');
    if (meta) meta.setAttribute("content", dict.description);

    document.querySelectorAll("[data-i18n]").forEach(function (el) {
      var key = el.getAttribute("data-i18n");
      if (dict[key]) el.textContent = dict[key];
    });

    var home = document.querySelector('[data-shot="home"]');
    var side = document.querySelector('[data-shot="side"]');
    if (home) {
      home.src = shots[lang].home;
      home.alt = dict.homeAlt;
    }
    if (side) {
      side.src = shots[lang].side;
      side.alt = dict.sideAlt;
    }

    document.querySelectorAll(".lang-btn").forEach(function (btn) {
      btn.setAttribute("aria-pressed", btn.getAttribute("data-lang") === lang ? "true" : "false");
    });

    var controls = document.querySelector("[data-controls]");
    if (controls) {
      controls.href = lang === "ko"
        ? "https://github.com/rrumo/ezgmhub/blob/main/docs/controls.ko.md"
        : "https://github.com/rrumo/ezgmhub/blob/main/docs/controls.md";
    }
    var readme = document.querySelector("[data-readme]");
    if (readme) {
      readme.href = lang === "ko"
        ? "https://github.com/rrumo/ezgmhub/blob/main/README.ko.md"
        : "https://github.com/rrumo/ezgmhub/blob/main/README.md";
    }

    try { localStorage.setItem("ezgmhub-lang", lang); } catch (e) {}
  }

  document.querySelectorAll(".lang-btn").forEach(function (btn) {
    btn.addEventListener("click", function () {
      applyLang(btn.getAttribute("data-lang"));
    });
  });

  applyLang(detectLang());
})();
