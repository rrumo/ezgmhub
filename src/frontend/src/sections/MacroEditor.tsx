import { useEffect, useRef, useState } from 'react';
import { Plus, Trash2, Play, X } from 'lucide-react';
import { rpc } from '../bridge';
import { useI18n } from '../i18n';
import { useApp } from '../store';
import type { MacroDef, MacroStep } from '../types';
import { Btn, Group } from './controls';

const newId = () => Math.random().toString(36).slice(2, 10);

function comboFrom(e: React.KeyboardEvent): string | null {
  const k = e.key;
  if (['Control', 'Shift', 'Alt', 'Meta'].includes(k)) return null;
  const parts: string[] = [];
  if (e.ctrlKey) parts.push('Ctrl');
  if (e.shiftKey) parts.push('Shift');
  if (e.altKey) parts.push('Alt');
  if (e.metaKey) parts.push('Win');
  const map: Record<string, string> = { ' ': 'Space', ArrowUp: 'Up', ArrowDown: 'Down', ArrowLeft: 'Left', ArrowRight: 'Right', Escape: 'Esc' };
  parts.push(map[k] ?? (k.length === 1 ? k.toUpperCase() : k));
  return parts.join('+');
}

function StepRow({ step, onChange, onRemove }: { step: MacroStep; onChange: (s: MacroStep) => void; onRemove: () => void }) {
  const { t } = useI18n();
  const [delay, setDelay] = useState(String(step.delayMs));
  const editing = useRef(false);
  useEffect(() => { if (!editing.current) setDelay(String(step.delayMs)); }, [step.delayMs]);
  return (
    <div className="macro-step">
      <input
        className="macro-keys"
        value={step.keys}
        placeholder={t('macro.pressKey')}
        aria-label={t('macro.keyComboAria')}
        readOnly
        onKeyDown={(e) => {
          if (e.key === 'Tab') return;
          e.preventDefault();
          e.stopPropagation();
          if (e.key === 'Backspace' && !e.ctrlKey && !e.altKey) { onChange({ ...step, keys: '' }); return; }
          const c = comboFrom(e);
          if (c) onChange({ ...step, keys: c });
        }}
      />
      <label className="macro-delay">
        <span>{t('macro.waitLabel')}</span>
        <input
          type="number"
          min={0}
          max={5000}
          step={50}
          value={delay}
          aria-label={t('macro.waitAria')}
          onFocus={() => { editing.current = true; }}
          onBlur={() => { editing.current = false; setDelay(String(step.delayMs)); }}
          onChange={(e) => { setDelay(e.target.value); onChange({ ...step, delayMs: Math.max(0, Math.min(5000, Number(e.target.value) || 0)) }); }}
        />
        <span>ms</span>
      </label>
      <button type="button" className="macro-icon-btn" aria-label={t('macro.removeStepAria')} onClick={onRemove}><X /></button>
    </div>
  );
}

export function MacroEditor() {
  const { config, setConfig, toast } = useApp();
  const { t } = useI18n();
  const [open, setOpen] = useState<string | null>(null);
  const macros = config.macros ?? [];

  const seq = useRef(0);
  const save = async (next: MacroDef[]) => {
    const before = config;
    const mine = ++seq.current;
    setConfig({ ...config, macros: next });
    try {
      const saved = await rpc<any>('macros.set', { macros: next });
      const cfg = saved?.config ?? saved;
      if (mine === seq.current && cfg?.theme) setConfig(cfg);
    } catch (e: any) {
      if (mine !== seq.current) return;
      setConfig(before);
      toast(t('app.saveFailed', { msg: e?.message ?? '' }), 'error');
    }
  };
  const runMacro = (m: MacroDef) => {
    if (!m.steps.some((s) => s.keys)) { toast(t('macro.emptyErr'), 'error'); return; }
    rpc('macros.run', { id: m.id }).catch((e: any) => toast(t('macro.runFail', { msg: e?.message ?? '' }), 'error'));
  };
  const update = (id: string, fn: (m: MacroDef) => MacroDef) => save(macros.map((m) => (m.id === id ? fn(m) : m)));

  return (
    <Group title={t('macro.group')} note={t('macro.note')}>
      {macros.map((m) => (
        <div key={m.id} className="macro" data-open={open === m.id}>
          <div className="sys-row macro-head">
            <input
              key={m.name}
              className="macro-name"
              defaultValue={m.name}
              aria-label={t('macro.nameAria')}
              onBlur={(e) => e.target.value.trim() && e.target.value !== m.name && update(m.id, (x) => ({ ...x, name: e.target.value.trim() }))}
              onKeyDown={(e) => { if (e.key === 'Enter') (e.target as HTMLInputElement).blur(); }}
            />
            <span className="sys-sub">{m.steps.filter((s) => s.keys).map((s) => s.keys).join(' → ') || t('macro.noSteps')}</span>
            <Btn onClick={() => runMacro(m)} title={t('macro.runNow')}><Play /></Btn>
            <Btn onClick={() => setOpen(open === m.id ? null : m.id)}>{open === m.id ? t('common.close') : t('common.edit')}</Btn>
          </div>
          {open === m.id && (
            <div className="macro-body">
              {m.steps.map((s, i) => (
                <StepRow
                  key={i}
                  step={s}
                  onChange={(ns) => update(m.id, (x) => ({ ...x, steps: x.steps.map((y, k) => (k === i ? ns : y)) }))}
                  onRemove={() => update(m.id, (x) => ({ ...x, steps: x.steps.filter((_, k) => k !== i) }))}
                />
              ))}
              <div className="sys-inline-actions">
                <Btn onClick={() => update(m.id, (x) => ({ ...x, steps: [...x.steps, { keys: '', delayMs: 60 }] }))}><Plus /> {t('macro.addStep')}</Btn>
                <Btn tone="danger" onClick={() => { setOpen(null); save(macros.filter((x) => x.id !== m.id)); }}><Trash2 /> {t('macro.delete')}</Btn>
              </div>
            </div>
          )}
        </div>
      ))}
      <div className="sys-inline-actions">
        <Btn tone="primary" onClick={() => {
          const m: MacroDef = { id: newId(), name: t('macro.defaultName', { n: macros.length + 1 }), steps: [{ keys: '', delayMs: 60 }] };
          save([...macros, m]);
          setOpen(m.id);
        }}><Plus /> {t('macro.new')}</Btn>
      </div>
    </Group>
  );
}
