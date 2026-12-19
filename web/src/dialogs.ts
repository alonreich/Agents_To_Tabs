import { setPhrases, grammarRules, ruleLabel, retryGrammar, COMMON_RULES } from "./assist";
import { call, on } from "./bridge";
import { h, clear, put, relTime, bytes, debounce, openMenu, closeMenu, plural, changePreview } from "./dom";
import { modal } from "./editor";

export type Toast = (text: string, kind?: string) => void;

export const switchHook: { run: (accountId: string) => Promise<any>; offer?: (text: string, label: string, fn: () => void, opts?: { ms?: number }) => void } = { run: (accountId) => call("accounts.switch", { accountId }) };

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

export function providerBadge(a: any, S: any): HTMLElement | null {
  const mixed = new Set((S.accounts ?? []).map((x: any) => x.provider ?? "ClaudeCode")).size > 1;
  if (!mixed) return null;
  const name = a.providerName ?? (a.provider === "Codex" ? "Codex" : "Claude Code");
  return h("span", { class: "badge provider" + (a.provider === "Codex" ? " codex" : ""), dataset: { fk: "provider-badge" }, title: `Runs ${name} sessions` }, name);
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
  const codex = a.provider === "Codex";
  const agent = codex ? "Codex" : "Claude Code";
  const out = h("div", { class: "signin-out", role: "log", "aria-live": "polite" });
  const log = h("details", { class: "signin-log" }, h("summary", null, `Messages from ${agent}`), out);
  let pageUrl = "";
  let poll = 0;
  let finished = false;
  const methods: [string, string, string][] = codex ? [
    ["chatgpt", "ChatGPT plan", "Sign in on the ChatGPT page in your browser. Uses that plan's allowance."],
    ["device", "Code on another device", "Shows a page address and a code to enter there."],
  ] : [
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
    setStatus("wait", `Code sent. Waiting for ${agent} to confirm…`);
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
    codeStep.hidden = codex;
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
    h("p", { class: "muted small" }, codex ? "Only this account's private profile is signed in. Your own Codex login is not used or changed." : "Only this account's private profile is signed in. Your own Claude Code login is not touched.")),
    { onClose: () => { stopPolling(); offLine(); offEnd(); if (!finished) void call("accounts.signinCancel", { accountId: a.id }); } });
}

export function aliasEditor(a: any, toast: Toast): HTMLElement {
  const wrap = h("span", { class: "alias-edit" });
  const show = () => {
    clear(wrap).append(h("button", { class: "alias-btn", dataset: { fk: "alias-" + a.id }, title: "Rename this account", "aria-label": `Rename account ${a.alias}`, onclick: edit }, h("span", null, a.alias), h("span", { class: "pencil", "aria-hidden": "true" }, "✎")));
  };
  const edit = () => {
    const inp = h("input", { value: a.alias, maxlength: 40, "aria-label": "Account name" }) as HTMLInputElement;
    const error = h("span", { role: "status", class: "warn-text small" });
    let done = false;
    const finish = async (save: boolean) => {
      if (done) return;
      done = true;
      const v = inp.value.trim();
      if (save && !v) { done = false; error.textContent = "Enter a name."; inp.setAttribute("aria-invalid","true"); return; }
      if (save && v && v !== a.alias) {
        const r = await call("accounts.rename", { accountId: a.id, alias: v });
        if (!r.ok) { done = false; error.textContent = r.error ?? "Not renamed"; inp.setAttribute("aria-invalid","true"); return; }
        else { a.alias = v; toast(r.message ?? "Renamed", "success"); }
      }
      show();
      wrap.querySelector<HTMLElement>("button")?.focus();
    };
    inp.addEventListener("keydown", (e) => { if (e.key === "Enter") { e.preventDefault(); finish(true); } else if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); finish(false); } });
    inp.addEventListener("blur", () => finish(true));
    clear(wrap).append(inp, error);
    inp.focus();
    inp.select();
  };
  show();
  return wrap;
}

