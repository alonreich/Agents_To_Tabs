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
