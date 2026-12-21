import { useState } from 'react';
import { rpc } from '../bridge';
import { useI18n } from '../i18n';
import { useApp } from '../store';
import { focusFirst } from '../nav';
import { GameArt, lastPlayed } from '../themes/common';
import { Action, Btn, Group } from './controls';

export const fmtBytes = (b: number) =>
  b >= 1e12 ? `${(b / 1e12).toFixed(1)}TB` : b >= 1e9 ? `${(b / 1e9).toFixed(1)}GB` : b >= 1e6 ? `${Math.round(b / 1e6)}MB` : b > 0 ? `${Math.round(b / 1e3)}KB` : '—';

type Target = { id: string; label: string; note: string; bytes: number };

export function CleanupGroup() {
  const { toast } = useApp();
  const { t } = useI18n();
  const [targets, setTargets] = useState<Target[] | null>(null);
  const [picked, setPicked] = useState<Set<string>>(new Set());
  const [busy, setBusy] = useState(false);
  const [armed, setArmed] = useState(false);

  const scan = async () => {
    setBusy(true);
    try {
      const res = await rpc<Target[]>('cleanup.scan');
      const list = Array.isArray(res) ? res.filter((x) => x.bytes > 0) : [];
      setTargets(list);
      setPicked(new Set(list.filter((x) => x.id !== 'steamshader').map((x) => x.id)));
      window.setTimeout(() => { const a = document.activeElement; if (!a || a === document.body) focusFirst('.clean-row'); }, 50);
    } catch (e: any) {
      toast(t('tools.cleanupScanFail', { msg: e?.message ?? '' }), 'error');
    } finally { setBusy(false); }
  };

  const total = (targets ?? []).filter((x) => picked.has(x.id)).reduce((s, x) => s + x.bytes, 0);

  const run = async () => {
    if (!armed) { setArmed(true); window.setTimeout(() => setArmed(false), 3000); return; }
    setArmed(false);
    setBusy(true);
    try {
      const r = await rpc<{ freedBytes: number; skipped: number }>('cleanup.run', { ids: [...picked] });
      const msg = t('tools.cleanupDone', { size: fmtBytes(r?.freedBytes ?? 0) })
        + (r?.skipped ? t('tools.cleanupSkipped', { n: r.skipped }) : '');
      toast(msg, 'success');
      await scan();
    } catch (e: any) {
      toast(t('tools.cleanupFail', { msg: e?.message ?? '' }), 'error');
    } finally { setBusy(false); }
  };

  return (
    <Group title={t('tools.cleanupGroup')} note={t('tools.cleanupNote')}>
      {targets === null ? (
        <Action label={busy ? t('tools.cleanupCalculating') : t('tools.cleanupScan')} busy={busy} onClick={scan} />
      ) : targets.length === 0 ? (
        <p className="sys-empty">{t('tools.cleanupEmpty')}</p>
      ) : (
        <>
          {targets.map((item) => (
            <button
              key={item.id}
              type="button"
              role="checkbox"
              aria-checked={picked.has(item.id)}
              className="sys-row clean-row"
              onClick={() => setPicked((p) => { const n = new Set(p); if (n.has(item.id)) n.delete(item.id); else n.add(item.id); return n; })}
            >
              <span className="clean-check" aria-hidden />
              <span className="sys-row-text"><span className="sys-label">{item.label}</span>{item.note && <span className="sys-sub">{item.note}</span>}</span>
              <span className="sys-info-val">{fmtBytes(item.bytes)}</span>
            </button>
          ))}
          <div className="sys-inline-actions">
            <Btn tone={armed ? 'danger' : 'primary'} disabled={picked.size === 0} busy={busy} onClick={run}>
              {busy ? t('tools.cleanupCleaning') : armed ? t('tools.cleanupConfirm', { size: fmtBytes(total) }) : t('tools.cleanupRun', { size: fmtBytes(total) })}
            </Btn>
          </div>
        </>
      )}
    </Group>
  );
}

export function StorageGroup() {
  const { games, toast } = useApp();
  const { locale, t } = useI18n();
  const sized = games.filter((g) => g.sizeBytes > 0).sort((a, b) => b.sizeBytes - a.sizeBytes).slice(0, 8);
  const total = games.reduce((s, g) => s + (g.sizeBytes || 0), 0);
  if (sized.length === 0) return null;
  return (
    <Group title={t('tools.storageGroup', { size: fmtBytes(total) })} note={t('tools.storageNote')}>
      {sized.map((g) => (
        <div key={g.id} className="sys-row storage-row">
          <GameArt game={g} kind="header" className="storage-thumb" />
          <span className="sys-row-text">
            <span className="sys-label">{g.title}</span>
            <span className="sys-sub">{g.lastPlayedUtc ? t('tools.storageLastPlayed', { when: lastPlayed(g.lastPlayedUtc, locale) }) : t('tools.storageNever')}</span>
          </span>
          <span className="sys-info-val">{fmtBytes(g.sizeBytes)}</span>
          <Btn onClick={async () => { const r = await rpc<{ opened: boolean }>('games.uninstall', { gameId: g.id }).catch(() => null); if (!r?.opened) toast(t('tools.uninstallFail'), 'error'); }}>{t('tools.uninstall')}</Btn>
        </div>
      ))}
    </Group>
  );
}
