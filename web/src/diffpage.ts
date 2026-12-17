import { applyWindowTheme, call, send, on } from "./bridge";
import { h, clear, showToast, plural, changePreview, openMenu } from "./dom";
import { modal } from "./editor";

const params = new URLSearchParams(location.search);
let changeId = Number(params.get("change"));
const missionId = params.get("mission") ?? "";
const jumpLine = params.get("line") ? Number(params.get("line")) : null;
let fromLink = params.get("exact") !== "1";
const live = params.get("live") === "1";
const app = document.getElementById("app")!;
let root: HTMLElement = app;
let follow = true;
const liveList = h("ol", { class: "live-list", "aria-label": "Changes in this session, newest first" });
const liveCount = h("span", { class: "muted small" });
type LiveItem = { id: number; path: string; at: string; added: number; removed: number; kind: string };
const liveItems: LiveItem[] = [];
function liveRow(c: LiveItem, fresh: boolean) {
  const name = c.path.split(/[\\/]/).pop() ?? c.path;
  return h("li", { class: (c.id === changeId ? "on " : "") + (fresh ? "fresh" : ""), dataset: { id: String(c.id) } },
    h("button", { class: "live-item", title: c.path, onclick: () => { follow = false; syncFollow();
      if (app.classList.contains("show-list")) app.querySelector<HTMLButtonElement>(".live-toggle")?.click();
      changeId = c.id; fromLink = false; markLive(); void load(); } },
      h("span", { class: "live-name" }, name),
      h("span", { class: "live-meta" }, h("span", { class: "add" }, `+${c.added}`), " ", h("span", { class: "del" }, `−${c.removed}`), " · ", new Date(c.at).toLocaleTimeString()),
      h("span", { class: "live-path" }, c.path)));
}
function markLive() { liveList.querySelectorAll("li").forEach((li) => li.classList.toggle("on", (li as HTMLElement).dataset.id === String(changeId))); }
const followBox = h("input", { type: "checkbox", checked: true, onchange: (e: any) => { follow = e.target.checked; if (follow && liveItems[0]) { changeId = liveItems[0].id; markLive(); void load(); } } }) as HTMLInputElement;
function syncFollow() { followBox.checked = follow; }
function addLive(c: LiveItem, fresh: boolean) {
  if (liveItems.some((x) => x.id === c.id)) return;
  liveItems.unshift(c);
  liveList.prepend(liveRow(c, fresh));
  liveCount.textContent = `${liveItems.length} change${liveItems.length === 1 ? "" : "s"}`;
}
function historyError(message: string, retry: () => void) {
  return h("div", { class: "banner error", role: "alert" }, message, h("button", { onclick: retry }, "Retry"));
}
const liveError = h("div");
const liveStatus = h("div");
async function readLive() {
  clear(liveError);
  const r = await call<LiveItem[]>("sessionChanges", { missionId });
  if (!r.ok || !r.data) {
    liveError.append(historyError("Could not load session changes.", async () => { await readLive(); await load(); }));
    return;
  }
  const snapshot = new Map([...liveItems, ...r.data].map(c => [c.id, c]));
  liveItems.length = 0;
  clear(liveList);
  for (const c of [...snapshot.values()].sort((a, b) => a.id - b.id)) addLive(c, false);
  if (follow && liveItems[0]) changeId = liveItems[0].id;
  markLive();
}
async function startLive() {
  document.body.classList.add("live");
  root = h("div", { class: "live-main" });
  const toggle = h("button", { class: "live-toggle", "aria-expanded": "false", "aria-controls": "live-side", onclick: () => {
    toggle.setAttribute("aria-expanded", String(app.classList.toggle("show-list")));
  } }, "Live changes");
  app.append(toggle, h("aside", { class: "live-side", id: "live-side" },
    h("div", { class: "live-head" }, h("strong", null, "Live changes"), liveCount),
    h("label", { class: "live-follow", title: "Show each new change as soon as Claude makes it" }, followBox, " Follow new changes"),
    liveStatus, liveList), root);
  on("change", (m) => {
    const c = m.change;
    if (!c || c.missionId !== missionId || c.attribution !== "confirmed") return;
    addLive({ id: c.id, path: c.path, at: c.at, added: c.added, removed: c.removed, kind: c.kind }, true);
    if (follow) { changeId = c.id; fromLink = false; markLive(); void load(); }
  });
  await readLive();
}
let unified = true;
const picked = new Set<number>();

function toast(text: string, kind = "info") {
  const box = document.querySelector<HTMLElement>(".toasts");
  if (box) showToast(box, text, kind);
}

