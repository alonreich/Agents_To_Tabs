import { EditorState, Compartment, Prec, Transaction, StateEffect, StateField } from "@codemirror/state";
import { EditorView, keymap, drawSelection, placeholder, Decoration, WidgetType } from "@codemirror/view";
import { defaultKeymap, history, historyKeymap, insertNewlineAndIndent } from "@codemirror/commands";
import { searchKeymap, highlightSelectionMatches } from "@codemirror/search";
import { markdown } from "@codemirror/lang-markdown";
import { syntaxHighlighting, defaultHighlightStyle } from "@codemirror/language";
import { autocompletion, completionStatus, acceptCompletion, type CompletionContext, type CompletionResult } from "@codemirror/autocomplete";
import { call, on } from "./bridge";
import { debounce, h, clear, openMenu } from "./dom";
import { phraseField, acceptPhrase, dismissPhrase, issueField, grammarPlugin, issueClicks, fixAtCursor, loadPhrases, refreshIssues, jumpIssue, fixAllSpelling, autoCorrectInput, issueAt, issueMenuEntries, issues as issueList } from "./assist";
import { openRevise, sparkle } from "./revise";
import type { MenuEntry } from "./dom";

const setGhost = StateEffect.define<string | null>();

class GhostWidget extends WidgetType {
  constructor(readonly text: string) { super(); }
  eq(other: GhostWidget) { return other.text === this.text; }
  toDOM() { return h("span", { class: "cm-ghost", "aria-hidden": "true" }, this.text, h("kbd", { class: "cm-ghost-key" }, "Tab")); }
  ignoreEvent() { return false; }
}

const ghostField = StateField.define<string | null>({
  create: () => null,
  update(value, tr) {
    for (const e of tr.effects) if (e.is(setGhost)) value = e.value;
    if (tr.docChanged && tr.state.doc.length > 0) value = null;
    return value;
  },
  provide: (f) => EditorView.decorations.from(f, (v) => v ? Decoration.set([Decoration.widget({ widget: new GhostWidget(v), side: 1 }).range(0)]) : Decoration.none),
});

export function acceptGhost(view: EditorView): boolean {
  const text = view.state.field(ghostField, false);
  if (!text || view.state.doc.length > 0) return false;
  view.dispatch({ changes: { from: 0, insert: text }, selection: { anchor: text.length }, effects: setGhost.of(null), userEvent: "input.complete" });
  return true;
}

export interface DraftView {
  id: string; missionId: string; text: string; revision: number; savedRevision: number; savedText: string;
  caret: number; selectionEnd: number; scroll: number; externalState: string; backedUpUnsaved: boolean; conflictMine?: string; conflictTheirs?: string;
  kind: string; label?: string | null; externalPath?: string | null;
}

export interface EditorHost {
  submit(text: string, draftId: string, correction: boolean, attachments: string[]): Promise<boolean>;
  canSend(): { ok: boolean; reason?: string; label: string; quiet?: boolean };
  focusTerminal(): void;
  toast(text: string, kind?: string): void;
  toastAction(text: string, label: string, fn: () => void): void;
  viewId(): string;
  isMirror(): boolean;
  commands?(): { name: string; description?: string; argumentHint?: string }[];
  local?(text: string): boolean;
  history?(): string[];
  billed?(): boolean;
}

interface ImageItem {
  name: string;
  id?: string;
  url?: string;
  error?: string;
  pending?: Promise<void>;
  cancel?: () => void;
}

export const keptImages = new Map<string, ImageItem[]>();

function keepImages(draftId: string, list: ImageItem[]) {
  const ready = list.filter((i) => i.id && i.url && !i.error && !i.pending).map((i) => ({ name: i.name, id: i.id, url: i.url }));
  if (ready.length) keptImages.set(draftId, ready); else keptImages.delete(draftId);
}

export class PromptEditor {
  private initialState: EditorState;
  private states = new Map<string, EditorState>();
  private pictures = new Map<string, ImageItem[]>();
  private ctrlEnter = false;
  private expanded = false;
  private hint = h("span", { class: "composer-hint" });
  private live = h("span", { class: "sr-only", role: "status", "aria-live": "polite" });
  private phraseSaid = "";
  private reason = h("span", { class: "composer-reason" });
  private count = h("span", { class: "image-count", role: "status" });
  private attach = h("button", { class: "icon composer-attach", title: "Attach images or paste with Ctrl+V · Up to 8 images, 5 MB each", "aria-label": "Attach images, up to 8, 5 MB each", onclick: () => this.fileInput.click() }, "📎");
  private expand = h("button", { class: "icon composer-expand", "aria-keyshortcuts": "Control+Shift+E", onclick: () => this.toggleSize() });
  private issueBadge = h("button", { class: "link issue-badge", hidden: true, title: "Spelling and grammar · F8 next, Shift+F8 previous", "aria-keyshortcuts": "F8", onclick: () => this.issueMenu() }) as HTMLButtonElement;
  private reviseBtn = sparkle(h("button", { class: "icon composer-revise", title: "Revise with AI (Ctrl+Shift+A): fix the wording, answer a few questions, get a clearer prompt. Your session is not touched.", "aria-label": "Revise with AI", "aria-keyshortcuts": "Control+Shift+A", onclick: () => this.revise() }) as HTMLButtonElement);
  private issueTotal = -1;
  private help = new Compartment();
  private statusTimer = 0;
  private disposed = false;
  private loadNumber = 0;
  private saveLater: ReturnType<typeof debounce>;
  readonly el: HTMLDivElement;
  private view: EditorView;
  private draft: DraftView | null = null;
  private drafts: DraftView[] = [];
  private status = h("span", { class: "ed-status", role: "status" }, "");
  private statusText = "";
  private sendBtn: HTMLButtonElement;
  private sendLabel = h("span", { class: "send-label" }, "Send");
  private moreBtn: HTMLButtonElement;
  private draftTabs = h("div", { class: "ed-drafts" });
  private wrap = new Compartment();
  private spell = new Compartment();
  private recipesBtn: HTMLButtonElement;
  private font = new Compartment();
  private lock = new Compartment();
  private mirror = false;
  private applied = { wrap: true, fontSize: 14 };
  private applying = false;
  private lastSendKey = 0;
  private sentTexts: string[] = [];
  private recall: { list: string[]; index: number; text: string } | null = null;
  private recalling = false;
  private offDraft: () => void;
  private images: ImageItem[] = [];
  private imageRow = h("div", { class: "ed-images", hidden: true, "aria-label": "Attached images" });
  private fileInput = h("input", { type: "file", accept: "image/png,image/jpeg,image/gif,image/webp", multiple: true, hidden: true }) as HTMLInputElement;

