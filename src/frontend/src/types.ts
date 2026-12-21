export type ThemeId = 'hub';

export type SectionId = 'performance' | 'controller' | 'capture' | 'stats' | 'tools' | 'settings';

export type LanguagePref = 'auto' | 'en' | 'ko';

export interface HardwareCapabilities {
  vendor: string;
  modelName: string;
  isAyaneoDevice: boolean;
  isAmdApu: boolean;
  supportsTdp: boolean;
  supportsFanControl: boolean;
  supportsRgb: boolean;
  supportsChargeLimit: boolean;
  supportsHardwareButtons: boolean;
  hasBattery: boolean;
}

export interface SidebarWidgetItem {
  id: string;
  label: string;
  enabled: boolean;
}

export interface GameProfile {
  autoTier: string;
  tdpOverride?: number | null;
  autoUpscale?: boolean | null;
  mouseOverride: string;
  playTimeSeconds: number;
  lastPlayedUtc?: string | null;
  pinned: boolean;
  launchArgs: string;
  forceBorderlessWindowed: boolean;
  recommendedUpscaleFilter?: string | null;
  hltbMainHours?: number | null;
  hltbCompleteHours?: number | null;
  autoTune?: AutoTuneResult | null;
  refreshOverride?: number | null;
  resolutionOverride?: string | null;
  fpsCapOverride?: number | null;
  customCoverUrl?: string | null;
  customHeroUrl?: string | null;
  customLogoUrl?: string | null;
  customTitle?: string | null;
}

export interface AutoTuneResult {
  state: 'learning' | 'tuned';
  targetFps: number;
  tdpBattery: number;
  tdpAc: number;
  refreshHz: number;
  fpsCap: number;
  resolution: string;
  avgFps: number;
  low1Fps: number;
  updatedUtc: string;
}

export interface FanPoint { tempC: number; percent: number }
export interface GameCollection { id: string; name: string; gameIds: string[] }
export interface MacroStep { keys: string; delayMs: number }
export interface MacroDef { id: string; name: string; steps: MacroStep[] }

export interface TouchGesturesConfig {
  enabled: boolean;
  globalEdgeZonesEnabled: boolean;
  suppressWindowsEdgeSwipe: boolean;
  edgeZoneWidthPx: number;
  swipeThresholdPx: number;
  rightEdgeAction: string;
  leftEdgeAction: string;
  leftEdgeInGameAction: string;
  topEdgeAction: string;
  bottomEdgeAction: string;
  twoFingerHorizontalAction: string;
  threeFingerTapAction: string;
}

export interface AppConfig {
  configVersion: number;
  theme: {
    activeTheme: string;
    soundEnabled: boolean;
    colorScheme: 'dark' | 'light' | 'auto' | string;
    bootIntroEnabled: boolean;
    bgmEnabled: boolean;
    bgmVolume: number;
    customBgmPath: string;
    bgmPreset: string;
    heroBackdropEnabled: boolean;
    dynamicAccentEnabled: boolean;
    sidebarLayout: 'single' | 'compact-grid';
    quickMenuOpacity: number;
    quickMenuDock: 'auto' | 'right' | 'bottom' | string;
    ambientEnabled?: boolean;
    reduceMotion?: boolean;
  };
  performance: {
    autoOptimizeEnabled: boolean;
    manualPreset: string;
    customTdpWatts: number;
    fanMode: string;
    manualFanPercent: number;
    chargeBypassEnabled: boolean;
    batteryTdpCapWatts: number;
    thermalCapCelsius: number;
    targetPlaytimeMinutes: number;
    autoPowerScenarioEnabled: boolean;
    acScenarioBypassCharge: boolean;
    acScenarioBrightness: number;
    batteryScenarioBrightness: number;
    targetFpsAutopilot: number;
    autoTuneEnabled: boolean;
    autoRefreshRate: boolean;
    autoFpsCap: boolean;
    autoResolution: boolean;
    chargeLimitEnabled: boolean;
    chargeLimitPercent: number;
    fanCurve: FanPoint[];
    gpuClockCapMhz: number;
    cpuBoostMode: 'auto' | 'on' | 'off' | string;
    lowBatteryWarning: boolean;
    overheatWarning: boolean;
  };
  hud: { style: string; position: string; opacity: number };
  upscaler: { autoUpscaleEnabled: boolean; filter: string; sharpness: number; magpiePath: string };
  controller: {
    autoMouseMode: boolean;
    manualMouseMode: boolean;
    mouseSensitivity: number;
    leftDeadzone: number;
    rightDeadzone: number;
    triggerThreshold: number;
    vibrationStrength: number;
    microHapticsEnabled: boolean;
    swapAbxy: boolean;
    autoSyncGlyphsWithTheme: boolean;
    rgbMode: string;
    rgbColorHex: string;
    rgbBrightness: number;
    buttonMappings: Record<string, string>;
    virtualKeyboardEnabled: boolean;
    touchPadOverlayEnabled: boolean;
  };
  touchGestures: TouchGesturesConfig;
  recorder: {
    saveDirectory: string;
    videoFps: number;
    bitrateMbps: number;
    encoderPreference: string;
    captureMethod: string;
    recordSystemAudio: boolean;
    recordMic: boolean;
    instantReplayEnabled: boolean;
    replayDurationSeconds: number;
    hotkeys: Record<string, string>;
  };
  sidebarWidgets: SidebarWidgetItem[];
  perGameProfiles: Record<string, GameProfile>;
  general: {
    language?: LanguagePref | string;
    startWithWindows: boolean;
    startMinimizedToTray: boolean;
    forceHardwareMode: boolean;
    wakeupHealerEnabled: boolean;
    autoHibernateIdleMinutes: number;
    hideWhilePlaying: boolean;
    returnAfterGame: boolean;
  };
  collections: GameCollection[];
  macros: MacroDef[];
  widgets: { weatherEnabled: boolean; weatherCity: string; calendarEnabled: boolean; icalUrl: string };
  integrations: { steamGridDbApiKey: string; updateRepo: string; achievementsEnabled: boolean };
  library: { sort: 'recent' | 'name' | 'playtime' | 'size' | string; notifyNewInstalls: boolean; autoAddDesktop?: boolean; ignoredPaths?: string[] };
}

