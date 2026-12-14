import { call, on, send } from "./bridge";
import { h, clear, put, relTime, until, localTime, openMenu, MenuEntry } from "./dom";
import { TerminalView, setTerminalTheme } from "./terminal";
import { PromptEditor, modal } from "./editor";
import { openFinder, openSettings, openAddAccount, openHandover, openTransfer, renderOnboarding, confirmTurbo, shortcutSheet, accountWho, weeklyMeter, openGrants, openRestoreSet } from "./dialogs";

let S: any = null;
let activeViewId: string | null = null;

interface Pane {
  viewId: string; missionId: string; root: HTMLElement; title: HTMLElement; holds: HTMLElement; termHost: HTMLElement;
  edHost: HTMLElement; queue: HTMLElement; cards: HTMLElement; side: HTMLElement; changes: HTMLElement; peers: HTMLElement;
  term: TerminalView; editor: PromptEditor; changeScope: "session" | "project"; editingTitle: boolean;
}
const panes = new Map<string, Pane>();

const app = document.getElementById("app")!;
const header = h("header", { class: "top" });
const tabsBar = h("div", { class: "tabs", role: "tablist" });
const banner = h("div", { class: "banners" });
const work = h("main", { class: "work" });
const toasts = h("div", { class: "toasts", "aria-live": "polite" });
const drawer = h("aside", { class: "drawer hidden", "aria-label": "Notifications" });
app.append(header, tabsBar, banner, work, drawer, toasts);

// ------------------------------------------------------------------ utilities

function toast(text: string, kind = "info") {
  const t = h("div", { class: `toast ${kind}` }, text);
  toasts.appendChild(t);
  setTimeout(() => t.remove(), kind === "failure" ? 9000 : 4500);
}

/** Toast with one action button (e.g. Undo). Stays longer so there is time to use it. */
function toastAction(text: string, label: string, fn: () => void) {
  const el = h("div", { class: "toast success" }, text, " ",
    h("button", { class: "link", onclick: () => { el.remove(); fn(); } }, label));
  toasts.appendChild(el);
  setTimeout(() => el.remove(), 15000);
}

async function act(name: string, args: Record<string, unknown> = {}, okText?: string) {
  const r = await call(name, args);
  if (!r.ok) toast(r.error ?? "Action failed", "failure");
  else if (okText || r.message) toast(okText ?? r.message!, "success");
  return r;
}

/** Keeps leading punctuation in place inside left-truncating (rtl) labels. */
const ltr = (s: string) => "\u200E" + s + "\u200E";

const activeTab = () => S?.tabs?.find((t: any) => t.viewId === activeViewId) ?? null;

let lastHostTheme = "";
function applyTheme() {
  const theme = S?.settings?.theme ?? "system";
  const dark = theme === "dark" || theme === "contrast" || (theme === "system" && matchMedia("(prefers-color-scheme: dark)").matches);
  const applied = theme === "contrast" ? "contrast" : dark ? "dark" : "light";
  document.documentElement.dataset.theme = applied;
  setTerminalTheme(applied);
  if (applied !== lastHostTheme) { lastHostTheme = applied; send("theme", { theme: applied }); }
  document.documentElement.classList.toggle("reduced-motion", !!S?.settings?.reducedMotion);
}

// ------------------------------------------------------------------ header

function usageBar(label: string, pct: number | null | undefined, band: string, reset: string | null | undefined, title: string) {
  const v = pct ?? null;
  return h("div", { class: `usage ${band}`, title, tabindex: 0 },
    h("span", { class: "u-label" }, label),
    h("span", { class: "u-bar" }, h("span", { class: "u-fill", style: { width: `${Math.min(100, v ?? 0)}%` } })),
    h("span", { class: "u-val" }, v === null ? "—" : `${Math.round(v)}%`),
    reset && h("span", { class: "u-reset", title: `Resets ${new Date(reset).toLocaleString()}` }, label === "5h" ? until(reset) : localTime(reset)));
}

// Account switcher: shows the active account's alias + full email; the menu lists every account with its email and
// weekly quota. The menu lives on <body> so state re-renders of the header don't close it.
let accMenu: HTMLElement | null = null;

function closeAccMenu() { accMenu?.remove(); accMenu = null; }

function openAccMenu(anchor: HTMLElement) {
  closeAccMenu();
  const r = anchor.getBoundingClientRect();
  const item = (a: any) => h("div", {
    class: `acc-item ${a.id === S.activeAccountId ? "on" : ""}`, role: "menuitemradio", tabindex: 0, "aria-checked": a.id === S.activeAccountId,
    title: `${a.alias} — ${accountWho(a)}`,
    onclick: async () => { closeAccMenu(); if (a.id !== S.activeAccountId) await act("accounts.switch", { accountId: a.id }); },
    onkeydown: (e: KeyboardEvent) => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); (e.currentTarget as HTMLElement).click(); } },
  },
    h("span", { class: "acc-stripe", style: { background: a.color } }),
    h("div", { class: "acc-names" },
      h("span", { class: "acc-alias" }, a.alias, a.id === S.activeAccountId && h("span", { class: "muted small" }, "  ✓ active"),
        a.attention > 0 && h("span", { class: "badge warn", style: { marginLeft: "6px" } }, `${a.attention} need you`)),
      h("span", { class: "acc-email" }, accountWho(a))),
    weeklyMeter(a));
  accMenu = h("div", { class: "acc-menu", role: "menu", onkeydown: (e: KeyboardEvent) => { if (e.key === "Escape") { e.stopPropagation(); closeAccMenu(); } }, style: { position: "fixed", top: `${r.bottom + 6}px`, left: `${r.left}px` } },
    ...S.accounts.map(item),
    h("div", { class: "sep" }),
    h("button", { class: "menu-btn", onclick: () => { closeAccMenu(); openAddAccount(S, toast); } }, "+ Add account…"),
    h("button", { class: "menu-btn", onclick: () => { closeAccMenu(); openSettings(S, toast, "Accounts"); } }, "Manage accounts…"));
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
    class: "acc-switch", "aria-haspopup": "menu", title: acc ? `${acc.alias} — ${accountWho(acc)}\nClick to switch account` : "Choose account",
    style: acc ? { "--acc": acc.color } : undefined,
    onclick: (e: MouseEvent) => { if (accMenu) closeAccMenu(); else openAccMenu(e.currentTarget as HTMLElement); },
  },
    h("span", { class: "acc-names" },
      h("span", { class: "acc-alias" }, acc?.alias ?? "No account"),
      acc && h("span", { class: "acc-email" }, accountWho(acc))),
    attention > 0 && h("span", { class: "badge warn", title: "Other accounts need attention" }, String(attention)),
    h("span", { class: "acc-caret" }, "▾"));
}

