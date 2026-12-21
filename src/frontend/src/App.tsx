import { lazy, Suspense, useCallback, useEffect, useRef, useState } from 'react';
import { idleHomeSelection, isMockHost, onHostEvent, rpc } from './bridge';
import { useI18n, tGlobal } from './i18n';
import { AppProvider, sectionOpener, useApp, useBootstrap } from './store';
import { useHubAudio } from './audio';
import { useT } from './telemetry';
import { findMarked, focusEl, inActiveRoot, padMode, useGlobalNav, useNavHandler } from './nav';
import { useTouchGestures } from './hooks/useTouchGestures';
import { SECTIONS } from './themes/registry';
import { HubShell } from './shell/HubShell';
import { LazyGameOptions } from './sections';
import { BootIntro, GestureHint, SearchOverlay, Toasts } from './components/Overlays';
import { GameEndWatcher, LaunchSplash, NowPlayingBar } from './components/ConsoleFlow';
import { PowerPulse, TintGlow } from './components/Ambient';
import type { LanguagePref, SectionId } from './types';

const SidebarApp = lazy(() => import('./pages/SidebarApp').then((m) => ({ default: m.SidebarApp })));
const isSidebar = new URLSearchParams(window.location.search).get('view') === 'sidebar';

export default function App() {
  const { boot, setBoot, error } = useBootstrap();
  const [hidden, setHidden] = useState(document.hidden);
  const [active, setActive] = useState(true);

  useEffect(() => {
    const onVis = () => setHidden(document.hidden);
    document.addEventListener('visibilitychange', onVis);
    return () => document.removeEventListener('visibilitychange', onVis);
  }, []);

  useEffect(() => {
    document.documentElement.dataset.hidden = hidden ? 'true' : '';
  }, [hidden]);

  useEffect(() => {
    return onHostEvent<{ active: boolean }>('window:lifecycle', (ev) => {
      const next = ev?.active !== false;
      setActive(next);
      document.documentElement.dataset.inactive = next ? '' : 'true';
    });
  }, []);

  const fgFullscreen = useT((t) => t.foregroundIsFullscreen);
  const lowPower = useT((t) => !t.isPluggedIn && t.batteryPercent > 0 && t.batteryPercent <= 15);
  const ambient = (boot?.config.theme.ambientEnabled ?? true) && !lowPower;
  useEffect(() => { document.documentElement.dataset.ambient = ambient ? 'on' : 'off'; }, [ambient]);
  const reduceMotion = boot?.config.theme.reduceMotion ?? false;
  useEffect(() => { document.documentElement.dataset.motion = reduceMotion ? 'reduce' : 'full'; }, [reduceMotion]);

  const sfx = useHubAudio({
    sfxEnabled: boot?.config.theme.soundEnabled ?? false,
    bgmEnabled: !isSidebar && (boot?.config.theme.bgmEnabled ?? false),
    bgmVolume: boot?.config.theme.bgmVolume ?? 35,
    customBgmUrl: boot?.config.theme.customBgmPath ? boot.customBgmUrl : null,
    paused: hidden || !active || fgFullscreen,
  });

  const schemePref = boot?.config.theme.colorScheme ?? 'dark';
  const [osDark, setOsDark] = useState(() => window.matchMedia?.('(prefers-color-scheme: dark)').matches ?? true);
  useEffect(() => {
    const mq = window.matchMedia?.('(prefers-color-scheme: dark)');
    if (!mq) return;
    const on = () => setOsDark(mq.matches);
    mq.addEventListener('change', on);
    return () => mq.removeEventListener('change', on);
  }, []);

  useEffect(() => {
    const root = document.documentElement;
    root.dataset.theme = 'hub';
    root.dataset.scheme = schemePref === 'light' ? 'light' : schemePref === 'auto' ? (osDark ? 'dark' : 'light') : 'dark';
    root.dataset.view = isSidebar ? 'sidebar' : 'main';
  }, [schemePref, osDark]);

  if (error) {
    return (
      <div className="fatal">
        <p>{tGlobal('app.loadFailed')}</p>
        <p className="fatal-sub">{error}</p>
        <button type="button" className="sys-btn" onClick={() => location.reload()}>{tGlobal('sec.chunkRetry')}</button>
      </div>
    );
  }
  if (!boot) return <div className="fatal fatal-loading" aria-busy="true"><strong>ezgmhub</strong></div>;

  return (
    <AppProvider boot={boot} setBoot={setBoot} sfx={sfx}>
      {isSidebar ? <Suspense fallback={null}><SidebarApp /></Suspense> : <Main />}
    </AppProvider>
  );
}

