import { memo, useEffect, useMemo, useRef, useState, type CSSProperties } from 'react';
import { Minus, Maximize2, Minimize2, X, Wifi, WifiOff, Sun, Moon, Cloud, CloudRain, CloudSnow, CloudFog, CloudLightning, CalendarDays } from 'lucide-react';
import { rpc } from '../bridge';
import { getActiveLocale, translate, useI18n, type Locale } from '../i18n';
import { useApp } from '../store';
import { useT } from '../telemetry';
import type { GameEntry, WidgetsData } from '../types';

// ───────────────────────────── art ─────────────────────────────

type ArtKind = 'cover' | 'hero' | 'header' | 'square';

const failed = new Map<string, number>();
const FAIL_TTL_MS = 30_000;

function isFailed(url: string): boolean {
  const ts = failed.get(url);
  if (ts === undefined) return false;
  if (Date.now() - ts > FAIL_TTL_MS) {
    failed.delete(url);
    return false;
  }
  return true;
}

function chainFor(g: GameEntry, kind: ArtKind): string[] {
  const order =
    kind === 'cover' ? [g.coverUrl, g.headerUrl, g.heroUrl]
    : kind === 'hero' ? [g.heroUrl, g.headerUrl, g.coverUrl]
    : kind === 'header' ? [g.headerUrl, g.heroUrl, g.coverUrl]
    : [g.coverUrl, g.headerUrl, g.heroUrl];
  return [...new Set(order.filter((u): u is string => !!u && !isFailed(u)))];
}

// Avoid retaining every URL (including embedded icons) across library rescans.
const decoded = new Map<string, true>();
function remember<T>(cache: Map<string, T>, src: string, value: T) {
  cache.set(src, value);
  if (cache.size > 512) cache.delete(cache.keys().next().value!);
}

function hashTone(s: string) {
  let h = 0;
  for (let i = 0; i < s.length; i++) h = (h * 31 + s.charCodeAt(i)) >>> 0;
  return h % 360;
}

export const GameArt = memo(function GameArt({
  game,
  kind,
  className,
  style,
  position,
}: {
  game: GameEntry;
  kind: ArtKind;
  className?: string;
  style?: CSSProperties;
  position?: string;
}) {
  const chain = useMemo(() => chainFor(game, kind), [game.coverUrl, game.heroUrl, game.headerUrl, kind]);
  const chainKey = chain.join('|');
  const [pos, setPos] = useState({ key: chainKey, idx: 0 });
  const idx = pos.key === chainKey ? pos.idx : 0;
  const [loadedSrc, setLoadedSrc] = useState<string | null>(null);
  const src = chain[idx];
  const loaded = !!src && (loadedSrc === src || decoded.has(src));
  const hue = hashTone(game.title);
  const imgRef = useRef<HTMLImageElement>(null);
  const instant = useMemo(() => !!src && decoded.has(src), [src]);

  useEffect(() => {
    if (!src || loaded) return;
    const el = imgRef.current;
    if (el && el.complete && el.naturalWidth > 0) {
      remember(decoded, src, true);
      setLoadedSrc(src);
    }
  }, [src, loaded]);

  const state = !src ? 'failed' : loaded ? 'loaded' : 'loading';

  return (
    <span
      className={`art ${className ?? ''}`}
      data-kind={kind}
      data-state={state}
      data-poster={!src && game.iconUrl ? true : undefined}
      style={{ ...style, ['--art-h' as any]: hue }}
      aria-label={game.title}
      role="img"
    >
      {!src && (game.iconUrl ? (
        <span className="art-fallback art-poster">
          <i style={{ backgroundImage: `url("${game.iconUrl}")` }} aria-hidden />
          <img src={game.iconUrl} alt="" loading="lazy" decoding="async" draggable={false} />
          <span>{game.title}</span>
        </span>
      ) : (
        <span className="art-fallback"><span>{game.title}</span></span>
      ))}
      {src && (
        <img
          ref={imgRef}
          key={src}
          src={src}
          alt=""
          draggable={false}
          loading={kind === 'hero' ? 'eager' : 'lazy'}
          decoding="async"
          fetchPriority={kind === 'hero' ? 'high' : 'auto'}
          data-loaded={loaded ? 'true' : undefined}
          data-instant={instant ? 'true' : undefined}
          style={{ objectPosition: position }}
          onLoad={() => {
            remember(decoded, src, true);
            setLoadedSrc(src);
          }}
          onError={() => {
            remember(failed, src, Date.now());
            setPos({ key: chainKey, idx: idx + 1 });
          }}
        />
      )}
    </span>
  );
});

