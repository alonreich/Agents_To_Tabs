import { applyWindowTheme, call, on, send, setViewResolver } from "./bridge";
import { h, clear, put, relTime, until, localTime, openMenu, MenuEntry, autoDismiss, showToast, plural } from "./dom";
import { ChatView, setChatToast } from "./chat";
import { installCopy } from "./copy";
import { PromptEditor, modal } from "./editor";
import { assistConfig, loadPhrases, setPhrases, setSpelling, spellingHost, refreshAllIssues } from "./assist";
import { providerBadge, openSignIn, signInWarning, startSession, openShip, openFinder, openSettings, openAddAccount, openHandover, openTransfer, renderOnboarding, turboWaiver, shortcutSheet, accountWho, accountMeters, usagePercent, usageLight, oldReading, openGrants, openRestoreSet, saveCheckpoint, PRIORITY_HELP, PERMISSION_MODES, confirmSessionDelete, switchHook } from "./dialogs";

let S: any = null;
let activeViewId: string | null = null;

interface Pane {
  viewId: string; missionId: string; root: HTMLElement; title: HTMLElement; holds: HTMLElement; termHost: HTMLElement;
  edHost: HTMLElement; queue: HTMLElement; cards: HTMLElement; side: HTMLElement; changes: HTMLElement; peers: HTMLElement;
  term: ChatView; editor: PromptEditor; changeScope: "session" | "project";
}
const panes = new Map<string, Pane>();

const app = document.getElementById("app")!;
const header = h("header", { class: "top" });
const tabsBar = h("div", { class: "tabs" });
const banner = h("div", { class: "banners" });
const work = h("main", { class: "work" });
const toasts = h("div", { class: "toasts", "aria-live": "polite" });
const announcer = h("div", { class: "sr-only", role: "status", "aria-live": "polite", "aria-atomic": "true" });
const alertAnnouncer = h("div", { class: "sr-only", role: "alert", "aria-atomic": "true" });
const drawer = h("aside", { class: "drawer hidden", id: "notifications-drawer", "aria-label": "Notifications" });
app.append(header, tabsBar, banner, work, drawer, toasts, announcer, alertAnnouncer);
const spoken = new Map<HTMLElement, string>();
function announce(text: string, el: HTMLElement = announcer) {
  if (spoken.get(el) === text) return;
  spoken.set(el, text);
  el.textContent = text;
}

function toast(text: string, kind = "info") {
  placeToasts();
  showToast(toasts, text, kind);
}
setChatToast(toast);

let pendingUndo: { el: HTMLElement; fn: () => void } | null = null;

export const SESSION_UNDO_MS = 60000;

function toastAction(text: string, label: string, fn: () => void, opts: { ms?: number } = {}) {
  const run = () => { if (pendingUndo?.el === el) pendingUndo = null; el.remove(); fn(); };
  const key = "Ctrl+Z";
  const el = h("div", { class: "toast success", role: "status" }, text, " ",
    h("button", { class: "link", dataset: { fk: "toast-undo" }, onclick: run, title: label === "Undo" ? `Undo (${key})` : label }, label === "Undo" ? `Undo · ${key}` : label));
  placeToasts();
  toasts.appendChild(el);
  if (label === "Undo") pendingUndo = { el, fn: run };
  autoDismiss(el, opts.ms ?? 15000, () => { if (pendingUndo?.el === el) pendingUndo = null; });
}

function sessionUndo(text: string, token: string | undefined, after?: () => void) {
  if (!token) { toast(text, "success"); return; }
  toastAction(text, "Undo", async () => {
    const r = await act("session.undoDelete", { token });
    if (r.ok) after?.();
  }, { ms: SESSION_UNDO_MS });
}

setViewResolver((missionId) => {
  const active = S?.tabs.find((x: any) => x.viewId === activeViewId);
  if (active?.missionId === missionId) return active.viewId;
  return S?.tabs.find((x: any) => x.missionId === missionId && x.role !== "Mirror")?.viewId;
});

async function completeMission(t: any) {
  const r = await call<any>("complete", { missionId: t.missionId, viewId: t.viewId });
  if (r.ok) { if (r.message) toast(r.message, "success"); return; }
  if (!r.data?.needsOverride) { toast(r.error ?? "Not completed", "failure"); return; }
  const dlg = modal("Complete while work remains?", h("div", null,
    h("p", null, r.error ?? ""),
    h("p", { class: "muted" }, "Finished turns are not the same as finished work. Complete it only if you have checked the result yourself."),
    h("div", { class: "actions" },
      h("button", { onclick: () => dlg.remove() }, "Keep it open"),
      h("button", { class: "danger", onclick: () => { dlg.remove(); act("complete", { missionId: t.missionId, viewId: t.viewId, override: true }); } }, "Complete anyway"))));
}

async function act(name: string, args: Record<string, unknown> = {}, okText?: string) {
  const r = await call<any>(name, args);
  if (!r.ok) { if (!r.data?.cancelled) toast(r.error ?? "Action failed", "failure"); }
  else if (okText || r.message) toast(okText ?? r.message!, "success");
  return r;
}

const ltr = (s: string) => "\u200E" + s + "\u200E";

const activeTab = () => S?.tabs?.find((t: any) => t.viewId === activeViewId) ?? null;

function applyTheme() { applyWindowTheme(S); }

function usageBar(label: string, pct: number | null | undefined, band: string, reset: string | null | undefined, title: string, seenAt?: string | null) {
  const v = pct ?? null;
  if (reset && Date.parse(reset) <= Date.now()) reset = null;
  const seen = seenAt ? `, reading from ${new Date(seenAt).toLocaleTimeString()}` : "";
  const spoken = `${title}: ${v === null ? "no reading yet" : `${usagePercent(v)}% used`}${seen}${reset ? `, resets ${new Date(reset).toLocaleString()}` : ""}`;
  title = spoken;
  return h("div", { class: `usage ${band}`, title, tabindex: 0, role: "meter", "aria-label": spoken, "aria-valuemin": 0, "aria-valuemax": 100, "aria-valuenow": v === null ? undefined : usagePercent(v), "aria-valuetext": spoken },
    h("span", { class: "u-label" }, label),
    h("span", { class: "u-bar" }, h("span", { class: `u-fill ${usageLight(v)}`, style: { width: `${Math.min(100, v ?? 0)}%` } })),
    h("span", { class: "u-val" }, v === null ? "—" : `${usagePercent(v)}%${oldReading(seenAt) ? " (old)" : ""}`),
    reset && h("span", { class: "u-reset", title: `Resets ${new Date(reset).toLocaleString()}` }, `resets ${label === "5h" ? until(reset) : localTime(reset)}`));
}

let switchingTo: string | null = null;

export async function switchAccount(accountId: string): Promise<any> {
  if (switchingTo) return { ok: false, error: "Already switching accounts." };
  const target = S?.accounts?.find((a: any) => a.id === accountId);
  switchingTo = accountId;
  const veil = h("div", { class: "exiting switching", role: "status", "aria-live": "polite", dataset: { fk: "switching" } }, `Switching to ${target?.alias ?? "the other account"}…`);
  document.body.append(veil);
  app.setAttribute("aria-busy", "true");
  try {
    return await call<any>("accounts.switch", { accountId });
  } finally {
    switchingTo = null;
    veil.remove();
    app.removeAttribute("aria-busy");
  }
}
switchHook.run = switchAccount;
switchHook.offer = (text, label, fn, opts) => toastAction(text, label, fn, opts);

async function switchFromMenu(accountId: string) {
  const r = await switchAccount(accountId);
  if (!r.ok && !r.data?.cancelled) toast(r.error ?? "Could not switch accounts. Try again.", "failure");
}

let accMenu: HTMLElement | null = null;

function closeAccMenu(refocus = false) {
  accMenu?.remove();
  accMenu = null;
  if (refocus) header.querySelector<HTMLElement>('[data-fk="acc-switch"]')?.focus();
}

function accMenuKeys(e: KeyboardEvent) {
  if (!accMenu) return;
  const items = [...accMenu.querySelectorAll<HTMLElement>(".acc-item, .menu-btn")];
  const i = items.indexOf(document.activeElement as HTMLElement);
  const go = (n: number) => { items[(n + items.length) % items.length]?.focus(); e.preventDefault(); };
  if (e.key === "ArrowDown") go(i + 1);
  else if (e.key === "ArrowUp") go(i - 1);
  else if (e.key === "Home") go(0);
  else if (e.key === "End") go(items.length - 1);
  else if (e.key === "Escape" || e.key === "Tab") { e.preventDefault(); e.stopPropagation(); closeAccMenu(true); }
}

function openAccMenu(anchor: HTMLElement) {
  closeAccMenu();
  const r = anchor.getBoundingClientRect();
  const item = (a: any) => h("div", {
    class: `acc-item ${a.id === S.activeAccountId ? "on" : ""}`, role: "menuitemradio", tabindex: 0, "aria-checked": a.id === S.activeAccountId,
    title: `${a.alias} — ${accountWho(a)}`,
    onclick: async () => { closeAccMenu(); if (a.id !== S.activeAccountId) await switchFromMenu(a.id); },
    onkeydown: (e: KeyboardEvent) => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); (e.currentTarget as HTMLElement).click(); } },
  },
    h("span", { class: "acc-stripe", style: { background: a.color } }),
    h("div", { class: "acc-names" },
      h("span", { class: "acc-alias" }, a.alias, providerBadge(a, S), a.id === S.activeAccountId && h("span", { class: "muted small" }, "  ✓ active"),
        a.attention > 0 && h("span", { class: "badge warn", style: { marginLeft: "6px" } }, `${a.attention} need you`)),
      h("span", { class: "acc-email" }, accountWho(a))),
    accountMeters(a));
  accMenu = h("div", { class: "acc-menu", role: "menu", onkeydown: accMenuKeys, style: { position: "fixed", "--available": `calc(100vw - ${r.left + 6}px)`, top: `${r.bottom + 6}px`, left: `${r.left}px` } },
    ...S.accounts.map(item),
    h("div", { class: "sep" }),
    h("button", { class: "menu-btn", role: "menuitem", onclick: () => { closeAccMenu(); openAddAccount(S, toast); } }, "+ Add account…"),
    h("button", { class: "menu-btn", role: "menuitem", onclick: () => { closeAccMenu(); openSettings(S, toast, "Accounts"); } }, "Manage accounts…"));
  document.body.appendChild(accMenu);
  (accMenu.querySelector(".acc-item.on") as HTMLElement | null)?.focus();
  setTimeout(() => document.addEventListener("mousedown", function off(e) {
    if (accMenu && !accMenu.contains(e.target as Node)) { closeAccMenu(); document.removeEventListener("mousedown", off); }
    else if (!accMenu) document.removeEventListener("mousedown", off);
  }));
}

function accountSwitcher() {
  const acc = S.accounts.find((a: any) => a.id === S.activeAccountId);
  const attention = S.accounts.filter((a: any) => a.id !== S.activeAccountId).reduce((n: number, a: any) => n + (a.attention ?? 0), 0);
  return h("button", {
    class: "acc-switch", "aria-haspopup": "menu", "aria-expanded": String(!!accMenu), dataset: { fk: "acc-switch" }, title: acc ? `${acc.alias} — ${accountWho(acc)}\nClick to switch account` : "Choose account",
    style: acc ? { "--acc": acc.color } : undefined,
    onclick: (e: MouseEvent) => { if (accMenu) closeAccMenu(); else openAccMenu(e.currentTarget as HTMLElement); },
  },
    h("span", { class: "acc-names" },
      h("span", { class: "acc-alias" }, acc?.alias ?? "No account"),
      acc && !simple() && h("span", { class: "acc-email" }, accountWho(acc))),
    attention > 0 && !(S.others ?? []).some((o: any) => o.attention > 0) && h("span", { class: "badge warn", title: "Other accounts need attention" }, String(attention)),
    h("span", { class: "acc-caret" }, "▾"));
}

const USAGE_SHOW_AT = 70;

function usageCalm(u: any) {
  return u.fiveHourPct != null && u.weeklyPct != null && u.fiveHourPct < USAGE_SHOW_AT && u.weeklyPct < USAGE_SHOW_AT && !oldReading(u.fiveHourAt) && !oldReading(u.weeklyAt) && !u.stale && !u.exhausted && !u.needsDecision?.length && !paceText(u);
}

function renderHeader() {
  clear(header);
  header.append(h("img", { src: "icon.png", class: "logo", alt: "" }), accountSwitcher());
  const u = S.usage;
  if (u) {
    if (u.kind === "api") {
      const c = u.cost ?? {};
      const money = (v: number | null | undefined) => v != null ? `$${Number(v).toFixed(2)}` : "not reported";
      header.append(h("div", {
        class: "usage api",
        title: `Estimates from Claude Code's status line, in ${c.currency ?? "USD"}. This tab's session: ${money(c.session)}. This project: ${money(c.project)}. This account in this app, last ${c.days ?? 7} days: ${money(c.workspace)}. Your real bill comes from the API console and may differ.`,
      }, h("span", { class: "u-label" }, "Spend (est.)"),
        h("span", { class: "u-val" }, `${money(c.session)} tab · ${money(c.workspace)} ${c.days ?? 7}d`)));
    }
    else if (usageCalm(u)) {
      const okText = `Usage is fine. 5-hour window: ${usagePercent(u.fiveHourPct ?? 0)}% used${u.fiveHourReset ? `, resets ${new Date(u.fiveHourReset).toLocaleString()}` : ""}. Week: ${usagePercent(u.weeklyPct ?? 0)}% used${u.weeklyReset ? `, resets ${new Date(u.weeklyReset).toLocaleString()}` : ""}. Bars appear from ${USAGE_SHOW_AT}%.`;
      header.append(h("span", { class: "usage-ok", tabindex: 0, role: "img", dataset: { fk: "usage-ok" }, title: okText, "aria-label": okText }, h("span", { class: "dot ok", "aria-hidden": "true" }), `Usage OK · 5h ${usagePercent(u.fiveHourPct)}% · Week ${usagePercent(u.weeklyPct)}%`));
    }
    else header.append(
      usageBar("5h", u.fiveHourPct, u.band5, u.fiveHourReset, "Five-hour session window", u.fiveHourAt),
      usageBar("Week", u.weeklyPct, u.bandW, u.weeklyReset, "Weekly allowance", u.weeklyAt));
    const pace = paceChip(u);
    if (pace) header.append(pace);
    if (u.providerBlock && (u.kind === "api" || u.providerBlock.kind !== "Authentication")) header.append(h("span", { class: "hold needs", role: "status", title: u.providerBlock.text },
      u.providerBlock.manual ? "Provider refused · paused" : `Provider asked to wait${u.providerBlock.retryAt ? ` · retry ${localTime(u.providerBlock.retryAt)}` : ""}`,
      u.providerBlock.manual && h("button", { class: "link", onclick: () => act("provider.recheck") }, " Recheck")));
    if (u.checking || u.problem) header.append(h("span", { class: "small u-updated", role: "status", title: u.problem }, u.checking ? "Checking usage…" : "Usage unavailable"));
    else if (!u.observedAt || u.stale) header.append(h("span", { class: `small u-updated ${u.stale ? "warn-text" : "muted"}`, title: u.observedAt ? `Last reading from Claude Code: ${new Date(u.observedAt).toLocaleString()}. The provider may update its counters later.` : "No reading yet" },
      u.observedAt ? `⚠ usage from ${relTime(u.observedAt)}` : "No reading yet"));
    const t = activeTab();
    if (t?.context != null && !simple()) header.append(h("span", { class: "muted small" }, `Context ${Math.round(t.context)}%`));
  }
  const needing = S.tabs.filter((x: any) => stateClass(x) === "needs");
  if (needing.length) header.append(h("button", { class: "need-chip", dataset: { fk: "need-chip" }, title: needing.map((x: any) => sessionName(x)).join("\n") + "\n\nCtrl+Space, or Win+Alt+A from any app", "aria-keyshortcuts": "Control+Space",
    onclick: () => nextNeeding() },
    `${needing.length} need${needing.length === 1 ? "s" : ""} you`));
  signalAttention(needing.length);
  header.append(h("span", { class: "grow" }));
  const others = (S.others ?? []).filter((o: any) => o.running + o.waiting + o.attention > 0);
  for (const o of others)
    header.append(h("button", { class: "other", title: `${o.alias} — ${accountWho(o)}\nActivity in another account (details stay private until you switch)`, onclick: () => void switchFromMenu(o.id) },
      h("span", { class: "acc-dot", style: { background: o.color } }), `${o.alias}: ${o.running} running${o.waiting ? ` · ${o.waiting} waiting` : ""}${o.attention ? ` · ${o.attention} need you` : ""}`,
      o.fiveHourPct != null && h("span", { class: "muted" }, `· 5h ${usagePercent(o.fiveHourPct)}%`),
      o.weeklyPct != null && h("span", { class: "muted" }, `· week ${usagePercent(o.weeklyPct)}%`)));
  const isDark = document.documentElement.dataset.theme !== "light";
  put(header,
    !simple() && h("button", { class: "icon-btn theme-toggle", dataset: { fk: "theme" }, title: isDark ? "Switch to light theme" : "Switch to dark theme", "aria-label": isDark ? "Switch to light theme" : "Switch to dark theme",
      onclick: () => { act("settings.update", { patch: { theme: isDark ? "light" : "dark" } }); } }, isDark ? "☀" : "☾"),
    (!simple() || S.tabs.length > 1) && h("button", { class: "head-btn", dataset: { fk: "overview" }, title: "Overview of all sessions (Ctrl+Shift+O)", "aria-keyshortcuts": "Control+Shift+O", onclick: () => openOverview() }, "Overview"),
    h("button", { class: "head-btn", dataset: { fk: "search" }, title: "Sessions (Ctrl+T)", "aria-label": "Sessions", onclick: () => openFinder(S, toast, focusActive, sessionUndo) }, "Sessions"),
    h("button", { class: "icon-btn bell", dataset: { fk: "bell" }, title: "Notifications", "aria-label": `Notifications, ${S.unread} unread`, "aria-expanded": String(!drawer.classList.contains("hidden")), "aria-controls": "notifications-drawer", onclick: toggleDrawer }, "🔔", S.unread > 0 && h("span", { class: "count" }, String(S.unread))),
    h("button", { class: "icon-btn", dataset: { fk: "settings" }, title: "Settings", "aria-label": "Settings", onclick: () => openSettings(S, toast) }, "⚙"));
}