function renderHeader() {
  clear(header);
  header.append(h("img", { src: "icon.png", class: "logo", alt: "" }), accountSwitcher());
  const u = S.usage;
  if (u) {
    if (u.kind === "api") header.append(h("div", { class: "usage api", title: "API usage is billed per request" }, h("span", { class: "u-label" }, "API spend"), h("span", { class: "u-val" }, u.costUsd != null ? `$${u.costUsd.toFixed(2)}` : "—")));
    else header.append(
      usageBar("5h", u.fiveHourPct, u.band5, u.fiveHourReset, "Five-hour session window"),
      usageBar("Week", u.weeklyPct, u.bandW, u.weeklyReset, "Weekly allowance"));
    header.append(h("span", { class: "muted small", title: u.observedAt ? new Date(u.observedAt).toLocaleString() : "No reading yet" },
      u.observedAt ? (u.stale ? `stale · ${relTime(u.observedAt)}` : relTime(u.observedAt)) : "no reading yet"));
    const t = activeTab();
    if (t?.context != null) header.append(h("span", { class: "muted small" }, `Context ${Math.round(t.context)}%`));
  }
  header.append(h("span", { class: "grow" }));
  const others = (S.others ?? []).filter((o: any) => o.running + o.waiting + o.attention > 0);
  for (const o of others)
    header.append(h("button", { class: "other", title: `${o.alias} — ${accountWho(o)}\nActivity in another account (details stay private until you switch)`, onclick: () => act("accounts.switch", { accountId: o.id }) },
      h("span", { class: "acc-dot", style: { background: o.color } }), `${o.alias}: ${o.running} running${o.waiting ? ` · ${o.waiting} waiting` : ""}${o.attention ? ` · ${o.attention} need you` : ""}`,
      o.weeklyPct != null && h("span", { class: "muted" }, `· week ${Math.round(o.weeklyPct)}%`)));
  const isDark = document.documentElement.dataset.theme !== "light";
  header.append(
    h("button", { class: "icon-btn theme-toggle", title: isDark ? "Switch to light theme" : "Switch to dark theme", "aria-label": "Toggle theme",
      onclick: () => call("settings.update", { patch: { theme: isDark ? "light" : "dark" } }) }, isDark ? "☀" : "☾"),
    h("button", { class: "icon-btn", title: "Search sessions (Ctrl+K)", "aria-label": "Search sessions", onclick: () => openFinder(S, toast, focusActive) }, "⌕"),
    h("button", { class: "icon-btn bell", title: "Notifications", "aria-label": `Notifications, ${S.unread} unread`, onclick: toggleDrawer }, "🔔", S.unread > 0 && h("span", { class: "count" }, String(S.unread))),
    h("button", { class: "icon-btn", title: "Settings", "aria-label": "Settings", onclick: () => openSettings(S, toast) }, "⚙"));
}

// ------------------------------------------------------------------ tabs

function stateClass(t: any) {
  if (t.pendingQuestion || t.runState === "AwaitingInput") return "needs";
  if (t.runState === "Busy") return "busy";
  if (t.holds?.length) return "held";
  if (t.status !== "Open") return "done";
  return "idle";
}

/** Stable soft color per project so tabs of different folders are easy to tell apart. */
const PROJECT_COLORS = ["#6aa5ec", "#6cc28f", "#e3a35a", "#b39ddb", "#5fc4c9", "#e57d9a", "#c9b458", "#8fa3c4"];
function projColor(id: string) {
  let x = 0;
  for (const c of id) x = (x * 31 + c.charCodeAt(0)) >>> 0;
  return PROJECT_COLORS[x % PROJECT_COLORS.length];
}

function renderTabs() {
  clear(tabsBar);
  S.tabs.forEach((t: any, i: number) => {
    const el = h("div", {
      class: `tab ${t.viewId === activeViewId ? "active" : ""} ${stateClass(t)}`, role: "tab", tabindex: 0, draggable: true,
      style: { "--proj": projColor(t.projectId) },
      "aria-selected": t.viewId === activeViewId, title: `${t.fullPath}\n${t.title}\n${t.state}${i < 9 ? `\nCtrl+${i + 1}` : ""}`,
      onclick: () => activate(t.viewId),
      onkeydown: (e: KeyboardEvent) => { if ((e.key === "Enter" || e.key === " ") && e.target === e.currentTarget) { e.preventDefault(); activate(t.viewId); } },
      onauxclick: (e: MouseEvent) => { if (e.button === 1) { e.preventDefault(); smartClose(t.viewId); } },
      ondragstart: (e: DragEvent) => e.dataTransfer?.setData("text/view", t.viewId),
      ondragover: (e: DragEvent) => e.preventDefault(),
      ondrop: (e: DragEvent) => {
        const from = e.dataTransfer?.getData("text/view");
        if (!from || from === t.viewId) return;
        const ids = S.tabs.map((x: any) => x.viewId).filter((x: string) => x !== from);
        ids.splice(ids.indexOf(t.viewId), 0, from);
        call("reorder", { viewIds: ids });
      },
    },
      h("span", { class: "t-proj", "aria-hidden": true }),
      h("span", { class: "t-state", "aria-hidden": true }),
      h("span", { class: "t-num" }, String(t.number)),
      h("span", { class: "t-label" }, ltr(t.label)),
      t.turbo && h("span", { class: "badge turbo", title: "Turbo: no permission prompts" }, "TURBO"),
      t.role === "Mirror" && h("span", { class: "badge", title: "Live mirror (read-only)" }, "mirror"),
      t.queue.length > 0 && h("span", { class: "badge" }, String(t.queue.length)),
      h("button", { class: "t-close", title: "Close (Ctrl+W)", "aria-label": `Close tab ${t.number}`, onclick: (e: MouseEvent) => { e.stopPropagation(); smartClose(t.viewId); } }, "×"));
    tabsBar.appendChild(el);
  });
  tabsBar.appendChild(h("button", { class: "tab-add", title: "Open or start a session (Ctrl+T)", "aria-label": "Open or start a session", onclick: () => openFinder(S, toast, focusActive) }, "+"));
  tabsBar.onauxclick = (e: MouseEvent) => { if (e.button === 1 && e.target === tabsBar) openFinder(S, toast, focusActive); };
}

