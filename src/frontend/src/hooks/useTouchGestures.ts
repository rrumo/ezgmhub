import { useEffect, useRef, useState } from 'react';
import { tGlobal, type I18nKey } from '../i18n';
import type { TouchGesturesConfig } from '../types';

export type GestureEdge = 'right' | 'left' | 'top' | 'bottom' | 'multi';

export interface GestureFeedback {
  edge: GestureEdge;
  progress: number; // 0..1
  label: string;
}

const ACTION_KEYS: Record<string, I18nKey> = {
  toggle_sidebar: 'gesture.toggle_sidebar',
  toggle_main: 'gesture.toggle_main',
  back_or_spotlight: 'gesture.back_or_spotlight',
  open_spotlight: 'gesture.open_spotlight',
  touchpad_toggle: 'gesture.touchpad_toggle',
  osk_toggle: 'gesture.osk_toggle',
  take_screenshot: 'gesture.take_screenshot',
  toggle_record: 'gesture.toggle_record',
  save_replay: 'gesture.save_replay',
  toggle_mouse_mode: 'gesture.toggle_mouse_mode',
  task_manager: 'gesture.task_manager',
  show_desktop: 'gesture.show_desktop',
  switch_tab: 'gesture.switch_tab',
};

function labelForAction(act: string): string {
  if (act === 'none') return '';
  const key = ACTION_KEYS[act];
  return key ? tGlobal(key) : act;
}

