import { StateEffect, StateField, type EditorState, type Transaction, type Range } from "@codemirror/state";
import { EditorView, Decoration, WidgetType, ViewPlugin, type ViewUpdate, type DecorationSet } from "@codemirror/view";
import { h, openMenu, type MenuEntry } from "./dom";
import { isolateHistory } from "@codemirror/commands";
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

export type Fix = { label: string; insert: string; from: number; to: number };
export type Issue = { from: number; to: number; message: string; kind: "spell" | "grammar"; rule: string; text: string; fixes: Fix[]; ignore?: () => void };

export const spelling = { words: [] as string[], ignored: [] as string[], disabledRules: [] as string[], autoCorrect: true, projectWords: [] as string[] };

export function issueSignature(rule: string, text: string) { return rule + "\u0001" + text.trim().toLowerCase(); }

const CODE_LIKE = [
  /`[^`\n]*`/g,
  /\bhttps?:\/\/\S+/gi,
  /\b[\w.+-]+@[\w-]+\.[\w.-]+\b/g,
  /(?:[A-Za-z]:|[\w.@~+-]+)?(?:[\\/][\w.@$~+-]+)+[\\/]?/g,
  /(?:\.{1,2}[\\/]|~[\\/])[\w.\\/@$~+-]*/g,
  /\b[\w-]+\.(?:[a-z][a-z0-9]{0,6})\b/gi,
  /(?<![\w-])--?[a-zA-Z][\w-]*/g,
  /\b[a-z]+[A-Z][A-Za-z0-9]*\b/g,
  /\b[A-Z][a-z0-9]+[A-Z][A-Za-z0-9]*\b/g,
  /\b\w*_\w+\b/g,
  /\b[A-Za-z]*\d[A-Za-z\d]*\b/g,
  /\b[A-Z]{2,}\b/g,
  /[#$@%][\w-]+/g,
];

export function codeLikeRanges(text: string): [number, number][] {
  const out: [number, number][] = [];
  for (const re of CODE_LIKE) { re.lastIndex = 0; for (const m of text.matchAll(re)) if (m[0].length > 1) out.push([m.index!, m.index! + m[0].length]); }
  return out;
}

function overlapsCode(ranges: [number, number][], from: number, to: number) {
  return ranges.some(([a, b]) => from < b && to > a);
}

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
      .map((i) => Decoration.mark({ class: i.kind === "spell" ? "cm-issue-spell" : "cm-issue-grammar", attributes: { title: i.message + " · right-click for fixes" } }).range(i.from, i.to));
    return Decoration.set(ranges, true);
  }),
});

type Linter = {
  organizedLints(text: string, o?: object): Promise<Record<string, any[]>>;
  ignoreLint(text: string, lint: any): Promise<void>;
  importWords(words: string[]): Promise<void>;
  clearWords(): Promise<void>;
  setLintConfig(c: Record<string, boolean | null>): Promise<void>;
  getLintConfig(): Promise<Record<string, boolean | null>>;
  getLintDescriptions(): Promise<Record<string, string>>;
};
let linter: Promise<Linter | null> | null = null;
let appliedKey = "";
let applying: Promise<void> = Promise.resolve();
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

function getLinter() { return linter ??= loadLinter(); }

export function retryGrammar() { if (grammarState === "failed") { linter = null; grammarState = "idle"; } }

export const SPELL_RULE = "SpellCheck";

export const COMMON_RULES: Record<string, string> = {
  SentenceCapitalization: "Capital letter at the start of a sentence",
  RepeatedWords: "The same word twice in a row",
  LongSentences: "Very long sentences",
  Spaces: "Extra spaces between words",
  AnA: "“a” or “an” before a word",
  UnclosedQuotes: "Quotes that are never closed",
  CorrectNumberSuffix: "Number endings like 1st, 2nd, 3rd",
  ExpandTimeShorthands: "Short time forms like 5hrs",
  Dashes: "Hyphens used as dashes",
  EllipsisLength: "Dots that should be an ellipsis (…)",
};

async function syncLinter(l: Linter) {
  const words = [...new Set([...spelling.words, ...spelling.projectWords])];
  const key = JSON.stringify([words, spelling.disabledRules]);
  if (key === appliedKey) return;
  appliedKey = key;
  await l.clearWords();
  if (words.length) await l.importWords(words);
  const config = await l.getLintConfig();
  const off = new Set(spelling.disabledRules.filter((r) => r !== SPELL_RULE));
  const next: Record<string, boolean | null> = {};
  for (const name of Object.keys(config)) next[name] = off.has(name) ? false : null;
  await l.setLintConfig(next);
}

export function setSpelling(p: Partial<typeof spelling>) {
  Object.assign(spelling, p);
}

export async function grammarRules(): Promise<{ name: string; description: string; on: boolean }[]> {
  const l = await getLinter();
  if (!l) return [];
  const all = await l.getLintDescriptions();
  const off = new Set(spelling.disabledRules);
  return Object.entries(all).filter(([name]) => name !== SPELL_RULE).map(([name, description]) => ({ name, description: String(description ?? ""), on: !off.has(name) }))
    .sort((a, b) => a.name.localeCompare(b.name));
}

export function ruleLabel(name: string) {
  return COMMON_RULES[name] ?? name.replace(/([a-z0-9])([A-Z])/g, "$1 $2").replace(/_/g, " ");
}

export async function findIssues(text: string): Promise<Issue[]> {
  if (!assistConfig.grammar || !text.trim() || text.length > 20000) return [];
  const l = await getLinter();
  if (!l) return [];
  applying = applying.then(() => syncLinter(l)).catch(() => {});
  await applying;
  const organized = await l.organizedLints(text, { language: "markdown" });
  const code = codeLikeRanges(text);
  const ignored = new Set(spelling.ignored);
  const dictionary = new Set([...spelling.words, ...spelling.projectWords].map((w) => w.toLowerCase()));
  const out: Issue[] = [];
  for (const [rule, lints] of Object.entries(organized)) {
    for (const lint of lints) {
      const span = lint.span();
      const from = Math.max(0, Math.min(span.start, text.length)), to = Math.max(from, Math.min(span.end, text.length));
      const problem = text.slice(from, to);
      const kind = /spell/i.test(lint.lint_kind()) ? "spell" : "grammar";
      if (overlapsCode(code, from, to)) continue;
      if (ignored.has(issueSignature(rule, problem))) continue;
      if (kind === "spell" && dictionary.has(problem.trim().toLowerCase())) continue;
      const fixes = (lint.suggestions() as any[]).slice(0, 5).map((s): Fix => {
        const k = s.kind(), r = s.get_replacement_text();
        return k === 1 ? { label: "Remove “" + problem + "”", insert: "", from, to }
          : k === 2 ? { label: "Add “" + r + "”", insert: r, from: to, to }
          : { label: r || "(remove)", insert: r, from, to };
      });
      out.push({ from, to, message: lint.message(), kind, rule, text: problem, fixes, ignore: () => { void l.ignoreLint(text, lint); } });
    }
  }
  return out.sort((a, b) => a.from - b.from);
}

function hideTyping(issues: Issue[], view: EditorView): Issue[] {
  const sel = view.state.selection.main;
  if (!sel.empty || !view.hasFocus || !lastTyped(view)) return issues;
  return issues.filter((i) => !(i.kind === "spell" && i.to === sel.head));
}

const typedAt = new WeakMap<EditorView, number>();
function lastTyped(view: EditorView) { return Date.now() - (typedAt.get(view) ?? 0) < 1500; }

export const grammarPlugin = ViewPlugin.fromClass(class {
  timer = 0;
  seq = 0;
  all: Issue[] = [];
  constructor(readonly view: EditorView) { this.schedule(); }
  update(u: ViewUpdate) {
    if (u.docChanged) {
      if (u.transactions.some((t) => t.isUserEvent("input.type"))) typedAt.set(u.view, Date.now());
      this.schedule();
    } else if (u.selectionSet && this.all.length) {
      const shown = u.state.field(issueField, false)?.length ?? 0;
      const want = hideTyping(this.all, u.view);
      if (want.length !== shown) queueMicrotask(() => { if (this.view.state.doc.toString() === this.text) this.view.dispatch({ effects: setIssues.of(want) }); });
    }
  }
  text = "";
  schedule() {
    clearTimeout(this.timer);
    const n = ++this.seq;
    this.timer = window.setTimeout(async () => {
      const text = this.view.state.doc.toString();
      const issues = assistConfig.grammar ? await findIssues(text).catch(() => []) : [];
      if (n !== this.seq || this.view.state.doc.toString() !== text) return;
      this.all = issues;
      this.text = text;
      const shown = hideTyping(issues, this.view);
      this.view.dispatch({ effects: setIssues.of(shown) });
      if (shown.length < issues.length) window.setTimeout(() => {
        if (n === this.seq && this.view.state.doc.toString() === text) this.view.dispatch({ effects: setIssues.of(hideTyping(this.all, this.view)) });
      }, 1600);
    }, 450);
  }
  destroy() { clearTimeout(this.timer); }
});

export function refreshIssues(view: EditorView) {
  view.plugin(grammarPlugin)?.schedule();
}

export function refreshAllIssues() {
  appliedKey = "";
  for (const el of document.querySelectorAll<HTMLElement>(".cm-editor")) {
    const view = EditorView.findFromDOM(el);
    if (view) refreshIssues(view);
  }
}

export function issues(view: EditorView): Issue[] {
  return view.state.field(issueField, false) ?? [];
}

export function issueAt(view: EditorView, pos: number): Issue | null {
  return issues(view).find((i) => pos >= i.from && pos <= i.to) ?? null;
}

function applyFix(view: EditorView, f: Fix) {
  view.dispatch({ changes: { from: f.from, to: f.to, insert: f.insert }, userEvent: "input.fix", scrollIntoView: true });
}

function dropIssue(view: EditorView, issue: Issue) {
  view.dispatch({ effects: setIssues.of(issues(view).filter((i) => i !== issue)) });
}

export type SpellingHost = { addWord(word: string): void; ignoreEverywhere(signature: string): void; disableRule(rule: string): void; notify(text: string): void };
export const spellingHost: { current: SpellingHost | null } = { current: null };

export function issueMenuEntries(view: EditorView, issue: Issue): MenuEntry[] {
  const host = spellingHost.current;
  const word = issue.text.trim();
  const entries: MenuEntry[] = [{ heading: issue.message }];
  if (issue.fixes.length) entries.push(...issue.fixes.map((f, n) => ({ label: f.label, key: n === 0 && issue.fixes.length === 1 ? "Tab" : undefined, onClick: () => { applyFix(view, f); view.focus(); } })));
  else entries.push({ heading: "No suggestions" });
  entries.push("sep");
  if (issue.kind === "spell" && word && !/\s/.test(word) && word.length <= 64)
    entries.push({ label: "Add “" + word + "” to dictionary", onClick: () => { host?.addWord(word); dropIssue(view, issue); view.focus(); } });
  entries.push({ label: "Ignore here", detail: "this message only", onClick: () => { issue.ignore?.(); dropIssue(view, issue); view.focus(); } });
  if (issue.kind === "grammar") {
    entries.push({ label: "Ignore everywhere", onClick: () => { host?.ignoreEverywhere(issueSignature(issue.rule, issue.text)); dropIssue(view, issue); view.focus(); } });
    entries.push({ label: "Turn off this rule", detail: ruleLabel(issue.rule), onClick: () => { host?.disableRule(issue.rule); dropIssue(view, issue); view.focus(); } });
  }
  return entries;
}

export function showFixes(view: EditorView, issue: Issue, anchor: HTMLElement, at?: { x: number; y: number }) {
  openMenu(anchor, issueMenuEntries(view, issue), at);
}

export function fixAtCursor(view: EditorView): boolean {
  const pos = view.state.selection.main.head;
  const issue = issueAt(view, pos);
  if (!issue) return false;
  const c = view.coordsAtPos(issue.from);
  showFixes(view, issue, view.contentDOM, c ? { x: c.left, y: c.bottom + 2 } : undefined);
  return true;
}

export function singleFixAtCursor(view: EditorView): boolean {
  const sel = view.state.selection.main;
  if (!sel.empty) return false;
  const issue = issueAt(view, sel.head);
  if (!issue || issue.fixes.length !== 1) return false;
  applyFix(view, issue.fixes[0]);
  spellingHost.current?.notify(`Fixed “${issue.text}” → “${issue.fixes[0].insert || "(removed)"}” · Ctrl+Z to undo`);
  return true;
}

export function jumpIssue(view: EditorView, dir: 1 | -1): boolean {
  const list = issues(view);
  if (!list.length) return false;
  const pos = view.state.selection.main.head;
  const target = dir > 0 ? list.find((i) => i.from > pos) ?? list[0] : [...list].reverse().find((i) => i.to < pos) ?? list[list.length - 1];
  view.dispatch({ selection: { anchor: target.from, head: target.to }, scrollIntoView: true });
  const c = view.coordsAtPos(target.from);
  showFixes(view, target, view.contentDOM, c ? { x: c.left, y: c.bottom + 2 } : undefined);
  return true;
}

export function fixAllSpelling(view: EditorView): number {
  const list = issues(view).filter((i) => i.kind === "spell" && i.fixes.length === 1);
  if (!list.length) return 0;
  view.dispatch({ changes: list.map((i) => ({ from: i.fixes[0].from, to: i.fixes[0].to, insert: i.fixes[0].insert })), userEvent: "input.fix", scrollIntoView: true });
  return list.length;
}

export const TYPOS: Record<string, string> = {
  teh: "the", hte: "the", adn: "and", nad: "and", taht: "that", thsi: "this", tihs: "this", wiht: "with", whit: "with", becuase: "because", becasue: "because",
  recieve: "receive", recieved: "received", seperate: "separate", definately: "definitely", occured: "occurred", untill: "until", wich: "which", whcih: "which",
  thier: "their", freind: "friend", beleive: "believe", acheive: "achieve", accross: "across", adress: "address", arguement: "argument", begining: "beginning",
  calender: "calendar", commited: "committed", concious: "conscious", enviroment: "environment", existant: "existent", explaination: "explanation", foward: "forward",
  goverment: "government", happend: "happened", immediatly: "immediately", independant: "independent", knowlege: "knowledge", lenght: "length", neccessary: "necessary",
  necesary: "necessary", noticable: "noticeable", occassion: "occasion", paramter: "parameter", parmeter: "parameter", persistant: "persistent", posible: "possible",
  prefered: "preferred", probaly: "probably", propery: "property", publically: "publicly", realy: "really", refered: "referred", relevent: "relevant", reponse: "response",
  responce: "response", sucess: "success", succesful: "successful", successfull: "successful", suprise: "surprise", tommorow: "tomorrow", tomorow: "tomorrow",
  truely: "truly", wierd: "weird", writting: "writing", alot: "a lot", dont: "don't", doesnt: "doesn't", didnt: "didn't", cant: "can't", wont: "won't", isnt: "isn't",
  wasnt: "wasn't", shouldnt: "shouldn't", couldnt: "couldn't", wouldnt: "wouldn't", im: "I'm", ive: "I've", thats: "that's", whats: "what's", funtion: "function",
  fucntion: "function", retrun: "return", reutrn: "return", lenth: "length", widht: "width", heigth: "height", flase: "false", ture: "true", improt: "import",
};

export function autoCorrection(before: string): { from: number; word: string; fix: string } | null {
  const m = /(^|[^\w'’-])([A-Za-z][A-Za-z']*)$/.exec(before);
  if (!m) return null;
  const word = m[2];
  const lower = word.toLowerCase();
  const target = TYPOS[lower];
  if (!target || spelling.words.some((w) => w.toLowerCase() === lower)) return null;
  const fix = word === word.toUpperCase() && word.length > 1 ? target.toUpperCase() : word[0] === word[0].toUpperCase() ? target[0].toUpperCase() + target.slice(1) : target;
  return { from: before.length - word.length, word, fix };
}

export function autoCorrectInput(onCorrect: (word: string, fix: string) => void) {
  return EditorView.inputHandler.of((view, from, to, text) => {
    if (!spelling.autoCorrect || !assistConfig.grammar || !/^[\s.,;:!?)]$/.test(text) || from !== to || view.composing) return false;
    const line = view.state.doc.lineAt(from);
    const before = view.state.doc.sliceString(line.from, from);
    const ticks = (before.match(/`/g) ?? []).length;
    if (ticks % 2 === 1) return false;
    const hit = autoCorrection(before);
    if (!hit) return false;
    const start = line.from + hit.from;
    if (overlapsCode(codeLikeRanges(before + text), hit.from, hit.from + hit.word.length)) return false;
    view.dispatch({ changes: { from, to, insert: text }, selection: { anchor: from + text.length }, userEvent: "input.type" });
    view.dispatch({ changes: { from: start, to: start + hit.word.length, insert: hit.fix }, userEvent: "input.autocorrect", annotations: isolateHistory.of("full") });
    onCorrect(hit.word, hit.fix);
    return true;
  });
}

export const issueClicks = EditorView.domEventHandlers({
  mousedown(e) { if (e.button === 2 && (e.target as HTMLElement)?.closest?.(".cm-issue-spell, .cm-issue-grammar")) e.preventDefault(); return false; },
});
