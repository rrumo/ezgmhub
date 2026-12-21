import { memo, useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { rpc } from '../bridge';
import { useI18n, type Locale } from '../i18n';
import { useApp } from '../store';
import { focusFirst, focusFirstVisible, useNavHandler } from '../nav';
import { SectionBody } from '../sections';
import { SECTIONS, sectionMeta } from './registry';
import type { GameEntry, SectionId } from '../types';
import { GameArt, playtime, useRootFlag } from './common';
import { DesktopFinder } from '../components/DesktopFinder';
import { useRestoreFocus } from '../hooks/useRestoreFocus';

export function SectionNav({ className, icons = true, hints = false }: { className?: string; icons?: boolean; hints?: boolean }) {
  const { section, openSection } = useApp();
  const { t } = useI18n();
  return (
    <nav className={`sec-nav ${className ?? ''}`} aria-label={t('nav.menu')}>
      {SECTIONS.map((s) => {
        const Icon = s.icon;
        return (
          <button
            key={s.id}
            type="button"
            className="sec-nav-item"
            aria-current={section === s.id ? 'page' : undefined}
            onClick={() => section !== s.id && openSection(s.id)}
          >
            {icons && <Icon className="sec-nav-icon" />}
            <span className="sec-nav-text">
              <span className="sec-nav-label">{t(s.labelKey)}</span>
              {hints && <span className="sec-nav-hint">{t(s.hintKey)}</span>}
            </span>
          </button>
        );
      })}
    </nav>
  );
}

export function SectionScroll({ id, className, scrollTo }: { id: SectionId; className?: string; scrollTo?: string | null }) {
  const ref = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const el = ref.current;
    if (!el) return;
    el.removeAttribute('data-glide');
    if (scrollTo) {
      const h = Array.from(el.querySelectorAll<HTMLElement>('.sys-group-title')).find((x) => x.textContent === scrollTo);
      if (h) { el.scrollTo({ top: h.offsetTop - 12 }); return; }
    }
    el.scrollTo({ top: 0 });
  }, [id, scrollTo]);
  return (
    <div ref={ref} className={`sec-scroll ${className ?? ''}`} data-scroll-main data-section-open={id}>
      <i className="focus-glide" aria-hidden />
      <SectionBody id={id} />
    </div>
  );
}

export function useSectionKeys(onBack?: () => void) {
  const { section, openSection } = useApp();
  useEffect(() => {
    if (!section) return;
    let tries = 0;
    let timer = 0;
    const go = () => {
      const a = document.activeElement;
      if (tries > 0 && a && a !== document.body && a.isConnected) return;
      if (focusFirstVisible(document.querySelector<HTMLElement>('.sec-scroll')) || ++tries > 25) return;
      timer = window.setTimeout(go, 80);
    };
    timer = window.setTimeout(go, 120);
    return () => window.clearTimeout(timer);
  }, [section]);
  useNavHandler((k) => {
    if (!section) return false;
    if (k === 'b') { (onBack ?? (() => openSection(null)))(); return true; }
    if (k === 'lb' || k === 'rb') {
      const i = SECTIONS.findIndex((s) => s.id === section);
      openSection(SECTIONS[(i + (k === 'rb' ? 1 : -1) + SECTIONS.length) % SECTIONS.length].id);
      return true;
    }
    return false;
  }, !!section);
}

export function SectionTitle({ id, className }: { id: SectionId; className?: string }) {
  const { t } = useI18n();
  const m = sectionMeta(id);
  const Icon = m.icon;
  return (
    <h1 className={`sec-title ${className ?? ''}`}>
      <Icon className="sec-title-icon" />
      <span>{t(m.labelKey)}</span>
    </h1>
  );
}

type Sort = 'recent' | 'name' | 'playtime' | 'size';

export function sortGames(games: GameEntry[], sort: string, locale: Locale = 'en') {
  const list = [...games];
  const byTitle = (a: GameEntry, b: GameEntry) => a.title.localeCompare(b.title, locale);
  switch (sort) {
    case 'name': return list.sort((a, b) => byTitle(a, b));
    case 'playtime': return list.sort((a, b) => (b.playTimeSeconds || 0) - (a.playTimeSeconds || 0) || byTitle(a, b));
    case 'size': return list.sort((a, b) => (b.sizeBytes || 0) - (a.sizeBytes || 0) || byTitle(a, b));
    default: return list.sort((a, b) => (b.lastPlayedUtc ?? '').localeCompare(a.lastPlayedUtc ?? '') || byTitle(a, b));
  }
}

const gb = (b: number) => (b >= 1e9 ? `${(b / 1e9).toFixed(b >= 1e11 ? 0 : 1)}GB` : b > 0 ? `${Math.round(b / 1e6)}MB` : '');