export function useTouchGestures({
  config,
  disabled,
  onExecuteAction,
  onSwitchTab,
}: {
  config: TouchGesturesConfig;
  disabled: boolean;
  onExecuteAction: (action: string) => void;
  onSwitchTab: (dir: -1 | 1) => void;
}) {
  const [feedback, setFeedback] = useState<GestureFeedback | null>(null);
  const configRef = useRef(config);
  const disabledRef = useRef(disabled);
  const onActionRef = useRef(onExecuteAction);
  const onSwitchRef = useRef(onSwitchTab);
  configRef.current = config;
  disabledRef.current = disabled;
  onActionRef.current = onExecuteAction;
  onSwitchRef.current = onSwitchTab;

  useEffect(() => {
    let activeEdge: GestureEdge | null = null;
    let activeTouchId: number | null = null;
    let startX = 0;
    let startY = 0;
    let fired = false;
    let hasFeedback = false;

    let multiStartTime = 0;
    let multiCount = 0;
    let multiStartX = 0;
    let multiStartY = 0;
    let multiMoved = false;

    const clearFeedback = () => {
      if (hasFeedback) {
        hasFeedback = false;
        setFeedback(null);
      }
    };

    const resolveEdgeAction = (edge: GestureEdge): string => {
      const cfg = configRef.current;
      switch (edge) {
        case 'right': return cfg.rightEdgeAction;
        case 'left': return cfg.leftEdgeAction;
        case 'top': return cfg.topEdgeAction;
        case 'bottom': return cfg.bottomEdgeAction;
        default: return 'none';
      }
    };

    const detectEdge = (x: number, y: number): GestureEdge | null => {
      const cfg = configRef.current;
      const edgeMargin = Math.max(20, cfg.edgeZoneWidthPx + 14);
      const w = window.innerWidth;
      const h = window.innerHeight;
      if (x >= w - edgeMargin && cfg.rightEdgeAction !== 'none') return 'right';
      if (x <= edgeMargin && cfg.leftEdgeAction !== 'none') return 'left';
      if (y <= Math.max(28, edgeMargin) && cfg.topEdgeAction !== 'none') return 'top';
      if (y >= h - Math.max(28, edgeMargin) && cfg.bottomEdgeAction !== 'none') return 'bottom';
      return null;
    };

    const startSingle = (x: number, y: number, target: EventTarget | null, touchId: number | null) => {
      const cfg = configRef.current;
      if (!cfg.enabled || disabledRef.current) return;
      if ((target as HTMLElement | null)?.closest('input[type="range"], select, [data-no-gesture="true"]')) return;
      const edge = detectEdge(x, y);
      if (!edge) return;
      activeEdge = edge;
      activeTouchId = touchId;
      startX = x;
      startY = y;
      fired = false;
    };

    const moveSingle = (x: number, y: number) => {
      if (!activeEdge || fired) return;
      const cfg = configRef.current;
      const threshold = Math.max(32, cfg.swipeThresholdPx);
      const dx = x - startX;
      const dy = y - startY;

      let inward = 0;
      let ortho = 0;
      if (activeEdge === 'right') { inward = -dx; ortho = Math.abs(dy); }
      else if (activeEdge === 'left') { inward = dx; ortho = Math.abs(dy); }
      else if (activeEdge === 'top') { inward = dy; ortho = Math.abs(dx); }
      else if (activeEdge === 'bottom') { inward = -dy; ortho = Math.abs(dx); }

      if (inward <= 8 || ortho > inward * 1.15) {
        if (ortho > 28 && inward < 14) {
          activeEdge = null;
          activeTouchId = null;
          clearFeedback();
        }
        return;
      }

      const progress = Math.min(1, inward / threshold);
      const act = resolveEdgeAction(activeEdge);
      hasFeedback = true;
      setFeedback({
        edge: activeEdge,
        progress,
        label: labelForAction(act),
      });

      if (inward >= threshold) {
        fired = true;
        activeEdge = null;
        activeTouchId = null;
        clearFeedback();
        onActionRef.current(act);
      }
    };

    const endSingle = () => {
      activeEdge = null;
      activeTouchId = null;
      clearFeedback();
    };

    const onPointerDown = (e: PointerEvent) => {
      if (!e.isPrimary || e.pointerType === 'mouse' || e.pointerType === 'touch') return;
      startSingle(e.clientX, e.clientY, e.target, null);
    };
    const onPointerMove = (e: PointerEvent) => {
      if (!e.isPrimary || e.pointerType === 'mouse' || e.pointerType === 'touch') return;
      moveSingle(e.clientX, e.clientY);
    };
    const onPointerUp = (e: PointerEvent) => {
      if (!e.isPrimary || e.pointerType === 'mouse' || e.pointerType === 'touch') return;
      endSingle();
    };
    const onPointerCancel = (e: PointerEvent) => {
      if (!e.isPrimary || e.pointerType === 'mouse' || e.pointerType === 'touch') return;
      endSingle();
    };

    const onTouchStart = (e: TouchEvent) => {
      const cfg = configRef.current;
      if (!cfg.enabled || disabledRef.current) return;

      if (e.touches.length === 1) {
        const t = e.touches[0];
        startSingle(t.clientX, t.clientY, e.target, t.identifier);
        return;
      }

      if (e.touches.length >= 2) {
        activeEdge = null;
        activeTouchId = null;
        clearFeedback();
        multiCount = e.touches.length;
        multiStartTime = performance.now();
        multiMoved = false;
        let sx = 0;
        let sy = 0;
        for (let i = 0; i < e.touches.length; i++) {
          sx += e.touches[i].clientX;
          sy += e.touches[i].clientY;
        }
        multiStartX = sx / e.touches.length;
        multiStartY = sy / e.touches.length;
      }
    };

    const onTouchMove = (e: TouchEvent) => {
      const cfg = configRef.current;
      if (!cfg.enabled || disabledRef.current) return;

      if (e.touches.length === 1 && activeEdge && activeTouchId !== null) {
        for (let i = 0; i < e.touches.length; i++) {
          if (e.touches[i].identifier === activeTouchId) {
            moveSingle(e.touches[i].clientX, e.touches[i].clientY);
            break;
          }
        }
        return;
      }

      if (e.touches.length !== 2 || multiCount !== 2 || cfg.twoFingerHorizontalAction === 'none') return;
      const mx = (e.touches[0].clientX + e.touches[1].clientX) / 2;
      const my = (e.touches[0].clientY + e.touches[1].clientY) / 2;
      const dx = mx - multiStartX;
      const dy = my - multiStartY;
      if (Math.hypot(dx, dy) > 18) multiMoved = true;

      if (Math.abs(dx) >= 68 && Math.abs(dx) > Math.abs(dy) * 1.45) {
        multiCount = 0;
        clearFeedback();
        onSwitchRef.current(dx < 0 ? 1 : -1);
      } else if (Math.abs(dx) > 22 && Math.abs(dx) > Math.abs(dy)) {
        hasFeedback = true;
        setFeedback({
          edge: 'multi',
          progress: Math.min(1, Math.abs(dx) / 68),
          label: dx < 0 ? tGlobal('gesture.nextMenu') : tGlobal('gesture.prevMenu'),
        });
      }
    };

    const onTouchEnd = (e: TouchEvent) => {
      if (e.touches.length === 0) {
        const cfg = configRef.current;
        const elapsed = performance.now() - multiStartTime;
        if (cfg.enabled && !disabledRef.current && multiCount >= 3 && !multiMoved && elapsed < 380 && cfg.threeFingerTapAction !== 'none') {
          onActionRef.current(cfg.threeFingerTapAction);
        }
        multiCount = 0;
        endSingle();
      }
    };

    const onTouchCancel = () => {
      multiCount = 0;
      endSingle();
    };

    window.addEventListener('pointerdown', onPointerDown, { passive: true });
    window.addEventListener('pointermove', onPointerMove, { passive: true });
    window.addEventListener('pointerup', onPointerUp, { passive: true });
    window.addEventListener('pointercancel', onPointerCancel, { passive: true });
    window.addEventListener('touchstart', onTouchStart, { passive: true });
    window.addEventListener('touchmove', onTouchMove, { passive: true });
    window.addEventListener('touchend', onTouchEnd, { passive: true });
    window.addEventListener('touchcancel', onTouchCancel, { passive: true });

    return () => {
      window.removeEventListener('pointerdown', onPointerDown);
      window.removeEventListener('pointermove', onPointerMove);
      window.removeEventListener('pointerup', onPointerUp);
      window.removeEventListener('pointercancel', onPointerCancel);
      window.removeEventListener('touchstart', onTouchStart);
      window.removeEventListener('touchmove', onTouchMove);
      window.removeEventListener('touchend', onTouchEnd);
      window.removeEventListener('touchcancel', onTouchCancel);
    };
  }, []);

  return feedback;
}
