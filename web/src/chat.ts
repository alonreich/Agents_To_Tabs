import { call } from "./bridge";
import { clear, h, uid } from "./dom";
import { copyButton, codeCopyButton } from "./copy";
import { modal } from "./editor";

let chatToast: (text: string, kind?: string) => void = () => {};
export function setChatToast(fn: (text: string, kind?: string) => void) { chatToast = fn; }

const dec = new TextDecoder();
export function lineDelta(before: string, after: string): [number, number] {
  const o = before === "" ? [] : before.split("\n"), n = after === "" ? [] : after.split("\n");
  let p = 0;
  while (p < o.length && p < n.length && o[p] === n[p]) p++;
  let q = 0;
  while (q < o.length - p && q < n.length - p && o[o.length - 1 - q] === n[n.length - 1 - q]) q++;
  return [n.length - p - q, o.length - p - q];
}

function editStat(tool: string, input: Json): HTMLElement | null {
  let add = 0, del = 0;
  if (tool === "Write" && typeof input?.content === "string") add = input.content.replace(/\n$/, "").split("\n").length;
  else if (tool === "Edit" && typeof input?.old_string === "string") [add, del] = lineDelta(input.old_string, str(input.new_string));
  else if (tool === "MultiEdit" && Array.isArray(input?.edits)) for (const e of input.edits) { const [a, d] = lineDelta(str(e.old_string), str(e.new_string)); add += a; del += d; }
  else return null;
  return h("span", { class: "tool-stat", "aria-label": `${add} lines added, ${del} removed` }, h("span", { class: "add" }, `+${add}`), " ", h("span", { class: "del" }, `−${del}`));
}

const b64 = (s: string) => Uint8Array.from(atob(s), (c) => c.charCodeAt(0));
const PATH_RE = /^(?:[A-Za-z]:[\\/]|\.{0,2}[\\/])?(?:[\w.@-]+[\\/])*[\w.@-]+\.[A-Za-z0-9]{1,8}(?::\d+){0,2}$/;
const MAX_RESULT = 4000;

type Json = any;

export interface SlashCommand { name: string; description?: string; argumentHint?: string }

function str(v: unknown): string { return typeof v === "string" ? v : ""; }

function short(s: string, n: number) { return s.length > n ? s.slice(0, n) + "…" : s; }

function baseName(p: string) { const parts = p.split(/[\\/]/); return parts[parts.length - 1] || p; }

export function toolSummary(tool: string, input: Json): string {
  const i = input && typeof input === "object" ? input : {};
  switch (tool) {
    case "Bash": case "PowerShell": return str(i.description) || str(i.command);
    case "Read": case "Write": case "Edit": case "MultiEdit": return str(i.file_path);
    case "NotebookEdit": return str(i.notebook_path);
    case "Glob": case "Grep": return str(i.pattern) + (i.path ? "  in " + str(i.path) : "");
    case "WebFetch": return str(i.url);
    case "WebSearch": return str(i.query);
    case "Task": case "Agent": return str(i.description) || str(i.prompt);
    case "TodoWrite": return Array.isArray(i.todos) ? `${i.todos.length} items` : "";
    default:
      for (const v of Object.values(i)) if (typeof v === "string" && v.trim()) return v;
      return "";
  }
}

export function toolVerb(tool: string): string {
  return ({ Bash: "Ran", PowerShell: "Ran", Read: "Read", Write: "Wrote", Edit: "Edited", MultiEdit: "Edited", NotebookEdit: "Edited",
    Glob: "Searched files", Grep: "Searched", WebFetch: "Fetched", WebSearch: "Searched the web", Task: "Agent", Agent: "Agent",
    TodoWrite: "Updated plan" } as Record<string, string>)[tool] ?? tool;
}

export function askVerb(tool: string): string {
  return ({ Bash: "run a command", PowerShell: "run a command", Read: "read a file", Write: "write a file", Edit: "edit a file", MultiEdit: "edit a file",
    NotebookEdit: "edit a notebook", Glob: "search for files", Grep: "search in files", WebFetch: "open a web page", WebSearch: "search the web",
    Task: "start a helper agent", Agent: "start a helper agent" } as Record<string, string>)[tool] ?? "use " + tool;
}

