import { StateEffect, StateField, type EditorState, type Transaction, type Range } from "@codemirror/state";
import { EditorView, Decoration, WidgetType, ViewPlugin, type ViewUpdate, type DecorationSet } from "@codemirror/view";
import { h, openMenu } from "./dom";
import { call } from "./bridge";

export type Phrase = { text: string; count: number };

export const assistConfig = { phrases: true, grammar: true };
export const grammarBinary = { url: "harper.wasm" };
let phraseList: Phrase[] = [];

export function setPhrases(list: Phrase[] | null | undefined) {
  phraseList = (list ?? []).filter((p) => p && typeof p.text === "string" && p.text.trim()).slice(0, 400);
}

export async function loadPhrases() {
  const r = await call<Phrase[]>("phrases");
  if (r.ok) setPhrases(r.data);
}

export function sentenceFragment(before: string): string {
  const cut = Math.max(before.lastIndexOf("\n"), ...[". ", "! ", "? "].map((m) => { const i = before.lastIndexOf(m); return i < 0 ? -1 : i + 1; }));
  return before.slice(cut + 1).replace(/^\s+/, "");
}

export function suggestPhrase(list: Phrase[], before: string): string | null {
  const frag = sentenceFragment(before);
  if (frag.split(/\s+/).filter(Boolean).length < 2) return null;
  const low = frag.toLowerCase().replace(/\s+/g, " ");
  const matches = list.filter((p) => p.text.length > low.length && p.text.toLowerCase().startsWith(low));
  if (!matches.length) return null;
  matches.sort((a, b) => b.count - a.count || a.text.length - b.text.length);
  let best = matches[0];
  const longer = matches.filter((p) => p !== best && p.text.toLowerCase().startsWith(best.text.toLowerCase() + " ") && p.count >= 2);
  if (longer.length) best = longer.sort((a, b) => b.count - a.count)[0];
  const rest = best.text.slice(low.length);
  return rest.trim() ? rest : null;
}

const setPhrase = StateEffect.define<{ pos: number; text: string } | null>();

class PhraseWidget extends WidgetType {
  constructor(readonly text: string) { super(); }
  eq(other: PhraseWidget) { return other.text === this.text; }
  toDOM() { return h("span", { class: "cm-phrase-ghost", "aria-hidden": "true" }, this.text, h("kbd", { class: "cm-ghost-key" }, "Tab")); }
  ignoreEvent() { return false; }
}

function atLineEnd(state: EditorState, pos: number) {
  return pos === state.doc.lineAt(pos).to;
}

function compute(tr: Transaction): { pos: number; text: string } | null {
  if (!assistConfig.phrases || !phraseList.length) return null;
  const sel = tr.state.selection.main;
  if (!sel.empty || !atLineEnd(tr.state, sel.head)) return null;
  const line = tr.state.doc.lineAt(sel.head);
  const startLine = Math.max(1, line.number - 3);
  const before = tr.state.doc.sliceString(tr.state.doc.line(startLine).from, sel.head);
  const text = suggestPhrase(phraseList, before);
  return text ? { pos: sel.head, text } : null;
}

export const phraseField = StateField.define<{ pos: number; text: string } | null>({
  create: () => null,
  update(value, tr) {
    for (const e of tr.effects) if (e.is(setPhrase)) return e.value;
    if (tr.docChanged) return tr.isUserEvent("input.type") ? compute(tr) : null;
    if (tr.selection) return null;
    return value;
  },
  provide: (f) => EditorView.decorations.from(f, (v) => v ? Decoration.set([Decoration.widget({ widget: new PhraseWidget(v.text), side: 1 }).range(v.pos)]) : Decoration.none),
});

export function acceptPhrase(view: EditorView): boolean {
  const v = view.state.field(phraseField, false);
  const sel = view.state.selection.main;
  if (!v || !sel.empty || sel.head !== v.pos) return false;
  view.dispatch({ changes: { from: v.pos, insert: v.text }, selection: { anchor: v.pos + v.text.length }, effects: setPhrase.of(null), userEvent: "input.complete", scrollIntoView: true });
  return true;
}

export function dismissPhrase(view: EditorView): boolean {
  if (!view.state.field(phraseField, false)) return false;
  view.dispatch({ effects: setPhrase.of(null) });
  return true;
}

export type Issue = { from: number; to: number; message: string; kind: "spell" | "grammar"; fixes: { label: string; insert: string; from: number; to: number }[]; ignore?: () => void };

const setIssues = StateEffect.define<Issue[]>();