export function usageLight(pct: number | null | undefined) {
  return pct == null ? "" : pct > 85 ? "light-red" : pct >= 70 ? "light-amber" : "";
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
        h("span", { class: "u-bar" }, h("span", { class: `u-fill ${usageLight(v)}`, style: { width: `${Math.min(100, v ?? 0)}%` } })),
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

export async function openShip(t: any, toast: Toast, lasting?: (text: string, label: string, fn: () => void, opts?: { ms?: number }) => void) {
  const r = await call<any>("ship.preview", { missionId: t.missionId });
  if (!r.ok) { toast(r.error ?? "Git is not available here", "failure"); return; }
  const p = r.data;
  const message = h("textarea", { rows: 3, maxlength: 5000, "aria-label": "Commit message", placeholder: "What changed and why" }) as HTMLTextAreaElement;
  message.value = p.title ?? "";
  const push = h("input", { type: "checkbox", disabled: !p.remote, dataset: { fk: "ship-push" } }) as HTMLInputElement;
  const pr = h("input", { type: "checkbox", disabled: !p.canPullRequest, dataset: { fk: "ship-pr" } }) as HTMLInputElement;
  push.checked = !!p.remote && !p.onMainBranch;
  pr.onchange = () => { if (pr.checked) push.checked = true; };
  const go = h("button", { class: "primary", dataset: { fk: "ship-go" } }, "Commit…") as HTMLButtonElement;
  const sync = () => { go.textContent = pr.checked ? "Commit and open pull request…" : push.checked ? "Commit and push…" : "Commit…"; go.disabled = !message.value.trim() || (!p.files.length && !push.checked && !pr.checked); };
  message.oninput = sync; push.onchange = sync; pr.addEventListener("change", sync); sync();
  const files = p.files.length ? h("ul", { class: "ship-files" }, p.files.map((f: string) => h("li", { dir: "ltr" }, f)), p.more ? h("li", { class: "muted" }, `and ${p.more} more`) : null)
    : h("p", { class: "muted" }, p.ahead ? `No new changes. ${plural(p.ahead, "commit")} not pushed yet.` : "No changes to commit.");
  const dlg = modal("Commit and share", h("div", { class: "ship" },
    h("p", null, `Branch `, h("strong", { dir: "ltr" }, p.branch), p.isCopy ? " · this session's own copy" : "", h("br"), h("span", { class: "muted small", dir: "ltr" }, p.folder)),
    p.onMainBranch && h("p", { class: "hold needs" }, `You are on ${p.branch}. Pushing sends these changes straight to it.`),
    files,
    h("label", null, "Commit message", message),
    h("label", { class: "check" }, push, ` Push to ${p.remote ?? "a remote (none set up)"}`),
    h("label", { class: "check" }, pr, p.canPullRequest ? " Open a pull request (GitHub CLI)" : " Open a pull request (needs a remote and the GitHub CLI)"),
    h("div", { class: "actions" }, h("button", { onclick: () => dlg.remove() }, "Cancel"), go)), { dirty: () => message.value.trim() !== (p.title ?? "") });
  go.onclick = async () => {
    go.disabled = true;
    const res = await call<any>("ship.run", { missionId: t.missionId, message: message.value, push: push.checked, pullRequest: pr.checked });
    if (res.data?.cancelled) { sync(); return; }
    if (!res.ok) { toast(res.error ?? "Nothing was committed", "failure"); sync(); return; }
    dlg.remove();
    if (res.data?.url && lasting) lasting(res.message ?? "Opened a pull request.", "Open pull request", () => { void call("ship.openPullRequest", { missionId: t.missionId }).then((o) => { if (!o.ok) toast(o.error ?? "The pull request did not open.", "failure"); }); }, { ms: 30000 });
    else toast(res.message + (res.data?.url ? ` ${res.data.url}` : ""), "success");
  };
  message.focus();
}

let creating = false;
export async function startSession(S: any, toast: Toast, opened: () => void, folder?: string, initial?: string) {
  if (creating) return;
  creating = true;
  try {
    if (!folder) {
      const f = await call<string>("pickFolder", { initial: initial ?? null });
      if (!f.ok || !f.data) { if (f.error) toast(f.error, "failure"); return; }
      folder = f.data;
    }
    const r = await call<any>("newSession", { folder, priority: "Normal" });
    if (!r.ok) { if (!r.data?.cancelled) toast(r.error ?? "Could not start", "failure"); return; }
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
    if (starting) return;
    busy(true);
    try {
      if (it.accountId !== S.activeAccountId && !(await confirmOtherAccount(it))) return;
      const r = await call("finder.open", { kind: it.kind, id: it.id, accountId: it.accountId, viewId: it.openViewId, copy });
      if (!r.ok) { toast(r.error ?? "Could not open", "failure"); return; }
      if (r.message) toast(r.message, "info");
      dlg.remove();
      onOpened();
    } finally { busy(false); }
  };
  const remove = async (it: any) => {
    if (!(await confirmSessionDelete(it.title, it.provider === "Codex"))) return;
    const r = await call("finder.remove", { kind: it.kind, id: it.id });
    if (!r.ok) { toast(r.error ?? "Not deleted", "failure"); return; }
    all = all.filter((x) => x !== it); render();
    const text = `Deleted "${it.title}" and its ${it.provider === "Codex" ? "Codex chat" : "Claude Code"} files.`;
    if (undo) undo(text, r.resultId ?? undefined, () => { if (dlg.isConnected) { search(); search.flush(); } });
    else toast(text, "success");
  };
  const showMenu = (it: any, x: number, y: number) => {
    openMenu(input, [
      it.accountId !== S.activeAccountId && { heading: `Switches to ${it.accountAlias}` },
      { label: it.openViewId ? "Go to tab" : "Resume session", onClick: () => open(it) },
      it.kind === "external" && it.provider !== "Codex" && { label: "Open as a separate copy", detail: "the original is not changed", onClick: () => open(it, true) },
      "sep",
      { label: "Delete session", detail: "asks first · Ctrl+Z undoes it for a minute", danger: true, onClick: () => remove(it) },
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
      onmousemove: () => { if (sel !== i) { sel = i; markSel(); } },
    },
      h("div", { class: "fc-head" },
        h("span", { class: "fr-title" }, it.title),
        h("span", { class: "fc-acc", title: it.accountEmail ? `${it.accountAlias} — ${it.accountEmail}` : it.accountAlias }, h("span", { class: "acc-dot", "aria-hidden": "true" }), it.accountAlias)),
      summary,
      h("div", { class: "fc-foot" },
        h("span", { class: "fr-folder" }, "‎" + it.folder + "‎"),
        it.openViewId && h("span", { class: "fr-state open" }, "Open in a tab"),
        it.kind === "external" && h("span", { class: "fr-state" }, it.provider === "Codex" ? "In Codex" : "Outside the app"),
        h("span", { class: "fr-time", title: new Date(it.lastActive).toLocaleString() }, relTime(it.lastActive))));
  };
  const markSel = () => {
    results.querySelectorAll(".finder-row").forEach((el, i) => { el.classList.toggle("sel", i === sel); el.setAttribute("aria-selected", String(i === sel)); });
    if (results.querySelector(`#finder-row-${sel}`)) input.setAttribute("aria-activedescendant", `finder-row-${sel}`); else input.removeAttribute("aria-activedescendant");
  };
  const render = () => {
    clear(results);
    if (all.length === 0) results.appendChild(h("div", { class: "empty" }, input.value ? "No matching sessions." : "No sessions yet. Select New session to start one."));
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
    if (e.key === "ArrowDown") move(input.value ? 1 : columns());
    else if (e.key === "ArrowUp") move(input.value ? -1 : -columns());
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
  const progress = h("span", { role: "status", hidden: true });
  let starting = false;
  const busy = (on: boolean) => {
    starting = on;
    progress.hidden = !on;
    progress.textContent = on ? "Opening…" : "";
    dlg?.querySelectorAll<HTMLButtonElement>(".finder-start, .recent-folders button").forEach((b) => { b.disabled = on; });
    dlg?.setAttribute("aria-busy", String(on));
  };
  const startIn = async (folder?: string) => {
    if (starting) return;
    busy(true);
    try { await startSession(S, toast, () => { dlg.remove(); onOpened(); }, folder, recentFolders()[0]); }
    finally { busy(false); }
  };
  const startBtn = h("button", { class: "primary finder-start", title: "Choose a project folder and start Claude there", onclick: () => startIn() }, "New session");
  const dlg = modal("Sessions", h("div", { class: "finder" },
    h("div", { class: "finder-bar" }, startBtn, input),
    recent,
    title, progress, results, more), { wide: true, onClose: closeMenu });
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

export function confirmSessionDelete(title: string, codex = false): Promise<boolean> {
  return new Promise((resolve) => {
    let done = false;
    const finish = (v: boolean) => { if (done) return; done = true; dlg.remove(); resolve(v); };
    const dlg = modal("Delete this session?", h("div", null,
      h("p", null, `“${title}” is deleted with its conversation, drafts, waiting messages and checkpoints.`),
      codex && h("p", { dataset: { fk: "delete-codex" } }, "The chat is also deleted from Codex on this PC."),
      h("p", { class: "muted small" }, "You can undo it for one minute. After that it is gone for good."),
      h("div", { class: "actions" },
        h("button", { class: "primary", dataset: { fk: "delete-keep" }, onclick: () => finish(false) }, "Cancel"),
        h("button", { class: "danger", dataset: { fk: "delete-confirm" }, onclick: () => finish(true) }, "Delete session"))),
      { onClose: () => { if (!done) { done = true; resolve(false); } } });
  });
}

export const PERMISSION_MODES = ["Restricted", "Project", "Turbo"];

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
  const keepCurrent = !!S.activeAccountId;
  const hasExisting = S.accounts.some((a: any) => a.kind === "ExistingLogin");
  let step = 1;
  let kind = "Subscription";
  let provider = "ClaudeCode";
  const suggested: Record<string, string> = { Subscription: S.accounts.length ? "Work" : "Personal", ApiKey: "API", ExistingLogin: "My Claude", CodexSubscription: "Codex", CodexApiKey: "OpenAI API" };
  for (const [id, base] of Object.entries(suggested)) {
    let i = 2;
    while (S.accounts.some((a: any) => a.alias.toLowerCase() === suggested[id].toLowerCase())) suggested[id] = base + " " + i++;
  }
  const aliasProblem = h("span", { role: "status", class: "warn-text small" });
  const alias = h("input", { type: "text", maxlength: 40, "aria-label": "Account name", placeholder: "For example Personal or Work" }) as HTMLInputElement;
  const key = h("input", { type: "password", autocomplete: "off", spellcheck: false, "aria-label": "API key", placeholder: "sk-ant-…" }) as HTMLInputElement;
  const keyHint = h("div", { class: "small", role: "status" });
  const body = h("div", { class: "wizard" });
  let busy = false;
  const isCodex = () => provider === "Codex";
  const slot = (k: string) => (isCodex() ? "Codex" : "") + k;
  const keyOk = () => isCodex() ? /^sk-(?!ant-)[A-Za-z0-9_-]{20,}$/.test(key.value.trim()) : /^sk-ant-[A-Za-z0-9_-]{20,}$/.test(key.value.trim());
  const checkKey = () => {
    const v = key.value.trim();
    keyHint.className = "small " + (v && !keyOk() ? "warn-text" : "muted");
    keyHint.textContent = !v ? (isCodex() ? "Paste the key you created on the OpenAI dashboard." : "Paste the key you created in the Anthropic Console.")
      : keyOk() ? "Looks right. It is stored encrypted for your Windows user and never shown again."
      : isCodex() ? (v.startsWith("sk-ant-") ? "This is an Anthropic key. Codex needs an OpenAI API key." : "This does not look like an OpenAI API key. It starts with sk-.") : "This does not look like an API key. It starts with sk-ant-.";
    renderNav();
  };
  key.addEventListener("input", checkKey);
  alias.addEventListener("input", () => renderNav());
  const nav = h("div", { class: "wizard-nav" });
  const steps = h("ol", { class: "wizard-steps", "aria-label": "Steps" });
  const content = h("div", { class: "wizard-content" });
  const choice = (k: string, icon: string, title: string, text: string) => h("button", {
    class: "wizard-choice" + (kind === k ? " on" : ""), dataset: { fk: "kind-" + k },
    onclick: () => { if (k !== "ApiKey") key.value = ""; key.type = "password"; kind = k; alias.value = alias.value.trim() && !Object.values(suggested).includes(alias.value) ? alias.value : suggested[slot(k)]; step = 2; render(); },
  }, h("span", { class: "wizard-icon", "aria-hidden": "true" }, icon), h("span", null, h("strong", null, title), h("small", null, text)));
  const canNext = () => step === 2 ? !aliasProblem.textContent && alias.value.trim().length > 0 && (kind !== "ApiKey" || keyOk()) : true;
  const renderNav = () => {
    aliasProblem.textContent = !alias.value.trim() ? "Enter a name." : S.accounts.some((a: any) => a.alias.toLowerCase() === alias.value.trim().toLowerCase()) ? "Choose a name you have not used yet." : "";
    clear(nav);
    if (step > 1) nav.append(h("button", { disabled: busy, onclick: () => { key.type = "password"; step--; render(); } }, "Back"));
    nav.append(h("span", { class: "grow" }));
    if (step === 2) nav.append(h("button", { class: "primary", disabled: !canNext() || busy, dataset: { fk: "wizard-next" }, onclick: finish }, kind === "Subscription" ? "Next: sign in" : "Add account"));
  };
  const render = () => {
    clear(steps).append(...["Choose", "Name", kind === "ApiKey" ? "Done" : "Sign in"].map((n, i) => h("li", { class: i + 1 < step ? "done" : i + 1 === step ? "now" : "", "aria-current": i + 1 === step ? "step" : null }, n)));
    clear(content);
    if (step === 1) {
      const agentPick = (p: string, label: string) => h("button", { type: "button", role: "radio", "aria-checked": String(provider === p), class: "seg" + (provider === p ? " on" : ""), dataset: { fk: "provider-" + p },
        onclick: () => { provider = p; key.placeholder = p === "Codex" ? "sk-…" : "sk-ant-…"; render(); } }, label);
      content.append(h("h3", null, "Which coding agent?"),
        h("div", { class: "segmented", role: "radiogroup", "aria-label": "Coding agent" }, agentPick("ClaudeCode", "Claude Code"), agentPick("Codex", "Codex (OpenAI)")),
        ...(isCodex() && S.codex?.readiness?.state !== "ready" ? [h("p", { class: "warn-text small", role: "status" }, S.codex?.readiness?.message ?? "Looking for Codex…")] : []),
        h("h3", null, isCodex() ? "How do you use Codex?" : "How do you use Claude?"),
        isCodex()
          ? h("div", { class: "wizard-choices", role: "group", "aria-label": "Account type" },
            choice("Subscription", "✉", "ChatGPT plan", "Sign in with ChatGPT in the browser. Usage comes from your plan."),
            choice("ApiKey", "🔑", "OpenAI API key", "From the OpenAI dashboard. Each message is billed to the key's organization."))
          : h("div", { class: "wizard-choices", role: "group", "aria-label": "Account type" },
            choice("Subscription", "✉", "Claude subscription", "Sign in with your email in the browser. Usage comes from your plan."),
            choice("ApiKey", "🔑", "API key", "From the Anthropic Console. Each message is billed to the key's organization."),
            !hasExisting && choice("ExistingLogin", "💻", "Existing Claude Code login", "No sign-in needed if you already use the claude command.")),
        h("p", { class: "muted small" }, isCodex() ? "Each Codex account signs in fresh and keeps its own private profile. Your own Codex login is never used." : "Not sure? Choose the first one. You can add more accounts later and switch between them at any time."));
    } else if (step === 2) {
      content.append(h("h3", null, "Give it a name"),
        h("label", { class: "field" }, "Name shown in the app", alias, aliasProblem),
        h("p", { class: "muted small" }, "You can change it later: click the name in Settings › Accounts."));
      if (kind === "ApiKey") {
        content.append(h("label", { class: "field" }, "API key", h("div", { class: "row" }, key, revealButton(key),
            h("button", { type: "button", onclick: async () => { const r = await call<string>("clipboard.read"); if (r.ok && r.data) { key.value = r.data.trim(); checkKey(); } else toast("Nothing to paste. Copy the key first.", "info"); } }, "Paste"))),
          keyHint,
          isCodex() ? h("p", { class: "small" }, "No key yet? ", h("a", { href: "#", onclick: (e: Event) => { e.preventDefault(); void call("openExternal", { url: "https://platform.openai.com/api-keys" }); } }, "Create one on the OpenAI dashboard"), ".") :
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
    const r = await call("accounts.add", { kind, provider, alias: alias.value.trim(), apiKey: kind === "ApiKey" ? key.value.trim() : null });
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
      const switched = await switchHook.run(id);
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
      const added = { id, alias: alias.value.trim(), kind, provider };
      if (keepCurrent) {
        const text = `${added.alias} added. You stay in your current account.`;
        const go = async () => { const r = await switchHook.run(id); if (!r.ok) toast(r.error ?? "Could not switch.", "failure"); };
        const lasting = switchHook.offer;
        if (lasting) lasting(text, `Switch to ${added.alias}`, () => void go(), { ms: 15000 }); else toast(text + " Switch from the account menu.", "success");
      }
      if (kind === "Subscription") openSignIn(added, toast);
      else if (kind === "ExistingLogin") {
        const st = await call<any>("accounts.authStatus", { accountId: id });
        if (st.ok && st.data?.loggedIn) toast(`${added.alias} is ready${st.data.email ? " · " + st.data.email : ""}.`, "success");
        else openSignIn(added, toast);
      } else if (!keepCurrent) toast(`${added.alias} is ready. The key is checked when the first session starts.`, "success");
    };
    if (keepCurrent) await ready(); else await activate();
  }
  body.append(steps, content, nav);
  body.addEventListener("keydown", (e) => { if (e.key === "Enter" && step === 2 && (e.target as HTMLElement).tagName === "INPUT") { e.preventDefault(); void finish(); } });
  render();
  const dlg = modal("Add an account", body, { busy: () => busy && step === 2, dirty: () => step !== 3 && (key.value !== "" || (step === 2 && alias.value.trim() !== suggested[kind])), onClose: () => { key.value = ""; } });
}

let lastSettingsSection = "";
let settingsWindow: { dialog: HTMLElement; navigate: (section?: string) => void } | undefined;
const LOOK = "Look and typing", TOOLS = "Updates and tools", SPELL = "Spelling";
const SECTION_ALIAS: Record<string, string> = { History: "Storage", Data: "Storage", Appearance: LOOK, Components: TOOLS };
const MODE_CHOICES: Record<string, string> = { Project: "Edit this project (Project)", Restricted: "Ask before each action (Restricted)", Turbo: "Do anything, no prompts (Turbo)" };
export const START_SPEEDS: [string, string, number, number][] = [["gentle", "Gentle (one at a time)", 5, 1], ["normal", "Normal", 3, 3], ["fast", "Fast", 0, 6]];
export const LAUNCH_CHOICES: [string, string, boolean, boolean][] = [["empty", "Start empty", false, false], ["tabs", "Reopen my tabs", true, false], ["send", "Reopen tabs and continue", true, true]];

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
  if (settingsWindow?.dialog.isConnected) { settingsWindow.navigate(section); return; }
  const s = { ...S.settings };
  const status = h("div", { role: "status", class: "muted small autosave" }, "Changes save automatically.");
  let saving = 0;
  let closing = false;
  const startup = h("div", { role: "status" });
  const errors = h("div", { class: "save-errors" });
  const failures = new Map<string, HTMLElement>();
  const registration = async () => {
    const result = await call("settings.startup");
    clear(startup);
    if (!result.ok) startup.append(h("span", { class: "warn-text" }, result.error), h("button", { onclick: registration }, "Retry"));
  };
  let current = "General";
  let ruleQuery = "";
  let seq = 0;
  let idn = 0;
  const nid = (p: string) => `set-${p}-${++idn}`;
  const patch = async (p: Record<string, unknown>) => {
    const key = Object.keys(p)[0];
    failures.get(key)?.remove();
    failures.delete(key);
    saving++;
    status.textContent = "Saving…";
    const r = await call<any>("settings.update", { patch: p });
    saving--;
    if (!r.ok && r.data?.cancelled) {
      closing = false;
      status.textContent = saving ? "Saving…" : failures.size ? "Some changes could not be saved." : "Changes save automatically.";
      return false;
    }
    if (r.ok) {
      Object.assign(s, p);
      syncResets();
      status.textContent = saving ? "Saving…" : failures.size ? "Some changes could not be saved." : "Saved. Changes save automatically.";
      if ("startWithWindows" in p || "resumeAfterWindowsRestart" in p) void registration();
      if (closing && !saving && !failures.size) queueMicrotask(() => (dlg as any).close());
    } else {
      closing = false;
      status.textContent = "Could not save";
      const control = pane.querySelector<HTMLInputElement>('[data-setting="' + CSS.escape(key) + '"], [data-keys~="' + CSS.escape(key) + '"]');
      const label = control?.labels?.[0]?.textContent ?? "Folder exclusions";
      const message = h("div", { class: "warn-text small", role: "alert" }, label + " · " + (r.error ?? "Could not save."), " ",
        h("button", { class: "link", onclick: async () => { if (await patch(p)) await rerender(); } }, "Retry"),
        h("button", { class: "link", onclick: () => { failures.delete(key); message.remove(); if (!failures.size) status.textContent = "Changes save automatically."; void rerender(); } }, "Discard"));
      errors.append(message);
      failures.set(key, message);
      toast(r.error ?? "Not saved", "failure");
    }
    return r.ok;
  };
  const atDefault = (name: string) => {
    const d = S.settingsDefaults;
    return !!d && name in d && JSON.stringify(s[name]) === JSON.stringify(d[name]);
  };
  const syncResets = () => {
    for (const b of pane.querySelectorAll<HTMLElement>("[data-reset-for]")) {
      const hide = b.dataset.resetFor!.split(" ").every(atDefault);
      if (hide && b === document.activeElement) b.closest(".setting, .row")?.querySelector<HTMLElement>("[data-setting]")?.focus();
      b.hidden = hide;
    }
  };
  const resetButton = (names: string | string[], label: string) => {
    const list = Array.isArray(names) ? names : [names];
    return h("button", { class: "link reset-pref", dataset: { resetFor: list.join(" ") }, hidden: list.every(atDefault), "aria-label": "Reset " + label + " to default", onclick: async () => {
      for (const name of list) {
        const r = await reset(name);
        if (!r.ok) { if (!r.data?.cancelled) toast(r.error ?? "Not reset", "failure"); return; }
        s[name] = r.data;
        if (name === "startWithWindows" || name === "resumeAfterWindowsRestart") void registration();
      }
      await rerender('[data-reset-for="' + list.join(" ") + '"]');
    } }, "Reset");
  };
  const reset = (name: string) => call<any>("settings.reset", { name });
  let memo: Map<string, Promise<any>> | null = null;
  const cached = (name: string): Promise<any> => {
    if (!memo) return call<any>(name);
    if (!memo.has(name)) memo.set(name, call<any>(name));
    return memo.get(name)!;
  };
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
      h("div", null, h("label", { for: cid }, label), opts.disabled ? null : infoBtn(hid, label), helpLine(hid, help)), !opts.disabled && resetButton(name, label));
  };

  const num = (name: string, label: string, opts: { min?: number; max?: number; step?: number; scale?: number; unit?: string; help?: string; disabled?: boolean } = {}) => {
    const scale = opts.scale ?? 1;
    const shown = () => String(Math.round((Number(s[name]) / scale) * 100) / 100);
    const scope = name === "weeklyThreshold" ? "Weekly limit" : name === "fiveHourThreshold" ? "5-hour limit" : "";
    const iid = nid("n"), uid2 = nid("u"), hid = opts.help ? nid("h") : undefined;
    const inp = h("input", { type: "number", id: iid, "aria-label": scope ? scope + " · " + label : undefined, value: shown(), min: opts.min, max: opts.max, step: opts.step ?? 1, disabled: opts.disabled, dataset: { setting: name },
      "aria-describedby": [opts.unit ? uid2 : "", hid ?? ""].filter(Boolean).join(" ") || undefined }) as HTMLInputElement;
    const error = h("div", { class: "warn-text small", role: "status", id: iid + "-error" });
    inp.setAttribute("aria-errormessage", error.id);
    inp.addEventListener("keydown", e => {
      if (e.key === "Escape") { e.stopPropagation(); e.preventDefault(); inp.value = shown(); inp.removeAttribute("aria-invalid"); clear(error); inp.dispatchEvent(new Event("input")); }
      if (e.key === "Enter") { e.preventDefault(); inp.blur(); }
    });
    inp.addEventListener("change", async () => {
      const raw = inp.value.trim();
      const n = Number(raw);
      const range = `${opts.min ?? 0}–${opts.max ?? "∞"}${opts.unit ? " " + opts.unit : ""}`;
      clear(error);
      inp.removeAttribute("aria-invalid");
      if (!raw || !Number.isFinite(n) || inp.validity.stepMismatch) {
        inp.setAttribute("aria-invalid", "true");
        error.textContent = "Enter " + range + " in steps of " + (opts.step ?? 1) + ".";
        inp.value = shown(); inp.dispatchEvent(new Event("input")); toast(`${label}: enter a number (${range}).`, "failure"); return; }
      const c = Math.min(opts.max ?? Infinity, Math.max(opts.min ?? -Infinity, n));
      if (c !== n) { inp.value = String(c); inp.dispatchEvent(new Event("input")); error.textContent = "Allowed range " + range + ". Set to " + c + "."; toast(`${label}: use ${range}. Set to ${c}${opts.unit ? " " + opts.unit : ""}.`, "info"); }
      inp.disabled = true;
      const value = scale === 1 ? c : Math.round(c * scale);
      const ok = await patch({ [name]: value });
      if (!ok) { inp.disabled = false; inp.setAttribute("aria-invalid", "true"); error.textContent = "Could not save. Retry above or edit this value."; return; }
      if (scale !== 1) await rerender('[data-setting="' + name + '"]');
      inp.value = shown();
      inp.disabled = false;
    });
    const preview = h("div", { class: "font-preview" }, "Message preview · Aa 123");
    const slider = h("input", { type: "range", min: opts.min, max: opts.max, value: shown(), "aria-label": "Message text size" });
    const sync = () => { slider.value = inp.value; preview.style.fontSize = slider.value + "px"; };
    if (name === "editorFontSize") {
      sync();
      slider.oninput = () => { inp.value = slider.value; sync(); };
      slider.onchange = () => inp.dispatchEvent(new Event("change"));
      inp.addEventListener("input", sync);
    }
    return h("div", { class: "setting" + (opts.disabled ? " is-disabled" : "") },
      h("div", { class: "row" }, h("label", { for: iid }, label), opts.disabled ? null : infoBtn(hid, label), h("span", { class: "grow" }), inp, opts.unit && h("span", { class: "muted unit", id: uid2 }, opts.unit),
        h("button", {
          class: "link reset-pref", dataset: { resetFor: name }, hidden: atDefault(name), disabled: opts.disabled, "aria-label": `Reset ${label} to default`, onclick: async () => {
            const r = await reset(name);
            if (!r.ok || typeof r.data !== "number") { toast(r.error ?? "Not reset", "failure"); return; }
            s[name] = r.data;
            inp.value = shown(); sync(); clear(error); inp.removeAttribute("aria-invalid");
            syncResets();
            if (scale !== 1) await rerender();
            toast("Reset to default");
          },
        }, "Reset")),
      helpLine(hid, opts.help), error, name === "editorFontSize" && [slider, preview]);
  };

  const select = (name: string, label: string, values: [string, string][], opts: { help?: string; numeric?: boolean; extra?: (v: string) => string; onPick?: (v: string) => boolean | Promise<boolean>; disabled?: boolean; current?: string; patch?: (v: string) => Record<string, unknown>; keys?: string[]; rerender?: boolean } = {}) => {
    const iid = nid("s"), hid = opts.help ? nid("h") : undefined;
    const cur = opts.current ?? String(s[name] ?? S.settingsDefaults?.[name] ?? (name === "defaultMode" ? "Project" : ""));
    const list = values.slice();
    if (opts.extra && cur && !list.some(([v]) => v.toLowerCase() === cur.toLowerCase())) list.push([cur, opts.extra(cur)]);
    const scope = name === "weeklyThreshold" ? "Weekly limit · " : name === "fiveHourThreshold" ? "5-hour limit · " : "";
    const sel = h("select", { id: iid, "aria-label": scope ? scope + label : undefined, "aria-describedby": hid, disabled: opts.disabled, dataset: { setting: name, keys: (opts.keys ?? []).join(" ") || undefined } },
      ...list.map(([v, t]) => h("option", { value: v, selected: cur.toLowerCase() === v.toLowerCase() }, t))) as HTMLSelectElement;
    let prev = sel.value;
    sel.addEventListener("change", async () => {
      const v = sel.value;
      if (opts.onPick && !(await opts.onPick(v))) { sel.value = prev; return; }
      const value = name === "ctrlEnterToSend" ? v === "true" : opts.numeric ? Number(v) : v;
      const change = opts.patch ? opts.patch(v) : { [name]: value };
      sel.disabled = true;
      if (await patch(change)) { prev = v; Object.assign(s, change); if (opts.rerender || ["defaultMode", "ctrlEnterToSend"].includes(name)) await rerender('[data-setting="' + name + '"]'); }
      else sel.value = prev;
      sel.disabled = false;
    });
    return h("div", { class: "setting" + (opts.disabled ? " is-disabled" : "") }, h("div", { class: "row" }, h("label", { for: iid }, label), opts.disabled ? null : infoBtn(hid, label), h("span", { class: "grow" }), sel, !opts.disabled && resetButton(opts.keys ?? name, label)), helpLine(hid, opts.help));
  };

  const refresh = async (focus?: string) => {
    const r = await call<any>("state");
    if (r.ok && r.data) { S = r.data; Object.assign(s, S.settings); }
    else { toast("Could not reload settings. Reopen Settings to check your changes.", "failure"); return; }
    await rerender(focus);
  };
  const rerender = async (focus?: string) => {
    memo = null;
    if (!search.value.trim()) return show(current, focus);
    const scroll = sc()?.scrollTop ?? 0;
    await searchNow();
    if (sc()) sc()!.scrollTop = scroll;
    if (focus) pane.querySelector<HTMLElement>(focus)?.focus({ preventScroll: true });
  };

  const unavailable = (section: string, message: string) => [
    h("div", { role: "alert" }, message, " ", h("button", { onclick: () => { search.value = ""; show(section); } }, "Retry")),
  ];
  const sections: Record<string, () => Promise<Node[]> | Node[]> = {
    General: () => {
      const exported = h("div", { role: "status", class: "small" });
      const exportSettings = async () => {
        const r = await call<any>("settings.export");
        if (!r.ok && r.data?.cancelled) return;
        if (!r.ok || !r.resultId) { toast(r.error ?? r.message ?? "Nothing was exported.", r.ok ? "info" : "failure"); return; }
        clear(exported).append(h("span", { dir: "auto", style: { overflowWrap: "anywhere" } }, r.message), " ",
          h("button", { class: "link", onclick: async () => {
            const opened = await call("settings.openExport", { token: r.resultId });
            if (!opened.ok) toast(opened.error ?? "Could not open the folder.", "failure");
          } }, "Open folder"));
      };
      const startsWithWindows = !!s.startWithWindows && !s.neverStartAutomatically;
      return [
        select("defaultMode", "New sessions can", PERMISSION_MODES.map((m) => [m, MODE_CHOICES[m] ?? m] as [string, string]), {
          help: "New sessions use this choice. Existing sessions keep their permissions. Project uses rules, not a Windows sandbox. Restricted asks before actions. Turbo skips permission prompts.",
          onPick: (v) => v !== "Turbo" || turboWaiver(S),
        }),
        h("div", { class: String(s.defaultMode).toLowerCase() === "turbo" ? "banner error" : "muted small" }, ({ turbo: "Turbo skips permission checks for new sessions.", restricted: "New sessions ask before actions.", project: "New sessions can edit files in the project folder." } as Record<string,string>)[String(s.defaultMode ?? "project").toLowerCase()]),
        check("simpleMode", "Show full details", "Off: a calm, clean view. On: also show emails, full folder paths, model, counts, context use, Live changes and extra buttons. Claude's replies are always shown in full.", { checked: s.simpleMode === false, patch: on => ({ simpleMode: !on }), onChange: () => rerender('[data-setting="simpleMode"]') }),
        check("windowsNotifications", "Windows notifications", "When the app is not in front, show a Windows notification when a session needs you or finishes. Permission requests can be allowed once or denied from the notification."),
        select("noteKind", "Note button records", [["audio", "Voice memo"], ["text", "Text note"]], {
          help: "What the note button on each session does. Voice memo records your microphone for up to 2 minutes; Text note lets you type or dictate one line. Existing notes stay unchanged.",
        }),
        select("reviseWith", "Revise with AI uses", [["auto", "The session's own agent"], ["claude", "Claude Code"], ["codex", "Codex"]], {
          help: "Which AI rewrites your message when you press Revise with AI. The session's own agent means Codex in Codex sessions and Claude in Claude sessions. Another choice uses your first signed-in account of that agent.",
        }),
        select("idleNavigateSeconds", "Jump to a session when it resumes", [["0", "Never"], ["5", "After 5 s"], ["10", "After 10 s"], ["30", "After 30 s"], ["60", "After 1 min"]], {
          numeric: true, extra: (v) => `After ${v} s`,
          help: "When a waiting session continues, the app can switch to its tab for you. Choose Never to see a suggestion instead. It never switches while you type or a dialog is open.",
        }),
        h("h4", { class: "settings-group" }, "Startup and restart"),
        select("openOnLaunch", "When the app opens", LAUNCH_CHOICES.map(([v, t]) => [v, t] as [string, string]), {
          current: s.restoreTabs === false ? "empty" : s.autoResumeAfterRestart ? "send" : "tabs", keys: ["restoreTabs", "autoResumeAfterRestart"], rerender: true,
          patch: (v) => { const c = LAUNCH_CHOICES.find(([k]) => k === v) ?? LAUNCH_CHOICES[1]; return { restoreTabs: c[2], autoResumeAfterRestart: c[3] }; },
          help: "After you choose Exit and open the app again. Waiting messages are sent only once safety checks pass. Usage resets have a separate per-session choice.",
        }),
        check("resumeAfterWindowsRestart", "Reopen after Windows restarts", "If Windows restarts while the app is running, open it again and continue interrupted work. Choosing Exit stops this.", { onChange: () => rerender('[data-setting="resumeAfterWindowsRestart"]') }),
        check("startWithWindows", "Start with Windows", "Open every time you sign in, even after choosing Exit.", { checked: startsWithWindows, onChange: () => rerender('[data-setting="startWithWindows"]') }),
        check("startMinimized", "Start minimized", startsWithWindows || s.resumeAfterWindowsRestart ? "Automatic launches open in the system tray. Open the app from its tray icon." : "Enable Start with Windows or Reopen after Windows restarts first.", { disabled: !startsWithWindows && !s.resumeAfterWindowsRestart }),
        startup,
        check("closeToTray", "Close to system tray", "Closing the window leaves your sessions running in the tray. Use Exit in the tray menu to stop everything."),
        h("details", { class: "advanced" }, h("summary", null, "Advanced"),
          check("offerOwnCopy", "Offer a separate Git copy", "When you start another session in a Git folder that already has one, ask whether it should work in its own copy (git worktree) on a new branch, so the two do not edit the same files."),
          check("externalDiscovery", "Show sessions started outside the app", "Include sessions found in local Claude Code history in Sessions. Turn off to list only sessions managed here."),
          select("startSpeed", "Session start speed", [...START_SPEEDS.map(([v, t]) => [v, t] as [string, string]), ...(START_SPEEDS.some(([, , d, n]) => d === s.staggerSeconds && n === s.maxConcurrentStarts) ? [] : [["custom", `Custom (${s.staggerSeconds} s, ${s.maxConcurrentStarts} at once)`] as [string, string]])], {
            current: START_SPEEDS.find(([, , d, n]) => d === s.staggerSeconds && n === s.maxConcurrentStarts)?.[0] ?? "custom", keys: ["staggerSeconds", "maxConcurrentStarts"], rerender: true,
            onPick: (v) => v !== "custom",
            patch: (v) => { const c = START_SPEEDS.find(([k]) => k === v) ?? START_SPEEDS[1]; return { staggerSeconds: c[2], maxConcurrentStarts: c[3] }; },
            help: "How quickly several sessions start when the app opens. Choose Gentle if opening many tabs slows your PC.",
          })),
        h("h3", null, "Settings backup"),
        h("div", null, h("p", { class: "muted small" }, "Export preferences only. Accounts, keys, local app paths and risk approvals stay on this PC."), h("div", { class: "actions start" },
          h("button", { dataset: { fk: "export" }, title: "A backup holds your settings only: no accounts, keys, sessions or history.", onclick: exportSettings }, "Back up settings…"),
          h("button", { dataset: { fk: "import" }, title: "Load settings from a backup file. Your current choices are replaced; accounts and sessions stay.", onclick: async () => { const r = await call<any>("settings.import"); if (!r.ok && r.data?.cancelled) return; toast(r.ok ? r.message ?? "Imported" : r.error ?? "Not imported", r.ok ? "success" : "failure"); if (r.ok) await refresh(); } }, "Import settings…"),
          ), exported),
      ];
    },
    Usage: () => {
      const off = !s.usageDecisionsEnabled;
      const hintUseless = !off && Number(s.fiveHourThreshold) <= 90 && Number(s.weeklyThreshold) <= 90;
      const pct = (v: string) => v + "%";
      const steps = (extra: string[] = []) => ["80", "85", "90", "95", "98", "99", ...extra].map((v) => [v, pct(v)] as [string, string]);
      return [
        check("usageDecisionsEnabled", "Pause near usage limits", "Sessions pause before their next step and the app asks whether to continue, wait or hand over.", { onChange: () => rerender('[data-setting="usageDecisionsEnabled"]') }),
        check("earlyHint90", "Warn me at 90%", hintUseless ? "Your pause limits are already at or below 90%, so the pause comes first." : "Warn at 90% before a higher pause limit. With pauses off, warn until the allowance runs out. Hard limits still apply.", { disabled: hintUseless }),
        h("h4", { class: "settings-group" }, "5-hour limit"),
        select("fiveHourThreshold", "Pause at", steps(), { numeric: true, extra: pct, disabled: off, rerender: true, help: "When this much of your 5-hour allowance is used, sessions pause and the app asks what to do." }),
        select("fiveHourMinRemainingHours", "Skip if reset is within", [["0", "Always pause"], ["0.5", "30 min"], ["1", "1 h"], ["2", "2 h"], ["3", "3 h"], ["5", "5 h"]], { numeric: true, extra: (v) => `${v} h`, disabled: off, help: "No pause if the 5-hour window resets within this time." }),
        h("h4", { class: "settings-group" }, "Weekly limit"),
        select("weeklyThreshold", "Pause at", steps(["99.5"]), { numeric: true, extra: pct, disabled: off, rerender: true, help: "When this much of your weekly allowance is used, sessions pause and the app asks what to do." }),
        h("p", { class: "muted small" }, "Readings come from Claude Code itself. Subscription percentages appear after the first reply in a session."),
      ];
    },
    [LOOK]: () => [
      h("h4", { class: "settings-group" }, "Look"),
      select("theme", "Theme", [["system", "Match Windows"], ["dark", "Dark"], ["light", "Light"], ["contrast", "High contrast"]], { rerender: true, help: "Choose colors for every window. Match Windows changes with your Windows appearance. High contrast makes borders and text stand out." }),
      check("amberWorkspace", "Amber workspace", s.theme === "contrast" ? "Not used in High contrast." : "Use amber text on dark gray in conversations, messages and file changes.", { disabled: s.theme === "contrast" }),
      check("reducedMotion", "Reduce motion", "Turns off animations. The Windows setting for this is followed too."),
      h("h4", { class: "settings-group" }, "Message box"),
      select("ctrlEnterToSend", "Send message with", [["false", "Enter"], ["true", "Ctrl+Enter"]], { help: "Choose how to send or queue a message. Use Ctrl+Enter if you often write several lines." }),
      h("div", { class: "muted small" }, s.ctrlEnterToSend ? "Enter starts a new line." : "Shift+Enter starts a new line."),
      check("wordWrap", "Wrap long lines", "Show long messages on several lines so you can read them without scrolling sideways. The message itself stays unchanged."),
      num("editorFontSize", "Text size", { min: 10, max: 28, unit: "px", help: "Change the text size in the message box. The default is 14 pixels. This does not change the text sent to Claude." }),
      h("div", { class: "row muted small" }, "Spelling, grammar and typo options are in ", h("button", { class: "link", dataset: { fk: "goto-spelling" }, onclick: () => { search.value = ""; void show(SPELL); } }, "Spelling"), "."),
      check("learnPhrases", "Suggest my repeated sentences", "After you send the same sentence twice, typing its first two words shows the rest in gray. Press Tab or → to accept it. Learned only from your sent messages and kept encrypted on this PC."),
      h("div", { class: "actions start" }, h("button", { class: "link", dataset: { fk: "forget-phrases" }, title: "Delete every sentence the app learned from your messages. Suggestions start over from nothing.", onclick: async () => {
        const r = await call<any>("phrases.forget");
        if (!r.ok && r.data?.cancelled) return;
        toast(r.ok ? r.message ?? "Forgotten" : r.error ?? "Nothing was forgotten.", r.ok ? "success" : "failure");
        if (r.ok) setPhrases([]);
      } }, "Forget learned sentences…")),
    ],
    [SPELL]: () => {
      const words: string[] = [...(s.spellingWords ?? [])];
      const ignored: string[] = [...(s.ignoredIssues ?? [])];
      const off: string[] = [...(s.disabledGrammarRules ?? [])];
      const checking = s.grammarCheck !== false;
      const chips = h("div", { class: "chips spelling-words", "aria-label": "Words in your dictionary" });
      const wordCount = h("span", { class: "muted small", role: "status", dataset: { fk: "word-count" } });
      const wordFilter = h("input", { type: "search", "aria-label": "Find a word in your dictionary", placeholder: "Find a word" }) as HTMLInputElement;
      const exportBtn = h("button", { dataset: { fk: "words-export" }, title: "Save your dictionary as a text file, one word per line.", disabled: !words.length, onclick: async () => {
        const r = await call<any>("spelling.export");
        if (!r.ok && r.data?.cancelled) return;
        toast(r.ok ? r.message ?? "Exported" : r.error ?? "Not exported", r.ok ? "success" : "failure");
      } }, "Export words…") as HTMLButtonElement;
      const clearBtn = h("button", { class: "link danger-text", dataset: { fk: "words-clear" }, title: "Remove every word from your dictionary and show ignored items again. Export first to keep a copy.", disabled: !words.length && !ignored.length, onclick: async () => {
        const r = await call<any>("spelling.clear");
        if (!r.ok && r.data?.cancelled) return;
        toast(r.ok ? r.message ?? "Cleared" : r.error ?? "Nothing was cleared.", r.ok ? "success" : "failure");
        if (r.ok) await refresh();
      } }, "Clear dictionary…") as HTMLButtonElement;
      const drawWords = () => {
        clear(chips);
        exportBtn.disabled = !words.length;
        clearBtn.disabled = !words.length && !ignored.length;
        wordCount.textContent = words.length === 1 ? "1 word" : words.length + " words";
        wordFilter.hidden = words.length < 20;
        if (!words.length) { chips.append(h("span", { class: "muted small" }, "No words yet. Right-click an underlined word and choose Add to dictionary.")); return; }
        const q = wordFilter.value.trim().toLowerCase();
        const match = [...words].sort((x, y) => x.localeCompare(y)).filter((w) => !q || w.toLowerCase().includes(q));
        for (const w of match.slice(0, 200)) chips.append(h("button", { class: "chip", "aria-label": "Remove " + w + " from dictionary", onclick: async () => {
          const next = words.filter((x) => x !== w);
          if (await patch({ spellingWords: next })) { words.splice(0, words.length, ...next); drawWords(); }
        } }, w + " ×"));
        if (!match.length) chips.append(h("span", { class: "muted small" }, "No word matches."));
        if (match.length > 200) chips.append(h("span", { class: "muted small" }, "+" + (match.length - 200) + " more. Type to find a word."));
      };
      wordFilter.addEventListener("input", drawWords);
      const entry = h("input", { type: "text", "aria-label": "Word to add", placeholder: "Add a word", maxlength: 64 }) as HTMLInputElement;
      const addWord = async () => {
        const w = entry.value.trim();
        if (!w) return;
        if (/\s/.test(w)) { toast("Add one word at a time, without spaces.", "info"); return; }
        if (words.includes(w)) { entry.value = ""; return; }
        const next = [...words, w];
        if (await patch({ spellingWords: next })) { words.splice(0, words.length, ...next); entry.value = ""; drawWords(); entry.focus(); }
      };
      entry.addEventListener("keydown", (e) => { if (e.key === "Enter") { e.preventDefault(); void addWord(); } });
      drawWords();
      const ignoredList = h("ul", { class: "ignored-list", "aria-label": "Ignored everywhere" });
      const drawIgnored = () => {
        clear(ignoredList);
        clearBtn.disabled = !words.length && !ignored.length;
        if (!ignored.length) ignoredList.append(h("li", { class: "muted small" }, "Nothing is ignored everywhere."));
        for (const sig of ignored) {
          const [rule, text] = sig.split("\u0001");
          ignoredList.append(h("li", null, h("span", null, "“" + (text ?? "") + "” · " + ruleLabel(rule ?? "")), " ", h("button", { class: "link", onclick: async () => {
            const next = ignored.filter((x) => x !== sig);
            if (await patch({ ignoredIssues: next })) { ignored.splice(0, ignored.length, ...next); drawIgnored(); }
          } }, "Show again")));
        }
      };
      drawIgnored();
      const filter = h("input", { type: "search", "aria-label": "Find a grammar rule", placeholder: "Find a rule", value: ruleQuery }) as HTMLInputElement;
      ruleQuery = "";
      const ruleList = h("div", { class: "rule-list", "aria-busy": "true" }, h("p", { class: "muted small" }, checking ? "Loading rules…" : "Turn on Check spelling and grammar to see the rules."));
      let rules: { name: string; description: string }[] = [];
      const ruleRow = (r: { name: string; description: string }) => {
        const id = nid("rule");
        return h("div", { class: "row check rule" },
          h("input", { type: "checkbox", id, checked: !off.includes(r.name), dataset: { rule: r.name }, onchange: async (e: any) => {
            const on = e.target.checked;
            const next = on ? off.filter((x) => x !== r.name) : [...off, r.name];
            e.target.disabled = true;
            const ok = await patch({ disabledGrammarRules: next });
            e.target.disabled = false;
            if (!ok) { e.target.checked = !on; return; }
            off.splice(0, off.length, ...next);
          } }),
          h("div", null, h("label", { for: id }, ruleLabel(r.name)), h("div", { class: "muted small" }, r.description.replace(/<[^>]*>/g, "").slice(0, 240))));
      };
      const drawRules = () => {
        clear(ruleList);
        ruleList.removeAttribute("aria-busy");
        const q = filter.value.trim().toLowerCase();
        const shown = rules.filter((r) => !q || r.name.toLowerCase().includes(q) || ruleLabel(r.name).toLowerCase().includes(q) || r.description.toLowerCase().includes(q));
        const common = shown.filter((r) => COMMON_RULES[r.name]);
        const rest = shown.filter((r) => !COMMON_RULES[r.name]);
        if (!shown.length) ruleList.append(h("p", { class: "muted small" }, "No rule matches."));
        if (q) { for (const r of shown.slice(0, 300)) ruleList.append(ruleRow(r)); return; }
        for (const r of common) ruleList.append(ruleRow(r));
        if (rest.length) ruleList.append(h("details", { class: "all-rules" }, h("summary", null, "Show all rules (" + rest.length + ")"), ...rest.slice(0, 300).map(ruleRow)));
      };
      const loadRules = async () => {
        clear(ruleList).append(h("p", { class: "muted small" }, "Loading rules…"));
        ruleList.setAttribute("aria-busy", "true");
        rules = await grammarRules().catch(() => []);
        if (!ruleList.isConnected && !pane.contains(ruleList)) return;
        if (rules.length) { drawRules(); return; }
        clear(ruleList).append(h("p", { class: "warn-text small", role: "alert" }, "The grammar checker could not start. ", h("button", { class: "link", onclick: () => { retryGrammar(); void loadRules(); } }, "Retry")));
        ruleList.removeAttribute("aria-busy");
      };
      filter.addEventListener("input", drawRules);
      if (checking) void loadRules();
      const body = h("div", { class: "spelling-body" + (checking ? "" : " is-disabled"), inert: !checking },
        select("spellingDialect", "English variant", [["american", "American"], ["british", "British"], ["australian", "Australian"], ["canadian", "Canadian"], ["indian", "Indian"]], { help: "Spellings like color or colour follow this choice." }),
        check("autoCorrect", "Fix common typos as I type", "Corrects obvious slips like “teh” → “the” when you type a space or punctuation. Ctrl+Z undoes a correction. Words in your dictionary and code are never changed.", { disabled: !checking }),
        h("h4", { class: "settings-group" }, "My dictionary"),
        h("p", { class: "muted small" }, "Words here are never underlined. File and folder names from the open project are known automatically."),
        h("div", { class: "row" }, entry, h("button", { onclick: () => void addWord() }, "Add"), h("span", { class: "grow" }), wordCount),
        wordFilter,
        chips,
        h("div", { class: "actions start" },
          h("button", { dataset: { fk: "words-import" }, title: "Add words from a text file, one per line.", onclick: async () => {
            const r = await call<any>("spelling.import");
            if (!r.ok && r.data?.cancelled) return;
            toast(r.ok ? r.message ?? "Imported" : r.error ?? "Not imported", r.ok ? "success" : "failure");
            if (r.ok) await refresh();
          } }, "Import words…"),
          exportBtn, clearBtn),
        h("h4", { class: "settings-group" }, "Ignored everywhere"),
        ignoredList,
        h("h4", { class: "settings-group" }, "Grammar rules"),
        h("p", { class: "muted small" }, "Turn off rules that get in your way. Common ones are first. Spelling itself is turned off with the switch above."),
        filter,
        ruleList);
      return [
        check("grammarCheck", "Check spelling and grammar", "Underline English spelling and grammar mistakes as you type. Right-click an underline or press Ctrl+. for choices. F8 jumps to the next one. Runs on this PC; nothing is sent anywhere.", { checked: checking, onChange: () => rerender('[data-setting="grammarCheck"]') }),
        ...(checking ? [] : [h("p", { class: "muted small", role: "note" }, "Turn on Check spelling and grammar to use these.")]),
        body,
      ];
    },
    Storage: async () => {
      const [st, ds] = await Promise.all([cached("storage"), cached("data.summary")]);
      if (!st.ok || !st.data || !ds.ok || !ds.data) return unavailable("Storage", st.error || ds.error || "Storage information is unavailable.");
      const d = st.data ?? {};
      const dd = ds.data ?? {};
      const foldersId = nid("f");
      const folders = h("textarea", {
        id: foldersId, class: "mono", rows: 4, "aria-describedby": foldersId + "-h", "aria-label": "Never record these folders, one per line",
      });
      const invalid = h("div", { role: "status", class: "warn-text small" });
      const chips = h("div", { class: "chips" });
      const asText = h("details", { class: "folders-text" }, h("summary", null, "Edit as text"), folders,
        h("div", { class: "muted small", id: foldersId + "-h" }, "Paste one per line: a folder name (skipped anywhere) or a path inside the project, like src/generated. Each line applies to all projects. The app also skips recognized secret names and key extensions.")) as HTMLDetailsElement;
      const entry = h("input", { type: "text", "aria-label": "Folder name or path", placeholder: "Folder name or path", maxlength: 255 });
      const drawFolders = () => {
        folders.value = (s.excludePatterns ?? []).join("\n");
        clear(chips);
        for (const name of s.excludePatterns ?? []) chips.append(h("button", { class: "chip", "aria-label": "Remove " + name, onclick: () => saveFolders(s.excludePatterns.filter((x: string) => x !== name)) }, name + " ×"));
      };
      const saveFolders = async (items: string[]) => {
        const values = items.map(x => x.trim());
        const bad = values.findIndex(x => x.length > 255 || /[:*?"<>|\x00-\x1f]/.test(x) || x.replace(/\\/g, "/").split("/").filter(Boolean).some(p => p === ".." || p.endsWith(".")));
        const excludePatterns = [...new Map(values.filter(Boolean).map(x => x.replace(/\\/g, "/").replace(/^\/+|\/+$/g, "")).filter(Boolean).map(x => [x.toLowerCase(), x])).values()];
        const problem = bad >= 0 ? "Line " + (bad + 1) + " needs a folder name or a path inside the project, like src/generated, without wildcards." : excludePatterns.length > 500 ? "Use up to 500 names." : "";
        invalid.textContent = problem;
        folders.setAttribute("aria-invalid", String(!!problem));
        if (problem) asText.open = true;
        if (!problem && await patch({ excludePatterns })) { entry.value = ""; drawFolders(); }
      };
      folders.onchange = () => saveFolders(folders.value.split(/\r?\n/));
      const add = () => { if (entry.value.trim()) void saveFolders([...(s.excludePatterns ?? []), entry.value]); };
      entry.onkeydown = e => { if (e.key === "Enter") { e.preventDefault(); add(); } };
      drawFolders();
      const boxes: Record<string, HTMLInputElement> = {};
      const count = h("span", { role: "status", class: "muted small" }, "0 selected");
      const selection = () => {
        const n = Object.values(boxes).filter(b => b.checked).length;
        count.textContent = n + " selected";
        const button = pane.querySelector<HTMLButtonElement>("[data-fk=remove-selected]");
        if (button) { button.disabled = !n; button.setAttribute("aria-label", "Remove selected (" + n + ")"); }
      };
      const opt = (key: string, label: string, detail: string) => {
        boxes[key] = h("input", { type: "checkbox", onchange: selection }) as HTMLInputElement;
        return h("label", { class: "row check" }, boxes[key], h("div", null, h("strong", null, label), h("div", { class: "muted small" }, detail)));
      };
      const confirmIn = h("input", { type: "text", id: nid("remove"), oninput: (e: any) => { const button = pane.querySelector<HTMLButtonElement>("[data-fk=remove-all]"); if (button) button.disabled = e.target.value.trim() !== "REMOVE"; e.target.setAttribute("aria-invalid", String(!!e.target.value && button?.disabled)); }, autocomplete: "off", "aria-label": "Type REMOVE to confirm" }) as HTMLInputElement;
      const gb = 1024 ** 3;
      return [
        select("retentionHours", "Keep change history for", [["12", "12 hours"], ["24", "1 day"], ["72", "3 days"], ["168", "7 days"]], {
          numeric: true, extra: (v) => `${v} hours`,
          help: "Older file versions are removed after this time. Undo and checkpoints only reach back this far. History, checkpoints, usage readings and handover backups go first, oldest first when space runs short. Current drafts, queued messages, sign-ins and open handovers are never removed.",
        }),
        num("storageBudgetBytes", "History storage limit", { min: 0.1, max: 200, step: 0.1, scale: gb, unit: "GB", help: "When history reaches this size, the oldest parts are removed first." }),
        check("adaptiveLowSpace", "Save space when the disk is full", "Reduce the history budget to leave 5 GB free when possible. Current work and sign-ins are protected.", { onChange: () => rerender('[data-setting="adaptiveLowSpace"]') }),
        h("div", { class: "field" },
          h("div", { class: "row" }, h("span", { class: "field-title", id: foldersId + "-t" }, "Never record these folders"), infoBtn(foldersId + "-i", "Never record these folders"), h("span", { class: "grow" }),
            h("button", { class: "link", onclick: async () => {
              const r = await reset("excludePatterns");
              if (!r.ok || !Array.isArray(r.data)) { if (!r.data?.cancelled) toast(r.error ?? "Not reset", "failure"); return; }
              s.excludePatterns = r.data;
              drawFolders(); clear(invalid); folders.removeAttribute("aria-invalid");
              toast("The default folder list is back.");
            } }, "Reset list")),
          helpLine(foldersId + "-i", "Changes inside these folders are not saved in history, for example downloaded packages or build output."),
          chips,
          h("div", { class: "row" }, entry, h("button", { onclick: add }, "Add"), h("button", { onclick: async () => {
            const f = await call<string>("pickFolder");
            if (f.data) { entry.value = f.data.split(/[\\/]/).filter(Boolean).pop() ?? ""; entry.focus(); }
          } }, "Browse…")),
          asText, invalid),
        h("div", { class: "row" }, h("span", { class: "grow", title: `Kept data: ${bytes(d.protectedBytes)} · ${d.root ?? ""}` }, `Using ${bytes(d.used)} of ${bytes(d.limit)}`),
          h("button", { dataset: { fk: "cleanup" }, title: "Remove old history now instead of waiting. Current work, drafts and sign-ins are kept.", onclick: async (event: any) => { const b = event.currentTarget; b.disabled = true; const r = await call<any>("cleanupNow"); b.disabled = false; b.textContent = r.ok ? "Clean up now" : "Retry cleanup"; toast(r.ok ? `Cleanup freed ${bytes(r.data?.bytesFreed)}` : r.error ?? "Cleanup failed", r.ok ? "success" : "failure"); if (r.ok) await rerender(); } }, "Clean up now")),
        d.limit != null && d.limit < s.storageBudgetBytes && h("div", { class: "muted small" }, `Lowered to ${bytes(d.limit)} because the disk is nearly full.`),
        d.captureStopped && h("p", { class: "warn-text" }, "The limit is reached: new file versions are not saved (shown as gaps in history). Drafts, queues and sign-ins are kept."),
        h("details", null, h("summary", null, "What is stored"),
          h("div", { class: "muted small" }, `Kept data: ${bytes(d.protectedBytes)} · in ${d.root ?? ""}`),
          h("div", { class: "list small" }, ...(d.parts ?? []).map((p: any) => h("div", { class: "row", title: p.note ?? "" }, h("span", { class: "grow" }, p.name),
            h("span", { class: p.protected ? "badge" : "badge ok" }, p.protected ? "kept" : "removable"), h("span", null, " ", bytes(p.bytes)))))),
        d.limit != null && d.protectedBytes > d.limit && h("p", { class: "warn-text" }, "Kept data alone is larger than the limit. It holds current work, sign-ins or unfinished restores and is never removed automatically."),
        h("details", null, h("summary", null, "Advanced history limits"),
          h("p", null, "Files over " + bytes(s.maxCaptureFileBytes) + " or beyond the first " + s.maxBaselineFiles + " baseline files may be skipped. Active projects skipped " + (d.skippedFiles ?? 0) + " files during baseline scans, including binary files.")),
        h("section", { class: "danger-zone", "aria-label": "Danger zone" },
          h("h3", null, "Danger zone"),
          h("p", { class: "muted" }, `App data lives in ${dd.root ?? d.root ?? ""}. Removing it never touches your project files or your regular Claude Code login.`),
          opt("history", "Change history", `${dd.history?.changes ?? 0} saved changes, ${bytes(dd.history?.bytes)} stored. Current file baselines and recovery copies are kept. Stop running sessions first.`),
          opt("draftRevisions", "Draft revisions", `${dd.draftRevisions ?? 0} older revisions. Your current drafts stay.`),
          opt("notices", "Notifications and activity log", `${dd.notices ?? 0} entries. Items still waiting for your decision stay.`),
          opt("usage", "Usage reading history", `${dd.usage ?? 0} readings.`),
          opt("diagnostics", "Diagnostic logs", bytes(dd.diagnostics)), count,
          h("div", { class: "actions start" }, h("button", {
            class: "danger", dataset: { fk: "remove-selected" }, disabled: true, onclick: async () => {
              const categories = Object.keys(boxes).filter((k) => boxes[k].checked);
              if (!categories.length) { toast("Choose what to remove.", "failure"); return; }
              const x = await call<any>("data.remove", { categories });
              if (!x.ok && x.data?.cancelled) return;
              toast(x.ok ? x.message ?? "Removed" : x.error ?? "Not removed", x.ok ? "success" : "failure");
              if (x.ok) await rerender();
            },
          }, "Remove selected")),
          h("h4", null, "Reset all settings"),
          h("p", { class: "muted" }, "Put every setting back to its default. Accounts, tabs, drafts, history and Windows startup choices are kept."),
          h("div", { class: "actions start" }, h("button", { class: "danger", dataset: { fk: "reset-all" }, onclick: async () => { const r = await call<any>("settings.resetAll"); if (!r.ok && r.data?.cancelled) return; toast(r.ok ? r.message ?? "Settings reset" : r.error ?? "Nothing was changed.", r.ok ? "success" : "failure"); if (r.ok) await refresh(); } }, "Reset all settings…")),
          h("h4", null, "Remove everything"),
          h("p", { class: "muted" }, "Deletes all Agents To Tabs data when you choose Exit: settings, tabs, queues, drafts, history, and the separate sign-in profiles of added accounts (you would sign in again). The app itself stays installed; uninstall it from Windows Settings › Apps."),
          dd.fullRemovalScheduled
            ? h("div", { class: "row" }, h("span", { class: "grow error-text" }, "Scheduled: all app data will be removed when you choose Exit."),
                h("button", { onclick: async () => { const r = await call("data.removeAll", { on: false }); if (!r.ok) toast(r.error ?? "Could not cancel removal.", "failure"); await rerender(); } }, "Cancel removal"))
            : h("div", { class: "row" }, h("label", { for: confirmIn.id }, "Type REMOVE to confirm"), confirmIn, h("button", {
                class: "danger", disabled: true, dataset: { fk: "remove-all" }, onclick: async () => {
                  if (confirmIn.value.trim() !== "REMOVE") { toast("Type REMOVE to confirm.", "failure"); return; }
                  const x = await call<any>("data.removeAll", { on: true });
                  if (!x.ok && x.data?.cancelled) return;
                  toast(x.ok ? x.message ?? "Scheduled" : x.error ?? "Nothing was scheduled.", x.ok ? "info" : "failure");
                  await rerender();
                },
              }, "Remove all at exit"))),
      ];
    },
    [TOOLS]: async () => {
      const r = await cached("components");
      if (!r.ok || !r.data) return unavailable(TOOLS, r.error || "Could not check installed components.");
      const c = r.data ?? {};
      const picked = "Claude Code selected. Sessions you start from now on use it.";
      const line = (label: string, value: any, ok: boolean, action?: Node) => h("div", { class: "row" },
        h("span", { class: ok ? "dot ok" : "dot bad", "aria-hidden": "true" }), h("span", { class: "grow" }, h("strong", null, label), " ", h("span", { class: "muted" }, value || "Not found"), h("span", { class: "sr-only" }, ok ? " (found)" : " (missing)")), action);
      const autoId = nid("set-check-updates"), autoHelp = nid("update-about");
      const auto = h("input", { type: "checkbox", id: autoId, checked: s.checkUpdates !== false, dataset: { setting: "checkUpdates" } }) as HTMLInputElement;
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
      const about = (label: string, text: string) => {
        const id = nid("about");
        return h("div", { class: "row" }, h("strong", null, label), infoBtn(id, label), helpLine(id, text));
      };
      const pending = (S.updates ?? []) as any[];
      return [
        h("h3", null, "Updates"),
        h("div", { class: "row check" }, auto, h("div", null, h("label", { for: autoId }, "Check for updates at startup"),
          infoBtn(autoHelp, "Check for updates at startup"), helpLine(autoHelp, "Check Claude Code, Node.js and npm when the app opens. Nothing installs without your action. Use Check now at any time."))),
        h("div", { class: "row" },
          h("span", { class: "grow muted small" }, pending.length ? pending.map((u) => `${u.name} ${u.latest} is out (you have ${u.installed})`).join(" · ") : S.updateFailures?.length ? "" : S.updatesCheckedAt ? "No updates waiting." : "No check completed yet.",
            !!S.updateFailures?.length && h("div", { class: "warn-text" }, "Could not check " + S.updateFailures.join(", ") + ". Choose Check now to retry.")),
          h("button", { dataset: { fk: "updates-check" }, title: "Look for new versions of Claude Code, Node.js and npm now. Nothing installs without your OK.", onclick: async (e: MouseEvent) => {
            const b = e.currentTarget as HTMLButtonElement; b.disabled = true; b.textContent = "Checking…";
            const r = await call("updates.check");
            b.disabled = false; b.textContent = "Check now";
            toast(r.ok ? r.message ?? "Updates are shown at the top of the window." : r.error ?? "Could not check for updates.", r.ok ? "success" : "failure");
            await refresh('[data-fk="updates-check"]');
          } }, "Check now")),
        ...Object.entries(s.skippedVersions ?? {}).map(([component, version]) => h("div", { class: "row" }, "Skipped " + component + " " + version, h("button", { onclick: async () => {
          const restored = await call("updates.restore", { component });
          if (!restored.ok) toast(restored.error ?? "Check failed.", "failure");
          await refresh();
        } }, "Restore notification"))),
        about("Claude Code", "Choose the installation for new sessions. Existing sessions keep their current version. Recheck scans this PC again."),
        S.claude?.readiness?.state === "broken" && h("div", { class: "banner warn" }, h("span", { class: "grow" }, S.claude.readiness.message),
          h("button", { class: "primary", dataset: { fk: "claude-repair" }, onclick: async (e: MouseEvent) => {
            const b = e.currentTarget as HTMLButtonElement; b.disabled = true; b.textContent = "Repairing…";
            const x = await call("components.repairClaude");
            toast(x.ok ? x.message ?? "Repaired" : x.error ?? "Not repaired", x.ok ? "success" : "failure");
            await refresh('[data-fk="claude-repair"]');
          } }, "Repair Claude Code")),
        h("div", { class: "muted small" }, "In use: " + (c.selected?.path ?? "No working installation")),
        s.claudePath && s.claudePath !== c.selected?.path && h("p", { class: "warn-text" }, "The saved choice is unavailable: " + s.claudePath),
        ...(c.claudeInstalls ?? []).map((i: any) => h("label", { class: "row" },
          h("input", { type: "radio", name: "claude", checked: c.selected?.path === i.path, onchange: async () => { const x = await call("components.chooseClaude", { path: i.path }); toast(x.ok ? picked : x.error ?? "Not selected", x.ok ? "success" : "failure"); await refresh(); } }),
          h("span", { class: "grow" }, i.path), h("span", { class: "muted" }, `${i.version ?? "?"} · ${i.source}${i.problem ? " · " + i.problem : ""}`))),
        h("div", { class: "actions start" },
          h("button", { dataset: { fk: "claude-choose" }, title: "Pick a claude.exe or claude.cmd file yourself.", onclick: async () => { const p = await call<string>("components.browseClaude"); if (!p.ok) { toast(p.error ?? "Could not open the file picker", "failure"); return; } if (p.data) { const x = await call("components.chooseClaude", { path: p.data }); toast(x.ok ? picked : x.error ?? "Not selected", x.ok ? "success" : "failure"); await refresh(); } } }, "Choose another…"),
          h("button", { dataset: { fk: "recheck" }, title: "Search this PC again for Claude Code, Codex, Node.js, npm and Git.", onclick: async () => { const r = await call("components.recheck"); if (!r.ok) toast(r.error ?? "Could not check again.", "failure"); await rerender(); } }, "Recheck"),
          !c.claudeInstalls?.length && h("button", { class: "primary", onclick: async () => { const x = await call("components.installClaude"); toast(x.ok ? x.message ?? "Installing Claude Code" : x.error ?? "Not installed", x.ok ? "info" : "failure"); } }, "Install Claude Code (npm)")),
        about("Codex", "Optional. Agents To Tabs only finds Codex on this PC; it never installs or updates it. Recheck scans this PC again."),
        h("div", { class: S.codex?.readiness?.state === "ready" ? "muted small" : "warn-text small", role: "status", dataset: { fk: "codex-state" } }, S.codex?.readiness?.message ?? "Looking for Codex…"),
        s.codexPath && s.codexPath !== c.codexSelected?.path && h("p", { class: "warn-text" }, "The saved choice is unavailable: " + s.codexPath),
        ...(c.codexInstalls ?? []).map((i: any) => h("label", { class: "row" },
          h("input", { type: "radio", name: "codex", checked: c.codexSelected?.path === i.path, onchange: async () => { const x = await call("components.chooseCodex", { path: i.path }); toast(x.ok ? "Codex selected" : x.error ?? "Not selected", x.ok ? "success" : "failure"); await refresh(); } }),
          h("span", { class: "grow" }, i.path), h("span", { class: "muted" }, `${i.version ?? "?"} · ${i.source}${i.problem ? " · " + i.problem : ""}`))),
        h("div", { class: "actions start" },
          h("button", { dataset: { fk: "codex-choose" }, title: "Pick a codex.exe file yourself.", onclick: async () => { const p = await call<string>("components.browseCodex"); if (!p.ok) { toast(p.error ?? "Could not open the file picker", "failure"); return; } if (p.data) { const x = await call("components.chooseCodex", { path: p.data }); toast(x.ok ? "Codex selected" : x.error ?? "Not selected", x.ok ? "success" : "failure"); await refresh(); } } }, "Choose another…")),
        about("Draft editor", "Choose Notepad++ to edit drafts outside this app. Automatic detection checks common installation folders."),
        s.notepadPlusPlusPath && s.notepadPlusPlusPath !== c.notepadpp && h("div", { class: "warn-text" }, "Saved editor missing: " + s.notepadPlusPlusPath),
        line("Notepad++ (optional)", c.notepadpp, !!c.notepadpp, h("span", { class: "row" },
          h("button", { dataset: { fk: "npp-choose" }, onclick: async () => { const r = await call<any>("settings.browseNotepad"); if (!r.ok && r.data?.cancelled) return; if (r.ok) { toast(r.message ?? "Selected", "success"); await refresh(); } else toast(r.error ?? "Editor unchanged.", "failure"); } }, "Choose…"),
          s.notepadPlusPlusPath && h("button", { onclick: async () => { const r = await call("settings.clearNotepad"); if (r.ok) { toast(r.message ?? "Notepad++ is found automatically.", "success"); await refresh(); } else toast(r.error ?? "Editor unchanged.", "failure"); } }, "Find automatically"))),
        h("details", { open: !c.node || !c.git || !c.npm || !c.webview2 || !c.supported }, h("summary", null, "Diagnostics"),
        h("h3", null, "Installed"),
        line("Windows", `${c.os} · ${c.arch}`, !!c.supported),
        line("WebView2", c.webview2, !!c.webview2),
        line("Node.js", c.node, !!c.node, !c.node ? h("span", { class: "row" },
          h("button", { class: "primary", title: "Runs the official Windows Package Manager in a visible window; Windows may ask for permission", onclick: async () => { const x = await call("components.installNode"); toast(x.ok ? x.message ?? "Installing Node.js LTS" : x.error ?? "Node.js was not installed.", x.ok ? "info" : "failure"); } }, "Install Node.js LTS"),
          h("button", { onclick: () => call("openExternal", { url: "https://nodejs.org/" }) }, "nodejs.org")) : undefined),
        line("npm", c.npm, !!c.npm),
        line("Git", c.git, !!c.git),
        h("h3", null, "Capabilities"),
        ...(c.capabilities ?? []).map((k: any) => h("div", { class: "row" }, h("span", { class: k.available ? "dot ok" : "dot bad", "aria-hidden": "true" }), h("span", { class: "grow" }, k.name, h("span", { class: "sr-only" }, k.available ? " (available)" : " (not available)")), h("span", { class: "muted small" }, k.evidence))),
        (c.inherited?.length ?? 0) > 0 && h("h3", null, "Inherited from your Claude Code setup (read-only)"),
        ...(c.inherited ?? []).map((x: string) => h("div", { class: "muted small" }, x))),
      ];
    },
    Accounts: () => [
      ...S.accounts.map((a: any) => {
        const active = a.id === S.activeAccountId;
        const pays = a.provider === "Codex" ? (a.kind === "ApiKey" ? "Pays with: an OpenAI API key, billed per use" : "Pays with: a ChatGPT plan, in its own private sign-in")
          : a.kind === "ExistingLogin" ? "Pays with: your regular Claude Code login (shared with Claude Code outside this app)"
          : a.kind === "ApiKey" ? "Pays with: an API key, billed per use" : "Pays with: a Claude subscription, in its own private sign-in";
        const warning = signInWarning(a);
        return h("div", { class: `acc-card ${active ? "is-active" : ""}`, style: { "--acc": a.color } },
          h("div", { class: "title" }, h("span", { class: "acc-dot", "aria-hidden": "true" }), aliasEditor(a, toast), providerBadge(a, S),
            active ? h("span", { class: "badge ok" }, "In use now") : h("span", { class: "grow" }),
            (a.running + a.waiting) > 0 && h("span", { class: "badge" }, `${a.running} running${a.waiting ? ` · ${a.waiting} waiting` : ""}`)),
          a.kind === "ApiKey" ? h("div", { class: "acc-state ok" }, "✓ API key saved") :
            h("div", { class: "row" },
              h("span", { class: "acc-state " + (warning || !a.email ? "pending" : "ok"), role: "status", dataset: { loginAccount: a.id } },
                warning ? warning + (a.email ? " · " + a.email : "") : a.email ? "Signed in as " + a.email : "Check sign-in"),
              !a.identityChanged && h("button", { class: warning || !a.email ? "primary compact" : "compact", dataset: { fk: "signin-" + a.id }, onclick: () => openSignIn(a, toast, () => refresh()) }, a.email ? "Sign in again…" : "Sign in…")),
          h("div", { class: "muted small" }, pays),
          a.identityChanged && h("div", { class: "banner warn" },
            h("p", null, `This profile was signed in as ${a.previousEmail ?? "another account"} and is now signed in as ${a.email ?? "a different account"}. Its sessions are paused and its old usage figures were dropped, so nothing is billed to an account you did not choose. If you resume, the new sign-in pays for this profile's sessions from now on.`),
            h("div", { class: "actions" },
              h("button", { class: "primary", onclick: async () => { const r = await call("accounts.confirmBilling", { accountId: a.id, revision: a.identityRevision }); if (!r.ok) { toast(r.error ?? "Not confirmed", "failure"); return; } toast(`${a.alias}: new sign-in confirmed. Sessions can continue.`, "success"); await refresh(); } }, "Use this sign-in and resume"),
              h("button", { onclick: () => openSignIn(a, toast, () => refresh()) }, "Sign in again…"))),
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
            !active && h("button", { class: "primary", onclick: async () => { const r = await switchHook.run(a.id); if (r.ok) dlg.remove(); else toast(r.error ?? "Could not switch accounts. Try again.", "failure"); } }, `Use ${a.alias} now`),
            a.kind === "ApiKey" && h("button", { dataset: { fk: "key-" + a.id }, onclick: () => openReplaceKey(a, toast) }, "Replace key…")),
          h("div", { class: "account-danger" },
            h("small", null, a.kind === "ApiKey" ? "Removing this account deletes its saved key." : a.kind === "ExistingLogin" ? "Your regular login stays on this PC." : "The separate sign-in profile stays on this PC."),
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
                        if (r.ok) { c.remove(); await refresh(); }
                      } }, "Release"),
                      a.id === S.activeAccountId && h("button", { class: "link", title: "Move sessions to another account with a preview", onclick: async (event: MouseEvent) => {
                        const button = event.currentTarget as HTMLButtonElement;
                        const state = await call("state");
                        const target = state.data?.tabs?.find((x: any) => x.projectId === p.projectId);
                        if (target) { c.remove(); dlg.remove(); openTransfer(state.data, target, toast); return; }
                        const missions = await call<any[]>("projectMissions", { projectId: p.projectId });
                        const mission = missions.data?.find(m => m.accountId === a.id);
                        if (!mission) { button.replaceWith(h("span", { role: "status" }, "Open a session in this project to transfer it.")); return; }
                        button.replaceWith(h("span", { role: "status" }, "Open a project session first. ", h("button", { onclick: async () => {
                          const opened = await call("openMission", { missionId: mission.id, start: false });
                          if (!opened.ok) { toast(opened.error ?? "Could not open this project.", "failure"); return; }
                          const latest = await call("state");
                          const tab = latest.data?.tabs?.find((t: any) => t.missionId === mission.id);
                          if (!tab) { toast("Reopen the project and try again.", "failure"); return; }
                          c.remove(); dlg.remove(); openTransfer(latest.data, tab, toast);
                        } }, "Open project")));
                      } }, "Transfer…"))))),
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
      h("div", { class: "actions" }, h("button", { class: "primary", dataset: { fk: "add-account" }, onclick: () => openAddAccount(S, toast, () => refresh()) }, "Add account")),
      h("p", { class: "muted small" }, "Removing an account keeps project files. Its own sign-in is deleted unless you untick the box."),
    ],

  };
  const sc = () => pane.closest(".modal-body") as HTMLElement | null;
  const show = async (name: string, focus?: string) => {
    runSearch.cancel();
    if (!saving && status.textContent?.endsWith(" results")) status.textContent = "Changes save automatically.";
    const mine = ++seq;
    const ae = document.activeElement as HTMLElement | null;
    const hadFocus = !!ae && pane.contains(ae);
    if (!focus && hadFocus && ae) focus = ae.dataset.fk ? `[data-fk="${ae.dataset.fk}"]` : ae.dataset.setting ? `[data-setting="${ae.dataset.setting}"]` : undefined;
    const keepScroll = name === current ? sc()?.scrollTop ?? 0 : 0;
    current = name;
    lastSettingsSection = name;
    const nodes = (await sections[name]()).filter(Boolean);
    if (mine !== seq || !dlg.isConnected) return;
    if (name === "General") void registration();
    const fromNav = nav.contains(document.activeElement);
    clear(nav);
    for (const k of Object.keys(sections)) nav.appendChild(h("button", { class: k === name && !search.value ? "on" : "", "aria-current": k === name && !search.value ? "page" : undefined, onclick: () => { search.value = ""; show(k); } }, k));
    clear(pane);
    const head = h("h3", { tabindex: -1 }, name);
    pane.append(head);
    if (name !== "Accounts" && !nodes.some(n => n instanceof HTMLElement && n.getAttribute("role") === "alert")) {
      head.append(h("button", { class: "link", onclick: async () => {
        const result = await call("settings.resetGroup", { section: name });
        if (result.ok) { failures.clear(); clear(errors); await refresh(); toast(`${name} is back to its defaults.`, "success"); } else if (!(result.data as any)?.cancelled) toast(result.error ?? "Nothing changed.", "failure");
      } }, "Reset section…"));
    }
    pane.append(...nodes);
    syncResets();
    const box = sc();
    if (box) box.scrollTop = keepScroll;
    const target = focus ? pane.querySelector<HTMLElement>(focus) : null;
    if (target) target.focus({ preventScroll: true });
    else if (hadFocus || fromNav) head.focus({ preventScroll: true });
  };

  const shortcuts = () => modal("Keyboard shortcuts", shortcutSheet(s.ctrlEnterToSend));
  const searchNow = async () => {
    const q = search.value.trim().toLowerCase();
    if (!q) { memo = null; status.textContent = "Changes save automatically."; await show(current); return; }
    memo ??= new Map();
    const mine = ++seq;
    const found: Node[] = [];
    for (const k of Object.keys(sections)) {
      const items: Element[] = [];
      let group = "", subgroup = "";
      const flat = ((await sections[k]()).filter(Boolean) as Element[]).flatMap((n) => n.classList?.contains("spelling-body") ? [...n.children] : [n]);
      for (const n of flat) {
        if (n.matches?.("input[type=search]")) continue;
        if (n.classList?.contains("rule-list")) {
          const hits = (await grammarRules().catch(() => [])).filter((r) => r.name.toLowerCase().includes(q) || ruleLabel(r.name).toLowerCase().includes(q) || r.description.toLowerCase().includes(q));
          if (hits.length) items.push(h("button", { class: "link", dataset: { fk: "rules-search" }, onclick: () => { ruleQuery = search.value.trim(); search.value = ""; void show(SPELL); } }, hits.length === 1 ? "1 grammar rule matches" : hits.length + " grammar rules match"));
          continue;
        }
        if (n.tagName === "H5") { subgroup = n.textContent ?? ""; continue; }
        if (/^H[1-4]$/.test(n.tagName)) { group = n.textContent ?? ""; subgroup = ""; continue; }
        const heading = n instanceof HTMLDetailsElement ? n.querySelector("summary")?.textContent ?? "" : group + " " + subgroup;
        const parts = n instanceof HTMLDetailsElement ? [...n.children].filter((c) => c.tagName !== "SUMMARY") : [n];
        for (const p of parts) if ((heading + " " + p.textContent).toLowerCase().includes(q)) items.push(p);
      }
      if (items.length) found.push(h("h4", { class: "search-group" }, k, " ", h("button", { class: "link", onclick: () => { search.value = ""; show(k); } }, "Open")), ...items);
    }
    if (("keyboard shortcuts " + shortcutSheet(s.ctrlEnterToSend).textContent).toLowerCase().includes(q))
      found.push(h("button", { class: "link", onclick: shortcuts }, "Keyboard shortcuts"));
    if (mine !== seq) return;
    clear(nav);
    for (const k of Object.keys(sections)) nav.appendChild(h("button", { onclick: () => { search.value = ""; show(k); } }, k));
    clear(pane);
    status.textContent = found.filter(n => n.nodeName !== "H4").length + " results";
    pane.append(h("h3", null, "Search results"), ...(found.length ? found : [h("p", { class: "muted" }, "No setting matches. Try another word.")]));
    syncResets();
  };
  const runSearch = debounce(searchNow, 150);
  search.addEventListener("input", () => { seq++; runSearch(); });
  const dlg = modal("Settings", h("div", { class: "settings" },
    h("div", { class: "settings-side" }, search, nav, h("button", { class: "link", onclick: shortcuts }, "Keyboard shortcuts")),
    h("div", { class: "settings-main" }, status, errors, pane)), { wide: true, busy: () => {
      const control = document.activeElement;
      if (control instanceof HTMLElement && pane.contains(control)) control.blur();
      closing = saving > 0;
      return closing;
    }, onClose: () => { runSearch.cancel(); seq++; } });
  const box = dlg.querySelector<HTMLElement>(".modal")!;
  box.classList.add("settings-window");
  const layout = S.settingsLayout ?? {};
  if (layout.width) box.style.width = layout.width + "px";
  if (layout.height) box.style.height = layout.height + "px";
  const head = box.querySelector<HTMLElement>(".modal-head")!;
  const title = head.querySelector("h2")!;
  title.tabIndex = 0;
  title.title = "Drag to move or focus here and use the arrow keys. Double-click or press Home to recenter.";
  let position = Number.isInteger(layout.left) && Number.isInteger(layout.top) ? { left: layout.left, top: layout.top } : undefined;
  const place = () => {
    if (!position) {
      box.style.position = box.style.left = box.style.top = "";
      return;
    }
    box.style.position = "absolute";
    box.style.left = Math.max(0, Math.min(position.left, dlg.clientWidth - box.offsetWidth)) + "px";
    box.style.top = Math.max(0, Math.min(position.top, dlg.clientHeight - box.offsetHeight)) + "px";
  };
  const observer = new ResizeObserver(place);
  observer.observe(box);
  observer.observe(dlg);
  place();
  const remember = () => {
    const saved = { section: current, ...position, width: parseInt(box.style.width) || 0, height: parseInt(box.style.height) || 0 };
    S.settingsLayout = saved;
    return call("settings.layout", saved);
  };
  const move = (left: number, top: number) => {
    position = { left: Math.round(left), top: Math.round(top) };
    place();
    position = { left: box.offsetLeft, top: box.offsetTop };
  };
  let drag: { id: number; x: number; y: number } | undefined;
  head.addEventListener("pointerdown", e => {
    if (!e.isPrimary || e.button !== 0 || (e.target as Element).closest("button")) return;
    e.preventDefault();
    const rect = box.getBoundingClientRect();
    drag = { id: e.pointerId, x: e.clientX - rect.left, y: e.clientY - rect.top };
    head.setPointerCapture(e.pointerId);
  });
  head.addEventListener("pointermove", e => {
    if (drag?.id === e.pointerId) move(e.clientX - drag.x, e.clientY - drag.y);
  });
  head.addEventListener("lostpointercapture", e => {
    if (drag?.id !== e.pointerId) return;
    drag = undefined;
    void remember();
  });
  const recenter = () => { position = undefined; place(); void remember(); };
  head.addEventListener("dblclick", e => { if (!(e.target as Element).closest("button")) recenter(); });
  title.addEventListener("keydown", e => {
    if (e.key === "Home") recenter();
    else {
      const step = e.shiftKey ? 40 : 10;
      const dx = e.key === "ArrowLeft" ? -step : e.key === "ArrowRight" ? step : 0;
      const dy = e.key === "ArrowUp" ? -step : e.key === "ArrowDown" ? step : 0;
      if (!dx && !dy) return;
      move(box.offsetLeft + dx, box.offsetTop + dy);
      if (!e.repeat) void remember();
    }
    e.preventDefault();
    e.stopPropagation();
  });
  const remove = dlg.remove.bind(dlg);
  dlg.remove = () => { observer.disconnect(); if (dlg.isConnected) void remember(); remove(); };
  settingsWindow = { dialog: dlg, navigate: requested => {
    if ([...document.querySelectorAll(".modal-backdrop")].pop() !== dlg) return;
    requested = requested ? SECTION_ALIAS[requested] ?? requested : requested;
    if (requested && sections[requested]) { search.value = ""; void show(requested); }
    search.focus();
  } };
  const saved = lastSettingsSection || layout.section || "General";
  const want = section ? SECTION_ALIAS[section] ?? section : SECTION_ALIAS[saved] ?? saved;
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
    ["F6", "Move between the message box and the conversation"], ["Ctrl+T / Ctrl+K", "Sessions"], ["Ctrl+N", "New session here, or choose a project folder if no tab is open"], ["Ctrl+Plus / Minus / 0", "Zoom in, out or reset"], ["Ctrl+W", "Close the current tab"],
    ["Ctrl+Shift+T", "Reopen the last closed tab"], ["Ctrl+Tab / Ctrl+Shift+Tab", "Next / previous tab"], ["Ctrl+Space", "Next session that needs you"], ["Ctrl+Shift+O", "Overview of all sessions"], ["Win+Alt+A (from any app)", "Bring up the next session that needs you"], ["Ctrl+Shift+← / →", "Move the focused tab"], ["Enter (on a tab)", "Open the tab"], ["Ctrl+1…9", "Tab by position"],
    ["Up / Down (empty message box)", "Recall sent messages"], ["Tab / →", "Use the suggested message"], ["Ctrl+End", "Jump to the latest output"],
    ["Ctrl+Shift+S", "Save a checkpoint"], ["Ctrl+Z / Alt+Z", "Undo the last removal, discard or session delete"], ["F2", "Rename the current session"], ["Ctrl+Shift+N", "Record memo or add note"], ["F12 / Ctrl+Shift+I", "Live changes window"], ["Ctrl+Shift+A", "Revise the message with AI"], ["F8 / Shift+F8", "Next / previous spelling or grammar issue"], ["Ctrl+Shift+C", "Copy the selected text"],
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
      h("div", { class: "actions" }, h("button", { onclick: () => (f as any).requestClose() }, "Cancel"),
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
  const expanded = root.querySelector("details")?.open;
  clear(root);
  const hasAccounts = S.accounts.length > 0;
  const ready = S.claude?.readiness ?? { state: "checking", message: "Looking for Claude Code…" };
  const claudeOk = ready.state === "ready";
  const retry = h("button", { dataset: { fk: "setup-retry" }, onclick: async () => {
    retry.disabled = true; retry.textContent = "Checking…";
    const r = await call("components.recheck");
    retry.disabled = false; retry.textContent = "Retry";
    if (!r.ok) toast(r.error ?? "Could not check again.", "failure");
  } }, "Retry") as HTMLButtonElement;
  const stateLabel: Record<string, string> = { ready: "ready", missing: "not found", incompatible: "too old", unverified: "not verified", checking: "checking…", broken: "update did not finish", unsupported: "not supported yet" };
  const signInSteps = (a: any) => a.kind === "ApiKey"
    ? h("div", { class: "muted small" }, `Billed per use to the API key's organization. The key is checked the first time a session starts.`)
    : a.signIn === "signed-in"
      ? h("div", { class: "muted small" }, `Signed in${a.email ? " as " + a.email : ""} · usage counts against that ${a.kind === "ExistingLogin" ? "login's" : "subscription's"} plan.`)
      : a.kind === "ExistingLogin"
        ? h("div", { class: "warn-text small" }, "Check your regular Claude Code login. ", h("button", { class: "link", dataset: { fk: "setup-login-" + a.id }, onclick: () => openSignIn(a, toast) }, "Sign in…"))
        : h("div", { class: "warn-text small" }, "Not signed in yet. ", h("button", { class: "link", dataset: { fk: "setup-login-" + a.id }, onclick: () => openSignIn(a, toast) }, "Sign in…"), " Nothing is sent until you write the first instruction.");
  const codexAccounts = S.accounts.filter((a: any) => a.provider === "Codex");
  const codexReady = S.codex?.readiness ?? { state: "checking", message: "Looking for Codex…" };
  const codexOk = codexAccounts.length > 0 && codexReady.state === "ready";
  const canStart = hasAccounts && (claudeOk || codexOk);
  root.append(h("div", { class: "onboarding" },
    h("img", { src: "icon.png", alt: "", width: 64, height: 64 }),
    h("h1", null, "Agents To Tabs"),
    h("p", { class: "lead" }, "Run Claude Code sessions side by side."),
    h("ol", { class: "steps" },
      h("li", { class: claudeOk ? "done" : "" }, `Claude Code: ${stateLabel[ready.state] ?? ready.state}`,
        h("div", { class: claudeOk ? "muted small" : "warn-text small", role: "status" }, ready.message),
        !claudeOk && h("div", { class: "row" }, ready.state === "broken" ? h("button", { class: "primary", dataset: { fk: "onboard-repair" }, onclick: async (e: MouseEvent) => {
          const b = e.currentTarget as HTMLButtonElement; b.disabled = true; b.textContent = "Repairing…";
          const x = await call("components.repairClaude");
          b.disabled = false; b.textContent = "Repair Claude Code";
          toast(x.ok ? x.message ?? "Repaired" : x.error ?? "Not repaired", x.ok ? "success" : "failure");
        } }, "Repair Claude Code") : null, retry, h("button", { class: "link", dataset: { fk: "setup-install" }, onclick: () => openSettings(S, toast, "Components") }, "Install or choose Claude Code…"))),
      codexAccounts.length > 0 && h("li", { class: codexReady.state === "ready" ? "done" : "" }, `Codex: ${stateLabel[codexReady.state] ?? codexReady.state}`,
        h("div", { class: codexReady.state === "ready" ? "muted small" : "warn-text small", role: "status", dataset: { fk: "setup-codex" } }, codexReady.message)),
      h("li", { class: hasAccounts ? "done" : "" }, "Account ", h("button", { dataset: { fk: "setup-account" }, class: hasAccounts ? "" : "primary", onclick: () => openAddAccount(S, toast) }, hasAccounts ? "Add another" : "Add account"),
        ...S.accounts.map((a: any) => h("div", { class: "small" }, h("strong", null, a.alias), " · ", a.billing, signInSteps(a)))),
      h("li", null, "Open a project and write a message.")),
    h("div", { class: "note" },
      h("strong", null, "Project is the default permission mode. "),
      "Claude may edit inside the project folder and run ordinary commands. Actions the app recognizes as elevation, system changes or writes outside the project are denied. ",
      "Some commands may still change files elsewhere. Keep backups.",
      h("details", { open: expanded }, h("summary", null, "How Project works"), "Claude Code hooks enforce these rules. Windows does not isolate commands that the app cannot classify.")),
    h("p", { class: "muted small" }, "Notepad++ is optional. Drafts are saved on this PC and can be written offline; only sending needs Claude Code and a connection."),
    hasAccounts && h("button", { class: "primary", dataset: { fk: "setup-start" }, disabled: !canStart, title: canStart ? "" : "Claude Code must be ready first", onclick: async () => { const r = await call("onboarding.complete"); if (!r.ok) toast(r.error ?? "Could not finish setup. Try again.", "failure"); } }, "Start working"),
    hasAccounts && !canStart && h("p", { class: "muted small" }, codexAccounts.length ? "Start working unlocks when Claude Code or Codex is ready." : "Start working unlocks when Claude Code is ready.")));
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
