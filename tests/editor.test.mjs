import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { createRequire } from "node:module";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import { runInNewContext } from "node:vm";

const entry = new URL("../web/src/main.ts", import.meta.url);
const require = createRequire(entry);
const { buildSync } = require("esbuild");
const { EditorState } = require("@codemirror/state");
const bundle = buildSync({
  stdin: {
    contents: readFileSync(entry, "utf8") + `
      export { PromptEditor, panes, smartClose, localCommand, renderTitleRow, openFinder };
      export function seed(state: any) { S = state; }
    `,
    loader: "ts",
    resolveDir: fileURLToPath(new URL(".", entry)),
  },
  bundle: true, write: false, platform: "node", packages: "external", format: "cjs",
}).outputFiles[0].text;

class Element extends EventTarget {
  children = [];
  dataset = {};
  style = { setProperty() {} };
  isConnected = true;
  remove() { this.isConnected = false; }
  focus() {}
  removeAttribute(key) { delete this[key]; }
  querySelectorAll() { return []; }
  querySelector(selector) { return this.find(el => "#" + el.id === selector) ?? null; }
  find(predicate) {
    if (predicate(this)) return this;
    for (const child of this.children) {
      const found = child.find?.(predicate);
      if (found) return found;
    }
  }
  classList = { toggle() {}, contains() { return false; } };
  get firstChild() { return this.children[0]; }
  append(...items) { this.children.push(...items); }
  appendChild(item) { this.append(item); return item; }
  removeChild(item) { this.children.splice(this.children.indexOf(item), 1); }
  setAttribute(key, value) { this[key] = value; }
  click() { this.dispatchEvent(new Event("click")); }
}

function workspace(saveOk = true, respond = () => {}) {
  const requests = [];
  const drafts = [
    { id: "main", kind: "main", text: "old", revision: 1, caret: 0 },
    { id: "other", kind: "recovered", text: "other", revision: 1, caret: 0 },
  ];
  const webview = new EventTarget();
  const emit = data => webview.dispatchEvent(new MessageEvent("message", { data }));
  webview.postMessage = ({ id, name, args }) => {
    requests.push({ name, args });
    const response = { t: "res", id, ok: true };
    if (name === "queryClose") response.data = { needsChoice: false };
    if (name === "drafts") response.data = structuredClone(drafts);
    if (name === "saveDraft") {
      if (saveOk) {
        const d = drafts.find(item => item.id === args.draftId);
        d.text = args.text;
        d.revision++;
        response.data = structuredClone(d);
      } else Object.assign(response, { ok: false, error: "Storage unavailable" });
    }
    respond(name, args, response);
    queueMicrotask(() => emit(response));
  };
  const window = Object.assign(new EventTarget(), { chrome: { webview }, innerWidth: 1000, setTimeout: cb => setImmediate(cb) });
  const document = Object.assign(new EventTarget(), {
    body: new Element(), createElement: () => new Element(), createTextNode: String,
    getElementById: () => new Element(), querySelector: () => null,
  });
  const module = { exports: {} };
  runInNewContext(bundle, {
    require, module, window, document, console, Node: Element, TextDecoder, innerWidth: 1000,
    setInterval: () => 0, clearTimeout: clearImmediate, requestAnimationFrame: cb => cb(), matchMedia: () => new EventTarget(),
  });
  const { PromptEditor, panes, smartClose } = module.exports;
  const view = {
    setState(state) { this.state = state; }, focus() {},
    state: EditorState.create({ doc: "typed just now" }), scrollDOM: { scrollTop: 0 },
    dispatch(spec) { this.state = this.state.update(spec).state; },
  };
  const editor = Object.assign(Object.create(PromptEditor.prototype), {
    drafts: structuredClone(drafts), draft: { ...drafts[0] }, saveChain: Promise.resolve(),
    initialState: EditorState.create(), states: new Map(), pictures: new Map(), loadNumber: 0,
    configuration: () => [], saveLater: { cancel() {} }, updateSendState() {}, count: new Element(), imageRow: new Element(),
    saveSeq: 0, appliedSeq: 0, view, missionId: "m", images: [],
    status: new Element(), moreBtn: new Element(), draftTabs: new Element(),
    host: { viewId: () => "tab", toastAction() {}, toast() {} },
  });
  panes.set("tab", { editor, viewId: "tab", missionId: "m" });
  editor.renderDraftTabs();
  return { editor, requests, drafts, emit, smartClose, document, app: module.exports };
}

const settle = () => new Promise(resolve => setImmediate(resolve));

test("QA #4 switching drafts saves the outgoing text", async () => {
  const { editor, drafts } = workspace();
  editor.draftTabs.children[1].click();
  await settle();
  assert.equal(drafts[0].text, "typed just now");
  assert.equal(editor.view.state.doc.toString(), "other");
});

test("QA #6 a rejected save cannot acknowledge a successful flush", async () => {
  const { emit, requests } = workspace(false);
  emit({ t: "flushDrafts", token: "exit" });
  await settle();
  assert.ok(requests.some(x => x.name === "saveDraft"));
  assert.equal(requests.some(x => x.name === "drafts.flushed" && x.args.token === "exit" && x.args.ok !== false), false);
});

