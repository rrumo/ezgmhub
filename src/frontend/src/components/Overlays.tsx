import type React from 'react';
import { useEffect, useMemo, useRef, useState } from 'react';
import { Search as SearchIcon, Plus, Keyboard, MousePointer2, SlidersHorizontal } from 'lucide-react';
import { rpc } from '../bridge';
import { useI18n } from '../i18n';
import { matchQuery } from '../i18n/search';
import { useApp } from '../store';
import { focusEl, useNavHandler } from '../nav';
import { GameArt } from '../themes/common';
import { SECTIONS } from '../themes/registry';
import type { GameEntry } from '../types';
import type { GestureFeedback } from '../hooks/useTouchGestures';
import { useRestoreFocus } from '../hooks/useRestoreFocus';

// ───────────────────────────── search ─────────────────────────────

type Hit = { key: string; label: string; sub: string; game?: GameEntry; icon?: React.ReactNode; run: () => void };

export function SearchOverlay() {
  const { games, launch, openSection, setSearchOpen, command, setGames, toast } = useApp();
  const { t } = useI18n();
  const [q, setQ] = useState('');
  const [remote, setRemote] = useState<GameEntry[]>([]);
  const [busy, setBusy] = useState(false);
  const input = useRef<HTMLInputElement>(null);
  const close = () => setSearchOpen(false);

  useRestoreFocus();
  useEffect(() => { input.current?.focus(); }, []);
  useNavHandler((k) => {
    if (k === 'b') { close(); return true; }
    if (k === 'down' && document.activeElement === input.current) {
      const first = document.querySelector<HTMLElement>('.search-hit');
      if (first) { focusEl(first); return true; }
    }
    return k === 'lb' || k === 'rb';
  });

  const hits: Hit[] = useMemo(() => {
    const list: Hit[] = [];
    for (const g of games) {
      if (matchQuery(g.title, q) || matchQuery(g.originalTitle, q)) {
        list.push({ key: g.id, label: g.title, sub: t('search.launchGame'), game: g, run: () => { close(); launch(g); } });
      }
    }
    for (const s of SECTIONS) {
      const label = t(s.labelKey);
      const hint = t(s.hintKey);
      if (matchQuery(`${label} ${hint} ${s.id}`, q)) {
        list.push({ key: `s_${s.id}`, label, sub: hint, icon: <s.icon />, run: () => { close(); openSection(s.id); } });
      }
    }
    const cmds: [string, string, string, React.ReactNode][] = [
      ['osk_toggle', t('search.cmdOsk'), t('search.cmdOskKw'), <Keyboard />],
      ['touchpad_toggle', t('search.cmdTouchpad'), t('search.cmdTouchpadKw'), <MousePointer2 />],
      ['toggle_sidebar', t('search.cmdQuickMenu'), t('search.cmdQuickMenuKw'), <SlidersHorizontal />],
    ];
    for (const [cmd, label, kw, icon] of cmds) {
      if (q && matchQuery(`${label} ${kw}`, q)) {
        list.push({ key: cmd, label, sub: t('search.openAction'), icon, run: () => { close(); command(cmd); } });
      }
    }
    return q ? list : list.filter((h) => h.game).slice(0, 8);
  }, [q, games, launch, openSection, command, t]);

  const qNow = useRef(q);
  qNow.current = q;
  useEffect(() => { setRemote([]); }, [q]);
  const searchSteam = async () => {
    if (!q.trim() || busy) return;
    const query = q.trim();
    setBusy(true);
    try {
      const list = await rpc<GameEntry[]>('games.searchKorean', { query });
      if (qNow.current.trim() !== query) return;
      setRemote(Array.isArray(list) ? list : []);
      if (!list?.length) toast(t('search.steamNotFound', { q: query }));
    } catch (e: any) {
      toast(t('search.steamFailed', { msg: e?.message ?? '' }), 'error');
    } finally { setBusy(false); }
  };

  const addFromSteam = async (g: GameEntry) => {
    try {
      const added = await rpc<GameEntry | null>('games.addCustom', { title: g.title, appId: g.appId });
      if (!added) return;
      setGames(await rpc<GameEntry[]>('games.list'));
      toast(t('search.addedToast', { title: added.title }), 'success');
      close();
    } catch (e: any) {
      toast(t('search.addFailed', { msg: e?.message ?? '' }), 'error');
    }
  };

  return (
    <div className="search-scrim" onClick={close}>
      <div className="search" role="dialog" aria-modal="true" aria-label={t('search.title')} data-nav-root onClick={(e) => e.stopPropagation()}>
        <label className="search-field">
          <SearchIcon />
          <input
            ref={input}
            type="search"
            value={q}
            placeholder={t('search.placeholder')}
            aria-label={t('search.queryAria')}
            data-spotlight-input="true"
            onChange={(e) => setQ(e.target.value)}
            onKeyDown={(e) => { if (e.key === 'Enter' && !e.nativeEvent.isComposing) { if (hits[0]) hits[0].run(); else if (q.trim()) searchSteam(); } }}
          />
        </label>
        <div className="search-results">
          {hits.slice(0, 40).map((h) => (
            <button key={h.key} type="button" className="search-hit" onClick={h.run}>
              {h.game ? <GameArt game={h.game} kind="header" className="search-thumb" /> : <span className="search-thumb search-thumb-sys">{h.icon}</span>}
              <span className="search-text"><span>{h.label}</span><small>{h.sub}</small></span>
            </button>
          ))}
          {hits.length > 40 && <p className="search-empty">{t('search.moreHits', { n: hits.length - 40 })}</p>}
          {q && hits.length === 0 && <p className="search-empty">{t('search.noMatches', { q })}</p>}
          {q && (
            <button type="button" className="search-hit search-steam" onClick={searchSteam} aria-disabled={busy || undefined}>
              <span className="search-thumb search-thumb-sys"><Plus /></span>
              <span className="search-text">
                <span>{busy ? t('search.steamSearching') : t('search.steamPrompt', { q })}</span>
                <small>{t('search.steamSub')}</small>
              </span>
            </button>
          )}
          {remote.map((g) => (
            <button key={`r${g.id}`} type="button" className="search-hit" onClick={() => addFromSteam(g)}>
              <GameArt game={g} kind="header" className="search-thumb" />
              <span className="search-text"><span>{g.title}</span><small>{t('search.steamAddSub')}</small></span>
            </button>
          ))}
        </div>
      </div>
    </div>
  );
}