async function activate(viewId: string) {
  activeViewId = viewId;
  renderAll();
  call("activate", { viewId });
  focusActive();
}

function focusActive() {
  const p = activeViewId ? panes.get(activeViewId) : null;
  if (!p) return;
  requestAnimationFrame(() => p.editor.focus());
}

async function smartClose(viewId: string) {
  const q = await call<any>("queryClose", { viewId });
  if (!q.ok || !q.data) return;
  if (!q.data.needsChoice) { await act("close", { viewId, choice: "auto" }); return; }
  const dlg = modal("This session is still working", h("div", null,
    h("p", null, q.data.queueCount > 0 ? `It has ${q.data.queueCount} queued message(s).` : "Claude is working on a turn."),
    h("div", { class: "actions vertical" },
      h("button", { class: "primary", onclick: async () => { dlg.remove(); await act("close", { viewId, choice: "background" }); } }, "Keep running in the background"),
      h("button", { class: "danger", onclick: async () => { dlg.remove(); await act("close", { viewId, choice: "stop" }); } }, "Stop the session and close"),
      h("button", { onclick: () => dlg.remove() }, "Cancel"))));
}

// ------------------------------------------------------------------ banners

function renderBanners() {
  clear(banner);
  const u = S.usage;
  if (u?.needsDecision?.length) {
    const d = u.needsDecision[0];
    const auto = h("input", { type: "checkbox", checked: true }) as HTMLInputElement;
    banner.append(h("div", { class: "banner usage-decision", role: "alert" },
      h("div", { class: "grow" },
        h("strong", null, u.exhausted ? "Usage limit reached" : `${d.kind === "weekly" ? "Weekly" : "5-hour"} usage at ${Math.round(d.triggerPct)}%`),
        h("div", null, `${u.affected} mission(s) are paused before their next step. Resets ${d.resetAt ? `in ${until(d.resetAt)} (${new Date(d.resetAt).toLocaleString()})` : "at an unknown time"}.`),
        h("label", { class: "small" }, auto, " Resume automatically after reset")),
      !u.exhausted && h("button", { onclick: () => act("usage.answer", { answer: "continue", autoResume: auto.checked }) }, "Continue anyway"),
      h("button", { class: "primary", onclick: () => { act("usage.answer", { answer: "handover", autoResume: auto.checked }); const t = activeTab(); if (t) openHandover(S, t, toast); } }, "Pause and hand over")));
  } else if (u?.hint90) banner.append(h("div", { class: "banner hint" }, "Usage is above 90%. Consider finishing or checkpointing long tasks."));
  const rc = S.recovery;
  if (rc && rc.unfinished + rc.queued + rc.uncertain > 0) banner.append(h("div", { class: "banner recovery" },
    h("div", { class: "grow" }, h("strong", null, rc.unclean ? "Recovered after an unexpected exit" : "Restored after restart"),
      h("div", null, [rc.unfinished && `${rc.unfinished} interrupted`, rc.queued && `${rc.queued} queued, waiting for you`, rc.uncertain && `${rc.uncertain} with unknown delivery`].filter(Boolean).join(" · "))),
    h("button", { class: "primary", onclick: () => act("recovery.resumeEligible") }, "Resume eligible")));
  if (S.claude && !S.claude.path) banner.append(h("div", { class: "banner error" }, "Claude Code was not found. ", h("button", { onclick: () => openSettings(S, toast, "Components") }, "Check components")));
}

// ------------------------------------------------------------------ workspace panes

