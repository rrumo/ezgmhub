// In-memory host used only when the page runs outside WebView2 (vite dev / browser preview).
import { emit } from './bridge';
import { tGlobal } from './i18n';
import type { AppConfig, BootstrapPayload, GameEntry, MediaItem } from './types';

const cdn = (id: string, f: string) => `https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/${id}/${f}`;

function steamGame(id: string, title: string, originalTitle: string, genres: string, extra: Partial<GameEntry> = {}): GameEntry {
  return {
    id: `steam:${id}`,
    source: 'steam',
    appId: id,
    title,
    originalTitle,
    description: '',
    genres,
    developer: '',
    releaseDate: '',
    exePath: '',
    launchUri: `steam://rungameid/${id}`,
    processName: '',
    coverUrl: cdn(id, 'library_600x900.jpg'),
    heroUrl: cdn(id, 'library_hero.jpg'),
    headerUrl: cdn(id, 'header.jpg'),
    logoUrl: cdn(id, 'logo.png'),
    sizeBytes: Math.round((8 + (Number(id) % 90)) * 1e9),
    playTimeSeconds: 0,
    installDir: 'D:\\SteamLibrary',
    koreanPatchStatus: 'official',
    koreanPatchNote: 'Official Korean',
    recommendedFilter: 'FSR',
    recommendedFilterReason: '',
    ...extra,
  };
}

const fh6 = '2483190';
const games: GameEntry[] = [
  steamGame('1245620', 'ELDEN RING', 'ELDEN RING', 'Action · RPG', {
    playTimeSeconds: 312000,
    lastPlayedUtc: new Date(Date.now() - 3600e3).toISOString(),
    hltbMainHours: 60,
    hltbCompleteHours: 135,
    description: 'Rise, Tarnished, and be guided by grace to brandish the power of the Elden Ring and become an Elden Lord in the Lands Between.',
    developer: 'FromSoftware Inc.',
    releaseDate: '2022-02-25',
  }),
  steamGame(fh6, 'Forza Horizon 6', 'Forza Horizon 6', 'Racing · Open World', {
    coverUrl: `https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/${fh6}/711e39803402def82a90e1f31578c64744f952f3/library_capsule.jpg?t=1795104806`,
    heroUrl: `https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/${fh6}/3eeb9970d8a8b6634d114b43e0edba78a7ee1eb6/library_hero.jpg?t=1795104806`,
    headerUrl: `https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/${fh6}/c53fe3362cc3267a5d34aca3e796b90963e0e23f/header_alt_assets_6.jpg?t=1795104806`,
    lastPlayedUtc: new Date(Date.now() - 86400e3).toISOString(),
    playTimeSeconds: 54000,
    description: 'Explore an expansive open world across changing seasons with races, drift events, and hundreds of customizable vehicles.',
    developer: 'Playground Games',
  }),
  steamGame('1687950', 'Persona 5 Royal', 'Persona 5 Royal', 'RPG', {
    hltbMainHours: 101,
    playTimeSeconds: 210000,
    description: 'Don the mask of Joker and join the Phantom Thieves of Hearts in this acclaimed turn-based JRPG.',
    developer: 'ATLUS',
    releaseDate: '2022-10-21',
  }),
  steamGame('413150', 'Stardew Valley', 'Stardew Valley', 'Simulation · Indie', {
    recommendedFilter: 'Nearest',
    playTimeSeconds: 98000,
    description: 'You inherited your grandfather’s old farm plot in Stardew Valley. Farm, fish, mine, and build a new life.',
    developer: 'ConcernedApe',
    releaseDate: '2016-02-26',
    hltbMainHours: 53,
  }),
  steamGame('1145360', 'Hades', 'Hades', 'Action · Roguelike', {
    playTimeSeconds: 40000,
    description: 'Defy the god of the dead as you hack and slash out of the Underworld in this rogue-like dungeon crawler.',
    developer: 'Supergiant Games',
    releaseDate: '2020-09-17',
    koreanPatchStatus: 'user_patch',
  }),
  steamGame('367520', 'Hollow Knight', 'Hollow Knight', 'Action · Metroidvania'),
  steamGame('2379780', 'Balatro', 'Balatro', 'Card · Roguelike'),
  steamGame('1086940', "Baldur's Gate 3", "Baldur's Gate 3", 'RPG'),
  steamGame('1868140', 'DAVE THE DIVER', 'DAVE THE DIVER', 'Adventure'),
  {
    ...steamGame('0', 'RetroArch', 'RetroArch', 'Emulator'),
    id: 'custom:retroarch',
    source: 'custom',
    appId: null,
    coverUrl: '',
    heroUrl: '',
    headerUrl: '',
    logoUrl: '',
    sizeBytes: 0,
    koreanPatchStatus: 'unknown',
  },
];

