import { useEffect, useRef, useState } from 'react';
import { Trophy, Lock, ImagePlus, Search, RotateCcw, Plus } from 'lucide-react';
import { rpc } from '../bridge';
import { useI18n, type I18nKey } from '../i18n';
import { useApp } from '../store';
import { focusFirst, useNavHandler } from '../nav';
import { useRestoreFocus } from '../hooks/useRestoreFocus';
import { GameArt, GameBlurb, koreanLabel, playtime, lastPlayed } from '../themes/common';
import type { AchievementSummary, AppConfig, GameCollection, GameEntry, GameProfile } from '../types';
import { Action, Btn, Choice, Cycle, Group, Info, TextField, Toggle } from './controls';
import { fmtBytes } from './ToolsExtras';

type Tab = 'play' | 'tune' | 'art' | 'trophy' | 'manage';
const TAB_KEYS: { id: Tab; k: I18nKey }[] = [
  { id: 'play', k: 'opt.tabPlay' },
  { id: 'tune', k: 'opt.tabTune' },
  { id: 'art', k: 'opt.tabArt' },
  { id: 'trophy', k: 'opt.tabTrophy' },
  { id: 'manage', k: 'opt.tabManage' },
];

export function GameOptions({ game, onClose }: { game: GameEntry; onClose: () => void }) {
  const { config, setConfig, setGames, launch, toast, sfx } = useApp();
  const { locale, t } = useI18n();
  const [tab, setTab] = useState<Tab>('play');
  const base: GameProfile = config.perGameProfiles[game.id] ?? {
    autoTier: 'auto', mouseOverride: 'auto', playTimeSeconds: game.playTimeSeconds, pinned: false, launchArgs: '', forceBorderlessWindowed: false,
  };

  useRestoreFocus();

  useNavHandler((k) => {
    if (k === 'b') { onClose(); return true; }
    if (k === 'lb' || k === 'rb') {
      const i = TAB_KEYS.findIndex((x) => x.id === tab);
      const n = (i + (k === 'rb' ? 1 : -1) + TAB_KEYS.length) % TAB_KEYS.length;
      setTab(TAB_KEYS[n].id);
      sfx('tab');
      window.setTimeout(() => focusFirst(`.sheet-tabs .sheet-tab:nth-child(${n + 1})`), 0);
      return true;
    }
    return false;
  });

  const draft = useRef<GameProfile | null>(null);
  const inflight = useRef(0);
  const save = async (p: Partial<GameProfile>) => {
    const profile = { ...(draft.current ?? base), ...p };
    draft.current = profile;
    inflight.current++;
    try {
      const res = await rpc<{ config: AppConfig; games: GameEntry[] }>('games.setProfile', { gameId: game.id, profile });
      if (res?.config) setConfig(res.config);
      if (res?.games) setGames(res.games);
    } catch (e: any) {
      toast(t('app.saveFailed', { msg: e?.message ?? '' }), 'error');
    } finally {
      if (--inflight.current === 0) draft.current = null;
    }
  };

  const pt = playtime(base.playTimeSeconds || game.playTimeSeconds, locale);
  const koTag = locale === 'ko' ? koreanLabel(game, locale) : '';

  return (
    <div className="sheet-scrim" onClick={onClose}>
      <div className="sheet" role="dialog" aria-modal="true" aria-label={t('opt.aria', { title: game.title })} data-nav-root onClick={(e) => e.stopPropagation()}>
        <div className="sheet-head">
          <GameArt game={game} kind="header" className="sheet-art" />
          <div className="sheet-title">
            <h2>{game.title}</h2>
            <p>{[game.genres, pt && t('opt.playedMeta', { time: pt }), koTag].filter(Boolean).join(' · ')}</p>
          </div>
        </div>
        <div className="sheet-tabs" role="tablist">
          {TAB_KEYS.map((item) => (
            <button key={item.id} type="button" role="tab" aria-selected={tab === item.id} className="sheet-tab" onClick={() => { sfx('tab'); setTab(item.id); }}>
              {t(item.k)}
            </button>
          ))}
        </div>
        <div className="sheet-body sys-section">
          {tab === 'play' && <PlayTab game={game} base={base} save={save} onLaunch={() => { onClose(); launch(game); }} />}
          {tab === 'tune' && <TuneTab game={game} base={base} save={save} />}
          {tab === 'art' && <ArtTab game={game} />}
          {tab === 'trophy' && <TrophyTab game={game} />}
          {tab === 'manage' && <ManageTab game={game} onClose={onClose} toast={toast} />}
        </div>
      </div>
    </div>
  );
}