function ensurePane(t: any): Pane {
  let p = panes.get(t.viewId);
  if (p) return p;
  const term = new TerminalView(t.viewId, t.missionId);
  const editor = new PromptEditor(t.missionId, {
    submit: async (text, draftId, correction) => {
      const cur = S.tabs.find((x: any) => x.viewId === t.viewId);
      const r = await call("submit", { viewId: t.viewId, leaseGen: cur?.leaseGen ?? 0, text, draftId, correction });
      if (!r.ok) { toast(r.error ?? "Not sent", "failure"); return false; }
      if (r.message) toast(r.message);
      return true;
    },
    canSend: () => {
      const cur = S.tabs.find((x: any) => x.viewId === t.viewId);
      if (!cur) return { ok: false, label: "Send Ctrl+↵" };
      if (cur.role === "Mirror") return { ok: false, label: "Mirror", reason: "This view is a live mirror. Take Control to write." };
      if (cur.status !== "Open") return { ok: false, label: "Send Ctrl+↵", reason: "Reopen the session to send." };
      const queueing = cur.runState !== "Ready" || cur.queue.length > 0 || cur.holds.length > 0;
      return { ok: true, label: queueing ? "Queue Ctrl+↵" : "Send Ctrl+↵", reason: queueing ? cur.waitReason ?? "Will be queued" : undefined };
    },
    focusTerminal: () => term.focus(),
    toast,
    toastAction,
  }, { wrap: S.settings.wordWrap, fontSize: S.settings.editorFontSize });
  term.onFileLink = async (text) => {
    const r = await call<any>("resolveFileLink", { missionId: t.missionId, text });
    if (r.data?.ambiguous) toast(`Several files match: ${r.data.ambiguous.join(", ")}`);
    else if (r.data?.none) toast(r.data.message);
  };
  const title = h("div", { class: "titlerow" });
  const holds = h("div", { class: "holds" });
  const termHost = h("div", { class: "term-host" });
  const queue = h("div", { class: "queue" });
  const cards = h("div", { class: "cards" });
  const edHost = h("div", { class: "ed-host" }, cards, queue, editor.el);
  const peers = h("div", { class: "peers" });
  const changes = h("div", { class: "changes-list" });
  const side = h("aside", { class: "side" });
  const splitter = h("div", { class: "splitter-h", title: "Drag to resize" });
  const vsplit = h("div", { class: "splitter-v", title: "Drag to resize" });
  const left = h("div", { class: "left" }, termHost, splitter, edHost);
  const root = h("section", { class: "pane", dataset: { view: t.viewId } }, title, holds, h("div", { class: "pane-body" }, left, vsplit, side));
  p = { viewId: t.viewId, missionId: t.missionId, root, title, holds, termHost, edHost, queue, cards, side, changes, peers, term, editor, changeScope: "session", editingTitle: false };
  const pane = p;
  edHost.style.height = `${t.editorHeight || 220}px`;
  side.style.width = `${t.changesWidth || 340}px`;
  side.classList.toggle("hidden", t.changesOpen === false);
  drag(splitter, (dy) => { const hgt = Math.max(90, Math.min(left.clientHeight - 80, edHost.clientHeight - dy)); edHost.style.height = `${hgt}px`; },
    () => call("layout", { viewId: t.viewId, editorHeight: edHost.clientHeight }), "y");
  drag(vsplit, (dx) => { const w = Math.max(220, Math.min(900, side.clientWidth - dx)); side.style.width = `${w}px`; },
    () => call("layout", { viewId: t.viewId, changesWidth: side.clientWidth }), "x");
  side.append(
    h("div", { class: "side-head" }, h("strong", null, "Changes"),
      h("select", { "aria-label": "Show changes for", onchange: (e: any) => { pane.changeScope = e.target.value; loadChanges(pane); } },
        h("option", { value: "session" }, "This session"), h("option", { value: "project" }, "Whole project")),
      h("span", { class: "grow" }),
      h("button", { title: "Undo everything one prompt (or this whole session) changed, across all files", onclick: () => openRestoreSet(t.missionId, toast, () => loadChanges(pane)) }, "Undo prompt…"),
      h("button", { class: "icon", title: "Rescan the project for changes", "aria-label": "Rescan changes", onclick: () => { const cur = S.tabs.find((x: any) => x.viewId === t.viewId); if (cur) call("rescan", { projectId: cur.projectId }).then(() => loadChanges(pane)); } }, "↻"),
      h("button", { class: "icon", title: "Hide changes", "aria-label": "Hide changes", onclick: () => { side.classList.add("hidden"); call("layout", { viewId: t.viewId, changesOpen: false }); renderTitle(pane, S.tabs.find((x: any) => x.viewId === t.viewId)); } }, "×")),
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
}

async function loadChanges(p: Pane) {
  const t = S.tabs.find((x: any) => x.viewId === p.viewId);
  if (!t) return;
  const r = await call<any[]>("changes", p.changeScope === "project" ? { projectId: t.projectId } : { missionId: t.missionId });
  clear(p.changes);
  const list = (r.data ?? []).slice().reverse();
  if (list.length === 0) { p.changes.appendChild(h("div", { class: "empty" }, "No changes recorded yet.")); return; }
  for (const c of list.slice(0, 400)) {
    const label = c.kind === "gap" ? "History gap" : c.kind === "rename" ? `${c.oldPath} → ${c.path}` : c.path;
    p.changes.appendChild(h("div", {
      class: `change ${c.attribution} ${c.reviewed ? "reviewed" : ""}`, tabindex: 0, title: `${c.path}\n${c.evidence ?? ""}\n${new Date(c.at).toLocaleString()}`,
      onclick: () => c.kind !== "gap" && call("openChange", { changeId: c.id, missionId: c.missionId ?? t.missionId }),
      onkeydown: (e: KeyboardEvent) => { if (e.key === "Enter") call("openChange", { changeId: c.id, missionId: c.missionId ?? t.missionId }); },
    },
      h("span", { class: "c-time" }, new Date(c.at).toLocaleTimeString(undefined, { hour: "2-digit", minute: "2-digit" })),
      h("span", { class: "c-path" }, ltr(label)),
      c.kind === "create" && h("span", { class: "badge ok" }, "new"),
      c.kind === "delete" && h("span", { class: "badge bad" }, "deleted"),
      c.kind === "restore" && h("span", { class: "badge" }, "restored"),
      c.attribution === "possible" && h("span", { class: "badge warn", title: "Changed while this session was active, but not confirmed as its edit" }, "possible"),
      c.attribution === "unknown" && h("span", { class: "badge", title: "Found by a scan; author unknown" }, "found"),
      p.changeScope === "project" && c.tab && h("span", { class: "badge" }, `tab ${c.tab}`),
      h("span", { class: "c-stat" }, h("span", { class: "add" }, `+${c.added}`), " ", h("span", { class: "del" }, `−${c.removed}`))));
  }
}

function renderTitle(p: Pane, t: any) {
  if (p.editingTitle) return;
  clear(p.title);
  const titleEl = h("span", {
    class: "m-title", tabindex: 0, role: "button", title: "Click or press Enter to rename", "aria-label": `Rename session: ${t.title || "Untitled session"}`,
    onclick: () => editTitle(p, t),
    onkeydown: (e: KeyboardEvent) => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); editTitle(p, t); } },
  }, t.title || "Untitled session");
  const mode = h("select", {
    class: `compact mode ${t.mode.toLowerCase()}`, "aria-label": "Permission mode",
    title: "Restricted: Claude asks every time · Project: project edits and safe commands allowed, risky actions denied (policy-enforced, not an OS sandbox) · Turbo: no prompts",
    onchange: async (e: any) => {
      const v = e.target.value;
      if (v === "Turbo" && !(await confirmTurbo())) { e.target.value = t.mode; return; }
      act("mode", { missionId: t.missionId, mode: v });
    },
  }, ...["Restricted", "Project", "Turbo"].map((x) => h("option", { value: x, selected: x === t.mode }, x)));
  const others = S.tabs.filter((x: any) => x.missionId !== t.missionId && x.projectId === t.projectId);
  const busy = t.runState === "Busy";
  // Several views of one session: say which one controls it. With a single view the badge is noise.
  const multiView = S.tabs.some((x: any) => x.missionId === t.missionId && x.viewId !== t.viewId);
  const waitTargets = S.tabs.filter((x: any) => x.missionId !== t.missionId);
  const menuItems = (): MenuEntry[] => [
    { label: "New session here", onClick: () => act("newSession", { folder: t.fullPath, priority: "Normal" }) },
    { label: "Show changes", onClick: () => { p.side.classList.remove("hidden"); call("layout", { viewId: t.viewId, changesOpen: true }); } },
    "sep",
    { heading: "Priority" },
    ...["Critical", "Normal", "Low"].map((x) => ({ label: x, checked: x === t.priority, onClick: () => act("priority", { missionId: t.missionId, priority: x }) })),
    waitTargets.length > 0 && { heading: "Wait for another tab to finish" },
    ...waitTargets.map((x: any) => ({ label: `Tab ${x.number} · ${x.title}`, onClick: () => act("waitFor", { missionId: t.missionId, onMissionId: x.missionId }) })),
    "sep",
    { label: "Handover checkpoint…", onClick: () => openHandover(S, t, toast) },
    { label: "Transfer ownership…", onClick: () => openTransfer(S, t, toast) },
    t.transferState !== "None" && { label: "Reclaim project", onClick: () => act("reclaim", { projectId: t.projectId }) },
    { label: `Folder & website access…${t.grants?.length ? ` (${t.grants.length})` : ""}`, onClick: () => openGrants(() => S, t.projectId, toast) },
    { label: t.pinned ? "Unpin" : "Pin", onClick: () => act("pin", { missionId: t.missionId, pinned: !t.pinned }) },
    { label: t.autoResumeOnReset ? "Don't resume after usage reset" : "Resume after usage reset", onClick: () => act("autoResume", { missionId: t.missionId, on: !t.autoResumeOnReset }) },
    t.runId ? { label: "Stop Claude process", onClick: () => act("stopProcess", { missionId: t.missionId }) }
      : { label: "Start Claude process", onClick: () => act("startProcess", { missionId: t.missionId }) },
    { label: "Open project folder", onClick: () => call("openFolder", { projectId: t.projectId }) },
    { label: "Session details", onClick: () => showDetails(t) },
    "sep",
    { label: "Remove from list", danger: true, onClick: () => removeFromList(t) },
  ];
  const more = h("button", {
    class: "compact more", "aria-haspopup": "menu", "aria-expanded": "false", title: "Priority, waiting, handover and more",
    onclick: (e: MouseEvent) => openMenu(e.currentTarget as HTMLElement, menuItems()),
  }, "More ▾");
  put(p.title,
    h("div", { class: "tr-left" },
      titleEl,
      h("span", { class: `state-label ${stateClass(t)}` }, t.state),
      t.priority !== "Normal" && h("span", { class: `badge ${t.priority === "Critical" ? "bad" : ""}`, title: t.priorityTip }, t.priority),
      t.activity && h("span", { class: "activity", title: t.activity }, t.activity),
      t.waitReason && h("span", { class: "muted small wait", title: t.waitReason }, t.waitReason)),
    h("div", { class: "tr-right" },
    mode,
    t.role === "Mirror" ? h("button", { class: "warn", onclick: () => act("takeControl", { viewId: t.viewId }) }, "Take Control")
      : multiView && h("span", { class: "badge ok", title: "This view controls the session" }, "In control"),
    busy && h("button", { onclick: () => act("stop", { missionId: t.missionId, edit: false }), title: "Interrupt the current turn (Esc)" }, "Stop"),
    busy && h("button", { onclick: async () => { await act("stop", { missionId: t.missionId, edit: true }); p.editor.load(); p.editor.focus(); }, title: "Interrupt and write a correction" }, "Stop & Edit"),
    t.status === "Open"
      ? h("button", { class: "ok", title: "Mark session complete", onclick: () => act("complete", { missionId: t.missionId }) }, "✓ Complete")
      : h("button", { onclick: () => act("reopenMission", { missionId: t.missionId }) }, "Reopen"),
    more));

  clear(p.holds);
  for (const hd of t.holds) {
    p.holds.append(h("span", { class: `hold ${hd.kind}` }, hd.text,
      hd.kind === "review" && h("button", { class: "link", onclick: () => act("clearReview", { missionId: t.missionId }) }, " Clear"),
      hd.kind === "manual-pause" && h("button", { class: "link", onclick: () => act("resumeQueue", { missionId: t.missionId }) }, " Resume"),
      hd.kind === "ownership" && t.transferState !== "None" && h("button", { class: "link", onclick: () => act("reclaim", { projectId: t.projectId }) }, " Reclaim")));
  }
  for (const w of t.waitFor) p.holds.append(h("span", { class: `hold dependency ${w.satisfied ? "ok" : ""}` },
    `Waits for tab ${w.tab ?? "?"}${w.satisfied ? " · done" : ""}`, h("button", { class: "link", onclick: () => act("removeWait", { missionId: t.missionId, onMissionId: w.onMissionId }) }, " Remove")));
  if (t.pendingQuestion) p.holds.append(h("span", { class: "hold needs" }, "Claude needs your input: ", t.pendingQuestion, h("button", { class: "link", onclick: () => p.term.focus() }, " Answer in terminal")));
  if (t.identityProblem) p.holds.append(h("span", { class: "hold billing" }, t.identityProblem));
  if (t.interrupted) p.holds.append(h("span", { class: "hold restart" }, t.interruptedNote ?? "Interrupted by restart"));
  if (t.suggestions?.length && !t.waitFor.length) for (const s of t.suggestions)
    p.holds.append(h("span", { class: "hold suggestion" }, `Related to tab ${s.tab}: ${s.reason}`, h("button", { class: "link", onclick: () => act("waitFor", { missionId: t.missionId, onMissionId: s.missionId }) }, " Wait for it")));
  if (others.length === 0 && !t.hooks && t.runId) p.holds.append(h("span", { class: "hold muted" }, "Waiting for Claude Code to report in…"));
}

