import { call, on } from "./bridge";
import { h, clear, put, relTime, bytes, debounce, openMenu, closeMenu, plural, changePreview } from "./dom";
import { modal } from "./editor";

export type Toast = (text: string, kind?: string) => void;

export function accountWho(a: any): string {
  if (a.kind === "ApiKey") return "API key · billed per use";
  if (a.email) return a.email;
  return a.kind === "ExistingLogin" ? "Regular Claude Code login · not signed in" : "Not signed in yet";
}

export function signInWarning(a: any) {
  if (a.kind === "ApiKey") return "";
  if (a.signIn === "expired") return "Sign-in expired or was rejected";
  if (a.signIn === "not-signed-in") return "Signed out";
  if (a.signIn === "unverified" || a.usageProblem) return "Could not verify usage";
  return "";
}

export function openSignIn(a: any, toast: Toast, done?: () => void) {
  if (a.kind === "ApiKey") { toast("This account uses an API key. Nothing to sign in.", "info"); return; }
  if (a.kind === "ExistingLogin") {
    const status = h("p", { role: "status" });
    const check = h("button", { onclick: async () => {
      check.disabled = true;
      const r = await call<any>("accounts.authStatus", { accountId: a.id });
      check.disabled = false;
      if (r.ok && r.data?.loggedIn) { dlg.remove(); done?.(); toast("Signed in. Checking usage…", "success"); }
      else status.textContent = r.data?.problem || r.error || "Finish signing in, then check again.";
    } }, "Check sign-in");
    const launch = h("button", { class: "primary", onclick: async () => {
      launch.disabled = true;
      const r = await call("accounts.openLogin", { accountId: a.id });
      launch.disabled = false;
      status.textContent = r.ok ? "Finish in Claude Code, then choose Check sign-in." : r.error || "Could not open Claude Code.";
    } }, "Open Claude Code sign-in");
    const dlg = modal("Sign in · " + a.alias, h("div", null,
      h("p", null, "This login is shared with Claude Code outside the app."),
      status, h("div", { class: "actions" }, check, launch)));
    return;
  }
  const out = h("div", { class: "signin-out", role: "log", "aria-live": "polite" });
  const log = h("details", { class: "signin-log" }, h("summary", null, "Messages from Claude Code"), out);
  let pageUrl = "";
  let poll = 0;
  let finished = false;
  const methods: [string, string, string][] = [
    ["claudeai", "Claude subscription", "Pro, Max or Team plan. Uses that plan's allowance."],
    ["console", "Anthropic Console", "API account, billed per use."],
    ["sso", "Single sign-on", "Your company's login."],
  ];
  const radios = methods.map(([v, title, detail], i) => {
    const r = h("input", { type: "radio", name: `signin-method-${a.id}`, value: v, checked: i === 0 }) as HTMLInputElement;
    return { r, el: h("label", { class: "choice" }, r, h("span", null, h("strong", null, title), h("span", { class: "muted small" }, detail))) };
  });
  const picked = () => radios.find((x) => x.r.checked)?.r.value ?? "claudeai";
  const status = h("div", { class: "signin-status", role: "status" });
  const setStatus = (kind: "idle" | "wait" | "ok" | "bad", text: string) => {
    status.className = `signin-status ${kind}`;
    status.textContent = (kind === "wait" ? "⏳ " : kind === "ok" ? "✓ " : kind === "bad" ? "⚠ " : "") + text;
  };
  setStatus("idle", `${a.alias} is not signed in yet.`);
  const reopen = h("button", { class: "link", hidden: true, onclick: () => { if (pageUrl) void call("openExternal", { url: pageUrl }); } }, "Open the sign-in page again");
  const code = h("input", { type: "text", placeholder: "Paste the code here", "aria-label": "Code from the browser", autocomplete: "off", spellcheck: false }) as HTMLInputElement;
  const sendCode = h("button", { onclick: async () => {
    if (!code.value.trim()) { code.focus(); return; }
    const r = await call("accounts.signinInput", { accountId: a.id, text: code.value });
    if (!r.ok) { toast(r.error ?? "Not sent", "failure"); return; }
    code.value = "";
    setStatus("wait", "Code sent. Waiting for Claude Code to confirm…");
  } }, "Send code") as HTMLButtonElement;
  code.addEventListener("keydown", (e) => { if (e.key === "Enter") { e.preventDefault(); sendCode.click(); } });
  const codeStep = h("div", { class: "signin-step", hidden: true },
    h("div", { class: "step-title" }, h("span", { class: "step-num" }, "3"), "Only if the browser shows a code: paste it here"),
    h("div", { class: "row" }, code, sendCode));
  const stopPolling = () => { if (poll) { clearInterval(poll); poll = 0; } };
  const succeed = (message: string) => {
    if (finished) return;
    finished = true;
    stopPolling();
    setStatus("ok", message);
    codeStep.hidden = true; reopen.hidden = true;
    start.textContent = "Done"; start.disabled = false; start.onclick = () => dlg.remove();
    radios.forEach((x) => { x.r.disabled = true; });
    toast(`${a.alias}: ${message}`, "success");
    done?.();
  };
  const fail = (message: string) => {
    stopPolling();
    setStatus("bad", message);
    codeStep.hidden = true;
    start.disabled = false; start.textContent = "Try again";
    radios.forEach((x) => { x.r.disabled = false; });
  };
  const checkNow = async (quiet: boolean) => {
    const r = await call<any>("accounts.authStatus", { accountId: a.id });
    const st = r.data;
    if (r.ok && st?.loggedIn) { succeed(`Signed in${st.email ? " as " + st.email : ""}.`); return; }
    if (!quiet) setStatus(st?.problem ? "bad" : "idle", !r.ok || !st ? r.error ?? "Could not check." : st.problem ?? "Not signed in yet.");
  };
  const start = h("button", { class: "primary", onclick: async () => {
    if (finished) { dlg.remove(); return; }
    start.disabled = true;
    finished = false;
    const r = await call("accounts.signin", { accountId: a.id, method: picked() });
    if (!r.ok) { fail(r.error ?? "Could not start the sign-in."); return; }
    radios.forEach((x) => { x.r.disabled = true; });
    setStatus("wait", "Finish the sign-in in your browser. This window updates by itself.");
    start.textContent = "Waiting for the browser…";
    codeStep.hidden = false;
    stopPolling();
    poll = window.setInterval(() => { if (!dlg.isConnected) stopPolling(); else void checkNow(true); }, 4000);
  } }, "Sign in") as HTMLButtonElement;
  const line = (text: string) => {
    const parts: Node[] = [];
    let last = 0;
    for (const m of text.matchAll(/https?:\/\/\S+/g)) {
      parts.push(document.createTextNode(text.slice(last, m.index)));
      const url = m[0];
      if (!pageUrl) { pageUrl = url; reopen.hidden = false; }
      parts.push(h("a", { href: "#", onclick: (e: Event) => { e.preventDefault(); void call("openExternal", { url }); } }, url));
      last = (m.index ?? 0) + url.length;
    }
    parts.push(document.createTextNode(text.slice(last)));
    out.append(h("div", null, ...parts));
    out.scrollTop = out.scrollHeight;
  };
  const offLine = on("signin", (m) => { if (m.accountId === a.id) line(String(m.line ?? "")); });
  const offEnd = on("signinEnd", (m) => {
    if (m.accountId !== a.id) return;
    if (m.ok) succeed(m.message); else if (!finished) fail(m.message);
  });
  const dlg = modal(`Sign in · ${a.alias}`, h("div", { class: "signin", style: { "--acc": a.color } },
    h("div", { class: "signin-who" }, h("span", { class: "acc-dot", "aria-hidden": "true" }), h("strong", null, a.alias), h("span", { class: "muted small" }, "· signs in only this account")),
    status,
    h("div", { class: "signin-step" },
      h("div", { class: "step-title" }, h("span", { class: "step-num" }, "1"), "How does this account pay?"),
      h("div", { class: "choices", role: "radiogroup", "aria-label": "Sign-in type" }, ...radios.map((x) => x.el))),
    h("div", { class: "signin-step" },
      h("div", { class: "step-title" }, h("span", { class: "step-num" }, "2"), "Sign in with your browser"),
      h("div", { class: "row" }, start, reopen, h("span", { class: "grow" }), h("button", { class: "link", onclick: () => checkNow(false) }, "Already signed in? Check now"))),
    codeStep,
    log,
    h("p", { class: "muted small" }, "Only this account's private profile is signed in. Your own Claude Code login is not touched.")),
    { onClose: () => { stopPolling(); offLine(); offEnd(); if (!finished) void call("accounts.signinCancel", { accountId: a.id }); } });
}

export function aliasEditor(a: any, toast: Toast): HTMLElement {
  const wrap = h("span", { class: "alias-edit" });
  const show = () => {
    clear(wrap).append(h("button", { class: "alias-btn", dataset: { fk: "alias-" + a.id }, title: "Rename this account", "aria-label": `Rename account ${a.alias}`, onclick: edit }, h("span", null, a.alias), h("span", { class: "pencil", "aria-hidden": "true" }, "✎")));
  };
  const edit = () => {
    const inp = h("input", { value: a.alias, maxlength: 40, "aria-label": "Account name" }) as HTMLInputElement;
    let done = false;
    const finish = async (save: boolean) => {
      if (done) return;
      done = true;
      const v = inp.value.trim();
      if (save && v && v !== a.alias) {
        const r = await call("accounts.rename", { accountId: a.id, alias: v });
        if (!r.ok) toast(r.error ?? "Not renamed", "failure");
        else { a.alias = v; toast(r.message ?? "Renamed", "success"); }
      }
      show();
      wrap.querySelector<HTMLElement>("button")?.focus();
    };
    inp.addEventListener("keydown", (e) => { if (e.key === "Enter") { e.preventDefault(); finish(true); } else if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); finish(false); } });
    inp.addEventListener("blur", () => finish(true));
    clear(wrap).append(inp);
    inp.focus();
    inp.select();
  };
  show();
  return wrap;
}

export function usagePercent(value: number) {
  return Math.min(value < 100 ? 99.9 : 100, Math.round(value * 10) / 10);
}

export function oldReading(at?: string | null) {
  return !!at && Date.now() - Date.parse(at) > 300000;
}

export function accountMeters(a: any, detailed = false) {
  const box = h("div", { class: "account-meters", dataset: { usageAccount: a.id, detailed: String(detailed) } });
  if (a.kind === "ApiKey") {
    box.append(h("span", { class: "mini", title: "API usage is billed per request" }, "Spend ", a.costUsd != null ? `$${Number(a.costUsd).toFixed(2)}` : "—"));
    return box;
  }
  const meter = (label: string, pct: number | null, reset: string, seen: string, band: string) => {
    const expired = reset && Date.parse(reset) <= Date.now();
    const v = expired ? null : pct;
    const old = seen ? oldReading(seen) : a.usageStale;
    const status = v == null ? expired ? "Awaiting new reading" : "No reading yet" : `${usagePercent(v)}% used${old ? " (old)" : ""}`;
    const detail = [!expired && reset && "Resets " + new Date(reset).toLocaleString(), seen && "Read " + relTime(seen)].filter(Boolean).join(" · ");
    const title = [label, status, detail].filter(Boolean).join(" · ");
    box.append(h("div", { class: "row", title },
      h("span", { class: `mini ${v == null ? "" : band ?? ""}`, role: "img", "aria-label": title },
        h("span", { class: "u-label" }, label),
        h("span", { class: "u-bar" }, h("span", { class: "u-fill", style: { width: `${Math.min(100, v ?? 0)}%` } })),
        h("span", { class: "u-val" }, v == null && !detailed ? "—" : status)),
      detailed && detail && h("span", { class: "muted small" }, detail)));
  };
  meter("5h", a.fiveHourPct, a.fiveHourReset, a.fiveHourAt, a.band5);
  meter("Weekly", a.weeklyPct, a.weeklyReset, a.weeklyAt, a.bandW);
  if (signInWarning(a) && !detailed) box.append(h("span", { class: "small warn-text" }, signInWarning(a)));
  if (a.usageSaved) box.append(h("span", { class: "small muted" }, "Last saved reading"));
  if (a.usageChecking) box.append(h("span", { class: "small muted", role: "status" }, "Checking usage…"));
  else if (detailed && a.usageProblem) box.append(h("span", { class: "small warn-text", role: "status", title: a.usageProblem }, detailed ? a.usageProblem : "Refresh failed"));
  return box;
}

on("state", ({ data }) => {
  for (const state of document.querySelectorAll<HTMLElement>("[data-login-account]")) {
    const account = data.accounts?.find((a: any) => a.id === state.dataset.loginAccount);
    if (!account) continue;
    const warning = signInWarning(account);
    const text = warning ? warning + (account.email ? " · " + account.email : "") : account.email ? "Signed in as " + account.email : "Check sign-in";
    if (state.textContent !== text) state.textContent = text;
    state.className = "acc-state " + (warning || !account.email ? "pending" : "ok");
  }
  for (const box of document.querySelectorAll<HTMLElement>("[data-usage-account]")) {
    const account = data.accounts?.find((a: any) => a.id === box.dataset.usageAccount);
    if (account) box.replaceWith(accountMeters(account, box.dataset.detailed === "true"));
  }
});

const summaries = new Map<string, Promise<string | null>>();
function summaryFor(it: any): Promise<string | null> {
  const key = `${it.kind}:${it.id}:${it.lastActive}`;
  let p = summaries.get(key);
  if (!p) {
    p = call<string | null>("finder.summary", { kind: it.kind, id: it.id }).then((r) => (r.ok && typeof r.data === "string" ? r.data : null), () => null);
    summaries.set(key, p);
  }
  return p;
}