// ───────────────────────────── time ─────────────────────────────

export function useClock() {
  const [now, setNow] = useState(() => new Date());
  useEffect(() => {
    let timer = 0;
    const tick = () => {
      setNow(new Date());
      timer = window.setTimeout(tick, 60_000 - (Date.now() % 60_000) + 50);
    };
    timer = window.setTimeout(tick, 60_000 - (Date.now() % 60_000) + 50);
    const onVis = () => {
      window.clearTimeout(timer);
      if (!document.hidden) tick();
    };
    document.addEventListener('visibilitychange', onVis);
    return () => { window.clearTimeout(timer); document.removeEventListener('visibilitychange', onVis); };
  }, []);
  return now;
}

export const hhmm = (d: Date) => `${d.getHours()}:${String(d.getMinutes()).padStart(2, '0')}`;
export const hhmm24 = (d: Date) => `${String(d.getHours()).padStart(2, '0')}:${String(d.getMinutes()).padStart(2, '0')}`;
export const hh12 = (d: Date) => `${d.getHours() % 12 || 12}:${String(d.getMinutes()).padStart(2, '0')}`;

export function formatClockAmPm(d: Date, locale: Locale = getActiveLocale()): string {
  const meridiem = translate(locale, d.getHours() < 12 ? 'status.am' : 'status.pm');
  return locale === 'ko' ? `${meridiem} ${hh12(d)}` : `${hh12(d)} ${meridiem}`;
}

export function playtime(seconds: number, locale: Locale = getActiveLocale()): string {
  if (!seconds || seconds < 60) return '';
  const h = Math.floor(seconds / 3600);
  if (h >= 1) return translate(locale, 'status.hours', { h });
  return translate(locale, 'status.minutes', { m: Math.round(seconds / 60) });
}

export function minutesText(m: number, locale: Locale = getActiveLocale()): string {
  const v = Math.max(0, Math.round(m || 0));
  if (v < 60) return translate(locale, 'status.minutes', { m: v });
  const h = Math.floor(v / 60);
  const rem = v % 60;
  return rem ? translate(locale, 'status.hoursMinutes', { h, m: rem }) : translate(locale, 'status.hours', { h });
}

export function lastPlayed(iso?: string | null, locale: Locale = getActiveLocale()): string {
  if (!iso) return '';
  const t = new Date(iso).getTime();
  if (!Number.isFinite(t) || t <= 0) return '';
  const diff = Date.now() - t;
  if (diff < 3600e3) return translate(locale, 'status.justNow');
  if (diff < 86400e3) return translate(locale, 'status.hoursAgo', { n: Math.floor(diff / 3600e3) });
  const days = Math.floor(diff / 86400e3);
  return days < 30 ? translate(locale, 'status.daysAgo', { n: days }) : translate(locale, 'status.monthsAgo', { n: Math.floor(days / 30) });
}

export function batteryText(pct: number, plugged: boolean, minsLeft: number, locale: Locale = getActiveLocale()): string {
  if (plugged) return translate(locale, 'status.batteryCharging', { pct });
  if (minsLeft > 0) return translate(locale, 'status.batteryRemaining', { pct, time: minutesText(minsLeft, locale) });
  return `${pct}%`;
}

// ───────────────────────────── glyphs ─────────────────────────────

