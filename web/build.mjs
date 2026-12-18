import * as esbuild from "esbuild";
import { copyFileSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const out = join(here, "..", "src", "AgentsToTabs.App", "wwwroot");
mkdirSync(out, { recursive: true });

await esbuild.build({
  entryPoints: { app: join(here, "src", "main.ts"), diff: join(here, "src", "diffpage.ts") },
  bundle: true,
  format: "iife",
  target: "es2022",
  minify: process.argv.includes("--release"),
  sourcemap: !process.argv.includes("--release"),
  outdir: out,
  legalComments: "linked",
  logLevel: "info",
  plugins: [{ name: "no-node-fs", setup(b) {
    b.onResolve({ filter: /^fs$/ }, () => ({ path: "fs", namespace: "no-node-fs" }));
    b.onLoad({ filter: /.*/, namespace: "no-node-fs" }, () => ({ contents: "export default {}; export function readFile(_p, cb) { cb(new Error('No file system in the browser')); }", loader: "js" }));
  } }],
});

const css = [
  readFileSync(join(here, "node_modules", "@xterm", "xterm", "css", "xterm.css"), "utf8"),
  readFileSync(join(here, "src", "styles.css"), "utf8"),
].join("\n");
writeFileSync(join(out, "app.css"), css);
for (const f of ["index.html", "diff.html"]) copyFileSync(join(here, "src", f), join(out, f));
copyFileSync(join(here, "..", "assets", "agentstotabs-64.png"), join(out, "icon.png"));
copyFileSync(join(here, "node_modules", "harper.js", "dist", "harper_wasm_slim_bg.wasm"), join(out, "harper.wasm"));
console.log("UI written to", out);
