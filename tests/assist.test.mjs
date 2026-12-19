import assert from "node:assert/strict";
import { mkdirSync, writeFileSync, existsSync, readFileSync } from "node:fs";
import { createServer } from "node:http";
import { createRequire } from "node:module";
import { test } from "node:test";
import { fileURLToPath, pathToFileURL } from "node:url";

const web = new URL("../web/", import.meta.url);
const require = createRequire(new URL("package.json", web));
const { buildSync } = require("esbuild");
const cache = new URL("node_modules/.cache/assist-test/", web);
mkdirSync(cache, { recursive: true });
const out = new URL("assist.mjs", cache);
writeFileSync(out, buildSync({
  entryPoints: [fileURLToPath(new URL("src/assist.ts", web))],
  bundle: true, write: false, platform: "node", packages: "external", format: "esm",
}).outputFiles[0].text);
globalThis.window = globalThis;
const assist = await import(pathToFileURL(fileURLToPath(out)).href);
const wasm = new URL("../src/AgentsToTabs.App/wwwroot/harper.wasm", import.meta.url);

const learned = [
  { text: "Run the tests and fix any failures.", count: 4 },
  { text: "Run the tests and fix any failures. Then update the changelog.", count: 2 },
  { text: "Run the linter first.", count: 2 },
  { text: "Review the diff carefully please.", count: 3 },
];

test("a phrase is offered only after two typed words and keeps the typed casing", () => {
  assert.equal(assist.suggestPhrase(learned, "Run"), null);
  assert.equal(assist.suggestPhrase(learned, "run the t"), "ests and fix any failures. Then update the changelog.");
  assert.equal(assist.suggestPhrase(learned, "run the l"), "inter first.");
  assert.equal(assist.suggestPhrase(learned, "Done. Review the"), " diff carefully please.");
  assert.equal(assist.suggestPhrase(learned, "Something else entirely"), null);
  assert.equal(assist.suggestPhrase(learned, "Run the tests and fix any failures. Then update the changelog."), null);
});

test("the sentence fragment starts after the last sentence end or line break", () => {
  assert.equal(assist.sentenceFragment("First one. Second part"), "Second part");
  assert.equal(assist.sentenceFragment("Line one\n  next words"), "next words");
  assert.equal(assist.sentenceFragment("Is it? yes it is"), "yes it is");
});

test("grammar check finds spelling and grammar mistakes with fixes, offline on the CPU", { skip: !existsSync(wasm) && "run the web build first" }, async (t) => {
  const server = createServer((_, res) => { res.writeHead(200, { "content-type": "application/wasm" }); res.end(readFileSync(wasm)); });
  await new Promise((r) => server.listen(0, "127.0.0.1", r));
  t.after(() => server.close());
  assist.grammarBinary.url = `http://127.0.0.1:${server.address().port}/harper.wasm`;
  const text = "I has teh tests to run tomorow. Ünïcode 😀 tomorow";
  const issues = await assist.findIssues(text);
  const spelled = issues.filter((i) => i.kind === "spell").map((i) => text.slice(i.from, i.to));
  assert.deepEqual(spelled.filter((w) => /omorow/.test(w)), ["tomorow", "tomorow"]);
  const second = issues.filter((i) => text.slice(i.from, i.to) === "tomorow")[1];
  assert.equal(second.from, text.lastIndexOf("tomorow"));
  assert.ok(second.fixes.some((f) => f.insert === "tomorrow"));
  assert.ok(issues.some((i) => i.kind === "grammar" && text.slice(i.from, i.to) === "has"));
  assist.assistConfig.grammar = false;
  assert.deepEqual(await assist.findIssues(text), []);
  assist.assistConfig.grammar = true;
});

test("code-like text is found so it is never flagged or auto-corrected", () => {
  const text = "Open src/app/main.ts and run `npm tset` with --verbose, see myVariable, user_name, HTTP2, C:\\Temp\\x.log and https://example.org/teh";
  const ranges = assist.codeLikeRanges(text);
  const covered = (word) => { const i = text.indexOf(word); return ranges.some(([a, b]) => i < b && i + word.length > a); };
  for (const w of ["src/app/main.ts", "npm tset", "--verbose", "myVariable", "user_name", "HTTP2", "C:\\Temp\\x.log", "https://example.org/teh"]) assert.ok(covered(w), w);
  assert.ok(!covered("Open"));
  assert.ok(!covered("with"));
});

test("auto-correct fixes known typos, keeps casing and respects the dictionary", () => {
  assert.deepEqual(assist.autoCorrection("fix teh"), { from: 4, word: "teh", fix: "the" });
  assert.equal(assist.autoCorrection("Teh").fix, "The");
  assert.equal(assist.autoCorrection("TEH").fix, "THE");
  assert.equal(assist.autoCorrection("my_teh"), null);
  assert.equal(assist.autoCorrection("hello"), null);
  assist.setSpelling({ words: ["teh"] });
  assert.equal(assist.autoCorrection("teh"), null);
  assist.setSpelling({ words: [] });
});