test("QA #5 closing an idle tab saves before the host removes the view", async () => {
  const { smartClose, requests, drafts } = workspace();
  await smartClose("tab");
  const names = requests.map(x => x.name);
  assert.ok(names.includes("close"));
  assert.ok(names.includes("saveDraft") && names.indexOf("saveDraft") < names.indexOf("close"), names.join(", "));
  assert.equal(drafts[0].text, "typed just now");
});

test("QA #18 switching back shows the last saved revision", async () => {
  const { editor, drafts } = workspace();
  assert.equal(await editor.save(true), true);
  assert.equal(drafts[0].text, "typed just now");
  editor.draftTabs.children[1].click();
  await settle();
  editor.draftTabs.children[0].click();
  await settle();
  assert.equal(editor.view.state.doc.toString(), "typed just now");
});

function permissions(simpleMode) {
  const { document, app } = workspace();
  const tab = { viewId: "tab", missionId: "m", mode: "Project", status: "Open", priority: "Normal", state: "Ready", fullPath: "project" };
  app.seed({ tabs: [tab], settings: { simpleMode } });
  const title = new Element();
  app.renderTitleRow({ title, side: new Element(), viewId: tab.viewId }, tab);
  let opened = false;
  document.querySelector = selector => {
    const key = selector.match(/^\[data-fk="([^"]+)"\]$/)?.[1];
    const button = key && title.find(el => el.dataset.fk === key);
    if (button) button.click = () => { opened = true; };
    return button ?? null;
  };
  const handled = app.localCommand(tab.viewId, "/permissions");
  return { handled, opened };
}

test("QA #38 simple mode does not swallow the permissions command", () => {
  const { handled, opened } = permissions(true);
  assert.ok(!handled || opened, "No mode picker was opened for the handled command.");
});

test("advanced mode dispatches the permissions command to the visible control", () => {
  assert.deepEqual(permissions(false), { handled: true, opened: true });
});

async function restoreFromFinder(owner) {
  const other = { id: "b", alias: "Receiver" };
  const state = { activeAccountId: "a", tabs: [], accounts: [{ id: "a", alias: "Source" }, other] };
  const item = { id: "removed", title: "Archived", accountId: owner, accountAlias: state.accounts.find(a => a.id === owner).alias,
    kind: "mission", canResume: true, folder: "project", fullPath: "project", state: "Archived" };
  let opened = false;
  let restored = false;
  const { app, document, requests } = workspace(true, (name, args, response) => {
    if (name === "finder.search") response.data = { results: args.filter === "archived" ? [item] : [], unverified: 0 };
    if (name === "finder.open" || name === "accounts.switch") state.activeAccountId = args.accountId;
    if (name === "reopenMission") {
      if (state.activeAccountId !== owner) Object.assign(response, { ok: false, error: "Wrong account" });
      else restored = true;
    }
  });
  app.seed(state);
  app.openFinder(state, () => {}, () => { opened = true; });
  await settle();
  const body = document.body;
  body.find(el => el.children.includes("Removed sessions")).click();
  await settle();
  await settle();
  body.find(el => el.id === "finder-row-0").click();
  if (owner === other.id) body.find(el => el.children.includes("Switch to Receiver and open")).click();
  await settle();
  assert.ok(restored && opened, requests.map(x => x.name).join(", "));
}

test("QA #34 restore from Removed switches account before reopening", () => restoreFromFinder("b"));

test("restore from Removed opens a session on the active account", () => restoreFromFinder("a"));

test("flush stores the latest text and echoes the host token", async () => {
  const { emit, requests, drafts } = workspace();
  emit({ t: "flushDrafts", token: "switch" });
  await settle();
  assert.equal(drafts[0].text, "typed just now");
  assert.equal(requests.at(-1).name, "drafts.flushed");
  assert.equal(requests.at(-1).args.token, "switch");
});

test("failed save keeps the editor text for retry", async () => {
  const { editor, drafts } = workspace(false);
  assert.equal(await editor.save(false), false);
  assert.equal(editor.view.state.doc.toString(), "typed just now");
  assert.equal(drafts[0].text, "old");
});

test("QA #4 rejected save keeps the outgoing draft selected", async () => {
  const { editor } = workspace(false);
  editor.draftTabs.children[1].click();
  await settle();
  assert.equal(editor.view.state.doc.toString(), "typed just now");
  assert.equal(editor.draft.id, "main");
});

test("QA #5 closing preserves typing during the host check", async () => {
  const { editor, smartClose, requests, drafts } = workspace(true, name => {
    if (name === "queryClose") editor.view.dispatch({ changes: { from: 0, insert: "more " } });
  });
  await smartClose("tab");
  assert.ok(requests.some(x => x.name === "queryClose"));
  if (requests.some(x => x.name === "close")) assert.equal(drafts[0].text, "more typed just now");
  else assert.equal(editor.view.state.doc.toString(), "more typed just now");
});

test("QA #6 typing during a flush prevents a false acknowledgement", async () => {
  const { editor, emit, requests, drafts } = workspace(true, name => {
    if (name === "saveDraft" && editor.view.state.doc.toString() === "typed just now")
      editor.view.dispatch({ changes: { from: 0, insert: "more " } });
  });
  emit({ t: "flushDrafts", token: "exit" });
  await settle();
  const ack = requests.find(x => x.name === "drafts.flushed");
  assert.ok(ack);
  if (ack.args.ok !== false) assert.equal(drafts[0].text, "more typed just now");
});