export interface HardwareSnapshot {
  deviceManufacturer: string;
  deviceModel: string;
  cpuName: string;
  gpuName: string;
  gpuDriverVersion: string;
  isAyaneoDevice: boolean;
  isAmdApu: boolean;
  isElevated: boolean;
  pawnIoReady: boolean;
  ryzenAdjReady: boolean;
  simulationMode: boolean;
  cpuUsagePercent: number;
  gpuUsagePercent: number;
  cpuTempC: number;
  gpuTempC: number;
  gpuClockMhz: number;
  currentTdpWatts: number;
  targetTdpWatts: number;
  fanPercent: number;
  fanAuto: boolean;
  fanWriteVerified?: boolean | null;
  rgbWriteOk?: boolean | null;
  acpiEcReady: boolean;
  hardwareNote: string;
  ramUsedMb: number;
  ramTotalMb: number;
  batteryPercent: number;
  isPluggedIn: boolean;
  batteryMinutesRemaining: number;
  batteryRemainingWh: number;
  batteryFullWh: number;
  dischargeRateWatts: number;
  estimatedMinutesLeft: number;
  activePowerScenario: string;
  foregroundProcess: string;
  foregroundTitle: string;
  foregroundIsFullscreen: boolean;
  optimizerStatus: string;
  mouseModeActive: boolean;
  liveFps: number;
  fpsLow1: number;
  fpsSource: 'etw' | 'rtss' | '' | string;
  chargeRateWatts: number;
  chargeLimitHolding: boolean;
  refreshRate: number;
  autoTuneNote: string;
  activeGameId: string;
  activeGameTitle: string;
  activeGameMinutes: number;
  timestampUtc: string;
}

export interface DisplayAudioState {
  brightness: number;
  brightnessSupported: boolean;
  volume: number;
  muted: boolean;
  currentResolution: string;
  currentRefreshRate: number;
  availableResolutions: string[];
  availableRefreshRates: number[];
  wifiAvailable: boolean;
  wifiEnabled: boolean;
  bluetoothAvailable: boolean;
  bluetoothEnabled: boolean;
}

export interface GameEntry {
  id: string;
  source: string;
  appId?: string | null;
  steamArtId?: string | null;
  title: string;
  /** Name before the user's rename. */
  storeTitle?: string;
  /** The program's own icon, for a poster when there is no store artwork. */
  iconUrl?: string;
  originalTitle: string;
  description: string;
  genres: string;
  developer: string;
  releaseDate: string;
  exePath: string;
  launchUri: string;
  processName: string;
  coverUrl: string;
  heroUrl: string;
  headerUrl: string;
  logoUrl: string;
  sizeBytes: number;
  playTimeSeconds: number;
  lastPlayedUtc?: string | null;
  installDir: string;
  koreanPatchStatus: 'official' | 'user_patch' | 'none' | 'unknown';
  koreanPatchNote: string;
  hltbMainHours?: number | null;
  hltbCompleteHours?: number | null;
  recommendedFilter: string;
  recommendedFilterReason: string;
}