let generation = 0;
let selectedVersion = 0;
async function load() {
  const request = ++generation;
  const version = changeId;
  if (live && !changeId) {
    if (liveError.childElementCount) {
      clear(root).append(liveError);
      return;
    }
    clear(root).append(h("div", { class: "empty-work live-wait" }, h("h2", null, "Waiting for changes"), h("p", null, "When Claude edits a file in this session, the change appears here right away.")));
    return;
  }
  if (live) liveStatus.append(liveError);
  const r = await call<any>("diff", { changeId });
  if (request !== generation) return;
  const focused = document.activeElement;
  const focusKey = focused instanceof HTMLElement && root.contains(focused) ? focused.dataset.fk : undefined;
  clear(root);
  root.append(h("div", { class: "toasts", "aria-live": "polite" }));
  const d = r.data;
  if (!r.ok || !d || d.expired) {
    root.append(h("div", { class: "empty-work" }, h("h2", null, "Version unavailable"), h("p", null, d?.message ?? r.error ?? "This version expired or is unavailable.")));
    return;
  }
  const c = d.change;
  if (selectedVersion !== version) { picked.clear(); selectedVersion = version; }
  const go = (id: number | null | undefined) => { if (id == null) return; follow = false; syncFollow(); changeId = id; markLive(); fromLink = false; load(); };
  const timeline = h("details", { class: "timeline" }, h("summary", null, `File timeline · ${plural(d.total, "version")}`));
  const readTimeline = async () => {
    if (!timeline.open || timeline.querySelector("ol") || timeline.hasAttribute("aria-busy")) return;
    timeline.querySelector("[role=alert]")?.remove();
    timeline.setAttribute("aria-busy", "true");
    const response = await call<any[]>("fileVersions", { missionId, path: c.path });
    timeline.removeAttribute("aria-busy");
    if (!response.ok || !response.data) {
      timeline.append(historyError("Could not load the file timeline.", readTimeline));
      return;
    }
    const v = response.data;
    timeline.append(h("ol", { class: "small" }, ...v.map((x: any, i: number) => h("li", null,
      x.id === changeId ? h("strong", null, `${new Date(x.at).toLocaleString()} +${x.added} −${x.removed} (shown)`)
        : h("button", { class: "link", onclick: () => go(x.id) }, `${new Date(x.at).toLocaleString()} +${x.added} −${x.removed}${i === v.length - 1 ? " · latest" : ""}`)))));
  };
  timeline.addEventListener("toggle", readTimeline);
  const position = d.total > 0 && d.index >= 0 ? (d.index === d.total - 1 ? "latest version" : `version ${d.index + 1} of ${d.total}`) : "";
  document.title = `${c.path} · ${d.mission ? d.mission.title : ""} · ${d.account}`;
  const sessionList = h("select", {
    dataset: { fk: "versions" }, "aria-label": "All changes in this session",
    onchange: (e: any) => { if (e.target.value) go(Number(e.target.value)); },
  }, h("option", { value: "" }, "View all session changes…"));
  const listError = h("div");
  const readSession = async () => {
    clear(listError);
    sessionList.disabled = true;
    const x = await call<any[]>("sessionChanges", { missionId });
    if (!x.ok || !x.data) {
      listError.append(historyError("Could not load session changes.", readSession));
      return;
    }
    sessionList.disabled = false;
    for (const s of (x.data ?? []).slice().reverse()) sessionList.append(h("option", { value: s.id }, `${new Date(s.at).toLocaleTimeString()} ${s.path} +${s.added} −${s.removed}`));
  };
  void readSession();
  const head = h("header", { class: "top diffhead" },
    h("img", { src: "icon.png", class: "logo", alt: "" }),
    h("div", { class: "grow" },
      h("div", null, h("strong", null, c.path), c.oldPath && h("span", { class: "muted" }, ` (was ${c.oldPath})`)),
      h("div", { class: "muted small" },
        `${d.mission ? d.mission.title : "Unattributed"} · ${d.account} · ${new Date(c.at).toLocaleString()} · `,
        c.attribution === "confirmed" ? "confirmed edit" : c.attribution === "possible" ? "possibly this session" : c.attribution === "external" ? "changed outside the app" : "found by scan",
        position && ` · ${position}`, fromLink && " · opened from a terminal link without an exact version")),
    h("span", { class: "c-stat" }, h("span", { class: "add" }, `+${d.added}`), " ", h("span", { class: "del" }, `−${d.removed}`)),
    h("button", { dataset: { fk: "earlier" }, disabled: d.prev == null, onclick: () => go(d.prev), title: "Earlier version of this file" }, "◀ Earlier"),
    h("span", { class: "muted small" }, d.total > 0 && d.index >= 0 ? `${d.index + 1} / ${d.total}` : ""),
    h("button", { dataset: { fk: "later" }, disabled: d.next == null, onclick: () => go(d.next), title: "Later version of this file" }, "Later ▶"),
    sessionList,
    h("button", { dataset: { fk: "layout" }, onclick: () => { unified = !unified; load(); } }, unified ? "Side by side" : "Unified"),
    h("button", { onclick: async () => { const r = await call("markReviewed", { changeId: version }); toast(r.ok ? "Marked reviewed" : r.error ?? "Not marked", r.ok ? "success" : "failure"); } }, "Mark reviewed"),
    h("button", { class: "warn", onclick: () => restore(null) }, "Undo change…"),
    h("button", { class: "warn", title: "Put the whole file back exactly as it was before this change", onclick: () => restore(null, "whole") }, "Undo whole file…"));
  const actions = [...head.querySelectorAll<HTMLButtonElement>("button")].slice(-3);
  const more = h("button", { class: "diff-more", dataset: { fk: "more" }, onclick: () => openMenu(more, actions.map((button) => ({ label: button.textContent!, onClick: () => button.click() }))) }, "More ▾");
  actions.forEach((button) => button.classList.add("diff-secondary"));
  head.append(more);
  const linesBar = h("div", { class: "banner hint hidden" }, h("span", { class: "grow" }), h("button", { class: "warn", onclick: () => restore(null, "lines") }, "Undo selected lines…"),
    h("button", { class: "link", onclick: () => { picked.clear(); body.querySelectorAll<HTMLInputElement>("input.pick").forEach((x) => (x.checked = false)); syncPicked(); } }, "Clear"));
  const syncPicked = () => {
    linesBar.classList.toggle("hidden", picked.size === 0);
    linesBar.firstChild!.textContent = `${plural(picked.size, "line")} selected`;
  };
  root.append(head, h("div", { class: "row small" }, timeline, listError), linesBar);
  syncPicked();
  if (!unified && !d.truncated) root.append(h("button", { class: "link", onclick: () => { unified = true; void load(); } }, "Select lines in Unified view"));
  if (d.truncated) root.append(h("div", { class: "banner hint" }, d.reason ?? "Shown as a whole-block change."));
  if (d.missing) root.append(h("div", { class: "banner error" }, "Part of this version is no longer stored. Showing what remains."));
  const body = h("div", { class: "diff" + (unified ? "" : " split") });
  root.append(body);
  let hunk = -1;
  let inChange = false;
  let target: HTMLElement | null = null;
  const lines: any[] = [...d.lines];
  const pick = (idx: number, l: any) => d.truncated || l.op === "Equal" ? h("span", { class: "pick-slot" })
    : h("input", { type: "checkbox", class: "pick", checked: picked.has(idx), "aria-label": `Undo ${l.op === "Insert" ? "added line " + l.newNo : "removed line " + l.oldNo}: ${l.text}`, onchange: (e: any) => { if (e.target.checked) picked.add(idx); else picked.delete(idx); syncPicked(); } });
  if (unified) {
    for (const [idx, l] of lines.entries()) {
      const changed = l.op !== "Equal";
      if (changed && !inChange) {
        hunk++;
        const hi = hunk;
        body.append(h("div", { class: "hunk-bar" }, h("button", { class: "link", onclick: () => restore(hi) }, "Undo block…")));
      }
      inChange = changed;
      const row = h("div", { class: `dl ${l.op.toLowerCase()}` },
        pick(idx, l),
        h("span", { class: "ln" }, l.oldNo ?? ""), h("span", { class: "ln" }, l.newNo ?? ""),
        h("span", { class: "sig" }, l.op === "Insert" ? "+" : l.op === "Delete" ? "−" : " "),
        textWithEmphasis(l.text, l.em));
      if (jumpLine !== null && l.newNo === jumpLine) target = row;
      body.append(row);
    }
  } else {
    let i = 0;
    while (i < lines.length) {
      const l = lines[i];
      if (l.op === "Equal") { body.append(pair(l, l)); i++; continue; }
      hunk++;
      const hi = hunk;
      body.append(h("div", { class: "hunk-bar" }, h("button", { class: "link", onclick: () => restore(hi) }, "Undo block…")));
      const dels: any[] = [], ins: any[] = [];
      while (i < lines.length && lines[i].op !== "Equal") { (lines[i].op === "Delete" ? dels : ins).push(lines[i]); i++; }
      for (let k = 0; k < Math.max(dels.length, ins.length); k++) body.append(pair(dels[k], ins[k]));
    }
  }
  if (focusKey) {
    const targetButton = root.querySelector<HTMLElement>('[data-fk="' + CSS.escape(focusKey) + '"]');
    (targetButton?.matches(":disabled") ? sessionList : targetButton)?.focus({ preventScroll: true });
  }
  if (lines.length === 0) body.append(h("div", { class: "empty" }, c.kind === "delete" ? "File deleted." : "No textual difference."));
  (target ?? body.querySelector(".insert, .delete"))?.scrollIntoView({ block: "center" });
}

