import { useEffect, useRef } from 'react';
import { onHostEvent } from './bridge';

// Shared gamepad / keyboard navigation.
//  - D-pad / arrows move focus spatially among focusable elements inside the active root.
//  - A / Enter clicks. B / Escape runs the top-most registered back handler.
//  - LB/RB, X, Y and Start are routed to the top-most handler that claims them.

type Handler = (key: string) => boolean;

/** True after a gamepad / keyboard press, false after a touch or mouse press. Auto-focus only helps the former. */
export let padMode = false;
window.addEventListener('pointerdown', () => {
  padMode = false;
  document.querySelectorAll('[data-pad-focus="true"]').forEach((p) => p.removeAttribute('data-pad-focus'));
  document.querySelectorAll('[data-glide="on"]').forEach((p) => p.removeAttribute('data-glide'));
}, { capture: true, passive: true });
const stack: { id: number; fn: Handler }[] = [];
let nextId = 0;

/** Registers a handler for nav keys while mounted. Later registrations win. Return true to consume. */
export function useNavHandler(fn: Handler, active = true) {
  const ref = useRef(fn);
  ref.current = fn;
  useEffect(() => {
    if (!active) return;
    const id = ++nextId;
    stack.push({ id, fn: (k) => ref.current(k) });
    return () => {
      const i = stack.findIndex((h) => h.id === id);
      if (i >= 0) stack.splice(i, 1);
    };
  }, [active]);
}

const FOCUSABLE = 'button:not(:disabled), [role="slider"], input:not(:disabled), select:not(:disabled), [tabindex="0"]';

function activeRoot(): ParentNode {
  const roots = Array.from(document.querySelectorAll<HTMLElement>('[data-nav-root]'));
  return roots.length ? roots[roots.length - 1] : document;
}

/** True when the element is inside the top-most nav root (not behind an open dialog). */
export function inActiveRoot(el: Element): boolean {
  const root = activeRoot();
  return root === document || (root as HTMLElement).contains(el);
}

function visibleFocusables(root: ParentNode): HTMLElement[] {
  return Array.from(root.querySelectorAll<HTMLElement>(FOCUSABLE)).filter((el) => {
    if (el.closest('[data-nav-skip]')) return false;
    const r = el.getBoundingClientRect();
    return r.width > 0 && r.height > 0 && getComputedStyle(el).visibility !== 'hidden';
  });
}

function reveal(el: HTMLElement) {
  const smooth = document.documentElement.dataset.motion !== 'reduce';
  const r = el.getBoundingClientRect();
  for (let a = el.parentElement; a && a !== document.documentElement; a = a.parentElement) {
    const cs = getComputedStyle(a);
    const sy = /(auto|scroll)/.test(cs.overflowY) && a.scrollHeight > a.clientHeight + 1;
    const sx = /(auto|scroll)/.test(cs.overflowX) && a.scrollWidth > a.clientWidth + 1;
    if (!sx && !sy) continue;
    const ar = a.getBoundingClientRect();
    const m = 24;
    let dy = 0, dx = 0;
    if (sy) { if (r.top < ar.top + m) dy = r.top - ar.top - m; else if (r.bottom > ar.bottom - m) dy = r.bottom - ar.bottom + m; }
    if (sx) { if (r.left < ar.left + m) dx = r.left - ar.left - m; else if (r.right > ar.right - m) dx = r.right - ar.right + m; }
    if (dx || dy) a.scrollBy({ left: dx, top: dy, behavior: smooth ? 'smooth' : 'auto' });
    break;
  }
}

export function focusEl(el: HTMLElement) {
  document.querySelectorAll('[data-pad-focus="true"]').forEach((p) => p.removeAttribute('data-pad-focus'));
  el.setAttribute('data-pad-focus', 'true');
  el.focus({ preventScroll: true });
  reveal(el);
  glideTo(el);
  if (moveDir) springIn(el, moveDir);
}

let moveDir: 'up' | 'down' | 'left' | 'right' | null = null;
const TILE_ZONES = '[data-nav-zone="row"], [data-nav-zone="grid"]';
const still = () => document.documentElement.dataset.motion === 'reduce';