const want = Number(new URLSearchParams(location.search).get('count')) || 0;
for (let i = 0; games.length < want; i++) {
  const g = games[i % 9];
  games.push({ ...g, id: `${g.id}#${i}`, title: `${g.title} ${Math.floor(i / 9) + 2}` });
}

const isDesktopMock = new URLSearchParams(location.search).get('pc') === '1';

const config: AppConfig = {
  configVersion: 4,
  theme: {
    activeTheme: 'hub',
    soundEnabled: false,
    colorScheme: (new URLSearchParams(location.search).get('scheme') as any) || 'dark',
    bootIntroEnabled: false,
    bgmEnabled: false,
    bgmVolume: 35,
    customBgmPath: '',
    bgmPreset: 'auto',
    heroBackdropEnabled: true,
    dynamicAccentEnabled: false,
    sidebarLayout: 'single',
    quickMenuOpacity: 84,
    quickMenuDock: 'auto',
    ambientEnabled: true,
    reduceMotion: false,
  },
  performance: {
    autoOptimizeEnabled: true, manualPreset: 'auto', customTdpWatts: 15, fanMode: 'auto', manualFanPercent: 40,
    chargeBypassEnabled: false, batteryTdpCapWatts: 20, thermalCapCelsius: 85, targetPlaytimeMinutes: 0,
    autoPowerScenarioEnabled: true, acScenarioBypassCharge: false, acScenarioBrightness: 85, batteryScenarioBrightness: 60,
    targetFpsAutopilot: 0,
    autoTuneEnabled: true, autoRefreshRate: true, autoFpsCap: true, autoResolution: false,
    chargeLimitEnabled: true, chargeLimitPercent: 80,
    fanCurve: [{ tempC: 45, percent: 0 }, { tempC: 55, percent: 20 }, { tempC: 65, percent: 38 }, { tempC: 75, percent: 60 }, { tempC: 85, percent: 85 }, { tempC: 92, percent: 100 }],
    gpuClockCapMhz: 0, cpuBoostMode: 'auto', lowBatteryWarning: true, overheatWarning: true,
  },
  hud: { style: 'off', position: 'top-left', opacity: 0.86 },
  upscaler: { autoUpscaleEnabled: false, filter: 'FSR', sharpness: 0.65, magpiePath: '' },
  controller: {
    autoMouseMode: true, manualMouseMode: false, mouseSensitivity: 1, leftDeadzone: 0.08, rightDeadzone: 0.08,
    triggerThreshold: 0.12, vibrationStrength: 80, microHapticsEnabled: true, swapAbxy: false, autoSyncGlyphsWithTheme: false,
    rgbMode: 'solid', rgbColorHex: '#FFFFFF', rgbBrightness: 80,
    buttonMappings: { AYA: 'toggle_sidebar', AYA_HOLD: 'toggle_main', LC: 'take_screenshot', LC_HOLD: 'toggle_record', RC: 'osk_toggle', RC_HOLD: 'touchpad_toggle', EQUALS: 'open_spotlight', EQUALS_HOLD: 'task_manager' },
    virtualKeyboardEnabled: false, touchPadOverlayEnabled: false,
  },
  touchGestures: {
    enabled: true, globalEdgeZonesEnabled: true, suppressWindowsEdgeSwipe: false, edgeZoneWidthPx: 24, swipeThresholdPx: 54,
    rightEdgeAction: 'toggle_sidebar', leftEdgeAction: 'back_or_spotlight', leftEdgeInGameAction: 'take_screenshot',
    topEdgeAction: 'open_spotlight', bottomEdgeAction: 'osk_toggle', twoFingerHorizontalAction: 'switch_tab', threeFingerTapAction: 'take_screenshot',
  },
  recorder: {
    saveDirectory: 'C:\\Users\\me\\Videos\\ezgmhub', videoFps: 60, bitrateMbps: 16, encoderPreference: 'auto', captureMethod: 'gdigrab',
    recordSystemAudio: true, recordMic: false, instantReplayEnabled: false, replayDurationSeconds: 30,
    hotkeys: { Sidebar: 'Ctrl+Alt+A', MainHub: 'Ctrl+Alt+H', RecordToggle: 'Ctrl+Alt+R', SaveReplay: 'Ctrl+Alt+S', Screenshot: 'Ctrl+Alt+P', Keyboard: 'Ctrl+Alt+K', MouseModeToggle: 'Ctrl+Alt+M' },
  },
  sidebarWidgets: [
    { id: 'now_playing', label: 'Now Playing · FPS', enabled: true },
    { id: 'power_presets', label: 'Performance', enabled: true },
    { id: 'battery_guard', label: 'Target Playtime', enabled: true },
    { id: 'display_audio', label: 'Display & Audio', enabled: true },
    { id: 'recorder', label: 'Capture', enabled: true },
    { id: 'fan_rgb', label: 'Fan · Lighting · Charge', enabled: true },
    { id: 'mouse_mode', label: 'Mouse · Keyboard', enabled: true },
    { id: 'bt_audio', label: 'Bluetooth Audio', enabled: true },
    { id: 'macros', label: 'Macros', enabled: true },
    { id: 'upscaler', label: 'Upscaler', enabled: false },
    { id: 'connectivity', label: 'Connectivity · Power', enabled: true },
  ],
  perGameProfiles: {
    'steam:1245620': {
      autoTier: 'auto', mouseOverride: 'auto', playTimeSeconds: 312000, pinned: true, launchArgs: '', forceBorderlessWindowed: false,
      autoTune: { state: 'tuned', targetFps: 40, tdpBattery: 13, tdpAc: 15, refreshHz: 40, fpsCap: 40, resolution: '', avgFps: 41.2, low1Fps: 34, updatedUtc: new Date(Date.now() - 86400e3).toISOString() },
    },
    'steam:413150': {
      autoTier: 'auto', mouseOverride: 'auto', playTimeSeconds: 98000, pinned: false, launchArgs: '', forceBorderlessWindowed: false,
      autoTune: { state: 'tuned', targetFps: 60, tdpBattery: 6, tdpAc: 6, refreshHz: 60, fpsCap: 60, resolution: '', avgFps: 60, low1Fps: 58, updatedUtc: new Date(Date.now() - 3 * 86400e3).toISOString() },
    },
  },
  general: {
    language: (new URLSearchParams(location.search).get('lang') as any) || 'auto',
    startWithWindows: false, startMinimizedToTray: true, forceHardwareMode: false, wakeupHealerEnabled: true,
    autoHibernateIdleMinutes: 0, hideWhilePlaying: true, returnAfterGame: true,
  },
  collections: [
    { id: 'c1', name: 'Quick Sessions', gameIds: ['steam:413150', 'steam:2379780', 'steam:1145360'] },
    { id: 'c2', name: 'RPG', gameIds: ['steam:1245620', 'steam:1687950', 'steam:1086940'] },
  ],
  macros: [{ id: 'm1', name: 'Quick Save', steps: [{ keys: 'F5', delayMs: 0 }] }],
  widgets: { weatherEnabled: true, weatherCity: 'Seoul', calendarEnabled: false, icalUrl: '' },
  integrations: { steamGridDbApiKey: '', updateRepo: '', achievementsEnabled: true },
  library: { sort: 'recent', notifyNewInstalls: true, autoAddDesktop: true, ignoredPaths: [] },
};