function PlayTab({ game, base, save, onLaunch }: { game: GameEntry; base: GameProfile; save: (p: Partial<GameProfile>) => void; onLaunch: () => void }) {
  const { config, setConfig, toast } = useApp();
  const { locale, t } = useI18n();
  const cols = config.collections ?? [];
  const [newName, setNewName] = useState('');

  const setCols = async (next: GameCollection[]) => {
    const before = config;
    setConfig({ ...config, collections: next });
    try {
      const saved = await rpc<AppConfig>('collections.set', { collections: next });
      if (saved?.theme) setConfig(saved);
    } catch (e: any) {
      setConfig(before);
      toast(t('opt.colSaveFail', { msg: e?.message ?? '' }), 'error');
    }
  };
  const addCol = () => {
    const name = newName.trim();
    if (!name) return;
    if (cols.some((c) => c.name === name)) { toast(t('opt.colDuplicate', { name }), 'error'); return; }
    setCols([...cols, { id: Math.random().toString(36).slice(2, 10), name, gameIds: [game.id] }]);
    setNewName('');
  };
  const toggleCol = (c: GameCollection) =>
    setCols(cols.map((x) => (x.id === c.id ? { ...x, gameIds: x.gameIds.includes(game.id) ? x.gameIds.filter((id) => id !== game.id) : [...x.gameIds, game.id] } : x)));

  return (
    <>
      <Group>
        <Action label={t('common.play')} tone="primary" sub={game.lastPlayedUtc ? t('opt.lastMeta', { when: lastPlayed(game.lastPlayedUtc, locale) }) : undefined} onClick={onLaunch} />
        <Toggle label={t('opt.pinHome')} checked={!!base.pinned} onChange={(v) => save({ pinned: v })} />
        {game.hltbMainHours ? (
          <Info
            label={t('opt.timeToBeat')}
            value={game.hltbCompleteHours
              ? t('game.mainAndComplete', { m: Math.round(game.hltbMainHours), c: Math.round(game.hltbCompleteHours) })
              : t('game.mainHours', { h: Math.round(game.hltbMainHours) })}
          />
        ) : null}
      </Group>
      <GameBlurb game={game} className="opt-blurb" lines={6} />
      <Group title={t('opt.collections')}>
        {cols.map((c) => (
          <button key={c.id} type="button" role="checkbox" aria-checked={c.gameIds.includes(game.id)} className="sys-row clean-row" onClick={() => toggleCol(c)}>
            <span className="clean-check" aria-hidden />
            <span className="sys-row-text"><span className="sys-label">{c.name}</span><span className="sys-sub">{t('opt.collectionCount', { n: c.gameIds.length })}</span></span>
          </button>
        ))}
        <div className="sys-row sys-row-input">
          <span className="sys-row-text"><span className="sys-label">{t('opt.newCollection')}</span></span>
          <input value={newName} placeholder={t('opt.newCollectionPlaceholder')} onChange={(e) => setNewName(e.target.value)}
            onKeyDown={(e) => { if (e.key === 'Enter' && !e.nativeEvent.isComposing) addCol(); }} />
          <Btn disabled={!newName.trim()} onClick={addCol}><Plus /> {t('opt.create')}</Btn>
        </div>
      </Group>
    </>
  );
}