function springIn(el: HTMLElement, dir: 'up' | 'down' | 'left' | 'right') {
  if (!el.animate || still() || !el.closest(TILE_ZONES)) return;
  const d = 6;
  const x = dir === 'right' ? -d : dir === 'left' ? d : 0;
  const y = dir === 'down' ? -d : dir === 'up' ? d : 0;
  el.animate([
    { transform: `translate(${x}px, ${y}px) scale(.96)` },
    { transform: 'translate(0, 0) scale(1.025)', offset: 0.5 },
    { transform: 'none' },
  ], { duration: 300, easing: 'cubic-bezier(.2,.8,.2,1)', composite: 'add' });
}

function pressIn(el: HTMLElement) {
  if (!el.animate || still()) return;
  const deep = el.closest(TILE_ZONES) ? 0.93 : 0.975;
  el.animate([
    { transform: 'none' },
    { transform: `scale(${deep})`, offset: 0.3 },
    { transform: 'none' },
  ], { duration: 200, easing: 'cubic-bezier(.3,.7,.3,1)', composite: 'add' });
}

const GLIDE_ROWS = 'button.sys-row, .qs-row, .qs-tile';
let glided: { el: HTMLElement; sc: HTMLElement } | null = null;
let glideRO: ResizeObserver | null = null;

function placeGlide(el: HTMLElement, sc: HTMLElement, g: HTMLElement, first: boolean) {
  const r = el.getBoundingClientRect();
  const c = sc.getBoundingClientRect();
  const x = r.left - c.left + sc.scrollLeft;
  const y = r.top - c.top + sc.scrollTop;
  if (first) g.style.transition = 'none';
  g.style.width = `${r.width}px`;
  g.style.height = `${r.height}px`;
  g.style.transform = `translate3d(${x}px, ${y}px, 0)`;
  g.style.borderRadius = getComputedStyle(el).borderRadius;
  if (first) { void g.offsetWidth; g.style.transition = ''; }
}

function unglide() {
  glided = null;
  glideRO?.disconnect();
}

function reglide() {
  const s = glided;
  if (!s) return;
  if (!s.el.isConnected || document.activeElement !== s.el) {
    if (!s.el.isConnected) s.sc.removeAttribute('data-glide');
    unglide();
    return;
  }
  const g = s.sc.querySelector<HTMLElement>(':scope > .focus-glide');
  if (g && s.sc.getAttribute('data-glide') === 'on') placeGlide(s.el, s.sc, g, false);
}

function glideTo(el: HTMLElement) {
  const sc = el.closest<HTMLElement>('.sec-scroll, .qs-scroll');
  document.querySelectorAll<HTMLElement>('[data-glide="on"]').forEach((x) => { if (x !== sc) x.removeAttribute('data-glide'); });
  if (!sc) { unglide(); return; }
  const g = sc.querySelector<HTMLElement>(':scope > .focus-glide');
  if (!g) { unglide(); return; }
  if (!el.matches(GLIDE_ROWS)) { sc.removeAttribute('data-glide'); unglide(); return; }
  placeGlide(el, sc, g, sc.getAttribute('data-glide') !== 'on');
  sc.setAttribute('data-glide', 'on');
  if (glided?.el === el && glided.sc === sc) return;
  glided = { el, sc };
  if (typeof ResizeObserver === 'undefined') return;
  glideRO ??= new ResizeObserver(() => reglide());
  glideRO.disconnect();
  glideRO.observe(el);
  glideRO.observe(sc);
  for (const ch of Array.from(sc.children)) if (ch !== g) glideRO.observe(ch);
}

document.addEventListener('focusin', (e) => {
  if (padMode && e.target instanceof HTMLElement) glideTo(e.target);
});

document.addEventListener('scroll', (e) => {
  const s = glided;
  if (s && e.target instanceof Element && e.target !== s.sc && s.sc.contains(e.target) && e.target.contains(s.el)) reglide();
}, { capture: true, passive: true });

export type FocusMark = { el: HTMLElement; sel: string; label: string; idx: number; count: number };
const labelOf = (el: HTMLElement) => el.getAttribute('aria-label') ?? el.textContent ?? '';
const classSel = (el: HTMLElement) =>
  typeof el.className === 'string' && el.className.trim() ? el.className.trim().split(/\s+/).map((c) => `.${CSS.escape(c)}`).join('') : '';