const telemetry = {
  deviceManufacturer: isDesktopMock ? 'Windows' : 'Handheld',
  deviceModel: isDesktopMock ? 'Windows Desktop PC' : 'Windows Handheld PC',
  cpuName: 'AMD Ryzen 7 6800U with Radeon Graphics',
  gpuName: 'AMD Radeon(TM) Graphics',
  gpuDriverVersion: '31.0.21912.14',
  isAyaneoDevice: !isDesktopMock,
  isAmdApu: !isDesktopMock,
  isElevated: true,
  pawnIoReady: !isDesktopMock,
  ryzenAdjReady: !isDesktopMock,
  simulationMode: isDesktopMock,
  cpuUsagePercent: 12,
  gpuUsagePercent: 6,
  cpuTempC: 52,
  gpuTempC: 49,
  gpuClockMhz: 400,
  currentTdpWatts: 8.1,
  targetTdpWatts: 8,
  fanPercent: 0,
  fanAuto: true,
  fanWriteVerified: !isDesktopMock,
  rgbWriteOk: !isDesktopMock,
  acpiEcReady: !isDesktopMock,
  hardwareNote: 'Hardware control ready',
  ramUsedMb: 6200,
  ramTotalMb: 15600,
  batteryPercent: 76,
  isPluggedIn: isDesktopMock,
  batteryMinutesRemaining: isDesktopMock ? 0 : 184,
  batteryRemainingWh: isDesktopMock ? 0 : 38,
  batteryFullWh: isDesktopMock ? 0 : 50.25,
  dischargeRateWatts: isDesktopMock ? 0 : 11.8,
  estimatedMinutesLeft: isDesktopMock ? 0 : 184,
  activePowerScenario: isDesktopMock ? 'AC' : 'Battery',
  foregroundProcess: 'ezgmhub',
  foregroundTitle: '',
  foregroundIsFullscreen: false,
  optimizerStatus: 'Idle · 8W · Auto',
  mouseModeActive: false,
  liveFps: 0,
  timestampUtc: new Date().toISOString(),
  fpsLow1: 0,
  fpsSource: '',
  chargeRateWatts: 0,
  chargeLimitHolding: false,
  refreshRate: 60,
  autoTuneNote: '',
  activeGameId: '',
  activeGameTitle: '',
  activeGameMinutes: 0,
};

