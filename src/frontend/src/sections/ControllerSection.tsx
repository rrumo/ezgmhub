import { useEffect } from 'react';
import { rpc } from '../bridge';
import { useI18n, type I18nKey } from '../i18n';
import { useApp } from '../store';
import { useT } from '../telemetry';
import { MacroEditor } from './MacroEditor';
import { Action, Btn, Choice, Cycle, Group, Slider, Toggle } from './controls';

const ACTION_KEYS: { v: string; k: I18nKey }[] = [
  { v: 'toggle_sidebar', k: 'ctrl.act.toggle_sidebar' },
  { v: 'toggle_main', k: 'ctrl.act.toggle_main' },
  { v: 'take_screenshot', k: 'ctrl.act.take_screenshot' },
  { v: 'toggle_record', k: 'ctrl.act.toggle_record' },
  { v: 'save_replay', k: 'ctrl.act.save_replay' },
  { v: 'osk_toggle', k: 'ctrl.act.osk_toggle' },
  { v: 'touchpad_toggle', k: 'ctrl.act.touchpad_toggle' },
  { v: 'open_spotlight', k: 'ctrl.act.open_spotlight' },
  { v: 'toggle_mouse_mode', k: 'ctrl.act.toggle_mouse_mode' },
  { v: 'task_manager', k: 'ctrl.act.task_manager' },
  { v: 'show_desktop', k: 'ctrl.act.show_desktop' },
  { v: 'back_or_spotlight', k: 'ctrl.act.back_or_spotlight' },
  { v: 'none', k: 'ctrl.act.none' },
];

const BUTTON_KEYS: { key: string; k: I18nKey }[] = [
  { key: 'AYA', k: 'ctrl.btn.AYA' },
  { key: 'AYA_HOLD', k: 'ctrl.btn.AYA_HOLD' },
  { key: 'SMALL', k: 'ctrl.btn.SMALL' },
  { key: 'SMALL_HOLD', k: 'ctrl.btn.SMALL_HOLD' },
  { key: 'LC', k: 'ctrl.btn.LC' },
  { key: 'LC_HOLD', k: 'ctrl.btn.LC_HOLD' },
  { key: 'RC', k: 'ctrl.btn.RC' },
  { key: 'RC_HOLD', k: 'ctrl.btn.RC_HOLD' },
  { key: 'EQUALS', k: 'ctrl.btn.EQUALS' },
  { key: 'EQUALS_HOLD', k: 'ctrl.btn.EQUALS_HOLD' },
];

const COLORS = ['#FFFFFF', '#D4D4D4', '#4FD1FF', '#7B61FF', '#FF4D6D', '#FF9F1C', '#FFE14D', '#3DDC84'];

