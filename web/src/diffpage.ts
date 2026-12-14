// Separate file review window: one change, bound to its account and session. Never executes or sends anything.
import { call, send } from "./bridge";
import { h, clear } from "./dom";
import { modal } from "./editor";

const params = new URLSearchParams(location.search);
let changeId = Number(params.get("change"));
const missionId = params.get("mission") ?? "";
const jumpLine = params.get("line") ? Number(params.get("line")) : null;
const exact = params.get("exact") === "1";
const root = document.getElementById("app")!;
let unified = true;

function toast(text: string, kind = "info") {
  const t = h("div", { class: `toast ${kind}` }, text);
  document.querySelector(".toasts")?.appendChild(t);
  setTimeout(() => t.remove(), 6000);
}

async function load() {
  const r = await call<any>("diff", { changeId });
  clear(root);
  root.append(h("div", { class: "toasts" }));
  const d = r.data;
  if (!r.ok || !d || d.expired) {
    root.append(h("div", { class: "empty-work" }, h("h2", null, "Version unavailable"), h("p", null, d?.message ?? r.error ?? "This version expired or is unavailable.")));
    return;
  }
  const c = d.change;
  document.title = `${c.path} · ${d.mission ? `Tab ${d.mission.tabNumber}` : ""} · ${d.account}`;
  const sessionList = h("select", {
    "aria-label": "Files changed in this session",
    onchange: (e: any) => { if (e.target.value) { changeId = Number(e.target.value); load(); } },
  }, h("option", { value: "" }, "Other files in this session…"));
  call<any[]>("sessionChanges", { missionId }).then((x) => {
    for (const s of (x.data ?? []).slice().reverse()) sessionList.append(h("option", { value: s.id }, `${new Date(s.at).toLocaleTimeString()} ${s.path} +${s.added} −${s.removed}`));
  });
  const head = h("header", { class: "top diffhead" },
    h("img", { src: "icon.png", class: "logo", alt: "" }),
    h("div", { class: "grow" },
      h("div", null, h("strong", null, c.path), c.oldPath && h("span", { class: "muted" }, ` (was ${c.oldPath})`)),
      h("div", { class: "muted small" },
        `${d.mission ? `Tab ${d.mission.tabNumber} · ${d.mission.title}` : "Unattributed"} · ${d.account} · ${new Date(c.at).toLocaleString()} · `,
        c.attribution === "confirmed" ? "confirmed edit" : c.attribution === "possible" ? "possibly this session" : "found by scan",
        !exact && " · latest version (no exact line position)")),
    h("span", { class: "c-stat" }, h("span", { class: "add" }, `+${d.added}`), " ", h("span", { class: "del" }, `−${d.removed}`)),
    h("button", { disabled: d.prev === null, onclick: () => { changeId = d.prev; load(); }, title: "Earlier version of this file" }, "◀ Earlier"),
    h("span", { class: "muted small" }, d.total > 0 ? `${d.index + 1} / ${d.total}` : ""),
    h("button", { disabled: d.next === null, onclick: () => { changeId = d.next; load(); }, title: "Later version of this file" }, "Later ▶"),
    sessionList,
    h("button", { onclick: () => { unified = !unified; load(); } }, unified ? "Side by side" : "Unified"),
    h("button", { onclick: async () => { await call("markReviewed", { changeId }); toast("Marked reviewed", "success"); } }, "Mark reviewed"),
    h("button", { class: "warn", onclick: () => restore(null) }, "Undo change…"));
  root.append(head);
  if (d.truncated) root.append(h("div", { class: "banner hint" }, d.reason ?? "Shown as a whole-block change."));
  if (d.missing) root.append(h("div", { class: "banner error" }, "Part of this version is no longer stored. Showing what remains."));
  const body = h("div", { class: "diff" + (unified ? "" : " split") });
  root.append(body);
  let hunk = -1;
  let inChange = false;
  let target: HTMLElement | null = null;
  const lines: any[] = [...d.lines];
  if (unified) {
    for (const l of lines) {
      const changed = l.op !== "Equal";
      if (changed && !inChange) {
        hunk++;
        const hi = hunk;
        body.append(h("div", { class: "hunk-bar" }, h("button", { class: "link", onclick: () => restore(hi) }, "Undo block…")));
      }
      inChange = changed;
      const row = h("div", { class: `dl ${l.op.toLowerCase()}` },
        h("span", { class: "ln" }, l.oldNo ?? ""), h("span", { class: "ln" }, l.newNo ?? ""),
        h("span", { class: "sig" }, l.op === "Insert" ? "+" : l.op === "Delete" ? "−" : " "),
        textWithEmphasis(l.text, l.em));
      if (jumpLine !== null && l.newNo === jumpLine) target = row;
      body.append(row);
    }
  } else {
    // Side by side: pair deletes with following inserts.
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

async function restore(hunk: number | null) {
  const r = await call<any>("restorePreview", { changeId, hunk });
  const p = r.data;
  if (!p) return;
  const preview = h("div", { class: "diff small-diff" }, ...(p.lines ?? []).filter((l: any) => l.op !== "Equal").slice(0, 400).map((l: any) =>
    h("div", { class: `dl ${l.op.toLowerCase()}` }, h("span", { class: "sig" }, l.op === "Insert" ? "+" : "−"), h("span", { class: "code" }, l.text))));
  const dlg = modal(hunk === null ? "Undo change" : "Undo block", h("div", null,
    h("p", null, p.canApply ? `This changes ${p.path} as shown. Later edits by others are kept${p.conflicts ? `, except ${p.conflicts} conflicting block(s)` : ""}. A recovery copy of the current file is stored first.` : p.reason),
    preview,
    h("div", { class: "actions" },
      h("button", { onclick: () => dlg.remove() }, "Cancel"),
      p.canApply && h("button", {
        class: "warn", onclick: async () => {
          const x = await call<any>("restoreApply", { changeId, hunk, currentHash: p.currentHash });
          dlg.remove();
          if (x.ok) {
            // Show the file as it is now: jump to its newest recorded change (the restore just made), else reload.
            const list = (await call<any[]>("sessionChanges", { missionId })).data ?? [];
            const newest = list.filter((c: any) => c.path === p.path).sort((a: any, b: any) => (a.at < b.at ? 1 : -1))[0];
            if (newest && newest.id !== changeId) changeId = newest.id;
            await load();
            toast(x.message ?? "Undone", "success");
          } else toast(x.error ?? "Not undone", "failure");
        },
      }, hunk === null ? "Undo change" : "Undo block"))), { wide: true });
}

window.addEventListener("keydown", (e) => {
  if (e.key !== "Escape") return;
  const top = [...document.querySelectorAll<HTMLElement>(".modal-backdrop")].pop() as any;
  if (top) top.requestClose ? top.requestClose() : top.remove();
});

(async () => {
  const st = await call<any>("state");
  const theme = st.data?.settings?.theme ?? "system";
  document.documentElement.dataset.theme = theme === "contrast" ? "contrast" : theme === "light" || (theme === "system" && !matchMedia("(prefers-color-scheme: dark)").matches) ? "light" : "dark";
  send("theme", { theme: document.documentElement.dataset.theme });
  load();
})();