export function BatteryGlyph({ pct, charging, className }: { pct: number; charging: boolean; className?: string }) {
  const { t } = useI18n();
  const w = Math.max(2, Math.round((Math.min(100, pct) / 100) * 18));
  const low = pct <= 15 && !charging;
  return (
    <svg viewBox="0 0 26 12" className={`glyph-battery ${className ?? ''}`} aria-label={t('status.batteryAria', { pct })} role="img">
      <rect x="0.75" y="0.75" width="22" height="10.5" rx="2.5" fill="none" stroke="currentColor" strokeWidth="1.5" />
      <rect x="23.6" y="3.8" width="1.8" height="4.4" rx="0.8" fill="currentColor" />
      <rect x="2.6" y="2.6" width={w} height="6.8" rx="1.2" fill={low ? 'var(--bad)' : 'currentColor'} />
      {charging && <path d="M12.6 2.2 9.4 6.6h2.6l-1 3.4 3.4-4.6h-2.7z" fill="var(--glyph-bolt)" />}
    </svg>
  );
}

export function WifiGlyph({ on, className }: { on: boolean; className?: string }) {
  const { t } = useI18n();
  const Icon = on ? Wifi : WifiOff;
  return <Icon className={className} aria-label={t(on ? 'status.wifiOn' : 'status.wifiOff')} />;
}

// ───────────────────────────── window chrome ─────────────────────────────

export function WindowButtons({ className }: { className?: string }) {
  const { boot, command } = useApp();
  const { t } = useI18n();
  const fs = !!boot.isFullscreen;
  return (
    <div className={`win-buttons ${className ?? ''}`} data-no-drag>
      <button type="button" aria-label={t('win.minimize')} title={t('win.minimize')} onClick={() => command('minimize')}>
        <Minus />
      </button>
      <button type="button" aria-label={t(fs ? 'win.windowed' : 'win.fullscreen')} title={t(fs ? 'win.windowedHint' : 'win.fullscreenHint')} onClick={() => command('maximize')}>
        {fs ? <Minimize2 /> : <Maximize2 />}
      </button>
      <button type="button" aria-label={t('win.close')} title={t('win.close')} onClick={() => command('close')}>
        <X />
      </button>
    </div>
  );
}

export function useWindowDrag() {
  const drag = useRef<{ type: string; x: number; y: number; sx: number; sy: number; t: number } | null>(null);
  return {
    onPointerDown: (e: React.PointerEvent) => {
      if ((e.target as HTMLElement).closest('button, a, input, select, [data-no-drag]')) return;
      drag.current = { type: e.pointerType, x: e.clientX, y: e.clientY, sx: e.screenX, sy: e.screenY, t: 0 };
    },
    onPointerMove: (e: React.PointerEvent) => {
      const d = drag.current;
      if (!d) return;
      if (d.type === 'mouse') {
        if ((e.buttons & 1) === 0) { drag.current = null; return; }
        if (Math.hypot(e.clientX - d.x, e.clientY - d.y) > 4) {
          drag.current = null;
          rpc('window.command', { command: 'start_drag' }).catch(() => {});
        }
      } else {
        const dx = e.screenX - d.sx;
        const dy = e.screenY - d.sy;
        const now = performance.now();
        if (Math.hypot(dx, dy) >= 2 && now - d.t >= 16) {
          d.sx = e.screenX; d.sy = e.screenY; d.t = now;
          rpc('window.moveDelta', { dx, dy }).catch(() => {});
        }
      }
    },
    onPointerUp: () => { drag.current = null; },
    onDoubleClick: (e: React.MouseEvent) => {
      if ((e.target as HTMLElement).closest('button, a, input, select, [data-no-drag]')) return;
      rpc('window.command', { command: 'maximize' }).catch(() => {});
    },
  };
}