export const issueField = StateField.define<Issue[]>({
  create: () => [],
  update(value, tr) {
    for (const e of tr.effects) if (e.is(setIssues)) return e.value;
    if (!tr.docChanged || !value.length) return value;
    const out: Issue[] = [];
    for (const i of value) {
      if (tr.changes.touchesRange(i.from, i.to)) continue;
      const from = tr.changes.mapPos(i.from), to = tr.changes.mapPos(i.to);
      out.push({ ...i, from, to, fixes: i.fixes.map((f) => ({ ...f, from: tr.changes.mapPos(f.from), to: tr.changes.mapPos(f.to) })) });
    }
    return out;
  },
  provide: (f) => EditorView.decorations.from(f, (list): DecorationSet => {
    const ranges: Range<Decoration>[] = list.filter((i) => i.to > i.from).sort((a, b) => a.from - b.from)
      .map((i) => Decoration.mark({ class: i.kind === "spell" ? "cm-issue-spell" : "cm-issue-grammar", attributes: { title: i.message } }).range(i.from, i.to));
    return Decoration.set(ranges, true);
  }),
});

type Linter = { lint(text: string, o?: object): Promise<any[]>; ignoreLint(text: string, lint: any): Promise<void> };
let linter: Promise<Linter | null> | null = null;
export let grammarState: "idle" | "loading" | "ready" | "failed" = "idle";

async function loadLinter(): Promise<Linter | null> {
  grammarState = "loading";
  try {
    const harper = await import("harper.js");
    const binary = harper.createBinaryModuleFromUrl(grammarBinary.url, "slim" as any);
    const l = new harper.LocalLinter({ binary: binary as any }) as unknown as Linter & { setup(): Promise<void> };
    await l.setup();
    grammarState = "ready";
    return l;
  } catch (e) {
    grammarState = "failed";
    console.warn("Grammar check is unavailable", e);
    return null;
  }
}

export async function findIssues(text: string): Promise<Issue[]> {
  if (!assistConfig.grammar || !text.trim() || text.length > 20000) return [];
  linter ??= loadLinter();
  const l = await linter;
  if (!l) return [];
  const lints = await l.lint(text, { language: "markdown" });
  const out: Issue[] = [];
  for (const lint of lints) {
    const span = lint.span();
    const from = Math.max(0, Math.min(span.start, text.length)), to = Math.max(from, Math.min(span.end, text.length));
    const kind = /spell/i.test(lint.lint_kind()) ? "spell" : "grammar";
    const fixes = (lint.suggestions() as any[]).slice(0, 5).map((s) => {
      const k = s.kind(), r = s.get_replacement_text();
      return k === 1 ? { label: "Remove “" + text.slice(from, to) + "”", insert: "", from, to }
        : k === 2 ? { label: "Add “" + r + "”", insert: r, from: to, to }
        : { label: r || "(remove)", insert: r, from, to };
    });
    out.push({ from, to, message: lint.message(), kind, fixes, ignore: () => { void l.ignoreLint(text, lint); } });
  }
  return out;
}

export const grammarPlugin = ViewPlugin.fromClass(class {
  timer = 0;
  seq = 0;
  constructor(readonly view: EditorView) { this.schedule(); }
  update(u: ViewUpdate) { if (u.docChanged) this.schedule(); }
  schedule() {
    clearTimeout(this.timer);
    const n = ++this.seq;
    this.timer = window.setTimeout(async () => {
      const text = this.view.state.doc.toString();
      const issues = assistConfig.grammar ? await findIssues(text).catch(() => []) : [];
      if (n !== this.seq || this.view.state.doc.toString() !== text) return;
      this.view.dispatch({ effects: setIssues.of(issues) });
    }, 450);
  }
  destroy() { clearTimeout(this.timer); }
});

export function refreshIssues(view: EditorView) {
  view.plugin(grammarPlugin)?.schedule();
}

export function issueAt(view: EditorView, pos: number): Issue | null {
  return view.state.field(issueField, false)?.find((i) => pos >= i.from && pos <= i.to) ?? null;
}

export function showFixes(view: EditorView, issue: Issue, anchor: HTMLElement, at?: { x: number; y: number }) {
  openMenu(anchor, [
    { heading: issue.message },
    ...issue.fixes.map((f) => ({ label: f.label, onClick: () => { view.dispatch({ changes: { from: f.from, to: f.to, insert: f.insert }, userEvent: "input.fix" }); view.focus(); } })),
    "sep",
    { label: "Ignore", onClick: () => { issue.ignore?.(); view.dispatch({ effects: setIssues.of(view.state.field(issueField).filter((i) => i !== issue)) }); view.focus(); } },
  ], at);
}

export function fixAtCursor(view: EditorView): boolean {
  const pos = view.state.selection.main.head;
  const issue = issueAt(view, pos);
  if (!issue) return false;
  const c = view.coordsAtPos(issue.from);
  showFixes(view, issue, view.contentDOM, c ? { x: c.left, y: c.bottom + 2 } : undefined);
  return true;
}

export const issueClicks = EditorView.domEventHandlers({
  click(e, view) {
    const pos = view.posAtCoords({ x: e.clientX, y: e.clientY });
    if (pos == null) return false;
    const issue = issueAt(view, pos);
    if (!issue || !(e.target as HTMLElement)?.closest?.(".cm-issue-spell, .cm-issue-grammar")) return false;
    showFixes(view, issue, view.contentDOM, { x: e.clientX, y: e.clientY + 6 });
    return false;
  },
});