function editTitle(p: Pane, t: any) {
  p.editingTitle = true;
  const inp = h("input", { class: "m-title-edit", value: t.title, maxlength: 120 }) as HTMLInputElement;
  const done = async (save: boolean) => {
    if (!p.editingTitle) return;
    p.editingTitle = false;
    if (save && inp.value.trim() && inp.value !== t.title) await act("rename", { missionId: t.missionId, title: inp.value.trim() });
    renderTitle(p, S.tabs.find((x: any) => x.viewId === p.viewId) ?? t);
  };
  inp.addEventListener("keydown", (e) => { if (e.key === "Enter") done(true); else if (e.key === "Escape") { e.stopPropagation(); done(false); } });
  inp.addEventListener("blur", () => done(true));
  p.title.querySelector(".m-title")?.replaceWith(inp);
  inp.focus();
  inp.select();
}

/** Removes a session from the list (closes its tab). Undo brings it back and reopens the tab. */
async function removeFromList(t: any) {
  const r = await call("archive", { missionId: t.missionId });
  if (!r.ok) { toast(r.error ?? "Not removed", "failure"); return; }
  toastAction(`Removed "${t.title || "Untitled session"}" from the list.`, "Undo", async () => {
    await act("reopenMission", { missionId: t.missionId });
    await act("openMission", { missionId: t.missionId });
  });
}

