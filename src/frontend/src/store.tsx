import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { onHostEvent, rpc, windowCommand } from './bridge';
import { I18nContext, resolveLocale, setActiveLocale, translate, type I18nKey, type Locale } from './i18n';
import { viewTransition } from './motion';
import { markFocus, type FocusMark } from './nav';
import { getTelemetry, setTelemetry } from './telemetry';
import type {
  AppConfig, BootstrapPayload, DisplayAudioState, GameEntry, HardwareCapabilities, HardwareSnapshot,
  PlayStatsSummary, RecorderStatus, SectionId, Sfx, ToolProgress, ToolStatusItem,
} from './types';

export interface Toast {
  id: number;
  text: string;
  tone: 'info' | 'error' | 'success';
}

export interface AppStore {
  boot: BootstrapPayload;
  config: AppConfig;
  capabilities: HardwareCapabilities;
  locale: Locale;
  games: GameEntry[];
  selectedGame: GameEntry | null;
  selectGame: (g: GameEntry | null) => void;
  section: SectionId | null;
  openSection: (s: SectionId | null) => void;
  searchOpen: boolean;
  setSearchOpen: (v: boolean) => void;
  optionsGame: GameEntry | null;
  setOptionsGame: (g: GameEntry | null) => void;
  toolProgress: ToolProgress | null;
  toasts: Toast[];
  toast: (text: string, tone?: Toast['tone']) => void;
  sfx: (k?: Sfx) => void;
  setConfig: (c: AppConfig) => void;
  patch: (method: string, params: Record<string, unknown>) => Promise<any>;
  launch: (g: GameEntry) => Promise<void>;
  launching: GameEntry | null;
  setLaunching: (g: GameEntry | null) => void;
  setDisplay: (d: DisplayAudioState) => void;
  setRecorder: (r: RecorderStatus) => void;
  setTools: (t: ToolStatusItem[]) => void;
  setGames: (g: GameEntry[]) => void;
  setPlayStats: (s: PlayStatsSummary) => void;
  command: (cmd: string) => void;
}

const Ctx = createContext<AppStore | null>(null);

export const sectionOpener: { current: FocusMark | null } = { current: null };

export function useApp(): AppStore {
  const v = useContext(Ctx);
  if (!v) throw new Error('AppStore missing');
  return v;
}

export function deriveCapabilities(boot: BootstrapPayload): HardwareCapabilities {
  const cap = boot.capabilities;
  const t = boot.telemetry;
  if (cap) return cap;
  const hasBatt = (t.batteryFullWh ?? 0) > 0 || (t.batteryRemainingWh ?? 0) > 0 || !t.isPluggedIn;
  return {
    vendor: t.deviceManufacturer || '',
    modelName: t.deviceModel || '',
    isAyaneoDevice: !!t.isAyaneoDevice,
    isAmdApu: !!t.isAmdApu,
    supportsTdp: !!(t.isAmdApu || t.ryzenAdjReady),
    supportsFanControl: !!(t.isAyaneoDevice && (t.acpiEcReady || !t.simulationMode)),
    supportsRgb: !!t.isAyaneoDevice,
    supportsChargeLimit: !!t.isAyaneoDevice,
    supportsHardwareButtons: !!t.isAyaneoDevice,
    hasBattery: hasBatt,
  };
}

