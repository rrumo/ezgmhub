import { useEffect, useState } from 'react';
import { FolderOpen, MonitorSmartphone } from 'lucide-react';
import { rpc } from '../bridge';
import { useI18n } from '../i18n';
import { useApp } from '../store';
import { useNavHandler, focusFirst } from '../nav';
import { useRestoreFocus } from '../hooks/useRestoreFocus';
import type { GameEntry } from '../types';

type Candidate = { path: string; title: string; target: string; score: number; reason: string; confident: boolean; alreadyAdded: boolean };

export function DesktopFinder({ onClose }: { onClose: () => void }) {
  const { setGames, toast, sfx } = useApp();
  const { t } = useI18n();
  const [list, setList] = useState<Candidate[] | null>(null);
  const [picked, setPicked] = useState<Set<string>>(new Set());
  const [busy, setBusy] = useState(false);
  const [folder, setFolder] = useState<string | null>(null);
  const where = folder ? folder.split(/[\\/]/).filter(Boolean).pop() ?? folder : t('desk.desktop');

  const pickFolder = async () => {
    const f = await rpc<string | null>('games.pickFolder').catch(() => null);
    if (f) { sfx('confirm'); setList(null); setFolder(f); }
  };

  useEffect(() => {
    let live = true;
    let timer = 0;
    rpc<Candidate[]>('games.findDesktop', folder ? { folder } : undefined)
      .then((c) => {
        if (!live) return;
        const fresh = (Array.isArray(c) ? c : []).filter((x) => !x.alreadyAdded);
        setList(fresh);
        setPicked(new Set(fresh.filter((x) => x.confident).map((x) => x.target)));
        timer = window.setTimeout(() => focusFirst('.clean-row'), 60);
      })
      .catch(() => { if (live) setList([]); });
    return () => { live = false; window.clearTimeout(timer); };
  }, [folder]);

  useNavHandler((k) => { if (k === 'b') { onClose(); return true; } return k === 'lb' || k === 'rb'; });
  useRestoreFocus();

  const add = async () => {
    if (busy || picked.size === 0) return;
    setBusy(true);
    try {
      const r = await rpc<{ added: number; games: GameEntry[] }>('games.addDesktop', { targets: [...picked], ...(folder ? { folder } : {}) });
      if (r?.games) setGames(r.games);
      sfx('confirm');
      toast(r?.added ? t('desk.addedToast', { n: r.added }) : t('desk.addedNone'), r?.added ? 'success' : 'info');
      onClose();
    } catch (e: any) {
      toast(t('search.addFailed', { msg: e?.message ?? '' }), 'error');
    } finally { setBusy(false); }
  };

  return (
    <div className="sheet-scrim" onClick={onClose}>
      <div className="sheet desk-sheet" role="dialog" aria-modal="true" aria-label={t('desk.title', { where })} data-nav-root onClick={(e) => e.stopPropagation()}>
        <div className="sheet-head">
          {folder ? <FolderOpen className="desk-icon" aria-hidden /> : <MonitorSmartphone className="desk-icon" aria-hidden />}
          <div className="sheet-title">
            <h2>{t('desk.title', { where })}</h2>
            <p>{folder ? t('desk.descFolder', { folder }) : t('desk.descDesktop')}</p>
          </div>
        </div>
        <div className="sheet-body sys-section">
          {list === null && <p className="sys-empty">{t('desk.scanning', { where })}</p>}
          {list?.length === 0 && <p className="sys-empty">{t('desk.empty', { where })}</p>}
          {!!list?.length && (
            <div className="sys-group-body">
              {list.map((c) => (
                <button
                  key={c.target}
                  type="button"
                  role="checkbox"
                  aria-checked={picked.has(c.target)}
                  className="sys-row clean-row"
                  onClick={() => setPicked((p) => { const n = new Set(p); if (n.has(c.target)) n.delete(c.target); else n.add(c.target); return n; })}
                >
                  <span className="clean-check" aria-hidden />
                  <span className="sys-row-text">
                    <span className="sys-label">{c.title}</span>
                    <span className="sys-sub">{[c.reason, c.confident ? t('desk.confident') : t('desk.maybe'), c.target.includes('://') ? '' : c.target.split('\\').pop()].filter(Boolean).join(' · ')}</span>
                  </span>
                </button>
              ))}
            </div>
          )}
          <div className="sys-inline-actions">
            <button type="button" className="sys-btn" data-tone="primary" disabled={picked.size === 0} aria-disabled={busy || undefined} onClick={add}>
              {busy ? t('desk.adding') : t('desk.addCount', { n: picked.size })}
            </button>
            <button type="button" className="sys-btn" onClick={pickFolder}>{folder ? t('desk.pickOther') : t('desk.pickFolder')}</button>
            <button type="button" className="sys-btn" onClick={onClose}>{t('common.close')}</button>
          </div>
        </div>
      </div>
    </div>
  );
}
