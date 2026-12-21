import { useEffect, useRef, useState, type CSSProperties } from 'react';
import { Zap, BatteryLow } from 'lucide-react';
import { useI18n } from '../i18n';
import { useT } from '../telemetry';
import { useApp } from '../store';

type Pulse = { kind: 'charge' | 'low'; pct: number; key: number } | null;

export function PowerPulse() {
  const { sfx, capabilities } = useApp();
  const { t } = useI18n();
  const tel = useT((x) => ({ ac: x.isPluggedIn, p: x.batteryPercent, ts: !!x.timestampUtc }));
  const prev = useRef<{ ac: boolean; p: number } | null>(null);
  const [pulse, setPulse] = useState<Pulse>(null);

  useEffect(() => {
    if (!capabilities.hasBattery || !tel.ts) return;
    const last = prev.current;
    prev.current = { ac: tel.ac, p: tel.p };
    if (!last) return;
    if (tel.ac && !last.ac) { setPulse({ kind: 'charge', pct: tel.p, key: Date.now() }); sfx('confirm'); }
    else if (!tel.ac && tel.p <= 15 && last.p > 15) setPulse({ kind: 'low', pct: tel.p, key: Date.now() });
  }, [capabilities.hasBattery, tel.ac, tel.p, tel.ts, sfx]);

  useEffect(() => {
    if (!pulse) return;
    const id = window.setTimeout(() => setPulse(null), 2600);
    return () => window.clearTimeout(id);
  }, [pulse?.key]);

  if (!pulse) return null;
  return (
    <div className="power-pulse" data-kind={pulse.kind} key={pulse.key} aria-live="polite">
      <i className="power-pulse-edge" aria-hidden />
      <span className="power-pulse-chip">
        {pulse.kind === 'charge' ? <Zap aria-hidden /> : <BatteryLow aria-hidden />}
        {pulse.kind === 'charge' ? t('ambient.charging', { pct: pulse.pct }) : t('ambient.lowBattery', { pct: pulse.pct })}
      </span>
    </div>
  );
}

export function TintGlow({ hidden }: { hidden: boolean }) {
  const { selectedGame: g, config } = useApp();
  const enabled = config.theme.dynamicAccentEnabled ?? false;
  const [layers, setLayers] = useState<{ a: string | null; b: string | null; top: 'a' | 'b' }>({ a: null, b: null, top: 'a' });
  useEffect(() => {
    if (!enabled || !g) return;
    let live = true;
    import('../utils/colorExtract')
      .then((m) => m.extractAccentFromImage(g.coverUrl || g.headerUrl || g.heroUrl || g.iconUrl, g.title))
      .then((c) => {
        if (!live || !c) return;
        setLayers((p) => {
          const shown = p.top === 'a' ? p.a : p.b;
          if (shown === c) return p;
          return p.top === 'a' ? { ...p, b: c, top: 'b' } : { ...p, a: c, top: 'a' };
        });
      })
      .catch(() => {});
    return () => { live = false; };
  }, [g?.id, g?.coverUrl, g?.headerUrl, g?.heroUrl, g?.iconUrl, enabled]);
  if (!enabled) return null;
  return (
    <div className="tint-glow" data-hidden={hidden || undefined} aria-hidden>
      <i data-on={layers.top === 'a' || undefined} style={layers.a ? ({ '--g': layers.a } as CSSProperties) : undefined} />
      <i data-on={layers.top === 'b' || undefined} style={layers.b ? ({ '--g': layers.b } as CSSProperties) : undefined} />
    </div>
  );
}