export function useBootstrap() {
  const [boot, setBoot] = useState<BootstrapPayload | null>(null);
  const [error, setError] = useState('');

  useEffect(() => {
    let live = true;
    const changed: Partial<BootstrapPayload> = {};
    let ready = false;
    let freshTelemetry = false;
    const apply = (fields: Partial<BootstrapPayload>) => {
      if (!ready) Object.assign(changed, fields);
      else setBoot((p) => p ? { ...p, ...fields } : p);
    };
    const sidebar = new URLSearchParams(location.search).get('view') === 'sidebar';
    rpc<BootstrapPayload>('app.getBootstrap', { sidebar })
      .then((b) => {
        if (!live) return;
        if (!freshTelemetry) setTelemetry(b.telemetry);
        ready = true;
        setBoot({ ...b, ...changed });
        // Release references to any library snapshot received during bootstrap.
        delete changed.games;
      })
      .catch((e) => { if (live) setError(e.message); });

    const offs = [
      onHostEvent<HardwareSnapshot>('telemetry:update', (t) => { freshTelemetry = true; setTelemetry(t); }),
      onHostEvent<RecorderStatus>('recorder:status', (recorder) => apply({ recorder })),
      onHostEvent<GameEntry[]>('games:updated', (games) => apply({ games })),
      onHostEvent<AppConfig>('config:updated', (config) => apply({ config })),
      onHostEvent<DisplayAudioState>('display:updated', (displayAudio) => apply({ displayAudio })),
      onHostEvent<{ isFullscreen: boolean }>('window:state', (s) => apply({ isFullscreen: s.isFullscreen })),
    ];
    return () => { live = false; offs.forEach((off) => off()); };
  }, []);

  return { boot, setBoot, error };
}