let creating = false;
export async function startSession(toast: Toast, opened: () => void, folder?: string, initial?: string) {
  if (creating) return;
  creating = true;
  try {
    if (!folder) {
      const f = await call<string>("pickFolder", { initial: initial ?? null });
      if (!f.ok || !f.data) { if (f.error) toast(f.error, "failure"); return; }
      folder = f.data;
    }
    const r = await call("newSession", { folder, priority: "Normal" });
    if (!r.ok) { toast(r.error ?? "Could not start", "failure"); return; }
    if (r.message) toast(r.message, "info");
    opened();
  } finally { creating = false; }
}

export function openFinder(S: any, toast: Toast, onOpened: () => void, undo?: (text: string, token: string | undefined, after?: () => void) => void) {
  const PAGE = 10;
  const filter = "all";
  const results = h("div", { class: "finder-results gallery", role: "listbox", tabindex: -1, id: "finder-results", "aria-label": "Recent sessions" });
  const input = h("input", {
    type: "search", placeholder: "Search sessions", "aria-label": "Search sessions",
    role: "combobox", "aria-controls": "finder-results", "aria-expanded": "true", "aria-autocomplete": "list",
  }) as HTMLInputElement;
  const more = h("button", { class: "finder-more", hidden: true, onclick: () => showMore() }, "Show more");
  const title = h("div", { class: "finder-heading muted small" }, "Recent sessions");
  let sel = 0;
  let all: any[] = [];
  let shown = PAGE;

  const confirmOtherAccount = (it: any): Promise<boolean> => new Promise((resolve) => {
    const cur = S.accounts.find((x: any) => x.id === S.activeAccountId);
    const c = modal(`This session belongs to ${it.accountAlias}`, h("div", { class: "cross-account" },
      h("p", null, h("strong", null, `Opening it switches the app to ${it.accountAlias}.`), ` Claude keeps working with ${it.accountAlias}'s sign-in and allowance${cur ? `. ${cur.alias}'s sessions keep running in the background` : ""}.`),
      cur && h("p", { class: "muted" }, `Claude Code keeps each account's conversations in that account's private profile, so ${cur.alias} cannot pick up this conversation directly. To move the work to ${cur.alias}: open it, then More › Hand over and share › Transfer ownership.`),
      h("div", { class: "actions" },
        h("button", { onclick: () => { c.remove(); resolve(false); } }, "Cancel"),
        h("button", { class: "primary", onclick: () => { c.remove(); resolve(true); } }, `Switch to ${it.accountAlias} and open`))), { onClose: () => resolve(false) });
  });
  const open = async (it: any, copy = false) => {
    if (!it.canResume && !(copy && it.kind === "external")) { toast(it.note ?? "This session cannot be resumed here.", "failure"); return; }
    if (it.accountId !== S.activeAccountId && !(await confirmOtherAccount(it))) return;
    const r = await call("finder.open", { kind: it.kind, id: it.id, accountId: it.accountId, viewId: it.openViewId, copy });
    if (!r.ok) { toast(r.error ?? "Could not open", "failure"); return; }
    if (r.message) toast(r.message, "info");
    dlg.remove();
    onOpened();
  };
  const remove = async (it: any) => {
    const r = await call("finder.remove", { kind: it.kind, id: it.id });
    if (!r.ok) { toast(r.error ?? "Not deleted", "failure"); return; }
    all = all.filter((x) => x !== it); render();
    const text = `Deleted "${it.title}" and its Claude Code files.`;
    if (undo) undo(text, r.resultId ?? undefined, () => { if (dlg.isConnected) { search(); search.flush(); } });
    else toast(text, "success");
  };
  const showMenu = (it: any, x: number, y: number) => {
    openMenu(input, [
      it.accountId !== S.activeAccountId && { heading: `Switches to ${it.accountAlias}` },
      { label: it.openViewId ? "Go to tab" : "Resume session", onClick: () => open(it) },
      it.kind === "external" && { label: "Open as a separate copy", detail: "the original is not changed", onClick: () => open(it, true) },
      "sep",
      { label: "Delete session", detail: "Ctrl+Z undoes it for a moment", danger: true, onClick: () => remove(it) },
    ], { x, y });
  };
  const card = (it: any, i: number) => {
    const summary = h("div", { class: "fc-summary" }, it.userNote ? `📝 ${it.userNote}` : "");
    if (!it.userNote) void summaryFor(it).then((s) => { summary.textContent = s ?? it.preview ?? ""; });
    return h("div", {
      class: "finder-row finder-card" + (i === sel ? " sel" : "") + (it.canResume ? "" : " disabled"), role: "option", "aria-selected": i === sel, id: `finder-row-${i}`,
      "aria-label": `${it.title}, ${it.accountAlias}, ${relTime(it.lastActive)}, ${it.folder}${it.openViewId ? ", open in a tab" : ""}`,
      style: { "--acc": it.accountColor }, title: `${it.fullPath}\n${it.accountAlias}${it.accountEmail ? ` — ${it.accountEmail}` : ""}${it.note ? `\n${it.note}` : ""}\nRight-click to delete`,
      onclick: () => open(it), oncontextmenu: (e: MouseEvent) => { e.preventDefault(); sel = i; markSel(); showMenu(it, e.clientX, e.clientY); },
      onmouseenter: () => { sel = i; markSel(); },
    },
      h("div", { class: "fc-head" },
        h("span", { class: "fr-title" }, it.title),
        h("span", { class: "fc-acc", title: it.accountEmail ? `${it.accountAlias} — ${it.accountEmail}` : it.accountAlias }, h("span", { class: "acc-dot", "aria-hidden": "true" }), it.accountAlias)),
      summary,
      h("div", { class: "fc-foot" },
        h("span", { class: "fr-folder" }, "‎" + it.folder + "‎"),
        it.openViewId && h("span", { class: "fr-state open" }, "Open in a tab"),
        it.kind === "external" && h("span", { class: "fr-state" }, "Outside the app"),
        h("span", { class: "fr-time", title: new Date(it.lastActive).toLocaleString() }, relTime(it.lastActive))));
  };
  const markSel = () => {
    results.querySelectorAll(".finder-row").forEach((el, i) => { el.classList.toggle("sel", i === sel); el.setAttribute("aria-selected", String(i === sel)); });
    if (results.querySelector(`#finder-row-${sel}`)) input.setAttribute("aria-activedescendant", `finder-row-${sel}`); else input.removeAttribute("aria-activedescendant");
  };
  const render = () => {
    clear(results);
    if (all.length === 0) results.appendChild(h("div", { class: "empty" }, input.value ? "No matching sessions." : "No sessions yet. Press + New session to start one."));
    all.slice(0, shown).forEach((it, i) => results.appendChild(card(it, i)));
    more.hidden = shown >= all.length;
    markSel();
  };
  const showMore = () => {
    if (shown >= all.length) return;
    const from = shown; shown += PAGE;
    all.slice(from, shown).forEach((it, k) => results.appendChild(card(it, from + k)));
    more.hidden = shown >= all.length;
  };
  results.addEventListener("scroll", () => { if (results.scrollTop + results.clientHeight > results.scrollHeight - 60) showMore(); });
  let searchId = 0;
  const search = debounce(async () => {
    const id = ++searchId;
    results.setAttribute("aria-busy", "true");
    const r = await call<any>("finder.search", { query: input.value, filter });
    if (id !== searchId || !dlg.isConnected) return;
    results.setAttribute("aria-busy", "false");
    if (!r.ok || !r.data) {
      all = [];
      clear(recent);
      more.hidden = true;
      input.removeAttribute("aria-activedescendant");
      clear(results).append(h("div", { role: "alert" }, r.error || "Could not load sessions.",
        h("button", { onclick: () => { input.focus(); search(); search.flush(); } }, "Retry")));
      return;
    }
    all = r.data.results; sel = 0; shown = PAGE;
    if (filter === "all" && !input.value) renderRecent();
    render();
    results.scrollTop = 0;
  }, 120);
  input.addEventListener("input", () => { searchId++; all = []; clear(results); more.hidden = true; markSel(); search(); });
  const columns = () => {
    const cards = [...results.querySelectorAll<HTMLElement>(".finder-row")];
    const top = cards[0]?.offsetTop;
    return Math.max(1, cards.filter((c) => c.offsetTop === top).length);
  };
  input.addEventListener("keydown", (e) => {
    const count = Math.min(all.length, shown);
    const move = (d: number) => {
      const next = sel + d;
      if (next >= count && count < all.length) showMore();
      sel = Math.max(0, Math.min(Math.min(all.length, shown) - 1, next)); markSel();
      results.querySelectorAll(".finder-row")[sel]?.scrollIntoView({ block: "nearest" }); e.preventDefault();
    };
    if (e.key === "ArrowDown") move(columns());
    else if (e.key === "ArrowUp") move(-columns());
    else if (e.key === "ArrowRight" && !input.value) move(1);
    else if (e.key === "ArrowLeft" && !input.value) move(-1);
    else if (e.key === "Enter" && all[sel]) { open(all[sel]); e.preventDefault(); }
    else if ((e.key === "ContextMenu" || (e.shiftKey && e.key === "F10")) && all[sel]) {
      const el = results.querySelectorAll(".finder-row")[sel]?.getBoundingClientRect();
      if (el) { kbMenu = true; setTimeout(() => { kbMenu = false; }, 400); showMenu(all[sel], el.left + 40, el.bottom); }
      e.preventDefault();
    }
  });
  let kbMenu = false;
  input.addEventListener("contextmenu", (e) => { if (kbMenu) { kbMenu = false; e.preventDefault(); } });
  const recent = h("div", { class: "chips recent-folders" });
  const recentFolders = () => [...new Set(all.filter((x) => x.kind === "mission" && x.accountId === S.activeAccountId).map((x) => x.fullPath as string))].slice(0, 3);
  const renderRecent = () => {
    clear(recent);
    const list = recentFolders();
    if (!list.length) return;
    recent.append(h("span", { class: "muted small" }, "or start in:"),
      ...list.map((f) => h("button", { class: "chip", title: `New session in ${f}`, onclick: () => startIn(f) }, "‎" + (f.split(/[\\/]/).filter(Boolean).pop() ?? f))));
  };
  let starting = false;
  const busy = (on: boolean) => {
    starting = on;
    dlg?.querySelectorAll<HTMLButtonElement>(".finder-start, .recent-folders button").forEach((b) => { b.disabled = on; });
    dlg?.setAttribute("aria-busy", String(on));
  };
  const startIn = async (folder?: string) => {
    if (starting) return;
    busy(true);
    try { await startSession(toast, () => { dlg.remove(); onOpened(); }, folder, recentFolders()[0]); }
    finally { busy(false); }
  };
  const startBtn = h("button", { class: "primary finder-start", title: "Choose a project folder and start Claude there", onclick: () => startIn() }, "+ New session");
  const dlg = modal("Sessions", h("div", { class: "finder" },
    h("div", { class: "finder-bar" }, startBtn, input),
    recent,
    title, results, more), { wide: true, onClose: closeMenu });
  search();
  search.flush();
  input.focus();
}

function riskWaiver(title: string, intro: string, risks: string[], agree: string, accept: string): Promise<boolean> {
  return new Promise((resolve) => {
    let done = false;
    const finish = (v: boolean) => { if (done) return; done = true; dlg.remove(); resolve(v); };
    const ok = h("button", { class: "danger", disabled: true, dataset: { fk: "waiver-accept" }, onclick: () => finish(true) }, accept) as HTMLButtonElement;
    const box = h("input", { type: "checkbox", dataset: { fk: "waiver-agree" }, onchange: () => { ok.disabled = !box.checked; } }) as HTMLInputElement;
    const dlg = modal(title, h("div", { class: "waiver" },
      h("p", null, intro),
      h("ul", { class: "waiver-risks" }, ...risks.map((r) => h("li", null, r))),
      h("label", { class: "row check" }, box, h("span", null, agree)),
      h("div", { class: "actions" },
        h("button", { class: "primary", onclick: () => finish(false) }, "Cancel"),
        ok)), { onClose: () => { if (!done) { done = true; resolve(false); } } });
  });
}

export const TURBO_RISKS = [
  "Claude runs commands, edits and deletes files, installs software and uses the network without asking you first.",
  "Turbo ignores the project folder limit and your folder and website lists. Anything your Windows account can reach can change.",
  "Files deleted or changed outside the project, sent messages, pushed code, payments and installed software cannot be undone by this app.",
  "A wrong or misunderstood instruction, or a harmful file or web page that Claude reads, can lead to data loss, leaked secrets or a broken system.",
  "You are responsible for everything Claude does in Turbo. Keep backups of anything important.",
];

export async function turboWaiver(S: any, t?: any): Promise<boolean> {
  if (S?.settings?.turboRiskAccepted) return true;
  const ok = await riskWaiver("Turn on Turbo?",
    `${t ? `“${t.title || "This session"}” would` : "Sessions would"} run in Turbo: Claude acts on its own, with no permission prompts. This is shown only once.`,
    TURBO_RISKS, "I understand these risks and accept them for every session I run in Turbo.", "Accept risks and turn on Turbo");
  if (!ok) return false;
  const r = await call("risk.accept", { kind: "turbo" });
  if (!r.ok) return false;
  if (S?.settings) S.settings.turboRiskAccepted = true;
  return true;
}

export const UPDATE_RISKS = [
  "You will not hear about new versions of Claude Code, Node.js or npm.",
  "Old versions can have security holes that are already fixed in newer ones.",
  "Claude Code may stop working, or sign-in and usage readings may fail, when the service changes and your version is too old.",
  "Bug fixes and new models in newer versions will not reach you until you update by hand.",
];

export function updatesWaiver(): Promise<boolean> {
  return riskWaiver("Turn off update checks?", "The app checks for updates each time it starts. If you turn this off:",
    UPDATE_RISKS, "I understand these risks and will check for updates myself.", "Accept risks and turn off");
}

export function openAddAccount(S: any, toast: Toast, done?: () => void) {
  const hasExisting = S.accounts.some((a: any) => a.kind === "ExistingLogin");
  let step = 1;
  let kind = "Subscription";
  const suggested: Record<string, string> = { Subscription: S.accounts.length ? "Work" : "Personal", ApiKey: "API", ExistingLogin: "My Claude" };
  const alias = h("input", { type: "text", maxlength: 40, "aria-label": "Account name", placeholder: "For example Personal or Work" }) as HTMLInputElement;
  const key = h("input", { type: "password", autocomplete: "off", spellcheck: false, "aria-label": "API key", placeholder: "sk-ant-…" }) as HTMLInputElement;
  const keyHint = h("div", { class: "small", role: "status" });
  const body = h("div", { class: "wizard" });
  let busy = false;
  const keyOk = () => /^sk-ant-[A-Za-z0-9_-]{20,}$/.test(key.value.trim());
  const checkKey = () => {
    const v = key.value.trim();
    keyHint.className = "small " + (v && !keyOk() ? "warn-text" : "muted");
    keyHint.textContent = !v ? "Paste the key you created in the Anthropic Console." : keyOk() ? "Looks right. It is stored encrypted for your Windows user and never shown again." : "This does not look like an API key. It starts with sk-ant-.";
    renderNav();
  };
  key.addEventListener("input", checkKey);
  alias.addEventListener("input", () => renderNav());
  const nav = h("div", { class: "wizard-nav" });
  const steps = h("ol", { class: "wizard-steps", "aria-label": "Steps" });
  const content = h("div", { class: "wizard-content" });
  const choice = (k: string, icon: string, title: string, text: string) => h("button", {
    class: "wizard-choice" + (kind === k ? " on" : ""), role: "radio", "aria-checked": String(kind === k), dataset: { fk: "kind-" + k },
    onclick: () => { kind = k; alias.value = alias.value.trim() && !Object.values(suggested).includes(alias.value) ? alias.value : suggested[k]; step = 2; render(); },
  }, h("span", { class: "wizard-icon", "aria-hidden": "true" }, icon), h("span", null, h("strong", null, title), h("small", null, text)));
  const canNext = () => step === 2 ? alias.value.trim().length > 0 && (kind !== "ApiKey" || keyOk()) : true;
  const renderNav = () => {
    clear(nav);
    if (step > 1) nav.append(h("button", { disabled: busy, onclick: () => { step--; render(); } }, "Back"));
    nav.append(h("span", { class: "grow" }));
    if (step === 2) nav.append(h("button", { class: "primary", disabled: !canNext() || busy, dataset: { fk: "wizard-next" }, onclick: finish }, kind === "Subscription" ? "Next: sign in" : "Add account"));
  };
  const render = () => {
    clear(steps).append(...["Choose", "Name", kind === "ApiKey" ? "Done" : "Sign in"].map((n, i) => h("li", { class: i + 1 < step ? "done" : i + 1 === step ? "now" : "", "aria-current": i + 1 === step ? "step" : null }, n)));
    clear(content);
    if (step === 1) {
      content.append(h("h3", null, "How do you use Claude?"),
        h("div", { class: "wizard-choices", role: "radiogroup", "aria-label": "Account type" },
          choice("Subscription", "✉", "I have a Claude plan (Pro, Max, Team)", "Sign in with your email in the browser. Usage comes from your plan."),
          choice("ApiKey", "🔑", "I have an API key", "From the Anthropic Console. Each message is billed to the key's organization."),
          !hasExisting && choice("ExistingLogin", "💻", "Use the Claude Code already signed in on this PC", "No sign-in needed if you already use the claude command.")),
        h("p", { class: "muted small" }, "Not sure? Choose the first one. You can add more accounts later and switch between them at any time."));
    } else if (step === 2) {
      content.append(h("h3", null, "Give it a name"),
        h("label", { class: "field" }, "Name shown in the app", alias),
        h("p", { class: "muted small" }, "You can change it later: click the name in Settings › Accounts."));
      if (kind === "ApiKey") {
        content.append(h("label", { class: "field" }, "API key", h("div", { class: "row" }, key, revealButton(key),
            h("button", { type: "button", onclick: async () => { const r = await call<string>("clipboard.read"); if (r.ok && r.data) { key.value = r.data.trim(); checkKey(); } else toast("Nothing to paste. Copy the key first.", "info"); } }, "Paste"))),
          keyHint,
          h("p", { class: "small" }, "No key yet? ", h("a", { href: "#", onclick: (e: Event) => { e.preventDefault(); void call("openExternal", { url: "https://console.anthropic.com/settings/keys" }); } }, "Create one in the Anthropic Console"), ", then copy it and come back."));
        checkKey();
      }
      if (kind === "ExistingLogin") content.append(h("p", { class: "muted small" }, "This login is shared with Claude Code outside the app."));
      setTimeout(() => (kind === "ApiKey" && alias.value ? key : alias).focus(), 0);
    }
    renderNav();
  };
  async function finish() {
    if (!canNext() || busy) return;
    busy = true;
    renderNav();
    alias.readOnly = key.readOnly = true;
    const r = await call("accounts.add", { kind, alias: alias.value.trim(), apiKey: kind === "ApiKey" ? key.value.trim() : null });
    if (!r.ok) {
      busy = false;
      alias.readOnly = key.readOnly = false;
      if (key.type === "text") body.querySelector<HTMLButtonElement>(".reveal")?.click();
      toast(r.error ?? "Could not add", "failure");
      renderNav();
      return;
    }
    key.value = "";
    const id = r.resultId;
    if (!id) { dlg.remove(); toast("Account added. Select it in Settings.", "info"); return; }
    const activate = async () => {
      if (!dlg.isConnected) return;
      const switched = await call("accounts.switch", { accountId: id });
      if (!switched.ok) {
        step = 3;
        clear(body).append(h("p", { role: "alert" }, "Account added, but switching failed. " + (switched.error ?? "")),
          h("button", { class: "primary", onclick: (e: MouseEvent) => { (e.currentTarget as HTMLButtonElement).disabled = true; void activate(); } }, "Retry switch"));
        body.querySelector("button")?.focus();
        return;
      }
      await ready();
    };
    const ready = async () => {
      dlg.remove();
      done?.();
      const added = { id, alias: alias.value.trim(), kind };
      if (kind === "Subscription") openSignIn(added, toast);
      else if (kind === "ExistingLogin") {
        const st = await call<any>("accounts.authStatus", { accountId: id });
        if (st.ok && st.data?.loggedIn) toast(`${added.alias} is ready${st.data.email ? " · " + st.data.email : ""}.`, "success");
        else openSignIn(added, toast);
      } else toast(`${added.alias} is ready. The key is checked when the first session starts.`, "success");
    };
    await activate();
  }
  body.append(steps, content, nav);
  body.addEventListener("keydown", (e) => { if (e.key === "Enter" && step === 2 && (e.target as HTMLElement).tagName === "INPUT") { e.preventDefault(); void finish(); } });
  render();
  const dlg = modal("Add an account", body, { dirty: () => step !== 3 && (key.value !== "" || (step === 2 && alias.value.trim() !== suggested[kind])), onClose: () => { key.value = ""; } });
}

const SETTINGS_SECTION_KEY = "att.settingsSection";
let lastSettingsSection = (() => { try { return localStorage.getItem(SETTINGS_SECTION_KEY) || "General"; } catch { return "General"; } })();
const RESETTABLE_SECTIONS = new Set(["General", "Usage", "Appearance", "Storage"]);
const SECTION_ALIAS: Record<string, string> = { History: "Storage", Data: "Storage" };

export function revealButton(input: HTMLInputElement): HTMLButtonElement {
  const b = h("button", { type: "button", class: "icon reveal", title: "Show key", "aria-label": "Show key", "aria-pressed": "false", onclick: () => {
    const show = input.type === "password";
    input.type = show ? "text" : "password";
    b.setAttribute("aria-pressed", String(show));
    b.title = show ? "Hide key" : "Show key";
    b.setAttribute("aria-label", b.title);
    b.textContent = show ? "🙈" : "👁";
  } }, "👁") as HTMLButtonElement;
  return b;
}

export function openReplaceKey(a: any, toast: Toast, done?: () => void) {
  const key = h("input", { type: "password", autocomplete: "off", spellcheck: false, "aria-label": "New API key", placeholder: "sk-ant-…" }) as HTMLInputElement;
  const hint = h("div", { class: "small muted", role: "status" }, "Paste the new key from the Anthropic Console.");
  const ok = () => /^sk-ant-[A-Za-z0-9_-]{20,}$/.test(key.value.trim());
  const save = h("button", { class: "primary", disabled: true, onclick: async () => {
    if (!ok()) return;
    save.disabled = true;
    const r = await call("accounts.setKey", { accountId: a.id, apiKey: key.value.trim() });
    if (!r.ok) { toast(r.error ?? "The key was not saved.", "failure"); save.disabled = false; return; }
    key.value = "";
    toast(r.message ?? "Key replaced.", "success");
    dlg.remove();
    done?.();
  } }, "Replace key") as HTMLButtonElement;
  const check = () => {
    const v = key.value.trim();
    hint.className = "small " + (v && !ok() ? "warn-text" : "muted");
    hint.textContent = !v ? "Paste the new key from the Anthropic Console." : ok() ? "Looks right. It is stored encrypted for your Windows user." : "This does not look like an API key. It starts with sk-ant-.";
    save.disabled = !ok();
  };
  key.addEventListener("input", check);
  key.addEventListener("keydown", (e) => { if (e.key === "Enter") { e.preventDefault(); save.click(); } });
  const dlg = modal(`Replace API key · ${a.alias}`, h("div", { class: "wizard" },
    h("p", null, "The old key is removed. Sessions you start from now on use the new key; running sessions keep the old one until they stop."),
    h("label", { class: "field" }, "New API key", h("div", { class: "row" }, key, revealButton(key),
      h("button", { type: "button", onclick: async () => { const r = await call<string>("clipboard.read"); if (r.ok && r.data) { key.value = r.data.trim(); check(); } else toast("Nothing to paste. Copy the key first.", "info"); } }, "Paste"))),
    hint,
    h("div", { class: "actions" }, h("button", { onclick: () => (dlg as any).requestClose() }, "Cancel"), save)),
    { dirty: () => key.value !== "", onClose: () => { key.value = ""; } });
}

export async function openSettings(S: any, toast: Toast, section?: string) {
  const s = { ...S.settings };
  let current = "General";
  let seq = 0;
  let idn = 0;
  const nid = (p: string) => `set-${p}-${++idn}`;
  const patch = (p: Record<string, unknown>) => call("settings.update", { patch: p }).then((r) => { if (!r.ok) toast(r.error ?? "Not saved", "failure"); return r.ok; });
  const reset = (name: string) => call<any>("settings.reset", { name });
  const nav = h("nav", { class: "settings-nav", "aria-label": "Settings sections" });
  const pane = h("div", { class: "settings-pane", "aria-live": "off" });
  const search = h("input", { type: "search", class: "settings-search", placeholder: "Search settings", "aria-label": "Search settings" }) as HTMLInputElement;
  const helpLine = (id: string | undefined, text?: string) => text ? h("div", { class: "muted small help", id }, text) : null;
  const infoBtn = (hid: string | undefined, label: string) => {
    if (!hid) return null;
    const b = h("button", { type: "button", class: "info-btn", "aria-label": `About: ${label}`, "aria-expanded": "false", "aria-controls": hid, title: "Show what this does",
      onclick: (e: MouseEvent) => {
        e.preventDefault(); e.stopPropagation();
        const open = !!document.getElementById(hid)?.classList.toggle("open");
        b.setAttribute("aria-expanded", String(open));
      } }, "ⓘ");
    return b;
  };

  const check = (name: string, label: string, help?: string, opts: { disabled?: boolean; onChange?: () => void; checked?: boolean; patch?: (on: boolean) => Record<string, unknown> } = {}) => {
    const hid = help ? nid("h") : undefined, cid = nid("c");
    return h("div", { class: "row check" + (opts.disabled ? " is-disabled" : "") },
      h("input", { type: "checkbox", id: cid, checked: opts.checked ?? !!s[name], disabled: opts.disabled, "aria-describedby": hid, dataset: { setting: name },
        onchange: async (e: any) => { const on = e.target.checked; const change = opts.patch ? opts.patch(on) : { [name]: on }; e.target.disabled = true; const ok = await patch(change); e.target.disabled = false; if (!ok) { e.target.checked = !on; return; } Object.assign(s, change); opts.onChange?.(); } }),
      h("div", null, h("label", { for: cid }, label), infoBtn(hid, label), helpLine(hid, help)));
  };

  const num = (name: string, label: string, opts: { min?: number; max?: number; step?: number; scale?: number; unit?: string; help?: string; disabled?: boolean } = {}) => {
    const scale = opts.scale ?? 1;
    const shown = () => String(Math.round((Number(s[name]) / scale) * 100) / 100);
    const iid = nid("n"), uid2 = nid("u"), hid = opts.help ? nid("h") : undefined;
    const inp = h("input", { type: "number", id: iid, value: shown(), min: opts.min, max: opts.max, step: opts.step ?? 1, disabled: opts.disabled, dataset: { setting: name },
      "aria-describedby": [opts.unit ? uid2 : "", hid ?? ""].filter(Boolean).join(" ") || undefined }) as HTMLInputElement;
    inp.addEventListener("change", async () => {
      const raw = inp.value.trim();
      const n = Number(raw);
      const range = `${opts.min ?? 0}–${opts.max ?? "∞"}${opts.unit ? " " + opts.unit : ""}`;
      if (!raw || !Number.isFinite(n)) { inp.value = shown(); toast(`${label}: enter a number (${range}).`, "failure"); return; }
      const c = Math.min(opts.max ?? Infinity, Math.max(opts.min ?? -Infinity, n));
      if (c !== n) { inp.value = String(c); toast(`${label}: use ${range}. Set to ${c}${opts.unit ? " " + opts.unit : ""}.`, "info"); }
      inp.disabled = true;
      if (await patch({ [name]: c * scale })) s[name] = c * scale;
      inp.value = shown();
      inp.disabled = false;
    });
    return h("div", { class: "setting" + (opts.disabled ? " is-disabled" : "") },
      h("div", { class: "row" }, h("label", { for: iid }, label), infoBtn(hid, label), h("span", { class: "grow" }), inp, opts.unit && h("span", { class: "muted unit", id: uid2 }, opts.unit),
        h("button", {
          class: "link", disabled: opts.disabled, "aria-label": `Reset ${label} to default`, onclick: async () => {
            const r = await reset(name);
            if (!r.ok || typeof r.data !== "number") { toast(r.error ?? "Not reset", "failure"); return; }
            s[name] = r.data;
            inp.value = shown();
            toast("Reset to default");
          },
        }, "Reset")),
      helpLine(hid, opts.help));
  };

  const select = (name: string, label: string, values: [string, string][], opts: { help?: string; numeric?: boolean; extra?: (v: string) => string; onPick?: (v: string) => boolean | Promise<boolean> } = {}) => {
    const iid = nid("s"), hid = opts.help ? nid("h") : undefined;
    const cur = String(s[name] ?? "");
    const list = values.slice();
    if (opts.extra && cur && !list.some(([v]) => v.toLowerCase() === cur.toLowerCase())) list.push([cur, opts.extra(cur)]);
    const sel = h("select", { id: iid, "aria-describedby": hid, dataset: { setting: name } },
      ...list.map(([v, t]) => h("option", { value: v, selected: cur.toLowerCase() === v.toLowerCase() }, t))) as HTMLSelectElement;
    let prev = sel.value;
    sel.addEventListener("change", async () => {
      const v = sel.value;
      if (opts.onPick && !(await opts.onPick(v))) { sel.value = prev; return; }
      const value = opts.numeric ? Number(v) : v;
      sel.disabled = true;
      if (await patch({ [name]: value })) { prev = v; s[name] = value; }
      else sel.value = prev;
      sel.disabled = false;
    });
    return h("div", { class: "setting" }, h("div", { class: "row" }, h("label", { for: iid }, label), infoBtn(hid, label), h("span", { class: "grow" }), sel), helpLine(hid, opts.help));
  };

  const refresh = async (focus?: string) => {
    const r = await call<any>("state");
    if (r.ok && r.data) { S = r.data; Object.assign(s, S.settings); }
    await show(current, focus);
  };
  const rerender = (focus?: string) => show(current, focus);

  const unavailable = (section: string, message: string) => [
    h("div", { role: "alert" }, message, " ", h("button", { onclick: () => { search.value = ""; show(section); } }, "Retry")),
  ];
  const sections: Record<string, () => Promise<Node[]> | Node[]> = {
    General: () => {
      const startsWithWindows = !!s.startWithWindows && !s.neverStartAutomatically;
      return [
        select("defaultMode", "Default permission mode", [["Project", "Project"], ["Restricted", "Restricted"], ["Turbo", "Turbo"]], {
          help: "Project: Claude works inside the project folder and risky actions are blocked (a policy, not an OS sandbox). Restricted: Claude asks every time. Turbo: Claude never asks.",
          onPick: (v) => v !== "Turbo" || turboWaiver(S),
        }),
        check("simpleMode", "Show Live changes and context %", "Adds a Live changes button and the context use to each session.", {
          checked: !s.simpleMode, patch: (on) => ({ simpleMode: !on }), onChange: () => rerender('[data-setting="simpleMode"]'),
        }),
        select("noteKind", "My session notes", [["audio", "Voice memo (default)"], ["text", "Text note"]], {
          help: "What the note button on each session does. Voice memo records your microphone for up to 2 minutes; Text note lets you type or dictate one line.",
        }),
        h("h4", { class: "settings-group" }, "While working"),
        select("idleNavigateSeconds", "Jump to a resumed tab", [["0", "Never, just suggest"], ["5", "After 5 s"], ["10", "After 10 s"], ["30", "After 30 s"], ["60", "After 1 min"]], {
          numeric: true, extra: (v) => `After ${v} s`,
          help: "When a waiting session continues, the app can switch to its tab for you. It never switches while you type or a dialog is open.",
        }),
        h("h4", { class: "settings-group" }, "Startup and restart"),
        check("closeToTray", "Keep running when closed", "Closing the window leaves your sessions running in the tray. Use Exit in the tray menu to stop everything."),
        check("restoreTabs", "Reopen tabs on startup", "Opens the tabs you had last time. Applies at the next start."),
        check("resumeAfterWindowsRestart", "Resume after Windows restarts", "Reopens the app and continues working sessions after Windows restarts. If you exit the app yourself, it stays closed."),
        check("autoResumeAfterRestart", "Auto-send queue after reopening", "After you exit and open the app again, waiting messages are sent by themselves. Off: they wait for you."),
        check("startWithWindows", "Start with Windows", "Opens the app every time you sign in to Windows.", {
          checked: startsWithWindows, patch: (on) => ({ startWithWindows: on, neverStartAutomatically: !on }), onChange: () => rerender('[data-setting="startWithWindows"]'),
        }),
        check("startMinimized", "Start in the tray", startsWithWindows ? "The app starts in the tray instead of opening a window." : "Turn on Start with Windows first.", { disabled: !startsWithWindows }),
        h("details", { class: "advanced" }, h("summary", null, "Advanced"),
          num("staggerSeconds", "Wait between session starts", { min: 0, max: 60, unit: "s", help: "Gives each session a moment to start, so they don't all reach Claude at the same time." }),
          num("maxConcurrentStarts", "Sessions starting at once", { min: 1, max: 10, help: "How many sessions may start at the same moment." })),
      ];
    },
    Usage: () => {
      const off = !s.usageDecisionsEnabled;
      return [
        check("usageDecisionsEnabled", "Ask me near usage limits", "Sessions pause before their next step and the app asks whether to continue, wait or hand over.", { onChange: () => rerender('[data-setting="usageDecisionsEnabled"]') }),
        num("fiveHourThreshold", "5-hour limit: ask at", { min: 50, max: 99, unit: "%", disabled: off, help: "When this much of your 5-hour allowance is used, sessions pause and the app asks what to do." }),
        num("fiveHourMinRemainingHours", "Skip if it resets within", { min: 0, max: 5, step: 0.5, unit: "h", disabled: off, help: "No question when the 5-hour limit resets within this time: sessions just keep going." }),
        num("weeklyThreshold", "Weekly limit: ask at", { min: 50, max: 99.5, step: 0.5, unit: "%", disabled: off, help: "When this much of your weekly allowance is used, sessions pause and the app asks what to do." }),
        check("earlyHint90", "Warn me at 90%", "Shows a banner from 90% until your \"ask at\" limit, so you can finish or hand over long tasks in time."),
        h("p", { class: "muted small" }, "Readings come from Claude Code itself. Subscription percentages appear after the first reply in a session."),
      ];
    },
    Appearance: () => [
      select("theme", "Theme", [["system", "Match Windows"], ["dark", "Dark"], ["light", "Light"], ["contrast", "High contrast"]], {
        help: "Match Windows follows your Windows light or dark mode. The ☀/☾ button in the header switches too.",
      }),
      check("reducedMotion", "Reduce motion", "Turns off animations. The Windows setting for this is followed too."),
      h("h4", { class: "settings-group" }, "Message box"),
      check("ctrlEnterToSend", "Send with Ctrl+Enter", "Enter adds a new line. Turn off to send with Enter."),
      check("wordWrap", "Wrap long lines", "Long lines in the message box continue on the next line instead of scrolling sideways."),
      num("editorFontSize", "Text size", { min: 10, max: 28, unit: "px", help: "Size of the text in the message box. The conversation follows Ctrl+Plus and Ctrl+Minus." }),
    ],
    Storage: async () => {
      const [st, ds] = await Promise.all([call<any>("storage"), call<any>("data.summary")]);
      if (!st.ok || !st.data || !ds.ok || !ds.data) return unavailable("Storage", st.error || ds.error || "Storage information is unavailable.");
      const d = st.data ?? {};
      const dd = ds.data ?? {};
      const foldersId = nid("f");
      const folders = h("textarea", {
        id: foldersId, class: "mono", rows: 4, "aria-describedby": foldersId + "-h",
        onchange: async (e: any) => {
          const entries = e.target.value.split(/\r?\n/).map((x: string) => x.trim()).filter(Boolean);
          const bad = entries.filter((x: string) => /:/.test(x) || x.replace(/\\/g, "/").split("/").some((p: string) => p === ".." || p === "."));
          const excludePatterns = entries.filter((x: string) => !bad.includes(x)).map((x: string) => x.replace(/\\/g, "/").replace(/^\/+|\/+$/g, ""));
          foldersWarn.textContent = bad.length ? `Not saved: ${bad.join(", ")}. Use a folder name or a path inside the project, like src/generated.` : "";
          foldersWarn.hidden = !bad.length;
          if (await patch({ excludePatterns })) { s.excludePatterns = excludePatterns; if (bad.length) e.target.value = excludePatterns.join("\n"); } else e.target.value = (s.excludePatterns ?? []).join("\n");
        },
      }) as HTMLTextAreaElement;
      folders.value = (s.excludePatterns ?? []).join("\n");
      const foldersWarn = h("p", { class: "warn-text", role: "alert", hidden: true }) as HTMLElement;
      const boxes: Record<string, HTMLInputElement> = {};
      const opt = (key: string, label: string, detail: string) => {
        boxes[key] = h("input", { type: "checkbox" }) as HTMLInputElement;
        return h("label", { class: "row check" }, boxes[key], h("div", null, h("strong", null, label), h("div", { class: "muted small" }, detail)));
      };
      const confirmIn = h("input", { type: "text", placeholder: "Type REMOVE to confirm", autocomplete: "off", "aria-label": "Type REMOVE to confirm" }) as HTMLInputElement;
      const gb = 1024 ** 3;
      return [
        select("retentionHours", "Keep change history for", [["12", "12 hours"], ["24", "1 day"], ["72", "3 days"], ["168", "7 days"]], {
          numeric: true, extra: (v) => `${v} hours`,
          help: "Older file versions are removed after this time. Undo and checkpoints only reach back this far. History, checkpoints, usage readings and handover backups go first, oldest first when space runs short. Current drafts, queued messages, sign-ins and open handovers are never removed.",
        }),
        num("storageBudgetBytes", "Max disk space", { min: 0.1, max: 200, step: 0.1, scale: gb, unit: "GB", help: "When history reaches this size, the oldest parts are removed first." }),
        check("adaptiveLowSpace", "Shrink history when disk is low", "Shrinks history by itself so at least 5 GB stay free on the drive."),
        h("div", { class: "field" },
          h("div", { class: "row" }, h("label", { class: "grow", for: foldersId }, "Never record these folders"),
            h("button", { class: "link", onclick: async () => {
              const r = await reset("excludePatterns");
              if (!r.ok || !Array.isArray(r.data)) { toast(r.error ?? "Not reset", "failure"); return; }
              s.excludePatterns = r.data;
              folders.value = r.data.join("\n");
              toast("The default folder list is back.");
            } }, "Restore default list")),
          folders, foldersWarn,
          h("div", { class: "muted small", id: foldersId + "-h" }, "One per line: a folder name (skipped anywhere) or a path inside the project like src/generated. Changes there are not saved. Secret files (.env, keys, credentials) are never recorded.")),
        h("div", { class: "row" }, h("span", { class: "grow", title: `Kept data: ${bytes(d.protectedBytes)} · ${d.root ?? ""}` }, `Using ${bytes(d.used)} of ${bytes(d.limit)}`),
          h("button", { dataset: { fk: "cleanup" }, onclick: async () => { const r = await call<any>("cleanupNow"); toast(r.ok ? `Cleanup freed ${bytes(r.data?.bytesFreed)}` : r.error ?? "Cleanup failed", r.ok ? "success" : "failure"); if (r.ok) await rerender(); } }, "Clean up now")),
        d.captureStopped && h("p", { class: "warn-text" }, "The limit is reached: new file versions are not saved (shown as gaps in history). Drafts, queues and sign-ins are kept."),
        h("details", null, h("summary", null, "What is stored"),
          h("div", { class: "muted small" }, `Kept data: ${bytes(d.protectedBytes)} · in ${d.root ?? ""}`),
          h("div", { class: "list small" }, ...(d.parts ?? []).map((p: any) => h("div", { class: "row", title: p.note ?? "" }, h("span", { class: "grow" }, p.name),
            h("span", { class: p.protected ? "badge" : "badge ok" }, p.protected ? "kept" : "removable"), h("span", null, " ", bytes(p.bytes)))))),
        d.limit != null && d.protectedBytes > d.limit && h("p", { class: "warn-text" }, "Kept data alone is larger than the limit. It holds current work, sign-ins or unfinished restores and is never removed automatically."),
        h("h3", null, "Backup and reset"),
        h("div", { class: "actions start" },
          h("button", { dataset: { fk: "export" }, title: "A backup holds your settings only: no accounts, keys, sessions or history.", onclick: async () => { const r = await call("settings.export"); toast(r.ok ? r.message ?? "Exported" : r.error ?? "Not exported", r.ok ? "success" : "info"); } }, "Export settings…"),
          h("button", { dataset: { fk: "import" }, onclick: async () => { const r = await call("settings.import"); toast(r.ok ? r.message ?? "Imported" : r.error ?? "Not imported", r.ok ? "success" : "info"); if (r.ok) await refresh(); } }, "Import settings…"),
          h("button", { dataset: { fk: "reset-all" }, onclick: async () => { const r = await call("settings.resetAll"); toast(r.ok ? r.message ?? "Restored" : r.error ?? "Nothing was changed.", r.ok ? "success" : "info"); if (r.ok) await refresh(); } }, "Restore all defaults…")),
        h("section", { class: "danger-zone", "aria-label": "Danger zone" },
          h("h3", null, "Danger zone"),
          h("p", { class: "muted" }, `App data lives in ${dd.root ?? d.root ?? ""}. Removing it never touches your project files or your regular Claude Code login.`),
          opt("history", "Change history", `${dd.history?.changes ?? 0} saved changes, ${bytes(dd.history?.bytes)} stored. Current file baselines and recovery copies are kept. Stop running sessions first.`),
          opt("draftRevisions", "Draft revisions", `${dd.draftRevisions ?? 0} older revisions. Your current drafts stay.`),
          opt("notices", "Notifications and activity log", `${dd.notices ?? 0} entries. Items still waiting for your decision stay.`),
          opt("usage", "Usage reading history", `${dd.usage ?? 0} readings.`),
          opt("diagnostics", "Diagnostic logs", bytes(dd.diagnostics)),
          h("div", { class: "actions start" }, h("button", {
            class: "danger", onclick: async () => {
              const categories = Object.keys(boxes).filter((k) => boxes[k].checked);
              if (!categories.length) { toast("Choose what to remove.", "failure"); return; }
              const x = await call("data.remove", { categories });
              toast(x.ok ? x.message ?? "Removed" : x.error ?? "Not removed", x.ok ? "success" : "failure");
              if (x.ok) await rerender();
            },
          }, "Remove selected")),
          h("h4", null, "Remove everything"),
          h("p", { class: "muted" }, "Deletes all Agents To Tabs data when you choose Exit: settings, tabs, queues, drafts, history, and the separate sign-in profiles of added accounts (you would sign in again). The app itself stays installed; uninstall it from Windows Settings › Apps."),
          dd.fullRemovalScheduled
            ? h("div", { class: "row" }, h("span", { class: "grow error-text" }, "Scheduled: all app data will be removed when you choose Exit."),
                h("button", { onclick: async () => { const r = await call("data.removeAll", { on: false }); if (!r.ok) toast(r.error ?? "Could not cancel removal.", "failure"); await rerender(); } }, "Cancel removal"))
            : h("div", { class: "row" }, confirmIn, h("button", {
                class: "danger", onclick: async () => {
                  if (confirmIn.value.trim() !== "REMOVE") { toast("Type REMOVE to confirm.", "failure"); return; }
                  const x = await call("data.removeAll", { on: true });
                  toast(x.ok ? x.message ?? "Scheduled" : x.error ?? "Nothing was scheduled.", x.ok ? "info" : "failure");
                  await rerender();
                },
              }, "Remove all at exit"))),
      ];
    },
    Components: async () => {
      const r = await call<any>("components");
      if (!r.ok || !r.data) return unavailable("Components", r.error || "Could not check installed components.");
      const c = r.data ?? {};
      const picked = "Claude Code selected. Sessions you start from now on use it.";
      const line = (label: string, value: any, ok: boolean, action?: Node) => h("div", { class: "row" },
        h("span", { class: ok ? "dot ok" : "dot bad", "aria-hidden": "true" }), h("span", { class: "grow" }, h("strong", null, label), " ", h("span", { class: "muted" }, value || "Not found"), h("span", { class: "sr-only" }, ok ? " (found)" : " (missing)")), action);
      const auto = h("input", { type: "checkbox", id: "set-check-updates", checked: s.checkUpdates !== false, dataset: { setting: "checkUpdates" } }) as HTMLInputElement;
      auto.addEventListener("change", async () => {
        const on = auto.checked;
        if (!on && !(await updatesWaiver())) { auto.checked = true; return; }
        auto.disabled = true;
        const r = await call("updates.setAuto", { on, acceptRisk: !on });
        auto.disabled = false;
        if (!r.ok) { auto.checked = !on; toast(r.error ?? "Not saved", "failure"); return; }
        s.checkUpdates = on;
        toast(r.message ?? "Saved", "success");
      });
      const pending = (S.updates ?? []) as any[];
      return [
        h("h3", null, "Updates"),
        h("div", { class: "row check" }, auto, h("div", null, h("label", { for: "set-check-updates" }, "Check for updates at startup"),
          h("div", { class: "muted small" }, "Looks for new versions of Claude Code, Node.js and npm each time the app starts."))),
        h("div", { class: "row" },
          h("span", { class: "grow muted small" }, pending.length ? pending.map((u) => `${u.name} ${u.latest} is out (you have ${u.installed})`).join(" · ") : "No updates waiting."),
          h("button", { dataset: { fk: "updates-check" }, onclick: async (e: MouseEvent) => {
            const b = e.currentTarget as HTMLButtonElement; b.disabled = true; b.textContent = "Checking…";
            const r = await call("updates.check");
            b.disabled = false; b.textContent = "Check now";
            toast(r.ok ? r.message ?? "Updates are shown at the top of the window." : r.error ?? "Could not check for updates.", r.ok ? "success" : "failure");
            if (r.ok) await refresh('[data-fk="updates-check"]');
          } }, "Check now")),
        h("h3", null, "Installed"),
        line("Windows", `${c.os} · ${c.arch}`, !!c.supported),
        line("WebView2", c.webview2, !!c.webview2),
        line("Node.js", c.node, !!c.node, !c.node ? h("span", { class: "row" },
          h("button", { class: "primary", title: "Runs the official Windows Package Manager in a visible window; Windows may ask for permission", onclick: async () => { const x = await call("components.installNode"); toast(x.ok ? x.message ?? "" : x.error ?? "", x.ok ? "info" : "failure"); } }, "Install Node.js LTS"),
          h("button", { onclick: () => call("openExternal", { url: "https://nodejs.org/" }) }, "nodejs.org")) : undefined),
        line("npm", c.npm, !!c.npm),
        line("Git", c.git, !!c.git),
        line("Notepad++ (optional)", s.notepadPlusPlusPath ?? c.notepadpp ?? "Used to edit drafts in Notepad++", !!(s.notepadPlusPlusPath || c.notepadpp), h("span", { class: "row" },
          h("button", { dataset: { fk: "npp-choose" }, onclick: async () => { const r = await call("settings.browseNotepad"); if (r.ok) { toast(r.message ?? "Selected", "success"); await refresh(); } } }, "Choose…"),
          s.notepadPlusPlusPath && h("button", { onclick: async () => { const r = await call("settings.clearNotepad"); if (r.ok) { toast(r.message ?? "", "success"); await refresh(); } } }, "Find automatically"))),
        h("h3", null, "Claude Code"),
        S.claude?.readiness?.state === "broken" && h("div", { class: "banner warn" }, h("span", { class: "grow" }, S.claude.readiness.message),
          h("button", { class: "primary", dataset: { fk: "claude-repair" }, onclick: async (e: MouseEvent) => {
            const b = e.currentTarget as HTMLButtonElement; b.disabled = true; b.textContent = "Repairing…";
            const x = await call("components.repairClaude");
            toast(x.ok ? x.message ?? "Repaired" : x.error ?? "Not repaired", x.ok ? "success" : "failure");
            await refresh('[data-fk="claude-repair"]');
          } }, "Repair Claude Code")),
        ...(c.claudeInstalls ?? []).map((i: any) => h("label", { class: "row" },
          h("input", { type: "radio", name: "claude", checked: c.selected?.path === i.path, onchange: async () => { const x = await call("components.chooseClaude", { path: i.path }); toast(x.ok ? picked : x.error ?? "Not selected", x.ok ? "success" : "failure"); } }),
          h("span", { class: "grow" }, i.path), h("span", { class: "muted" }, `${i.version ?? "?"} · ${i.source}${i.problem ? " · " + i.problem : ""}`))),
        h("div", { class: "actions start" },
          h("button", { dataset: { fk: "claude-choose" }, onclick: async () => { const p = await call<string>("components.browseClaude"); if (!p.ok) { toast(p.error ?? "Could not open the file picker", "failure"); return; } if (p.data) { const x = await call("components.chooseClaude", { path: p.data }); toast(x.ok ? picked : x.error ?? "Not selected", x.ok ? "success" : "failure"); if (x.ok) await rerender(); } } }, "Choose another…"),
          h("button", { dataset: { fk: "recheck" }, onclick: async () => { const r = await call("components.recheck"); if (!r.ok) toast(r.error ?? "Could not check again.", "failure"); await rerender(); } }, "Recheck"),
          !c.claudeInstalls?.length && h("button", { class: "primary", onclick: async () => { const x = await call("components.installClaude"); toast(x.ok ? x.message ?? "Installing Claude Code" : x.error ?? "Not installed", x.ok ? "info" : "failure"); } }, "Install Claude Code (npm)")),
        h("h3", null, "Capabilities"),
        ...(c.capabilities ?? []).map((k: any) => h("div", { class: "row" }, h("span", { class: k.available ? "dot ok" : "dot bad", "aria-hidden": "true" }), h("span", { class: "grow" }, k.name, h("span", { class: "sr-only" }, k.available ? " (available)" : " (not available)")), h("span", { class: "muted small" }, k.evidence))),
        (c.inherited?.length ?? 0) > 0 && h("h3", null, "Inherited from your Claude Code setup (read-only)"),
        ...(c.inherited ?? []).map((x: string) => h("div", { class: "muted small" }, x)),
      ];
    },
    Accounts: () => [
      ...S.accounts.map((a: any) => {
        const active = a.id === S.activeAccountId;
        const pays = a.kind === "ExistingLogin" ? "Pays with: your regular Claude Code login (shared with Claude Code outside this app)"
          : a.kind === "ApiKey" ? "Pays with: an API key, billed per use" : "Pays with: a Claude subscription, in its own private sign-in";
        const warning = signInWarning(a);
        return h("div", { class: `acc-card ${active ? "is-active" : ""}`, style: { "--acc": a.color } },
          h("div", { class: "title" }, h("span", { class: "acc-dot", "aria-hidden": "true" }), aliasEditor(a, toast),
            active ? h("span", { class: "badge ok" }, "In use now") : h("span", { class: "grow" }),
            (a.running + a.waiting) > 0 && h("span", { class: "badge" }, `${a.running} running${a.waiting ? ` · ${a.waiting} waiting` : ""}`)),
          a.kind === "ApiKey" ? h("div", { class: "acc-state ok" }, "✓ API key saved") :
            h("div", { class: "row" },
              h("span", { class: "acc-state " + (warning || !a.email ? "pending" : "ok"), role: "status", dataset: { loginAccount: a.id } },
                warning ? warning + (a.email ? " · " + a.email : "") : a.email ? "Signed in as " + a.email : "Check sign-in"),
              h("button", { class: warning || !a.email ? "primary compact" : "compact", dataset: { fk: "signin-" + a.id }, onclick: () => openSignIn(a, toast, () => refresh()) }, a.email ? "Sign in again…" : "Sign in…")),
          h("div", { class: "muted small" }, pays),
          a.identityChanged && h("div", { class: "banner warn" },
            h("p", null, `This profile was signed in as ${a.previousEmail ?? "another account"} and is now signed in as ${a.email ?? "a different account"}. Its sessions are paused and its old usage figures were dropped, so nothing is billed to an account you did not choose. If you resume, the new sign-in pays for this profile's sessions from now on.`),
            h("div", { class: "actions" },
              h("button", { class: "primary", onclick: async () => { const r = await call("accounts.confirmBilling", { accountId: a.id, revision: a.identityRevision }); if (!r.ok) { toast(r.error ?? "Not confirmed", "failure"); return; } toast(`${a.alias}: new sign-in confirmed. Sessions can continue.`, "success"); await refresh(); } }, "Use this sign-in and resume"),
              h("button", { onclick: () => openSignIn(a, toast) }, "Sign in again…"))),
          a.sharesWith?.length > 0 && h("p", { class: "warn-text small" }, `Same sign-in as ${a.sharesWith.join(", ")}: they share one allowance, so usage limits pause both.`),
          a.billingScope === "unverified" && a.kind !== "ApiKey" && h("p", { class: "muted small" }, "Not yet known which allowance this profile uses. Do not count it as extra capacity until it is signed in and verified."),
          h("div", { class: "quota" }, accountMeters(a, true),
            a.kind !== "ApiKey" && h("button", { class: "link", onclick: async (event: MouseEvent) => {
              const button = event.currentTarget as HTMLButtonElement;
              button.disabled = true;
              const r = await call("usage.refresh", { accountId: a.id });
              button.disabled = false;
              toast(r.ok ? "Usage updated." : r.error ?? "Could not refresh usage.", r.ok ? "success" : "failure");
            } }, "Refresh usage")),
          h("div", { class: "btns" },
            !active && h("button", { class: "primary", onclick: async () => { const r = await call("accounts.switch", { accountId: a.id }); if (r.ok) dlg.remove(); else toast(r.error ?? "Could not switch accounts. Try again.", "failure"); } }, `Use ${a.alias} now`),
            a.kind === "ApiKey" && h("button", { dataset: { fk: "key-" + a.id }, onclick: () => openReplaceKey(a, toast) }, "Replace key…"),
            h("button", {
              class: "link danger-text btn-end", onclick: async () => {
                const plan = (await call<any>("accounts.removalPlan", { accountId: a.id })).data;
                if (!plan) { toast("This account no longer exists.", "failure"); return; }
                const ownSignIn = a.kind === "Subscription";
                const wipe = h("input", { type: "checkbox", checked: true, dataset: { fk: "remove-signin" } }) as HTMLInputElement;
                const c = modal(`Remove account ${a.alias}?`, h("div", null,
                  h("p", null, plan.credentials),
                  ownSignIn && h("label", { class: "row", title: "Deletes this account's own Claude Code sign-in folder in this app's data. Your regular Claude Code login and project files are never touched." }, wipe, "Also sign out and delete its saved sign-in"),
                  h("p", { class: "muted" }, plan.keeps),
                  h("p", { class: "muted small" }, `${plural(plan.openSessions, "open session")} · ${plural(plan.queuedPrompts, "queued prompt")} · ${plural(plan.drafts, "draft")}`),
                  plan.ownedProjects.length > 0 && h("div", null, h("strong", null, "Projects it owns"),
                    h("ul", null, ...plan.ownedProjects.map((p: any) => h("li", null, `${p.name} · ${plural(p.sessions, "open session")}${p.running ? " · running" : ""} `,
                      a.id === S.activeAccountId && h("button", { class: "link", title: "Give up ownership. Its sessions are archived; the folder is not changed and any account can open it later.", onclick: async () => {
                        const r = await call("projects.release", { projectId: p.projectId });
                        toast(r.ok ? r.message ?? "Released" : r.error ?? "Not released", r.ok ? "success" : "failure");
                        if (r.ok) c.remove();
                      } }, "Release"),
                      a.id === S.activeAccountId && h("button", { class: "link", title: "Move sessions to another account with a preview", onclick: () => { c.remove(); dlg.remove(); const t = S.tabs.find((x: any) => x.projectId === p.projectId); if (t) openTransfer(S, t, toast); else toast("Open a tab of that project first.", "info"); } }, "Transfer…"))))),
                  a.id !== S.activeAccountId && plan.ownedProjects.length > 0 && h("p", { class: "muted small" }, "Switch to this account to release or transfer its projects."),
                  plan.blockers.length > 0 && h("div", { class: "banner warn" }, ...plan.blockers.map((b: string) => h("div", null, b))),
                  h("div", { class: "actions" },
                    h("button", { class: "primary", onclick: () => c.remove() }, "Cancel"),
                    h("button", {
                      class: "danger", disabled: plan.blockers.length > 0, onclick: async () => {
                        const r = await call("accounts.remove", { accountId: a.id, removeCredentials: ownSignIn && wipe.checked });
                        c.remove();
                        toast(r.ok ? "Account removed from this app" : r.error ?? "Not removed", r.ok ? "success" : "failure");
                        if (r.ok) await refresh();
                      },
                    }, "Remove account"))));
              },
            }, "Remove account")));
      }),
      h("div", { class: "actions" }, h("button", { class: "primary", onclick: () => { dlg.remove(); openAddAccount(S, toast); } }, "Add account")),
      h("p", { class: "muted small" }, "Removing an account keeps project files. Its own sign-in is deleted unless you untick the box."),
    ],
    Shortcuts: () => [shortcutSheet(s.ctrlEnterToSend)],
  };
  const sc = () => pane.closest(".modal-body") as HTMLElement | null;
  const SLOW = new Set(["Storage", "Components"]);
  const slowCache = new Map<string, Promise<Node[]>>();
  const slowNodes = (k: string) => {
    let c = slowCache.get(k);
    if (!c) { c = Promise.resolve(sections[k]()); slowCache.set(k, c); }
    return c;
  };
  const renderNav = (name: string | null) => {
    clear(nav);
    for (const k of Object.keys(sections)) nav.appendChild(h("button", { class: k === name ? "on" : "", "aria-current": k === name ? "page" : undefined, onclick: () => { search.value = ""; show(k); } }, k));
  };
  const show = async (name: string, focus?: string) => {
    const mine = ++seq;
    const ae = document.activeElement as HTMLElement | null;
    const hadFocus = !!ae && pane.contains(ae);
    const fromNav = !!ae && nav.contains(ae);
    if (!focus && hadFocus && ae) focus = ae.dataset.fk ? `[data-fk="${ae.dataset.fk}"]` : ae.dataset.setting ? `[data-setting="${ae.dataset.setting}"]` : undefined;
    const keepScroll = name === current ? sc()?.scrollTop ?? 0 : 0;
    const switching = name !== current || !!search.value;
    current = name;
    lastSettingsSection = name;
    try { localStorage.setItem(SETTINGS_SECTION_KEY, name); } catch { }
    const made = sections[name]();
    if (made instanceof Promise && switching) {
      renderNav(name);
      const head = h("h3", { tabindex: -1 }, name);
      clear(pane).append(head, h("p", { class: "muted", role: "status" }, name === "Components" ? "Checking components…" : "Loading…"));
      if (fromNav || hadFocus) head.focus({ preventScroll: true });
    }
    const nodes = (await made).filter(Boolean);
    if (mine !== seq) return;
    if (SLOW.has(name)) slowCache.set(name, Promise.resolve(nodes));
    const navFocus = fromNav || nav.contains(document.activeElement);
    renderNav(search.value ? null : name);
    clear(pane);
    const head = h("h3", { tabindex: -1 }, name);
    pane.append(head, ...nodes);
    if (RESETTABLE_SECTIONS.has(name)) pane.insertBefore(h("div", { class: "section-reset" }, h("button", { class: "link", dataset: { fk: "reset-section" }, onclick: async () => {
      const r = await call("settings.resetSection", { section: name });
      toast(r.ok ? r.message ?? "Restored" : r.error ?? "Nothing was changed.", r.ok ? "success" : "info");
      if (r.ok) await refresh('[data-fk="reset-section"]');
    } }, `Restore ${name} defaults…`)), pane.querySelector(":scope > .danger-zone"));
    const box = sc();
    if (box) box.scrollTop = keepScroll;
    const target = focus ? pane.querySelector<HTMLElement>(focus) : null;
    if (target) target.focus({ preventScroll: true });
    else if (hadFocus || navFocus || document.activeElement === pane.firstChild) head.focus({ preventScroll: true });
  };
  const matches = (k: string, nodes: Node[], q: string) => {
    const items: Element[] = [];
    for (const n of nodes.filter(Boolean) as Element[]) {
      const parts = n instanceof HTMLDetailsElement ? [...n.children].filter((c) => c.tagName !== "SUMMARY") : [n];
      for (const p of parts) if (!/^H[1-6]$/.test(p.tagName) && (p.textContent ?? "").toLowerCase().includes(q)) items.push(p);
    }
    return items.length ? [h("h4", { class: "search-group" }, k, " ", h("button", { class: "link", onclick: () => { search.value = ""; show(k); } }, "Open")), ...items] : [];
  };
  const runSearch = debounce(async () => {
    const q = search.value.trim().toLowerCase();
    if (!q) { await show(current); return; }
    const mine = ++seq;
    const draw = (found: Node[], pending: boolean) => {
      renderNav(null);
      clear(pane);
      pane.append(h("h3", null, "Search results"), ...(found.length ? found : pending ? [] : [h("p", { class: "muted" }, "No setting matches. Try another word.")]));
      if (pending) pane.append(h("p", { class: "muted small", role: "status" }, "Searching storage and components…"));
    };
    const quick: Record<string, Node[]> = {};
    for (const k of Object.keys(sections)) if (!SLOW.has(k)) quick[k] = matches(k, sections[k]() as Node[], q);
    const ordered = (slow: Record<string, Node[]>) => Object.keys(sections).flatMap((k) => quick[k] ?? slow[k] ?? []);
    draw(ordered({}), true);
    const slow: Record<string, Node[]> = {};
    for (const k of SLOW) slow[k] = matches(k, await slowNodes(k), q);
    if (mine !== seq) return;
    draw(ordered(slow), false);
  }, 150);
  search.addEventListener("input", () => runSearch());
  const dlg = modal("Settings", h("div", { class: "settings" },
    h("div", { class: "settings-side" }, search, nav),
    h("div", { class: "settings-main" }, h("p", { class: "muted small autosave" }, "Changes save automatically."), pane)), { wide: true });
  const want = section ? SECTION_ALIAS[section] ?? section : lastSettingsSection;
  await show(sections[want] ? want : "General");
}

export const PRIORITY_HELP: Record<string, string> = {
  Critical: "Critical: starts before waiting normal and low work. Never interrupts a file operation in progress.",
  Normal: "Normal: the default. Starts after critical work and before low work.",
  Low: "Low: waits until higher-priority work has had a turn. Good for tasks that are not urgent.",
};

export function shortcutSheet(ctrlEnter = false): Node {
  const rows: [string, string][] = [
    [ctrlEnter ? "Ctrl+Enter" : "Enter / Ctrl+Enter", "Send or queue the message"], [ctrlEnter ? "Enter / Shift+Enter" : "Shift+Enter", "New line in the message box"], ["Ctrl+Shift+E", "Expand or collapse the message box"], ["Ctrl+S", "Save the draft (never sends)"],
    ["F6", "Move between the message box and the conversation"], ["Ctrl+T / Ctrl+K", "Sessions"], ["Ctrl+N", "New session here"], ["Ctrl+Plus / Minus / 0", "Zoom in, out or reset"], ["Ctrl+W", "Close the current tab"],
    ["Ctrl+Shift+T", "Reopen the last closed tab"], ["Ctrl+Tab / Ctrl+Shift+Tab", "Next / previous tab"], ["Ctrl+Shift+← / →", "Move the focused tab"], ["Enter (on a tab)", "Open the tab"], ["Ctrl+1…9", "Tab by position"],
    ["Up / Down (empty message box)", "Recall sent messages"], ["Tab / →", "Use the suggested message"], ["Ctrl+End", "Jump to the latest output"],
    ["Ctrl+Shift+S", "Save a checkpoint"], ["Ctrl+Z / Alt+Z", "Undo the last removal, discard or session delete"], ["F2", "Rename the current session"], ["Ctrl+Shift+N", "Record memo or add note"], ["F12 / Ctrl+Shift+I", "Live changes window"], ["Ctrl+Shift+C", "Copy the selected text"],
    ["Middle-click a tab", "Close it"], ["Right-click a tab / Shift+F10", "Tab menu"], ["Arrow keys on a splitter", "Resize the changes panel (Shift = bigger steps)"], ["Esc", "Close dialog or Changes panel, or stop Claude"], ["/ in the message box", "Claude commands (/model, /login, /compact …)"],
  ];
  return h("table", { class: "shortcuts" }, ...rows.map(([k, v]) => h("tr", null, h("td", null, h("kbd", null, k)), h("td", null, v))));
}

function conflictPicker(plan: any, choices: Record<string, string>, onChange: () => void): Node {
  if (!plan?.conflicts?.length) return document.createTextNode("");
  return h("div", { class: "banner warn" },
    h("strong", null, "Edited by hand: choose which version to keep"),
    ...plan.conflicts.map((c: any) => h("div", { class: "conflict" },
      h("div", null, h("strong", null, c.id === "header" ? "Top of the file" : `Section ${c.id}`), " · ", c.reason),
      h("div", { class: "row" },
        h("div", { class: "grow" }, h("div", { class: "muted small" }, "Your version (in the file now)"), h("pre", { class: "preview small" }, c.mine)),
        h("div", { class: "grow" }, h("div", { class: "muted small" }, "New version from the app"), h("pre", { class: "preview small" }, c.generated))),
      h("div", { class: "row", role: "radiogroup", "aria-label": `Version for ${c.id}` },
        h("label", { class: "check" }, h("input", { type: "radio", name: "pick-" + c.id, checked: choices[c.id] === "mine", onchange: () => { choices[c.id] = "mine"; onChange(); } }), " Keep mine"),
        h("label", { class: "check" }, h("input", { type: "radio", name: "pick-" + c.id, checked: choices[c.id] === "new", onchange: () => { choices[c.id] = "new"; onChange(); } }), " Use the new version")))));
}

export async function openHandover(S: any, tab: any, toast: Toast, onSaved?: () => void, extra?: Node) {
  const missions = (await call<any[]>("projectMissions", { projectId: tab.projectId })).data ?? [];
  const own = missions.filter((m) => m.accountId === S.activeAccountId);
  const chosen = new Set<string>([tab.missionId]);
  const body = h("div");
  const preview = h("pre", { class: "preview" });
  const warn = h("div");
  let plan: any = null;
  const saveBtn = h("button", { class: "primary", disabled: true, title: "Preparing the preview…" }, "Save handover") as HTMLButtonElement;
  const prompt = h("textarea", { class: "mono", rows: 4, readonly: true, "aria-label": "Continuation text" }) as HTMLTextAreaElement;
  const choices: Record<string, string> = {};
  let prepSeq = 0;
  const notesFor = (m: any) => {
    const n = m.notes ?? {};
    const field = (label: string, value: string, rows = 3) => { const t = h("textarea", { rows, "aria-label": label }) as HTMLTextAreaElement; t.defaultValue = value; t.value = value; return [h("label", { class: "field" }, label, t), t] as const; };
    const [eo, eoT] = field("Expected outcome", n.expectedOutcome ?? "", 2);
    const [cc, ccT] = field("How to know it is done (one per line)", (n.completionCriteria ?? []).join("\n"));
    const [de, deT] = field("Decisions and reasons (one per line)", (n.decisions ?? []).join("\n"));
    const [ns, nsT] = field("Next steps, in order (one per line)", (n.nextSteps ?? []).join("\n"));
    const lines = (t: HTMLTextAreaElement) => t.value.split(/\r?\n/).map((x) => x.trim()).filter(Boolean);
    const f = modal(`What the next agent needs · ${m.title}`, h("div", null,
      h("p", { class: "muted" }, "Fill the gaps the app cannot know. Anything left empty is marked as unknown in the handover."),
      eo, cc, de, ns,
      h("div", { class: "actions" }, h("button", { onclick: () => f.remove() }, "Cancel"),
        h("button", { class: "primary", onclick: async () => {
          const r = await call("handover.notes", { missionId: m.id, expectedOutcome: eoT.value, completionCriteria: lines(ccT), decisions: lines(deT), nextSteps: lines(nsT) });
          if (!r.ok) { toast(r.error ?? "Not saved", "failure"); return; }
          m.notes = { expectedOutcome: eoT.value, completionCriteria: lines(ccT), decisions: lines(deT), nextSteps: lines(nsT) };
          f.remove();
          prepare();
        } }, "Save"))), { wide: true, dirty: () => [eoT, ccT, deT, nsT].some((t) => t.value !== t.defaultValue) });
  };
  const prepare = async () => {
    const mine = ++prepSeq;
    saveBtn.disabled = true;
    plan = null;
    call<string>("continuationPrompt", { missionIds: [...chosen] }).then((c) => { if (mine === prepSeq) prompt.value = c.data ?? ""; });
    const r = await call<any>("handover.prepare", { projectId: tab.projectId, missionIds: [...chosen], choices });
    if (mine !== prepSeq || !dlg.isConnected) return;
    if (!r.ok) {
      plan = null;
      saveBtn.title = r.error ?? "The preview could not be prepared.";
      clear(warn).append(h("div", { class: "error-text" }, `No preview: ${r.error ?? "it could not be prepared"}. Change the selection to try again.`));
      return;
    }
    plan = r.data;
    saveBtn.disabled = !!plan.blocked;
    saveBtn.title = plan.blocked ? plan.blockReason ?? "" : "";
    preview.textContent = plan.text;
    clear(warn);
    warn.append(h("div", { class: "muted small" }, `Visible to: ${plan.audience}`), ...plan.warnings.map((w: string) => h("div", { class: "warn-text" }, w)),
      plan.blocked && h("div", { class: "error-text" }, plan.blockReason), conflictPicker(plan, choices, prepare));
  };
  body.append(
    h("p", null, "Writes TASK-IN-PROGRESS.md in the project root. You keep ownership; only the selected sessions' sections are replaced. No AI request is made."),
    h("div", { class: "list" }, ...own.map((m) => h("label", { class: "row check" },
      h("input", { type: "checkbox", checked: chosen.has(m.id), onchange: (e: any) => { e.target.checked ? chosen.add(m.id) : chosen.delete(m.id); prepare(); } }),
      h("span", { class: "grow" }, m.title), h("span", { class: "muted" }, m.state),
      h("button", { class: "link", onclick: (e: Event) => { e.preventDefault(); notesFor(m); } }, "Fill in what's missing…")))),
    warn, preview,
    h("h3", null, "Continuation text for another session or AI"), prompt,
    extra ?? "",
    h("div", { class: "actions" },
      h("button", { onclick: () => call("clipboard.write", { text: prompt.value }).then((r) => toast(r.ok ? "Copied" : r.error ?? "Not copied", r.ok ? "success" : "failure")) }, "Copy continuation text"),
      Object.assign(saveBtn, {
        onclick: async () => {
          if (!plan) return;
          saveBtn.disabled = true;
          const r = await call("handover.publish", { planId: plan.id, hash: plan.hash });
          if (!r.ok) { toast(r.error ?? "Not saved", "failure"); await prepare(); return; }
          toast("Handover saved and verified", "success");
          dlg.remove();
          onSaved?.();
        },
      })));
  const dlg = modal("Handover", body, { wide: true });
  prepare();
}

export async function openTransfer(S: any, tab: any, toast: Toast) {
  const missions = ((await call<any[]>("projectMissions", { projectId: tab.projectId })).data ?? []).filter((m) => m.accountId === S.activeAccountId);
  const chosen = new Set<string>([tab.missionId]);
  let dest: string | null = S.accounts.find((a: any) => a.id !== S.activeAccountId)?.id ?? null;
  let reviewed = false;
  let plan: any = null;
  const resumeSel = h("input", { type: "checkbox", checked: true }) as HTMLInputElement;
  const resumeRem = h("input", { type: "checkbox" }) as HTMLInputElement;
  const preview = h("pre", { class: "preview" });
  const info = h("div");
  const commitBtn = h("button", { class: "primary", disabled: true }, "Transfer") as HTMLButtonElement;
  const choices: Record<string, string> = {};
  let prepSeq = 0;
  let closed = false;
  const prepare = async () => {
    const mine = ++prepSeq;
    commitBtn.disabled = true;
    commitBtn.title = "Refreshing the preview…";
    const old = plan;
    plan = null;
    if (old) await call("transfer.cancel", { planId: old.id });
    const r = await call<any>("transfer.prepare", { projectId: tab.projectId, destAccountId: dest, missionIds: [...chosen], reviewed, choices });
    if (closed || mine !== prepSeq) { if (r.ok && r.data) call("transfer.cancel", { planId: r.data.id }); return; }
    if (!r.ok) { toast(r.error ?? "Could not prepare", "failure"); return; }
    plan = r.data;
    commitBtn.title = "";
    preview.textContent = plan.text;
    clear(info);
    info.append(
      h("div", { class: "row" }, h("strong", null, `${plan.selected} selected`), h("span", { class: "muted" }, ` · ${plan.leftBehind} stay here, paused · Shared with: ${plan.audience}`)),
      ...plan.blockedDependencies.map((d: string) => h("div", { class: "warn-text" }, d)),
      ...plan.warnings.map((w: string) => h("div", { class: "warn-text" }, w)),
      plan.blocked && h("div", { class: "error-text" }, plan.blockReason),
      conflictPicker(plan, choices, prepare),
      h("details", { hidden: Object.keys(plan.continuations ?? {}).length === 0 }, h("summary", null, "Continuation text per session"),
        ...Object.entries(plan.continuations ?? {}).map(([id, text]: [string, any]) => h("div", null, h("strong", null, id), h("pre", { class: "preview small" }, text)))));
    commitBtn.disabled = !!plan.blocked;
  };
  const destSel = h("select", { onchange: (e: any) => { dest = e.target.value || null; prepare(); } },
    ...S.accounts.filter((a: any) => a.id !== S.activeAccountId).map((a: any) => h("option", { value: a.id, selected: a.id === dest }, `${a.alias} — ${accountWho(a)}${a.weeklyPct != null ? ` — week ${usagePercent(a.weeklyPct)}%` : ""}`)),
    h("option", { value: "", selected: dest === null }, "Another AI (outside this app)"));
  commitBtn.onclick = async () => {
    if (!plan) return;
    commitBtn.disabled = true;
    commitBtn.textContent = "Transferring…";
    const r = await call("transfer.commit", { planId: plan.id, hash: plan.hash, resumeSelected: resumeSel.checked, resumeRemaining: resumeRem.checked });
    commitBtn.textContent = "Transfer";
    if (!r.ok) { toast(r.error ?? "Transfer failed", "failure"); await prepare(); return; }
    toast("Ownership transferred", "success");
    plan = null;
    dlg.remove();
  };
  const dlg = modal("Transfer project ownership", h("div", null,
    h("p", null, "Opening this dialog pauses this project's sessions. Ownership changes only when you commit. Cancel releases the pause."),
    h("label", { class: "row" }, h("span", { class: "grow" }, "Give ownership to"), destSel),
    missions.length > 1 && h("div", { class: "row" }, h("button", { class: "link", onclick: () => {
      const boxes = [...(dlg as HTMLElement).querySelectorAll<HTMLInputElement>(".transfer-pick")];
      const every = boxes.every((b) => b.checked);
      boxes.forEach((b) => { b.checked = !every; });
      chosen.clear();
      if (!every) missions.forEach((m: any) => chosen.add(m.id));
      prepare();
    } }, "Select all / none")),
    h("div", { class: "list" }, ...missions.map((m) => h("label", { class: "row check" },
      h("input", { type: "checkbox", class: "transfer-pick", checked: chosen.has(m.id), onchange: (e: any) => { e.target.checked ? chosen.add(m.id) : chosen.delete(m.id); prepare(); } }),
      h("span", null, m.title), h("span", { class: "muted" }, m.state)))),
    h("label", { class: "row check" }, h("input", { type: "checkbox", onchange: (e: any) => { reviewed = e.target.checked; prepare(); } }),
      h("span", null, "I checked my text in TASK-IN-PROGRESS.md")),
    info, preview,
    h("label", { class: "row check" }, resumeSel, h("span", null, "Resume moved sessions automatically")),
    h("label", { class: "row check" }, resumeRem, h("span", null, "Resume the others when the project comes back")),
    h("div", { class: "actions" }, h("button", { onclick: () => dlg.close() }, "Cancel"), commitBtn)), {
    wide: true, onClose: () => { closed = true; prepSeq++; if (plan) call("transfer.cancel", { planId: plan.id }); plan = null; },
  }) as any;
  prepare();
}

export function renderOnboarding(root: HTMLElement, S: any, toast: Toast) {
  clear(root);
  const hasAccounts = S.accounts.length > 0;
  const ready = S.claude?.readiness ?? { state: "checking", message: "Looking for Claude Code…" };
  const claudeOk = ready.state === "ready";
  const retry = h("button", { onclick: async () => {
    retry.disabled = true; retry.textContent = "Checking…";
    const r = await call("components.recheck");
    retry.disabled = false; retry.textContent = "Retry";
    if (!r.ok) toast(r.error ?? "Could not check again.", "failure");
  } }, "Retry") as HTMLButtonElement;
  const stateLabel: Record<string, string> = { ready: "ready", missing: "not found", incompatible: "too old", unverified: "not verified", checking: "checking…", broken: "update did not finish" };
  const signInSteps = (a: any) => a.kind === "ApiKey"
    ? h("div", { class: "muted small" }, `Billed per use to the API key's organization. The key is checked the first time a session starts.`)
    : a.signIn === "signed-in"
      ? h("div", { class: "muted small" }, `Signed in${a.email ? " as " + a.email : ""} · usage counts against that ${a.kind === "ExistingLogin" ? "login's" : "subscription's"} plan.`)
      : a.kind === "ExistingLogin"
        ? h("div", { class: "warn-text small" }, "Check your regular Claude Code login. ", h("button", { class: "link", onclick: () => openSignIn(a, toast) }, "Sign in…"))
        : h("div", { class: "warn-text small" }, "Not signed in yet. ", h("button", { class: "link", onclick: () => openSignIn(a, toast) }, "Sign in…"), " Nothing is sent until you write the first instruction.");
  const canStart = hasAccounts && claudeOk;
  root.append(h("div", { class: "onboarding" },
    h("img", { src: "icon.png", alt: "", width: 64, height: 64 }),
    h("h1", null, "Agents To Tabs"),
    h("p", { class: "lead" }, "Run several Claude Code sessions side by side, each in its own tab, with queues, usage awareness and a full change history."),
    h("ol", { class: "steps" },
      h("li", { class: claudeOk ? "done" : "" }, `Claude Code: ${stateLabel[ready.state] ?? ready.state}`,
        h("div", { class: claudeOk ? "muted small" : "warn-text small", role: "status" }, ready.message),
        !claudeOk && h("div", { class: "row" }, ready.state === "broken" ? h("button", { class: "primary", dataset: { fk: "onboard-repair" }, onclick: async (e: MouseEvent) => {
          const b = e.currentTarget as HTMLButtonElement; b.disabled = true; b.textContent = "Repairing…";
          const x = await call("components.repairClaude");
          b.disabled = false; b.textContent = "Repair Claude Code";
          toast(x.ok ? x.message ?? "Repaired" : x.error ?? "Not repaired", x.ok ? "success" : "failure");
        } }, "Repair Claude Code") : null, retry, h("button", { class: "link", onclick: () => openSettings(S, toast, "Components") }, "Install or choose Claude Code…"))),
      h("li", { class: hasAccounts ? "done" : "" }, "Add an account ", h("button", { class: hasAccounts ? "" : "primary", onclick: () => openAddAccount(S, toast) }, hasAccounts ? "Add another" : "Add account"),
        ...S.accounts.map((a: any) => h("div", { class: "small" }, h("strong", null, a.alias), " · ", a.billing, signInSteps(a)))),
      h("li", null, "Open a project folder and write the first instruction.")),
    h("div", { class: "note" },
      h("strong", null, "Project mode is the default. "),
      "Claude may edit inside the project folder and run ordinary commands. Actions the app recognizes as elevation, system changes or writes outside the project are denied. ",
      "This is policy-enforced through Claude Code hooks, not an operating-system sandbox: a command the app cannot classify may still change files elsewhere, so keep backups of important folders."),
    h("p", { class: "muted small" }, "Notepad++ is optional. Drafts are saved on this PC and can be written offline; only sending needs Claude Code and a connection."),
    hasAccounts && h("button", { class: "primary", disabled: !canStart, title: canStart ? "" : "Claude Code must be ready first", onclick: async () => { const r = await call("onboarding.complete"); if (!r.ok) toast(r.error ?? "Could not finish setup. Try again.", "failure"); } }, "Start working"),
    hasAccounts && !claudeOk && h("p", { class: "muted small" }, "Start working unlocks when Claude Code is ready.")));
}

export { relTime };

export function openGrants(getS: () => any, projectId: string, toast: Toast) {
  const body = h("div");
  const scopeSel = (allowOnce: boolean) => h("select", { "aria-label": "How long" },
    allowOnce && h("option", { value: "once" }, "Once (one action)"),
    h("option", { value: "session", selected: true }, "Current project sessions"),
    h("option", { value: "tomorrow" }, "Until tomorrow (ends at midnight)"),
    h("option", { value: "persistent" }, "Always (this project)")) as HTMLSelectElement;
  const granted = h("div");
  const add = async (input: HTMLInputElement, args: Record<string, unknown>) => {
    const section = input.closest("fieldset")!;
    if (section.disabled) return;
    section.disabled = true;
    const r = await call("grants.add", { projectId, ...args });
    section.disabled = false;
    if (!r.ok) { toast(r.error ?? "Not added", "failure"); input.focus(); return; }
    input.value = "";
    input.focus();
    toast(r.message ?? "Access granted.", "success");
    setTimeout(render, 250);
  };
  const render = () => {
    const S = getS();
    const t = S.tabs.find((x: any) => x.projectId === projectId);
    if (!t) { dlg.remove(); return; }
    const label = (g: any) => g.kind === "folder" ? `Folder · ${g.write ? "read & write" : "read only"}`
      : g.kind === "network" ? `Website · ${g.direction === "send" ? "may send/upload" : "download only"}` : "Tool (MCP server)";
    const rows = (t.grants ?? []).map((g: any) => {
      const expired = g.until === "ended";
      return h("div", { class: "row grant-row" + (expired ? " muted" : "") },
        h("span", { class: "badge" }, label(g)),
        h("span", { class: "grow ellipsis mono", title: g.target }, g.kind === "command" ? g.target.replace(/^mcp:/, "") : g.target),
        h("span", { class: "muted small", title: g.expires ? new Date(g.expires).toLocaleString() : "" }, g.until ?? ""),
        h("button", { class: "danger", onclick: async () => { const r = await call("grants.revoke", { projectId, grantId: g.id }); if (!r.ok) toast(r.error ?? "Not revoked", "failure"); setTimeout(render, 250); } }, "Revoke"));
    });
    clear(granted).append(rows.length ? h("div", { class: "list" }, ...rows) : h("p", { class: "muted" }, "Nothing extra granted."));
    if (body.childElementCount) return;
    const folderIn = h("input", { type: "text", placeholder: "C:\\path\\to\\folder", "aria-label": "Folder" }) as HTMLInputElement;
    const folderWrite = h("input", { type: "checkbox" }) as HTMLInputElement;
    const folderScope = scopeSel(false);
    const hostIn = h("input", { type: "text", placeholder: "example.com or github.com/owner/repo", "aria-label": "Website or Git repository" }) as HTMLInputElement;
    const hostDir = h("select", { "aria-label": "Direction" }, h("option", { value: "download" }, "Download only"), h("option", { value: "send" }, "May send / upload")) as HTMLSelectElement;
    const hostScope = scopeSel(true);
    const mcpIn = h("input", { type: "text", placeholder: "server name, e.g. github", "aria-label": "Tool server name" }) as HTMLInputElement;
    const toolScope = scopeSel(true);
    put(body,
      h("p", { class: "muted" }, `Project: ${t.fullPath}. In Project mode Claude may only work inside this folder; anything below is also allowed. This is policy enforced by a hook, not an OS sandbox. Restricted mode still asks you every time; Turbo ignores these lists.`),
      h("p", { class: "muted small" }, "“Current project sessions” includes every running session in this project. If none are running, access lasts for the next session."),
      h("h3", null, "Granted"), granted,
      h("fieldset", { class: "grant-form" }, h("legend", null, "Add a folder"),
      h("div", { class: "row" }, folderIn,
        h("button", { onclick: async () => { const f = await call<string | null>("pickFolder"); if (f.ok && f.data) folderIn.value = f.data; } }, "Browse…")),
      h("div", { class: "row" }, h("label", { class: "row" }, folderWrite, "Allow writing"), h("span", { class: "grow" }), folderScope,
        h("button", { class: "primary", onclick: () => { if (!folderIn.value.trim()) { toast("Choose a folder first.", "failure"); folderIn.focus(); return; } add(folderIn, { kind: "folder", target: folderIn.value.trim(), write: folderWrite.checked, scope: folderScope.value }); } }, "Add folder"))),
      h("fieldset", { class: "grant-form" }, h("legend", null, "Allow a website or Git repository"),
      h("div", { class: "row" }, hostIn, hostDir, hostScope,
        h("button", { class: "primary", onclick: () => {
          const raw = hostIn.value.trim().replace(/^[a-z+]+:\/\//i, "").replace(/^[^@/]+@/, "").replace(/\.git$/i, "").replace(/\/+$/, "").toLowerCase();
          const [hostPart, ...rest] = raw.replace(/^([^/:]+):(?!\d)/, "$1/").split("/");
          const host = hostPart.replace(/:\d+$/, "");
          if (!/^[a-z0-9.-]+\.[a-z]{2,}$/.test(host)) { toast("Enter a host name such as example.com, or a repository such as github.com/owner/repo", "failure"); return; }
          add(hostIn, { kind: "network", target: rest.length ? `${host}/${rest.join("/")}` : host, direction: hostDir.value, scope: hostScope.value });
        } }, "Allow"))),
      h("p", { class: "muted small" }, "Subdomains are included. Package registries are already allowed for downloads. Git may fetch from the project's own remotes; pushing needs \"May send / upload\" for that host or repository. Changing a Git remote always needs you."),
      h("fieldset", { class: "grant-form" }, h("legend", null, "Allow a tool server (MCP)"),
      h("div", { class: "row" }, mcpIn, toolScope,
        h("button", { class: "primary", onclick: () => { if (!mcpIn.value.trim()) { toast("Enter a tool server name, such as github.", "failure"); mcpIn.focus(); return; } add(mcpIn, { kind: "command", target: "mcp:" + mcpIn.value.trim(), scope: toolScope.value }); } }, "Allow"))));
  };
  const dlg = modal("Project access", body, { wide: true });
  render();
}

export function saveCheckpoint(missionId: string, toast: Toast, viewId?: string, saved?: () => void) {
  const name = h("input", { type: "text", maxlength: 80, placeholder: "Name, e.g. Before refactor", "aria-label": "Checkpoint name" }) as HTMLInputElement;
  const button = h("button", { class: "primary", onclick: () => save() }, "Save");
  const save = async () => {
    if (button.disabled) return;
    button.disabled = name.readOnly = true;
    const r = await call<any>("checkpoint.create", { missionId, name: name.value, viewId });
    toast(r.ok ? r.message ?? "Checkpoint saved" : r.error ?? "Not saved", r.ok ? "success" : "failure");
    if (!r.ok) { button.disabled = name.readOnly = false; name.focus(); return; }
    ask.remove();
    saved?.();
  };
  name.addEventListener("keydown", (e) => { if (e.key === "Enter") { e.preventDefault(); save(); } });
  const ask = modal("Save a checkpoint", h("div", null,
    h("p", null, "Saves every file this session changed, so you can go back to this point later. Kept as long as change history."),
    name, h("div", { class: "actions" }, h("button", { onclick: () => (ask as any).requestClose() }, "Cancel"), button)), { dirty: () => !!name.value });
  name.focus();
}

export async function openRestoreSet(missionId: string, toast: Toast, done: () => void, viewId?: string) {
  const [history, saved] = await Promise.all([call<any>("restoreSets", { missionId }), call<any[]>("checkpoint.list", { missionId })]);
  let sets = history.data ?? { prompts: [] };
  let checkpoints = saved.data ?? [];
  let historyError = history.ok && history.data ? "" : history.error || "Could not load prompts.";
  let checkpointError = saved.ok && saved.data ? "" : saved.error || "Could not load checkpoints.";
  type Sel = { kind: "prompt" | "all" | "checkpoint"; id: string | null };
  let sel: Sel = sets.prompts[0] ? { kind: "prompt", id: sets.prompts[0].promptId } : { kind: "all", id: null };
  const list = h("div", { class: "list" });
  const preview = h("div");
  const applyBtn = h("button", { class: "danger", disabled: true }, "Undo these files") as HTMLButtonElement;
  let hashes: Record<string, string | null> = {};
  const same = (k: Sel["kind"], id: string | null) => sel.kind === k && sel.id === id;
  const choice = (k: Sel["kind"], id: string | null, title: string, meta: string, disabled = false) => h("label", { class: "choice" + (same(k, id) ? " on" : "") + (disabled ? " muted" : "") },
    h("input", { type: "radio", name: "set", checked: same(k, id), disabled, onchange: () => { sel = { kind: k, id }; renderList(); load(); } }),
    h("div", { class: "grow" }, h("strong", null, title), h("div", { class: "muted small" }, meta)));
  const refreshCheckpoints = async () => {
    const r = await call<any[]>("checkpoint.list", { missionId });
    checkpointError = r.ok && r.data ? "" : r.error || "Could not load checkpoints.";
    if (r.ok && r.data) checkpoints = r.data;
    renderList();
  };
  const saveCp = () => saveCheckpoint(missionId, toast, viewId, refreshCheckpoints);
  const retry = (message: string, action: () => void) => h("div", { role: "alert" }, message, " ", h("button", { onclick: action }, "Retry"));
  const renderList = () => {
    clear(list);
    list.appendChild(h("div", { class: "row" }, h("strong", { class: "grow" }, "Checkpoints"), h("button", { class: "link", onclick: saveCp }, "Save a checkpoint now")));
    if (checkpointError) list.append(retry(checkpointError, refreshCheckpoints));
    else if (checkpoints.length === 0) list.appendChild(h("p", { class: "muted small" }, "No checkpoints yet."));
    for (const c of checkpoints)
      list.appendChild(choice("checkpoint", c.id, c.name, c.expired ? `Expired · its saved versions are no longer kept (${new Date(c.expires).toLocaleString()})` : `${new Date(c.at).toLocaleString()} · ${plural(c.files.length, "file")}`, c.expired));
    list.appendChild(h("strong", null, "Prompts"));
    if (historyError) {
      list.append(retry(historyError, async () => {
        const r = await call<any>("restoreSets", { missionId });
        if (!r.ok || !r.data) { toast(r.error || historyError, "failure"); return; }
        sets = r.data;
        historyError = "";
        if (sel.kind !== "checkpoint" && sets.prompts.length) sel = { kind: "prompt", id: sets.prompts[0].promptId };
        renderList();
        if (sel.kind !== "checkpoint") load();
      }));
      return;
    }
    if (!sets.prompts.length) list.append(h("p", { class: "muted" }, "No changes are linked to individual prompts yet."));
    for (const s of sets.prompts)
      list.appendChild(choice("prompt", s.promptId, s.preview ? `“${s.preview}”` : "Prompt without saved text",
        `${new Date(s.at).toLocaleString()} · ${plural(s.files, "file")} · +${s.added} −${s.removed}`));
    if (sets.more) list.appendChild(h("button", { class: "link", onclick: async () => {
      const next = (await call<any>("restoreSets", { missionId, skip: sets.nextSkip })).data;
      if (!next) { toast("Could not load older prompts. Try again.", "failure"); return; }
      sets.prompts.push(...next.prompts);
      sets.more = next.more;
      sets.nextSkip = next.nextSkip;
      renderList();
    } }, "Show older prompts"));
    list.appendChild(choice("all", null, "Everything this session changed", plural(sets.sessionFiles, "file")));
  };
  let previewId = 0;
  const load = async () => {
    const id = ++previewId;
    applyBtn.disabled = true;
    clear(preview).appendChild(h("p", { class: "muted" }, "Checking files…"));
    const isCp = sel.kind === "checkpoint";
    const result = isCp ? await call<any>("checkpoint.preview", { checkpointId: sel.id }) : await call<any>("restoreSet.preview", { missionId, promptId: sel.id });
    const r = result.ok && result.data ? result.data : { error: result.error ?? "Could not preview these files." };
    if (id !== previewId) return;
    hashes = {};
    clear(preview);
    if (r.error) { preview.append(h("p", { class: "warn-text", role: "alert" }, r.error), h("button", { onclick: load }, "Retry")); return; }
    for (const f of r.files ?? []) hashes[f.path] = f.currentHash ?? null;
    const canApply = isCp ? (r.files ?? []).length > 0 && r.files.every((f: any) => f.canApply) : r.canApply;
    put(preview,
      h("h3", null, "What will change"),
      ...(r.files ?? []).map((f: any) => h("div", null, h("div", { class: "row" },
        h("span", { class: f.canApply ? "dot ok" : "dot bad" }),
        h("span", { class: "grow ellipsis mono", title: f.path }, f.path),
        h("span", { class: "small" }, f.scope === "delete-file" ? "delete" : f.scope === "none" || f.unchanged ? "already matches" : isCp ? "back to the checkpoint" : h("span", null, h("span", { class: "add" }, `+${f.added}`), " ", h("span", { class: "del" }, `−${f.removed}`))),
        f.reason && h("span", { class: (f.canApply ? "muted" : "error-text") + " small", title: f.reason }, f.reason)),
        isCp && f.lines?.length > 0 && h("details", null, h("summary", { class: "small" }, "Show exact text"),
          changePreview(f.lines)))),
      r.reason && h("p", { class: r.canApply ? "muted" : "warn-text" }, r.reason),
      h("p", { class: "muted small" }, isCp
        ? "Each file goes back to its content at the checkpoint, including later edits to those files. Other files are not touched. A recovery copy of every file is stored first, and each restore can be undone from the timeline."
        : "Later edits by others are kept where they don't overlap. A recovery copy of every file is stored first, and each restore appears in the timeline so it can be undone."));
    applyBtn.disabled = !canApply;
  };
  applyBtn.onclick = async () => {
    applyBtn.disabled = true;
    const r = sel.kind === "checkpoint" ? await call("checkpoint.apply", { checkpointId: sel.id, missionId, hashes, viewId }) : await call("restoreSet.apply", { missionId, promptId: sel.id, hashes, viewId });
    toast(r.ok ? r.message ?? "Undone" : r.error ?? "Not undone", r.ok ? "success" : "failure");
    if (r.ok) { dlg.remove(); done(); } else load();
  };
  renderList();
  const dlg = modal("Undo changes", h("div", null,
    list, preview, h("div", { class: "actions" }, h("button", { onclick: () => dlg.remove() }, "Cancel"), applyBtn)), { wide: true });
  if (!historyError) load();
}