export function markFocus(): FocusMark | null {
  const a = document.activeElement;
  if (!(a instanceof HTMLElement) || a === document.body) return null;
  const sel = classSel(a);
  const all = sel ? Array.from(document.querySelectorAll<HTMLElement>(sel)) : [];
  return { el: a, sel, label: labelOf(a), idx: all.indexOf(a), count: all.length };
}

export function findMarked(m: FocusMark): HTMLElement | null {
  if (m.el.isConnected) return m.el;
  if (!m.sel) return null;
  const all = Array.from(document.querySelectorAll<HTMLElement>(m.sel));
  return all.find((x) => labelOf(x) === m.label) ?? (m.idx >= 0 && all.length === m.count ? all[m.idx] : null);
}

export function focusFirst(selector?: string) {
  if (!padMode) return;
  const root = activeRoot();
  const el = selector ? root.querySelector<HTMLElement>(selector) : visibleFocusables(root)[0];
  if (el) focusEl(el);
}

export function focusFirstVisible(container: HTMLElement | null): boolean {
  if (!padMode || !container) return false;
  const top = container.getBoundingClientRect().top;
  const el = visibleFocusables(container).find((x) => x.getBoundingClientRect().top >= top - 2);
  if (!el) return false;
  document.querySelectorAll('[data-pad-focus="true"]').forEach((p) => p.removeAttribute('data-pad-focus'));
  el.setAttribute('data-pad-focus', 'true');
  el.focus({ preventScroll: true });
  glideTo(el);
  return true;
}

function current(): HTMLElement | null {
  const a = document.activeElement as HTMLElement | null;
  if (a && a !== document.body && a.matches(FOCUSABLE)) return a;
  return document.querySelector<HTMLElement>('[data-pad-focus="true"]');
}

function stepRange(el: HTMLInputElement, dir: number) {
  const min = Number(el.min || 0);
  const max = Number(el.max || 100);
  const step = Number(el.step || 1);
  const jump = max - min >= 50 && step === 1 ? 5 : step;
  const next = Math.max(min, Math.min(max, Number(el.value || 0) + jump * dir));
  Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')?.set?.call(el, String(next));
  el.dispatchEvent(new Event('input', { bubbles: true }));
  el.dispatchEvent(new Event('change', { bubbles: true }));
}

type Dir = 'up' | 'down' | 'left' | 'right';
const center = (r: DOMRect) => ({ x: r.left + r.width / 2, y: r.top + r.height / 2 });

function nearest(cur: HTMLElement, items: HTMLElement[], dir: Dir): HTMLElement | null {
  const c = center(cur.getBoundingClientRect());
  let best: HTMLElement | null = null;
  let bestScore = Infinity;
  for (const el of items) {
    if (el === cur) continue;
    const n = center(el.getBoundingClientRect());
    let primary = -1, cross = 0;
    if (dir === 'up' && c.y - n.y > 4) { primary = c.y - n.y; cross = Math.abs(c.x - n.x); }
    if (dir === 'down' && n.y - c.y > 4) { primary = n.y - c.y; cross = Math.abs(c.x - n.x); }
    if (dir === 'left' && c.x - n.x > 4) { primary = c.x - n.x; cross = Math.abs(c.y - n.y); }
    if (dir === 'right' && n.x - c.x > 4) { primary = n.x - c.x; cross = Math.abs(c.y - n.y); }
    if (primary <= 0) continue;
    const score = primary + cross * 2.2;
    if (score < bestScore) { bestScore = score; best = el; }
  }
  return best;
}

function zoneEntry(el: HTMLElement): HTMLElement {
  const zone = el.closest<HTMLElement>('[data-nav-zone]');
  if (!zone) return el;
  const active = zone.querySelector<HTMLElement>('[data-active="true"]');
  return active && active.matches(FOCUSABLE) ? active : el;
}