const LibTile = memo(function LibTile({ g, active, art, sort, locale, onPick, onPlay, onOptions }: {
  g: GameEntry; active: boolean; art: 'cover' | 'header'; sort: Sort; locale: Locale;
  onPick: (g: GameEntry) => void; onPlay: (g: GameEntry) => void; onOptions: (g: GameEntry) => void;
}) {
  return (
    <button
      type="button"
      className="lib-tile"
      title={g.title}
      data-active={active ? 'true' : undefined}
      onFocus={() => onPick(g)}
      onClick={() => onPlay(g)}
      onContextMenu={(e) => { e.preventDefault(); onOptions(g); }}
    >
      <GameArt game={g} kind={art} className="lib-art" />
      <span className="lib-name">{g.title}</span>
      <span className="lib-meta">{[playtime(g.playTimeSeconds, locale), sort === 'size' ? gb(g.sizeBytes) : ''].filter(Boolean).join(' · ') || '\u00a0'}</span>
    </button>
  );
});

export function LibraryGrid({ onClose, title, className, art = 'cover' }: {
  onClose: () => void; title?: string; className?: string; art?: 'cover' | 'header';
}) {
  const { games, config, patch, selectGame, selectedGame, setOptionsGame, launch, sfx } = useApp();
  const { locale, t } = useI18n();
  const heading = title ?? t('nav.allGames');
  const sort = (config.library?.sort ?? 'recent') as Sort;
  const [filter, setFilter] = useState<string>('all');
  const [desk, setDesk] = useState(false);
  const cols = config.collections ?? [];

  const sorts: { v: Sort; l: string }[] = [
    { v: 'recent', l: t('lib.sortRecent') },
    { v: 'name', l: t('lib.sortName') },
    { v: 'playtime', l: t('lib.sortPlaytime') },
    { v: 'size', l: t('lib.sortSize') },
  ];

  const filters = [
    { id: 'all', label: t('lib.filterAll', { n: games.length }) },
    ...cols.map((c) => ({ id: `c:${c.id}`, label: c.name })),
    ...(locale === 'ko' ? [{ id: 'korean', label: t('lib.filterKorean') }] : []),
    { id: 'short', label: t('lib.filterShort') },
    { id: 'new', label: t('lib.filterNew') },
  ];

  useRootFlag('covered');
  const [all, setAll] = useState(false);
  useEffect(() => { const timer = window.setTimeout(() => setAll(true), 250); return () => window.clearTimeout(timer); }, []);
  const close = useRef(onClose);
  close.current = onClose;
  const play = useCallback((g: GameEntry) => { close.current(); launch(g); }, [launch]);
  useRestoreFocus();

  const shown = useMemo(() => {
    let list = games;
    if (filter.startsWith('c:')) {
      const ids = new Set(cols.find((c) => `c:${c.id}` === filter)?.gameIds ?? []);
      list = list.filter((g) => ids.has(g.id));
    } else if (filter === 'korean') list = list.filter((g) => g.koreanPatchStatus === 'official' || g.koreanPatchStatus === 'user_patch');
    else if (filter === 'short') list = list.filter((g) => (g.hltbMainHours ?? 99) <= 15);
    else if (filter === 'new') list = list.filter((g) => !g.lastPlayedUtc && (g.playTimeSeconds || 0) < 600);
    return sortGames(list, sort, locale);
  }, [games, filter, sort, cols, locale]);

  useNavHandler((k) => {
    if (k === 'b') { onClose(); return true; }
    if (k === 'lb' || k === 'rb') {
      const i = filters.findIndex((f) => f.id === filter);
      setFilter(filters[(i + (k === 'rb' ? 1 : -1) + filters.length) % filters.length].id);
      sfx('tab');
      return true;
    }
    return false;
  });
  useEffect(() => { const timer = window.setTimeout(() => focusFirst(selectedGame ? '.lib-tile[data-active="true"]' : '.lib-tile'), 50); return () => window.clearTimeout(timer); }, []);
  useEffect(() => {
    document.querySelector<HTMLElement>('.lib-filters [aria-selected="true"]')?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
    if (shown.some((g) => g.id === selectedGame?.id)) return;
    const timer = window.setTimeout(() => focusFirst(shown.length ? '.lib-tile' : '.lib-filters [aria-selected="true"]'), 30);
    return () => window.clearTimeout(timer);
  }, [filter]);

  return (
    <div className={`lib-overlay ${className ?? ''}`} role="dialog" aria-modal="true" aria-label={heading} data-nav-root>
      <div className="lib-head">
        <h2>{heading}</h2>
        <div className="lib-sort" role="radiogroup" aria-label={t('lib.sort')}>
          {sorts.map((s) => (
            <button key={s.v} type="button" role="radio" aria-checked={sort === s.v} onClick={() => { sfx('move'); patch('config.setLibrary', { sort: s.v }); }}>{s.l}</button>
          ))}
        </div>
        <button type="button" className="lib-desk" onClick={() => setDesk(true)}>{t('lib.findDesktop')}</button>
        <button type="button" className="lib-close" onClick={onClose}>{t('common.close')}</button>
      </div>
      <div className="lib-filters" role="tablist" aria-label={t('lib.view')}>
        {filters.map((f) => (
          <button key={f.id} type="button" role="tab" title={f.label} aria-selected={filter === f.id} onClick={() => { sfx('tab'); setFilter(f.id); }}>{f.label}</button>
        ))}
      </div>
      <div className="lib-grid" data-art={art} data-nav-zone="grid">
        {(all ? shown : shown.slice(0, Math.max(48, shown.findIndex((g) => g.id === selectedGame?.id) + 12))).map((g) => (
          <LibTile key={g.id} g={g} active={g.id === selectedGame?.id} art={art} sort={sort} locale={locale} onPick={selectGame} onPlay={play} onOptions={setOptionsGame} />
        ))}
        {shown.length === 0 && <p className="sys-empty lib-empty">{filter.startsWith('c:') ? t('lib.emptyCollection') : t('lib.emptyFilter')}</p>}
      </div>
      {desk && <DesktopFinder onClose={() => setDesk(false)} />}
    </div>
  );
}