async function showDetails(t: any) {
  const r = await call<any>("missionDetails", { missionId: t.missionId });
  const d = r.data;
  if (!d) return;
  modal("Session details", h("div", null,
    h("table", { class: "kv" },
      ...[["Title", d.title], ["Project", d.project], ["Account", d.account], ["Conversation", d.conversationId ?? "not started"], ["Created", new Date(d.created).toLocaleString()], ["Last active", new Date(d.lastActive).toLocaleString()]]
        .map(([k, v]) => h("tr", null, h("th", null, k), h("td", null, v)))),
    t.instructions?.length > 0 && h("div", null, h("h3", null, "Instructions Claude loaded"), ...t.instructions.map((i: any) => h("div", { class: "small" }, `${i.scope}: ${i.path}`, h("span", { class: "muted" }, ` (${i.reason})`)))),
    h("h3", null, "Messages"),
    h("div", { class: "list" }, ...d.queue.map((q: any) => h("div", { class: "row" }, h("span", { class: "badge" }, q.state), h("span", { class: "grow pre" }, q.text))))), { wide: true });
}

function renderQueue(p: Pane, t: any) {
  clear(p.queue);
  if (t.queue.length === 0) return;
  p.queue.append(h("div", { class: "q-head" }, h("strong", null, `Queue · ${t.queue.length}`), h("span", { class: "muted small" }, t.waitReason ?? "")));
  t.queue.forEach((q: any, i: number) => {
    const row = h("div", { class: `q-item ${q.state}` },
      h("span", { class: "badge" }, q.state === "DeliveryUncertain" ? "delivery unknown" : q.state.replace(/([A-Z])/g, " $1").trim().toLowerCase()),
      h("span", { class: "grow ellipsis", title: q.preview }, q.preview));
    if (q.state === "DeliveryUncertain") put(row,
      h("button", { onclick: () => act("resolveDelivery", { queueId: q.id, choice: "sent" }) }, "It was sent"),
      h("button", { onclick: () => act("resolveDelivery", { queueId: q.id, choice: "resend" }) }, "Send again"),
      h("button", { onclick: () => act("resolveDelivery", { queueId: q.id, choice: "discard" }) }, "Discard"));
    else if (["Approved", "Draft", "Blocked"].includes(q.state)) put(row,
      i > 0 && h("button", { class: "icon", title: "Move up", "aria-label": "Move up", onclick: () => { const ids = t.queue.map((x: any) => x.id); [ids[i - 1], ids[i]] = [ids[i], ids[i - 1]]; act("reorderQueue", { missionId: t.missionId, ids }); } }, "↑"),
      h("button", { class: "icon", title: "Edit", "aria-label": "Edit", onclick: () => editQueued(t, q) }, "✎"),
      h("button", { class: "icon", title: "Remove from queue", "aria-label": "Remove from queue", onclick: () => act("cancelQueued", { queueId: q.id }) }, "×"));
    p.queue.append(row);
  });
}

async function editQueued(t: any, q: any) {
  const d = await call<any>("missionDetails", { missionId: t.missionId });
  const full = d.data?.queue.find((x: any) => x.id === q.id)?.text ?? q.preview;
  const ta = h("textarea", { class: "mono", rows: 10 }) as HTMLTextAreaElement;
  ta.value = full;
  ta.setAttribute("aria-label", "Queued message");
  const dlg = modal("Edit queued message", h("div", null, ta, h("div", { class: "actions" },
    h("button", { onclick: () => (dlg as any).requestClose() }, "Cancel"),
    h("button", { class: "primary", onclick: async () => { const r = await act("editQueued", { queueId: q.id, text: ta.value }); if (r.ok) dlg.remove(); } }, "Save"))),
    { dirty: () => ta.value !== full });
}

function renderCards(p: Pane) {
  clear(p.cards);
  const mine = (S.cards ?? []).filter((c: any) => c.toMissionId === p.missionId || c.fromMissionId === p.missionId);
  for (const c of mine) {
    const incoming = c.toMissionId === p.missionId;
    const txt = h("textarea", { class: "mono", rows: 2 }) as HTMLTextAreaElement;
    txt.value = c.text;
    p.cards.append(h("div", { class: `card ${c.type}` },
      h("div", { class: "row" }, h("strong", null, `${c.type} ${incoming ? `from tab ${c.from}` : `to tab ${c.to}`}`), h("span", { class: "muted small grow" }, incoming ? c.fromTitle : c.toTitle)),
      txt,
      h("div", { class: "actions" },
        h("button", { onclick: () => act("cards.dismiss", { cardId: c.id }) }, "Dismiss"),
        h("button", { class: "primary", onclick: () => act("cards.deliver", { cardId: c.id, text: txt.value }) }, `Deliver to tab ${c.to}`))));
  }
}