function nextNeeding(): boolean {
  const needing = (S?.tabs ?? []).filter((x: any) => stateClass(x) === "needs");
  if (!needing.length) return false;
  const i = needing.findIndex((x: any) => x.viewId === activeViewId);
  const target = needing[(i + 1) % needing.length].viewId;
  void activate(target);
  requestAnimationFrame(() => requestAnimationFrame(() => { if (activeViewId === target) panes.get(target)?.term.focusAsk(); }));
  return true;
}

export function paceText(u: any, now = Date.now()): { short: string; long: string } | null {
  const pick = [["5-hour", u?.fiveHourRunsOut, u?.fiveHourReset], ["weekly", u?.weeklyRunsOut, u?.weeklyReset]]
    .map(([name, at, reset]) => ({ name, at: at ? Date.parse(at) : NaN, reset: reset ? Date.parse(reset) : NaN }))
    .filter((x) => Number.isFinite(x.at) && x.at > now - 60000).sort((a, b) => a.at - b.at)[0];
  if (!pick) return null;
  const mins = Math.max(1, Math.round((pick.at - now) / 60000));
  const left = mins < 90 ? `~${mins} min` : `~${Math.round(mins / 60)} h`;
  const short = `${pick.name === "5-hour" ? "5h" : "Week"} limit in ${left}`;
  const long = `At this pace the ${pick.name} limit runs out in ${left} (about ${localTime(new Date(pick.at).toISOString())})` +
    (Number.isFinite(pick.reset) ? `, before it resets at ${localTime(new Date(pick.reset).toISOString())}` : "") + ". Pause or finish a session to slow down.";
  return { short, long };
}

function paceChip(u: any): HTMLElement | null {
  const p = paceText(u);
  if (!p) return null;
  return h("span", { class: "pace-chip", role: "status", tabindex: 0, dataset: { fk: "pace" }, title: p.long, "aria-label": p.long }, "⏱ ", p.short);
}

let overview: { grid: HTMLElement } | null = null;
const overviewDrafts = new Map<string, string>();
const overviewSending = new Set<string>();

function openOverview() {
  if (overview || !S?.activeAccountId) return;
  const grid = h("div", { class: "overview-grid", role: "list", "aria-label": "All sessions" });
  overview = { grid };
  drawOverview();
  const keep = () => { for (const input of grid.querySelectorAll<HTMLInputElement>(".ov-reply input")) { if (input.value.trim()) overviewDrafts.set(input.dataset.view!, input.value); else overviewDrafts.delete(input.dataset.view!); } };
  modal("Overview", grid, { wide: true, dirty: () => [...grid.querySelectorAll<HTMLInputElement>(".ov-reply input")].some((x) => x.value.trim() !== ""),
    onDiscard: () => { overviewDrafts.clear(); grid.querySelectorAll<HTMLInputElement>(".ov-reply input").forEach((x) => { x.value = ""; }); },
    onClose: () => { keep(); overview = null; } }).classList.add("overview-modal");
  grid.querySelector<HTMLElement>(".ov-card")?.focus();
}

function drawOverview() {
  if (!overview) return;
  const { grid } = overview;
  const drafts = overviewDrafts;
  const focusedInput = (document.activeElement as HTMLElement | null)?.closest?.(".ov-card")?.getAttribute("data-view");
  for (const input of grid.querySelectorAll<HTMLInputElement>(".ov-reply input")) drafts.set(input.dataset.view!, input.value);
  clear(grid);
  if (!S.tabs.length) { grid.append(h("p", { class: "muted" }, "No open sessions.")); return; }
  for (const t of S.tabs) {
    const st = tabStatus(t);
    const p = panes.get(t.viewId);
    const last = t.pendingQuestion ? "Needs you: " + t.pendingQuestion : p?.term.latestReply() || "No reply yet.";
    const mirror = t.role === "Mirror";
    const input = h("input", { type: "text", placeholder: mirror ? "Live mirror: open it to take control" : "Reply or queue a message…", disabled: mirror || overviewSending.has(t.viewId), maxlength: 4000, dataset: { view: t.viewId }, "aria-label": "Message to " + sessionName(t) }) as HTMLInputElement;
    input.value = drafts.get(t.viewId) ?? "";
    const sendIt = async () => {
      const text = input.value.trim();
      if (!text || overviewSending.has(t.viewId)) return;
      overviewSending.add(t.viewId);
      input.disabled = true;
      grid.querySelectorAll<HTMLButtonElement>(`.ov-card[data-view="${CSS.escape(t.viewId)}"] .ov-send`).forEach((b) => { b.disabled = true; });
      let sent = false;
      try {
        const r = await call("submit", { viewId: t.viewId, leaseGen: t.leaseGen ?? 0, text });
        sent = r.ok;
        if (r.ok) { drafts.delete(t.viewId); toast(r.message ?? "Sent", "success"); }
        else toast(r.error ?? "Not sent", "failure");
      } finally {
        overviewSending.delete(t.viewId);
        const live = grid.querySelector<HTMLElement>(`.ov-card[data-view="${CSS.escape(t.viewId)}"]`);
        live?.querySelectorAll<HTMLInputElement | HTMLButtonElement>(".ov-reply input, .ov-send").forEach((x) => { x.disabled = mirror; if (sent && x instanceof HTMLInputElement) x.value = ""; });
        if (sent) input.value = "";
      }
    };
    input.addEventListener("keydown", (e) => { e.stopPropagation(); if (e.key === "Enter") { e.preventDefault(); void sendIt(); } });
    const card = h("div", { class: `ov-card ${st.cls}`, role: "listitem", tabindex: 0, dataset: { view: t.viewId, fk: "ov-" + t.viewId }, style: { "--proj": projColor(t.projectId) },
      "aria-label": `${sessionName(t)}, ${st.word ?? t.state ?? "Ready"}`,
      onkeydown: (e: KeyboardEvent) => { if (e.target === e.currentTarget && e.key === "Enter") { e.preventDefault(); openFromOverview(t.viewId); } } },
      h("div", { class: "ov-head" }, h("span", { class: "t-state", "aria-hidden": true }), h("strong", { class: "grow ov-title" }, sessionName(t)),
        st.word && h("span", { class: `t-word ${st.cls}` }, st.word), t.queue.length > 0 && h("span", { class: "badge", title: plural(t.queue.length, "waiting message") }, String(t.queue.length))),
      h("div", { class: "muted small ov-path", dir: "ltr" }, t.fullPath),
      h("div", { class: "ov-last", dir: "auto" }, last),
      h("div", { class: "ov-reply" }, input, h("button", { class: "ov-send", disabled: mirror || overviewSending.has(t.viewId), onclick: () => void sendIt() }, "Send"), h("button", { class: "link", onclick: () => openFromOverview(t.viewId) }, "Open")));
    grid.append(card);
  }
  if (focusedInput) grid.querySelector<HTMLInputElement>(`.ov-card[data-view="${CSS.escape(focusedInput)}"] .ov-reply input`)?.focus();
}

function openFromOverview(viewId: string) {
  [...document.querySelectorAll<HTMLElement>(".overview-modal")].forEach((d) => (d as any).close ? (d as any).close() : d.remove());
  overview = null;
  activate(viewId);
}

let lastNeeding = 0;
function signalAttention(n: number) {
  if (n > lastNeeding) send("attention", { kind: "needs" });
  else if (n === 0 && lastNeeding > 0) send("attention", { kind: "clear" });
  lastNeeding = n;
}

const TAB_WORD: Record<string, string> = { needs: "Needs you", busy: "Working", held: "Paused", done: "Done" };

function stateClass(t: any) {
  if (t.pendingQuestion || t.runState === "AwaitingInput") return "needs";
  if (t.runState === "Busy") return "busy";
  if (t.holds?.length) return "held";
  if (t.status !== "Open") return "done";
  return "idle";
}

export const FINISH_SHOW_MS = 6000;
const busySince = new Map<string, number>();
const finished = new Map<string, { at: number; text: string }>();

export function finishText(ms: number): string {
  const s = Math.round(ms / 1000);
  return s < 60 ? `Done in ${Math.max(1, s)} s` : s < 3600 ? `Done in ${Math.round(s / 60)} min` : `Done in ${Math.floor(s / 3600)} h ${Math.round((s % 3600) / 60)} min`;
}

function trackFinish(tabs: any[], now = Date.now()) {
  for (const t of tabs ?? []) {
    const cls = stateClass(t);
    if (cls === "busy") { if (!busySince.has(t.viewId)) busySince.set(t.viewId, now); continue; }
    const since = busySince.get(t.viewId);
    busySince.delete(t.viewId);
    if (since != null && cls === "idle" && now - since >= 3000) {
      finished.set(t.viewId, { at: now, text: finishText(now - since) });
      setTimeout(() => { const f = finished.get(t.viewId); if (f && Date.now() - f.at >= FINISH_SHOW_MS - 50) { finished.delete(t.viewId); if (S) renderTabs(); } }, FINISH_SHOW_MS);
    }
  }
}

function isStarting(t: any) { return !!(t.runId && !t.identityVerified && !t.identityProblem); }

function tabStatus(t: any): { cls: string; word: string | null } {
  const cls = stateClass(t);
  if (isStarting(t) && cls !== "needs") return { cls: "busy", word: "Starting…" };
  return { cls, word: TAB_WORD[cls] ?? null };
}

const PROJECT_COLORS = ["#6aa5ec", "#6cc28f", "#e3a35a", "#b39ddb", "#5fc4c9", "#e57d9a", "#c9b458", "#8fa3c4"];
function projColor(id: string) {
  let x = 0;
  for (const c of id) x = (x * 31 + c.charCodeAt(0)) >>> 0;
  return PROJECT_COLORS[x % PROJECT_COLORS.length];
}

const hasTitle = (t: any) => !!t.title && t.title !== "New session";
const sessionName = (t: any) => hasTitle(t) ? t.title : "New session";
const nameOfTab = (n: any) => { const t = S.tabs.find((x: any) => x.number === n); return t ? `“${sessionName(t)}”` : "another session"; };
let renamingTab = false;

function renameTab(tabEl: HTMLElement, t: any) {
  const text = tabEl.querySelector(".t-text");
  if (!text || renamingTab) return;
  renamingTab = true;
  const inp = h("input", { class: "t-edit", value: hasTitle(t) ? t.title : "", placeholder: "Session name", maxlength: 80, "aria-label": `Rename ${sessionName(t)}` }) as HTMLInputElement;
  let finished = false;
  const done = async (save: boolean) => {
    if (finished) return;
    finished = true;
    renamingTab = false;
    const v = inp.value.trim();
    if (save && v && v !== t.title) await act("rename", { missionId: t.missionId, title: v });
    renderTabs();
  };
  inp.addEventListener("keydown", (e) => { e.stopPropagation(); if (e.key === "Enter") done(true); else if (e.key === "Escape") done(false); });
  inp.addEventListener("click", (e) => e.stopPropagation());
  inp.addEventListener("dblclick", (e) => e.stopPropagation());
  const t0 = Date.now();
  inp.addEventListener("blur", () => {
    if (Date.now() - t0 < 500 && inp.isConnected) { setTimeout(() => { inp.focus(); inp.select(); }); return; }
    done(true);
  });
  text.replaceWith(inp);
  inp.focus();
  inp.select();
}

let shownTab: string | null = null;

function renderTabs() {
  if (renamingTab) return;
  clear(tabsBar);
  const tabList = h("div", { class: "tablist", role: "tablist", "aria-label": "Sessions" });
  tabsBar.appendChild(tabList);
  S.tabs.forEach((t: any, i: number) => {
    const word = tabStatus(t).word;
    const el = h("div", {
      class: `tab ${t.viewId === activeViewId ? "active" : ""} ${stateClass(t)}${finished.has(t.viewId) ? " just-done" : ""}`, role: "tab", tabindex: t.viewId === activeViewId ? 0 : -1, draggable: true, dataset: { fk: "tab-" + t.viewId },
      "aria-label": `${hasTitle(t) ? t.title : ltr(t.label)}${word ? `, ${word}` : ""}${t.turbo ? ", Turbo" : ""}${t.queue.length ? `, ${plural(t.queue.length, "waiting message")}` : ""}`,
      style: { "--proj": projColor(t.projectId) },
      "aria-selected": t.viewId === activeViewId, title: `${t.fullPath}\n${t.title}\n${t.state}${t.note ? `\n📝 ${t.note}` : ""}${i < 9 ? `\nCtrl+${i + 1}` : ""}`,
      onclick: () => activate(t.viewId),
      onkeydown: (e: KeyboardEvent) => {
        if (e.target !== e.currentTarget) return;
        if (e.key === "F2") { e.preventDefault(); renameTab(e.currentTarget as HTMLElement, t); return; }
        if (e.key === "Enter" || e.key === " ") { e.preventDefault(); activate(t.viewId); }
        else if (!e.ctrlKey && !e.altKey && !e.shiftKey && ["ArrowLeft", "ArrowRight", "Home", "End"].includes(e.key)) {
          e.preventDefault();
          const all = [...tabList.querySelectorAll<HTMLElement>('[role="tab"]')];
          const at = all.indexOf(e.currentTarget as HTMLElement);
          const next = e.key === "Home" ? 0 : e.key === "End" ? all.length - 1 : (at + (e.key === "ArrowRight" ? 1 : -1) + all.length) % all.length;
          all.forEach((x, k) => x.tabIndex = k === next ? 0 : -1);
          all[next]?.focus();
        }
        else if (e.key === "ContextMenu" || (e.shiftKey && e.key === "F10")) { e.preventDefault(); openMenu(e.currentTarget as HTMLElement, tabMenuItems(t)); }
      },
      onauxclick: (e: MouseEvent) => { if (e.button === 1) { e.preventDefault(); smartClose(t.viewId); } },
      oncontextmenu: (e: MouseEvent) => { e.preventDefault(); openMenu(e.currentTarget as HTMLElement, tabMenuItems(t)); },
      ondragstart: (e: DragEvent) => e.dataTransfer?.setData("text/view", t.viewId),
      ondragover: (e: DragEvent) => e.preventDefault(),
      ondrop: (e: DragEvent) => {
        const from = e.dataTransfer?.getData("text/view");
        if (!from || from === t.viewId) return;
        e.preventDefault();
        void act("reorder", { viewIds: dropOrder(S.tabs.map((x: any) => x.viewId), from, t.viewId) });
      },
    },
      h("span", { class: "t-proj", "aria-hidden": true }),
      h("span", { class: "t-state", "aria-hidden": true }),
      h("span", { class: "t-text" },
        hasTitle(t) && h("span", { class: "t-title" }, t.title),
        finished.has(t.viewId) && stateClass(t) === "idle" ? h("span", { class: "t-label t-word t-done", role: "status" }, "✓ ", finished.get(t.viewId)!.text)
          : tabStatus(t).word ? h("span", { class: `t-label t-word ${tabStatus(t).cls}` }, tabStatus(t).word)
          : t.note ? h("span", { class: "t-label t-note" }, "📝 ", t.note)
          : t.memo ? h("span", { class: "t-label t-note" }, `🎙 memo ${clock(t.memo.seconds)}`)
          : simple() && hasTitle(t) ? null
          : h("span", { class: "t-label" }, ltr(t.label))),
      t.role === "Mirror" && h("span", { class: "badge", title: "Live mirror (read-only)" }, "mirror"),
      t.worktree && h("span", { class: "badge copy", title: `Own copy on branch ${t.worktree.branch}\n${t.fullPath}` }, "copy"),
      h("button", { class: "t-close", dataset: { fk: "close-" + t.viewId }, title: "Close (Ctrl+W)", tabindex: -1, "aria-hidden": "true", onclick: (e: MouseEvent) => { e.stopPropagation(); smartClose(t.viewId); } }, "×"));
    tabList.appendChild(el);
  });
  tabsBar.appendChild(h("button", { class: "tab-add", title: "New session", "aria-label": "New session", dataset: { fk: "choose-folder" }, onclick: () => startSession(S, toast, focusActive) }, "+"));
  const here = activeTab()?.fullPath;
  if (here && !simple()) tabsBar.appendChild(h("button", { class: "compact", dataset: { fk: "new-here" }, title: "New session here (Ctrl+N)", onclick: () => startSession(S, toast, focusActive, here) }, "New session here"));
  tabsBar.ondblclick = (e: MouseEvent) => {
    const el = (e.target as HTMLElement).closest<HTMLElement>(".tab");
    if (!el || (e.target as HTMLElement).closest(".t-close, input")) return;
    const t = S.tabs.find((x: any) => "tab-" + x.viewId === el.dataset.fk);
    if (t) renameTab(el, t);
  };
  tabsBar.onauxclick = (e: MouseEvent) => { if (e.button === 1 && e.target === tabsBar) openFinder(S, toast, focusActive, sessionUndo); };
  if (activeViewId !== shownTab) {
    shownTab = activeViewId;
    tabList.querySelector<HTMLElement>(".tab.active")?.scrollIntoView?.({ block: "nearest", inline: "nearest" });
  }
}

export function dropOrder(ids: string[], from: string, onto: string): string[] {
  const fromAt = ids.indexOf(from), ontoAt = ids.indexOf(onto);
  if (fromAt < 0 || ontoAt < 0 || from === onto) return ids.slice();
  const rest = ids.filter((x) => x !== from);
  rest.splice(rest.indexOf(onto) + (fromAt < ontoAt ? 1 : 0), 0, from);
  return rest;
}