  constructor(private missionId: string, private host: EditorHost, opts: { wrap: boolean; fontSize: number }) {
    this.applied = { ...opts };
    this.sendBtn = h("button", { class: "primary composer-send", onclick: () => this.send(false), title: "Send (Enter)", "aria-label": "Send (Enter)", "aria-keyshortcuts": "Enter" },
      this.sendLabel) as HTMLButtonElement;
    this.sendBtn.insertAdjacentHTML("afterbegin", '<svg viewBox="0 0 16 16" width="14" height="14" aria-hidden="true"><path d="M8 13V3M3.5 7.5 8 3l4.5 4.5" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/></svg>');
    this.moreBtn = h("button", { class: "compact composer-more", title: "Draft options: save, Notepad++, history, discard", "aria-label": "Draft options", "aria-haspopup": "menu", "aria-expanded": "false",
      onclick: () => openMenu(this.moreBtn, [
        { heading: this.statusText || "Draft" },
        { label: "Save draft", key: "Ctrl+S", onClick: () => this.save(true) },
        { label: "Open in Notepad++", onClick: () => this.openNpp() },
        { label: "Draft history", onClick: () => this.showHistory() },
        "sep",
        { label: "Discard draft", danger: true, onClick: () => this.discard() },
      ]) }, "Draft ▾") as HTMLButtonElement;
    this.recipesBtn = h("button", { class: "compact composer-recipes", dataset: { fk: "recipes" }, title: "Recipes: saved messages you send often (Ctrl+Shift+R)", "aria-label": "Recipes", "aria-haspopup": "menu", "aria-expanded": "false", "aria-keyshortcuts": "Control+Shift+R",
      onclick: () => void this.openRecipes() }, "Recipes ▾") as HTMLButtonElement;
    this.updateExpand();
    const save = this.saveLater = debounce(() => this.save(false), () => this.checkpointMs);
    this.view = new EditorView({
      state: EditorState.create({
        doc: "",
        extensions: [
          history(), drawSelection(), highlightSelectionMatches(),
          markdown(), syntaxHighlighting(defaultHighlightStyle, { fallback: true }),
          this.help.of(this.placeholder()),
          ghostField, phraseField, issueField, grammarPlugin, issueClicks,
          autoCorrectInput((word, fix) => this.flashHint(`Corrected “${word}” → “${fix}” · Ctrl+Z to undo`)),
          this.spell.of(EditorView.contentAttributes.of({ spellcheck: "false" })),
          this.wrap.of(opts.wrap ? EditorView.lineWrapping : []),
          this.lock.of([]),
          Prec.highest(keymap.of([{ key: "Escape", run: dismissPhrase }])),
          autocompletion({ override: [(ctx) => this.complete(ctx)], icons: false, activateOnTyping: true }),
          EditorView.contentAttributes.of({ "aria-label": "Message Claude", autocorrect: "on", autocapitalize: "sentences" }),
          EditorView.domEventHandlers({ beforeinput: (e, view) => replaceText(e, view) }),
          Prec.highest(keymap.of([
            { key: "Tab", run: (view) => (completionStatus(view.state) === "active" && acceptCompletion(view)) || acceptGhost(view) || acceptPhrase(view) },
            { key: "Mod-.", run: fixAtCursor, preventDefault: true },
            { key: "F8", run: (view) => jumpIssue(view, 1), preventDefault: true },
            { key: "Shift-F8", run: (view) => jumpIssue(view, -1), preventDefault: true },
            { key: "Mod-Shift-a", run: () => { this.revise(); return true; }, preventDefault: true },
            { key: "Mod-Shift-r", run: () => { void this.openRecipes(); return true; }, preventDefault: true },
            { key: "ArrowUp", run: (view) => this.recallStep(view, -1) },
            { key: "ArrowDown", run: (view) => this.recallStep(view, 1) },
            { key: "ArrowRight", run: (view) => acceptGhost(view) || acceptPhrase(view) },
            { key: "Enter", run: (view) => { if (this.ctrlEnter) return insertNewlineAndIndent(view); this.send(false); return true; }, preventDefault: true },
            { key: "Mod-Enter", run: () => { this.send(false); return true; }, preventDefault: true },
            { key: "Shift-Enter", run: insertNewlineAndIndent },
            { key: "Mod-s", run: () => { this.save(true); return true; }, preventDefault: true },
            { key: "Mod-Shift-e", run: () => { this.toggleSize(); return true; } },
            { key: "F6", run: () => { this.host.focusTerminal(); return true; } },
          ])),
          keymap.of([...searchKeymap, ...historyKeymap, ...defaultKeymap]),
          EditorView.updateListener.of((u) => {
            if (u.docChanged) this.updateSendState();
            if (u.transactions.some((t) => t.effects.length) || u.docChanged) this.updateIssueBadge();
            if (u.docChanged && !this.recalling) this.recall = null;
            if (u.docChanged && !u.state.field(ghostField)) u.view.contentDOM.removeAttribute("aria-description");
            const phrase = u.state.field(phraseField, false)?.text ?? "";
            if (phrase !== this.phraseSaid) {
              this.phraseSaid = phrase;
              if (phrase) u.view.contentDOM.setAttribute("aria-description", `Suggested ending: ${phrase.trim()}. Press Tab or Right arrow to use it.`);
              else if (!u.state.field(ghostField)) u.view.contentDOM.removeAttribute("aria-description");
            }
            if (u.docChanged && !this.applying) { this.setStatus("Unsaved"); save(); }
          }),
          this.font.of(fontTheme(opts.fontSize)),
        ],
      }),
    });
    this.initialState = this.view.state;
    this.el = h("div", { class: "editor composer" },
      this.draftTabs,
      this.imageRow,
      h("div", { class: "composer-box", onmousedown: (e: MouseEvent) => { if (e.target === e.currentTarget) { e.preventDefault(); this.focus(); } } },
        h("div", { class: "ed-body" }, this.view.dom),
        h("div", { class: "composer-actions" }, this.expand, this.attach, this.reviseBtn, this.recipesBtn, this.moreBtn, this.sendBtn)),
      h("div", { class: "composer-meta" }, this.status, this.count, this.issueBadge, this.reason, this.hint),
      this.live,
      this.fileInput);
    this.fileInput.addEventListener("change", () => { void this.attachFiles([...(this.fileInput.files ?? [])]); this.fileInput.value = ""; });
    this.view.dom.addEventListener("paste", (e) => {
      const files = [...(e.clipboardData?.items ?? [])].filter((i) => i.kind === "file" && i.type.startsWith("image/")).map((i) => i.getAsFile()).filter((f): f is File => !!f);
      if (!files.length) return;
      e.preventDefault();
      void this.attachFiles(files);
    }, true);
    this.el.addEventListener("dragover", (e) => { if ([...(e.dataTransfer?.items ?? [])].some((i) => i.type.startsWith("image/"))) { e.preventDefault(); this.el.classList.add("drop"); } });
    this.el.addEventListener("dragleave", () => this.el.classList.remove("drop"));
    this.el.addEventListener("drop", (e) => {
      this.el.classList.remove("drop");
      const files = [...(e.dataTransfer?.files ?? [])].filter((f) => f.type.startsWith("image/"));
      if (!files.length) return;
      e.preventDefault();
      void this.attachFiles(files);
    });
    this.offDraft = on("draftChanged", (m) => { if (this.drafts.some((d) => d.id === m.draftId)) this.load(); });
    window.addEventListener("beforeunload", this.flush);
    this.view.dom.addEventListener("keydown", (e) => {
      if (e.key !== "Enter") return;
      if (e.isComposing || e.keyCode === 229 || this.view.composing) e.stopImmediatePropagation();
      else if (e.repeat && !e.shiftKey && (!this.ctrlEnter || e.ctrlKey)) { e.preventDefault(); e.stopImmediatePropagation(); }
    }, true);
    this.el.addEventListener("focusin", this.reveal);
    window.addEventListener("resize", this.reveal);
    this.updateSendState();
  }