function renderPeers(p: Pane, t: any) {
  clear(p.peers);
  if (!t.peers?.length) return;
  p.peers.append(h("div", { class: "peers-head" }, h("strong", null, "Also in this project"),
    h("button", { class: "link", onclick: () => proposeCard(t) }, "Send a note…")));
  for (const r of t.peers) p.peers.append(h("div", { class: "peer", title: r.files.join("\n") },
    h("span", { class: "badge" }, String(r.tabNumber)), h("span", { class: "grow ellipsis" }, r.title), h("span", { class: "muted small" }, r.state)));
}

function proposeCard(t: any) {
  const target = h("select", null, ...t.peers.map((r: any) => h("option", { value: r.missionId }, `${r.tabNumber} · ${r.title}`))) as HTMLSelectElement;
  const type = h("select", null, ...["question", "warning", "constraint"].map((x) => h("option", { value: x }, x))) as HTMLSelectElement;
  const ta = h("textarea", { class: "mono", rows: 4, placeholder: "What should the other session know?", "aria-label": "Note" }) as HTMLTextAreaElement;
  target.setAttribute("aria-label", "To"); type.setAttribute("aria-label", "Note type");
  const dlg = modal("Note for another session", h("div", null, h("div", { class: "row" }, "To ", target, " as ", type), ta,
    h("p", { class: "muted small" }, "You review the note before it is delivered. Nothing is sent automatically."),
    h("div", { class: "actions" },
      h("button", { onclick: () => (dlg as any).requestClose() }, "Cancel"),
      h("button", { class: "primary", onclick: async () => { const r = await act("cards.propose", { fromMissionId: t.missionId, toMissionId: target.value, type: type.value, text: ta.value }); if (r.ok) dlg.remove(); } }, "Create note"))),
    { dirty: () => ta.value.trim() !== "" });
}

