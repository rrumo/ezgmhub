import { tGlobal } from './i18n';

declare global {
  interface Window {
    chrome?: {
      webview?: {
        postMessage: (msg: string) => void;
        postMessageWithAdditionalObjects?: (msg: string, objs: unknown[]) => void;
        addEventListener: (type: 'message', listener: (ev: { data: unknown }) => void) => void;
      };
    };
  }
}

type PendingCall = {
  resolve: (data: any) => void;
  reject: (err: Error) => void;
  timer: number;
};

const pending = new Map<string, PendingCall>();
// Only an idle home page is safe for the native host to discard.
export function idleHomeSelection(): string | null {
  if (pending.size || !document.querySelector('.hub-home') ||
      document.querySelector('[role="dialog"], [data-nav-root], .launch, .drop-hint, .boot')) return null;
  return document.querySelector<HTMLElement>('.hub-tile[data-active="true"]')?.dataset.gameId ?? '';
}

const listeners = new Map<string, Set<(data: any) => void>>();
let seq = 0;
let initialized = false;

/** Browser preview (vite dev or ?mock) talks to an in-memory fake host instead of WebView2. */
export const isMockHost = !window.chrome?.webview;

function ensureListener() {
  if (initialized) return;
  initialized = true;
  window.chrome?.webview?.addEventListener('message', (ev) => {
    try {
      const msg = typeof ev.data === 'string' ? JSON.parse(ev.data) : (ev.data as any);
      if (msg && msg.id && pending.has(msg.id)) {
        const p = pending.get(msg.id)!;
        pending.delete(msg.id);
        window.clearTimeout(p.timer);
        if (msg.ok) p.resolve(msg.data);
        else p.reject(new Error(msg.error || tGlobal('app.requestFailed')));
        return;
      }
      if (msg && msg.event) emit(msg.event, msg.data);
    } catch {
      // ignore malformed messages
    }
  });
}

export function emit(eventName: string, data: unknown) {
  listeners.get(eventName)?.forEach((fn) => {
    try { fn(data); } catch (e) { console.error(`[event ${eventName}]`, e); }
  });
}

const SLOW = new Set([
  'tools.install', 'games.scan', 'games.addCustom', 'update.apply', 'backup.save', 'backup.restore', 'bgm.pickCustomFile',
  'games.art.set', 'cleanup.run', 'games.pickFolder',
]);

const MEDIUM = new Set([
  'games.findDesktop', 'games.addDesktop', 'games.searchKorean', 'games.art.search', 'cleanup.scan', 'diagnostics.run',
  'diagnostics.getHealth', 'update.check', 'updates.check', 'games.achievements', 'widgets.get', 'bluetooth.connect',
  'storage.list', 'games.uninstall', 'healer.healNow',
]);

export async function rpc<T = any>(method: string, params?: any): Promise<T> {
  ensureListener();
  if (isMockHost) {
    const { mockRpc } = await import('./mock');
    return mockRpc(method, params) as Promise<T>;
  }
  const id = `req_${++seq}_${Date.now()}`;
  const timeoutMs = method === 'tools.install' || method === 'update.apply' ? 1_260_000 : SLOW.has(method) ? 600_000 : MEDIUM.has(method) ? 120_000 : 30_000;
  return new Promise<T>((resolve, reject) => {
    const timer = window.setTimeout(() => {
      if (pending.has(id)) {
        pending.delete(id);
        reject(new Error(tGlobal('app.noResponse')));
      }
    }, timeoutMs);
    pending.set(id, { resolve, reject, timer });
    try {
      window.chrome!.webview!.postMessage(JSON.stringify({ id, method, params }));
    } catch (e: any) {
      window.clearTimeout(timer);
      pending.delete(id);
      reject(new Error(e?.message || tGlobal('app.disconnected')));
    }
  });
}

export function onHostEvent<T = any>(eventName: string, handler: (data: T) => void): () => void {
  ensureListener();
  if (!listeners.has(eventName)) listeners.set(eventName, new Set());
  listeners.get(eventName)!.add(handler);
  return () => listeners.get(eventName)?.delete(handler);
}

export function windowCommand(command: string) {
  return rpc('window.command', { command }).catch(() => {});
}
