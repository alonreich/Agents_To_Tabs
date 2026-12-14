import { Terminal, type ILink } from "@xterm/xterm";
import { FitAddon } from "@xterm/addon-fit";
import { call, send } from "./bridge";
import { debounce, uid } from "./dom";

const dec = (b64: string) => Uint8Array.from(atob(b64), (c) => c.charCodeAt(0));
const FILE_RE = /(?:[A-Za-z]:[\\/]|\.{0,2}[\\/])?(?:[\w.-]+[\\/])*[\w.-]+\.[A-Za-z0-9]{1,8}(?::\d+){0,2}/g;

/** Softened palettes: no pure white/black, muted brights, so long sessions are easy on the eyes. */
export const TERM_THEMES = {
  dark: {
    background: "#172033", foreground: "#c9d3df", cursor: "#7dd3fc", cursorAccent: "#172033", selectionBackground: "#60a5fa4d",
    black: "#1e293b", red: "#e57373", green: "#7cc49a", yellow: "#d9b86c", blue: "#6fa8dc", magenta: "#b39ddb", cyan: "#6cc0c9", white: "#c9d3df",
    brightBlack: "#64748b", brightRed: "#ef9a9a", brightGreen: "#9bd4b0", brightYellow: "#e6cc8f", brightBlue: "#93c0ea", brightMagenta: "#c9b8e6", brightCyan: "#93d3da", brightWhite: "#dfe6ee",
  },
  light: {
    background: "#f7f9fc", foreground: "#273449", cursor: "#2563eb", cursorAccent: "#f7f9fc", selectionBackground: "#2563eb33",
    black: "#273449", red: "#b42318", green: "#2f7a4c", yellow: "#8a6100", blue: "#1d5fc0", magenta: "#7a3fb0", cyan: "#0e7490", white: "#5b6b80",
    brightBlack: "#5b6b80", brightRed: "#c2410c", brightGreen: "#3d8b5f", brightYellow: "#a16207", brightBlue: "#2563eb", brightMagenta: "#8b5cf6", brightCyan: "#0e7490", brightWhite: "#334155",
  },
  contrast: { background: "#000000", foreground: "#ffffff", cursor: "#ffd400", selectionBackground: "#ffd40066" },
};
export type TermThemeName = keyof typeof TERM_THEMES;
let currentTheme: TermThemeName = "dark";
const allViews = new Set<TerminalView>();

/** Applies the app theme to every terminal. Light keeps Claude Code readable by enforcing a minimum contrast. */
export function setTerminalTheme(name: TermThemeName) {
  if (name === currentTheme) return;
  currentTheme = name;
  for (const v of allViews) v.applyTheme();
}

/** One xterm instance per tab view. Mirrors show output but never send input or resize. */
export class TerminalView {
  readonly el: HTMLDivElement;
  readonly term: Terminal;
  private fit = new FitAddon();
  private runId: string | null = null;
  private seq = 0;
  private attached = false;
  private ro: ResizeObserver;
  viewId: string;
  leaseGen = 0;
  isController = true;
  missionId: string;
  onFileLink?: (text: string) => void;

  constructor(viewId: string, missionId: string, fontSize = 13) {
    this.viewId = viewId;
    this.missionId = missionId;
    this.el = document.createElement("div");
    this.el.className = "term";
    this.term = new Terminal({
      fontFamily: "'Cascadia Mono', 'Cascadia Code', Consolas, monospace",
      fontSize,
      scrollback: 20000,
      allowProposedApi: true,
      cursorBlink: true,
      macOptionIsMeta: false,
      theme: TERM_THEMES[currentTheme],
      minimumContrastRatio: currentTheme === "light" ? 4.5 : 1,
      fontWeight: "normal",
      fontWeightBold: "600",
    });
    allViews.add(this);
    this.term.loadAddon(this.fit);
    this.term.onData((data) => {
      if (!this.isController || !this.runId) return;
      send("input", { viewId: this.viewId, leaseGen: this.leaseGen, opId: uid(), data });
    });
    this.term.attachCustomKeyEventHandler((e) => {
      // Ctrl+C copies when there is a selection; Ctrl+V pastes through the terminal's own paste path.
      if (e.type === "keydown" && e.ctrlKey && e.key.toLowerCase() === "c" && this.term.hasSelection()) {
        call("clipboard.write", { text: this.term.getSelection() });
        this.term.clearSelection();
        return false;
      }
      // Leave app-level shortcuts to the workspace.
      if (e.ctrlKey && (e.key === "Tab" || e.key.toLowerCase() === "t" || e.key.toLowerCase() === "w" || e.key.toLowerCase() === "k")) return false;
      if (e.ctrlKey && /^[1-9]$/.test(e.key)) return false;
      return true;
    });
    this.term.registerLinkProvider({
      provideLinks: (y, cb) => {
        const line = this.term.buffer.active.getLine(y - 1)?.translateToString(true) ?? "";
        const links: ILink[] = [];
        for (const m of line.matchAll(FILE_RE)) {
          if (m.index === undefined || /^\d+(\.\d+)+$/.test(m[0])) continue;
          const text = m[0];
          links.push({
            text,
            range: { start: { x: m.index + 1, y }, end: { x: m.index + text.length, y } },
            decorations: { underline: true, pointerCursor: true },
            activate: (ev) => { if (ev.ctrlKey || ev.detail >= 1) this.onFileLink?.(text); },
          });
        }
        cb(links);
      },
    });
    const sendResize = debounce(() => {
      if (!this.isController || !this.runId) return;
      send("resize", { viewId: this.viewId, leaseGen: this.leaseGen, cols: this.term.cols, rows: this.term.rows });
    }, 120);
    this.ro = new ResizeObserver(() => {
      if (!this.attached || this.el.clientWidth < 20 || this.el.clientHeight < 20) return;
      try { this.fit.fit(); } catch { /* hidden */ }
      sendResize();
    });
    this.ro.observe(this.el);
  }

  mount(parent: HTMLElement) {
    if (this.el.parentElement !== parent) parent.appendChild(this.el);
    if (!this.attached) {
      this.term.open(this.el);
      this.attached = true;
    }
    requestAnimationFrame(() => { try { this.fit.fit(); } catch { /* ignore */ } });
  }

  focus() { this.term.focus(); }

  /** Binds to a run; replays the retained buffer once, then appends only newer output. */
  async bind(runId: string | null) {
    if (runId === this.runId) return;
    this.runId = runId;
    this.seq = 0;
    if (!runId) return;
    const r = await call<any>("snapshot", { runId });
    if (r.ok && r.data && this.runId === runId) {
      this.term.reset();
      if (r.data.truncated) this.term.write("\x1b[2m[earlier output is no longer retained]\x1b[0m\r\n");
      this.term.write(dec(r.data.data));
      this.seq = r.data.seq;
    }
  }

  output(runId: string, seq: number, data: string) {
    if (runId !== this.runId || seq <= this.seq) return;
    this.seq = seq;
    this.term.write(dec(data));
  }

  exited(runId: string, code: number | null) {
    if (runId !== this.runId) return;
    this.term.write(`\r\n\x1b[2m[process ended${code === null ? "" : ` · exit ${code}`}]\x1b[0m\r\n`);
  }

  applyTheme() {
    this.term.options.theme = TERM_THEMES[currentTheme];
    this.term.options.minimumContrastRatio = currentTheme === "light" ? 4.5 : 1;
  }

  dispose() {
    allViews.delete(this);
    this.ro.disconnect();
    this.term.dispose();
    this.el.remove();
  }
}