function renderWork() {
  const ids = new Set(S.tabs.map((t: any) => t.viewId));
  for (const [id, p] of panes) if (!ids.has(id)) { p.term.dispose(); p.editor.dispose(); p.root.remove(); panes.delete(id); }
  if (S.tabs.length === 0) {
    work.querySelector(".empty-work")?.remove();
    work.appendChild(h("div", { class: "empty-work" },
      h("h2", null, "No open sessions"),
      h("p", null, "Open a recent session or start a new one in a project folder."),
      h("button", { class: "primary", onclick: () => openFinder(S, toast, focusActive) }, "Open or start a session  ·  Ctrl+T"),
      h("div", { class: "muted small" }, h("button", { class: "link", onclick: () => modal("Keyboard shortcuts", shortcutSheet()) }, "Keyboard shortcuts"))));
    return;
  }
  work.querySelector(".empty-work")?.remove();
  for (const t of S.tabs) {
    const p = ensurePane(t);
    p.root.classList.toggle("hidden", t.viewId !== activeViewId);
    p.term.leaseGen = t.leaseGen;
    if (p.term.term.options.screenReaderMode !== !!S.settings.screenReader) p.term.term.options.screenReaderMode = !!S.settings.screenReader;
    p.term.isController = t.role !== "Mirror";
    p.root.classList.toggle("mirror", t.role === "Mirror");
    p.root.classList.toggle("turbo", t.turbo);
    p.term.bind(t.runId ?? null);
    let idle = p.termHost.querySelector<HTMLElement>(".term-idle");
    if (!t.runId && t.status === "Open") {
      if (!idle) {
        idle = h("div", { class: "term-idle" });
        p.termHost.appendChild(idle);
      }
      clear(idle);
      idle.append(h("div", null, t.interrupted ? t.interruptedNote ?? "Interrupted" : "Claude Code is not running in this tab."),
        h("div", { class: "small" }, t.queue.length ? `${t.queue.length} queued message(s) will be sent when it starts and nothing holds it.` : "Starting it opens Claude in this project folder. Nothing is sent until you write."),
        h("button", { class: "primary", onclick: () => act("startProcess", { missionId: t.missionId }) }, t.interrupted ? "Resume session" : "Start Claude Code"));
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

// ------------------------------------------------------------------ notices

function toggleDrawer() {
  drawer.classList.toggle("hidden");
  if (!drawer.classList.contains("hidden")) { renderDrawer(); call("notices.read"); }
}

function noticeAction(n: any) {
  const [kind, arg] = (n.action ?? "").split(":");
  const tabFor = (mid: string) => S.tabs.find((t: any) => t.missionId === mid);
  switch (kind) {
    case "open": case "draft": case "delivery": case "changes": {
      const t = tabFor(arg);
      if (t) activate(t.viewId); else call("openMission", { missionId: arg });
      break;
    }
    case "handover-open": call("handover.open", { projectId: arg }); break;
    case "reclaim": act("reclaim", { projectId: arg }); break;
    case "finder": openFinder(S, toast, focusActive); break;
    case "usage-decision": drawer.classList.add("hidden"); break;
    case "settings": openSettings(S, toast, arg === "components" ? "Components" : arg === "storage" ? "History" : undefined); break;
    case "accounts": openSettings(S, toast, "Accounts"); break;
    case "recovery": act("recovery.resumeEligible"); break;
    case "grants": if (S.tabs.some((t: any) => t.projectId === arg)) openGrants(() => S, arg, toast); else toast("Open a tab of that project first.", "info"); break;
  }
  if (!n.actionable) call("notices.resolve", { id: n.id });
}

function renderDrawer() {
  clear(drawer);
  drawer.append(h("div", { class: "drawer-head" }, h("strong", null, "Notifications"), h("span", { class: "grow" }),
    h("button", { class: "icon", "aria-label": "Close notifications", onclick: () => drawer.classList.add("hidden") }, "×")));
  const list = h("div", { class: "notices" });
  if (!S.notices?.length) list.append(h("div", { class: "empty" }, "Nothing needs you."));
  for (const n of S.notices ?? []) {
    list.append(h("div", { class: `notice ${n.kind} ${n.resolved ? "resolved" : ""}` },
      h("div", { class: "row" }, h("strong", null, n.headline, n.count > 1 ? ` ×${n.count}` : ""), h("span", { class: "grow" }), h("span", { class: "muted small", title: new Date(n.created).toLocaleString() }, relTime(n.created))),
      h("div", null, n.sentence),
      n.detail && h("details", null, h("summary", null, "Details"), h("pre", { class: "small" }, n.detail)),
      h("div", { class: "actions" },
        n.actionLabel && !n.resolved && h("button", { class: "primary", onclick: () => noticeAction(n) }, n.actionLabel),
        !n.resolved && h("button", { onclick: () => call("notices.resolve", { id: n.id }) }, "Dismiss"))));
  }
  drawer.append(list);
}

// ------------------------------------------------------------------ main render

let onboardingRoot: HTMLElement | null = null;

function renderAll() {
  if (!S) return;
  applyTheme();
  if (!S.activeAccountId || S.onboarding) {
    header.classList.add("hidden"); tabsBar.classList.add("hidden"); work.classList.add("hidden");
    if (!onboardingRoot) { onboardingRoot = h("div", { class: "onboarding-host" }); app.appendChild(onboardingRoot); }
    renderOnboarding(onboardingRoot, S, toast);
    return;
  }
  onboardingRoot?.remove();
  onboardingRoot = null;
  header.classList.remove("hidden"); tabsBar.classList.remove("hidden"); work.classList.remove("hidden");
  if (!activeViewId || !S.tabs.some((t: any) => t.viewId === activeViewId)) activeViewId = S.activeViewId ?? S.tabs[0]?.viewId ?? null;
  renderHeader();
  renderTabs();
  renderBanners();
  renderWork();
  if (!drawer.classList.contains("hidden")) renderDrawer();
}

on("state", (m) => {
  const prevAccount = S?.activeAccountId;
  S = m.data;
  if (prevAccount && prevAccount !== S.activeAccountId) {
    for (const p of panes.values()) { p.term.dispose(); p.editor.dispose(); p.root.remove(); }
    panes.clear();
    activeViewId = null;
  }
  renderAll();
});
on("out", (m) => { for (const p of panes.values()) p.term.output(m.runId, m.seq, m.data); });
on("exit", (m) => { for (const p of panes.values()) p.term.exited(m.runId, m.code); });
on("toast", (m) => toast(`${m.notice.headline}: ${m.notice.sentence}`, m.notice.kind));
on("change", () => { const p = activeViewId ? panes.get(activeViewId) : null; if (p) loadChanges(p); });
on("draftChanged", () => { /* handled per editor */ });
on("navigate", (m) => {
  const t = S?.tabs.find((x: any) => x.missionId === m.missionId);
  if (!t || t.viewId === activeViewId) return;
  const el = h("div", { class: "toast info" }, m.message, " ", h("button", { class: "link", onclick: () => { activate(t.viewId); el.remove(); } }, `Go to tab ${t.number}`));
  toasts.append(el);
  setTimeout(() => el.remove(), 12000);
});
on("command", (m) => {
  if (m.name === "finder") openFinder(S, toast, focusActive);
  else if (m.name === "settings") openSettings(S, toast);
  else if (m.name === "activity") toggleDrawer();
  else if (m.name === "exiting") { document.body.append(h("div", { class: "exiting" }, "Stopping sessions safely…")); }
});

// ------------------------------------------------------------------ keyboard

window.addEventListener("keydown", (e) => {
  if (e.isComposing) return;
  const ctrl = e.ctrlKey || e.metaKey;
  if (e.key === "Escape") {
    if ((document.activeElement as HTMLElement | null)?.closest(".ctx-menu")) return; // the menu closes itself
    const top = [...document.querySelectorAll<HTMLElement>(".modal-backdrop")].pop();
    if (top) { (top as any).requestClose ? (top as any).requestClose() : top.remove(); e.preventDefault(); e.stopPropagation(); return; }
    if (!drawer.classList.contains("hidden")) { drawer.classList.add("hidden"); e.preventDefault(); e.stopPropagation(); return; }
  }
  if (!ctrl || e.repeat || !S?.activeAccountId) return;
  const tabs = S.tabs;
  const idx = tabs.findIndex((t: any) => t.viewId === activeViewId);
  const k = e.key.toLowerCase();
  if (k === "t" && e.shiftKey) { act("reopenClosed"); e.preventDefault(); }
  else if (k === "t" || k === "k") { openFinder(S, toast, focusActive); e.preventDefault(); }
  else if (k === "w") { if (activeViewId) smartClose(activeViewId); e.preventDefault(); }
  else if (e.shiftKey && (e.key === "ArrowLeft" || e.key === "ArrowRight") && idx >= 0 && (e.target as HTMLElement)?.closest?.(".tabs")) {
    // Keyboard alternative to dragging a tab.
    const to = idx + (e.key === "ArrowLeft" ? -1 : 1);
    if (to >= 0 && to < tabs.length) {
      const ids = tabs.map((x: any) => x.viewId);
      [ids[idx], ids[to]] = [ids[to], ids[idx]];
      call("reorder", { viewIds: ids }).then(() => requestAnimationFrame(() => (tabsBar.querySelectorAll<HTMLElement>(".tab")[to])?.focus()));
    }
    e.preventDefault();
  }
  else if (e.key === "Tab" && tabs.length) { const n = (idx + (e.shiftKey ? -1 : 1) + tabs.length) % tabs.length; activate(tabs[n].viewId); e.preventDefault(); }
  else if (/^[1-9]$/.test(e.key)) { const t = tabs[Number(e.key) - 1]; if (t) activate(t.viewId); e.preventDefault(); }
}, true);

window.addEventListener("keydown", (e) => {
  if (e.key !== "F6") return;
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

setInterval(() => { if (activeViewId) send("heartbeat", { viewId: activeViewId }); }, 5000);
matchMedia("(prefers-color-scheme: dark)").addEventListener("change", applyTheme);

(async () => {
  const r = await call<any>("state");
  if (r.ok && r.data) { S = r.data; renderAll(); }
})();