// ───────────────────────────── toasts ─────────────────────────────

export function Toasts() {
  const { toasts } = useApp();
  return (
    <div className="toasts" aria-live="polite">
      {toasts.map((t) => (
        <div key={t.id} className="toast" data-tone={t.tone}>{t.text}</div>
      ))}
    </div>
  );
}

export function GestureHint({ feedback }: { feedback: GestureFeedback | null }) {
  if (!feedback || !feedback.label) return null;
  return (
    <div className="gesture-hint" data-edge={feedback.edge} data-ready={feedback.progress >= 0.85}>
      <span className="gesture-dot" style={{ transform: `scale(${0.6 + feedback.progress * 0.6})` }} />
      {feedback.label}
    </div>
  );
}

// ───────────────────────────── boot intro (minimal 400ms monochrome wordmark) ─────────────────────────────

export function BootIntro({ onDone }: { onDone: () => void }) {
  const { sfx } = useApp();
  const done = useRef(onDone);
  done.current = onDone;

  useEffect(() => {
    sfx('boot');
    const reduce = document.documentElement.dataset.motion === 'reduce';
    const timer = window.setTimeout(() => done.current(), reduce ? 120 : 400);
    return () => window.clearTimeout(timer);
  }, [sfx]);

  useNavHandler(() => { done.current(); return true; });

  return (
    <div className="boot" data-boot-intro="true" onClick={onDone} aria-hidden>
      <span className="boot-word">ezgmhub</span>
    </div>
  );
}
