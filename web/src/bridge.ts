let lastHostTheme = "";
export function applyWindowTheme(S: any) {
  const theme = S?.settings?.theme ?? "system";
  const dark = theme === "dark" || theme === "contrast" || (theme === "system" && matchMedia("(prefers-color-scheme: dark)").matches);
  const applied = theme === "contrast" ? "contrast" : dark ? "dark" : "light";
  document.documentElement.dataset.theme = applied;
  document.documentElement.classList.toggle("amber-workspace", !!S?.settings?.amberWorkspace);
  if (applied !== lastHostTheme) { lastHostTheme = applied; send("theme", { theme: applied }); }
  document.documentElement.classList.toggle("reduced-motion", !!S?.settings?.reducedMotion);
}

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

let viewResolver: ((missionId: string) => string | undefined) | null = null;
export function setViewResolver(fn: (missionId: string) => string | undefined) { viewResolver = fn; }

export function call<T = any>(name: string, args: Record<string, unknown> = {}): Promise<Res<T>> {
  if (!webview) return Promise.resolve({ ok: false, error: "Host unavailable" });
  if (args.viewId === undefined && typeof args.missionId === "string" && viewResolver) {
    const v = viewResolver(args.missionId);
    if (v) args = { ...args, viewId: v };
  }
  const id = nextId++;
  return new Promise((resolve) => {
    pending.set(id, resolve);
    webview.postMessage({ id, name, args });
  });
}

export function send(name: string, args: Record<string, unknown> = {}) {
  webview?.postMessage({ id: 0, name, args });
}

export function on(type: string, fn: Listener): () => void {
  if (!listeners.has(type)) listeners.set(type, new Set());
  listeners.get(type)!.add(fn);
  return () => listeners.get(type)?.delete(fn);
}

export const hasHost = !!webview;
