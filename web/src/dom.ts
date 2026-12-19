type Child = Node | string | number | null | undefined | false | Child[];
type Attrs = Record<string, any> & { class?: string; style?: string | Record<string, string> };

export function h<K extends keyof HTMLElementTagNameMap>(tag: K, attrs: Attrs | null = null, ...children: Child[]): HTMLElementTagNameMap[K] {
  const el = document.createElement(tag);
  if (attrs) {
    for (const [k, v] of Object.entries(attrs)) {
      if (k.startsWith("aria-") && typeof v === "boolean") { el.setAttribute(k, String(v)); continue; }
      if (v === undefined || v === null || v === false) continue;
      if (k.startsWith("on") && typeof v === "function") el.addEventListener(k.slice(2).toLowerCase(), v);
      else if (k === "class") el.className = v;
      else if (k === "style" && typeof v === "object") {
        for (const [p, pv] of Object.entries(v as Record<string, string>))
          if (p.startsWith("--")) el.style.setProperty(p, pv); else (el.style as any)[p] = pv;
      }
      else if (k === "dataset") Object.assign(el.dataset, v);
      else if (k in el && typeof v !== "string") (el as any)[k] = v;
      else el.setAttribute(k, v === true ? "" : String(v));
    }
  }
  append(el, children);
  return el;
}

function append(el: Node, children: Child[]) {
  for (const c of children) {
    if (c === null || c === undefined || c === false) continue;
    if (Array.isArray(c)) append(el, c);
    else if (c instanceof Node) el.appendChild(c);
    else el.appendChild(document.createTextNode(String(c)));
  }
}

export function clear(el: Element) {
  while (el.firstChild) el.removeChild(el.firstChild);
  return el;
}

export function plural(n: number, one: string, many?: string): string {
  return `${n} ${n === 1 ? one : many ?? one + "s"}`;
}

export function relTime(iso?: string | null): string {
  if (!iso) return "";
  const t = new Date(iso).getTime();
  const d = (Date.now() - t) / 1000;
  const abs = Math.abs(d);
  const fmt = (n: number, u: string) => `${Math.round(n)} ${u}${Math.round(n) === 1 ? "" : "s"}`;
  const s = abs < 60 ? "just now" : abs < 3600 ? fmt(abs / 60, "min") : abs < 86400 ? fmt(abs / 3600, "hour") : fmt(abs / 86400, "day");
  if (s === "just now") return s;
  return d >= 0 ? `${s} ago` : `in ${s}`;
}

export function until(iso?: string | null): string {
  if (!iso) return "unknown";
  const d = (new Date(iso).getTime() - Date.now()) / 1000;
  if (d <= 0) return "now";
  const hrs = Math.floor(d / 3600);
  const mins = Math.floor((d % 3600) / 60);
  if (hrs >= 24) return `${Math.floor(hrs / 24)}d ${hrs % 24}h`;
  return hrs > 0 ? `${hrs}h ${mins}m` : `${mins}m`;
}

export function localTime(iso?: string | null): string {
  if (!iso) return "";
  return new Date(iso).toLocaleString(undefined, { weekday: "short", hour: "2-digit", minute: "2-digit" });
}

export function bytes(n?: number | null): string {
  if (n === undefined || n === null) return "—";
  const u = ["B", "KB", "MB", "GB", "TB"];
  let i = 0;
  while (n >= 1024 && i < u.length - 1) { n /= 1024; i++; }
  return `${n.toFixed(i === 0 ? 0 : 1)} ${u[i]}`;
}

export function debounce<T extends (...a: any[]) => void>(fn: T, delay: number | (() => number)): T & { flush(): void; cancel(): void } {
  let timer: number | undefined;
  let lastArgs: any[] | null = null;
  const wrapped: any = (...a: any[]) => {
    lastArgs = a;
    clearTimeout(timer);
    timer = window.setTimeout(() => { const args = lastArgs; lastArgs = null; if (args) fn(...args); }, typeof delay === "function" ? delay() : delay);
  };
  wrapped.flush = () => { clearTimeout(timer); const args = lastArgs; lastArgs = null; if (args) fn(...args); };
  wrapped.cancel = () => { clearTimeout(timer); lastArgs = null; };
  return wrapped;
}