export function moveFocus(dir: Dir): boolean {
  const cur = current();
  if (cur instanceof HTMLInputElement && cur.type === 'range' && (dir === 'left' || dir === 'right')) {
    stepRange(cur, dir === 'left' ? -1 : 1);
    return true;
  }
  const items = visibleFocusables(activeRoot());
  if (!items.length) return false;
  if (!cur || !items.includes(cur)) {
    const home = items.find((el) => el.matches('[data-active="true"]') && el.closest('[data-nav-zone]'));
    focusEl(home ?? zoneEntry(items[0]));
    return true;
  }

  const zone = cur.closest<HTMLElement>('[data-nav-zone]');
  if (zone) {
    const kind = zone.dataset.navZone;
    const inZone = items.filter((el) => zone.contains(el));
    const horizontal = dir === 'left' || dir === 'right';
    if (kind === 'column') {
      if (!horizontal) {
        const next = inZone[inZone.indexOf(cur) + (dir === 'down' ? 1 : -1)];
        if (!next) return false;
        focusEl(next);
        return true;
      }
      const out = nearest(cur, items.filter((el) => !zone.contains(el)), dir);
      if (out) { focusEl(zoneEntry(out)); return true; }
      return false;
    }
    if (horizontal) {
      const i = inZone.indexOf(cur);
      const next = inZone[i + (dir === 'right' ? 1 : -1)];
      if (!next) return false;
      if (kind === 'grid') {
        const a = cur.getBoundingClientRect(), b = next.getBoundingClientRect();
        if (Math.abs(center(a).y - center(b).y) > a.height / 2) return false;
      }
      focusEl(next);
      return true;
    }
    if (kind === 'grid') {
      const within = nearest(cur, inZone, dir);
      if (within) { focusEl(within); return true; }
    }
    const outside = nearest(cur, items.filter((el) => !zone.contains(el)), dir);
    if (outside) { focusEl(zoneEntry(outside)); return true; }
    return false;
  }

  const sc = ownScroller(cur);
  if (sc && (dir === 'up' || dir === 'down')) {
    const within = nearest(cur, items.filter((el) => sc.contains(el)), dir);
    if (within) { focusEl(zoneEntry(within)); return true; }
    const sr = sc.getBoundingClientRect();
    const column = items.filter((el) => {
      if (sc.contains(el)) return false;
      const x = center(el.getBoundingClientRect()).x;
      return x >= sr.left && x <= sr.right;
    });
    const out = nearest(cur, column, dir);
    if (out) { focusEl(zoneEntry(out)); return true; }
    return false;
  }

  const best = nearest(cur, items, dir);
  if (best) {
    focusEl(zoneEntry(best));
    return true;
  }
  return false;
}

function ownScroller(el: HTMLElement): HTMLElement | null {
  for (let n = el.parentElement; n && n !== document.body; n = n.parentElement) {
    const cs = getComputedStyle(n);
    if (cs.overflowX === 'auto' || cs.overflowX === 'scroll') continue;
    if ((cs.overflowY === 'auto' || cs.overflowY === 'scroll') && n.scrollHeight > n.clientHeight + 2) return n;
  }
  return null;
}

const LEAN: [string, number, number][] = [['.hub-bg-grid', 10, 6]];
let nudgeTimer = 0;
function nudge(dir: Dir) {
  const x = dir === 'left' ? 1 : dir === 'right' ? -1 : 0;
  const y = dir === 'up' ? 1 : dir === 'down' ? -1 : 0;
  const lean = (on: boolean) => {
    for (const [sel, fx, fy] of LEAN) {
      document.querySelectorAll<HTMLElement>(sel).forEach((el) => { el.style.translate = on ? `${x * fx}px ${y * fy}px` : ''; });
    }
  };
  lean(true);
  window.clearTimeout(nudgeTimer);
  nudgeTimer = window.setTimeout(() => lean(false), 380);
}

function scrollParent(el: HTMLElement | null): HTMLElement | null {
  let n = el?.parentElement ?? null;
  while (n) {
    const s = getComputedStyle(n);
    if (/(auto|scroll)/.test(s.overflowY) && n.scrollHeight > n.clientHeight + 2) return n;
    n = n.parentElement;
  }
  return document.querySelector<HTMLElement>('[data-scroll-main]');
}

function bump(el: HTMLElement | null, dir: Dir) {
  if (!el) return;
  el.removeAttribute('data-bump');
  void el.offsetWidth;
  el.setAttribute('data-bump', dir);
  window.setTimeout(() => { if (el.getAttribute('data-bump') === dir) el.removeAttribute('data-bump'); }, 260);
}