async function activate(viewId: string) {
  if (viewId === activeViewId && panes.has(viewId)) { focusActive(); return; }
  activeViewId = viewId;
  pendingHostView = viewId;
  renderAll();
  call("activate", { viewId });
  focusActive();
}

installCopy({ toast: (text, kind) => toast(text, kind as any), composer: () => { const p = activeViewId ? panes.get(activeViewId) : undefined; return p && !p.editor.el.classList.contains("read-only") ? p.editor : null; } });

function focusActive() {
  const p = activeViewId ? panes.get(activeViewId) : null;
  if (!p) return;
  requestAnimationFrame(() => p.editor.focus());
}

async function smartClose(viewId: string) {
  const close = async (choice: string) => {
    const pane = panes.get(viewId);
    if (pane && !(await pane.editor.saveBeforeLeaving())) {
      toast("The tab stays open. Your latest text is still in the editor. Try closing again.", "failure");
      return;
    }
    await act("close", { viewId, choice });
  };
  const q = await call<any>("queryClose", { viewId });
  if (!q.ok || !q.data) { toast(q.error ?? "This tab could not be closed.", "failure"); return; }
  if (!q.data.needsChoice) { await close("auto"); return; }
  const dlg = modal("This session still has work", h("div", null,
    h("p", null, q.data.queueCount > 0 ? `It has ${plural(q.data.queueCount, "queued message")} that ${q.data.queueCount === 1 ? "has" : "have"} not been sent yet.` : "Claude is working on a turn or waiting for you."),
    h("div", { class: "actions vertical" },
      h("button", { class: "primary", onclick: async () => { dlg.remove(); await close("background"); } }, "Keep running in the background"),
      h("button", { class: "danger", onclick: async () => { dlg.remove(); await close("stop"); } }, "Stop the session and close"),
      h("button", { onclick: () => dlg.remove() }, "Cancel"))));
}

const autoResumeChoice = new Map<string, boolean>();
const dismissedUpdates = new Set<string>();
let recoveryKeptPaused = "";

let bannerDetailsOpen = "";

function renderBanners() {
  clear(banner);
  const u = S.usage;
  for (const account of S.accounts) {
    const warning = signInWarning(account);
    if (!warning || account.identityChanged) continue;
    banner.append(h("div", { class: "banner warn", role: "status" },
      h("strong", { class: "grow" }, account.alias + " · " + warning),
      account.usageProblem && h("button", { dataset: { fk: "usage-retry-" + account.id }, disabled: account.usageChecking, onclick: () => act("usage.refresh", { accountId: account.id }) }, "Retry"),
      h("button", { class: "primary", dataset: { fk: "reconnect-" + account.id }, onclick: () => openSignIn(account, toast) }, "Sign in again")));
  }
  if (u?.needsDecision?.length) {
    const d = u.needsDecision[0];
    const key = d.id ?? `${d.kind}-${d.resetAt ?? ""}`;
    const weekly = d.kind === "weekly" || d.kind === "week";
    const auto = h("input", { type: "checkbox", checked: autoResumeChoice.get(key) ?? true, dataset: { fk: "auto-" + key },
      onchange: (e: any) => autoResumeChoice.set(key, e.target.checked) }) as HTMLInputElement;
    const more = u.needsDecision.length - 1;
    const answer = (kind: string) => act("usage.answer", { answer: kind, autoResume: auto.checked, decisionId: d.id });
    const detail = [
      d.resetAt ? `${weekly ? "Weekly allowance" : "5-hour window"} resets in ${until(d.resetAt)} (${new Date(d.resetAt).toLocaleString()}).` : "Reset time not known yet.",
      more > 0 ? `${plural(more, "more usage warning")} after this one.` : "",
      ...(u.affectedProjects ?? []).map((p: any) => `${p.name}: ${p.tabs.map((x: any) => `${nameOfTab(x.tab)}${x.background ? " (background)" : ""}`).join(", ")}`),
    ].filter(Boolean).join("\n");
    const autoRow = h("label", { class: "row check small usage-auto" }, auto, " Resume automatically after this reset");
    const headline = d.kind === "exhausted" || u.exhausted ? "Usage limit reached" : `${weekly ? "Weekly" : "5-hour"} limit ${Math.round(d.triggerPct)}%`;
    const line = `${u.affected > 0 ? `${plural(u.affected, "session")} paused` : "no sessions paused yet"}${d.resetAt ? ` · resets in ${until(d.resetAt)}` : ""}`;
    const open = bannerDetailsOpen === key;
    banner.append(h("div", { class: "banner usage-decision one-line", title: detail },
      h("strong", null, headline),
      h("span", { class: "grow ub-text" }, ` · ${line}`),
      h("button", { class: "link compact", dataset: { fk: "usage-details" }, "aria-expanded": String(open), "aria-controls": "usage-details", onclick: () => { bannerDetailsOpen = open ? "" : key; renderBanners(); } }, open ? "Hide details" : "Details"),
      !u.exhausted && h("button", { class: "compact", dataset: { fk: "usage-continue" }, title: "Resume paused sessions and keep using the allowance", onclick: () => answer("continue") }, "Keep working"),
      h("button", { class: "compact primary", dataset: { fk: "usage-wait" }, title: "Keep sessions paused and resume them by themselves after the reset", onclick: () => act("usage.answer", { answer: "handover", autoResume: true, decisionId: d.id }) }, "Wait for reset"),
      h("button", { class: "compact", dataset: { fk: "usage-handover" }, onclick: () => { const t = activeTab(); if (t) openHandover(S, t, toast, () => answer("handover"), autoRow); else answer("handover"); } }, "Hand over…")));
    if (open) banner.append(h("div", { class: "banner usage-details small", id: "usage-details" }, detail));
    announce(`${headline}. ${line}.`, alertAnnouncer);
  } else if (u?.exhausted) banner.append(h("div", { class: "banner usage-decision" },
    h("div", { class: "grow" }, h("strong", null, "Usage limit reached"),
      h("div", null, (u.explanations?.[0] ?? "Claude refused new work for this account.") + " Sessions stay paused. They continue once a fresh reading shows allowance again."))));
  else if (u?.hint90) banner.append(h("div", { class: "banner hint" }, "Usage is above 90%. Consider finishing or handing over long tasks."));
  if (u?.exhausted && !u.needsDecision?.length) announce("Usage limit reached. Sessions stay paused.", alertAnnouncer);
  if (!u?.needsDecision?.length && !u?.exhausted) spoken.delete(alertAnnouncer);
  const rc = S.recovery;
  const rcKey = rc ? `${rc.unfinished}-${rc.queued}-${rc.uncertain}` : "";
  if (rc && rc.unfinished + rc.queued + rc.uncertain > 0 && recoveryKeptPaused !== rcKey) banner.append(h("div", { class: "banner recovery" },
    h("div", { class: "grow" }, h("strong", null, rc.unclean ? "Recovered after an unexpected exit" : "Restored after restart"),
      h("div", null, [rc.unfinished && `${rc.unfinished} interrupted`, rc.queued && `${rc.queued} queued, waiting for you`, rc.uncertain && `${rc.uncertain} with unknown delivery`].filter(Boolean).join(" · ")),
      h("div", { class: "small muted" }, "Sessions you paused yourself stay paused.")),
    h("button", { dataset: { fk: "recovery-keep" }, onclick: () => { recoveryKeptPaused = rcKey; renderBanners(); } }, "Keep paused"),
    h("button", { class: "primary", dataset: { fk: "recovery-resume" }, onclick: () => act("recovery.resumeEligible") }, "Resume interrupted")));
  const updating = S.updating ?? null;
  for (const u of (S.updates ?? []).filter((x: any) => !dismissedUpdates.has(`${x.component}@${x.latest}`))) banner.append(h("div", { class: "banner update one-line", dataset: { fk: "update-" + u.component }, title: u.detail },
    h("span", { class: "grow", role: updating === u.component ? "status" : undefined }, h("strong", null, `${u.name} ${u.latest}`), updating === u.component ? " · updating in a separate window…" : ` is out · you have ${u.installed}`),
    h("button", { class: "compact primary", dataset: { fk: "update-go-" + u.component }, disabled: !!updating, title: updating ? "Wait for the current update to finish" : u.command, onclick: () => act("updates.install", { component: u.component }) }, updating === u.component ? "Updating…" : "Update"),
    h("button", { class: "compact", dataset: { fk: "update-skip-" + u.component }, title: "Don't ask again until a newer version is out", onclick: () => act("updates.skip", { component: u.component, version: u.latest }) }, "Skip this version"),
    h("button", { class: "icon", "aria-label": `Remind me about ${u.name} later`, title: "Later (asks again next start)", onclick: () => { dismissedUpdates.add(`${u.component}@${u.latest}`); renderBanners(); } }, "✕")));
  if (S.claude && !S.claude.path) banner.append(S.claude.readiness?.state === "broken"
    ? h("div", { class: "banner error" }, h("span", { class: "grow" }, "Claude Code's last update did not finish, so it cannot start. "),
        h("button", { class: "primary", dataset: { fk: "repair-claude" }, disabled: !!updating, onclick: async (e: MouseEvent) => { const b = e.currentTarget as HTMLButtonElement; b.disabled = true; b.textContent = "Repairing…"; await act("components.repairClaude"); b.disabled = false; b.textContent = "Repair Claude Code"; } }, "Repair Claude Code"))
    : h("div", { class: "banner error" }, "Claude Code was not found. ", h("button", { onclick: () => openSettings(S, toast, "Components") }, "Open Updates and tools")));
}

function ensurePane(t: any): Pane {
  let p = panes.get(t.viewId);
  if (p) return p;
  const term = new ChatView(t.viewId, t.missionId);
  const editor = new PromptEditor(t.missionId, {
    submit: async (text, draftId, correction, attachments) => {
      const cur = S.tabs.find((x: any) => x.viewId === t.viewId);
      const r = await call("submit", { viewId: t.viewId, leaseGen: cur?.leaseGen ?? 0, text, draftId, correction, attachments });
      if (!r.ok) { toast(r.error ?? "Not sent", "failure"); return false; }
      if (r.message) toast(r.message);
      return true;
    },
    canSend: () => {
      const cur = S.tabs.find((x: any) => x.viewId === t.viewId);
      if (!cur) return { ok: false, label: "Send" };
      if (cur.role === "Mirror") return { ok: false, label: "Mirror", reason: "This view is a live mirror. Take control to write." };
      if (cur.status !== "Open") return { ok: false, label: "Send", reason: "Reopen the session to send." };
      const queueing = cur.runState !== "Ready" || cur.queue.length > 0 || cur.holds.length > 0;
      return { ok: true, label: queueing ? "Queue" : "Send", reason: queueing ? cur.waitReason || cur.holds[0]?.text || (cur.queue.length ? "After earlier messages" : cur.runState === "Busy" ? "After Claude finishes" : "When the session is ready") : undefined, quiet: (cur.queue.length > 0 && !!cur.waitReason) || (!cur.waitReason && !cur.queue.length && !!cur.holds[0]?.text && !(String(cur.holds[0].kind).startsWith("usage") && !!(S.usage?.needsDecision?.length || S.usage?.exhausted))) };
    },
    focusTerminal: () => term.focus(),
    toast,
    toastAction,
    viewId: () => t.viewId,
    commands: () => [...APP_COMMANDS, ...term.commands.filter((c: any) => !APP_COMMANDS.some((x) => x.name === c.name))],
    local: (text) => localCommand(t.viewId, text),
    history: () => term.userPrompts(),
    billed: () => S.accounts.find((a: any) => a.id === S.activeAccountId)?.kind === "ApiKey",
    isMirror: () => (S.tabs.find((x: any) => x.viewId === t.viewId)?.role ?? "Controller") === "Mirror",
  }, { wrap: S.settings.wordWrap, fontSize: S.settings.editorFontSize });
  term.onFileLink = (text) => openFileLink(t.missionId, text, term.el);
  term.onSuggestion = (text) => editor.setSuggestion(capsOf(t.viewId).promptSuggestions === false ? null : text);
  term.allowSessionRule = () => capsOf(t.viewId).sessionScopedAllow !== false;
  term.agentName = () => S.tabs?.find((x: any) => x.viewId === t.viewId)?.agent ?? "Claude";
  editor.applyCaps({ revise: capsOf(t.viewId).revise !== false, images: capsOf(t.viewId).images !== false });
  term.onReply = (text) => { if (t.viewId === activeViewId) { const who = S.tabs?.find((x: any) => x.viewId === t.viewId)?.agent ?? "Claude"; announce(text ? `${who} replied: ${text}` : `${who} finished.`); } };
  term.onAccounts = () => { const a = S.accounts.find((x: any) => x.id === S.activeAccountId); if (a) openSignIn(a, toast); else openSettings(S, toast, "Accounts"); };
  const title = h("div", { class: "titlerow" });
  const holds = h("div", { class: "holds" });
  const termHost = h("div", { class: "term-host" });
  const queue = h("div", { class: "queue" });
  const cards = h("div", { class: "cards" });
  const edHost = h("div", { class: "ed-host" }, h("div", { class: "ed-extras", role: "region", "aria-label": "Notes and queue" }, cards, queue), editor.el);
  const peers = h("div", { class: "peers" });
  const changes = h("div", { class: "changes-list" });
  const side = h("aside", { class: "side" });
  const vsplit = h("div", { class: "splitter-v", title: "Drag or use the arrow keys to resize", role: "separator", tabindex: 0, "aria-orientation": "vertical", "aria-label": "Resize changes panel" });
  const left = h("div", { class: "left" }, termHost, edHost);
  const root = h("section", { class: "pane", dataset: { view: t.viewId } }, title, holds, h("div", { class: "pane-body" }, left, side));
  p = { viewId: t.viewId, missionId: t.missionId, root, title, holds, termHost, edHost, queue, cards, side, changes, peers, term, editor, changeScope: "session" };
  const pane = p;
  side.style.width = `${t.changesWidth || 340}px`;
  side.classList.toggle("hidden", t.changesOpen !== true);
  side.classList.toggle("peek", t.changesOpen === true);
  drag(vsplit, (dx) => { const w = Math.max(260, Math.min(900, side.clientWidth - dx)); side.style.width = `${w}px`; },
    () => { placeToasts(); call("layout", { viewId: t.viewId, changesWidth: side.clientWidth }); }, "x");
  side.append(vsplit,
    h("div", { class: "side-head" }, h("strong", null, "Changes"),
      h("select", { "aria-label": "Show changes for", onchange: (e: any) => { pane.changeScope = e.target.value; loadChanges(pane); } },
        h("option", { value: "session" }, "This session"), h("option", { value: "project" }, "Whole project")),
      h("span", { class: "grow" }),
      h("button", { class: "compact", title: "Undo everything one prompt (or this whole session) changed, or go back to a checkpoint", onclick: () => openRestoreSet(t.missionId, toast, () => loadChanges(pane), t.viewId) }, "Undo changes…"),
      h("button", { class: "icon", title: "Hide changes", "aria-label": "Hide changes", onclick: () => closeChanges(pane) }, "×")),
    peers, changes);
  work.appendChild(root);
  term.mount(termHost);
  editor.load();
  loadChanges(pane);
  panes.set(t.viewId, pane);
  return pane;
}

function drag(handle: HTMLElement, move: (d: number) => void, end: () => void, axis: "x" | "y") {
  handle.addEventListener("pointerdown", (e) => {
    handle.setPointerCapture(e.pointerId);
    let last = axis === "y" ? e.clientY : e.clientX;
    const mv = (ev: PointerEvent) => { const cur = axis === "y" ? ev.clientY : ev.clientX; move(cur - last); last = cur; };
    const up = () => { handle.removeEventListener("pointermove", mv); handle.removeEventListener("pointerup", up); end(); };
    handle.addEventListener("pointermove", mv);
    handle.addEventListener("pointerup", up);
  });
  handle.addEventListener("keydown", (e) => {
    const step = e.shiftKey ? 64 : 16;
    const d = axis === "y" ? (e.key === "ArrowUp" ? -step : e.key === "ArrowDown" ? step : 0) : (e.key === "ArrowLeft" ? -step : e.key === "ArrowRight" ? step : 0);
    if (!d) return;
    e.preventDefault();
    move(d);
    end();
  });
}

const CHANGE_PAGE = 200;
const expandedFiles = new Map<string, Set<string>>();

function groupChanges(list: any[]): { key: string; items: any[] }[] {
  const out: { key: string; items: any[] }[] = [];
  const byKey = new Map<string, { key: string; items: any[] }>();
  for (const c of list) {
    if (c.kind === "gap" || !c.path) { out.push({ key: "gap:" + c.id, items: [c] }); continue; }
    const key = "f:" + c.path.toLowerCase();
    let g = byKey.get(key);
    if (!g) { g = { key, items: [] }; byKey.set(key, g); out.push(g); }
    g.items.push(c);
  }
  return out;
}

export function changesCountText(st: { items: any[]; more: boolean }) {
  return `${groupChanges(st.items).length}${st.more ? "+" : ""}`;
}

function changeTime(at: string) {
  const d = new Date(at);
  const today = d.toDateString() === new Date().toDateString();
  return today ? d.toLocaleTimeString(undefined, { hour: "2-digit", minute: "2-digit" }) : d.toLocaleDateString(undefined, { month: "short", day: "numeric" });
}