export function StatusCluster({ className, clock = 'hhmm' }: { className?: string; clock?: 'hhmm' | 'ampm' | 'none' }) {
  const { boot, capabilities } = useApp();
  const { locale } = useI18n();
  const t = useT((x) => ({ batteryPercent: x.batteryPercent, isPluggedIn: x.isPluggedIn }));
  const now = useClock();
  return (
    <div className={`status-cluster ${className ?? ''}`}>
      {clock === 'ampm' && <span className="sc-time">{formatClockAmPm(now, locale)}</span>}
      {clock === 'hhmm' && <span className="sc-time">{hhmm(now)}</span>}
      {boot.displayAudio.wifiAvailable && <WifiGlyph on={boot.displayAudio.wifiEnabled} className="sc-wifi" />}
      {capabilities.hasBattery && (
        <span className="sc-batt">
          <BatteryGlyph pct={t.batteryPercent} charging={t.isPluggedIn} />
          <span className="sc-pct">{t.batteryPercent}%</span>
        </span>
      )}
    </div>
  );
}

export function LiveBattery({ className }: { className?: string }) {
  const t = useT((x) => ({ p: x.batteryPercent, c: x.isPluggedIn }));
  return <BatteryGlyph pct={t.p} charging={t.c} className={className} />;
}

export const GameLogo = memo(function GameLogo({ game, className }: { game: GameEntry; className?: string }) {
  const [bad, setBad] = useState(false);
  useEffect(() => setBad(false), [game.logoUrl]);
  if (!game.logoUrl || bad) return <h1 className={className}>{game.title}</h1>;
  return (
    <h1 className={`${className ?? ''} has-logo`}>
      <img src={game.logoUrl} alt={game.title} draggable={false} onError={() => setBad(true)} />
    </h1>
  );
});

// ───────────────────────────── home widgets ─────────────────────────────

let widgetsCache: { at: number; data: WidgetsData } | null = null;

export function useWidgets(): WidgetsData | null {
  const { config, boot } = useApp();
  const w = config.widgets;
  const enabled = !!w && ((w.weatherEnabled && !!w.weatherCity) || (w.calendarEnabled && !!w.icalUrl));
  const [data, setData] = useState<WidgetsData | null>(widgetsCache?.data ?? null);
  const key = `${w?.weatherEnabled}|${w?.weatherCity}|${w?.calendarEnabled}|${w?.icalUrl}`;
  const firstKey = useRef(key);
  useEffect(() => {
    if (!enabled) { setData(null); return; }
    let live = true;
    const load = (force: boolean) => {
      if (!force && widgetsCache && Date.now() - widgetsCache.at < 10 * 60_000) { setData(widgetsCache.data); return; }
      rpc<WidgetsData>('widgets.get').then((d) => { if (!live) return; widgetsCache = { at: Date.now(), data: d }; setData(d); }).catch(() => {});
    };
    load(key !== firstKey.current);
    firstKey.current = key;
    const id = window.setInterval(() => load(true), 15 * 60_000);
    return () => { live = false; window.clearInterval(id); };
  }, [enabled, key, boot.appVersion]);
  return enabled ? data : null;
}

function WeatherIcon({ code, day }: { code?: number; day?: boolean }) {
  const c = code ?? 0;
  const Icon = c === 0 ? (day === false ? Moon : Sun) : c <= 3 ? Cloud : c <= 48 ? CloudFog : c <= 67 || (c >= 80 && c <= 82) ? CloudRain : c <= 86 ? CloudSnow : CloudLightning;
  return <Icon className="w-icon" aria-hidden />;
}

function eventWhen(iso: string | undefined, allDay: boolean | undefined, locale: Locale) {
  if (!iso) return '';
  const d = new Date(iso);
  const today = new Date();
  const tomorrow = new Date(Date.now() + 86400e3);
  const day = d.toDateString() === today.toDateString()
    ? translate(locale, 'status.today')
    : d.toDateString() === tomorrow.toDateString()
    ? translate(locale, 'status.tomorrow')
    : `${d.getMonth() + 1}/${d.getDate()}`;
  return allDay ? day : `${day} ${hhmm(d)}`;
}