  private reveal = () => {
    if (innerHeight > 375) return;
    requestAnimationFrame(() => {
      if (this.el.contains(document.activeElement)) this.el.querySelector(".composer-box")?.scrollIntoView({ block: "nearest" });
    });
  };

  private flush = () => this.saveLater.flush();

  private promptHistory(): string[] {
    const out: string[] = [];
    const seen = new Set<string>();
    const fromHost = (this.host.history?.() ?? []).filter((x) => typeof x === "string" && x.trim());
    for (const t of [...fromHost, ...this.sentTexts.filter((x) => !fromHost.includes(x))]) {
      const key = t.trim();
      if (seen.has(key)) out.splice(out.findIndex((x) => x.trim() === key), 1);
      seen.add(key);
      out.push(t);
    }
    return out;
  }

  private recallStep(view: EditorView, dir: -1 | 1): boolean {
    if (this.mirror || view.composing || completionStatus(view.state) === "active" || !view.state.selection.main.empty) return false;
    const doc = view.state.doc.toString();
    const browsing = this.recall && doc === this.recall.text;
    if (!browsing) {
      if (dir > 0 || doc.length > 0) return false;
      const list = this.promptHistory();
      if (!list.length) return false;
      this.recall = { list, index: list.length, text: "" };
    }
    const r = this.recall!;
    const next = r.index + dir;
    if (next < 0) return true;
    if (next >= r.list.length) {
      this.setRecalled(view, "");
      this.recall = null;
      return true;
    }
    r.index = next;
    r.text = r.list[next];
    this.setRecalled(view, r.text);
    return true;
  }

  private setRecalled(view: EditorView, text: string) {
    this.recalling = true;
    try { view.dispatch({ changes: { from: 0, to: view.state.doc.length, insert: text }, selection: { anchor: text.length }, effects: setGhost.of(null), scrollIntoView: true, userEvent: "input.recall" }); }
    finally { this.recalling = false; }
  }

  private reviseAllowed = true;
  private imagesAllowed = true;

  applyCaps(caps: { revise: boolean; images: boolean }) {
    this.reviseAllowed = caps.revise;
    this.imagesAllowed = caps.images;
    this.reviseBtn.style.display = caps.revise ? "" : "none";
    this.attach.style.display = caps.images ? "" : "none";
  }

  setSuggestion(text: string | null) {
    const clean = (text ?? "").replace(/\s+/g, " ").trim().slice(0, 300) || null;
    const show = clean && this.view.state.doc.length === 0 && !this.mirror ? clean : null;
    this.view.dispatch({ effects: setGhost.of(show) });
    if (show) this.view.contentDOM.setAttribute("aria-description", `Suggested message: ${show}. Press Tab or Right arrow to use it.`);
    else this.view.contentDOM.removeAttribute("aria-description");
  }

  private placeholder() {
    return placeholder("Message Claude");
  }

  private updateExpand() {
    this.expand.title = (this.expanded ? "Collapse" : "Expand") + " message box (Ctrl+Shift+E)";
    this.expand.setAttribute("aria-label", this.expand.title);
    this.expand.setAttribute("aria-expanded", String(this.expanded));
    this.expand.textContent = this.expanded ? "⤡" : "⤢";
  }

  private toggleSize() {
    const scroll = this.view.scrollDOM.scrollTop;
    this.expanded = !this.expanded;
    this.el.classList.toggle("expanded", this.expanded);
    this.updateExpand();
    this.focus();
    this.view.requestMeasure();
    requestAnimationFrame(() => { this.view.scrollDOM.scrollTop = scroll; });
  }

  async load(preferDraftId?: string) {
    const number = ++this.loadNumber;
    const r = await call<DraftView[]>("drafts", { missionId: this.missionId });
    if (!r.ok || !r.data || number !== this.loadNumber || this.disposed) return;
    this.drafts = r.data;
    const preferred = preferDraftId ? this.drafts.find((d) => d.id === preferDraftId) : null;
    const keep = preferred ? null : this.draft ? this.drafts.find((d) => d.id === this.draft!.id) : null;
    const next = preferred ?? keep ?? this.drafts.find((d) => d.kind === "main") ?? this.drafts.find((d) => d.kind === "correction") ?? this.drafts[0] ?? null;
    if (next) this.apply(next, !keep || keep.revision !== this.draft?.revision);
    for (const id of this.states.keys()) if (!this.drafts.some((d) => d.id === id)) this.states.delete(id);
    for (const id of this.pictures.keys()) if (!this.drafts.some((d) => d.id === id)) this.pictures.delete(id);
    this.renderDraftTabs();
  }

  private renderDraftTabs() {
    clear(this.draftTabs);
    if (this.drafts.length <= 1) return;
    for (const d of this.drafts) {
      const label = d.label ?? (d.kind === "main" ? "Draft" : d.kind === "correction" ? "Correction" : d.kind === "recovered" ? "Recovered edit" : "Card");
      this.draftTabs.appendChild(h("button", { class: d.id === this.draft?.id ? "chip on" : "chip", "aria-pressed": d.id === this.draft?.id, onclick: async () => {
        if (this.sending) return;
        if (this.draft?.id === d.id) { this.focus(); return; }
        if (!(await this.saveBeforeLeaving())) return;
        const next = this.drafts.find((x) => x.id === d.id);
        if (!next) return;
        this.apply(next, true);
        this.renderDraftTabs();
        if (next.externalState !== "conflict") this.focus();
      } }, label));
    }
  }

  private apply(d: DraftView, replaceText: boolean) {
    const switching = this.draft?.id !== d.id;
    if (switching && this.draft) this.states.set(this.draft.id, this.view.state);
    this.draft = d;
    if (switching) {
      const kept = keptImages.get(d.id);
      keptImages.delete(d.id);
      this.images = this.pictures.get(d.id) ?? kept ?? [];
      this.pictures.set(d.id, this.images);
      this.renderImages();
    }
    if (switching || (replaceText && this.view.state.doc.toString() !== d.text)) {
      const clamp = (n: number) => Math.max(0, Math.min(n ?? 0, d.text.length));
      const cached = this.states.get(d.id);
      const state = cached?.doc.toString() === d.text ? cached : this.initialState.update({
        changes: { from: 0, insert: d.text },
        selection: { anchor: clamp(d.caret), head: clamp(d.selectionEnd ?? d.caret) },
        annotations: Transaction.addToHistory.of(false),
      }).state;
      this.view.setState(state.update({ effects: this.configuration() }).state);
      this.states.delete(d.id);
      this.updateSendState();
      requestAnimationFrame(() => { if (this.draft?.id === d.id) this.view.scrollDOM.scrollTop = d.scroll ?? 0; });
    }
    const ext = d.externalState === "conflict" ? " · Notepad++ conflict" : d.externalState === "synced" ? " · synced with Notepad++" : "";
    this.setStatus((d.revision === d.savedRevision ? "Saved" : "Autosaved") + ext + (d.backedUpUnsaved ? " · recovered after restart" : ""));
    if (d.externalState === "conflict") this.resolveConflict();
  }