function changeRow(p: Pane, t: any, c: any, sum: { added: number; removed: number; reviewed: boolean } | null) {
  const label = c.kind === "gap" ? "History gap" : c.kind === "rename" ? `${c.oldPath} → ${c.path}` : c.path;
  const reviewed = sum ? sum.reviewed : c.reviewed;
  const gap = c.kind === "gap";
  const parts = [
    h("span", { class: "c-time" }, changeTime(c.at)),
    h("span", { class: "c-path" }, h("bdi", null, label)),
    c.kind === "create" && h("span", { class: "badge ok" }, "new"),
    c.kind === "delete" && h("span", { class: "badge bad" }, "deleted"),
    c.kind === "restore" && h("span", { class: "badge" }, "restored"),
    c.attribution === "possible" && h("span", { class: "badge warn", title: "Changed while this session was active, but not confirmed as its edit" }, "possible"),
    c.attribution === "unknown" && h("span", { class: "badge", title: "Found by a scan; author unknown" }, "found"),
    c.attribution === "external" && h("span", { class: "badge", title: "Changed while no session of this app was running here" }, "outside"),
    c.kind === "gap" && h("span", { class: "badge warn", title: c.evidence ?? "Changes in this period could not be recorded" }, "not recorded"),
    p.changeScope === "project" && c.tab && h("span", { class: "badge ellipsis", title: nameOfTab(c.tab) }, nameOfTab(c.tab)),
    h("span", { class: "c-stat" }, h("span", { class: "add" }, `+${sum ? sum.added : c.added}`), " ", h("span", { class: "del" }, `−${sum ? sum.removed : c.removed}`))];
  const title = `${c.path}\n${c.evidence ?? ""}\n${new Date(c.at).toLocaleString()}`;
  return h("div", { class: `change ${c.attribution} ${reviewed ? "reviewed" : ""}${gap ? " c-gap" : ""}`, title },
    gap ? h("span", { class: "c-open" }, ...parts)
      : h("button", { class: "c-open", type: "button", onclick: () => openChange(c.id, c.missionId ?? t.missionId) }, ...parts));
}
const changeCache = new Map<string, { key: string; items: any[]; more: boolean }>();

async function loadChanges(p: Pane, older = false) {
  const t = S.tabs.find((x: any) => x.viewId === p.viewId);
  if (!t) return;
  const base = p.changeScope === "project" ? { projectId: t.projectId } : { missionId: t.missionId };
  const key = p.changeScope === "project" ? "p:" + t.projectId : "m:" + t.missionId;
  let st = changeCache.get(p.viewId);
  if (!st || st.key !== key) { st = { key, items: [], more: false }; changeCache.set(p.viewId, st); }
  const have = new Set(st.items.map((c: any) => c.id));
  const add = (xs: any[]) => { for (const c of xs) if (!have.has(c.id)) { have.add(c.id); st!.items.push(c); } };
  let failed: string | null = null;
  if (older && st.items.length) {
    const r = await call<any>("changes", { ...base, before: Math.min(...st.items.map((c: any) => c.id)), limit: CHANGE_PAGE });
    if (!r.ok) failed = r.error ?? "";
    else { add(r.data?.items ?? []); st.more = !!r.data?.more; }
  } else if (!st.items.length) {
    const r = await call<any>("changes", { ...base, limit: CHANGE_PAGE });
    if (!r.ok) failed = r.error ?? "";
    else { add(r.data?.items ?? []); st.more = !!r.data?.more; }
  } else {
    for (let i = 0; i < 50; i++) {
      const r = await call<any>("changes", { ...base, after: Math.max(...st.items.map((c: any) => c.id)), limit: CHANGE_PAGE });
      if (!r.ok) { failed = r.error ?? ""; break; }
      add(r.data?.items ?? []);
      if (!r.data?.more) break;
    }
  }
  if (changeCache.get(p.viewId) !== st) return;
  p.changes.querySelector(".changes-error")?.remove();
  const errorRow = failed === null ? null : h("div", { class: "changes-error warn-text small", role: "alert" },
    `The changed files could not load.${failed ? " " + failed : ""} `,
    h("button", { class: "link", dataset: { fk: "changes-retry-" + p.viewId }, onclick: () => loadChanges(p, older) }, "Retry"));
  if (errorRow && !st.items.length) { clear(p.changes).appendChild(errorRow); return; }
  const scroll = p.changes.scrollTop;
  const anchorHeight = p.changes.scrollHeight;
  clear(p.changes);
  const list = st.items.slice().sort((a: any, b: any) => b.id - a.id);
  if (list.length === 0) { p.changes.appendChild(h("div", { class: "empty" }, "No changes recorded yet.")); return; }
  const groups = groupChanges(list);
  const open = expandedFiles.get(p.viewId) ?? new Set<string>();
  expandedFiles.set(p.viewId, open);
  for (const g of groups) {
    const c = g.items[0];
    const many = g.items.length > 1;
    const isOpen = many && open.has(g.key);
    const added = g.items.reduce((n: number, x: any) => n + (x.added ?? 0), 0);
    const removed = g.items.reduce((n: number, x: any) => n + (x.removed ?? 0), 0);
    const row = changeRow(p, t, c, { added, removed, reviewed: g.items.every((x: any) => x.reviewed) });
    if (many) {
      row.classList.add("c-group");
      row.prepend(h("button", {
        class: "icon c-toggle", type: "button", "aria-expanded": String(isOpen), dataset: { fk: "c-toggle-" + g.key },
        "aria-label": `${isOpen ? "Hide" : "Show"} the ${g.items.length} edits of ${c.path}`, title: isOpen ? "Hide each edit" : "Show each edit",
        onclick: () => { if (open.has(g.key)) open.delete(g.key); else open.add(g.key); loadChanges(p); },
      }, isOpen ? "▾" : "▸"));
      row.querySelector(".c-stat")?.before(h("span", { class: "badge c-count", title: "Edits to this file, newest opens first" }, plural(g.items.length, "edit")));
    }
    p.changes.appendChild(row);
    if (isOpen) for (const x of g.items) {
      const sub = changeRow(p, t, x, null);
      sub.classList.add("c-sub");
      p.changes.appendChild(sub);
    }
  }
  if (st.more) p.changes.appendChild(h("button", { class: "link more-changes", onclick: () => loadChanges(p, true) }, "Show older changes"));
  if (errorRow) p.changes.prepend(errorRow);
  p.changes.scrollTop = scroll > 0 ? scroll + (p.changes.scrollHeight - anchorHeight) : 0;
}

async function openChange(changeId: number, missionId: string) {
  const r = await call("openChange", { changeId, missionId });
  if (!r.ok) toast(r.error ?? "This change could not be opened.", "failure");
}

const APP_COMMANDS = [
  { name: "model", description: "Choose the model for this session", argumentHint: "[name]" },
  { name: "rename", description: "Rename this session (also in Claude Code's own list)", argumentHint: "<name>" },
  { name: "resume", description: "Find and open another session" },
  { name: "config", description: "Open settings" },
  { name: "permissions", description: "Choose what Claude may do without asking" },
  { name: "login", description: "Sign in to this account" },
  { name: "accounts", description: "Accounts and sign-in" },
  { name: "diff", description: "Watch file changes live (F12)" },
];

function localCommand(viewId: string, text: string): boolean {
  const t = S.tabs.find((x: any) => x.viewId === viewId);
  if (!t) return false;
  const r = /^\/rename\s+(.+)$/is.exec(text.trim());
  if (r) { act("rename", { missionId: t.missionId, viewId: t.viewId, title: r[1].trim() }); return true; }
  const simple = /^\/(config|settings|permissions|resume|continue|accounts|logout|status|diff|changes)\s*$/i.exec(text.trim());
  if (simple) {
    switch (simple[1].toLowerCase()) {
      case "config": case "settings": openSettings(S, toast); break;
      case "accounts": case "logout": case "status": openSettings(S, toast, "Accounts"); break;
      case "permissions": {
        const picker = document.querySelector<HTMLElement>(`[data-fk="mode-${t.viewId}"]`);
        if (!picker) { toast(t.role === "Mirror" ? "Take control to change the permission mode." : "Open this tab to change its permission mode.", "warn"); return false; }
        picker.click();
        break;
      }
      case "resume": case "continue": openFinder(S, toast, focusActive, sessionUndo); break;
      case "diff": case "changes": void toggleLive(t); break;
    }
    return true;
  }
  const m = /^\/(model|login)(?:\s+(\S+))?\s*$/i.exec(text);
  if (!m) return false;
  if (m[1].toLowerCase() === "login") {
    const a = S.accounts.find((x: any) => x.id === S.activeAccountId);
    if (a) openSignIn(a, toast);
    return true;
  }
  if (m[2]) act("setModel", { missionId: t.missionId, viewId: t.viewId, model: m[2] });
  else openModelPicker(t);
  return true;
}

function openModelPicker(t: any) {
  const models = panes.get(t.viewId)?.term.models ?? [];
  const current = t.modelChoice ?? null;
  const list = h("div", { class: "model-list", role: "radiogroup", "aria-label": "Model" });
  let dlg: HTMLElement;
  const pick = async (value: string | null) => { dlg.remove(); await act("setModel", { missionId: t.missionId, viewId: t.viewId, model: value ?? "default" }); };
  const options: { value: string | null; name: string; desc: string }[] = [
    { value: null, name: "Default", desc: "The model Claude Code chooses for this account" },
    ...models.filter((x: any) => x.value !== "default").map((x: any) => ({ value: x.value as string, name: x.displayName || x.value, desc: x.description || "" })),
  ];
  for (const o of options)
    list.append(h("button", { class: "model-opt" + (o.value === current ? " on" : ""), role: "radio", "aria-checked": String(o.value === current), onclick: () => pick(o.value) },
      h("b", null, o.name), o.desc && h("small", null, o.desc)));
  const custom = h("input", { type: "text", placeholder: "Or type a model name", "aria-label": "Model name" }) as HTMLInputElement;
  custom.addEventListener("keydown", (e) => { if (e.key === "Enter" && custom.value.trim()) { e.preventDefault(); pick(custom.value.trim()); } });
  const radios = [...list.querySelectorAll<HTMLElement>(".model-opt")];
  const checkedAt = Math.max(0, radios.findIndex((x) => x.classList.contains("on")));
  radios.forEach((x, i) => { x.tabIndex = i === checkedAt ? 0 : -1; });
  list.addEventListener("keydown", (e) => {
    const at = radios.indexOf(document.activeElement as HTMLElement);
    if (at < 0) return;
    const last = radios.length - 1;
    const next = e.key === "ArrowDown" || e.key === "ArrowRight" ? (at === last ? 0 : at + 1)
      : e.key === "ArrowUp" || e.key === "ArrowLeft" ? (at === 0 ? last : at - 1)
      : e.key === "Home" ? 0 : e.key === "End" ? last : -1;
    if (next < 0) return;
    e.preventDefault();
    radios.forEach((x, i) => { x.tabIndex = i === next ? 0 : -1; });
    radios[next].focus();
  });
  dlg = modal("Model for this session", h("div", { class: "model-picker" },
    models.length === 0 && h("p", { class: "muted small" }, "The list appears once Claude Code has started in this tab."),
    list,
    h("div", { class: "row" }, custom, h("button", { onclick: () => { if (custom.value.trim()) pick(custom.value.trim()); } }, "Use")),
    h("p", { class: "muted small" }, "Applies now if the session is running, and to every later start of this session.")), { dirty: () => !!custom.value });
}

async function toggleLive(t: any) {
  const r = await call("liveChanges", { missionId: t.missionId, viewId: t.viewId });
  if (!r.ok) toast(r.error ?? "The live changes window did not open.", "failure");
}

function modeChoices(t: any): MenuEntry[] {
  const isDefault = S.settings?.defaultMode === t.mode;
  return [...PERMISSION_MODES.filter((x) => x !== "Turbo" || capsOf(t.viewId).turbo !== false).map((x) => ({
    label: x, detail: MODE_TIPS[x], checked: x === t.mode,
    onClick: () => setMode(t, x),
  })), "sep", {
    label: isDefault ? `${t.mode} is the default for new sessions` : `Make ${t.mode} the default`, detail: isDefault ? "change it in Settings › General" : "new sessions start in this mode",
    onClick: () => { if (!isDefault) void makeDefaultMode(t.mode); },
  }];
}

function capsOf(viewId: string): Record<string, boolean | undefined> {
  return S.tabs?.find((x: any) => x.viewId === viewId)?.caps ?? {};
}

async function makeDefaultMode(mode: string) {
  if (mode === "Turbo" && !S.settings?.turboRiskAccepted && !(await turboWaiver(S))) return;
  await act("settings.update", { patch: { defaultMode: mode } }, `New sessions now start in ${mode}.`);
}

async function setMode(t: any, mode: string) {
  if (mode === t.mode) return;
  if (mode === "Turbo" && !S.settings?.turboRiskAccepted && !(await turboWaiver(S, t))) return;
  const r = await call<any>("mode", { missionId: t.missionId, mode, viewId: t.viewId });
  if (!r.ok && r.data?.needsWaiver) { if (await turboWaiver(S, t)) await act("mode", { missionId: t.missionId, mode, viewId: t.viewId }); return; }
  if (!r.ok) toast(r.error ?? "Action failed", "failure");
  else if (r.message) toast(r.message, "success");
}

function tabMenuItems(t: any): MenuEntry[] {
  const waitTargets = S.tabs.filter((x: any) => x.missionId !== t.missionId);
  const subMenu = (entries: MenuEntry[]) => {
    const more = document.querySelector<HTMLElement>(`[data-fk="more-${t.viewId}"]`);
    const a = more && more.offsetParent !== null && more.matches(":focus") ? more : document.querySelector<HTMLElement>(`[data-fk="tab-${t.viewId}"]`) ?? more;
    if (a) requestAnimationFrame(() => openMenu(a, entries));
  };
  return [
    { label: "New session here", key: "Ctrl+N", onClick: () => startSession(S, toast, focusActive, t.fullPath) },
    { label: "Rename…", key: "F2", onClick: () => { const el = document.querySelector<HTMLElement>(`[data-fk="tab-${t.viewId}"]`); if (el) renameTab(el, t); } },
    audioNotes()
      ? { label: t.memo ? "Memo ›" : "Record memo", key: t.memo ? undefined : "Ctrl+Shift+N", detail: t.memo ? clock(t.memo.seconds) : undefined, onClick: () => { if (!t.memo) { void startMemo(t); return; } const a = document.querySelector<HTMLElement>(`[data-fk="more-${t.viewId}"]`); if (a) requestAnimationFrame(() => memoMenu(t, a)); } }
      : { label: t.note ? "Edit note…" : "Add note…", detail: t.note || undefined, onClick: () => openNoteEditor(t.viewId) },
    audioNotes() && { label: t.note ? "Edit note…" : "Add note…", detail: t.note || undefined, onClick: () => openNoteEditor(t.viewId) },
    { label: "Model…", detail: t.model ?? "default", onClick: () => openModelPicker(t) },
    t.role !== "Mirror" && { label: "Permission mode ›", detail: t.mode, onClick: () => subMenu([{ heading: "Permission mode" }, ...modeChoices(t)]) },
    { label: `Project access…${t.grants?.length ? ` (${t.grants.length})` : ""}`, onClick: () => openGrants(() => S, t.projectId, toast) },
    t.git && t.role !== "Mirror" && { label: "Commit and share…", detail: t.worktree ? `branch ${t.worktree.branch}` : "commit, push, pull request", onClick: () => openShip(t, toast, toastAction) },
    t.worktree && t.role !== "Mirror" && { label: "Remove this copy…", detail: "keeps the branch", onClick: () => act("worktree.remove", { missionId: t.missionId }) },
    { label: "Save checkpoint…", key: "Ctrl+Shift+S", onClick: () => saveCheckpoint(t.missionId, toast, t.viewId) },
    t.role !== "Mirror" && (t.status === "Open"
      ? { label: "Mark complete", detail: "the work is checked and finished", onClick: () => completeMission(t) }
      : { label: "Reopen", onClick: () => act("reopenMission", { missionId: t.missionId, viewId: t.viewId }) }),
    "sep",
    { label: "Order and waiting ›", detail: `${t.priority}${t.autoResumeOnReset ? "" : " · no auto-resume"}`, onClick: () => subMenu([{ heading: "Order and waiting" },
      ...["Critical", "Normal", "Low"].map((x) => ({ label: `Priority: ${x}`, detail: PRIORITY_HELP[x], checked: x === t.priority, onClick: () => act("priority", { missionId: t.missionId, priority: x }) })),
      "sep",
      ...waitTargets.map((x: any) => ({ label: `Wait for ${sessionName(x)}`, onClick: () => act("waitFor", { missionId: t.missionId, onMissionId: x.missionId, viewId: t.viewId }) })),
      { detail: "Resume this session when its usage allowance resets. Launch preferences are separate.", label: t.autoResumeOnReset ? "Don't resume after usage reset" : "Resume after usage reset", onClick: () => act("autoResume", { missionId: t.missionId, on: !t.autoResumeOnReset }) }]) },
    { label: "Hand over and share ›", onClick: () => subMenu([{ heading: "Hand over and share" },
      { label: "Hand over…", detail: "write TASK-IN-PROGRESS.md", onClick: () => openHandover(S, t, toast) },
      { label: "Transfer ownership…", detail: "move this work to another account", onClick: () => openTransfer(S, t, toast) },
      t.transferState !== "None" && { label: "Reclaim project", onClick: () => act("reclaim", { projectId: t.projectId }) }]) },
    { label: "Advanced ›", detail: "details, live changes, pin, delete", onClick: () => subMenu([{ heading: "Advanced" },
      { label: "Session details", onClick: () => showDetails(t) },
      { label: "Live changes window", key: "F12", onClick: () => toggleLive(t) },
      { label: "Rescan project for changes", onClick: () => act("rescan", { projectId: t.projectId }).then(() => { const p = panes.get(t.viewId); if (p) loadChanges(p); }) },
      "sep",
      { label: t.pinned ? "Unpin" : "Pin", onClick: () => act("pin", { missionId: t.missionId, pinned: !t.pinned }) },
      { label: "Open project folder", onClick: () => act("openFolder", { projectId: t.projectId }) },
      t.runId ? { label: "Stop Claude process", onClick: () => stopProcessAsk(t) }
        : { label: "Start Claude process", onClick: () => act("startProcess", { missionId: t.missionId, viewId: t.viewId }) },
      "sep",
      { label: "Delete session", danger: true, onClick: async () => { if (await confirmSessionDelete(sessionName(t), t.provider === "Codex")) await deleteSession(t); } }]) },
    "sep",
    { label: "Close tab", key: "Ctrl+W", onClick: () => smartClose(t.viewId) },
  ];
}

