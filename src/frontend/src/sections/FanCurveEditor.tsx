import { useEffect, useRef, useState } from 'react';
import { useI18n } from '../i18n';
import { useApp } from '../store';
import { useT } from '../telemetry';
import { focusEl, useNavHandler } from '../nav';
import type { FanPoint } from '../types';

const T_MIN = 30, T_MAX = 100;
const x = (t: number) => ((t - T_MIN) / (T_MAX - T_MIN)) * 100;
const y = (p: number) => 100 - p;

function interpolate(pts: FanPoint[], t: number) {
  if (t <= pts[0].tempC) return pts[0].percent;
  for (let i = 1; i < pts.length; i++) {
    if (t <= pts[i].tempC) {
      const a = pts[i - 1], b = pts[i];
      return Math.round(a.percent + ((b.percent - a.percent) * (t - a.tempC)) / Math.max(1, b.tempC - a.tempC));
    }
  }
  return pts[pts.length - 1].percent;
}

export function FanCurveEditor({ curve }: { curve: FanPoint[] }) {
  const { patch, sfx } = useApp();
  const { t } = useI18n();
  const temp = useT((x) => Math.round(x.cpuTempC));
  const [pts, setPts] = useState<FanPoint[]>(curve);
  const [active, setActive] = useState<number | null>(null);
  const box = useRef<HTMLDivElement>(null);
  const timer = useRef<number | null>(null);
  const dragging = useRef<number | null>(null);
  useEffect(() => { if (dragging.current == null) setPts(curve); }, [curve]);

  const commit = (next: FanPoint[]) => {
    setPts(next);
    if (timer.current) window.clearTimeout(timer.current);
    timer.current = window.setTimeout(() => patch('perf.set', { fanCurve: next }), 450);
  };

  const move = (i: number, tempC: number, percent: number) => {
    const lo = i === 0 ? T_MIN : pts[i - 1].tempC + 2;
    const hi = i === pts.length - 1 ? T_MAX : pts[i + 1].tempC - 2;
    const pct = Math.round(Math.min(100, Math.max(0, percent)));
    const next = pts.map((p, k) =>
      k === i ? { tempC: Math.round(Math.min(hi, Math.max(lo, tempC))), percent: pct }
      : k > i ? { ...p, percent: Math.max(p.percent, pct) }
      : { ...p, percent: Math.min(p.percent, pct) });
    commit(next);
  };

  const fromPointer = (e: React.PointerEvent) => {
    const r = box.current!.getBoundingClientRect();
    const tx = T_MIN + ((e.clientX - r.left) / r.width) * (T_MAX - T_MIN);
    const py = 100 - ((e.clientY - r.top) / r.height) * 100;
    return { tx, py };
  };

  useNavHandler((k) => {
    if (active == null) return false;
    if (k === 'b') { sfx('back'); setActive(null); return true; }
    if (k === 'up' || k === 'down') {
      sfx('move');
      move(active, pts[active].tempC, pts[active].percent + (k === 'up' ? 5 : -5));
      return true;
    }
    if (k === 'left' || k === 'right') {
      const n = active + (k === 'right' ? 1 : -1);
      if (n < 0 || n >= pts.length) return false;
      const el = document.querySelector<HTMLElement>(`[data-fan-pt="${n}"]`);
      if (el) { focusEl(el); setActive(n); }
      sfx('move');
      return true;
    }
    return false;
  }, active != null);

  if (pts.length < 2) return <p className="sys-empty">{t('perf.fanCurveError')}</p>;
  const path = pts.map((p, i) => `${i ? 'L' : 'M'}${x(p.tempC)},${y(p.percent)}`).join(' ');
  const nowPct = interpolate(pts, temp);

  return (
    <div className="fan-editor">
      <div className="fan-box" ref={box}>
        <svg viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden>
          {[25, 50, 75].map((g) => <line key={g} x1="0" x2="100" y1={g} y2={g} className="fan-grid" />)}
          {[40, 50, 60, 70, 80, 90].map((v) => <line key={v} y1="0" y2="100" x1={x(v)} x2={x(v)} className="fan-grid" />)}
          <path d={`${path} L100,${y(pts[pts.length - 1].percent)} L100,100 L0,100 L0,${y(pts[0].percent)} Z`} className="fan-area" />
          <path d={`M0,${y(pts[0].percent)} L${x(pts[0].tempC)},${y(pts[0].percent)} ${path.slice(1).replace(/^[^L]*/, '')} L100,${y(pts[pts.length - 1].percent)}`} className="fan-line" />
          {temp > 0 && <line x1={x(temp)} x2={x(temp)} y1="0" y2="100" className="fan-now" />}
        </svg>
        {pts.map((p, i) => (
          <button
            key={i}
            type="button"
            className="fan-pt"
            data-fan-pt={i}
            role="slider"
            aria-label={t('perf.fanPtAria', { temp: p.tempC, pct: p.percent })}
            aria-valuenow={p.percent}
            aria-pressed={active === i}
            style={{ left: `${x(p.tempC)}%`, top: `${y(p.percent)}%` }}
            onClick={() => { sfx('confirm'); setActive((a) => (a === i ? null : i)); }}
            onBlur={() => setActive((a) => (a === i ? null : a))}
            onPointerDown={(e) => { dragging.current = i; (e.target as HTMLElement).setPointerCapture(e.pointerId); }}
            onPointerMove={(e) => { if (dragging.current !== i) return; const { tx, py } = fromPointer(e); move(i, tx, py); }}
            onPointerUp={() => { dragging.current = null; }}
            onPointerCancel={() => { dragging.current = null; }}
            onLostPointerCapture={() => { dragging.current = null; }}
          >
            <span className="fan-pt-tip">{p.tempC}° · {p.percent}%</span>
          </button>
        ))}
        {temp > 0 && <span className="fan-now-label" style={{ left: `${x(temp)}%` }}>{t('perf.fanNow', { temp, pct: nowPct })}</span>}
      </div>
      <div className="fan-axis"><span>30°C</span><span>65°C</span><span>100°C</span></div>
      <p className="sys-note">{t('perf.fanNote')}</p>
    </div>
  );
}
