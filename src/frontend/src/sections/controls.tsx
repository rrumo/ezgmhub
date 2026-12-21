import { useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { useI18n } from '../i18n';
import { useApp } from '../store';

export function Group({ title, note, children }: { title?: string; note?: ReactNode; children: ReactNode }) {
  return (
    <section className="sys-group">
      {title && <h3 className="sys-group-title">{title}</h3>}
      <div className="sys-group-body">{children}</div>
      {note && <p className="sys-note">{note}</p>}
    </section>
  );
}

function RowText({ label, sub, id }: { label: ReactNode; sub?: ReactNode; id?: string }) {
  return (
    <span className="sys-row-text">
      <span className="sys-label" id={id}>{label}</span>
      {sub && <span className="sys-sub">{sub}</span>}
    </span>
  );
}

export function Toggle({ label, sub, checked, onChange, disabled }: {
  label: ReactNode; sub?: ReactNode; checked: boolean; onChange: (v: boolean) => void; disabled?: boolean;
}) {
  const { sfx } = useApp();
  const { t } = useI18n();
  return (
    <button
      type="button"
      role="switch"
      aria-checked={checked}
      disabled={disabled}
      className="sys-row sys-row-toggle"
      onClick={() => { sfx('confirm'); onChange(!checked); }}
    >
      <RowText label={label} sub={sub} />
      <span className="sys-toggle" data-on={checked}>
        <span className="sys-knob" />
        <span className="sys-toggle-text">{checked ? t('common.on') : t('common.off')}</span>
      </span>
    </button>
  );
}

export function Choice<T extends string | number>({ label, sub, value, options, onChange, wrap }: {
  label: ReactNode; sub?: ReactNode; value: T; options: { v: T; l: string }[]; onChange: (v: T) => void; wrap?: boolean;
}) {
  const { sfx } = useApp();
  const id = useId();
  return (
    <div className="sys-row sys-row-choice" data-wrap={wrap ? 'true' : undefined}>
      <RowText label={label} sub={sub} id={id} />
      <div className="sys-choice" role="radiogroup" aria-labelledby={id}>
        {options.map((o) => (
          <button
            key={String(o.v)}
            type="button"
            role="radio"
            aria-checked={o.v === value}
            className="sys-opt"
            onClick={() => { sfx('confirm'); onChange(o.v); }}
          >
            {o.l}
          </button>
        ))}
      </div>
    </div>
  );
}

export function Cycle<T extends string | number>({ label, sub, value, options, onChange }: {
  label: ReactNode; sub?: ReactNode; value: T; options: { v: T; l: string }[]; onChange: (v: T) => void;
}) {
  const { sfx } = useApp();
  const { t } = useI18n();
  const idx = Math.max(0, options.findIndex((o) => o.v === value));
  const go = (d: number) => {
    sfx('move');
    onChange(options[(idx + d + options.length) % options.length].v);
  };
  return (
    <div className="sys-row sys-row-cycle">
      <RowText label={label} sub={sub} />
      <div className="sys-cycle">
        <button type="button" aria-label={t('common.prev')} className="sys-cycle-arrow" onClick={() => go(-1)}>‹</button>
        <button type="button" className="sys-cycle-val" onClick={() => go(1)}>{options[idx]?.l ?? String(value)}</button>
        <button type="button" aria-label={t('common.next')} className="sys-cycle-arrow" onClick={() => go(1)}>›</button>
      </div>
    </div>
  );
}

export function Slider({ label, sub, value, min, max, step = 1, unit = '', onCommit, format }: {
  label: ReactNode; sub?: ReactNode; value: number; min: number; max: number; step?: number; unit?: string;
  onCommit: (v: number) => void; format?: (v: number) => string;
}) {
  const [local, setLocal] = useState(value);
  const timer = useRef<number | null>(null);
  const id = useId();
  useEffect(() => setLocal(value), [value]);
  const commit = (v: number) => {
    if (timer.current) window.clearTimeout(timer.current);
    timer.current = window.setTimeout(() => onCommit(v), 220);
  };
  const pct = max > min ? Math.max(0, Math.min(100, ((local - min) / (max - min)) * 100)) : 0;
  const display = format ? format(local) : `${local}${unit}`;
  return (
    <div className="sys-row sys-row-slider">
      <RowText label={label} sub={sub} id={id} />
      <div className="sys-slider">
        <input
          type="range"
          aria-valuetext={display}
          className="sys-range"
          aria-labelledby={id}
          min={min}
          max={max}
          step={step}
          value={local}
          style={{ ['--pct' as any]: `${pct}%` }}
          onChange={(e) => {
            const v = Number(e.target.value);
            setLocal(v);
            commit(v);
          }}
        />
        <span className="sys-val">{display}</span>
      </div>
    </div>
  );
}

export function Action({ label, sub, onClick, tone, busy, children, disabled }: {
  label: ReactNode; sub?: ReactNode; onClick: () => void; tone?: 'primary' | 'danger'; busy?: boolean; children?: ReactNode; disabled?: boolean;
}) {
  const { sfx } = useApp();
  return (
    <button
      type="button"
      className="sys-row sys-row-action"
      data-tone={tone}
      data-busy={busy ? 'true' : undefined}
      disabled={disabled}
      aria-disabled={busy || undefined}
      onClick={() => { if (busy) return; sfx('confirm'); onClick(); }}
    >
      <RowText label={label} sub={sub} />
      <span className="sys-action-tail">{children ?? '›'}</span>
    </button>
  );
}

export function Info({ label, value, tone, sub }: { label: ReactNode; value: ReactNode; tone?: 'ok' | 'warn' | 'bad'; sub?: ReactNode }) {
  return (
    <div className="sys-row sys-row-info" data-tone={tone}>
      <RowText label={label} sub={sub} />
      <span className="sys-info-val">{value}</span>
    </div>
  );
}

export function TextField({ label, sub, value, placeholder, onCommit, secret }: {
  label: ReactNode; sub?: ReactNode; value: string; placeholder?: string; onCommit: (v: string) => void; secret?: boolean;
}) {
  const [local, setLocal] = useState(value);
  useEffect(() => setLocal(value), [value]);
  const commit = () => { if (local !== value) onCommit(local.trim()); };
  return (
    <label className="sys-row sys-row-input">
      <RowText label={label} sub={sub} />
      <input
        type={secret ? 'password' : 'text'}
        value={local}
        placeholder={placeholder}
        spellCheck={false}
        onChange={(e) => setLocal(e.target.value)}
        onBlur={commit}
        onKeyDown={(e) => { if (e.key === 'Enter' && !e.nativeEvent.isComposing) (e.target as HTMLInputElement).blur(); }}
      />
    </label>
  );
}

export function Btn({ children, onClick, tone, disabled, busy, title }: {
  children: ReactNode; onClick: () => void; tone?: 'primary' | 'danger'; disabled?: boolean; busy?: boolean; title?: string;
}) {
  const { sfx } = useApp();
  return (
    <button
      type="button"
      className="sys-btn"
      data-tone={tone}
      disabled={disabled}
      aria-disabled={busy || undefined}
      title={title}
      onClick={() => { if (busy) return; sfx('confirm'); onClick(); }}
    >
      {children}
    </button>
  );
}

export function Meter({ label, value, max, unit, tone, display }: { label: string; value: number; max: number; unit: string; tone?: 'ok' | 'warn' | 'bad'; display?: string }) {
  const pct = Math.max(0, Math.min(100, (value / max) * 100));
  return (
    <div className="sys-meter" data-tone={tone}>
      <span className="sys-meter-label">{label}</span>
      <span className="sys-meter-val">{display ?? `${value}${unit}`}</span>
      <span className="sys-meter-bar"><span style={{ width: `${pct}%` }} /></span>
    </div>
  );
}