export function EmptyLibrary({ className }: { className?: string }) {
  const { setGames, setSearchOpen, toast } = useApp();
  const { t } = useI18n();
  const [desk, setDesk] = useState(false);
  const [scanning, setScanning] = useState(false);

  const rescan = async () => {
    if (scanning) return;
    setScanning(true);
    try {
      const list = await rpc<GameEntry[]>('games.scan');
      if (Array.isArray(list)) setGames(list);
      if (!list?.length) toast(t('lib.rescanNone'));
    } catch (e: any) {
      toast(t('lib.rescanFailed', { msg: e?.message ?? '' }), 'error');
    } finally { setScanning(false); }
  };

  return (
    <div className={`empty-lib ${className ?? ''}`}>
      <p>{t('lib.emptyTitle')}</p>
      <div className="empty-lib-actions">
        <button type="button" className="sys-btn" data-tone="primary" aria-disabled={scanning || undefined} onClick={rescan}>{scanning ? t('lib.rescanning') : t('lib.rescan')}</button>
        <button type="button" className="sys-btn" onClick={() => setDesk(true)}>{t('lib.findDesktop')}</button>
        <button type="button" className="sys-btn" onClick={() => setSearchOpen(true)}>{t('lib.searchGames')}</button>
      </div>
      {desk && <DesktopFinder onClose={() => setDesk(false)} />}
    </div>
  );
}

export function useTileHandlers(g: GameEntry, onActivate: () => void) {
  const { setOptionsGame, selectGame, sfx } = useApp();
  const timer = useRef<number | null>(null);
  const long = useRef(false);
  useEffect(() => () => { if (timer.current) window.clearTimeout(timer.current); }, []);
  return {
    onFocus: () => selectGame(g),
    onClick: () => {
      if (long.current) { long.current = false; return; }
      onActivate();
    },
    onContextMenu: (e: React.MouseEvent) => { e.preventDefault(); sfx('confirm'); setOptionsGame(g); },
    onPointerDown: (e: React.PointerEvent) => {
      if (e.pointerType === 'mouse') return;
      long.current = false;
      timer.current = window.setTimeout(() => { long.current = true; sfx('confirm'); setOptionsGame(g); }, 550);
    },
    onPointerUp: () => { if (timer.current) window.clearTimeout(timer.current); timer.current = null; },
    onPointerCancel: () => { if (timer.current) window.clearTimeout(timer.current); timer.current = null; long.current = false; },
    onPointerLeave: () => { if (timer.current) window.clearTimeout(timer.current); timer.current = null; },
  };
}

const SWAPPED: Record<string, string> = { A: 'B', B: 'A', X: 'Y', Y: 'X' };

export function Hint({ k, children }: { k: 'A' | 'B' | 'X' | 'Y' | 'LB' | 'RB' | '≡'; children: ReactNode }) {
  const { config } = useApp();
  const shown = config.controller.swapAbxy && SWAPPED[k] ? SWAPPED[k] : k;
  return (
    <span className="hint">
      <span className="hint-key" data-k={k}>{shown}</span>
      <span className="hint-text">{children}</span>
    </span>
  );
}