let noteEdit: { viewId: string; el: HTMLElement } | null = null;
let dictatingAt = 0;

function clock(sec: number) {
  const n = Math.max(0, Math.round(sec));
  return `${Math.floor(n / 60)}:${String(n % 60).padStart(2, "0")}`;
}

function simple() { return S.settings?.simpleMode !== false; }

export function folderName(path: string) { return path.split(/[\\/]/).filter(Boolean).pop() ?? path; }

function audioNotes() { return S.settings?.noteKind !== "text"; }

const MEMO_MAX = 120;
let memoRec: { viewId: string; missionId: string; started: number; timer: number } | null = null;
let memoPlay: { missionId: string; timer: number } | null = null;

function refreshTitle(viewId: string) {
  const p = panes.get(viewId);
  const t = S.tabs.find((x: any) => x.viewId === viewId);
  if (p && t) renderTitleRow(p, t);
}

async function startMemo(t: any) {
  if (memoRec) { const same = memoRec.missionId === t.missionId; await stopMemo(true); if (same) return; }
  stopMemoPlayback();
  const r = await act("memo.start", { missionId: t.missionId, viewId: t.viewId });
  if (!r.ok) return;
  memoRec = { viewId: t.viewId, missionId: t.missionId, started: Date.now(), timer: 0 };
  memoRec.timer = window.setInterval(() => {
    if (!memoRec) return;
    const sec = (Date.now() - memoRec.started) / 1000;
    if (sec >= MEMO_MAX) { void stopMemo(true); return; }
    document.querySelectorAll<HTMLElement>(".memo-rec .memo-time").forEach((e) => { e.textContent = clock(sec); });
  }, 250);
  refreshTitle(t.viewId);
}

async function stopMemo(save: boolean) {
  const rec = memoRec;
  if (!rec) return;
  memoRec = null;
  clearInterval(rec.timer);
  const r = await call<any>("memo.stop", { missionId: rec.missionId, viewId: rec.viewId, cancel: !save });
  if (save && !r.ok) toast(r.error ?? "The memo was not saved.", "failure");
  refreshTitle(rec.viewId);
}

function stopMemoPlayback() {
  if (!memoPlay) return;
  const missionId = memoPlay.missionId;
  clearTimeout(memoPlay.timer);
  memoPlay = null;
  call("memo.play", { missionId, stop: true });
  for (const t of S.tabs) refreshTitle(t.viewId);
}

async function playMemo(t: any) {
  if (memoPlay?.missionId === t.missionId) { stopMemoPlayback(); return; }
  stopMemoPlayback();
  const r = await call<number>("memo.play", { missionId: t.missionId });
  if (!r.ok) { toast(r.error ?? "The memo could not be played.", "failure"); return; }
  const ms = Math.max(500, Number(r.data ?? t.memo?.seconds ?? 1) * 1000 + 300);
  memoPlay = { missionId: t.missionId, timer: window.setTimeout(() => { memoPlay = null; for (const x of S.tabs) refreshTitle(x.viewId); }, ms) };
  for (const x of S.tabs) refreshTitle(x.viewId);
}

function memoMenu(t: any, anchor: HTMLElement) {
  openMenu(anchor, [
    t.memo && { label: memoPlay?.missionId === t.missionId ? "Stop playing" : "Play memo", detail: clock(t.memo.seconds), onClick: () => playMemo(t) },
    { label: t.memo ? "Re-record memo" : "Record memo", detail: "up to 2 minutes · Ctrl+Shift+N", onClick: () => startMemo(t) },
    t.memo && { label: "Delete memo", danger: true, onClick: () => confirmDeleteMemo(t) },
    "sep",
    { label: t.note ? "Edit note…" : "Add note…", onClick: () => openNoteEditor(t.viewId) },
  ]);
}

function confirmDeleteMemo(t: any) {
  const dlg = modal("Delete this memo?", h("div", null,
    h("p", null, `Your voice memo (${clock(t.memo?.seconds ?? 0)}) is deleted for good.`),
    h("div", { class: "actions" },
      h("button", { class: "primary", dataset: { fk: "memo-keep" }, onclick: () => dlg.remove() }, "Cancel"),
      h("button", { class: "danger", dataset: { fk: "memo-delete" }, onclick: () => { dlg.remove(); stopMemoPlayback(); act("memo.delete", { missionId: t.missionId, viewId: t.viewId }); } }, "Delete memo"))));
}

function noteChip(t: any) {
  const box = h("span", { class: "note-box", dataset: { fk: "note-chip-" + t.viewId } });
  const rec = memoRec;
  if (rec && rec.viewId === t.viewId) {
    put(box,
      h("button", { class: "note-chip memo-rec", dataset: { fk: "memo-stop-" + t.viewId }, title: "Recording your memo. Click, press Esc or Ctrl+Shift+N to save it.", "aria-label": "Stop and save the memo",
        onclick: () => stopMemo(true) }, "● ", h("span", { class: "memo-time" }, clock((Date.now() - rec.started) / 1000)), " · Save"),
      h("button", { class: "icon", title: "Throw this recording away", "aria-label": "Cancel the recording", onclick: () => stopMemo(false) }, "✕"));
    return box;
  }
  const playing = memoPlay?.missionId === t.missionId;
  if (t.memo) put(box,
    h("button", { class: `note-chip memo ${playing ? "playing" : ""}`, dataset: { fk: "memo-play-" + t.viewId }, title: `Your voice memo for this session, ${clock(t.memo.seconds)}${t.memo.at ? ` · recorded ${relTime(t.memo.at)}` : ""}`,
      "aria-label": playing ? "Stop playing your memo" : `Play your memo, ${clock(t.memo.seconds)}`, onclick: () => playMemo(t) }, playing ? "■ Stop" : `▶ Memo ${clock(t.memo.seconds)}`),
    h("button", { class: "icon note-more", title: "Memo options", "aria-label": "Memo options", "aria-haspopup": "menu", onclick: (e: MouseEvent) => memoMenu(t, e.currentTarget as HTMLElement) }, "▾"));
  if (t.note) box.append(h("button", { class: "note-chip", dataset: { fk: "note-text-" + t.viewId }, title: `Your note for this session\n${t.note}`, "aria-label": `Your note: ${t.note}. Edit note`, onclick: () => openNoteEditor(t.viewId) }, "📝 ", h("span", { class: "note-text" }, t.note)));
  if (!t.memo && !t.note) box.append(audioNotes()
    ? h("button", { class: "link note-add", dataset: { fk: "memo-add-" + t.viewId }, title: "Record memo (Ctrl+Shift+N). Right-click to add a note.",
        onclick: () => startMemo(t), oncontextmenu: (e: MouseEvent) => { e.preventDefault(); memoMenu(t, e.currentTarget as HTMLElement); } }, "🎙 Memo")
    : h("button", { class: "link note-add", dataset: { fk: "note-add-" + t.viewId }, title: "Add note (Ctrl+Shift+N)", onclick: () => openNoteEditor(t.viewId) }, "+ Note"));
  return box;
}

function noteShortcut(viewId: string) {
  const t = S.tabs.find((x: any) => x.viewId === viewId);
  if (!t) return;
  if (memoRec) { void stopMemo(true); return; }
  if (audioNotes()) void startMemo(t); else openNoteEditor(viewId);
}

const lastSeen = new Map<string, number>();
let shownView: string | null = null;
const WHERE_AFTER_MS = 30 * 60 * 1000;

function trackReturn(p: Pane, t: any) {
  if (shownView === t.viewId) return;
  const now = Date.now();
  if (shownView) lastSeen.set(shownView, now);
  shownView = t.viewId;
  const seen = lastSeen.get(t.viewId);
  if (seen === undefined || now - seen < WHERE_AFTER_MS || (!t.note && !t.memo)) return;
  showWhereWasI(p, t, now - seen);
}

function showWhereWasI(p: Pane, t: any, away: number) {
  p.root.querySelector(".where-strip")?.remove();
  const last = [...p.termHost.querySelectorAll<HTMLElement>(".msg.assistant .bubble")].pop()?.innerText.trim().replace(/\s+/g, " ") ?? "";
  const strip = h("div", { class: "where-strip", role: "status" },
    h("strong", null, "Where you were"), h("span", { class: "muted small" }, ` · away ${relTime(new Date(Date.now() - away).toISOString()).replace(" ago", "")}`),
    t.note && h("span", { class: "where-note" }, "📝 ", t.note),
    t.memo && h("button", { class: "compact", onclick: () => playMemo(t) }, `▶ Play memo (${clock(t.memo.seconds)})`),
    last && h("span", { class: "muted small where-last", title: last }, "Claude: ", last.length > 140 ? last.slice(0, 140) + "…" : last),
    h("span", { class: "grow" }),
    h("button", { class: "icon", "aria-label": "Hide", title: "Hide", onclick: () => strip.remove() }, "✕"));
  p.holds.after(strip);
  const timer = window.setTimeout(() => { if (!strip.matches(":hover, :focus-within")) strip.remove(); }, 12000);
  strip.addEventListener("mouseleave", () => { if (!document.contains(strip)) clearTimeout(timer); else setTimeout(() => { if (!strip.matches(":hover, :focus-within")) strip.remove(); }, 4000); });
}

function openNoteEditor(viewId: string) {
  const t = S.tabs.find((x: any) => x.viewId === viewId);
  if (!t) return;
  if (viewId !== activeViewId) activate(viewId);
  const p = panes.get(viewId);
  if (!p) return;
  if (noteEdit?.viewId === viewId && noteEdit.el.isConnected) { noteEdit.el.querySelector<HTMLInputElement>("input")?.focus(); return; }
  renderTitleRow(p, t);
  const inp = h("input", { class: "note-input", value: t.note ?? "", maxlength: 280, placeholder: "What am I doing here? Enter saves, Esc cancels", "aria-label": "Your note for this session", dataset: { fk: "note-" + viewId } }) as HTMLInputElement;
  let finished = false;
  const finish = async (save: boolean) => {
    if (finished) return;
    finished = true;
    noteEdit = null;
    const v = inp.value.trim();
    if (save && v !== (t.note ?? "")) await act("note", { missionId: t.missionId, note: v, viewId });
    const cur = S.tabs.find((x: any) => x.viewId === viewId);
    if (cur && panes.get(viewId)) renderTitleRow(panes.get(viewId)!, cur);
  };
  const mic = h("button", { class: "icon note-mic", title: "Speak your note: starts Windows voice typing (Win+H)", "aria-label": "Speak your note with Windows voice typing",
    onmousedown: (e: MouseEvent) => e.preventDefault(),
    onclick: async () => { inp.focus(); dictatingAt = Date.now(); const r = await call("dictate", {}); if (!r.ok) { dictatingAt = 0; toast(r.error ?? "Voice typing did not start.", "failure"); } } }, "🎤");
  const save = h("button", { class: "compact primary", onmousedown: (e: MouseEvent) => e.preventDefault(), onclick: () => finish(true) }, "Save");
  const clearBtn = t.note && h("button", { class: "compact", onmousedown: (e: MouseEvent) => e.preventDefault(), onclick: () => { inp.value = ""; finish(true); } }, "Clear");
  const el = h("div", { class: "note-edit" }, "📝", inp, mic, save, clearBtn);
  inp.addEventListener("keydown", (e) => { e.stopPropagation(); if (e.key === "Enter") { e.preventDefault(); finish(true); } else if (e.key === "Escape") { e.preventDefault(); finish(false); } });
  inp.addEventListener("blur", () => { if (Date.now() - dictatingAt < 120000) return; setTimeout(() => { if (!finished && !el.contains(document.activeElement)) finish(true); }, 150); });
  const chip = p.title.querySelector(`[data-fk="note-chip-${CSS.escape(viewId)}"]`);
  if (!chip) return;
  chip.replaceWith(el);
  noteEdit = { viewId, el };
  inp.focus();
  inp.select();
}

function changesOpen(p: Pane) { return p.side.classList.contains("peek") && !p.side.classList.contains("hidden"); }

function closeChanges(p: Pane, refocus = false) {
  p.side.classList.add("hidden");
  p.side.classList.remove("peek");
  void call("layout", { viewId: p.viewId, changesOpen: false });
  const t = S.tabs.find((x: any) => x.viewId === p.viewId);
  if (t) renderTitle(p, t);
  if (refocus) p.title.querySelector<HTMLElement>(`[data-fk="peek-${CSS.escape(p.viewId)}"]`)?.focus();
}

function narrowLayout() { return window.innerWidth < 1000; }

function openChanges(t: any) {
  const p = panes.get(t.viewId);
  if (!p) return;
  if (!changesOpen(p)) {
    p.side.classList.add("peek");
    p.side.classList.remove("hidden");
    void call("layout", { viewId: t.viewId, changesOpen: true });
    renderTitleRow(p, t);
  }
  void loadChanges(p);
}

function toggleChangesPeek(p: Pane, t: any) {
  const opening = !p.side.classList.contains("peek") || p.side.classList.contains("hidden");
  p.side.classList.toggle("peek", opening);
  if (opening && p.side.classList.contains("hidden")) { p.side.classList.remove("hidden"); call("layout", { viewId: t.viewId, changesOpen: true }); }
  renderTitleRow(p, t);
}

function renderTitle(p: Pane, t: any) {
  p.editor.applyCaps({ revise: capsOf(t.viewId).revise !== false, images: capsOf(t.viewId).images !== false });
  if (!(noteEdit && noteEdit.viewId === p.viewId && p.title.contains(noteEdit.el))) renderTitleRow(p, t);
  renderHolds(p, t);
}

const MODE_TIPS: Record<string, string> = {
  Restricted: "Claude asks every time",
  Project: "Project edits and safe commands allowed, risky actions denied. Policy-enforced, not an OS sandbox.",
  Turbo: "No permission prompts",
};

function renderTitleRow(p: Pane, t: any) {
  clear(p.title);
  const starting = isStarting(t);
  const status = tabStatus(t);
  const stateText = status.word ?? t.state;
  if (t.viewId === activeViewId) announce(`${sessionName(t)}: ${stateText}`);
  const stateTip = starting ? (t.hooks ? "Waiting for Claude Code to confirm the conversation. Nothing is sent until it does." : "Waiting for Claude Code to report in.") : t.state;
  const mirror = t.role === "Mirror";
  const busy = t.runState === "Busy";
  const multiView = S.tabs.some((x: any) => x.missionId === t.missionId && x.viewId !== t.viewId);
  const more = h("button", {
    class: "compact more", "aria-haspopup": "menu", "aria-expanded": "false", title: "Priority, waiting, handover and more", dataset: { fk: "more-" + t.viewId },
    onclick: (e: MouseEvent) => openMenu(e.currentTarget as HTMLElement, tabMenuItems(t)),
  }, "More ▾");
  put(p.title,
    h("div", { class: "tr-left" },
      h("span", { class: `state-label ${status.cls}`, title: stateTip }, stateText),
      h("button", { class: "link tr-folder", title: `Open the project folder\n${t.fullPath}`, "aria-label": `Open project folder ${t.fullPath}`, onclick: () => act("openFolder", { projectId: t.projectId }) }, ltr(simple() ? folderName(t.fullPath) : t.fullPath)),
      t.model && !simple() && h("button", { class: "link tr-model", title: "Change the model", "aria-label": `Model: ${t.model}. Change model`, onclick: () => openModelPicker(t) }, t.model),
      t.turbo && h("span", { class: "badge turbo", title: "Turbo: Claude acts without asking for permission" }, "Turbo"),
      t.priority !== "Normal" && h("span", { class: `badge ${t.priority === "Critical" ? "bad" : ""}`, title: t.priorityTip }, t.priority),
      t.activity && !simple() && h("span", { class: "activity", title: t.activity }, t.activity),
      t.waitReason && !t.queue.length && h("span", { class: "muted small wait", title: t.waitReason }, t.waitReason)),
    h("div", { class: "tr-title", title: hasTitle(t) ? t.title : "", "aria-hidden": "true" }, hasTitle(t) && !simple() ? t.title : ""),
    h("div", { class: "tr-right" },
    noteChip(t),
    h("button", { class: "changes-peek", dataset: { fk: "peek-" + t.viewId }, "aria-expanded": String(p.side.classList.contains("peek") && !p.side.classList.contains("hidden")), title: "Show or hide this session's changed files",
      onclick: () => toggleChangesPeek(p, t) }, `Changes${!simple() && changeCache.get(p.viewId)?.items.length ? ` (${changesCountText(changeCache.get(p.viewId)!)})` : ""}`),
    !simple() && h("button", { class: "live-btn", dataset: { fk: "live-" + t.viewId }, title: "Watch file changes live in a separate window (F12)", onclick: () => toggleLive(t), "aria-label": "Live changes window" }, "◧", h("span", { class: "btn-word" }, " Live changes"), h("span", { class: "btn-short" }, " Live")),
    !mirror && h("button", {
      class: "mode-cmd", dataset: { fk: "mode-" + t.viewId }, style: { display: "none" }, tabindex: -1, "aria-hidden": "true",
      onclick: () => { const anchor = p.title.querySelector<HTMLElement>(`[data-fk="more-${t.viewId}"]`); if (anchor) openMenu(anchor, [{ heading: "Permission mode" }, ...modeChoices(t)]); },
    }),
    mirror ? h("button", { class: "warn", dataset: { fk: "take-" + t.viewId }, onclick: () => act("takeControl", { viewId: t.viewId }) }, "Take control")
      : multiView && h("span", { class: "badge ok", title: "This view controls the session" }, "In control"),
    busy && !mirror && stopButton(p, t),
    t.status !== "Open" && h("button", { dataset: { fk: "reopen-" + t.viewId }, disabled: mirror, onclick: () => act("reopenMission", { missionId: t.missionId, viewId: t.viewId }) }, "Reopen"),
    more));
  if (t.viewId === activeViewId) placeToasts();
}