  private setStatus(s: string, visible = false) {
    clearTimeout(this.statusTimer);
    this.statusText = s;
    const quiet = /^(Saved|Autosaved|Unsaved|Ready)$/.test(s);
    this.status.textContent = quiet && !visible ? "" : s;
    this.status.classList.toggle("saved", s === "Saved");
    this.status.title = s;
    if (visible && s === "Saved") this.statusTimer = window.setTimeout(() => { this.status.textContent = ""; }, 2000);
    this.moreBtn.title = `Draft options · ${s}`;
  }

  private saveSeq = 0;
  private appliedSeq = 0;
  private saveChain: Promise<unknown> = Promise.resolve();

  get textStored() {
    return this.el?.classList.contains("read-only") || this.draft?.text === this.view.state.doc.toString();
  }

  async saveBeforeLeaving() {
    if (this.el?.classList.contains("read-only")) return true;
    const id = this.draft?.id;
    return await this.save(false) && this.draft?.id === id && this.textStored;
  }

  save(deliberate: boolean): Promise<boolean> {
    this.saveLater.cancel();
    const sel = this.view.state.selection.main;
    const snap = this.draft ? { draftId: this.draft.id, text: this.view.state.doc.toString(), caret: sel.anchor, selectionEnd: sel.head, scroll: this.view.scrollDOM.scrollTop } : null;
    const run = this.saveChain.then(() => this.saveNow(deliberate, snap));
    this.saveChain = run.catch(() => false);
    return run;
  }

  private async saveNow(deliberate: boolean, snap: { draftId: string; text: string; caret: number; selectionEnd: number; scroll: number } | null): Promise<boolean> {
    if (!snap) return false;
    const { draftId, text } = snap;
    const known = this.draft?.id === draftId ? this.draft : this.drafts.find((d) => d.id === draftId);
    if (!known) return false;
    const seq = ++this.saveSeq;
    const pending = window.setTimeout(() => {
      if (this.draft?.id === draftId && this.view.state.doc.toString() === text) this.setStatus("Saving…");
    }, 450);
    const r = await call<any>("saveDraft", {
      draftId, text, baseRevision: known.revision, deliberate, viewId: this.host.viewId(),
      caret: snap.caret, selectionEnd: snap.selectionEnd, scroll: snap.scroll,
    });
    clearTimeout(pending);
    if (!r.ok) {
      if (this.draft?.id === draftId && !this.disposed) {
        this.setStatus("Not saved");
        this.status.title = r.error ?? "The app could not store the draft. Your text stays here.";
        this.status.append(" ", h("button", { class: "link", title: this.status.title, onclick: () => {
          if (this.draft?.id === draftId) void this.save(deliberate);
        } }, "Retry"));
      }
      return false;
    }
    if (r.data) {
      const i = this.drafts.findIndex((d) => d.id === draftId);
      if (i >= 0) this.drafts[i] = r.data as DraftView;
    }
    if (seq < this.appliedSeq) return true;
    this.appliedSeq = seq;
    if (this.draft?.id !== draftId) return true;
    if (r.data) {
      const merged = r.data as DraftView;
      const local = this.view.state.doc.toString();
      this.draft = merged;
      if (merged.text !== local && local === text) this.apply(merged, true);
      else this.apply(merged, false);
      if (merged.externalState === "conflict") return false;
    }
    if (this.view.state.doc.toString() !== this.draft.text) this.setStatus("Unsaved");
    else if (deliberate) this.setStatus("Saved", true);
    else if (this.statusText === "Saving…") this.setStatus("Autosaved");
    return true;
  }

  updateSendState() {
    const s = this.host.canSend();
    const empty = !this.view.state.doc.toString().trim() && !this.images.length;
    const pending = this.images.some((i) => i.pending);
    const failed = this.images.some((i) => i.error);
    const key = this.ctrlEnter ? "Ctrl+Enter" : "Enter";
    const action = s.label === "Queue" ? "queue" : "send";
    const reason = failed ? "Remove failed images to continue" : pending ? "Preparing images…" : s.reason;
    const hint = key + " to " + action + " · " + (this.ctrlEnter ? "Enter" : "Shift+Enter") + " for a new line";
    if (!this.hint.classList.contains("flash") && this.hint.textContent !== hint) this.hint.textContent = hint;
    const shown = failed || pending || !s.quiet ? reason ?? "" : "";
    if (this.reason.textContent !== shown) this.reason.textContent = shown;
    this.reason.title = reason ?? "";
    this.moreBtn.disabled = this.mirror || this.sending;
    this.attach.disabled = this.mirror || this.sending || !this.draft || this.images.length >= 8;
    this.sendBtn.disabled = !s.ok || !this.draft || this.sending || empty || failed;
    this.sendBtn.setAttribute("aria-keyshortcuts", this.ctrlEnter ? "Control+Enter" : "Enter");
    this.sendBtn.setAttribute("aria-busy", String(pending || this.sending));
    this.sendLabel.textContent = s.label;
    this.sendBtn.classList.toggle("queueing", s.label === "Queue");
    this.sendBtn.title = (reason || s.label) + " (" + key + ")";
    const verb = s.label === "Mirror" ? "Send (unavailable in a mirror)" : s.label;
    this.sendBtn.setAttribute("aria-label", verb + " (" + key + ")" + (reason ? ". " + reason : ""));
  }

  private sending = false;

  private complete(ctx: CompletionContext): CompletionResult | null {
    const line = ctx.state.doc.lineAt(ctx.pos);
    if (line.number !== 1) return null;
    const m = /^\/[\w:-]*$/.exec(line.text.slice(0, ctx.pos - line.from));
    if (!m) return null;
    const cmds = this.host.commands?.() ?? [];
    if (!cmds.length) return null;
    return {
      from: line.from,
      options: cmds.map((c) => ({ label: "/" + c.name, detail: c.argumentHint || undefined, info: c.description || undefined, apply: "/" + c.name + (c.argumentHint ? " " : "") })),
      validFor: /^\/[\w:-]*$/,
    };
  }

  async attachFiles(files: File[]) {
    await Promise.all(files.map((file) => this.addImage(file.name || "Pasted image", async () => {
      if (file.size > 5 * 1024 * 1024) throw new Error("Image exceeds 5 MB.");
      return new Promise<string>((resolve, reject) => {
        const reader = new FileReader();
        reader.onload = () => resolve(String(reader.result).split(",")[1]);
        reader.onerror = reader.onabort = () => reject(new Error("Could not read the image."));
        reader.readAsDataURL(file);
      });
    })));
  }