export function AppProvider({
  boot,
  setBoot,
  sfx,
  children,
}: {
  boot: BootstrapPayload;
  setBoot: React.Dispatch<React.SetStateAction<BootstrapPayload | null>>;
  sfx: (k?: Sfx) => void;
  children: ReactNode;
}) {
  const [selectedId, setSelectedId] = useState<string | null>(() =>
    new URLSearchParams(location.search).get('resume') || null);
  const [section, setSection] = useState<SectionId | null>(null);
  const [searchOpen, setSearchOpen] = useState(false);
  const [optionsGame, setOptionsGame] = useState<GameEntry | null>(null);
  const [launching, setLaunching] = useState<GameEntry | null>(null);
  const [toolProgress, setToolProgress] = useState<ToolProgress | null>(null);
  const [toasts, setToasts] = useState<Toast[]>([]);
  const toastSeq = useRef(0);

  const locale: Locale = useMemo(() => resolveLocale(boot.config.general?.language), [boot.config.general?.language]);
  useEffect(() => {
    setActiveLocale(locale);
    document.documentElement.lang = locale;
  }, [locale]);

  const t = useCallback((key: I18nKey, vars?: Record<string, string | number>) => translate(locale, key, vars), [locale]);
  const tRef = useRef(t);
  tRef.current = t;

  const capabilities = useMemo(() => deriveCapabilities(boot), [boot.capabilities, boot.telemetry]);

  const toast = useCallback((text: string, tone: Toast['tone'] = 'info') => {
    const id = ++toastSeq.current;
    setToasts((cur) => [...cur.slice(-2), { id, text, tone }]);
    window.setTimeout(() => setToasts((cur) => cur.filter((x) => x.id !== id)), tone === 'error' ? 6000 : 3200);
  }, []);

  useEffect(() => {
    const offProg = onHostEvent<ToolProgress>('tools:progress', (p) => setToolProgress(p.percent >= 100 && !p.message ? null : p));
    return offProg;
  }, []);

  useEffect(() => {
    const onRejected = (e: PromiseRejectionEvent) => {
      const msg = e.reason instanceof Error ? e.reason.message : typeof e.reason === 'string' ? e.reason : '';
      e.preventDefault();
      if (msg) toast(tRef.current('app.actionFailed', { msg }), 'error');
    };
    window.addEventListener('unhandledrejection', onRejected);
    return () => window.removeEventListener('unhandledrejection', onRejected);
  }, [toast]);

  const sfxRef = useRef(sfx);
  sfxRef.current = sfx;
  const sectionNow = useRef<SectionId | null>(null);
  const openSection = useCallback((s: SectionId | null) => {
    if (s && !sectionNow.current) sectionOpener.current = markFocus();
    sectionNow.current = s;
    viewTransition(() => setSection(s), s ? 'open' : 'close');
    sfxRef.current(s ? 'confirm' : 'back');
  }, []);
  const selectGame = useCallback((g: GameEntry | null) => setSelectedId(g?.id ?? null), []);
  const setDisplay = useCallback((displayAudio: DisplayAudioState) => setBoot((p) => (p ? { ...p, displayAudio } : p)), [setBoot]);
  const setRecorder = useCallback((recorder: RecorderStatus) => setBoot((p) => (p ? { ...p, recorder } : p)), [setBoot]);
  const setTools = useCallback((tools: ToolStatusItem[]) => setBoot((p) => (p ? { ...p, tools } : p)), [setBoot]);
  const setGames = useCallback((g: GameEntry[]) => { if (Array.isArray(g)) setBoot((p) => (p ? { ...p, games: g } : p)); }, [setBoot]);
  const setPlayStats = useCallback((playStats: PlayStatsSummary) => { if (playStats) setBoot((p) => (p ? { ...p, playStats } : p)); }, [setBoot]);
  const command = useCallback((cmd: string) => { windowCommand(cmd); }, []);

  const setConfig = useCallback((config: AppConfig) => setBoot((p) => (p ? { ...p, config } : p)), [setBoot]);

  const patch = useCallback(
    async (method: string, params: Record<string, unknown>) => {
      try {
        const res = await rpc<any>(method, params);
        if (res && res.config) {
          if (res.telemetry) setTelemetry(res.telemetry);
          setBoot((p) => (p ? { ...p, config: res.config, ...('customBgmUrl' in res ? { customBgmUrl: res.customBgmUrl } : {}) } : p));
        } else if (res && res.theme) {
          setConfig(res as AppConfig);
        }
        return res;
      } catch (e: any) {
        toast(tRef.current('app.saveFailed', { msg: e?.message ?? '' }), 'error');
        return null;
      }
    },
    [setBoot, setConfig, toast]
  );

  const launchPending = useRef(false);
  const launch = useCallback(
    async (g: GameEntry) => {
      if (launchPending.current) return;
      launchPending.current = true;
      sfxRef.current('confirm');
      setOptionsGame(null);
      if (getTelemetry().activeGameId === g.id) {
        const r = await rpc<{ ok: boolean }>('games.resume').catch(() => ({ ok: false }));
        if (r?.ok) { launchPending.current = false; return; }
      }
      setLaunching(g);
      try {
        const res = await rpc<{ launched: boolean }>('games.launch', { gameId: g.id });
        if (!res?.launched) {
          setLaunching(null);
          toast(tRef.current('app.launchFailed', { title: g.title }), 'error');
        }
      } catch (e: any) {
        setLaunching(null);
        toast(tRef.current('app.launchError', { msg: e?.message ?? '' }), 'error');
      } finally { launchPending.current = false; }
    },
    [toast]
  );

  const games = boot.games ?? [];
  const selectedGame = useMemo(
    () => games.find((g) => g.id === selectedId) ?? games[0] ?? null,
    [games, selectedId]
  );

  const i18nVal = useMemo(() => ({ locale, t }), [locale, t]);

  const store: AppStore = useMemo(() => ({
    boot,
    config: boot.config,
    capabilities,
    locale,
    games,
    selectedGame,
    selectGame,
    section,
    openSection,
    searchOpen,
    setSearchOpen,
    optionsGame,
    setOptionsGame,
    toolProgress,
    toasts,
    toast,
    sfx,
    setConfig,
    patch,
    launch,
    launching,
    setLaunching,
    setDisplay,
    setRecorder,
    setTools,
    setGames,
    setPlayStats,
    command,
  }), [boot, capabilities, locale, games, selectedGame, selectGame, section, openSection, searchOpen, optionsGame, toolProgress, toasts, toast, sfx, setConfig, patch,
    launch, launching, setDisplay, setRecorder, setTools, setGames, setPlayStats, command]);

  return (
    <I18nContext.Provider value={i18nVal}>
      <Ctx.Provider value={store}>{children}</Ctx.Provider>
    </I18nContext.Provider>
  );
}