if (new URLSearchParams(location.search).get('game')) {
  Object.assign(telemetry, {
    activeGameId: 'steam:1245620', activeGameTitle: 'ELDEN RING', activeGameMinutes: 47, foregroundProcess: 'eldenring', foregroundTitle: 'ELDEN RING', foregroundIsFullscreen: true,
    liveFps: 41, fpsLow1: 35, fpsSource: 'etw', currentTdpWatts: 13.2, targetTdpWatts: 13, cpuTempC: 71, gpuUsagePercent: 94,
    autoTuneNote: '40fps target · 13W locked (Tuned)', optimizerStatus: 'ELDEN RING · 40fps · 13W', fanAuto: false, fanPercent: 46,
  });
}

const media: MediaItem[] = games.slice(0, 6).map((g, i) => ({
  id: `m${i}`, fileName: `${g.originalTitle}_${i}.png`, fullPath: '', mediaUrl: g.headerUrl || cdn('413150', 'header.jpg'),
  type: i === 2 ? 'video' : 'image', gameFolder: g.title, sizeBytes: 2_400_000, createdAtIso: new Date(Date.now() - i * 7200e3).toISOString(),
}));

const boot: BootstrapPayload = {
  config,
  capabilities: {
    vendor: telemetry.deviceManufacturer,
    modelName: telemetry.deviceModel,
    isAyaneoDevice: !isDesktopMock,
    isAmdApu: !isDesktopMock,
    supportsTdp: !isDesktopMock,
    supportsFanControl: !isDesktopMock,
    supportsRgb: !isDesktopMock,
    supportsChargeLimit: !isDesktopMock,
    supportsHardwareButtons: !isDesktopMock,
    hasBattery: !isDesktopMock,
  },
  telemetry,
  displayAudio: {
    brightness: 62, brightnessSupported: !isDesktopMock, volume: 40, muted: false, currentResolution: '1920x1200', currentRefreshRate: 60,
    availableResolutions: ['1920x1200', '1680x1050', '1280x800'], availableRefreshRates: [60, 50, 40],
    wifiAvailable: true, wifiEnabled: true, bluetoothAvailable: true, bluetoothEnabled: false,
  },
  recorder: { isRecording: false, isReplayActive: false, elapsedSeconds: 0, activeEncoder: 'h264_amf', ffmpegAvailable: false, ffmpegPath: '' },
  games,
  tools: [
    { id: 'pawnio', name: 'PawnIO', category: 'Core', description: 'Signed driver for fan, lighting, charge, and TDP control', installed: !isDesktopMock, installedVersion: isDesktopMock ? 'None' : 'Active', latestVersion: '', installMethod: 'github', sourceUrl: '', statusNote: '' },
    { id: 'ffmpeg', name: 'FFmpeg', category: 'Capture', description: 'Required for video recording and replay buffer', installed: false, installedVersion: 'None', latestVersion: '', installMethod: 'download', sourceUrl: '', statusNote: '' },
    { id: 'magpie', name: 'Magpie', category: 'Upscale', description: 'Upscale windowed games with FSR and other filters', installed: false, installedVersion: 'None', latestVersion: '', installMethod: 'github', sourceUrl: '', statusNote: '' },
    { id: 'vigembus', name: 'ViGEmBus', category: 'Controller', description: 'Virtual gamepad driver for external remappers', installed: false, installedVersion: 'None', latestVersion: '', installMethod: 'github', sourceUrl: '', statusNote: 'Optional' },
    { id: 'rtss', name: 'RivaTuner (RTSS)', category: 'FPS', description: 'FPS telemetry and per-game frame rate limiting', installed: false, installedVersion: 'None', latestVersion: '', installMethod: 'manual', sourceUrl: '', statusNote: 'Optional' },
  ],
  magpieInstalled: false,
  playStats: {
    totalMinutesAllTime: 12880, totalMinutes7Days: 742, streakDays: 4, favoriteGenre: 'RPG', mostPlayedTitle: 'ELDEN RING',
    daily7Days: ['Thu', 'Fri', 'Sat', 'Sun', 'Mon', 'Tue', 'Wed'].map((label, i) => ({ dateKey: `d${i}`, label, minutes: [40, 95, 180, 210, 30, 72, 115][i] })),
    topGames: games.slice(0, 4).map((g, i) => ({ id: g.id, title: g.title, coverUrl: g.coverUrl, genres: g.genres, minutes: [320, 180, 140, 60][i] })),
  },
  healerHistory: [],
  customBgmUrl: null,
  isFullscreen: true,
  appVersion: '0.0.2 (Preview)',
  edgeSwipeSuppressed: false,
  fpsMonitor: 'Active',
  rtssInstalled: false,
};