function stopButton(p: Pane, t: any) {
  const stop = () => act("stop", { missionId: t.missionId, edit: false, viewId: t.viewId });
  const stopEdit = async () => { const r = await act("stop", { missionId: t.missionId, edit: true, viewId: t.viewId }); if (r.ok) { await p.editor.load(r.resultId ?? undefined); p.editor.focus(); } };
  return h("span", { class: "split-btn", role: "group", "aria-label": "Stop" },
    h("button", { dataset: { fk: "stop-" + t.viewId }, onclick: stop, title: "Interrupt the current turn (Esc)" }, "Stop"),
    h("button", {
      class: "split-arrow", dataset: { fk: "stopmenu-" + t.viewId }, "aria-haspopup": "menu", "aria-expanded": "false", "aria-label": "More ways to stop", title: "More ways to stop",
      onclick: (e: MouseEvent) => openMenu(e.currentTarget as HTMLElement, [
        { label: "Stop", detail: "interrupt the current turn (Esc)", onClick: stop },
        { label: "Stop and correct my message", detail: "interrupt, then edit what you asked; waiting messages stay paused", onClick: stopEdit },
      ]),
    }, "▾"));
}

function renderHolds(p: Pane, t: any) {
  clear(p.holds);
  const usageBanner = !!(S.usage?.needsDecision?.length || S.usage?.exhausted);
  for (const hd of t.holds) {
    if (usageBanner && String(hd.kind).startsWith("usage")) continue;
    p.holds.append(h("span", { class: `hold ${hd.kind}` }, hd.text,
      hd.kind === "review" && h("button", { class: "link", onclick: () => act("clearReview", { missionId: t.missionId }) }, " Clear"),
      hd.kind === "manual-pause" && h("button", { class: "link", onclick: () => act("resumeQueue", { missionId: t.missionId, viewId: t.viewId }) }, " Resume"),
      hd.kind === "stop-edit" && t.stopEdit && h("span", { class: "muted small" },
        t.stopEdit.original ? ` · stopped: "${t.stopEdit.original}"` : " · no request was running",
        ` · ${t.stopEdit.waiting} waiting`, t.stopEdit.correctionQueued ? " · correction queued first" : ""),
      hd.kind === "stop-edit" && t.stopEdit?.draftId && h("button", { class: "link", title: "Open the correction draft", onclick: () => p.editor.load(t.stopEdit.draftId).then(() => p.editor.focus()) }, " Edit correction"),
      hd.kind === "stop-edit" && t.stopEdit?.draftId && h("button", { class: "link", title: "Keep its text as a recovered draft; the queue stays paused", onclick: () => act("stopEdit.cancel", { missionId: t.missionId, viewId: t.viewId }) }, " Cancel correction"),
      hd.kind === "stop-edit" && h("button", { class: "link", title: "Clear only the Stop & Edit pause; other holds stay", onclick: () => act("stopEdit.resume", { missionId: t.missionId, viewId: t.viewId }) }, ` Resume remaining queue${t.stopEdit ? ` (${t.stopEdit.waiting})` : ""}`),
      hd.kind === "ownership" && t.transferState !== "None" && h("button", { class: "link", onclick: () => act("reclaim", { projectId: t.projectId }) }, " Reclaim")));
  }
  for (const w of t.waitFor) p.holds.append(h("span", { class: `hold dependency ${w.satisfied ? "ok" : ""}` },
    w.tab ? `Waits for ${nameOfTab(w.tab)}${w.satisfied ? " · done" : ""}` : (w.reason ?? "Waits for unavailable work"), h("button", { class: "link", onclick: () => act("removeWait", { missionId: t.missionId, onMissionId: w.onMissionId, viewId: t.viewId }) }, " Remove")));
  if (t.pendingQuestion) p.holds.append(h("span", { class: "hold needs" }, "Claude needs your input: ", t.pendingQuestion, h("button", { class: "link", dataset: { fk: "ask-show-" + t.viewId }, title: "Go to the question and its first button", onclick: () => { if (!p.term.focusAsk()) p.term.focus(); } }, " Show")));
  if (t.stillStopping) p.holds.append(h("span", { class: "hold needs", role: "status" }, "Still stopping. Claude has not confirmed the stop; nothing more is sent until it does.",
    h("button", { class: "link", title: "Use this only if the conversation shows Claude is no longer working", onclick: () => act("confirmStopped", { missionId: t.missionId, viewId: t.viewId }) }, " Claude has stopped"),
    h("button", { class: "link danger", title: "Ends this tab's Claude Code process and its child processes only. Changes already made stay and can be reviewed; the conversation can be resumed.", onclick: () => act("stopProcess", { missionId: t.missionId, viewId: t.viewId }) }, " Force stop")));
  if (t.identityProblem) p.holds.append(h("span", { class: "hold billing" }, t.identityProblem));
  if (t.interrupted) p.holds.append(h("span", { class: "hold restart" }, t.interruptedNote ?? "Interrupted by restart"));
  if (t.suggestions?.length && !t.waitFor.length) for (const s of t.suggestions)
    p.holds.append(h("span", { class: "hold suggestion" }, `Related to ${nameOfTab(s.tab)}: ${s.reason}`, h("button", { class: "link", onclick: () => act("waitFor", { missionId: t.missionId, onMissionId: s.missionId, viewId: t.viewId }) }, " Wait for it")));
}

export function stopProcessAsk(t: any) {
  const stop = () => act("stopProcess", { missionId: t.missionId, viewId: t.viewId });
  if (t.runState !== "Busy" && t.runState !== "AwaitingInput") { void stop(); return; }
  const dlg = modal("Stop Claude while it works?", h("div", null,
    h("p", null, `“${sessionName(t)}” is in the middle of a turn. Stopping the process ends that turn now. Changes already made stay, and the conversation can be resumed.`),
    h("div", { class: "actions" },
      h("button", { class: "primary", dataset: { fk: "stopproc-keep" }, onclick: () => dlg.remove() }, "Cancel"),
      h("button", { class: "danger", dataset: { fk: "stopproc-go" }, onclick: () => { dlg.remove(); void stop(); } }, "Stop process"))));
}

async function deleteSession(t: any) {
  const r = await call("archive", { missionId: t.missionId, viewId: t.viewId });
  if (!r.ok) { toast(r.error ?? "Not deleted", "failure"); return; }
  sessionUndo(`Deleted "${sessionName(t)}".`, r.resultId ?? undefined, () => { void act("openMission", { missionId: t.missionId }); });
}

function instructionsBlock(r: any): Node {
  const d = r.data ?? { files: [], limits: [] };
  const badge: Record<string, string> = { "confirmed loaded": "ok", excluded: "", "not loaded": "bad", pending: "", detected: "", unknown: "warn" };
  return h("div", { class: "instructions" },
    h("h3", null, "Project instructions (CLAUDE.md, AGENTS.md)"),
    d.files.length === 0 ? h("p", { class: "muted small" }, "No instruction files found for this project.") :
      h("table", { class: "kv" }, ...d.files.map((f: any) => h("tr", null,
        h("td", null, h("span", { class: `badge ${badge[f.status] ?? ""}` }, f.status)),
        h("td", null, h("div", { class: "small mono" }, f.path), h("div", { class: "muted small" }, `${f.scope} · ${f.explanation}`))))),
    ...d.limits.map((l: string) => h("p", { class: "muted small" }, l)));
}

async function showDetails(t: any) {
  const r = await call<any>("missionDetails", { missionId: t.missionId });
  const d = r.data;
  if (!d) { toast(r.error ?? "Details are not available.", "failure"); return; }
  modal("Session details", h("div", null,
    h("table", { class: "kv" },
      ...[["Title", d.title], ["Project", d.project], ["Account", d.account], ["Conversation", d.conversationId ?? "not started"], ["Created", new Date(d.created).toLocaleString()], ["Last active", new Date(d.lastActive).toLocaleString()]]
        .map(([k, v]) => h("tr", null, h("th", null, k), h("td", null, v)))),
    instructionsBlock(await call<any>("instructions", { missionId: t.missionId })),
    h("h3", null, "Messages"),
    h("div", { class: "list" }, ...d.queue.map((q: any) => h("div", { class: "row" }, h("span", { class: "badge" }, queueStateLabel(q.state)), h("span", { class: "grow pre" }, q.text))))), { wide: true });
}

function renderQueue(p: Pane, t: any) {
  clear(p.queue);
  if (t.queue.length === 0) return;
  p.queue.append(h("div", { class: "q-head" }, h("strong", null, `${plural(t.queue.length, "message")} waiting`), h("span", { class: "muted small" }, t.waitReason ?? "· sends when Claude finishes")));
  t.queue.forEach((q: any, i: number) => {
    const row = h("div", { class: `q-item ${q.state}` },
      q.state !== "Approved" && h("span", { class: "badge" }, queueStateLabel(q.state)),
      h("span", { class: "grow ellipsis", title: q.preview }, q.preview));
    const mirror = t.role === "Mirror";
    if (q.state === "DeliveryUncertain") put(row,
      h("button", { disabled: mirror, dataset: { fk: "q-sent-" + q.id }, title: "Records that you saw it arrive. Its result stays unknown; nothing is sent again.", onclick: () => act("resolveDelivery", { queueId: q.id, choice: "sent", viewId: t.viewId }) }, "It was sent"),
      h("button", { disabled: mirror, dataset: { fk: "q-resend-" + q.id }, onclick: () => act("resolveDelivery", { queueId: q.id, choice: "resend", viewId: t.viewId }) }, "Send again"),
      h("button", { disabled: mirror, dataset: { fk: "q-discard-" + q.id }, onclick: () => act("resolveDelivery", { queueId: q.id, choice: "discard", viewId: t.viewId }) }, "Discard"));
    else if (["Approved", "Draft", "Blocked"].includes(q.state)) put(row,
      i > 1 && h("button", { class: "icon", disabled: mirror, dataset: { fk: "q-top-" + q.id }, title: "Move to top", "aria-label": `Move to top: ${q.preview}`, onclick: () => moveQueued(t, i, 0) }, "⤒"),
      i > 0 && h("button", { class: "icon", disabled: mirror, dataset: { fk: "q-up-" + q.id }, title: "Move up", "aria-label": `Move up: ${q.preview}`, onclick: () => moveQueued(t, i, i - 1) }, "↑"),
      i < t.queue.length - 1 && h("button", { class: "icon", disabled: mirror, dataset: { fk: "q-down-" + q.id }, title: "Move down", "aria-label": `Move down: ${q.preview}`, onclick: () => moveQueued(t, i, i + 1) }, "↓"),
      h("button", { class: "icon", disabled: mirror, dataset: { fk: "q-edit-" + q.id }, title: "Edit", "aria-label": `Edit: ${q.preview}`, onclick: () => editQueued(t, q) }, "✎"),
      h("button", { class: "icon", disabled: mirror, dataset: { fk: "q-x-" + q.id }, title: "Remove from queue", "aria-label": `Remove from queue: ${q.preview}`, onclick: async () => {
        const r = await call<any>("cancelQueued", { queueId: q.id, viewId: t.viewId });
        if (!r.ok) { toast(r.error ?? "Not removed", "failure"); return; }
        toastAction("Removed from the queue.", "Undo", () => act("restoreQueued", { queueId: q.id, viewId: t.viewId }));
      } }, "×"));
    p.queue.append(row);
  });
}

function moveQueued(t: any, from: number, to: number) {
  const ids = t.queue.map((x: any) => x.id);
  const [id] = ids.splice(from, 1);
  ids.splice(to, 0, id);
  act("reorderQueue", { missionId: t.missionId, ids, viewId: t.viewId });
}

export function queueStateLabel(state: string) {
  return state === "DeliveryUncertain" ? "delivery unknown" : state.replace(/([A-Z])/g, " $1").trim().toLowerCase();
}

async function editQueued(t: any, q: any) {
  const d = await call<any>("missionDetails", { missionId: t.missionId });
  const full = d.data?.queue?.find((x: any) => x.id === q.id)?.text;
  if (!d.ok || typeof full !== "string") {
    const retry = modal("Could not load the queued message", h("div", null,
      h("p", { role: "alert" }, d.error ?? "This message may have left the queue."),
      h("button", { class: "primary", onclick: () => { retry.remove(); void editQueued(t, q); } }, "Retry")));
    return;
  }
  const ta = h("textarea", { class: "mono", rows: 10 }) as HTMLTextAreaElement;
  ta.value = full;
  ta.setAttribute("aria-label", "Queued message");
  const dlg = modal("Edit queued message", h("div", null, ta, h("div", { class: "actions" },
    h("button", { onclick: () => (dlg as any).requestClose() }, "Cancel"),
    h("button", { class: "primary", onclick: async () => { const r = await act("editQueued", { queueId: q.id, text: ta.value, viewId: t.viewId }); if (r.ok) dlg.remove(); } }, "Save"))),
    { dirty: () => ta.value !== full });
}

const cardEdits = new Map<string, { base: string; text: string }>();

const openCards = new Set<string>();

function renderCards(p: Pane) {
  clear(p.cards);
  const mine = (S.cards ?? []).filter((c: any) => c.toMissionId === p.missionId || c.fromMissionId === p.missionId);
  for (const id of [...cardEdits.keys()]) if (!(S.cards ?? []).some((c: any) => c.id === id)) cardEdits.delete(id);
  for (const c of mine) {
    const incoming = c.toMissionId === p.missionId;
    const edit = cardEdits.get(c.id);
    if (!openCards.has(c.id) && !edit) {
      const fromName = c.fromTitle || nameOfTab(c.from);
      const toName = c.toTitle || nameOfTab(c.to);
      const who = incoming ? fromName : `To ${toName}`;
      p.cards.append(h("div", { class: `card-strip ${c.type}`, dataset: { fk: "card-strip-" + c.id } },
        h("span", { class: "cs-icon", "aria-hidden": "true" }, c.type === "warning" ? "⚠" : "✉"),
        h("button", { class: "link cs-text", title: c.text, onclick: () => { openCards.add(c.id); renderCards(p); p.cards.querySelector<HTMLElement>(`[data-fk="card-${CSS.escape(c.id)}"]`)?.focus(); } },
          h("strong", null, who + ": "), c.text),
        h("button", { class: "compact", dataset: { fk: "card-open-" + c.id }, onclick: () => { openCards.add(c.id); renderCards(p); } }, "Open"),
        h("button", { class: "icon", title: "Dismiss", "aria-label": `Dismiss the message from ${who}`, onclick: () => act("cards.dismiss", { cardId: c.id }) }, "✕")));
      continue;
    }
    const changedElsewhere = edit && edit.base !== c.text;
    const txt = h("textarea", { class: "note-text", rows: 2, "aria-label": `Message ${incoming ? `from ${c.fromTitle || nameOfTab(c.from)}` : `to ${c.toTitle || nameOfTab(c.to)}`}`, dataset: { fk: "card-" + c.id },
      oninput: (e: any) => cardEdits.set(c.id, { base: edit?.base ?? c.text, text: e.target.value }) }) as HTMLTextAreaElement;
    txt.value = edit ? edit.text : c.text;
    p.cards.append(h("div", { class: `card ${c.type}` },
      h("div", { class: "row" }, h("strong", null, `${c.type.charAt(0).toUpperCase() + c.type.slice(1)} ${incoming ? `from ${c.fromTitle || nameOfTab(c.from)}` : `for ${c.toTitle || nameOfTab(c.to)}`}`), h("span", { class: "grow" })),
      txt,
      changedElsewhere && h("div", { class: "small warn-text" }, "This message changed elsewhere while you edited it. Your text is kept; the new text is: ", c.text),
      h("div", { class: "actions" },
        h("button", { dataset: { fk: "card-x-" + c.id }, onclick: async () => { const r = await act("cards.dismiss", { cardId: c.id }); if (r.ok) cardEdits.delete(c.id); } }, "Dismiss"),
        !edit && h("button", { class: "link", onclick: () => { openCards.delete(c.id); renderCards(p); } }, "Fold"),
        h("button", { class: "primary", dataset: { fk: "card-go-" + c.id }, title: incoming ? "Puts the message in your message box so you can review it before sending." : `Opens the message for review in ${c.toTitle || nameOfTab(c.to)}.`, onclick: async (e: MouseEvent) => {
          const btn = e.currentTarget as HTMLButtonElement;
          if (btn.disabled) return;
          btn.disabled = true;
          try {
            const r = await call<any>("cards.deliver", { cardId: c.id, text: txt.value });
            if (!r.ok) {
              const clip = await call("clipboard.write", { text: txt.value });
              toast(`${r.error ?? "Not delivered"}${clip.ok ? " The message is on the clipboard." : ""}`, "failure");
              return;
            }
            cardEdits.delete(c.id);
            toast(r.message ?? "Ready", "success");
            const viewId = r.data?.viewId;
            for (let i = 0; viewId && i < 50 && !(S.tabs.some((x: any) => x.viewId === viewId) && panes.get(viewId)); i++) await new Promise((res) => setTimeout(res, 100));
            if (viewId && panes.get(viewId)) { await activate(viewId); await panes.get(viewId)?.editor.load(r.resultId ?? undefined); panes.get(viewId)?.editor.focus(); }
          } finally { btn.disabled = false; }
        } }, incoming ? "Put in my message box" : `Send to ${c.toTitle || nameOfTab(c.to)}`))));
  }
}

function renderPeers(p: Pane, t: any) {
  clear(p.peers);
  if (!t.peers?.length) return;
  p.peers.append(h("div", { class: "peers-head" }, h("strong", null, "Also in this project"),
    h("button", { class: "link", onclick: () => proposeCard(t) }, "Message a session…")));
  for (const r of t.peers) p.peers.append(h("div", { class: "peer", title: r.files.join("\n") },
    h("span", { class: "grow ellipsis" }, r.title), h("span", { class: "muted small" }, r.state)));
}