export function HomeWidgets({ className }: { className?: string }) {
  const d = useWidgets();
  const { locale } = useI18n();
  if (!d) return null;
  const w = d.weather;
  const c = d.calendar;
  const showW = w && !w.error && w.temp != null;
  const showC = c && !c.error && !c.none && c.title;
  if (!showW && !showC) return null;
  return (
    <div className={`home-widgets ${className ?? ''}`}>
      {showW && (
        <span className="w-weather" title={`${w!.place} · ${w!.text}`}>
          <WeatherIcon code={w!.code} day={w!.isDay} />
          <b>{w!.temp}°</b>
          <small>{w!.text}</small>
          <small className="w-range">{w!.max}°/{w!.min}°</small>
        </span>
      )}
      {showC && (
        <span className="w-event">
          <CalendarDays className="w-icon" aria-hidden />
          <b>{eventWhen(c!.startIso, c!.allDay, locale)}</b>
          <small>{c!.title}</small>
        </span>
      )}
    </div>
  );
}

export function useAutoTuneText(gameId: string | undefined): { text: string; state: 'tuned' | 'learning' | 'new' } {
  const { config, capabilities } = useApp();
  const { t } = useI18n();
  if (!capabilities.supportsTdp || !config.performance.autoTuneEnabled) return { text: '', state: 'new' };
  const at = gameId ? config.perGameProfiles[gameId]?.autoTune : null;
  if (at?.state === 'tuned') return { text: t('game.autoTuneTuned', { fps: at.targetFps, w: at.tdpBattery }), state: 'tuned' };
  if (at?.state === 'learning') return { text: t('game.autoTuneLearning'), state: 'learning' };
  return { text: t('game.autoTuneNew'), state: 'new' };
}

export function storeName(source: string, locale: Locale = getActiveLocale()): string {
  const map: Record<string, string> = {
    steam: 'Steam', epic: 'Epic Games', xbox: 'Xbox', gog: 'GOG', ea: 'EA app', ubisoft: 'Ubisoft Connect',
    battlenet: 'Battle.net', custom: translate(locale, 'game.storeCustom'), steam_search: 'Steam',
  };
  return map[source] ?? source;
}

// ───────────────────────────── game description ─────────────────────────────

const ENTITIES: Record<string, string> = {
  amp: '&', lt: '<', gt: '>', quot: '"', apos: "'", nbsp: ' ', hellip: '…', middot: '·', ndash: '–', mdash: '—',
  lsquo: '‘', rsquo: '’', ldquo: '“', rdquo: '”', trade: '™', reg: '®', copy: '©', bull: '•',
};

export function cleanText(s?: string | null): string {
  if (!s) return '';
  return s
    .replace(/<br\s*\/?>/gi, ' ')
    .replace(/<[^>]{1,200}>/g, '')
    .replace(/&(#x[0-9a-f]+|#[0-9]+|[a-z]+);/gi, (m, e: string) => {
      if (e[0] === '#') {
        const n = e[1] === 'x' || e[1] === 'X' ? parseInt(e.slice(2), 16) : parseInt(e.slice(1), 10);
        return Number.isFinite(n) && n > 0 && n < 0x110000 ? String.fromCodePoint(n) : m;
      }
      return ENTITIES[e.toLowerCase()] ?? m;
    })
    .replace(/\s+/g, ' ')
    .trim();
}

export function koreanLabel(g: GameEntry, locale: Locale = getActiveLocale()): string {
  if (g.koreanPatchStatus === 'official') return translate(locale, 'game.koreanOfficial');
  if (g.koreanPatchStatus === 'user_patch') return translate(locale, 'game.koreanUserPatch');
  return '';
}

export function gameFacts(g: GameEntry, locale: Locale = getActiveLocale()): string[] {
  const year = /(19|20)\d{2}/.exec(g.releaseDate || '')?.[0];
  const dev = (g.developer || '').split(',')[0].trim();
  return [
    dev,
    year ? translate(locale, 'game.year', { y: year }) : '',
    g.hltbMainHours ? translate(locale, 'game.mainHours', { h: Math.round(g.hltbMainHours) }) : '',
  ].filter(Boolean).slice(0, 3);
}