test("rule names read as plain words and signatures ignore case", () => {
  assert.equal(assist.ruleLabel("SentenceCapitalization"), "Capital letter at the start of a sentence");
  assert.equal(assist.ruleLabel("SomeOtherRule"), "Some Other Rule");
  assert.equal(assist.issueSignature("Rule", " Foo "), assist.issueSignature("Rule", "foo"));
});

test("dictionary words, project words, ignored issues and turned-off rules hide underlines", { skip: !existsSync(wasm) && "run the web build first" }, async (t) => {
  const server = createServer((_, res) => { res.writeHead(200, { "content-type": "application/wasm" }); res.end(readFileSync(wasm)); });
  await new Promise((r) => server.listen(0, "127.0.0.1", r));
  t.after(() => server.close());
  assist.grammarBinary.url = `http://127.0.0.1:${server.address().port}/harper.wasm`;
  const text = "Plaese check the Zorblax module. i has tests.";
  const before = await assist.findIssues(text);
  const words = (list) => list.filter((i) => i.kind === "spell").map((i) => text.slice(i.from, i.to));
  assert.ok(words(before).includes("Zorblax"));
  assert.ok(before.every((i) => typeof i.rule === "string" && i.rule.length > 0));
  assist.setSpelling({ words: ["Zorblax"] });
  assert.ok(!words(await assist.findIssues(text)).includes("Zorblax"));
  assist.setSpelling({ words: [], projectWords: ["Zorblax"] });
  assert.ok(!words(await assist.findIssues(text)).includes("Zorblax"));
  assist.setSpelling({ projectWords: [] });
  const grammar = (await assist.findIssues(text)).find((i) => i.kind === "grammar");
  assert.ok(grammar, "a grammar issue is found");
  assist.setSpelling({ ignored: [assist.issueSignature(grammar.rule, grammar.text)] });
  assert.ok(!(await assist.findIssues(text)).some((i) => i.rule === grammar.rule && i.from === grammar.from));
  assist.setSpelling({ ignored: [], disabledRules: [grammar.rule] });
  assert.ok(!(await assist.findIssues(text)).some((i) => i.rule === grammar.rule));
  const rules = await assist.grammarRules();
  assert.ok(rules.length > 10);
  assert.equal(rules.find((r) => r.name === grammar.rule)?.on, false);
  assist.setSpelling({ disabledRules: [] });
  assert.ok((await assist.findIssues(text)).some((i) => i.rule === grammar.rule));
  assert.ok(!rules.some((r) => r.name === assist.SPELL_RULE), "spelling is not offered as a rule");
  assert.ok(rules.some((r) => assist.COMMON_RULES[r.name]), "common rules exist in the engine");
  assist.setSpelling({ disabledRules: [assist.SPELL_RULE] });
  assert.ok(words(await assist.findIssues(text)).includes("Zorblax"), "a stored SpellCheck entry never turns spelling off");
  assist.setSpelling({ disabledRules: [] });
  assert.ok(!(await assist.findIssues("Run `npm tset` in src/foo_bar.ts now.")).some((i) => i.kind === "spell"));
});

test("auto-correct leaves real words alone and spelling tips use plain quotes", () => {
  for (const w of ["wont", "cant", "whit", "im", "ive"]) assert.equal(assist.autoCorrection(`I ${w}`), null, w);
  assert.equal(assist.plainMessage("Did you mean `the`?"), "Did you mean “the”?");
});

test("the English variant decides whether colour is a spelling mistake", { skip: !existsSync(wasm) && "run the web build first" }, async (t) => {
  const server = createServer((_, res) => { res.writeHead(200, { "content-type": "application/wasm" }); res.end(readFileSync(wasm)); });
  await new Promise((r) => server.listen(0, "127.0.0.1", r));
  t.after(() => server.close());
  assist.grammarBinary.url = `http://127.0.0.1:${server.address().port}/harper.wasm`;
  const text = "The colour of the button is fine.";
  const spelled = async () => (await assist.findIssues(text)).filter((i) => i.kind === "spell").map((i) => text.slice(i.from, i.to));
  assist.setSpelling({ dialect: "american" });
  assert.ok((await spelled()).includes("colour"));
  assist.setSpelling({ dialect: "british" });
  assert.ok(!(await spelled()).includes("colour"));
  assert.ok((await assist.findIssues(text)).every((i) => !i.message.includes("`")));
  assist.setSpelling({ dialect: "american" });
});