function wrapList(dir: 'up' | 'down'): boolean {
  const cur = current();
  if (!cur) return false;
  const sc = scrollParent(cur);
  if (!sc || !sc.contains(cur) || sc === document.documentElement) return false;
  if (!/(auto|scroll)/.test(getComputedStyle(sc).overflowY)) return false;
  const pool = visibleFocusables(activeRoot()).filter((el) => sc.contains(el) && !el.closest('[data-nav-zone="row"]'));
  if (pool.length < 3) return false;
  const target = dir === 'down' ? pool[0] : pool[pool.length - 1];
  if (target === cur) return false;
  const smooth = document.documentElement.dataset.motion !== 'reduce';
  sc.scrollTo({ top: dir === 'down' ? 0 : sc.scrollHeight, behavior: smooth ? 'smooth' : 'auto' });
  document.querySelectorAll('[data-pad-focus="true"]').forEach((p) => p.removeAttribute('data-pad-focus'));
  target.setAttribute('data-pad-focus', 'true');
  target.focus({ preventScroll: true });
  glideTo(target);
  return true;
}

let lastDir = '';
let lastDirAt = 0;

export function dispatchNav(key: string, sfx: (k?: any) => void) {
  padMode = true;
  for (let i = stack.length - 1; i >= 0; i--) {
    if (stack[i].fn(key)) return;
  }
  if (key.startsWith('scroll:')) {
    const delta = Number(key.slice(7));
    if (Number.isFinite(delta)) scrollParent(current())?.scrollBy({ top: delta });
    return;
  }
  if (key === 'up' || key === 'down' || key === 'left' || key === 'right') {
    const now = performance.now();
    const repeat = key === lastDir && now - lastDirAt < 260;
    lastDir = key;
    lastDirAt = now;
    moveDir = key;
    let moved = false;
    try { moved = moveFocus(key); } finally { moveDir = null; }
    if (moved) { sfx('move'); nudge(key); return; }
    if (key === 'up' || key === 'down') {
      const sp = scrollParent(current());
      const room = sp ? (key === 'down' ? sp.scrollHeight - sp.clientHeight - sp.scrollTop : sp.scrollTop) : 0;
      if (sp && room > 2) { sp.scrollBy({ top: key === 'up' ? -160 : 160, behavior: 'smooth' }); return; }
      if (!repeat && wrapList(key)) { sfx('move'); nudge(key); return; }
    }
    bump(current(), key);
    return;
  }
  if (key === 'a') {
    const cur = current();
    if (cur && cur.isConnected && !(cur as HTMLButtonElement).disabled && visibleFocusables(activeRoot()).includes(cur)) { pressIn(cur); cur.click(); }
    else focusFirst();
  }
}

/** Wires host gamepad events and the keyboard into dispatchNav. */
export function useGlobalNav(sfx: (k?: any) => void, enabled = true) {
  const sfxRef = useRef(sfx);
  sfxRef.current = sfx;
  useEffect(() => {
    if (!enabled) return;
    const off = onHostEvent<string>('gamepad:nav', (k) => dispatchNav(k, sfxRef.current));
    const onKey = (e: KeyboardEvent) => {
      const typing = (e.target as HTMLElement)?.matches?.('input[type="text"], input[type="search"], input:not([type]), textarea');
      const map: Record<string, string> = {
        ArrowUp: 'up', ArrowDown: 'down', ArrowLeft: 'left', ArrowRight: 'right', Escape: 'b',
      };
      let key = map[e.key];
      if (typing && key !== 'b') return;
      if (e.key === 'PageDown') key = 'rb';
      if (e.key === 'PageUp') key = 'lb';
      if (!key) return;
      const tgt = e.target as HTMLElement;
      if (tgt instanceof HTMLInputElement && tgt.type === 'range' && (key === 'left' || key === 'right')) return;
      e.preventDefault();
      dispatchNav(key, sfxRef.current);
    };
    window.addEventListener('keydown', onKey);
    return () => {
      off();
      window.removeEventListener('keydown', onKey);
    };
  }, [enabled]);
}
