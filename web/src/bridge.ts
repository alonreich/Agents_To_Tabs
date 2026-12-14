// Typed request/response channel to the host. The renderer holds no authority: the host rechecks everything.

export interface Res<T = any> {
  ok: boolean;
  error?: string | null;
  message?: string | null;
  data?: T;
  resultId?: string | null;
}

type Listener = (msg: any) => void;
const webview: any = (window as any).chrome?.webview;
const pending = new Map<number, (r: Res) => void>();
const listeners = new Map<string, Set<Listener>>();
let nextId = 1;

if (webview) {
  webview.addEventListener("message", (e: MessageEvent) => {
    const m: any = e.data;
    if (!m || typeof m !== "object") return;
    if (m.t === "res") {
      const p = pending.get(m.id);
      if (p) {
        pending.delete(m.id);
        p(m as Res);
      }
      return;
    }
    listeners.get(m.t)?.forEach((fn) => {
      try { fn(m); } catch (err) { console.error(err); }
    });
  });
}

export function call<T = any>(name: string, args: Record<string, unknown> = {}): Promise<Res<T>> {
  if (!webview) return Promise.resolve({ ok: false, error: "Host unavailable" });
  const id = nextId++;
  return new Promise((resolve) => {
    pending.set(id, resolve);
    webview.postMessage({ id, name, args });
  });
}

/** Fire-and-forget; no response expected. */
export function send(name: string, args: Record<string, unknown> = {}) {
  webview?.postMessage({ id: 0, name, args });
}

export function on(type: string, fn: Listener): () => void {
  if (!listeners.has(type)) listeners.set(type, new Set());
  listeners.get(type)!.add(fn);
  return () => listeners.get(type)?.delete(fn);
}

export const hasHost = !!webview;