function TuneTab({ game, base, save }: { game: GameEntry; base: GameProfile; save: (p: Partial<GameProfile>) => void }) {
  const { patch, config, boot, capabilities } = useApp();
  const { t } = useI18n();
  const a = base.autoTune;
  const hzList = boot.displayAudio.availableRefreshRates;
  const resList = boot.displayAudio.availableResolutions;

  const tdpOpts = [
    { v: 'auto', l: t('common.auto') }, { v: '6', l: '6W' }, { v: '8', l: '8W' }, { v: '10', l: '10W' }, { v: '12', l: '12W' },
    { v: '15', l: '15W' }, { v: '18', l: '18W' }, { v: '20', l: '20W' }, { v: '25', l: '25W' },
  ];

  return (
    <>
      {capabilities.supportsTdp && (
        <Group title={t('opt.autoTuneResult')} note={config.performance.autoTuneEnabled ? undefined : t('opt.autoTuneOffNote')}>
          {a?.state === 'tuned' ? (
            <>
              <Info
                label={t('opt.target')}
                value={`${a.targetFps}fps${a.refreshHz ? ` · ${a.refreshHz}Hz` : ''}${a.fpsCap ? t('opt.fpsCapSuffix') : ''}`}
                sub={a.avgFps ? `${t('opt.measuredAvg', { avg: a.avgFps })}${a.low1Fps ? t('opt.measuredLow1', { low: a.low1Fps }) : ''}` : undefined}
              />
              <Info label={t('opt.powerDraw')} value={t('opt.powerDrawVal', { batt: a.tdpBattery, ac: a.tdpAc })} />
              <Action label={t('perf.remeasure')} sub={t('opt.remeasureSub')} onClick={() => patch('perf.resetLearning', { gameId: game.id })}><RotateCcw /></Action>
            </>
          ) : (
            <p className="sys-empty">{t('opt.notMeasured')}</p>
          )}
        </Group>
      )}
      <Group title={t('opt.manualOverrides')} note={capabilities.supportsTdp ? t('opt.overridesNote') : undefined}>
        {capabilities.supportsTdp && (
          <Cycle label={t('perf.tdp')} value={base.tdpOverride != null ? String(base.tdpOverride) : 'auto'} options={tdpOpts} onChange={(v) => save({ tdpOverride: v === 'auto' ? null : Number(v) })} />
        )}
        {hzList.length > 1 && (
          <Choice label={t('qm.refreshRate')} value={base.refreshOverride ?? 0} options={[{ v: 0, l: t('common.auto') }, ...hzList.map((h) => ({ v: h, l: `${h}Hz` }))]} onChange={(v) => save({ refreshOverride: v || null })} />
        )}
        {resList.length > 1 && (
          <Choice label={t('set.resolution')} value={base.resolutionOverride ?? ''} options={[{ v: '', l: t('common.auto') }, ...resList.slice(0, 3).map((r) => ({ v: r, l: r.replace('x', '×') }))]} onChange={(v) => save({ resolutionOverride: v || null })} wrap />
        )}
        <Choice
          label={t('qm.fpsLimit')}
          sub={boot.rtssInstalled ? undefined : t('qm.rtssRequired')}
          value={base.fpsCapOverride == null ? -1 : base.fpsCapOverride}
          options={[{ v: -1, l: t('common.auto') }, { v: 30, l: '30' }, { v: 40, l: '40' }, { v: 45, l: '45' }, { v: 60, l: '60' }, { v: 0, l: t('common.off') }]}
          onChange={(v) => save({ fpsCapOverride: v < 0 ? null : v })}
          wrap
        />
      </Group>
      <Group title={t('opt.launchGroup')}>
        <Toggle label={t('opt.borderless')} sub={t('opt.borderlessSub')} checked={!!base.forceBorderlessWindowed} onChange={(v) => save({ forceBorderlessWindowed: v })} />
        <Toggle label={t('opt.autoUpscaleLaunch')} checked={!!base.autoUpscale} onChange={(v) => save({ autoUpscale: v })} />
        <TextField label={t('opt.launchArgs')} value={base.launchArgs ?? ''} placeholder="-dx11" onCommit={(v) => save({ launchArgs: v })} />
      </Group>
    </>
  );
}