export const GameBlurb = memo(function GameBlurb({ game, className, lines = 3, facts = true, tags = true }: {
  game: GameEntry; className?: string; lines?: number; facts?: boolean; tags?: boolean;
}) {
  const { locale } = useI18n();
  const text = cleanText(game.description);
  const ko = locale === 'ko' ? koreanLabel(game, locale) : '';
  const chips = facts ? gameFacts(game, locale) : [];
  if (!text && !ko && chips.length === 0) return null;
  return (
    <div className={`blurb ${className ?? ''}`} style={{ ['--blurb-lines' as any]: lines }}>
      {tags && (ko || chips.length > 0) && (
        <div className="blurb-tags">
          {ko && <span className="blurb-tag" data-tone="ko">{ko}</span>}
          {chips.map((c) => <span key={c} className="blurb-tag">{c}</span>)}
        </div>
      )}
      {text && <p className="blurb-text" title={text}>{text}</p>}
    </div>
  );
});

export const sizeText = (b: number) => (b >= 1e9 ? `${(b / 1e9).toFixed(b >= 1e11 ? 0 : 1)}GB` : b > 0 ? `${Math.round(b / 1e6)}MB` : '');

export function GameStats({ game }: { game: GameEntry }) {
  const { locale, t } = useI18n();
  const stats = [
    [t('game.statPlaytime'), playtime(game.playTimeSeconds, locale) || t('game.statNoneYet')],
    [t('game.statLastPlayed'), lastPlayed(game.lastPlayedUtc, locale)],
    [t('game.statMainStory'), game.hltbMainHours ? t('game.mainHours', { h: Math.round(game.hltbMainHours) }) : ''],
    [t('game.statSize'), sizeText(game.sizeBytes)],
  ].filter(([, v]) => v);
  return <dl className="game-stats">{stats.map(([k, v]) => <div key={k}><dt>{k}</dt><dd>{v}</dd></div>)}</dl>;
}

export function homeRow(games: GameEntry[], selected: GameEntry | null, n: number): GameEntry[] {
  const row = games.slice(0, n);
  if (selected && row.length === n && !row.some((g) => g.id === selected.id) && games.some((g) => g.id === selected.id)) row[n - 1] = selected;
  return row;
}

export function HeroCrossfade({ game, className, position, kind = 'hero' }: { game: GameEntry | null; className: string; position?: string; kind?: ArtKind }) {
  const [layers, setLayers] = useState<GameEntry[]>(() => (game ? [game] : []));
  useEffect(() => {
    if (!game) { setLayers([]); return; }
    setLayers((cur) => (cur[cur.length - 1]?.id === game.id ? cur.map((g) => (g.id === game.id ? game : g)) : [...cur.slice(-1), game]));
    const t = window.setTimeout(() => setLayers((cur) => cur.slice(-1)), 900);
    return () => window.clearTimeout(t);
  }, [game?.id, game?.heroUrl, game?.headerUrl, game?.coverUrl]);
  return (
    <>
      {layers.map((g, i) => (
        <GameArt key={g.id} game={g} kind={kind} className={`${className} hero-layer`} position={position} style={{ zIndex: i }} />
      ))}
    </>
  );
}

export function HomeArt({ game }: { game: GameEntry | null }) {
  return (
    <div className="home-art" aria-hidden>
      <HeroCrossfade game={game} className="home-art-img" position="center 25%" />
    </div>
  );
}

export function useRootFlag(flag: 'covered' | 'playing', on = true) {
  useEffect(() => {
    if (!on) return;
    const d = document.documentElement.dataset;
    d[flag] = String(Number(d[flag] ?? 0) + 1);
    return () => {
      const n = Number(d[flag] ?? 1) - 1;
      if (n > 0) d[flag] = String(n);
      else delete d[flag];
    };
  }, [flag, on]);
}