function proposeCard(t: any) {
  const target = h("select", null, ...t.peers.map((r: any) => h("option", { value: r.missionId }, r.title))) as HTMLSelectElement;
  const type = h("select", null, ...[["question", "Question"], ["warning", "Warning"], ["constraint", "Constraint"]].map(([v, x]) => h("option", { value: v }, x))) as HTMLSelectElement;
  const ta = h("textarea", { class: "mono", rows: 4, placeholder: "What should the other session know?", "aria-label": "Message" }) as HTMLTextAreaElement;
  target.setAttribute("aria-label", "To"); type.setAttribute("aria-label", "Type");
  const dlg = modal("Message another session", h("div", null, h("div", { class: "row" }, "To ", target, " as ", type), ta,
    h("p", { class: "muted small" }, "You review the message before it is delivered. Nothing is sent automatically."),
    h("div", { class: "actions" },
      h("button", { onclick: () => (dlg as any).requestClose() }, "Cancel"),
      h("button", { class: "primary", dataset: { fk: "card-propose" }, onclick: async (e: MouseEvent) => {
        const btn = e.currentTarget as HTMLButtonElement;
        if (btn.disabled) return;
        if (!ta.value.trim()) { toast("Write the message first.", "failure"); ta.focus(); return; }
        btn.disabled = true;
        try { const r = await act("cards.propose", { fromMissionId: t.missionId, toMissionId: target.value, type: type.value, text: ta.value }); if (r.ok) dlg.remove(); }
        finally { btn.disabled = false; }
      } }, "Send for review"))),
    { dirty: () => ta.value.trim() !== "" });
}

async function fillRecent(list: HTMLElement) {
  const r = await call<any>("finder.search", { query: "", filter: "all" });
  const items = (r.data?.results ?? []).filter((x: any) => x.kind === "mission" && x.canResume && x.accountId === S.activeAccountId).slice(0, 8);
  if (!list.isConnected || !items.length) return;
  list.append(...items.map((it: any) => h("button", {
    class: "recent-row", role: "listitem", title: it.fullPath,
    onclick: async () => {
      const x = await call("finder.open", { kind: it.kind, id: it.id, accountId: it.accountId, viewId: it.openViewId });
      if (!x.ok) toast(x.error ?? "Could not open", "failure"); else focusActive();
    },
  }, h("span", { class: "rr-title" }, it.title, it.userNote && h("span", { class: "rr-note" }, "📝 ", it.userNote)), h("span", { class: "rr-folder" }, ltr(it.folder)), h("span", { class: "rr-time" }, relTime(it.lastActive)))));
}

function renderWork() {
  const ids = new Set(S.tabs.map((t: any) => t.viewId));
  for (const [id, p] of panes) if (!ids.has(id)) { p.term.dispose(); p.editor.dispose(); p.root.remove(); panes.delete(id); }
  if (S.tabs.length === 0) {
    const existing = work.querySelector<HTMLElement>(".empty-work");
    const screenKey = `${S.activeAccountId ?? ""}|${audioNotes() ? "audio" : "text"}`;
    if (existing && existing.dataset.account === screenKey) return;
    existing?.remove();
    const recent = h("div", { class: "recent-list", role: "list", "aria-label": "Recent sessions" });
    work.appendChild(h("div", { class: "empty-work", dataset: { account: screenKey } },
      h("h2", null, "No open sessions"),
      h("p", null, "Resume a recent session, or start a new one in a project folder."),
      recent,
      h("div", { class: "row empty-actions" },
        h("button", { class: "primary", dataset: { fk: "empty-new" }, title: "Choose a project folder and start Claude there (Ctrl+N)", onclick: () => startSession(S, toast, focusActive) }, "New session"),
        h("button", { dataset: { fk: "empty-open" }, title: "Pick up where you left off in an earlier session (Ctrl+T)", onclick: () => openFinder(S, toast, focusActive, sessionUndo) }, "Resume session")),
      h("ul", { class: "tips" },
        h("li", null, audioNotes()
          ? "Record a memo on each session (🎙 Memo or Ctrl+Shift+N) so you know where you were when you come back."
          : "Add a note on each session (+ Note or Ctrl+Shift+N) so you know where you were when you come back.")),
      h("div", { class: "muted small" }, h("button", { class: "link", onclick: () => modal("Keyboard shortcuts", shortcutSheet(S.settings.ctrlEnterToSend)) }, "Keyboard shortcuts"))));
    void fillRecent(recent);
    return;
  }
  work.querySelector(".empty-work")?.remove();
  for (const t of S.tabs) {
    const p = ensurePane(t);
    p.root.classList.toggle("hidden", t.viewId !== activeViewId);
    if (t.viewId === activeViewId) trackReturn(p, t);
    p.term.leaseGen = t.leaseGen;
    p.editor.setMirror(t.role === "Mirror");
    p.editor.applySettings({ ctrlEnter: S.settings.ctrlEnterToSend, wrap: !!S.settings.wordWrap, fontSize: Number(S.settings.editorFontSize) || 14, checkpointSeconds: Number(S.settings.draftCheckpointSeconds) || 1.5, grammar: S.settings.grammarCheck !== false });
    p.term.isController = t.role !== "Mirror";
    p.root.classList.toggle("mirror", t.role === "Mirror");
    p.root.classList.toggle("turbo", t.turbo);
    p.term.bind(t.runId ?? null);
    p.term.setAsk(t.askId ?? null);
    let idle = p.termHost.querySelector<HTMLElement>(".term-idle");
    if (!t.runId && t.status === "Open") {
      if (!idle) {
        idle = h("div", { class: "term-idle" });
        p.termHost.appendChild(idle);
      }
      clear(idle);
      if (t.externalState && t.externalState !== "closed") idle.append(h("div", { class: "hold needs", role: "status" },
        t.externalState === "active" ? "This conversation was written to in the last few minutes: it is open in another terminal. Close it there first." : "Claude Code is running in another window and it might be this conversation.",
        h("button", { class: "link", onclick: () => act("rescan", { projectId: t.projectId }) }, " Recheck"),
        t.externalState === "uncertain" && h("button", { class: "link", title: "Confirm that this conversation is not open anywhere else. Continuing adds to its original history.", onclick: () => act("external.confirmClosed", { missionId: t.missionId, viewId: t.viewId }) }, " I closed it")));
      idle.append(h("div", null, t.interrupted ? t.interruptedNote ?? "Interrupted" : "Claude Code is not running in this tab."),
        h("div", { class: "small" }, t.queue.length ? `${plural(t.queue.length, "queued message")} will be sent when it starts and nothing holds it.` : "Starting it opens Claude in this project folder. Nothing is sent until you write."),
        h("button", { class: "primary", disabled: t.role === "Mirror", dataset: { fk: "start-" + t.viewId }, onclick: () => act("startProcess", { missionId: t.missionId, viewId: t.viewId }) }, t.interrupted ? "Restart Claude Code" : "Start Claude Code"));
    } else idle?.remove();
    if (t.viewId === activeViewId) {
      renderTitle(p, t);
      renderQueue(p, t);
      renderCards(p);
      renderPeers(p, t);
      p.term.mount(p.termHost);
    }
    p.editor.updateSendState();
  }
}

let drawerOpener: HTMLElement | null = null;

function placeDrawer() {
  drawer.style.top = `${Math.round(header.getBoundingClientRect().bottom)}px`;
}

function placeToasts() {
  const p = activeViewId ? panes.get(activeViewId) : null;
  const edge = p && !p.root.classList.contains("hidden") ? p.holds : banner.childElementCount ? banner : header;
  if (typeof edge.getBoundingClientRect !== "function") return;
  toasts.style.setProperty("--toast-top", `${Math.round(edge.getBoundingClientRect().bottom) + 8}px`);
  const column = p && !p.root.classList.contains("hidden") ? p.root.querySelector<HTMLElement>(".pane-body > .left") : null;
  const side = p && changesOpen(p) && narrowLayout() ? p.side : null;
  const right = Math.max(column ? window.innerWidth - column.getBoundingClientRect().right : 0, side ? window.innerWidth - side.getBoundingClientRect().left : 0);
  toasts.style.setProperty("--toast-right", `${Math.round(right) + 14}px`);
}

window.addEventListener("resize", () => { placeToasts(); if (!drawer.classList.contains("hidden")) placeDrawer(); });

function openDrawer() {
  drawerOpener = document.activeElement as HTMLElement | null;
  placeDrawer();
  drawer.classList.remove("hidden");
  renderDrawer();
  call("notices.read");
  header.querySelector(".bell")?.setAttribute("aria-expanded", "true");
  requestAnimationFrame(() => drawer.querySelector<HTMLElement>(".notice button, .drawer-head button")?.focus());
}

function closeDrawer() {
  if (drawer.classList.contains("hidden")) return;
  drawer.classList.add("hidden");
  header.querySelector(".bell")?.setAttribute("aria-expanded", "false");
  const back = drawerOpener?.isConnected ? drawerOpener : header.querySelector<HTMLElement>(".bell");
  drawerOpener = null;
  back?.focus();
}

function toggleDrawer() {
  if (drawer.classList.contains("hidden")) openDrawer(); else closeDrawer();
}

async function goToMission(missionId: string) {
  const t = S.tabs.find((x: any) => x.missionId === missionId);
  if (t) { activate(t.viewId); return t; }
  if (!missionId) { toast("This notification no longer points to a session.", "warn"); return null; }
  const r = await call("openMission", { missionId, start: false });
  if (!r.ok) toast(r.error ?? "That session no longer exists. Nothing was changed.", "warn");
  return null;
}

async function openFileLink(missionId: string, text: string, anchor?: HTMLElement) {
  const r = await call<any>("resolveFileLink", { missionId, text });
  const d = r.data;
  if (!d) { if (!r.ok) toast(r.error ?? "Could not open this file.", "failure"); return; }
  if (d.none) { toast(d.message); return; }
  if (d.ambiguous) {
    openMenu(anchor ?? document.body, [{ heading: "Several files have this name. Choose one:" },
      ...d.ambiguous.map((p: string) => ({ label: p, onClick: () => openFileLink(missionId, p, anchor) }))]);
    return;
  }
  if (d.choose) {
    openMenu(anchor ?? document.body, [{ heading: `${d.path}: which change?` },
      ...d.choose.map((c: any) => ({
        label: `${new Date(c.at).toLocaleTimeString()} · +${c.added} −${c.removed}${c.latest ? " · latest" : ""}${c.attribution === "confirmed" ? "" : " · possibly this session"}`,
        onClick: () => openChange(c.id, missionId),
      }))]);
  }
}

function noticeAction(n: any, anchor?: HTMLElement) {
  const action: string = n.action ?? "";
  const [kind, arg] = action.split(":");
  const rest = action.slice(kind.length + 1 + (arg?.length ?? 0) + 1);
  switch (kind) {
    case "open": case "draft": goToMission(arg); break;
    case "delivery": {
      const t = S.tabs.find((x: any) => (x.queue ?? []).some((q: any) => q.id === arg));
      goToMission(t?.missionId ?? n.missionId).then(() => requestAnimationFrame(() => document.querySelector<HTMLElement>(`[data-fk="q-sent-${arg}"]`)?.focus()));
      break;
    }
    case "changes": goToMission(arg).then((t) => { if (t) openChanges(t); }); break;
    case "file": if (rest) openFileLink(arg, rest, anchor); break;
    case "coordinate": {
      const other = S.tabs.find((x: any) => x.missionId === rest);
      const otherName = other ? `“${sessionName(other)}”` : "the other session";
      openMenu(anchor ?? document.body, [
        { label: `Go to ${otherName} (the first writer)`, onClick: () => goToMission(rest) },
        { label: `Review the changes in ${otherName}`, onClick: () => goToMission(rest).then((t) => { if (t) openChanges(t); }) },
        { label: `Make this session wait for ${otherName}`, onClick: () => act("waitFor", { missionId: arg, onMissionId: rest }) },
        { label: "Go to the waiting session", onClick: () => goToMission(arg) },
      ]);
      return;
    }
    case "handover-open": call("handover.open", { projectId: arg }); break;
    case "reclaim": act("reclaim", { projectId: arg }); break;
    case "retry-start": act("retryStart", { missionId: arg }); break;
    case "recheck-provider": act("provider.recheck"); break;
    case "restore-recover": {
      const d = modal("Interrupted restore", h("div", null,
        h("p", null, "Finish puts the remaining files to the restored version. Undo puts the restored files back as they were. Files someone else changed since are never touched."),
        h("div", { class: "actions" },
          h("button", { onclick: () => d.remove() }, "Later"),
          h("button", { onclick: async () => { const r = await act("restore.recover", { journalId: arg, finish: false }); if (r.ok) { toast(r.message ?? "Undone", "success"); d.remove(); } } }, "Undo the partial restore"),
          h("button", { class: "primary", onclick: async () => { const r = await act("restore.recover", { journalId: arg, finish: true }); if (r.ok) { toast(r.message ?? "Finished", "success"); d.remove(); } } }, "Finish restore"))));
      break;
    }
    case "finder": openFinder(S, toast, focusActive, sessionUndo); break;
    case "usage-decision": closeDrawer(); break;
    case "settings": openSettings(S, toast, arg === "components" ? "Components" : arg === "storage" ? "Storage" : undefined); break;
    case "accounts": openSettings(S, toast, "Accounts"); break;
    case "recovery": {
      closeDrawer();
      recoveryKeptPaused = "";
      renderBanners();
      requestAnimationFrame(() => banner.querySelector<HTMLElement>('[data-fk="recovery-resume"]')?.focus());
      break;
    }
    case "grants": if (S.tabs.some((t: any) => t.projectId === arg)) openGrants(() => S, arg, toast); else toast("Open a tab of that project first.", "warn"); break;
    case "": break;
    default: toast("This notification's action is no longer available. Nothing was changed.", "warn"); break;
  }
  if (!n.actionable) call("notices.resolve", { id: n.id });
}

function renderDrawer() {
  clear(drawer);
  const clearable = (S.notices ?? []).filter((n: any) => n.resolved || !n.actionable);
  const many = (S.accounts ?? []).length > 1;
  drawer.append(h("div", { class: "drawer-head" }, h("strong", null, "Notifications"), h("span", { class: "grow" }),
    clearable.length > 0 && h("button", { class: "link", dataset: { fk: "clear-all" }, title: "Remove every notification and its history, for all accounts. Decisions still waiting stay.",
      onclick: async () => {
        const r = await call<any>("notices.clear");
        toast(r.ok ? r.message ?? "Cleared." : r.error ?? "Notifications could not be cleared. Try again.", r.ok ? "success" : "failure");
      } }, "Clear all"),
    h("button", { class: "icon", dataset: { fk: "drawer-close" }, "aria-label": "Close notifications", onclick: closeDrawer }, "×")));
  const list = h("div", { class: "notices" });
  if (!S.notices?.length) list.append(h("div", { class: "empty" }, "Nothing needs you."));
  for (const n of S.notices ?? []) {
    const owner = (S.accounts ?? []).find((a: any) => a.id === n.accountId);
    const mine = !n.accountId || n.accountId === S.activeAccountId;
    list.append(h("div", { class: `notice ${n.kind} ${n.resolved ? "resolved" : ""}` },
      h("div", { class: "row" }, h("strong", null, n.headline, n.count > 1 ? ` ×${n.count}` : ""), h("span", { class: "grow" }), h("span", { class: "muted small", title: new Date(n.created).toLocaleString() }, relTime(n.created))),
      many && owner && h("div", { class: "notice-account small", style: { "--acc": owner.color }, title: owner.email ?? "" }, h("span", { class: "acc-dot", "aria-hidden": "true" }), owner.alias),
      h("div", null, n.sentence),
      n.detail && h("details", null, h("summary", null, "Details"), h("pre", { class: "small" }, n.detail)),
      h("div", { class: "actions" },
        n.actionLabel && !n.resolved && mine && h("button", { class: "primary", dataset: { fk: "n-go-" + n.id }, onclick: (e: MouseEvent) => noticeAction(n, e.currentTarget as HTMLElement) }, n.actionLabel),
        n.actionLabel && !n.resolved && !mine && owner && h("span", { class: "muted small" }, `Switch to ${owner.alias} to act on this.`),
        !n.resolved && h("button", { dataset: { fk: "n-x-" + n.id }, onclick: () => act("notices.resolve", { id: n.id }) }, "Dismiss"))));
  }
  drawer.append(list);
}

let onboardingRoot: HTMLElement | null = null;
let lastHostView: string | null = null;
let pendingHostView: string | null = null;

const FOCUS_ZONES = () => [...(onboardingRoot ? [onboardingRoot] : []), header, tabsBar, banner, drawer, ...[...panes.values()].flatMap((p) => [p.title, p.holds, p.cards, p.queue, p.changes])];
const FOCUSABLE_SEL = "button, input, select, textarea, [tabindex]";

function captureFocus() {
  const el = document.activeElement as HTMLElement | null;
  if (!el || el === document.body) return null;
  const zone = FOCUS_ZONES().find((z) => z.contains(el));
  if (!zone) return null;
  const input = el as HTMLInputElement;
  const sel = typeof input.selectionStart === "number" ? [input.selectionStart, input.selectionEnd] as [number | null, number | null] : null;
  if (el.dataset.fk) return { zone, key: el.dataset.fk, index: -1, sel };
  return { zone, key: "", index: [...zone.querySelectorAll<HTMLElement>(FOCUSABLE_SEL)].indexOf(el), sel };
}