export interface MediaItem {
  id: string;
  fileName: string;
  fullPath: string;
  mediaUrl: string;
  type: 'image' | 'video';
  gameFolder: string;
  sizeBytes: number;
  createdAtIso: string;
}

export interface RecorderStatus {
  isRecording: boolean;
  isReplayActive: boolean;
  elapsedSeconds: number;
  activeEncoder: string;
  lastSavedFile?: string | null;
  lastError?: string | null;
  ffmpegAvailable: boolean;
  ffmpegPath: string;
}

export interface ToolStatusItem {
  id: string;
  name: string;
  category: string;
  description: string;
  installed: boolean;
  installedVersion: string;
  latestVersion: string;
  installMethod: string;
  sourceUrl: string;
  statusNote: string;
}

export interface ToolProgress {
  toolId: string;
  percent: number;
  message: string;
}

export interface DiagnosticItem {
  id: string;
  name: string;
  status: 'pass' | 'warn' | 'sim' | 'fail';
  detail: string;
  actionId?: string | null;
  actionLabel?: string | null;
}

export interface WakeupHealEvent {
  timestampIso: string;
  trigger: string;
  summary: string;
  actionsTaken: string[];
}

export interface PlayDayRecord {
  dateKey: string;
  label: string;
  minutes: number;
}

export interface TopPlayedGameItem {
  id: string;
  title: string;
  coverUrl: string;
  genres: string;
  minutes: number;
}

export interface PlayStatsSummary {
  totalMinutesAllTime: number;
  totalMinutes7Days: number;
  streakDays: number;
  favoriteGenre: string;
  mostPlayedTitle: string;
  daily7Days: PlayDayRecord[];
  topGames: TopPlayedGameItem[];
}

export interface DriveHealthInfo {
  model: string;
  driveLetter: string;
  totalGb: number;
  freeGb: number;
  usedPercent: number;
  temperatureC?: number | null;
  wearPercent?: number | null;
  healthStatus: string;
  smartSupported: boolean;
}

export interface StorageBatteryHealthReport {
  batteryDesignWh: number;
  batteryFullWh: number;
  batteryHealthPercent: number;
  batteryWearPercent: number;
  batteryCycleCount: number;
  batteryHealthStatus: string;
  drives: DriveHealthInfo[];
  elevatedForSmart: boolean;
  checkedAtIso: string;
}

export interface CalibrationResult {
  success: boolean;
  stage: string;
  leftDeadzone: number;
  rightDeadzone: number;
  triggerThreshold: number;
  message: string;
}

export interface BootstrapPayload {
  config: AppConfig;
  capabilities?: HardwareCapabilities;
  telemetry: HardwareSnapshot;
  displayAudio: DisplayAudioState;
  recorder: RecorderStatus;
  games: GameEntry[];
  tools: ToolStatusItem[];
  magpieInstalled: boolean;
  playStats: PlayStatsSummary;
  healerHistory: WakeupHealEvent[];
  customBgmUrl?: string | null;
  isFullscreen?: boolean;
  appVersion?: string;
  edgeSwipeSuppressed?: boolean;
  fpsMonitor?: string;
  rtssInstalled?: boolean;
}

export interface BatterySample { t: number; pct: number; w: number; ac: boolean; game: string }

export interface AchievementSummary {
  available: boolean;
  /** false: only Steam's list (game played outside Steam, or a private profile); note says why */
  progressKnown?: boolean;
  note?: string;
  message: string;
  unlocked: number;
  total: number;
  items: { name: string; description: string; icon: string; unlocked: boolean; unlockedUtc: string; percent?: number }[];
}

export interface WidgetsData {
  weather?: { place?: string; temp?: number; max?: number; min?: number; code?: number; isDay?: boolean; text?: string; error?: string } | null;
  calendar?: { title?: string; startIso?: string; allDay?: boolean; none?: boolean; error?: string } | null;
}

export type Sfx = 'move' | 'confirm' | 'back' | 'tab' | 'boot' | 'error';