function cloneCfg() {
  return JSON.parse(JSON.stringify(config)) as AppConfig;
}

function pushConfig() {
  const c = cloneCfg();
  setTimeout(() => emit('config:updated', c), 0);
  return c;
}

const sectionFor: Record<string, keyof AppConfig> = {
  'config.setTheme': 'theme',
  'config.setHud': 'hud',
  'config.setGeneral': 'general',
  'config.setTouchGestures': 'touchGestures',
  'config.setHomeWidgets': 'widgets',
  'config.setLibrary': 'library',
  'config.setIntegrations': 'integrations',
  'perf.set': 'performance',
  'perf.setBatteryGuard': 'performance',
  'controller.set': 'controller',
  'upscaler.set': 'upscaler',
  'recorder.setConfig': 'recorder',
};

setInterval(() => {
  telemetry.cpuUsagePercent = Math.round(8 + Math.random() * 10);
  telemetry.cpuTempC = Math.round((telemetry.activeGameId ? 69 : 50) + Math.random() * 4);
  if (telemetry.activeGameId) telemetry.liveFps = 39 + Math.round(Math.random() * 2);
  telemetry.timestampUtc = new Date().toISOString();
  emit('telemetry:update', { ...telemetry });
}, 2500);

export async function mockRpc(method: string, params: any): Promise<any> {
  await new Promise((r) => setTimeout(r, 60));
  const section = sectionFor[method];
  if (section) {
    Object.assign(config[section] as object, params ?? {});
    const c = pushConfig();
    if (method.startsWith('perf.')) return { config: c, telemetry: { ...telemetry } };
    return c;
  }
  switch (method) {
    case 'app.getBootstrap':
      return { ...boot, config: cloneCfg() };
    case 'display.getState':
    case 'display.setBrightness':
    case 'audio.setVolume':
    case 'audio.setMute':
    case 'system.toggleRadio':
    case 'display.setMode':
      if (params?.value != null) {
        if (method === 'display.setBrightness') boot.displayAudio.brightness = params.value;
        else boot.displayAudio.volume = params.value;
      }
      if (method === 'audio.setMute') boot.displayAudio.muted = params.muted;
      if (method === 'system.toggleRadio') {
        if (params.kind === 'bluetooth') boot.displayAudio.bluetoothEnabled = params.enabled;
        else boot.displayAudio.wifiEnabled = params.enabled;
      }
      return { ...boot.displayAudio };
    case 'games.scan':
    case 'games.list':
      return games;
    case 'games.searchKorean':
      return games.filter((g) => g.source === 'steam').slice(0, 4).map((g) => ({ ...g, source: 'steam_search' }));
    case 'games.setProfile':
      config.perGameProfiles[params.gameId] = params.profile;
      return { config: pushConfig(), games };
    case 'stats.getSummary':
      return boot.playStats;
    case 'media.list':
      return media;
    case 'tools.scan':
      return boot.tools;
    case 'tools.install': {
      for (let p = 0; p <= 100; p += 20) {
        await new Promise((r) => setTimeout(r, 250));
        emit('tools:progress', { toolId: params.toolId, percent: p, message: `${p}%` });
      }
      const t = boot.tools.find((x) => x.id === params.toolId);
      if (t) { t.installed = true; t.installedVersion = tGlobal('common.installed'); }
      return { ok: true, message: tGlobal('common.installed'), tools: boot.tools };
    }
    case 'diagnostics.run':
      return [
        { id: 'device', name: 'Device', status: 'pass', detail: `${telemetry.deviceModel} · ${telemetry.cpuName}` },
        { id: 'admin', name: 'Privileges', status: 'pass', detail: 'Administrator' },
        { id: 'controller', name: 'Controller', status: 'pass', detail: 'XInput slot 0 connected' },
        { id: 'ffmpeg', name: 'FFmpeg', status: 'warn', detail: 'Not installed', actionId: 'install_ffmpeg', actionLabel: tGlobal('cap.installFfmpeg') },
      ];
    case 'diagnostics.getHealth':
      return {
        batteryDesignWh: 50.25, batteryFullWh: 46.1, batteryHealthPercent: 92, batteryWearPercent: 8, batteryCycleCount: 143,
        batteryHealthStatus: 'Good', elevatedForSmart: true, checkedAtIso: new Date().toISOString(),
        drives: [{ model: 'WD SN740 1TB', driveLetter: 'C:', totalGb: 953, freeGb: 312, usedPercent: 67, temperatureC: 41, wearPercent: 3, healthStatus: 'Healthy', smartSupported: true }],
      };
    case 'updates.check':
      return { appVersion: '0.0.2', deviceModel: telemetry.deviceModel, gpuName: telemetry.gpuName, gpuDriverVersion: telemetry.gpuDriverVersion, amdDriverUrl: '', pawnIoLatest: '2.2.0', magpieLatest: 'v0.12.1' };
    case 'healer.healNow':
      return { healed: { timestampIso: new Date().toISOString(), trigger: 'Manual', summary: 'Reapplied', actionsTaken: [] }, history: [] };
    case 'recorder.toggleRecord':
      boot.recorder.isRecording = !boot.recorder.isRecording;
      return { ...boot.recorder };
    case 'recorder.screenshot':
      return { file: 'shot.png', status: boot.recorder };
    case 'controller.toggleMouse':
      telemetry.mouseModeActive = !telemetry.mouseModeActive;
      return { mouseMode: telemetry.mouseModeActive };
    case 'controller.setLiveMonitor':
      return { ok: true };
    case 'battery.history': {
      const now = Date.now();
      const out = [];
      let pct = 100;
      for (let i = 0; i < 12 * 30; i++) {
        const t = Math.round((now - (12 * 30 - i) * 120e3) / 1000);
        const playing = i > 90 && i < 200;
        const ac = i > 260 && i < 300;
        pct = Math.max(4, Math.min(100, pct + (ac ? 0.9 : playing ? -0.42 : -0.12)));
        out.push({ t, pct: Math.round(pct), w: ac ? -18 : playing ? 17 + Math.random() * 3 : 6 + Math.random() * 2, ac, game: playing ? 'ELDEN RING' : '' });
      }
      return out;
    }
    case 'widgets.get':
      return {
        weather: config.widgets.weatherEnabled ? { place: config.widgets.weatherCity || 'Seoul', temp: 14, max: 18, min: 9, code: 2, isDay: true, text: 'Partly Cloudy' } : null,
        calendar: config.widgets.calendarEnabled ? { title: 'Team Sync', startIso: new Date(Date.now() + 3 * 3600e3).toISOString(), allDay: false } : null,
      };
    case 'bluetooth.list':
      return [
        { id: 'bt1', name: 'Galaxy Buds3 Pro', connected: true },
        { id: 'bt2', name: 'WH-1000XM5', connected: false },
      ];
    case 'bluetooth.connect': {
      const devs = [
        { id: 'bt1', name: 'Galaxy Buds3 Pro', connected: true },
        { id: 'bt2', name: 'WH-1000XM5', connected: false },
      ].map((d) => (d.id === params?.id ? { ...d, connected: !!params?.connect } : d));
      return { ok: true, devices: devs };
    }
    case 'cleanup.scan':
      return [
        { id: 'temp', label: 'Windows Temp Files', note: '', bytes: 2_840_000_000 },
        { id: 'dxcache', label: 'DirectX Shader Cache', note: 'Rebuilds briefly on next game launch', bytes: 1_120_000_000 },
        { id: 'amdcache', label: 'AMD Shader Cache', note: '', bytes: 640_000_000 },
        { id: 'steamshader', label: 'Steam Shader Cache', note: 'May cause brief stutter on first launch', bytes: 3_900_000_000 },
        { id: 'crash', label: 'Crash Dumps & Logs', note: '', bytes: 310_000_000 },
      ];
    case 'cleanup.run':
      return { freedBytes: 4_910_000_000, skipped: 3 };
    case 'games.achievements':
      return {
        available: true, message: '', unlocked: 27, total: 42,
        items: Array.from({ length: 12 }, (_, i) => ({
          name: ['Elden Lord', 'First Great Rune', 'Shardbearer', 'Legendary Armaments', 'Shadow of the Erdtree', 'Dragon Heart'][i % 6] + (i >= 6 ? ' II' : ''),
          description: 'Achievement description', icon: '', unlocked: i % 3 !== 2, unlockedUtc: new Date(Date.now() - i * 86400e3 * 4).toISOString(),
        })),
      };
    case 'games.art.search':
      return games.filter((g) => g.coverUrl).slice(0, 6).map((g) => (params?.kind === 'hero' ? g.heroUrl : params?.kind === 'logo' ? g.logoUrl : g.coverUrl));
    case 'games.art.set':
      return { config: pushConfig(), games };
    case 'collections.set':
      config.collections = params.collections;
      return pushConfig();
    case 'macros.set':
      config.macros = params.macros;
      return pushConfig();
    case 'macros.run':
      return { ok: true };
    case 'games.launch': {
      const g = games.find((x) => x.id === params?.gameId);
      setTimeout(() => {
        Object.assign(telemetry, { activeGameId: g?.id ?? '', activeGameTitle: g?.title ?? '', activeGameMinutes: 0, liveFps: 58 });
        emit('game:entered', { id: g?.id, title: g?.title });
        emit('telemetry:update', { ...telemetry });
      }, 2200);
      return { launched: !!g };
    }
    case 'games.findDesktop':
      return [
        { path: 'C:\\Users\\me\\Desktop\\Hollow Quest', title: 'Hollow Quest', target: 'C:\\Users\\me\\Desktop\\Hollow Quest\\HollowQuest.exe', score: 9, reason: 'Unity · Steam SDK', confident: true, alreadyAdded: false },
        { path: 'C:\\Users\\me\\Desktop\\Celeste.url', title: 'Celeste', target: 'steam://rungameid/504230', score: 10, reason: 'Steam Shortcut', confident: true, alreadyAdded: false },
        { path: 'C:\\Users\\me\\Desktop\\tool', title: 'MyTool', target: 'C:\\Users\\me\\Desktop\\tool\\run.exe', score: 3, reason: 'XInput', confident: false, alreadyAdded: false },
      ];
    case 'games.pickFolder':
      return 'D:\\Games';
    case 'games.rename': {
      const g = games.find((x) => x.id === params.gameId);
      const prof = (config.perGameProfiles[params.gameId] ??= {} as any);
      if (g) { g.storeTitle ??= g.title; prof.customTitle = params.title || null; g.title = params.title || g.storeTitle!; }
      return { config: pushConfig(), games };
    }
    case 'games.addDesktop':
      return { added: (params?.targets ?? []).length, games };
    case 'games.resume':
      return { ok: !!telemetry.activeGameId };
    case 'games.quit': {
      if (!telemetry.activeGameId) return { ok: false, message: tGlobal('flow.resumeNotFound') };
      const title = telemetry.activeGameTitle;
      const id = telemetry.activeGameId;
      Object.assign(telemetry, { activeGameId: '', activeGameTitle: '', activeGameMinutes: 0, liveFps: 0 });
      setTimeout(() => { emit('telemetry:update', { ...telemetry }); emit('game:ended', { id, title, minutes: 47, avgFps: 41 }); }, 300);
      return { ok: true, message: tGlobal('flow.quitOk') };
    }
    case 'perf.setSessionCap': {
      const gid = telemetry.activeGameId;
      if (!gid) return { applied: false, gameId: '', message: tGlobal('flow.resumeNotFound'), config: cloneCfg() };
      const p = (config.perGameProfiles[gid] ??= { autoTier: 'auto', mouseOverride: 'auto', playTimeSeconds: 0, pinned: false, launchArgs: '', forceBorderlessWindowed: false });
      p.fpsCapOverride = params.fps < 0 ? null : params.fps;
      return { applied: true, gameId: gid, message: params.fps > 0 ? `${params.fps}fps` : tGlobal('common.off'), config: pushConfig() };
    }
    case 'perf.oneClick': {
      const p = config.performance;
      p.autoOptimizeEnabled = true;
      p.manualPreset = 'auto';
      p.autoTuneEnabled = true;
      p.autoRefreshRate = true;
      if (p.fanMode === 'manual') p.fanMode = 'auto';
      pushConfig();
      return { changed: 1, message: tGlobal('qm.oneClickTitle'), config };
    }
    case 'perf.resetLearning':
      if (config.perGameProfiles[params?.gameId]) config.perGameProfiles[params.gameId].autoTune = null;
      return pushConfig();
    case 'update.check':
      return config.integrations.updateRepo ? { configured: true, current: '0.0.2', latest: '0.0.2', newer: false } : { configured: false };
    case 'backup.save':
      return { saved: true, path: 'C:\\Users\\me\\Documents\\ezgmhub-backup.zip' };
    case 'backup.restore':
      return { ok: false, message: tGlobal('mock.restorePreview') };
    default:
      return true;
  }
}