function pair(a: any, b: any) {
  return h("div", { class: "pair" },
    h("div", { class: `dl ${a ? (a.op === "Equal" ? "equal" : "delete") : "blank"}` }, h("span", { class: "ln" }, a?.oldNo ?? ""), textWithEmphasis(a?.text ?? "", a?.op === "Delete" ? a.em : null)),
    h("div", { class: `dl ${b ? (b.op === "Equal" ? "equal" : "insert") : "blank"}` }, h("span", { class: "ln" }, b?.newNo ?? ""), textWithEmphasis(b?.text ?? "", b?.op === "Insert" ? b.em : null)));
}

function textWithEmphasis(text: string, em: number[] | null) {
  if (!em) return h("span", { class: "code" }, text);
  return h("span", { class: "code" }, text.slice(0, em[0]), h("mark", null, text.slice(em[0], em[1])), text.slice(em[1]));
}

async function restore(hunk: number | null, mode: "change" | "whole" | "lines" = "change") {
  if (selectedVersion !== changeId) return;
  const reviewedId = changeId;
  if (live) { follow = false; syncFollow(); }
  const extra = mode === "whole" ? { whole: true } : mode === "lines" ? { lines: [...picked] } : {};
  const r = await call<any>("restorePreview", { changeId: reviewedId, hunk, ...extra });
  const p = r.data;
  if (!p) { toast(r.error ?? "The preview could not be prepared. Nothing was changed.", "failure"); return; }
  const title = mode === "whole" ? "Undo whole file" : mode === "lines" ? "Undo selected lines" : hunk === null ? "Undo change" : "Undo block";
  const preview = changePreview(p.lines ?? []);
  let applying = false;
  const dlg = modal(title, h("div", null,
    h("p", null, p.canApply ? (p.reason ?? `This changes ${p.path} as shown. Later edits by others are kept${p.conflicts ? `, except ${p.conflicts} ${p.conflicts === 1 ? "conflicting block" : "conflicting blocks"}` : ""}.`) + " A recovery copy of the current file is stored first, and this restore can itself be undone from the timeline." : p.reason),
    preview,
    h("div", { class: "actions" },
      h("button", { onclick: () => dlg.remove() }, "Cancel"),
      p.canApply && h("button", {
        class: "warn", onclick: async (event: MouseEvent) => {
          if (applying) return;
          applying = true;
          const button = event.currentTarget as HTMLButtonElement;
          button.textContent = "Restoring…";
          button.setAttribute("role", "status");
          for (const b of dlg.querySelectorAll("button")) b.disabled = true;
          const x = await call<any>("restoreApply", { changeId: reviewedId, hunk, currentHash: p.currentHash, ...extra });
          dlg.remove();
          if (x.ok) {
            const list = (await call<any[]>("sessionChanges", { missionId })).data ?? [];
            const newest = list.filter((c: any) => c.path === p.path).sort((a: any, b: any) => (a.at < b.at ? 1 : -1))[0];
            if (newest && newest.id !== changeId) changeId = newest.id;
            await load();
            toast(x.message ?? "Undone", "success");
          } else toast(x.error ?? "Not undone", "failure");
        },
      }, title))), { wide: true, busy: () => applying });
}

window.addEventListener("keydown", (e) => {
  if (live && (e.key === "F12" || (e.ctrlKey && e.shiftKey && e.key.toLowerCase() === "i"))) { e.preventDefault(); void call("closeWindow"); return; }
  if (e.key !== "Escape") return;
  const top = [...document.querySelectorAll<HTMLElement>(".modal-backdrop")].pop() as any;
  if (top) top.requestClose ? top.requestClose() : top.remove();
});

(async () => {
  const st = await call<any>("state");
  let state = st.data;
  applyWindowTheme(state);
  on("state", (m) => { state = m.data; applyWindowTheme(state); });
  matchMedia("(prefers-color-scheme: dark)").addEventListener("change", () => applyWindowTheme(state));
  if (live) await startLive();
  load();
})();