function ArtTab({ game }: { game: GameEntry }) {
  const { config, setConfig, setGames, toast } = useApp();
  const { t } = useI18n();
  const [kind, setKind] = useState<'cover' | 'hero' | 'logo'>('cover');
  const [results, setResults] = useState<string[] | null>(null);
  const [busy, setBusy] = useState(false);
  const hasKey = !!config.integrations?.steamGridDbApiKey;
  const kindRef = useRef(kind);
  kindRef.current = kind;
  useEffect(() => setResults(null), [kind]);

  const apply = async (args: object) => {
    try {
      const r = await rpc<{ config: AppConfig; games: GameEntry[] } | null>('games.art.set', { gameId: game.id, kind, ...args });
      if (r) { if (r.config) setConfig(r.config); if (r.games) setGames(r.games); toast(t('opt.artChanged'), 'success'); }
    } catch (e: any) {
      toast(t('opt.artFail', { msg: e?.message ?? '' }), 'error');
    }
  };
  const search = async () => {
    if (busy) return;
    const k = kind;
    setBusy(true);
    try {
      const list = await rpc<string[]>('games.art.search', { gameId: game.id, kind: k });
      if (kindRef.current === k) setResults(Array.isArray(list) ? list : []);
    } catch (e: any) { toast(t('opt.artSearchFail', { msg: e?.message ?? '' }), 'error'); if (kindRef.current === k) setResults([]); }
    finally { setBusy(false); }
  };

  return (
    <>
      <Group>
        <Choice
          label={t('opt.artKind')}
          value={kind}
          options={[{ v: 'cover', l: t('opt.artCover') }, { v: 'hero', l: t('opt.artHero') }, { v: 'logo', l: t('opt.artLogo') }]}
          onChange={setKind}
        />
        <div className={`art-preview art-preview-${kind}`}>
          {kind === 'logo'
            ? (game.logoUrl ? <img src={game.logoUrl} alt="" onError={(e) => ((e.target as HTMLImageElement).style.display = 'none')} /> : <span>{t('opt.noLogo')}</span>)
            : <GameArt game={game} kind={kind === 'hero' ? 'hero' : 'cover'} className="art-preview-img" />}
        </div>
        <div className="sys-inline-actions">
          <Btn tone="primary" disabled={!hasKey} busy={busy} onClick={search} title={hasKey ? undefined : t('opt.sgdbNeedKeyTitle')}>
            <Search /> {busy ? t('opt.searching') : t('opt.searchSgdb')}
          </Btn>
          <Btn onClick={() => apply({ pickFile: true })}><ImagePlus /> {t('opt.pickImage')}</Btn>
          <Btn onClick={() => apply({ url: '' })}><RotateCcw /> {t('opt.resetArt')}</Btn>
        </div>
        {!hasKey && <p className="sys-note">{t('opt.sgdbNeedKeyNote')}</p>}
      </Group>
      {results && (
        <div className={`art-results art-results-${kind}`}>
          {results.length === 0 && <p className="sys-empty">{t('opt.artNoResults')}</p>}
          {results.map((u) => (
            <button key={u} type="button" className="art-result" onClick={() => apply({ url: u })} aria-label={t('opt.artPickAria')}>
              <img src={u} alt="" loading="lazy" />
            </button>
          ))}
        </div>
      )}
    </>
  );
}

