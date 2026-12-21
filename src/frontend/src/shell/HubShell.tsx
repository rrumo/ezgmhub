import { useState } from 'react';
import { ArrowLeft, LayoutGrid, Play, Search, SlidersHorizontal } from 'lucide-react';
import { useI18n } from '../i18n';
import { useApp } from '../store';
import { GameArt, GameBlurb, GameStats, HomeArt, HomeWidgets, StatusCluster, WindowButtons, homeRow, useAutoTuneText, useWindowDrag } from '../themes/common';
import { SECTIONS } from '../themes/registry';
import { EmptyLibrary, Hint, LibraryGrid, SectionNav, SectionScroll, SectionTitle, useSectionKeys, useTileHandlers } from '../themes/system';
import type { GameEntry } from '../types';

function Tile({ g, active }: { g: GameEntry; active: boolean }) {
  const { launch } = useApp();
  const { t } = useI18n();
  const h = useTileHandlers(g, () => (active ? launch(g) : undefined));
  return (
    <button type="button" className="hub-tile" data-game-id={g.id} data-active={active} aria-label={g.title} {...h}>
      <GameArt game={g} kind="cover" className="hub-tile-art" position="center 22%" />
      {active && (
        <span className="hub-play-pill">
          <Play aria-hidden />
          <span>{t('common.play')}</span>
        </span>
      )}
    </button>
  );
}

function TuneLine({ id, className }: { id: string; className: string }) {
  const tune = useAutoTuneText(id);
  return tune.text ? <p className={className} data-state={tune.state}>{tune.text}</p> : null;
}

export function HubShell() {
  const { games, selectedGame: g, section, openSection, setSearchOpen, command, capabilities } = useApp();
  const { t } = useI18n();
  const [all, setAll] = useState(false);
  const drag = useWindowDrag();
  useSectionKeys();

  return (
    <div className="shell shell-hub" data-shell="hub" data-mode={section ? 'section' : 'home'}>
      <div className="hub-bg" aria-hidden>
        {!section && !all && <HomeArt game={g} />}
        <div className="hub-bg-grid" />
        <div className="hub-bg-vignette" />
      </div>

      <header className="hub-status" {...drag}>
        <span className="hub-brand">
          <svg className="hub-brand-mark" viewBox="0 0 32 22" fill="none" aria-hidden>
            <rect x="1" y="1" width="30" height="20" rx="10" fill="currentColor" />
            <rect x="6" y="9.6" width="7.6" height="2.8" rx="0.9" fill="var(--bg)" />
            <rect x="8.4" y="7.2" width="2.8" height="7.6" rx="0.9" fill="var(--bg)" />
            <circle cx="24" cy="8.7" r="2.1" fill="var(--bg)" />
            <circle cx="19.3" cy="13.3" r="2.1" fill="var(--bg)" />
          </svg>
          <span className="hub-brand-word">{t('app.name')}</span>
        </span>
        <div className="hub-status-right" data-no-drag>
          {!section && <HomeWidgets className="hub-widgets" />}
          <StatusCluster clock="ampm" />
          <WindowButtons className="hub-win" />
        </div>
      </header>

      {!section && (
        <div className="hub-home">
          <div className="hub-function" role="toolbar" aria-label={t('nav.functionBar')}>
            <button type="button" className="hub-fn" onClick={() => setSearchOpen(true)}>
              <Search aria-hidden />
              <span>{t('common.search')}</span>
            </button>
            <button type="button" className="hub-fn hub-tile-lib" onClick={() => setAll(true)}>
              <LayoutGrid aria-hidden />
              <span>{t('nav.library')}</span>
            </button>
            {SECTIONS.map((s) => {
              const Icon = s.icon;
              return (
                <button key={s.id} type="button" className="hub-fn" onClick={() => openSection(s.id)}>
                  <Icon aria-hidden />
                  <span>{t(s.labelKey)}</span>
                </button>
              );
            })}
            <button type="button" className="hub-fn" onClick={() => command('toggle_sidebar')}>
              <SlidersHorizontal aria-hidden />
              <span>{t('nav.quickMenu')}</span>
            </button>
          </div>

          {games.length === 0 ? (
            <EmptyLibrary className="hub-empty" />
          ) : (
            <>
              <div className="hub-row" role="group" aria-label={t('nav.library')} data-nav-zone="row">
                {homeRow(games, g, 16).map((x) => (
                  <Tile key={x.id} g={x} active={x.id === g?.id} />
                ))}
              </div>
              {g && (
                <div className="hub-info" key={g.id}>
                  <h1 title={g.title}>{g.title}</h1>
                  <p className="hub-meta">{[g.genres, g.developer?.split(',')[0], /(19|20)\d{2}/.exec(g.releaseDate || '')?.[0]].filter(Boolean).join('  ·  ')}</p>
                  <GameBlurb game={g} className="hub-blurb" facts={false} lines={2} />
                  {capabilities.supportsTdp && <TuneLine id={g.id} className="hub-tune" />}
                  <GameStats game={g} />
                </div>
              )}
            </>
          )}

          <footer className="hub-foot">
            <Hint k="A">{t('common.play')}</Hint>
            <Hint k="≡">{t('common.options')}</Hint>
            <Hint k="X">{t('common.search')}</Hint>
            <Hint k="Y">{t('nav.quickMenu')}</Hint>
          </footer>
        </div>
      )}

      {section && (
        <div className="hub-settings" data-nav-root>
          <div className="hub-settings-head">
            <button className="hub-back" type="button" onClick={() => openSection(null)} aria-label={t('common.back')} title={t('common.back')}>
              <ArrowLeft aria-hidden />
            </button>
            <SectionTitle id={section} />
          </div>
          <div className="hub-settings-body">
            <SectionNav className="hub-sec-nav" />
            <SectionScroll id={section} className="hub-sec-scroll" />
          </div>
          <footer className="hub-foot">
            <Hint k="B">{t('common.back')}</Hint>
            <Hint k="LB">{t('common.prev')}</Hint>
            <Hint k="RB">{t('common.next')}</Hint>
          </footer>
        </div>
      )}

      {all && <LibraryGrid onClose={() => setAll(false)} title={t('nav.library')} className="hub-lib" />}
    </div>
  );
}