  async pasteClipboard(read: () => Promise<string>) {
    const draft = this.draft?.id;
    if (this.images.length >= 8) {
      if (await read()) { this.host.toast("At most 8 images per message.", "warn"); return true; }
      return this.draft?.id !== draft;
    }
    const image = await this.addImage("Pasted image", read, true);
    return image || this.draft?.id !== draft;
  }

  private async addImage(name: string, read: () => Promise<string>, optional = false) {
    if (!this.imagesAllowed) { this.host.toast("Images cannot be attached in this session.", "warn"); return true; }
    if (this.mirror || !this.draft || this.sending) { this.host.toast("Wait for an editable draft before attaching images.", "warn"); return true; }
    const images = this.images;
    if (images.length >= 8) { this.host.toast("At most 8 images per message.", "warn"); return true; }
    const item: ImageItem = { name };
    images.push(item);
    let found = true;
    const removed = new Promise<void>((resolve) => { item.cancel = resolve; });
    item.pending = Promise.race([removed, (async () => {
      const data = await read();
      if (!images.includes(item) || this.disposed) return;
      if (!data && optional) { images.splice(images.indexOf(item), 1); found = false; return; }
      if (!data) throw new Error("Could not read the image.");
      const r = await call<any>("attach.add", { missionId: this.missionId, data });
      if (!r.ok || !r.resultId) throw new Error(r.error ?? "The image was not attached.");
      item.id = r.resultId;
      item.url = "data:" + (r.message ?? "image/png") + ";base64," + data;
    })()]).catch((error) => {
      item.error = error.message || "Image unavailable";
      if (images.includes(item) && !this.disposed) this.host.toast(name + ": " + item.error, "failure");
    }).finally(() => {
      item.pending = undefined;
      item.cancel = undefined;
      if (this.images === images && !this.disposed) this.renderImages();
    });
    this.renderImages();
    this.focus();
    await item.pending;
    return found;
  }

  private previewImage(item: ImageItem) {
    const img = h("img", { src: item.url, alt: item.name });
    const zoom = h("button", { class: "primary", "aria-pressed": "false", onclick: () => {
      const full = img.classList.toggle("actual-size");
      zoom.textContent = full ? "Fit image" : "Actual size";
      zoom.setAttribute("aria-pressed", String(full));
    } }, "Actual size");
    modal(item.name, h("div", null, h("div", { class: "image-preview", tabindex: 0 }, img), h("div", { class: "actions" }, zoom)), { wide: true });
  }

  private renderImages() {
    clear(this.imageRow);
    this.imageRow.hidden = this.images.length === 0;
    this.count.textContent = this.images.length ? this.images.length + "/8 images" : "";
    this.images.forEach((img, i) => this.imageRow.append(h("figure", { class: "ed-image", title: img.error ?? img.name },
      img.url ? h("button", { class: "image-open", "aria-label": "Preview " + img.name, onclick: () => this.previewImage(img) }, h("img", { src: img.url, alt: img.name }))
        : h("span", { class: img.error ? "error-text" : "muted" }, img.error ? "Failed" : "Loading…"),
      h("button", { class: "ed-image-x", title: "Remove image", "aria-label": "Remove " + img.name, onclick: () => {
        if (this.sending && !img.pending) { this.host.toast("Wait for sending to finish.", "warn"); return; }
        img.cancel?.();
        this.images.splice(i, 1);
        this.renderImages();
        this.focus();
      } }, "×"))));
    this.updateSendState();
  }

  async send(correction: boolean) {
    const now = Date.now();
    if (now - this.lastSendKey < 400 || this.sending || this.mirror || this.view.composing) return;
    this.lastSendKey = now;
    const draft = this.draft;
    const text = this.view.state.doc.toString();
    if ((!text.trim() && !this.images.length) || !draft) return;
    if (!this.images.length && this.host.local?.(text.trim())) {
      this.view.dispatch({ changes: { from: 0, to: this.view.state.doc.length, insert: "" } });
      await this.save(false);
      return;
    }
    const st = this.host.canSend();
    if (!st.ok) { this.host.toast(st.reason ?? "Cannot send now", "warn"); return; }
    this.sending = true;
    this.updateSendState();
    try {
      const sentImages = this.images.slice();
      await Promise.all(sentImages.map((i) => i.pending));
      if (this.disposed || this.draft?.id !== draft.id || this.mirror) return;
      if (sentImages.some((i) => !i.id) || sentImages.length !== this.images.length) {
        this.host.toast("Nothing sent. Check the attached images.", "failure");
        return;
      }
      const saved = await this.save(false);
      if (!saved || this.draft?.id !== draft.id) { this.host.toast("Nothing was sent: the draft could not be saved first.", "failure"); return; }
      if (this.view.state.doc.toString() !== text) { this.host.toast("Nothing was sent: the text changed while saving. Send again.", "warn"); return; }
      if (this.disposed || this.mirror || !this.host.canSend().ok) return;
      const ok = await this.host.submit(text, draft.id, correction || draft.kind === "correction", sentImages.map((i) => i.id!));
      if (ok) {
        this.pictures.delete(draft.id);
        keptImages.delete(draft.id);
        this.states.delete(draft.id);
        if (this.draft?.id === draft.id) { this.images = []; this.renderImages(); }
        this.sentTexts.push(text);
        this.recall = null;
        void loadPhrases();
      }
      if (ok && this.draft?.id === draft.id) {
        const after = this.view.state.doc.toString();
        const typedMeanwhile = after === text ? "" : after.startsWith(text) ? after.slice(text.length).replace(/^\r?\n/, "") : after;
        this.draft = null;
        await this.load();
        if (typedMeanwhile.trim() && this.draft) {
          const cur = this.view.state.doc.toString();
          this.view.dispatch({ changes: { from: cur.length, insert: (cur && !cur.endsWith("\n") ? "\n" : "") + typedMeanwhile } });
          await this.save(false);
          this.host.toast("Sent. What you typed meanwhile is kept in the new draft.", "info");
        }
      }
    } finally {
      this.sending = false;
      this.updateSendState();
    }
  }

  private async openNpp() {
    if (!this.draft) return;
    const draft = this.draft;
    if (!await this.save(true)) return;
    if (this.draft?.id !== draft.id || !this.textStored) {
      this.host.toast("Save the latest message before opening Notepad++.", "failure");
      return;
    }
    const r = await call("openNpp", { draftId: this.draft.id, viewId: this.host.viewId() });
    if (!r.ok) this.host.toast(r.error ?? "Notepad++ unavailable", "failure");
  }

