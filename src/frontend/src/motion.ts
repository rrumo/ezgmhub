import { flushSync } from 'react-dom';

type VT = { finished: Promise<void>; ready: Promise<void>; skipTransition: () => void };
type DocVT = Document & { startViewTransition?: (cb: () => void) => VT };

let current: VT | null = null;

/**
 * Runs a screen change as a View Transition on the compositor.
 * Falls back to a plain update when unsupported, hidden, or reduced motion is enabled.
 */
export function viewTransition(update: () => void, kind: 'open' | 'close' | 'swap' = 'open') {
  const d = document as DocVT;
  const root = document.documentElement;
  if (!d.startViewTransition || document.hidden || root.dataset.motion === 'reduce') { update(); return; }
  current?.skipTransition();
  root.dataset.vt = kind;
  let t: VT;
  try {
    t = d.startViewTransition(() => flushSync(update));
  } catch {
    delete root.dataset.vt;
    update();
    return;
  }
  current = t;
  t.ready.catch(() => {});
  const done = () => { if (current === t) { current = null; delete root.dataset.vt; } };
  t.finished.then(done, done);
}