function TrophyTab({ game }: { game: GameEntry }) {
  const { config } = useApp();
  const { locale, t } = useI18n();
  const [data, setData] = useState<AchievementSummary | null>(null);
  useEffect(() => {
    if (!config.integrations?.achievementsEnabled) return;
    let live = true;
    setData(null);
    rpc<AchievementSummary>('games.achievements', { gameId: game.id })
      .then((d) => { if (live) setData(d ?? { available: false, message: t('opt.trophyUnavailable'), unlocked: 0, total: 0, items: [] }); })
      .catch((e) => { if (live) setData({ available: false, message: e.message, unlocked: 0, total: 0, items: [] }); });
    return () => { live = false; };
  }, [game.id, config.integrations?.achievementsEnabled, t]);
  if (!config.integrations?.achievementsEnabled) return <p className="sys-empty">{t('opt.trophyDisabled')}</p>;
  if (!data) return <p className="sys-empty">{t('common.loading')}</p>;
  if (!data.available) return <p className="sys-empty">{data.message}</p>;
  const pct = Math.round((data.unlocked / Math.max(1, data.total)) * 100);
  const known = data.progressKnown !== false;
  return (
    <>
      <div className="trophy-head">
        <Trophy aria-hidden />
        {known
          ? <div><b>{data.unlocked} / {data.total}</b><span>{t('opt.trophyUnlockedPct', { pct })}</span></div>
          : <div><b>{t('opt.trophyCount', { n: data.total })}</b><span>{t('opt.trophyUnknownProgress')}</span></div>}
        {known && <span className="sys-progress trophy-bar"><span style={{ width: `${pct}%` }} /></span>}
      </div>
      {data.note && <p className="sys-note trophy-note">{data.note}</p>}
      <div className="trophy-list">
        {(data.items ?? []).map((a, i) => (
          <div key={i} className="trophy" data-unlocked={known ? a.unlocked : 'unknown'}>
            {a.icon ? <img src={a.icon} alt="" loading="lazy" /> : a.unlocked ? <Trophy /> : <Lock />}
            <span className="sys-row-text">
              <span className="sys-label">{a.name}</span>
              <span className="sys-sub">{a.description || (a.unlocked ? '' : t('opt.trophyHidden'))}</span>
            </span>
            {a.unlocked && a.unlockedUtc
              ? <span className="trophy-date">{new Date(a.unlockedUtc).toLocaleDateString(locale === 'ko' ? 'ko-KR' : 'en-US')}</span>
              : !!a.percent && <span className="trophy-date" title={t('opt.trophyGlobalPctTitle')}>{a.percent < 10 ? a.percent.toFixed(1) : Math.round(a.percent)}%</span>}
          </div>
        ))}
      </div>
    </>
  );
}

function ManageTab({ game, onClose, toast }: { game: GameEntry; onClose: () => void; toast: (t: string, tone?: any) => void }) {
  const { setGames, setConfig } = useApp();
  const { locale, t } = useI18n();
  const [armed, setArmed] = useState(false);
  const renamed = !!game.storeTitle && game.storeTitle !== game.title;
  const rename = async (title: string) => {
    try {
      const r = await rpc<{ config: AppConfig; games: GameEntry[] }>('games.rename', { gameId: game.id, title });
      if (r?.config) setConfig(r.config);
      if (r?.games) setGames(r.games);
      toast(title ? t('opt.renamedOk', { title }) : t('opt.renameReset'), 'success');
    } catch (e: any) { toast(t('opt.renameFail', { msg: e?.message ?? '' }), 'error'); }
  };
  return (
    <Group>
      <TextField
        label={t('opt.gameTitle')}
        sub={renamed ? t('opt.renamedSub', { orig: game.storeTitle ?? '' }) : t('opt.renameSub')}
        value={game.title}
        placeholder={game.storeTitle || game.title}
        onCommit={rename}
      />
      <Info label={t('opt.installSize')} value={fmtBytes(game.sizeBytes)} sub={game.installDir || undefined} />
      <Action label={t('opt.openFolder')} disabled={!game.installDir} onClick={() => rpc('games.openFolder', { gameId: game.id }).catch(() => toast(t('opt.openFolderFail'), 'error'))} />
      {locale === 'ko' && (
        <Action label={t('opt.searchPatch')} onClick={() => window.open(`https://www.google.com/search?q=${encodeURIComponent(game.title + ' 한글패치')}`, '_blank')} />
      )}
      {game.source !== 'custom' && (
        <Action label={t('opt.uninstallGame')} sub={t('opt.uninstallSub')} tone="danger" onClick={async () => {
          const r = await rpc<{ opened: boolean }>('games.uninstall', { gameId: game.id }).catch(() => null);
          if (!r?.opened) toast(t('tools.uninstallFail'), 'error');
        }} />
      )}
      {game.source === 'custom' && (
        <Action label={armed ? t('opt.removeConfirm') : t('opt.removeCustom')} sub={t('opt.removeCustomSub')} tone="danger" onClick={async () => {
          if (!armed) { setArmed(true); window.setTimeout(() => setArmed(false), 3000); return; }
          try {
            const games = await rpc<GameEntry[]>('games.remove', { gameId: game.id });
            setGames(games);
            toast(t('opt.removedToast', { title: game.title }));
            onClose();
          } catch (e: any) { toast(t('opt.removeFail', { msg: e?.message ?? '' }), 'error'); }
        }} />
      )}
    </Group>
  );
}