function restoreFocus(f: ReturnType<typeof captureFocus>) {
  if (!f) return;
  const now = document.activeElement;
  if (now && now !== document.body && now.isConnected) return;
  const el = f.key ? f.zone.querySelector<HTMLElement>(`[data-fk="${CSS.escape(f.key)}"]`)
    : f.index >= 0 ? f.zone.querySelectorAll<HTMLElement>(FOCUSABLE_SEL)[f.index] ?? null : null;
  if (!el || el.offsetParent === null) return;
  el.focus({ preventScroll: true });
  if (f.sel && f.sel[0] !== null) try { (el as HTMLInputElement).setSelectionRange(f.sel[0], f.sel[1]); } catch { }
}

let wasNarrow = narrowLayout();
document.body.classList.toggle("narrow", wasNarrow);
window.addEventListener("resize", () => {
  const n = narrowLayout();
  if (n === wasNarrow) return;
  wasNarrow = n;
  document.body.classList.toggle("narrow", n);
  renderAll();
});

function renderAll() {
  if (!S) return;
  const focus = captureFocus();
  renderAllInner();
  placeToasts();
  restoreFocus(focus);
}

function renderAllInner() {
  applyTheme();
  if (overview) drawOverview();
  if (!S.activeAccountId || S.onboarding) {
    header.classList.add("hidden"); tabsBar.classList.add("hidden"); work.classList.add("hidden");
    if (!onboardingRoot) { onboardingRoot = h("div", { class: "onboarding-host" }); app.appendChild(onboardingRoot); }
    renderOnboarding(onboardingRoot, S, toast);
    return;
  }
  onboardingRoot?.remove();
  onboardingRoot = null;
  header.classList.remove("hidden"); tabsBar.classList.remove("hidden"); work.classList.remove("hidden");
  const hostView = S.activeViewId ?? null;
  if (hostView && hostView !== lastHostView && S.tabs.some((t: any) => t.viewId === hostView)) {
    if (pendingHostView === null || pendingHostView === hostView) activeViewId = hostView;
    if (pendingHostView === hostView) pendingHostView = null;
  }
  lastHostView = hostView;
  if (!activeViewId || !S.tabs.some((t: any) => t.viewId === activeViewId)) activeViewId = hostView ?? S.tabs[0]?.viewId ?? null;
  renderHeader();
  renderTabs();
  renderBanners();
  renderWork();
  if (!drawer.classList.contains("hidden")) { placeDrawer(); renderDrawer(); }
}

on("state", (m) => {
  const prevAccount = S?.activeAccountId;
  const prevLearn = S?.settings?.learnPhrases;
  S = m.data;
  trackFinish(S?.tabs);
  syncAssist(prevAccount, prevLearn);
  if (prevAccount && prevAccount !== S.activeAccountId) {
    for (const p of panes.values()) { p.term.dispose(); p.editor.dispose(); p.root.remove(); }
    panes.clear();
    activeViewId = null;
    lastHostView = null;
    pendingHostView = null;
    cardEdits.clear();
    autoResumeChoice.clear();
  }
  if (!S.activeAccountId && panes.size) {
    for (const p of panes.values()) { p.term.dispose(); p.editor.dispose(); p.root.remove(); }
    panes.clear();
    activeViewId = null;
  }
  renderAll();
});
on("out", (m) => { for (const p of panes.values()) p.term.output(m.runId, m.first ?? m.seq, m.seq, m.lens, m.data); });
on("exit", (m) => { for (const p of panes.values()) p.term.exited(m.runId, m.code); });
const LOUD_NOTICES = new Set(["failure", "safety", "usage", "denied", "update"]);
on("toast", (m) => {
  if (!LOUD_NOTICES.has(m.notice.kind) && !m.notice.actionable) { renderHeader(); return; }
  toast(`${m.notice.headline}: ${m.notice.sentence}`, m.notice.kind);
});
on("change", () => { const p = activeViewId ? panes.get(activeViewId) : null; if (p) loadChanges(p); });
on("draftChanged", () => {  });
let lastInteraction = Date.now();
for (const ev of ["keydown", "pointerdown", "pointermove", "wheel", "scroll", "input"]) window.addEventListener(ev, () => { lastInteraction = Date.now(); }, { capture: true, passive: true });
let pendingNav: { viewId: string; el: HTMLElement; timer: number } | null = null;
export function busyReason(): string | null {
  if (document.hidden) return "the app is minimized or hidden";
  if (!document.hasFocus()) return "another window is in front";
  if (document.querySelector(".modal, .menu, .ctx-menu")) return "a dialog is open";
  if (document.querySelector(".dragging, body.resizing")) return "you are resizing";
  const sel = window.getSelection();
  if (sel && !sel.isCollapsed && sel.toString().trim().length > 0) return "you are selecting text";
  const a = document.activeElement as HTMLElement | null;
  if (a && (a.isContentEditable || a.tagName === "TEXTAREA" || a.tagName === "INPUT" || a.closest?.(".cm-editor, .xterm"))) {
    if (Date.now() - lastInteraction < 1500) return "you are typing";
  }
  return null;
}
on("navigate", (m) => {
  const t = S?.tabs.find((x: any) => x.missionId === m.missionId);
  if (!t || t.viewId === activeViewId) return;
  if (pendingNav) { clearInterval(pendingNav.timer); pendingNav.el.remove(); pendingNav = null; }
  const idle = Math.max(0, Number(S.settings.idleNavigateSeconds) || 0);
  const status = h("span", { class: "muted small" });
  const finish = () => { if (pendingNav) { clearInterval(pendingNav.timer); pendingNav.el.remove(); pendingNav = null; } };
  const el = h("div", { class: "toast info", role: "status" }, m.message, " ", status, " ",
    h("button", { class: "link", onclick: () => { finish(); activate(t.viewId); } }, idle > 0 ? "Go now" : `Go to ${sessionName(t)}`),
    h("button", { class: "link", onclick: finish }, "Dismiss"));
  toasts.append(el);
  const started = Date.now();
  const timer = window.setInterval(() => {
    if (!S?.tabs.some((x: any) => x.viewId === t.viewId) || activeViewId === t.viewId) { finish(); return; }
    if (idle === 0) return;
    const quietFor = (Date.now() - Math.max(lastInteraction, started)) / 1000;
    const why = busyReason();
    if (why) { status.textContent = `· waiting because ${why}`; return; }
    const left = Math.ceil(idle - quietFor);
    if (left > 0) { status.textContent = `· switching to ${sessionName(t)} in ${left}s`; return; }
    finish();
    activate(t.viewId);
  }, 500);
  pendingNav = { viewId: t.viewId, el, timer };
});
on("flushDrafts", async (m) => {
  const saved = await Promise.all([...panes.values()].map((p) => p.editor.saveBeforeLeaving().catch(() => false)));
  call("drafts.flushed", { token: m.token, ok: saved.every(Boolean) && [...panes.values()].every(p => p.editor.textStored) });
});

on("command", (m) => {
  if (m.name === "finder") openFinder(S, toast, focusActive, sessionUndo);
  else if (m.name === "settings") openSettings(S, toast);
  else if (m.name === "activity") toggleDrawer();
  else if (m.name === "nextNeeds") nextNeeding();
  else if (m.name === "openMission") { const t = (S?.tabs ?? []).find((x: any) => x.missionId === m.missionId); if (t) activate(t.viewId); }
  else if (m.name === "newSession" && typeof m.path === "string") void startSession(S, toast, focusActive, m.path);
  else if (m.name === "exiting") { document.body.append(h("div", { class: "exiting" }, "Stopping sessions safely…")); }
});

let overlayClosedAt = 0;
export const ESC_STOP_GUARD_MS = 800;

function escOwnedByControl() {
  const ae = document.activeElement as HTMLElement | null;
  return !!document.querySelector(".cm-tooltip-autocomplete") || !!document.querySelector(".sel-bar:not([hidden])") || !!document.querySelector(".ctx-menu")
    || !!ae?.closest(".cm-editor")?.querySelector(".cm-phrase-ghost")
    || (!!ae && (ae.tagName === "INPUT" || ae.tagName === "TEXTAREA" || ae.tagName === "SELECT"));
}

window.addEventListener("keydown", (e) => {
  if (e.isComposing) return;
  const ctrl = e.ctrlKey || e.metaKey;
  if (e.key === "Escape") {
    if ((document.activeElement as HTMLElement | null)?.closest(".ctx-menu")) { overlayClosedAt = Date.now(); return; }
    const sf = document.activeElement as HTMLInputElement | null;
    if (sf?.matches(".settings-pane input[type=number], .alias-edit input")) return;
    if (sf?.tagName === "INPUT" && sf.type === "search" && sf.value) { sf.value = ""; sf.dispatchEvent(new Event("input", { bubbles: true })); e.preventDefault(); e.stopPropagation(); return; }
    const top = [...document.querySelectorAll<HTMLElement>(".modal-backdrop")].pop();
    if (top) { overlayClosedAt = Date.now(); (top as any).requestClose ? (top as any).requestClose() : top.remove(); e.preventDefault(); e.stopPropagation(); return; }
    if (!drawer.classList.contains("hidden")) { overlayClosedAt = Date.now(); closeDrawer(); e.preventDefault(); e.stopPropagation(); return; }
    const t = activeTab();
    const p = t ? panes.get(t.viewId) : null;
    if (p && changesOpen(p) && !document.querySelector(".ctx-menu") && (p.side.contains(document.activeElement) || document.activeElement === document.body)) {
      overlayClosedAt = Date.now(); closeChanges(p, true); e.preventDefault(); e.stopPropagation(); return;
    }
    if (memoRec && !escOwnedByControl()) { void stopMemo(true); e.preventDefault(); e.stopPropagation(); return; }
    const ownEsc = escOwnedByControl();
    if (!e.defaultPrevented && !ownEsc && t && p && !document.querySelector(".ctx-menu") && t.role !== "Mirror" && (t.runState === "Busy" || t.runState === "AwaitingInput")
      && Date.now() - overlayClosedAt > ESC_STOP_GUARD_MS
      && (p.editor.hasFocus() || p.term.el.contains(document.activeElement) || document.activeElement === document.body)) {
      e.preventDefault();
      act("stop", { missionId: t.missionId, edit: false, viewId: t.viewId });
      return;
    }
  }
  if (ctrl && !e.shiftKey && !e.altKey && e.key === " " && !e.repeat && !document.querySelector(".modal-backdrop") && nextNeeding()) { e.preventDefault(); e.stopPropagation(); return; }
  if (e.altKey && !ctrl && !e.shiftKey && e.key.toLowerCase() === "z" && pendingUndo) { const u = pendingUndo; pendingUndo = null; u.fn(); e.preventDefault(); return; }
  if (!e.defaultPrevented && (!(e.target as HTMLElement)?.closest?.("input, textarea, [contenteditable=true]") || ((e.target as HTMLInputElement).matches?.(".finder input[type=search]") && !(e.target as HTMLInputElement).value)) && ctrl && !e.altKey && !e.shiftKey && e.key.toLowerCase() === "z" && pendingUndo) { const u = pendingUndo; pendingUndo = null; u.fn(); e.preventDefault(); e.stopPropagation(); return; }
  if (document.querySelector(".modal-backdrop")) {
    if (ctrl && (e.key === "Tab" || /^[1-9wtk]$/i.test(e.key) || (e.shiftKey && e.key.toLowerCase() === "s"))) { e.preventDefault(); e.stopPropagation(); }
    return;
  }
  if (!ctrl || e.repeat || !S?.activeAccountId) return;
  const tabs = S.tabs;
  const idx = tabs.findIndex((t: any) => t.viewId === activeViewId);
  const k = e.key.toLowerCase();
  if (k === "t" && e.shiftKey) { act("reopenClosed"); e.preventDefault(); }
  else if (k === "n" && e.shiftKey) { if (activeViewId) noteShortcut(activeViewId); e.preventDefault(); e.stopPropagation(); }
  else if (k === "o" && e.shiftKey) { openOverview(); e.preventDefault(); e.stopPropagation(); }
  else if (k === "s" && e.shiftKey) { const t = activeTab(); if (t) saveCheckpoint(t.missionId, toast, t.viewId); e.preventDefault(); e.stopPropagation(); }
  else if (k === "n" && !e.altKey) { e.preventDefault(); void startSession(S, toast, focusActive, activeTab()?.fullPath); }
  else if (k === "t" || k === "k") { openFinder(S, toast, focusActive, sessionUndo); e.preventDefault(); }
  else if (k === "w") { if (activeViewId) smartClose(activeViewId); e.preventDefault(); }
  else if (e.shiftKey && (e.key === "ArrowLeft" || e.key === "ArrowRight") && (e.target as HTMLElement)?.closest?.(".tab")) {
    const focused = (e.target as HTMLElement).closest<HTMLElement>(".tab");
    const idx = tabs.findIndex((t: any) => "tab-" + t.viewId === focused?.dataset.fk);
    if (idx < 0) return;
    const to = idx + (e.key === "ArrowLeft" ? -1 : 1);
    if (to >= 0 && to < tabs.length) {
      const ids = tabs.map((x: any) => x.viewId);
      [ids[idx], ids[to]] = [ids[to], ids[idx]];
      void act("reorder", { viewIds: ids });
    }
    e.preventDefault();
  }
  else if (e.key === "Tab" && tabs.length) { const n = (idx + (e.shiftKey ? -1 : 1) + tabs.length) % tabs.length; activate(tabs[n].viewId); e.preventDefault(); }
  else if (/^[1-9]$/.test(e.key)) { const t = tabs[Number(e.key) - 1]; if (t) activate(t.viewId); e.preventDefault(); }
}, true);

window.addEventListener("keydown", (e) => {
  if (document.querySelector(".modal-backdrop")) return;
  const t = S.tabs.find((x: any) => x.viewId === activeViewId);
  if (!t) return;
  if (e.key === "F12" || (e.ctrlKey && e.shiftKey && e.key.toLowerCase() === "i")) { e.preventDefault(); void toggleLive(t); }
  else if (e.key === "F2" && !(e.target as HTMLElement)?.closest?.("input, textarea, .cm-editor")) {
    const el = document.querySelector<HTMLElement>(`[data-fk="tab-${t.viewId}"]`);
    if (el) { e.preventDefault(); renameTab(el, t); }
  }
});

window.addEventListener("keydown", (e) => {
  if (e.key !== "F6" || document.querySelector(".modal-backdrop")) return;
  const p = activeViewId ? panes.get(activeViewId) : null;
  if (!p) return;
  e.preventDefault();
  if (p.editor.hasFocus()) p.term.focus(); else p.editor.focus();
});

document.addEventListener("focusin", () => {
  const p = activeViewId ? panes.get(activeViewId) : null;
  if (!p) return;
  p.root.classList.toggle("focus-editor", p.editor.hasFocus());
  p.root.classList.toggle("focus-term", p.term.el.contains(document.activeElement));
});

setInterval(() => { for (const t of S?.tabs ?? []) if (t.role !== "Mirror" && panes.has(t.viewId)) send("heartbeat", { viewId: t.viewId }); }, 5000);
matchMedia("(prefers-color-scheme: dark)").addEventListener("change", applyTheme);

(async () => {
  const r = await call<any>("state");
  if (r.ok && r.data) { S = r.data; syncAssist(undefined, undefined); renderAll(); }
})();

let spellingKey = "";
let wordsMission = "";
const projectWordCache = new Map<string, string[]>();

async function patchSpelling(patch: Record<string, unknown>, done: string) {
  const r = await call("settings.update", { patch });
  if (!r.ok) { toast(r.error ?? "Not saved", "failure"); return; }
  Object.assign(S.settings, patch);
  syncAssist(S.activeAccountId, S.settings.learnPhrases);
  activePane()?.editor.notify(done);
}

function activePane() { return activeViewId ? panes.get(activeViewId) ?? null : null; }

spellingHost.current = {
  addWord: (word) => {
    const list: string[] = S.settings.spellingWords ?? [];
    if (list.includes(word)) return;
    void patchSpelling({ spellingWords: [...list, word] }, `Added “${word}” to your dictionary`);
  },
  ignoreEverywhere: (signature) => {
    const list: string[] = S.settings.ignoredIssues ?? [];
    if (list.includes(signature)) return;
    void patchSpelling({ ignoredIssues: [...list, signature].slice(-2000) }, "Ignored everywhere · undo in Settings › Spelling");
  },
  disableRule: (rule) => {
    const list: string[] = S.settings.disabledGrammarRules ?? [];
    if (list.includes(rule)) return;
    void patchSpelling({ disabledGrammarRules: [...list, rule] }, "Rule turned off · turn it back on in Settings › Spelling");
  },
  notify: (text) => activePane()?.editor.notify(text),
};

async function loadProjectWords(missionId: string) {
  if (!projectWordCache.has(missionId)) {
    const r = await call<string[]>("grammar.projectWords", { missionId });
    projectWordCache.set(missionId, r.ok && Array.isArray(r.data) ? r.data : []);
  }
  if (wordsMission !== missionId) return;
  setSpelling({ projectWords: projectWordCache.get(missionId) ?? [] });
  refreshAllIssues();
}

function syncAssist(prevAccount: string | undefined, prevLearn: boolean | undefined) {
  assistConfig.phrases = S?.settings?.learnPhrases !== false;
  assistConfig.grammar = S?.settings?.grammarCheck !== false;
  const st = S?.settings ?? {};
  const key = JSON.stringify([st.spellingWords, st.ignoredIssues, st.disabledGrammarRules, st.autoCorrect, assistConfig.grammar, st.spellingDialect]);
  if (key !== spellingKey) {
    spellingKey = key;
    setSpelling({ words: st.spellingWords ?? [], ignored: st.ignoredIssues ?? [], disabledRules: st.disabledGrammarRules ?? [], autoCorrect: st.autoCorrect !== false, dialect: st.spellingDialect ?? "american" });
    refreshAllIssues();
  }
  const mission = activeTab()?.missionId ?? "";
  if (assistConfig.grammar && mission && mission !== wordsMission) { wordsMission = mission; void loadProjectWords(mission); }
  if (!assistConfig.phrases) setPhrases([]);
  else if (prevAccount !== S?.activeAccountId || prevLearn !== S?.settings?.learnPhrases) void loadPhrases();
}