function Main() {
  const app = useApp();
  const { t } = useI18n();
  const { config, section, openSection, searchOpen, setSearchOpen, optionsGame, setOptionsGame, sfx, command, toast, patch } = app;
  const [intro, setIntro] = useState(() => config.theme.bootIntroEnabled && !isMockHost && !new URLSearchParams(location.search).has('resume'));

  useGlobalNav(sfx);

  useEffect(() => {
    const unsubscribe = onHostEvent('ui:openSpotlight', () => {
      setIntro(false);
      setOptionsGame(null);
      setSearchOpen(true);
    });
    const host = window as Window & { __idleHomeSelection?: typeof idleHomeSelection };
    host.__idleHomeSelection = idleHomeSelection;
    window.chrome?.webview?.postMessage('ui_ready');
    return () => { delete host.__idleHomeSelection; unsubscribe(); };
  }, [setOptionsGame, setSearchOpen]);

  useNavHandler((k) => {
    if (intro) return false;
    if (k === 'x') { if (!searchOpen) setSearchOpen(true); return true; }
    if (k === 'y') { command('toggle_sidebar'); return true; }
    if (k === 'start') {
      if (!section && app.selectedGame) { sfx('confirm'); setOptionsGame(app.selectedGame); }
      else openSection(section === 'settings' ? null : 'settings');
      return true;
    }
    if (k === 'back') { openSection(section === 'settings' ? null : 'settings'); return true; }
    if (k === 'b' && !section) {
      const game = document.querySelector<HTMLElement>('[data-nav-zone] [data-active="true"]');
      if (game && inActiveRoot(game) && document.activeElement !== game && game.getBoundingClientRect().width > 0) { sfx('back'); focusEl(game); return true; }
    }
    return false;
  });

  const firstRun = useRef(true);
  useEffect(() => {
    if (section) return;
    const mark = sectionOpener.current;
    sectionOpener.current = null;
    if (firstRun.current) { firstRun.current = false; return; }
    if (!padMode) return;
    const timer = window.setTimeout(() => {
      const a = document.activeElement;
      if (a && a !== document.body && a.isConnected) return;
      const el = (mark && findMarked(mark)) ?? document.querySelector<HTMLElement>('[data-nav-zone] [data-active="true"]');
      if (el && el.getBoundingClientRect().width > 0) focusEl(el);
    }, 90);
    return () => window.clearTimeout(timer);
  }, [section]);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'F11') { e.preventDefault(); command('maximize'); }
      else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') { e.preventDefault(); setSearchOpen(true); }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [command, setSearchOpen]);

  // QA automation hook used by `ezgmhub --qa-live`
  useEffect(() => {
    (window as any).__ezgmhubQa = {
      openSection: (id: SectionId) => openSection(id),
      goHome: () => { openSection(null); setSearchOpen(false); setOptionsGame(null); },
      setScheme: (scheme: 'dark' | 'light' | 'auto') => patch('config.setTheme', { colorScheme: scheme }),
      setLanguage: (lang: LanguagePref) => patch('config.setGeneral', { language: lang }),
    };
  }, [openSection, setSearchOpen, setOptionsGame, patch]);

  const onGestureAction = useCallback((action: string) => {
    sfx('confirm');
    switch (action) {
      case 'open_spotlight': setSearchOpen(true); break;
      case 'back_or_spotlight':
        if (optionsGame) setOptionsGame(null);
        else if (searchOpen) setSearchOpen(false);
        else if (section) openSection(null);
        else setSearchOpen(true);
        break;
      case 'take_screenshot': rpc('recorder.screenshot').then(() => toast(t('app.screenshotSaved'))).catch(() => {}); break;
      case 'toggle_record': rpc('recorder.toggleRecord').catch(() => {}); break;
      case 'none': break;
      default: command(action);
    }
  }, [section, searchOpen, optionsGame, sfx, openSection, setSearchOpen, setOptionsGame, toast, command, t]);

  const gesture = useTouchGestures({
    config: config.touchGestures,
    disabled: intro,
    onExecuteAction: onGestureAction,
    onSwitchTab: (dir) => {
      const order: (SectionId | null)[] = [null, ...SECTIONS.map((s) => s.id)];
      const i = order.indexOf(section);
      openSection(order[(i + dir + order.length) % order.length]);
    },
  });

  const [drop, setDrop] = useState(false);

  return (
    <div
      className="app"
      onDragOver={(e) => { if (e.dataTransfer?.types?.includes('Files')) { e.preventDefault(); setDrop(true); } }}
      onDragLeave={(e) => { if (e.currentTarget === e.target) setDrop(false); }}
      onDrop={(e) => {
        e.preventDefault();
        setDrop(false);
        const files = Array.from(e.dataTransfer?.files || []);
        const wv = window.chrome?.webview;
        if (files.length && wv?.postMessageWithAdditionalObjects) {
          wv.postMessageWithAdditionalObjects('drop_files', files);
          toast(t('app.addingGames'));
        }
      }}
    >
      <HubShell />
      <TintGlow hidden={!!section || !!optionsGame} />
      <NowPlayingBar />
      <GameEndWatcher />
      {optionsGame && <Suspense fallback={null}><LazyGameOptions game={optionsGame} onClose={() => setOptionsGame(null)} /></Suspense>}
      {searchOpen && <SearchOverlay />}
      <GestureHint feedback={gesture} />
      <Toasts />
      <LaunchSplash />
      <PowerPulse />
      {drop && <div className="drop-hint">{t('app.dropHint')}</div>}
      {intro && <BootIntro onDone={() => setIntro(false)} />}
    </div>
  );
}
