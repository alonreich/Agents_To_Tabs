import { call } from "./bridge";
import { h, openMenu, closeMenu, type MenuEntry } from "./dom";

export interface Composer {
  insert(text: string): void;
  quote(text: string): void;
  selectedText(): string;
  selectAll(): void;
  pasteClipboard(read: () => Promise<string>): Promise<boolean>;
  contextEntries?(target: Element, x: number, y: number): MenuEntry[];
  el: HTMLElement;
}

type Toast = (text: string, kind?: string) => void;

async function writeClipboard(text: string): Promise<string | null> {
  const r = await call("clipboard.write", { text });
  if (r.ok) return null;
  try { await navigator.clipboard.writeText(text); return null; }
  catch { return r.error ?? "Could not copy"; }
}

export async function copyText(text: string, toast: Toast, what = "Copied") {
  const error = await writeClipboard(text);
  if (error) toast(error, "failure"); else toast(what, "success");
  return !error;
}

export const COPIED_MS = 2000;

export function flashCopied(btn: HTMLElement, label: string) {
  const timer = Number(btn.dataset.copiedTimer || 0);
  if (timer) clearTimeout(timer);
  btn.classList.add("copied");
  btn.setAttribute("aria-label", "Copied");
  btn.title = "Copied";
  btn.dataset.copiedTimer = String(window.setTimeout(() => {
    btn.classList.remove("copied");
    btn.setAttribute("aria-label", label);
    btn.title = label;
    btn.dataset.copiedTimer = "";
  }, COPIED_MS));
}

function announceCopied(near: HTMLElement) {
  const live = h("span", { class: "sr-only", role: "status" }, "Copied");
  near.after(live);
  setTimeout(() => live.remove(), COPIED_MS);
}

export function codeCopyButton(getText: () => string, toast: Toast): HTMLButtonElement {
  const label = "Copy code";
  const b = h("button", { class: "code-copy", type: "button", title: label, "aria-label": label, onclick: async (e: Event) => {
    e.stopPropagation();
    const error = await writeClipboard(getText());
    if (error) { toast(error, "failure"); return; }
    flashCopied(b, label);
    announceCopied(b);
  } }, h("span", { class: "cc-icon", "aria-hidden": "true" }), h("span", { class: "cc-word" }, "Copy"), h("span", { class: "cc-done" }, "Copied")) as HTMLButtonElement;
  return b;
}

export async function readClipboard(): Promise<string> {
  const r = await call<string>("clipboard.read");
  if (r.ok && typeof r.data === "string") return r.data;
  try { return await navigator.clipboard.readText(); } catch { return ""; }
}

function selectionText(): string {
  const s = window.getSelection();
  return s && !s.isCollapsed ? s.toString() : "";
}

function isField(el: Element | null): el is HTMLInputElement | HTMLTextAreaElement {
  return !!el && (el instanceof HTMLTextAreaElement || (el instanceof HTMLInputElement && /^(text|search|url|email|number|tel|password|)$/.test(el.type)));
}

function fieldInsert(el: HTMLInputElement | HTMLTextAreaElement, text: string) {
  el.focus();
  if (!document.execCommand("insertText", false, text)) {
    const s = el.selectionStart ?? el.value.length, e = el.selectionEnd ?? s;
    el.setRangeText(text, s, e, "end");
    el.dispatchEvent(new Event("input", { bubbles: true }));
  }
}

export function messageText(el: Element): string {
  const bubble = el.closest(".bubble, .code, .chat-system, .tool, .diffbox");
  if (!bubble) return "";
  const raw = (bubble as HTMLElement & { rawText?: string }).rawText;
  if (typeof raw === "string") return raw;
  const pre = bubble.querySelector("pre");
  if (bubble.classList.contains("code") && pre) return pre.textContent ?? "";
  const clone = bubble.cloneNode(true) as HTMLElement;
  clone.querySelectorAll(".copy-btn, .code-copy, .code-lang").forEach((b) => b.remove());
  return (clone.innerText || clone.textContent || "").trim();
}

