import { useEffect, useRef, useState } from 'react';
import { Gamepad2, Play, Power } from 'lucide-react';
import { onHostEvent, rpc } from '../bridge';
import { useI18n } from '../i18n';
import { useApp } from '../store';
import { useT } from '../telemetry';
import { useNavHandler } from '../nav';
import { GameArt, GameLogo, cleanText, minutesText, useAutoTuneText, useRootFlag } from '../themes/common';
import { Hint } from '../themes/system';
import type { GameEntry, PlayStatsSummary } from '../types';

export function useGameControls() {
  const { toast, sfx } = useApp();
  const { t } = useI18n();
  const [stage, setStage] = useState<'idle' | 'confirm' | 'busy' | 'force'>('idle');
  const timer = useRef<number | null>(null);
  useEffect(() => () => { if (timer.current) window.clearTimeout(timer.current); }, []);
  const arm = (next: 'confirm' | 'force') => {
    setStage(next);
    if (timer.current) window.clearTimeout(timer.current);
    timer.current = window.setTimeout(() => setStage('idle'), 4000);
  };

  const resume = async () => {
    sfx('confirm');
    const r = await rpc<{ ok: boolean }>('games.resume').catch(() => ({ ok: false }));
    if (!r?.ok) toast(t('flow.resumeNotFound'), 'error');
  };

  const quit = async () => {
    if (stage === 'idle') { sfx('move'); arm('confirm'); return; }
    if (stage === 'busy') return;
    const force = stage === 'force';
    if (timer.current) window.clearTimeout(timer.current);
    setStage('busy');
    const r = await rpc<{ ok: boolean; message: string }>('games.quit', { force }).catch((e) => ({ ok: false, message: String(e?.message ?? e) }));
    if (r?.ok) { sfx('back'); setStage('idle'); toast(r.message || t('flow.quitOk'), 'success'); }
    else { arm('force'); toast(r?.message || t('flow.quitNoResponse'), 'error'); }
  };

  const quitLabel =
    stage === 'confirm' ? t('flow.quitConfirm')
    : stage === 'busy' ? t('flow.quitBusy')
    : stage === 'force' ? t('flow.quitForce')
    : t('flow.quit');
  return { resume, quit, quitLabel, quitStage: stage };
}

export function LaunchSplash() {
  const { launching, setLaunching } = useApp();
  const { t } = useI18n();
  const active = useT((x) => x.activeGameId);
  const [slow, setSlow] = useState(false);
  const tune = useAutoTuneText(launching?.id);
  useRootFlag('covered', !!launching);

  useEffect(() => {
    if (!launching) return;
    setSlow(false);
    const t1 = window.setTimeout(() => setSlow(true), 15000);
    const t2 = window.setTimeout(() => setLaunching(null), 120000);
    return () => { window.clearTimeout(t1); window.clearTimeout(t2); };
  }, [launching?.id]);

  useEffect(() => onHostEvent('game:entered', () => setLaunching(null)), []);
  useEffect(() => { if (launching && active === launching.id) setLaunching(null); }, [active, launching?.id]);
  useEffect(() => {
    const onVis = () => { if (document.hidden) setLaunching(null); };
    document.addEventListener('visibilitychange', onVis);
    return () => document.removeEventListener('visibilitychange', onVis);
  }, []);

  useNavHandler((k) => {
    if (k === 'b') setLaunching(null);
    return true;
  }, !!launching);

  if (!launching) return null;
  return (
    <div className="launch" role="status" aria-live="polite" aria-label={t('flow.launchingAria', { title: launching.title })}>
      <GameArt game={launching} kind="hero" className="launch-bg" position="center 30%" />
      <div className="launch-shade" />
      <div className="launch-body">
        <GameArt game={launching} kind="cover" className="launch-cover" position="center 18%" />
        <div className="launch-text">
          <GameLogo game={launching} className="launch-title" />
          <p className="launch-status">
            <span className="launch-spinner" aria-hidden />
            {slow ? t('flow.launchSlow') : t('flow.launching')}
          </p>
          {tune.text && <p className="launch-tune" data-state={tune.state}>{tune.text}</p>}
          {cleanText(launching.description) && <p className="launch-desc">{cleanText(launching.description)}</p>}
        </div>
      </div>
      <button type="button" className="launch-cancel" onClick={() => setLaunching(null)}>
        <Hint k="B">{t('flow.backHome')}</Hint>
      </button>
    </div>
  );
}

export function NowPlayingBar() {
  const { games, section, launching, optionsGame, searchOpen } = useApp();
  const { locale, t } = useI18n();
  const tel = useT((x) => ({ id: x.activeGameId, title: x.activeGameTitle, min: x.activeGameMinutes, fps: x.liveFps }));
  const { resume, quit, quitLabel, quitStage } = useGameControls();
  const hidden = !tel.id || !!section || !!launching || !!optionsGame || searchOpen;
  useRootFlag('playing', !hidden);
  if (hidden) return null;
  const g: GameEntry | undefined = games.find((x) => x.id === tel.id);
  return (
    <div className="np-bar" role="region" aria-label={t('flow.nowPlayingAria')}>
      {g ? <GameArt game={g} kind="cover" className="np-art" position="center 18%" /> : <span className="np-art np-art-empty"><Gamepad2 /></span>}
      <span className="np-text">
        <small><i className="np-live" aria-hidden />{t('flow.playingMeta', { time: minutesText(Math.max(1, tel.min), locale) })}{tel.fps > 0 ? ` · ${tel.fps}fps` : ''}</small>
        <b>{g?.title ?? tel.title}</b>
      </span>
      <button type="button" className="np-btn np-resume" onClick={resume}><Play aria-hidden />{t('flow.resume')}</button>
      <button type="button" className="np-btn np-quit" data-stage={quitStage} onClick={quit}><Power aria-hidden />{quitLabel}</button>
    </div>
  );
}

export function GameEndWatcher() {
  const { toast, selectGame, setGames, setPlayStats, games, sfx } = useApp();
  const { locale, t } = useI18n();
  const gamesRef = useRef(games);
  gamesRef.current = games;
  const fnRef = useRef({ sfx, selectGame, toast, setGames, setPlayStats, locale, t });
  fnRef.current = { sfx, selectGame, toast, setGames, setPlayStats, locale, t };
  useEffect(() => onHostEvent<{ id: string; title: string; minutes: number; avgFps: number }>('game:ended', (e) => {
    const { sfx, selectGame, toast, setGames, setPlayStats, locale, t } = fnRef.current;
    sfx('boot');
    const summary = t('flow.endedSummary', { title: e.title, time: minutesText(Math.max(1, e.minutes), locale) })
      + (e.avgFps > 0 ? t('flow.endedAvgFps', { fps: e.avgFps }) : '');
    toast(summary, 'success');
    const g = gamesRef.current.find((x) => x.id === e.id);
    if (g) selectGame(g);
    rpc<GameEntry[]>('games.list').then((list) => { if (Array.isArray(list) && list.length) setGames(list); }).catch(() => {});
    rpc<PlayStatsSummary>('stats.getSummary').then((s) => { if (s?.daily7Days) setPlayStats(s); }).catch(() => {});
  }), []);
  return null;
}