export function uid(): string {
  return Math.random().toString(36).slice(2) + Date.now().toString(36);
}

export function put(el: Element, ...children: Child[]) { append(el, children); return el; }

export type MenuEntry = { label: string; onClick: () => void; danger?: boolean; checked?: boolean; detail?: string; key?: string; icon?: "sparkle" } | { heading: string } | "sep" | null | false | undefined;

const MENU_SPARKLE = '<svg class="ai-sparkle" viewBox="0 0 16 16" width="14" height="14" aria-hidden="true"><path d="M8 1.5l1.4 3.6L13 6.5 9.4 7.9 8 11.5 6.6 7.9 3 6.5l3.6-1.4z" fill="currentColor"/><path d="M13 10.5l.6 1.4 1.4.6-1.4.6-.6 1.4-.6-1.4-1.4-.6 1.4-.6z" fill="currentColor"/></svg>';

let openMenuEl: HTMLElement | null = null;
let openMenuAnchor: HTMLElement | null = null;
let closedByAnchor: { anchor: HTMLElement; at: number } | null = null;

export function closeMenu() { openMenuEl?.remove(); openMenuEl = null; openMenuAnchor = null; }

export function openMenu(anchor: HTMLElement, entries: MenuEntry[], at?: { x: number; y: number }) {
  if (!at && closedByAnchor?.anchor === anchor && Date.now() - closedByAnchor.at < 500) { closedByAnchor = null; return; }
  closedByAnchor = null;
  closeMenu();
  const fk = anchor.dataset.fk;
  const back = () => {
    const a = anchor.isConnected ? anchor : fk ? document.querySelector<HTMLElement>(`[data-fk="${CSS.escape(fk)}"]`) : null;
    a?.focus();
  };
  const items: HTMLButtonElement[] = [];
  const menu = h("div", { class: "ctx-menu", role: "menu" });
  for (const e of entries) {
    if (!e) continue;
    if (e === "sep") { menu.appendChild(h("div", { class: "sep", role: "separator" })); continue; }
    if ("heading" in e) { menu.appendChild(h("div", { class: "menu-note" }, e.heading)); continue; }
    const text = (e.checked ? "✓ " : e.checked === false ? " " : "") + e.label;
    const detail = e.detail ? h("span", { class: "menu-detail" }, e.detail) : null;
    const b = h("button", {
      class: "menu-btn" + (e.danger ? " danger-text" : "") + (e.key ? " has-key" : ""), role: e.checked === undefined ? "menuitem" : "menuitemradio",
      "aria-checked": e.checked === undefined ? undefined : String(e.checked), tabindex: -1,
      "aria-keyshortcuts": e.key ? e.key.replace(/Ctrl/g, "Control") : undefined,
      onclick: () => { closeMenu(); back(); e.onClick(); },
    }, ...(e.key ? [h("span", { class: "menu-main" }, text, detail), h("kbd", { class: "menu-key", "aria-hidden": "true" }, e.key)] : [text, detail])) as HTMLButtonElement;
    if (e.icon === "sparkle") { b.classList.add("has-icon"); b.insertAdjacentHTML("afterbegin", MENU_SPARKLE); }
    items.push(b);
    menu.appendChild(b);
  }
  menu.addEventListener("keydown", (ev) => {
    const i = items.indexOf(document.activeElement as HTMLButtonElement);
    if (ev.key === "ArrowDown") { items[(i + 1) % items.length]?.focus(); ev.preventDefault(); }
    else if (ev.key === "ArrowUp") { items[(i - 1 + items.length) % items.length]?.focus(); ev.preventDefault(); }
    else if (ev.key === "Home") { items[0]?.focus(); ev.preventDefault(); }
    else if (ev.key === "End") { items[items.length - 1]?.focus(); ev.preventDefault(); }
    else if (ev.key === "Escape" || ev.key === "Tab") { closeMenu(); back(); ev.preventDefault(); ev.stopPropagation(); }
  });
  document.body.appendChild(menu);
  openMenuEl = menu;
  openMenuAnchor = anchor;
  const r = anchor.getBoundingClientRect();
  const m = menu.getBoundingClientRect();
  if (at) {
    menu.style.top = `${Math.max(4, at.y + m.height > innerHeight ? at.y - m.height : at.y)}px`;
    menu.style.left = `${Math.max(4, Math.min(innerWidth - m.width - 4, at.x))}px`;
  } else {
    menu.style.top = `${r.bottom + m.height > innerHeight ? Math.max(4, r.top - m.height) : r.bottom + 2}px`;
    menu.style.left = `${Math.max(4, Math.min(innerWidth - m.width - 4, r.right - m.width))}px`;
  }
  const tracks = anchor.getAttribute("role") !== "combobox";
  if (tracks) anchor.setAttribute("aria-expanded", "true");
  items[0]?.focus();
  const off = (ev: MouseEvent) => {
    if (openMenuEl !== menu) { document.removeEventListener("mousedown", off, true); return; }
    if (menu.contains(ev.target as Node)) return;
    if (openMenuAnchor && ev.button === 0 && anchor.contains(ev.target as Node)) closedByAnchor = { anchor, at: Date.now() };
    closeMenu();
    document.removeEventListener("mousedown", off, true);
  };
  setTimeout(() => document.addEventListener("mousedown", off, true));
  new MutationObserver((_, obs) => { if (!menu.isConnected) { if (tracks) anchor.setAttribute("aria-expanded", "false"); obs.disconnect(); } }).observe(document.body, { childList: true });
}