export function renderMarkdown(src: string, onPath?: (p: string) => void): HTMLElement {
  const root = h("div", { class: "md" });
  const lines = src.replace(/\r/g, "").split("\n");
  let i = 0;
  let para: string[] = [];
  const flush = () => { if (para.length) { root.append(h("p", null, inline(para.join("\n"), onPath))); para = []; } };
  while (i < lines.length) {
    const line = lines[i];
    const fence = /^\s*(```+|~~~+)\s*([\w+-]*)/.exec(line);
    if (fence) {
      flush();
      const code: string[] = [];
      i++;
      while (i < lines.length && !lines[i].trimStart().startsWith(fence[1])) code.push(lines[i++]);
      i++;
      const text = code.join("\n");
      root.append(h("div", { class: "code clip", role: "group", "aria-label": fence[2] ? `Code, ${fence[2]}` : "Code" },
        fence[2] && h("span", { class: "code-lang", "aria-hidden": "true" }, fence[2]),
        h("pre", { tabindex: 0 }, h("code", null, text)),
        codeCopyButton(() => text, (t, k) => chatToast(t, k))));
      continue;
    }
    if (!line.trim()) { flush(); i++; continue; }
    const head = /^(#{1,6})\s+(.*)$/.exec(line);
    if (head) { flush(); root.append(h(`h${Math.min(6, head[1].length + 2)}` as "h3", null, inline(head[2], onPath))); i++; continue; }
    if (/^\s*(?:(?:-\s*){3,}|(?:\*\s*){3,}|(?:_\s*){3,})$/.test(line)) { flush(); root.append(h("hr")); i++; continue; }
    if (/^\s*>/.test(line)) {
      flush();
      const q: string[] = [];
      while (i < lines.length && /^\s*>/.test(lines[i])) q.push(lines[i++].replace(/^\s*>\s?/, ""));
      root.append(h("blockquote", null, renderMarkdown(q.join("\n"), onPath)));
      continue;
    }
    if (/^\s*\|.*\|\s*$/.test(line)) {
      flush();
      const rows: string[][] = [];
      while (i < lines.length && /^\s*\|.*\|\s*$/.test(lines[i])) {
        const cells = lines[i++].trim().replace(/^\||\|$/g, "").split("|").map((c) => c.trim());
        if (!cells.every((c) => /^:?-{2,}:?$/.test(c))) rows.push(cells);
      }
      const [first, ...rest] = rows;
      root.append(h("div", { class: "table-wrap" }, h("table", null,
        first && h("thead", null, h("tr", null, first.map((c) => h("th", null, inline(c, onPath))))),
        h("tbody", null, rest.map((r) => h("tr", null, r.map((c) => h("td", null, inline(c, onPath)))))))));
      continue;
    }
    const item = /^(\s*)([-*+]|\d+[.)])\s+(.*)$/.exec(line);
    if (item) {
      flush();
      const ordered = /\d/.test(item[2]);
      const list = h(ordered ? "ol" : "ul");
      while (i < lines.length) {
        const m = /^(\s*)([-*+]|\d+[.)])\s+(.*)$/.exec(lines[i]);
        if (!m) {
          if (lines[i].trim() && /^\s{2,}/.test(lines[i]) && list.lastElementChild) { list.lastElementChild.append(" ", ...inline(lines[i].trim(), onPath)); i++; continue; }
          break;
        }
        const task = /^\[([ xX])\]\s+(.*)$/.exec(m[3]);
        const li = h("li", { class: m[1].length >= 2 ? "nested" : undefined },
          task ? [h("span", { class: "task " + (task[1] === " " ? "" : "done"), "aria-hidden": "true" }, task[1] === " " ? "○" : "✓"), " ", inline(task[2], onPath)] : inline(m[3], onPath));
        list.append(li);
        i++;
      }
      root.append(list);
      continue;
    }
    para.push(line);
    i++;
  }
  flush();
  return root;
}

function inline(text: string, onPath?: (p: string) => void): Node[] {
  const out: Node[] = [];
  const re = /(`+)([^`]+?)\1|\*\*([^*]+)\*\*|__([^_]+)__|(?<![\w*])\*([^*\n]+)\*(?!\w)|(?<![\w_])_([^_\n]+)_(?!\w)|\[([^\]]+)\]\((https?:\/\/[^\s)]+)\)|(https?:\/\/[^\s<>()]+[^\s<>().,;:!?'"])/g;
  let last = 0;
  for (const m of text.matchAll(re)) {
    const at = m.index ?? 0;
    if (at > last) out.push(...textWithBreaks(text.slice(last, at)));
    if (m[2] !== undefined) {
      const code = m[2];
      if (onPath && PATH_RE.test(code.trim()) && !/^\d+(\.\d+)+$/.test(code.trim()))
        out.push(h("button", { class: "path-link", type: "button", title: "Open file", onclick: () => onPath(code.trim()) }, h("code", null, code)));
      else out.push(h("code", null, code));
    }
    else if (m[3] !== undefined || m[4] !== undefined) out.push(h("strong", null, ...inline(m[3] ?? m[4], onPath)));
    else if (m[5] !== undefined || m[6] !== undefined) out.push(h("em", null, ...inline(m[5] ?? m[6], onPath)));
    else if (m[7] !== undefined) out.push(link(m[7], m[8]));
    else if (m[9] !== undefined) out.push(link(m[9], m[9]));
    last = at + m[0].length;
  }
  if (last < text.length) out.push(...textWithBreaks(text.slice(last)));
  return out;
}

function textWithBreaks(s: string): Node[] {
  const parts = s.split("\n");
  const out: Node[] = [];
  parts.forEach((p, i) => { if (i) out.push(h("br")); if (p) out.push(document.createTextNode(p)); });
  return out;
}

function link(label: string, url: string) {
  return h("a", { href: "#", title: url, onclick: (e: Event) => { e.preventDefault(); void call("openExternal", { url }); } }, label);
}

function resultText(content: Json): string {
  if (typeof content === "string") return content;
  if (Array.isArray(content)) return content.map((b) => (b?.type === "text" ? str(b.text) : b?.type === "image" ? "[image]" : "")).filter(Boolean).join("\n");
  return content == null ? "" : JSON.stringify(content, null, 2);
}

function userText(content: Json): string | null {
  if (typeof content === "string") return content;
  if (!Array.isArray(content)) return null;
  if (content.some((b) => b?.type === "tool_result")) return null;
  const t = content.filter((b) => b?.type === "text").map((b) => str(b.text)).join("\n");
  return t || (content.some((b) => b?.type === "image") ? "[image]" : null);
}

function cleanUserText(t: string): string | null {
  const cmd = /<command-name>([^<]*)<\/command-name>/.exec(t);
  if (cmd) {
    const args = /<command-args>([\s\S]*?)<\/command-args>/.exec(t)?.[1]?.trim();
    return cmd[1].trim() + (args ? " " + args : "");
  }
  if (/^<(local-command-stdout|local-command-stderr|system-reminder|command-message)>/.test(t.trim())) return null;
  return t;
}

const IMAGE_TYPES = ["image/png", "image/jpeg", "image/gif", "image/webp"];
const TOOLS_OPEN_KEY = "att.toolsOpen";

export function shotCaption(tool: string, input: Json): string {
  const file = str(input?.file_path) || str(input?.path) || str(input?.filename) || str(input?.name);
  if (tool === "Read") return `Read · ${baseName(file) || "image"}`;
  const short = tool.replace(/^mcp__[^_]+(?:_[^_]+)*?__/, "");
  if (/screen|snap|capture|computer/i.test(tool)) return `Snapshot · ${file ? baseName(file) : short.replace(/_/g, " ")}`;
  return `${toolVerb(tool)} · ${file ? baseName(file) : "image"}`;
}

function shotImages(content: Json): { src: string }[] {
  if (!Array.isArray(content)) return [];
  return content.filter((b: Json) => b?.type === "image" && b.source?.type === "base64" && IMAGE_TYPES.includes(str(b.source.media_type)) && typeof b.source.data === "string" && /^[A-Za-z0-9+/=]+$/.test(b.source.data.slice(0, 200)))
    .map((b: Json) => ({ src: `data:${b.source.media_type};base64,${b.source.data}` }));
}
function imageChip(b: Json): HTMLElement {
  const src = b?.source;
  const type = IMAGE_TYPES.includes(str(src?.media_type)) ? str(src.media_type) : "";
  if (src?.type === "base64" && type && typeof src.data === "string" && /^[A-Za-z0-9+/=]+$/.test(src.data.slice(0, 200)))
    return h("img", { class: "msg-image", src: `data:${type};base64,${src.data}`, alt: "Attached image" });
  const kb = Number(src?.bytes) > 0 ? ` · ${Math.max(1, Math.round(Number(src.bytes) / 1024))} KB` : "";
  return h("span", { class: "msg-image-chip" }, "🖼 Image" + kb);
}

export class ChatView {
  readonly el: HTMLDivElement;
  private list: HTMLDivElement;
  private status: HTMLDivElement;
  private empty: HTMLDivElement;
  private runId: string | null = null;
  private seq = 0;
  private carry = "";
  private attaching = false;
  private pending: { first: number; last: number; lens: number[]; data: string }[] = [];
  private resyncing = false;
  private evictedShown = false;
  private historyLoaded = false;
  private stick = true;
  private toolsOpen = localStorage.getItem(TOOLS_OPEN_KEY) !== "0";
  private toolsToggle: HTMLButtonElement;
  private seenUuids = new Set<string>();
  private seenBlocks = new Set<string>();
  private groups = new Map<string, HTMLElement>();
  private live = new Map<string, { el: HTMLElement; text: string; thinking: string; timer: number | null }>();
  private tools = new Map<string, HTMLElement>();
  private asks = new Map<string, HTMLElement>();
  private askId: string | null = null;
  private working = false;
  private diagnostics: HTMLDetailsElement | null = null;
  viewId: string;
  missionId: string;
  leaseGen = 0;
  isController = true;
  commands: SlashCommand[] = [];
  models: { value: string; displayName?: string; description?: string }[] = [];
  onFileLink?: (text: string) => void;
  onAccounts?: () => void;
  onSuggestion?: (text: string | null) => void;
  allowSessionRule: () => boolean = () => true;
  agentName: () => string = () => "Claude";
  private get agent() { return this.agentName() || "Claude"; }
  private get product() { return this.agent === "Claude" ? "Claude Code" : this.agent; }
  onReply?: (text: string) => void;
  private lastReply = "";

  constructor(viewId: string, missionId: string) {
    this.viewId = viewId;
    this.missionId = missionId;
    this.list = h("div", { class: "chat-list", role: "log", "aria-label": "Conversation", "aria-live": "off" });
    this.empty = h("div", { class: "chat-empty" }, h("div", { class: "chat-empty-title" }, "Start the conversation"), h("div", null, "Type a message below. The agent works in this project and asks here before anything that needs your approval."));
    this.status = h("div", { class: "chat-status", hidden: true });
    const scroller = h("div", { class: "chat-scroll", tabindex: "0" }, h("div", { class: "chat-inner" }, this.empty, this.list, this.status));
    this.toolsToggle = h("button", { type: "button", class: "chat-tools-toggle", onclick: () => this.setToolsOpen(!this.toolsOpen) }) as HTMLButtonElement;
    const jump = () => { this.stick = true; this.el.classList.remove("away"); scroller.scrollTo({ top: scroller.scrollHeight }); };
    const arrows = h("div", { class: "chat-jump" },
      h("button", { type: "button", class: "jump-btn", title: "Jump to the latest (Ctrl+End)", "aria-label": "Jump to the latest", onclick: jump }, "↓"));
    scroller.addEventListener("scroll", () => {
      this.stick = scroller.scrollHeight - scroller.scrollTop - scroller.clientHeight < 60;
      this.el.classList.toggle("away", !this.stick);
    });
    scroller.addEventListener("keydown", (e) => { if (e.ctrlKey && e.key === "End") { e.preventDefault(); jump(); } });
    this.el = h("div", { class: "chat" }, scroller, this.toolsToggle, arrows);
    this.syncToolsToggle();
  }

  latestReply(): string {
    const all = this.list.querySelectorAll<HTMLElement>(".msg.assistant:not(.sub)");
    const text = (all[all.length - 1]?.textContent ?? "").replace(/\s+/g, " ").trim();
    return text.length > 280 ? "…" + text.slice(-279) : text;
  }

  userPrompts(): string[] {
    return [...this.list.querySelectorAll<HTMLElement>(".msg.user .bubble")].map((b) => (b as any).rawText).filter((x): x is string => typeof x === "string" && !!x.trim());
  }

  private get scroller() { return this.el.firstElementChild as HTMLElement; }

  mount(parent: HTMLElement) {
    if (this.el.parentElement !== parent) parent.appendChild(this.el);
    if (!this.historyLoaded) { this.historyLoaded = true; void this.loadHistory(); }
    this.scrollEnd();
  }

  focus() { this.scroller.focus(); }

  focusAsk(): boolean {
    const btn = [...this.list.querySelectorAll<HTMLButtonElement>('.ask[data-state="open"] [data-fk="ask-allow"]')].filter((b) => !b.disabled).pop();
    if (!btn) return false;
    btn.scrollIntoView({ block: "center" });
    btn.focus();
    return true;
  }

  private async loadHistory() {
    const r = await call<string[]>("history", { missionId: this.missionId });
    if (!r.ok || !Array.isArray(r.data) || r.data.length === 0) return;
    const marker = this.list.firstChild;
    const frag = h("div", { class: "chat-history" });
    const saved = this.list;
    this.list = frag;
    for (const line of r.data) this.line(line, true);
    this.list = saved;
    if (frag.childNodes.length) {
      this.list.insertBefore(h("div", { class: "chat-divider" }, "Earlier in this conversation"), marker);
      while (frag.firstChild) this.list.insertBefore(frag.firstChild, marker);
      if (marker) this.list.insertBefore(h("div", { class: "chat-divider" }, "Now"), marker);
    }
    this.refresh();
    this.scrollEnd(true);
  }

  async bind(runId: string | null) {
    if (runId === this.runId) return;
    const had = this.runId;
    this.runId = runId;
    this.seq = 0;
    this.carry = "";
    this.pending = [];
    this.evictedShown = false;
    if (!runId) { this.attaching = false; this.setWorking(false); return; }
    if (had) this.add(h("div", { class: "chat-divider" }, `${this.product} restarted`));
    this.attaching = true;
    const r = await call<any>("snapshot", { runId });
    if (this.runId !== runId) return;
    if (r.ok && r.data) {
      if (r.data.truncated) this.add(h("div", { class: "chat-divider" }, "Older messages of this run are no longer kept here"));
      this.feed(r.data.data);
      this.seq = r.data.seq;
    }
    this.attaching = false;
    const queued = this.pending;
    this.pending = [];
    for (const b of queued) this.apply(runId, b.first, b.last, b.lens, b.data);
    this.scrollEnd(true);
  }

  output(runId: string, first: number, last: number, lens: number[] | undefined, data: string) {
    if (runId !== this.runId) return;
    const sizes = lens && lens.length === last - first + 1 ? lens : [b64(data).length];
    const start = lens && lens.length === last - first + 1 ? first : last;
    if (this.attaching) { this.pending.push({ first: start, last, lens: sizes, data }); return; }
    this.apply(runId, start, last, sizes, data);
  }

  private apply(runId: string, first: number, last: number, lens: number[], data: string, acceptGap = false) {
    if (last <= this.seq) return;
    if (this.resyncing || (first > this.seq + 1 && !acceptGap)) { this.pending.push({ first, last, lens, data }); void this.resync(runId); return; }
    const bytes = b64(data);
    let offset = 0;
    for (let s = first, i = 0; s <= this.seq && i < lens.length; s++, i++) offset += lens[i];
    this.feedBytes(offset > 0 ? bytes.subarray(offset) : bytes);
    this.seq = last;
  }

  private async resync(runId: string) {
    if (this.resyncing) return;
    this.resyncing = true;
    try {
      const r = await call<any>("since", { runId, seq: this.seq });
      if (this.runId !== runId || !r.ok || !r.data) return;
      if (r.data.evicted && !this.evictedShown) { this.evictedShown = true; this.add(h("div", { class: "chat-divider evicted" }, "Some messages were not kept")); }
      for (const c of r.data.chunks ?? []) {
        if (c.seq <= this.seq && !r.data.evicted) continue;
        this.feed(c.data);
        this.seq = Math.max(this.seq, c.seq);
      }
    } finally {
      this.resyncing = false;
      if (this.runId === runId) {
        const queued = this.pending.filter((b) => b.last > this.seq).sort((x, y) => x.first - y.first);
        this.pending = [];
        for (const b of queued) this.apply(runId, b.first, b.last, b.lens, b.data, true);
      }
    }
  }

  private feed(data: string) { this.feedBytes(b64(data)); }

  private feedBytes(bytes: Uint8Array) {
    const text = this.carry + dec.decode(bytes, { stream: true });
    const parts = text.split("\n");
    this.carry = parts.pop() ?? "";
    for (const p of parts) if (p.trim()) this.line(p, false);
    this.refresh();
    this.scrollEnd();
  }

  exited(runId: string, code: number | null) {
    if (runId !== this.runId) return;
    this.setWorking(false);
    for (const [, l] of this.live) l.el.remove();
    this.live.clear();
    this.add(h("div", { class: "chat-divider" + (code ? " bad" : "") }, code ? `${this.product} stopped (exit ${code})` : `${this.product} stopped`));
    this.refresh();
  }

  setAsk(requestId: string | null) {
    if (requestId === this.askId) return;
    this.askId = requestId;
    for (const [id, card] of this.asks) this.updateAskCard(id, card);
  }

  applyTheme() {}

  dispose() { this.el.remove(); }

  private refresh() {
    this.empty.hidden = this.list.childElementCount > 0 || this.working;
    this.toolsToggle.hidden = !this.list.querySelector("details.tool");
  }

  private syncToolsToggle() {
    this.toolsToggle.textContent = this.toolsOpen ? "▾ Collapse all" : "▸ Expand all";
    this.toolsToggle.setAttribute("aria-label", this.toolsOpen ? "Collapse all tool details" : "Expand all tool details");
  }

  setToolsOpen(open: boolean) {
    this.toolsOpen = open;
    try { localStorage.setItem(TOOLS_OPEN_KEY, open ? "1" : "0"); } catch { }
    for (const d of this.list.querySelectorAll<HTMLDetailsElement>("details.tool")) d.open = open;
    this.syncToolsToggle();
    this.scrollEnd();
  }

  private scrollEnd(force = false) {
    if (!force && !this.stick) return;
    this.stick = true;
    this.el.classList.remove("away");
    requestAnimationFrame(() => { const s = this.scroller; s.scrollTop = s.scrollHeight; });
  }

  private add(node: HTMLElement) { this.list.append(node); return node; }

  private setWorking(on: boolean, label = `${this.agent} is working`) {
    this.working = on;
    this.status.hidden = !on;
    if (on) clear(this.status).append(h("span", { class: "dots", "aria-hidden": "true" }, h("i"), h("i"), h("i")), " ", label);
  }

  private line(raw: string, history: boolean) {
    let m: Json;
    try { m = JSON.parse(raw); } catch { return; }
    if (!m || typeof m !== "object") return;
    if (m.uuid && m.type !== "stream_event") {
      if (this.seenUuids.has(m.uuid)) return;
      this.seenUuids.add(m.uuid);
    }
    switch (m.type) {
      case "app_init":
        if (Array.isArray(m.data?.commands)) this.commands = m.data.commands.filter((c: Json) => c && typeof c.name === "string");
        if (Array.isArray(m.data?.models)) this.models = m.data.models.filter((x: Json) => x && typeof x.value === "string");
        return;
      case "app_note":
        this.note(str(m.kind), str(m.text));
        return;
      case "app_answer": {
        const card = this.asks.get(str(m.request_id));
        if (card) { card.dataset.state = m.allowed ? "allowed" : "denied"; this.updateAskCard(str(m.request_id), card); }
        if (!history) this.setWorking(true);
        return;
      }
      case "control_request":
        if (m.request?.subtype === "can_use_tool") this.askCard(str(m.request_id), m.request);
        return;
      case "control_cancel_request": {
        const card = this.asks.get(str(m.request_id));
        if (card) { card.dataset.state = "withdrawn"; this.updateAskCard(str(m.request_id), card); }
        return;
      }
      case "stream_event":
        if (!history) this.streamEvent(m);
        return;
      case "assistant":
        this.assistant(m, history);
        return;
      case "user":
        this.user(m, history);
        return;
      case "result":
        this.result(m, history);
        return;
      case "system":
        this.system(m, history);
        return;
      case "auth_status": {
        const out = Array.isArray(m.output) ? m.output.join("\n") : "";
        if (out || m.error) this.add(h("div", { class: "chat-system" + (m.error ? " bad" : "") }, renderMarkdown(m.error ? str(m.error) : out)));
        return;
      }
      case "prompt_suggestion": {
        const text = str(m.suggestion ?? m.prompt ?? m.text).trim();
        this.onSuggestion?.(text || null);
        return;
      }
      case "rate_limit_event":
        if (m.rate_limit_info?.status === "rejected") this.add(h("div", { class: "chat-system bad" }, "Usage limit reached. Work resumes when the limit resets."));
        return;
    }
  }

  private group(msgId: string, parent: string | null): HTMLElement {
    let g = this.groups.get(msgId);
    if (!g) {
      g = h("div", { class: "msg assistant" + (parent ? " sub" : "") });
      this.groups.set(msgId, g);
      this.add(g);
    }
    return g;
  }

  private streamEvent(m: Json) {
    const ev = m.event;
    if (!ev) return;
    if (ev.type === "message_start" && ev.message?.id) {
      this.setWorking(true);
      this.onSuggestion?.(null);
      const g = this.group(ev.message.id, m.parent_tool_use_id ?? null);
      if (!this.live.has(ev.message.id)) {
        const el = h("div", { class: "live" });
        g.append(el);
        this.live.set(ev.message.id, { el, text: "", thinking: "", timer: null });
      }
      return;
    }
    if (ev.type !== "content_block_delta") return;
    const id = [...this.live.keys()].pop();
    if (!id) return;
    const l = this.live.get(id)!;
    if (ev.delta?.type === "text_delta") l.text += str(ev.delta.text);
    else if (ev.delta?.type === "thinking_delta") l.thinking += str(ev.delta.thinking);
    else return;
    if (l.timer !== null) return;
    l.timer = window.setTimeout(() => {
      l.timer = null;
      clear(l.el);
      if (l.text) l.el.append(renderMarkdown(l.text, this.onFileLink));
      else if (l.thinking) l.el.append(h("div", { class: "thinking-live" }, "Thinking…"));
      this.scrollEnd();
    }, 60);
  }

  private assistant(m: Json, history: boolean) {
    const msg = m.message;
    if (!msg || !Array.isArray(msg.content)) return;
    const id = str(msg.id) || str(m.uuid) || uid();
    const parent = m.parent_tool_use_id ?? null;
    const g = this.group(id, parent);
    const live = this.live.get(id);
    if (live) { if (live.timer !== null) clearTimeout(live.timer); live.el.remove(); this.live.delete(id); }
    for (const b of msg.content) {
      const key = id + ":" + (b?.id ?? b?.type + ":" + short(str(b?.text) || str(b?.thinking), 200));
      if (this.seenBlocks.has(key)) continue;
      this.seenBlocks.add(key);
      if (b?.type === "text" && str(b.text).trim()) { const raw = str(b.text); if (!history && !parent) this.lastReply = raw; const el = h("div", { class: "bubble" }, renderMarkdown(raw, this.onFileLink), copyButton(() => raw, chatToast, "Copy message")); (el as any).rawText = raw; g.append(el); }
      else if (b?.type === "thinking" && str(b.thinking).trim())
        g.append(h("details", { class: "thinking" }, h("summary", null, "Thought process"), h("div", { class: "thinking-body" }, renderMarkdown(b.thinking))));
      else if (b?.type === "tool_use") g.append(this.toolCard(b));
    }
    if (m.error === "authentication_failed") this.signInNeeded();
    if (!history && !this.working) this.setWorking(true);
  }

  private signInNeeded() {
    this.add(h("div", { class: "chat-system bad" }, `${this.product} is not signed in for this account. `,
      h("button", { class: "link", type: "button", onclick: () => this.onAccounts?.() }, "Open Accounts")));
  }

  private toolCard(b: Json): HTMLElement {
    const tool = str(b.name) || "Tool";
    const input = b.input ?? {};
    const summary = toolSummary(tool, input);
    const pathish = /^(Read|Write|Edit|MultiEdit|NotebookEdit)$/.test(tool) && summary;
    const head = h("summary", null,
      h("span", { class: "tool-state", "aria-hidden": "true" }),
      h("span", { class: "tool-name" }, toolVerb(tool)),
      pathish ? h("button", { class: "path-link", type: "button", title: `${summary}\nOpen this change`, onclick: (e: Event) => { e.preventDefault(); this.onFileLink?.(summary); } }, baseName(summary))
        : h("span", { class: "tool-summary", title: summary }, short(summary.replace(/\s+/g, " "), 140)),
      editStat(tool, input));
    const body = h("div", { class: "tool-body" }, this.toolDetail(tool, input));
    const card = h("details", { class: "tool", open: this.toolsOpen, dataset: { state: "running", tool, caption: shotCaption(tool, input) } }, head, body);
    if (b.id) this.tools.set(b.id, card);
    return card;
  }

  private toolDetail(tool: string, input: Json): HTMLElement {
    if ((tool === "Bash" || tool === "PowerShell") && input?.command) return h("pre", { class: "cmd" }, (tool === "Bash" ? "$ " : "PS> ") + str(input.command));
    if (tool === "Edit" && typeof input?.old_string === "string") return this.diff([{ old_string: input.old_string, new_string: str(input.new_string) }]);
    if (tool === "MultiEdit" && Array.isArray(input?.edits)) return this.diff(input.edits);
    if (tool === "Write" && typeof input?.content === "string") return h("pre", { class: "file" }, short(input.content, MAX_RESULT));
    if (tool === "TodoWrite" && Array.isArray(input?.todos))
      return h("ul", { class: "todos" }, input.todos.map((t: Json) => h("li", { class: str(t.status) }, h("span", { class: "task", "aria-hidden": "true" }, t.status === "completed" ? "✓" : t.status === "in_progress" ? "◐" : "○"), " ", str(t.content))));
    return h("pre", { class: "json" }, short(JSON.stringify(input, null, 2), MAX_RESULT));
  }

  private diff(edits: Json[]): HTMLElement {
    const box = h("div", { class: "diffbox" });
    for (const e of edits.slice(0, 20)) {
      for (const l of str(e.old_string).split("\n").slice(0, 80)) box.append(h("div", { class: "del" }, "- " + l));
      for (const l of str(e.new_string).split("\n").slice(0, 80)) box.append(h("div", { class: "add" }, "+ " + l));
    }
    return box;
  }

  private user(m: Json, history: boolean) {
    const content = m.message?.content;
    if (Array.isArray(content)) for (const b of content) if (b?.type === "tool_result") this.toolResult(b);
    if (m.isSynthetic || m.parent_tool_use_id) return;
    const raw = userText(content);
    const text = raw === null ? null : cleanUserText(raw);
    const imgs = Array.isArray(content) ? content.filter((b: Json) => b?.type === "image") : [];
    if ((text === null || !text.trim()) && !imgs.length) return;
    this.onSuggestion?.(null);
    const bubble = h("div", { class: "bubble" });
    if (imgs.length) bubble.append(h("div", { class: "msg-images" }, imgs.map((b: Json) => imageChip(b))));
    if (text && text.trim()) { bubble.append(renderMarkdown(text, this.onFileLink), copyButton(() => text, chatToast, "Copy message")); (bubble as any).rawText = text; }
    this.add(h("div", { class: "msg user" }, bubble));
    if (!history) this.setWorking(true);
    this.scrollEnd(true);
  }

  private toolResult(b: Json) {
    const card = this.tools.get(str(b.tool_use_id));
    if (!card) return;
    card.dataset.state = b.is_error ? "error" : "done";
    const shots = shotImages(b.content);
    if (shots.length) this.addShots(card, shots);
    const text = resultText(b.content).replace(/\[image\]/g, "").trim();
    if (shots.length && !text && !b.is_error) card.hidden = true;
    if (!text.trim()) return;
    const body = card.querySelector(".tool-body");
    body?.querySelector(".tool-result")?.remove();
    body?.append(h("pre", { class: "tool-result" + (b.is_error ? " bad" : "") }, short(text, MAX_RESULT)));
  }

  private addShots(card: HTMLElement, shots: { src: string }[]) {
    const caption = card.dataset.caption || "Image";
    let gallery = this.galleryBefore(card);
    if (!gallery) { gallery = h("div", { class: "shots", role: "list", "aria-label": "Images" }); card.before(gallery); }
    shots.forEach((s, i) => {
      const label = shots.length > 1 ? `${caption} (${i + 1})` : caption;
      gallery!.append(h("figure", { class: "shot", role: "listitem" },
        h("figcaption", { title: label }, label),
        h("button", { type: "button", class: "shot-open", "aria-label": `Enlarge ${label}`, onclick: () => this.openShot(s.src, label) }, h("img", { src: s.src, alt: label, loading: "lazy" }))));
    });
    card.classList.add("shot-card");
    this.scrollEnd();
  }

  private galleryBefore(card: HTMLElement): HTMLElement | null {
    const skip = (el: Element) => (el as HTMLElement).hidden || el.classList.contains("live") || (el.classList.contains("msg") && el.querySelectorAll(":scope > :not([hidden]):not(.live)").length === 0);
    let el: Element | null = card.previousElementSibling;
    let parent: Element | null = card.parentElement;
    for (let hops = 0; hops < 40; hops++) {
      while (el && skip(el) && !el.classList.contains("shots")) el = el.previousElementSibling;
      if (el?.classList.contains("shots")) return el as HTMLElement;
      if (el) {
        if (el.classList.contains("msg") && el.classList.contains("assistant")) { parent = el; el = el.lastElementChild; continue; }
        return null;
      }
      if (!parent?.classList.contains("msg")) return null;
      el = parent.previousElementSibling;
      parent = parent.parentElement;
    }
    return null;
  }

  private openShot(src: string, label: string) {
    modal(label, h("div", { class: "shot-view" }, h("img", { src, alt: label })), { wide: true });
  }

  private result(m: Json, history = false) {
    this.setWorking(false);
    const reply = this.lastReply.replace(/[`*_#>]/g, "").replace(/\s+/g, " ").trim();
    this.lastReply = "";
    const first = /^.{1,200}?[.!?](?=\s|$)/.exec(reply)?.[0] ?? reply.slice(0, 200);
    if (!history) this.onReply?.(m.is_error ? "" : first);
    for (const [, l] of this.live) l.el.remove();
    this.live.clear();
    for (const card of this.tools.values()) if (card.dataset.state === "running") card.dataset.state = "stopped";
    const secs = Math.round((m.duration_ms ?? 0) / 1000);
    const time = secs >= 60 ? `${Math.floor(secs / 60)}m ${secs % 60}s` : `${secs}s`;
    if (m.is_error) {
      const text = str(m.result) || (Array.isArray(m.errors) ? m.errors.join(" ") : "") || str(m.subtype).replace(/_/g, " ");
      if (m.subtype === "error_during_execution" && !str(m.result)) this.add(h("div", { class: "chat-meta" }, `Stopped · ${time}`));
      else {
        this.add(h("div", { class: "chat-system bad" }, renderMarkdown(text)));
        if (/auth|log ?in|sign ?in|credential|api key/i.test(text)) this.signInNeeded();
      }
    } else if (secs > 0) this.add(h("div", { class: "chat-meta" }, `Done · ${time}`));
  }

  private system(m: Json, history: boolean) {
    switch (m.subtype) {
      case "compact_boundary": this.add(h("div", { class: "chat-divider" }, "Earlier messages were summarized to free up room")); return;
      case "status":
        if (!history) { if (m.status === "compacting") this.setWorking(true, "Summarizing the conversation"); else if (this.working) this.setWorking(true); }
        return;
      case "local_command_output": {
        const text = str(m.content) || str(m.output);
        if (text.trim()) this.add(h("div", { class: "chat-system" }, renderMarkdown(text, this.onFileLink)));
        return;
      }
      case "api_retry": case "api_error":
        if (!history) this.setWorking(true, "Connection trouble, retrying");
        return;
    }
  }

  private note(kind: string, text: string) {
    if (!text.trim()) return;
    if (!this.diagnostics) {
      this.diagnostics = h("details", { class: "chat-diag" }, h("summary", null, `Messages from ${this.product}`), h("pre"));
      this.add(this.diagnostics);
    }
    const pre = this.diagnostics.querySelector("pre")!;
    pre.textContent = short((pre.textContent ? pre.textContent + "\n" : "") + (kind === "stderr" ? "" : kind + ": ") + text, 20000);
  }

  private askCard(requestId: string, req: Json) {
    if (!requestId || this.asks.has(requestId)) return;
    const tool = str(req.tool_name) || "a tool";
    const card = h("div", { class: "ask", role: "group", "aria-label": `${this.agent} asks`, dataset: { state: "open", tool } });
    card.append(this.askBody(requestId, tool, req));
    this.asks.set(requestId, card);
    this.add(card);
    this.updateAskCard(requestId, card);
    this.setWorking(false);
    this.scrollEnd(true);
  }

  private askBody(requestId: string, tool: string, req: Json): HTMLElement {
    const input = req.input ?? {};
    if (tool === "AskUserQuestion" && Array.isArray(input.questions)) return this.questionForm(requestId, input.questions);
    const summary = toolSummary(tool, input);
    const note = h("input", { class: "ask-note", type: "text", placeholder: "Why deny? Optional, sent with Deny", "aria-label": "Reason sent with Deny" }) as HTMLInputElement;
    const reason = str(req.decision_reason) || str(req.title) || str(req.description);
    const sessionRule = Array.isArray(req.permission_suggestions) && req.permission_suggestions.some((x: Json) =>
      (x?.type === "addRules" && x.behavior === "allow" && Array.isArray(x.rules) && x.rules.length > 0) || (x?.type === "addDirectories" && Array.isArray(x.directories) && x.directories.length > 0));
    const allowBtn = h("button", { class: "primary", type: "button", dataset: { fk: "ask-allow" }, onclick: () => this.answer(requestId, true) }, "Allow") as HTMLButtonElement;
    const sessionBtn = sessionRule && this.allowSessionRule() ? h("button", { type: "button", dataset: { fk: "ask-session" }, title: `Allow this and similar requests until ${this.product} stops`, onclick: () => this.answer(requestId, true, undefined, undefined, true) }, "Allow for this session") as HTMLButtonElement : null;
    const denyBtn = h("button", { type: "button", dataset: { fk: "ask-deny" }, onclick: () => this.answer(requestId, false, undefined, note.value) }, "Deny") as HTMLButtonElement;
    const hint = h("div", { class: "ask-hint small", role: "status" });
    const syncNote = () => {
      const typed = note.value.trim() !== "";
      hint.textContent = typed ? "Your note goes with Deny. Clear it to allow." : "";
      for (const b of [allowBtn, sessionBtn]) if (b) b.dataset.noted = typed ? "1" : "";
      this.syncAskButtons(allowBtn.closest(".ask") as HTMLElement | null);
      if (typed) { denyBtn.classList.add("primary"); allowBtn.classList.remove("primary"); } else { allowBtn.classList.add("primary"); denyBtn.classList.remove("primary"); }
    };
    note.addEventListener("input", syncNote);
    note.addEventListener("keydown", (e) => { if (e.key === "Enter" && note.value.trim() && !denyBtn.disabled) { e.preventDefault(); denyBtn.click(); } });
    return h("div", { class: "ask-inner" },
      h("div", { class: "ask-title" }, `${this.agent} wants to `, h("b", null, askVerb(tool))),
      summary && h("div", { class: "ask-summary" }, short(summary, 300)),
      reason && h("div", { class: "ask-reason" }, reason),
      h("details", { class: "ask-detail" }, h("summary", null, "Details"), this.toolDetail(tool, input)),
      h("div", { class: "ask-actions" }, allowBtn, sessionBtn, denyBtn, note),
      hint,
      h("div", { class: "ask-outcome" }));
  }

  private questionForm(requestId: string, questions: Json[]): HTMLElement {
    const form = h("form", { class: "ask-inner questions" });
    const getters: (() => [string, string])[] = [];
    questions.forEach((q, qi) => {
      const name = `q-${requestId}-${qi}`;
      const multi = !!q.multiSelect;
      const other = h("input", { type: "text", class: "ask-note", placeholder: "Other answer", "aria-label": "Other answer" });
      const opts = (Array.isArray(q.options) ? q.options : []).map((o: Json, oi: number) =>
        h("label", { class: "opt" }, h("input", { type: multi ? "checkbox" : "radio", name, value: str(o.label), checked: !multi && oi === 0 }),
          h("span", null, h("b", null, str(o.label)), o.description ? h("small", null, str(o.description)) : null)));
      const custom = h("input", { type: "radio", name, value: "other" });
      if (!multi) {
        other.addEventListener("input", () => { custom.checked = true; });
        custom.addEventListener("change", () => other.focus());
      }
      form.append(h("fieldset", null, h("legend", null, q.header ? h("span", { class: "chip" }, str(q.header)) : null, " ", str(q.question)), ...opts, !multi && h("label", { class: "opt" }, custom, "Other"), other));
      getters.push(() => {
        const picked = [...form.querySelectorAll<HTMLInputElement>(`input[name="${CSS.escape(name)}"]:checked`)].map((i) => i.value);
        const extra = other.value.trim();
        return [str(q.question), multi ? [...picked, extra].filter(Boolean).join(", ") : custom.checked ? extra : picked[0]];
      });
    });
    form.append(h("div", { class: "ask-actions" },
      h("button", { class: "primary", type: "submit", dataset: { fk: "ask-allow" } }, "Answer"),
      h("button", { type: "button", dataset: { fk: "ask-deny" }, onclick: () => this.answer(requestId, false, undefined, "The user skipped these questions.") }, "Skip")),
      h("div", { class: "ask-outcome" }));
    form.addEventListener("submit", (e) => {
      e.preventDefault();
      const answers: Record<string, string> = {};
      for (const g of getters) { const [k, v] = g(); answers[k] = v || "[No preference]"; }
      this.answer(requestId, true, answers);
    });
    return form;
  }

  private async answer(requestId: string, allow: boolean, answers?: Record<string, string>, message?: string, session = false) {
    const card = this.asks.get(requestId);
    card?.querySelectorAll<HTMLButtonElement>("button, input").forEach((b) => (b.disabled = true));
    const r = await call("answer", { missionId: this.missionId, viewId: this.viewId, leaseGen: this.leaseGen, opId: uid(), requestId, allow, answers, message: message?.trim() || undefined, session: session || undefined });
    if (!r.ok) {
      chatToast(r.error || "The answer was not delivered.", "failure");
      if (card) this.updateAskCard(requestId, card);
    }
  }

  private syncAskButtons(card: HTMLElement | null) {
    if (!card || card.dataset.state !== "open") return;
    const live = card.querySelector<HTMLButtonElement>("[data-fk=ask-deny]");
    if (!live || live.disabled) return;
    card.querySelectorAll<HTMLButtonElement>("button[data-noted]").forEach((b) => {
      b.disabled = b.dataset.noted === "1";
      b.title = b.dataset.noted === "1" ? "Clear the note to allow. A note goes only with Deny." : b.dataset.fk === "ask-session" ? `Allow this and similar requests until ${this.product} stops` : "";
    });
  }

  private updateAskCard(requestId: string, card: HTMLElement) {
    const open = card.dataset.state === "open" && requestId === this.askId;
    if (card.dataset.state === "open" && this.askId !== requestId && this.askId !== null) card.dataset.state = "closed";
    card.querySelectorAll<HTMLButtonElement | HTMLInputElement>("button:not(.link), input").forEach((b) => (b.disabled = !open || !this.isController));
    this.syncAskButtons(card);
    const outcome = card.querySelector(".ask-outcome");
    const question = card.dataset.tool === "AskUserQuestion";
    if (outcome) outcome.textContent = ({ allowed: question ? "Answered" : "Allowed", denied: question ? "Skipped" : "Denied", withdrawn: `${this.agent} withdrew this question`, closed: "No longer waiting" } as Record<string, string>)[card.dataset.state ?? ""]
      ?? (open && !this.isController ? "Take control of this tab to answer" : "");
  }
}