  private async showHistory() {
    if (!this.draft) return;
    const id = this.draft.id;
    const r = await call<any[]>("draftHistory", { draftId: id });
    if (this.draft?.id !== id || this.disposed) return;
    if (!r.ok || !r.data) { this.host.toast(r.error ?? "Draft history is not available.", "failure"); return; }
    const list = h("div", { class: "list" }, r.data.length === 0 ? "No saved revisions yet." : r.data.map((rev: any) =>
      h("details", { class: "draft-revision" },
        h("summary", null, `#${rev.rev} · ${new Date(rev.at).toLocaleString()} · ${rev.deliberate ? "saved" : "autosave"}`),
        h("pre", { dir: "auto" }, rev.text),
        h("button", { onclick: () => {
          if (this.draft?.id !== id || this.mirror || this.disposed) { dlg.remove(); return; }
          this.view.dispatch({ changes: { from: 0, to: this.view.state.doc.length, insert: rev.text }, selection: { anchor: rev.text.length }, scrollIntoView: true });
          dlg.remove();
          this.focus();
        } }, "Restore into editor"))));
    const dlg = modal("Draft history", list);
  }

  private async discard() {
    if (!this.draft) return;
    const text = this.view.state.doc.toString();
    const discardedId = this.draft.id;
    const r = await call("discardDraft", { draftId: discardedId, viewId: this.host.viewId() });
    if (!r.ok) { this.host.toast(r.error ?? "Not discarded", "failure"); return; }
    this.pictures.delete(discardedId);
    keptImages.delete(discardedId);
    this.states.delete(discardedId);
    this.draft = null;
    await this.load();
    if (text.trim()) this.host.toastAction("Draft discarded.", "Undo", async () => {
      await this.load(discardedId);
      const target = this.draft as DraftView | null;
      if (!target) return;
      const current = this.view.state.doc.toString();
      if (target.id !== discardedId && current.trim()) { this.host.toast("Undo skipped: this draft already has new text. The discarded text is in History.", "warn"); return; }
      this.view.dispatch({ changes: { from: 0, to: this.view.state.doc.length, insert: text } });
      await this.save(true);
      this.focus();
    });
  }

  private async resolveConflict() {
    if (!this.draft || document.querySelector(".modal.conflict")) return;
    const d = this.draft;
    const info = (await call<any>("draftConflict", { draftId: d.id })).data;
    const mine: string = info?.mine ?? d.conflictMine ?? this.view.state.doc.toString();
    const theirs: string = info?.theirs ?? d.conflictTheirs ?? "";
    const merged: string = info?.merged ?? "";
    const nl = merged.includes("\r\n") ? "\r\n" : "\n";
    const parts: any[] = info?.parts ?? [];
    const pick: string[] = parts.map(() => "mine");
    const combine = () => {
      const out: string[] = [];
      let i = -1, mode = "", ours: string[] = [], other: string[] = [];
      for (const line of merged.split(/\r?\n/)) {
        if (mode === "" && line.startsWith("<<<<<<< ")) { mode = "ours"; i++; ours = []; other = []; continue; }
        if (mode === "ours" && line === "=======") { mode = "theirs"; continue; }
        if (mode === "theirs" && line.startsWith(">>>>>>> ")) {
          mode = "";
          const c = pick[i] ?? "mine";
          if (c === "mine" || c === "both") out.push(...ours);
          if (c === "theirs" || c === "both") out.push(...other);
          continue;
        }
        if (mode === "ours") ours.push(line); else if (mode === "theirs") other.push(line); else out.push(line);
      }
      return out.join(nl);
    };
    const box = (label: string, text: string) => { const t = h("textarea", { class: "mono", rows: 10, readonly: true, "aria-label": label }) as HTMLTextAreaElement; t.value = text; return h("div", { class: "grow" }, h("strong", null, label), t); };
    const result = h("textarea", { class: "mono", rows: 10, "aria-label": "Result that will be kept" }) as HTMLTextAreaElement;
    let manual = false;
    const refresh = () => { if (!manual) result.value = parts.length ? combine() : mine; };
    const setManual = (value: boolean) => {
      manual = value;
      for (const row of partRows) (row as HTMLFieldSetElement).disabled = manual;
      automatic.hidden = !manual || !parts.length;
    };
    const automatic = h("button", { class: "link", hidden: true, onclick: () => confirmLeave(() => { setManual(false); refresh(); }) }, "Resume version choices and discard edits…");
    result.addEventListener("input", () => setManual(true));
    const partRows = parts.map((p, i) => h("fieldset", { class: "conflict-part" },
      h("legend", null, `Part ${i + 1}`),
      h("div", { class: "row split-boxes" },
        h("div", { class: "grow" }, h("div", { class: "muted small" }, "Workspace"), h("pre", { class: "preview small mine" }, p.mine || "(nothing)")),
        h("div", { class: "grow" }, h("div", { class: "muted small" }, "Notepad++"), h("pre", { class: "preview small theirs" }, p.theirs || "(nothing)"))),
      h("div", { class: "row", role: "radiogroup", "aria-label": `Part ${i + 1}` },
        ...[["mine", "Workspace"], ["theirs", "Notepad++"], ["both", "Both, workspace first"]].map(([v, l]) =>
          h("label", { class: "check" }, h("input", { type: "radio", name: `part-${d.id}-${i}`, checked: v === "mine", onchange: () => { pick[i] = v; refresh(); } }), " " + l)))));
    const keep = async (text: string) => {
      const r = await call("resolveConflict", { draftId: d.id, text, viewId: this.host.viewId() });
      if (!r.ok) { this.host.toast(r.error ?? "Not resolved", "failure"); return; }
      dlg.remove(); this.draft = null; await this.load();
    };
    const stale = h("div", { class: "banner warn hidden" }, "Notepad++ saved again while you were comparing. ",
      h("button", { class: "link", onclick: () => { const restart = () => { dlg.remove(); this.resolveConflict(); }; if (manual) confirmLeave(restart); else restart(); } }, "Compare again"), " (your typed result above is kept until you do).");
    const dlg = modal("Two versions of this draft", h("div", null,
      h("p", null, "The draft changed here and in Notepad++. Nothing was sent. Both versions are kept in the draft history whatever you choose."),
      !info?.hasBase && h("p", { class: "muted small" }, "The last shared version is not known, so every difference is shown as a choice."),
      stale,
      h("div", { class: "row split-boxes" }, box("Workspace version", mine), box("Notepad++ version", theirs)),
      ...partRows,
      h("strong", null, parts.length ? "Result (typing pauses version choices)" : "Result (edit by hand)"), result, automatic,
      h("div", { class: "actions" },
        h("button", { onclick: () => keep(mine) }, "Keep workspace version"),
        h("button", { onclick: () => keep(theirs) }, "Keep Notepad++ version"),
        h("button", { class: "primary", onclick: () => keep(result.value) }, parts.length ? "Keep result" : "Keep edited text"))),
      { wide: true, dirty: () => manual });
    dlg.classList.add("conflict");
    refresh();
    const stopWatch = on("state", async () => {
      if (!dlg.isConnected) { stopWatch(); return; }
      const now = (await call<any>("draftConflict", { draftId: d.id })).data;
      if (now && now.theirs !== theirs) stale.classList.remove("hidden");
    });
  }

