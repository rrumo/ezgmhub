import { useEffect, useMemo, useState } from 'react';
import { rpc } from '../bridge';
import { useI18n } from '../i18n';
import type { BatterySample } from '../types';

const HOURS = 12;

export function BatteryGraph() {
  const { t } = useI18n();
  const [data, setData] = useState<BatterySample[]>([]);
  useEffect(() => {
    let live = true;
    const load = () => rpc<BatterySample[]>('battery.history', { hours: HOURS }).then((d) => live && setData(d ?? [])).catch(() => {});
    load();
    const id = window.setInterval(load, 60_000);
    return () => { live = false; window.clearInterval(id); };
  }, []);

  const view = useMemo(() => {
    const now = Date.now() / 1000;
    const from = now - HOURS * 3600;
    const pts = data.filter((d) => d.t >= from);
    const X = (ts: number) => ((ts - from) / (now - from)) * 100;
    const line = pts.map((p, i) => `${i ? 'L' : 'M'}${X(p.t).toFixed(2)},${(100 - p.pct).toFixed(1)}`).join(' ');
    const charging: { x: number; w: number }[] = [];
    let start: number | null = null;
    pts.forEach((p, i) => {
      if (p.ac && start == null) start = p.t;
      if ((!p.ac || i === pts.length - 1) && start != null) {
        charging.push({ x: X(start), w: Math.max(0.5, X(p.t) - X(start)) });
        start = null;
      }
    });
    const lastHour = pts.filter((p) => !p.ac && p.t >= now - 3600 && p.w > 0);
    const avgW = lastHour.length ? lastHour.reduce((s, p) => s + p.w, 0) / lastHour.length : 0;
    return { line, charging, avgW, count: pts.length };
  }, [data]);

  if (view.count < 2) {
    return <p className="sys-empty">{t('perf.batteryGraphEmpty')}</p>;
  }

  return (
    <div className="batt-graph">
      <div className="batt-box">
        <svg viewBox="0 0 100 100" preserveAspectRatio="none" role="img" aria-label={t('perf.batteryGraphAria')}>
          {[25, 50, 75].map((g) => <line key={g} x1="0" x2="100" y1={g} y2={g} className="batt-grid" />)}
          {view.charging.map((c, i) => <rect key={i} x={c.x} y="0" width={c.w} height="100" className="batt-ac" />)}
          <path d={view.line} className="batt-line" />
        </svg>
        <span className="batt-y batt-y-top">100%</span>
        <span className="batt-y batt-y-mid">50%</span>
      </div>
      <div className="batt-axis"><span>{t('perf.hoursAgo12')}</span><span>{t('perf.hoursAgo6')}</span><span>{t('perf.now')}</span></div>
      <p className="sys-note">
        {view.avgW > 0 ? t('perf.avgDrain', { w: view.avgW.toFixed(1) }) : t('perf.mostlyCharging')}
        {t('perf.shadedCharging')}
      </p>
    </div>
  );
}