export function ControllerSection() {
  const { config, capabilities, patch, command, toast, boot } = useApp();
  const { t } = useI18n();
  const tel = useT((x) => ({ mouseModeActive: x.mouseModeActive, simulationMode: x.simulationMode, rgbWriteOk: x.rgbWriteOk, isElevated: x.isElevated }));

  // Enable live controller telemetry only while this section is open (zero idle overhead).
  useEffect(() => {
    rpc('controller.setLiveMonitor', { enabled: true }).catch(() => {});
    return () => {
      rpc('controller.setLiveMonitor', { enabled: false }).catch(() => {});
    };
  }, []);

  const actions = ACTION_KEYS.map((a) => ({ v: a.v, l: t(a.k) }));
  const actionOptions = [
    ...actions.slice(0, -1),
    ...(config.macros ?? []).map((m) => ({ v: `macro:${m.id}`, l: t('ctrl.act.macroPrefix', { name: m.name }) })),
    actions[actions.length - 1],
  ];

  const c = config.controller;
  const tg = config.touchGestures;

  const setMap = (key: string, v: string) => patch('controller.set', { buttonMappings: { ...c.buttonMappings, [key]: v } });

  return (
    <div className="sys-section" data-section="controller">
      <Group title={t('ctrl.screenInput')}>
        <Action label={t('ctrl.osk')} sub={t('ctrl.oskSub')} onClick={() => command('osk_toggle')} />
        <Action label={t('ctrl.touchpad')} sub={t('ctrl.touchpadSub')} onClick={() => command('touchpad_toggle')} />
        <Toggle
          label={t('ctrl.autoMouse')}
          sub={t('ctrl.autoMouseSub')}
          checked={c.autoMouseMode}
          onChange={(v) => patch('controller.set', { autoMouseMode: v })}
        />
        <Action
          label={t('ctrl.mouseMode')}
          sub={tel.mouseModeActive ? t('ctrl.mouseOnSub') : t('common.off')}
          onClick={async () => {
            try {
              const r = await rpc<{ mouseMode: boolean }>('controller.toggleMouse');
              toast(r?.mouseMode ? t('ctrl.mouseOnToast') : t('ctrl.mouseOffToast'));
            } catch (e: any) { toast(t('ctrl.mouseFail', { msg: e?.message ?? '' }), 'error'); }
          }}
        >
          {tel.mouseModeActive ? t('ctrl.turnOff') : t('ctrl.turnOn')}
        </Action>
        <Slider label={t('ctrl.cursorSpeed')} value={Math.round(c.mouseSensitivity * 10)} min={3} max={30} format={(v) => `${(v / 10).toFixed(1)}×`} onCommit={(v) => patch('controller.set', { mouseSensitivity: v / 10 })} />
      </Group>

      {capabilities.supportsRgb && (
        <Group
          title={t('ctrl.rgbGroup')}
          note={tel.simulationMode ? t('ctrl.rgbSimNote') : tel.rgbWriteOk === false ? t('ctrl.rgbFailNote') : undefined}
        >
          <Choice
            label={t('ctrl.rgbEffect')}
            value={c.rgbMode}
            options={[
              { v: 'solid', l: t('ctrl.rgbSolid') },
              { v: 'breathe', l: t('ctrl.rgbBreathe') },
              { v: 'rainbow', l: t('ctrl.rgbRainbow') },
              { v: 'off', l: t('common.off') },
            ]}
            onChange={(v) => patch('controller.set', { rgbMode: v })}
          />
          {c.rgbMode !== 'off' && c.rgbMode !== 'rainbow' && (
            <div className="sys-row sys-row-swatches">
              <span className="sys-row-text"><span className="sys-label">{t('ctrl.rgbColor')}</span></span>
              <div className="sys-swatches" role="radiogroup" aria-label={t('ctrl.rgbColorAria')}>
                {COLORS.map((hex) => (
                  <button
                    key={hex}
                    type="button"
                    role="radio"
                    aria-checked={(c.rgbColorHex ?? '').toUpperCase() === hex}
                    aria-label={hex}
                    className="sys-swatch"
                    style={{ background: hex }}
                    onClick={() => patch('controller.set', { rgbColorHex: hex })}
                  />
                ))}
                <label className="sys-swatch sys-swatch-custom" title={t('ctrl.rgbCustomTitle')}>
                  <input
                    type="color"
                    aria-label={t('ctrl.rgbCustomAria')}
                    value={/^#[0-9a-f]{6}$/i.test(c.rgbColorHex ?? '') ? c.rgbColorHex.toLowerCase() : '#ffffff'}
                    onChange={(e) => patch('controller.set', { rgbColorHex: e.target.value.toUpperCase() })}
                  />
                </label>
              </div>
            </div>
          )}
          {c.rgbMode !== 'off' && (
            <Slider label={t('ctrl.rgbBrightness')} value={c.rgbBrightness} min={5} max={100} unit="%" onCommit={(v) => patch('controller.set', { rgbBrightness: v })} />
          )}
        </Group>
      )}

      {capabilities.supportsHardwareButtons && (
        <Group title={t('ctrl.hwButtons')}>
          {BUTTON_KEYS.map((b) => (
            <Cycle
              key={b.key}
              label={t(b.k)}
              value={actionOptions.some((o) => o.v === c.buttonMappings?.[b.key]) ? c.buttonMappings[b.key] : 'none'}
              options={actionOptions}
              onChange={(v) => setMap(b.key, v)}
            />
          ))}
        </Group>
      )}

      <MacroEditor />

      <Group title={t('ctrl.stickVib')}>
        <Slider label={t('ctrl.leftDeadzone')} value={Math.round(c.leftDeadzone * 100)} min={0} max={30} unit="%" onCommit={(v) => patch('controller.set', { leftDeadzone: v / 100 })} />
        <Slider label={t('ctrl.rightDeadzone')} value={Math.round(c.rightDeadzone * 100)} min={0} max={30} unit="%" onCommit={(v) => patch('controller.set', { rightDeadzone: v / 100 })} />
        <Slider label={t('ctrl.vibStrength')} value={c.vibrationStrength} min={0} max={100} unit="%" onCommit={(v) => patch('controller.set', { vibrationStrength: v })} />
        <div className="sys-inline-actions">
          <Btn onClick={() => rpc('controller.testVibration', { strength: c.vibrationStrength }).catch(() => toast(t('ctrl.vibFail'), 'error'))}>{t('ctrl.vibTest')}</Btn>
        </div>
        <Toggle label={t('ctrl.swapAbxy')} sub={t('ctrl.swapAbxySub')} checked={c.swapAbxy} onChange={(v) => patch('controller.set', { swapAbxy: v })} />
      </Group>

      <Group title={t('ctrl.gesturesGroup')} note={t('ctrl.gesturesNote')}>
        <Toggle label={t('ctrl.gesturesEnabled')} checked={tg.enabled} onChange={(v) => patch('config.setTouchGestures', { enabled: v })} />
        {tg.enabled && (
          <>
            <Toggle
              label={t('ctrl.gesturesGlobal')}
              sub={t('ctrl.gesturesGlobalSub')}
              checked={tg.globalEdgeZonesEnabled}
              onChange={(v) => patch('config.setTouchGestures', { globalEdgeZonesEnabled: v })}
            />
            <Toggle
              label={t('ctrl.gesturesSuppress')}
              sub={tel.isElevated
                ? `${t('ctrl.gesturesSuppressSub')}${boot.edgeSwipeSuppressed ? t('ctrl.gesturesApplied') : ''}`
                : t('ctrl.needAdminShort')}
              checked={tg.suppressWindowsEdgeSwipe}
              onChange={(v) => patch('config.setTouchGestures', { suppressWindowsEdgeSwipe: v })}
            />
            <Slider label={t('ctrl.edgeWidth')} value={tg.edgeZoneWidthPx} min={12} max={48} unit="px" onCommit={(v) => patch('config.setTouchGestures', { edgeZoneWidthPx: v })} />
            <Slider label={t('ctrl.swipeDist')} value={tg.swipeThresholdPx} min={28} max={120} unit="px" onCommit={(v) => patch('config.setTouchGestures', { swipeThresholdPx: v })} />
            <Cycle label={t('ctrl.edgeRight')} value={tg.rightEdgeAction} options={actions} onChange={(v) => patch('config.setTouchGestures', { rightEdgeAction: v })} />
            <Cycle label={t('ctrl.edgeLeft')} value={tg.leftEdgeAction} options={actions} onChange={(v) => patch('config.setTouchGestures', { leftEdgeAction: v })} />
            <Cycle label={t('ctrl.edgeLeftGame')} value={tg.leftEdgeInGameAction} options={actions} onChange={(v) => patch('config.setTouchGestures', { leftEdgeInGameAction: v })} />
            <Cycle label={t('ctrl.edgeTop')} value={tg.topEdgeAction} options={actions} onChange={(v) => patch('config.setTouchGestures', { topEdgeAction: v })} />
            <Cycle label={t('ctrl.edgeBottom')} value={tg.bottomEdgeAction} options={actions} onChange={(v) => patch('config.setTouchGestures', { bottomEdgeAction: v })} />
            <Cycle label={t('ctrl.threeFingerTap')} value={tg.threeFingerTapAction} options={actions} onChange={(v) => patch('config.setTouchGestures', { threeFingerTapAction: v })} />
          </>
        )}
      </Group>
    </div>
  );
}