export function installCopy(opts: { toast: Toast; composer: () => Composer | null }) {
  const { toast, composer } = opts;
  const bar = h("div", { class: "sel-bar", role: "toolbar", "aria-label": "Selected text", hidden: true });
  document.body.append(bar);
  const hideBar = () => { bar.hidden = true; };

  const pasteInto = async (target: Element | null) => {
    const ed = composer();
    const inEditor = !!ed && !!target && ed.el.contains(target);
    if (ed && (inEditor || !isField(target))) {
      if (await ed.pasteClipboard(async () => {
        const img = await call<any>("clipboard.readImage");
        return img.ok ? img.data?.data ?? "" : "";
      })) return;
    }
    const text = await readClipboard();
    if (!text) { toast("The clipboard is empty.", "info"); return; }
    if (isField(target)) fieldInsert(target, text);
    else if (ed) ed.insert(text);
  };

  document.addEventListener("contextmenu", (e) => {
    if (e.defaultPrevented) return;
    const target = e.target as Element;
    if (target.closest(".ctx-menu")) return;
    e.preventDefault();
    hideBar();
    const ed = composer();
    const inEditor = !!ed && ed.el.contains(target);
    const field = isField(target) ? target : null;
    const sel = inEditor ? ed!.selectedText() : field ? field.value.slice(field.selectionStart ?? 0, field.selectionEnd ?? 0) : selectionText();
    const editable = inEditor || (!!field && !field.readOnly && !field.disabled);
    const entries: MenuEntry[] = inEditor && ed!.contextEntries ? ed!.contextEntries(target, e.clientX, e.clientY) : [];
    if (editable && sel) entries.push({ label: "Cut  Ctrl+X", onClick: () => { void copyText(sel, toast).then(() => inEditor ? ed!.insert("") : fieldInsert(field!, "")); } });
    if (sel) entries.push({ label: "Copy  Ctrl+C", onClick: () => void copyText(sel, toast) });
    if (editable) entries.push({ label: "Paste  Ctrl+V", onClick: () => void pasteInto(target) });
    if (!editable && sel && ed) entries.push({ label: "Quote in message", detail: "adds it to the message box", onClick: () => ed.quote(sel) }, { label: "Paste into message box", onClick: () => ed.insert(sel) });
    const msg = !editable && target.closest(".bubble, .code, .chat-system, .tool, .diffbox") ? messageText(target) : "";
    if (msg) entries.push(entries.length ? "sep" : null, { label: target.closest(".code") ? "Copy code" : "Copy this message", onClick: () => void copyText(msg, toast) });
    const path = (target.closest("[data-path]") as HTMLElement | null)?.dataset.path ?? (target.closest(".path-link") as HTMLElement | null)?.title;
    if (path) entries.push({ label: "Copy path", onClick: () => void copyText(path, toast, "Path copied") });
    const chat = target.closest(".chat-list");
    if (chat) entries.push({ label: "Copy whole conversation", onClick: () => void copyText(conversationText(chat), toast, "Conversation copied") });
    if (inEditor) entries.push(entries.length ? "sep" : null, { label: "Select all  Ctrl+A", onClick: () => ed!.selectAll() });
    else if (field) entries.push(entries.length ? "sep" : null, { label: "Select all  Ctrl+A", onClick: () => { field.focus(); field.select(); } });
    if (!entries.length) return;
    const anchor = (target instanceof HTMLElement ? target : document.body);
    openMenu(anchor, entries, { x: e.clientX, y: e.clientY });
  });

  document.addEventListener("mouseup", (e) => {
    if ((e.target as Element).closest(".sel-bar, .ctx-menu, input, textarea, .cm-editor")) return;
    setTimeout(() => {
      const text = selectionText();
      const s = window.getSelection();
      if (!text.trim() || !s || !s.rangeCount) { hideBar(); return; }
      const node = s.anchorNode instanceof Element ? s.anchorNode : s.anchorNode?.parentElement;
      if (!node?.closest(".chat-list, .side, .changes-list, .modal, .drawer, .dl, .diff-view, main")) { hideBar(); return; }
      const r = s.getRangeAt(0).getBoundingClientRect();
      const ed = composer();
      bar.replaceChildren(h("button", { onmousedown: (ev: Event) => ev.preventDefault(), onclick: () => { void copyText(text, toast); hideBar(); } }, "Copy"));
      if (ed) bar.append(h("button", { onmousedown: (ev: Event) => ev.preventDefault(), onclick: () => { ed.quote(text); hideBar(); } }, "Quote in message"));
      bar.hidden = false;
      const b = bar.getBoundingClientRect();
      bar.style.top = `${Math.max(4, r.top - b.height - 6)}px`;
      bar.style.left = `${Math.max(4, Math.min(innerWidth - b.width - 4, r.left + r.width / 2 - b.width / 2))}px`;
    });
  });
  document.addEventListener("selectionchange", () => { if (!selectionText()) hideBar(); });
  document.addEventListener("scroll", hideBar, true);
  document.addEventListener("keydown", (e) => {
    if (e.key === "Escape" && !bar.hidden) { hideBar(); window.getSelection()?.removeAllRanges(); e.preventDefault(); return; }
    if ((e.ctrlKey || e.metaKey) && e.shiftKey && e.key.toLowerCase() === "c") {
      const text = selectionText();
      if (text) { e.preventDefault(); void copyText(text, toast); }
    }
  });
  return { close: () => { hideBar(); closeMenu(); } };
}

export function conversationText(list: Element): string {
  const out: string[] = [];
  for (const el of list.querySelectorAll(".msg, .chat-system, .chat-divider")) {
    if (el.closest(".tool")) continue;
    if (el.classList.contains("msg")) {
      const who = el.classList.contains("user") ? "You" : "Claude";
      const parts = [...el.querySelectorAll(":scope > .bubble, :scope .bubble")].map((b) => messageText(b)).filter(Boolean);
      if (parts.length) out.push(`${who}:\n${parts.join("\n\n")}`);
    } else out.push(`— ${(el as HTMLElement).innerText.trim()} —`);
  }
  return out.join("\n\n");
}

export function copyButton(getText: () => string, toast: Toast, label = "Copy"): HTMLElement {
  const b: HTMLElement = h("button", { class: "copy-btn", type: "button", title: label, "aria-label": label, onclick: async (e: Event) => { e.stopPropagation(); if (await copyText(getText(), toast)) flashCopied(b, label); } });
  return b;
}