export function autoDismiss(el: HTMLElement, ms: number, onGone?: () => void) {
  let left = ms;
  let started = Date.now();
  let timer = window.setTimeout(gone, left);
  function gone() { el.remove(); onGone?.(); }
  const pause = () => { if (timer) { clearTimeout(timer); timer = 0; left -= Date.now() - started; } };
  const resume = () => { if (!timer && !el.matches(":hover") && !el.contains(document.activeElement)) { started = Date.now(); timer = window.setTimeout(gone, Math.max(1500, left)); } };
  el.addEventListener("mouseenter", pause);
  el.addEventListener("focusin", pause);
  el.addEventListener("mouseleave", resume);
  el.addEventListener("focusout", () => setTimeout(resume));
}

export const LOUD_TOASTS = new Set(["failure", "safety", "denied", "usage", "warn"]);

export function showToast(container: HTMLElement, text: string, kind = "info") {
  if (!text.trim()) return;
  const loud = LOUD_TOASTS.has(kind);
  if (!loud) container.querySelectorAll(".toast.quiet").forEach((x) => x.remove());
  const t = h("div", { class: `toast ${kind}${loud ? "" : " quiet"}`, role: loud ? "alert" : "status" }, text);
  container.appendChild(t);
  autoDismiss(t, loud ? 9000 : 2500);
}

export function changePreview(lines: { op: string; text: string }[]) {
  const box = h("div", { class: "diff small-diff" });
  const changed = lines.filter((l) => l.op !== "Equal");
  let offset = 0;
  const more = h("button", { class: "link", onclick: () => appendPage(true) });
  function appendPage(focus: boolean) {
    const rows = changed.slice(offset, offset + 400).map((l) =>
      h("div", { class: "dl " + l.op.toLowerCase() }, h("span", { class: "sig" }, l.op === "Insert" ? "+" : "−"), h("span", { class: "code" }, l.text)));
    box.append(...rows);
    offset += rows.length;
    more.hidden = offset >= changed.length;
    more.textContent = "Show more (" + offset + " of " + changed.length + " changed lines shown)";
    if (focus && rows.length) { rows[0].tabIndex = -1; rows[0].focus(); }
  }
  appendPage(false);
  return h("div", null, box, more);
}