  setMirror(on: boolean) {
    if (on === this.mirror) return;
    this.mirror = on;
    this.view.dispatch({ effects: this.lock.reconfigure(on ? [EditorState.readOnly.of(true), EditorView.editable.of(false)] : []) });
    this.el.classList.toggle("read-only", on);
    this.moreBtn.disabled = on;
    this.setStatus(on ? "Mirror · read-only. Take control to write." : "Ready");
    this.updateSendState();
  }

  private checkpointMs = 1500;

  private configuration() {
    return [
      this.wrap.reconfigure(this.applied.wrap ? EditorView.lineWrapping : []),
      this.font.reconfigure(fontTheme(this.applied.fontSize)),
      this.help.reconfigure(this.placeholder()),
      this.lock.reconfigure(this.mirror ? [EditorState.readOnly.of(true), EditorView.editable.of(false)] : []),
    ];
  }

  applySettings(opts: { wrap: boolean; fontSize: number; checkpointSeconds?: number; ctrlEnter?: boolean; grammar?: boolean }) {
    if (opts.checkpointSeconds && opts.checkpointSeconds > 0) this.checkpointMs = Math.min(60000, Math.max(300, opts.checkpointSeconds * 1000));
    const grammar = opts.grammar !== false;
    if (grammar !== this.grammarOn) {
      this.grammarOn = grammar;
      this.view.dispatch({ effects: this.spell.reconfigure(EditorView.contentAttributes.of({ spellcheck: grammar ? "false" : "true" })) });
      refreshIssues(this.view);
    }
    if (opts.wrap === this.applied.wrap && opts.fontSize === this.applied.fontSize && this.ctrlEnter === !!opts.ctrlEnter) return;
    this.ctrlEnter = !!opts.ctrlEnter;
    this.applied = { ...opts };
    this.view.dispatch({ effects: this.configuration() });
    this.updateSendState();
  }
  focus() { this.view.focus(); }
  private grammarOn = true;

  private async openRecipes() {
    if (this.mirror) { this.host.toast("This view is a live mirror. Take control to write.", "warn"); return; }
    const r = await call<{ id: string; label: string; text: string }[]>("recipes");
    const list = r.ok && Array.isArray(r.data) ? r.data : [];
    const current = this.view.state.doc.toString().trim();
    openMenu(this.recipesBtn, [
      { heading: "Insert a recipe" },
      ...list.map((x) => ({ label: x.label, detail: x.text.length > 70 ? x.text.slice(0, 67) + "…" : x.text, onClick: () => this.useRecipe(x.text) })),
      !list.length && { heading: "No recipes yet" },
      "sep",
      { label: "Save this message as a recipe", onClick: async () => {
        if (!current) { this.host.toast("Type the message first, then save it as a recipe.", "warn"); return; }
        const s = await call("recipes.save", { text: current });
        this.host.toast(s.ok ? s.message ?? "Saved as a recipe." : s.error ?? "Not saved.", s.ok ? "success" : "warn");
      } },
      list.length > 0 && { label: "Manage recipes…", onClick: () => this.manageRecipes(list) },
    ]);
  }

  private useRecipe(text: string) {
    const doc = this.view.state.doc.toString();
    if (!doc.trim()) this.view.dispatch({ changes: { from: 0, to: doc.length, insert: text }, selection: { anchor: text.length }, userEvent: "input.recipe" });
    else this.insert((/\s$/.test(doc.slice(0, this.view.state.selection.main.from)) || !this.view.state.selection.main.from ? "" : " ") + text);
    this.focus();
  }

  private manageRecipes(list: { id: string; label: string; text: string }[]) {
    const rows = h("div", { class: "list recipes-list" });
    let current = list.slice();
    const draw = () => {
      clear(rows);
      if (!current.length) rows.append(h("p", { class: "muted" }, "No recipes. Save one from the Recipes menu."));
      for (const x of current) rows.append(h("div", { class: "row" }, h("div", { class: "grow" }, h("strong", null, x.label), h("div", { class: "muted small", dir: "auto" }, x.text)),
        h("button", { class: "danger-text", "aria-label": "Delete recipe " + x.label, onclick: async () => {
          const d = await call("recipes.delete", { id: x.id });
          if (!d.ok) { this.host.toast(d.error ?? "Not deleted.", "failure"); return; }
          current = current.filter((y) => y.id !== x.id);
          draw();
          this.host.toastAction(`Deleted recipe "${x.label}".`, "Undo", async () => {
            const back = await call("recipes.save", { label: x.label, text: x.text });
            if (!back.ok) { this.host.toast(back.error ?? "The recipe was not restored.", "failure"); return; }
            current = [...current, { ...x, id: back.resultId ?? x.id }];
            if (rows.isConnected) draw();
            else this.host.toast("Recipe restored.", "success");
          });
        } }, "Delete")));
    };
    draw();
    modal("Recipes", rows);
  }
  insert(text: string) {
    if (this.mirror) { this.host.toast("This view is a live mirror. Take control to write.", "warn"); return; }
    const sel = this.view.state.selection.main;
    this.view.dispatch({ changes: { from: sel.from, to: sel.to, insert: text }, selection: { anchor: sel.from + text.length }, scrollIntoView: true });
    this.focus();
  }
  quote(text: string) {
    const doc = this.view.state.doc.toString();
    const block = text.trim().split(/\r?\n/).map((l) => "> " + l).join("\n") + "\n\n";
    this.view.dispatch({ changes: { from: doc.length, insert: (doc && !doc.endsWith("\n") ? "\n\n" : "") + block }, selection: { anchor: doc.length + block.length + (doc && !doc.endsWith("\n") ? 2 : 0) }, scrollIntoView: true });
    this.focus();
  }
  selectedText() { const s = this.view.state.selection.main; return this.view.state.sliceDoc(s.from, s.to); }
  private hintTimer = 0;
  private flashHint(text: string) {
    clearTimeout(this.hintTimer);
    this.hint.textContent = text;
    this.live.textContent = text;
    this.hint.classList.add("flash");
    this.hintTimer = window.setTimeout(() => { this.hint.classList.remove("flash"); this.hint.textContent = ""; this.updateSendState(); }, 4000);
  }
  notify(text: string) { this.flashHint(text); }
  private updateIssueBadge() {
    const list = issueList(this.view);
    if (list.length === this.issueTotal) return;
    this.issueTotal = list.length;
    this.issueBadge.hidden = list.length === 0;
    this.issueBadge.textContent = list.length === 1 ? "1 issue" : `${list.length} issues`;
    this.issueBadge.setAttribute("aria-label", `${this.issueBadge.textContent}. Press F8 to go to the next one.`);
  }
  private issueMenu() {
    const list = issueList(this.view);
    const simple = list.filter((i) => i.kind === "spell" && i.fixes.length === 1).length;
    openMenu(this.issueBadge, [
      { heading: list.length === 1 ? "1 spelling or grammar issue" : `${list.length} spelling or grammar issues` },
      { label: "Go to next issue", key: "F8", onClick: () => { this.view.focus(); jumpIssue(this.view, 1); } },
      { label: "Go to previous issue", key: "Shift+F8", onClick: () => { this.view.focus(); jumpIssue(this.view, -1); } },
      simple ? { label: `Fix all spelling (${simple})`, detail: "only words with one suggestion", onClick: () => { const n = fixAllSpelling(this.view); this.view.focus(); this.flashHint(`Fixed ${n} ${n === 1 ? "word" : "words"} · Ctrl+Z to undo`); } } : null,
      "sep",
      { label: "Revise with AI…", key: "Ctrl+Shift+A", onClick: () => this.revise() },
    ]);
  }
  revise() {
    const text = this.view.state.doc.toString();
    if (!this.reviseAllowed) { this.host.toast("Revise with AI is not available in this session.", "warn"); return; }
    if (!text.trim()) { this.host.toast("Write your message first, then revise it.", "warn"); return; }
    if (this.mirror) { this.host.toast("This view is a live mirror. Take control to write.", "warn"); return; }
    openRevise({
      missionId: this.missionId, text, toast: (t, k) => this.host.toast(t, k), billed: this.host.billed?.() ?? false,
      apply: (next) => {
        this.view.dispatch({ changes: { from: 0, to: this.view.state.doc.length, insert: next }, selection: { anchor: next.length }, userEvent: "input.revise", scrollIntoView: true });
        this.focus();
        this.flashHint("Replaced with the revised text · Ctrl+Z to undo");
      },
    });
  }
  contextEntries(target: Element, x: number, y: number): MenuEntry[] {
    const entries: MenuEntry[] = [];
    if (target.closest(".cm-issue-spell, .cm-issue-grammar")) {
      const pos = this.view.posAtCoords({ x, y });
      const issue = pos == null ? null : issueAt(this.view, pos);
      if (issue) entries.push(...issueMenuEntries(this.view, issue), "sep");
    }
    if (this.view.state.doc.toString().trim() && !this.mirror && this.reviseAllowed) entries.push({ label: "Revise with AI", icon: "sparkle", detail: "fix wording, ask, improve", key: "Ctrl+Shift+A", onClick: () => this.revise() }, "sep");
    return entries;
  }
  selectAll() { this.view.dispatch({ selection: { anchor: 0, head: this.view.state.doc.length } }); this.focus(); }
  hasFocus() { return this.view.hasFocus; }
  dispose() {
    if (this.draft) this.pictures.set(this.draft.id, this.images);
    for (const [id, list] of this.pictures) keepImages(id, list);
    this.disposed = true; window.removeEventListener("resize", this.reveal); window.removeEventListener("beforeunload", this.flush); clearTimeout(this.statusTimer); this.save(false); this.offDraft(); this.view.destroy(); this.el.remove(); }
}

export function replaceText(e: InputEvent, view: EditorView): boolean {
  if (view.state.readOnly || e.isComposing) return false;
  const replacing = e.inputType === "insertReplacementText";
  if (!replacing && e.inputType !== "insertText") return false;
  const text = e.data ?? e.dataTransfer?.getData("text/plain") ?? null;
  const range = e.getTargetRanges?.()[0];
  if (text === null || !range) return false;
  let from: number, to: number;
  try { from = view.posAtDOM(range.startContainer, range.startOffset); to = view.posAtDOM(range.endContainer, range.endOffset); } catch { return false; }
  if (from > to) [from, to] = [to, from];
  const sel = view.state.selection.main;
  if (!replacing && (from === to || (from === sel.from && to === sel.to))) return false;
  e.preventDefault();
  view.dispatch({ changes: { from, to, insert: text }, selection: { anchor: from + text.length }, userEvent: "input.type", scrollIntoView: true });
  return true;
}

function fontTheme(size: number) {
  return EditorView.theme({ "&": { fontSize: `${size}px` }, ".cm-scroller": { fontFamily: "inherit", lineHeight: "1.5" } });
}

const FOCUSABLE = "summary, button:not(:disabled), [href], input:not(:disabled), select:not(:disabled), textarea:not(:disabled), [tabindex]:not([tabindex='-1'])";

function confirmLeave(onDiscard: () => void) {
  const dlg = modal("Discard your text?", h("div", null,
    h("p", null, "What you typed in this dialog will be lost."),
    h("div", { class: "actions" },
      h("button", { class: "primary", onclick: () => dlg.remove() }, "Keep editing"),
      h("button", { class: "danger", onclick: () => { dlg.remove(); onDiscard(); } }, "Discard text"))));
}

export function modal(title: string, body: Node, opts: { wide?: boolean; busy?: () => boolean; onClose?: () => void; dirty?: () => boolean; onDiscard?: () => void } = {}): HTMLDivElement {
  const opener = document.activeElement as HTMLElement | null;
  const openerKey = opener?.dataset?.fk;
  const close = () => {
    const a = document.activeElement as HTMLElement | null;
    if (a && box.contains(a)) a.blur();
    dlg.remove();
    opts.onClose?.();
  };
  const requestClose = (fromBackdrop = false) => {
    if (opts.busy?.()) return;
    if (!opts.dirty?.()) { close(); return; }
    if (!fromBackdrop) confirmLeave(() => { opts.onDiscard?.(); close(); });
  };
  const box = h("div", { class: "modal" + (opts.wide ? " wide" : ""), role: "dialog", "aria-modal": "true", "aria-label": title },
    h("div", { class: "modal-head" }, h("h2", null, title), h("button", { class: "icon", onclick: () => requestClose(), "aria-label": "Close" }, "×")),
    h("div", { class: "modal-body" }, body));
  const dlg = h("div", { class: "modal-backdrop", onmousedown: (e: MouseEvent) => { if (e.target === dlg) requestClose(true); } }, box);
  dlg.addEventListener("keydown", (e) => {
    if (e.key !== "Tab") return;
    const items = [...box.querySelectorAll<HTMLElement>(FOCUSABLE)].filter((x) => x.getClientRects().length > 0 && x.checkVisibility());
    if (!items.length) { e.preventDefault(); return; }
    const first = items[0], last = items[items.length - 1];
    if (e.shiftKey && (document.activeElement === first || !box.contains(document.activeElement))) { last.focus(); e.preventDefault(); }
    else if (!e.shiftKey && (document.activeElement === last || !box.contains(document.activeElement))) { first.focus(); e.preventDefault(); }
  });
  const nativeRemove = dlg.remove.bind(dlg);
  dlg.remove = () => {
    if (!dlg.isConnected) return;
    nativeRemove();
    const back = opener?.isConnected ? opener : openerKey ? document.querySelector<HTMLElement>(`[data-fk="${CSS.escape(openerKey)}"]`) : null;
    back?.focus();
  };
  (dlg as any).close = close;
  (dlg as any).requestClose = requestClose;
  document.body.appendChild(dlg);
  const first = dlg.querySelector<HTMLElement>("input, textarea, select, button.primary") ?? box.querySelector<HTMLElement>(FOCUSABLE);
  first?.focus();
  return dlg;
}

