import { call } from "./bridge";
import { h, clear } from "./dom";
import { copyText } from "./copy";
import { modal } from "./editor";

export const SPARKLE = '<svg class="ai-sparkle" viewBox="0 0 16 16" width="14" height="14" aria-hidden="true"><path d="M8 1.5l1.4 3.6L13 6.5 9.4 7.9 8 11.5 6.6 7.9 3 6.5l3.6-1.4z" fill="currentColor"/><path d="M13 10.5l.6 1.4 1.4.6-1.4.6-.6 1.4-.6-1.4-1.4-.6 1.4-.6z" fill="currentColor"/><path d="M3.2 11l.45 1.05L4.7 12.5l-1.05.45-.45 1.05-.45-1.05-1.05-.45 1.05-.45z" fill="currentColor"/></svg>';

export type Revision = { corrected: string; questions: { question: string; options: string[] }[]; improved: string; billed: boolean; account: string };

export type ReviseOptions = {
  missionId: string;
  text: string;
  apply: (text: string) => void;
  toast: (text: string, kind?: string) => void;
  billed?: boolean;
};

export const REVISE_BILLED_OK = "att.reviseBilledOk";

export function sparkle(el: HTMLElement) {
  el.insertAdjacentHTML("afterbegin", SPARKLE);
  return el;
}

export function openRevise(o: ReviseOptions) {
  const body = h("div", { class: "revise", "aria-live": "polite" });
  let busy = false;
  let closed = false;
  const answers = new Map<number, string>();
  const dlg = modal("Revise with AI", body, {
    wide: true,
    busy: () => false,
    onClose: () => { closed = true; if (busy) void call("revise.cancel", { missionId: o.missionId }); },
  });
  dlg.classList.add("revise-dialog");
  const title = dlg.querySelector("h2, h3, .modal-title");
  if (title instanceof HTMLElement) sparkle(title);

  const block = (label: string, text: string, note?: string) => h("section", { class: "revise-step" },
    h("h4", null, label),
    note ? h("p", { class: "muted small" }, note) : null,
    h("pre", { class: "revise-block", tabindex: 0, "aria-label": label }, text),
    h("div", { class: "actions start" },
      h("button", { onclick: () => void copyText(text, o.toast) }, "Copy"),
      h("button", { class: "primary", title: "Replace your message with this text. Ctrl+Z in the message box brings your text back.", onclick: () => { o.apply(text); dlg.remove(); closed = true; } }, "Use this")));

  const waiting = (message: string) => {
    clear(body);
    body.append(h("div", { class: "revise-wait", role: "status" }, h("span", { class: "spinner", "aria-hidden": "true" }), message),
      h("div", { class: "actions start" }, h("button", { onclick: () => { void call("revise.cancel", { missionId: o.missionId }); } }, "Cancel")));
  };

  const failed = (message: string, retry: () => void) => {
    clear(body);
    body.append(h("div", { class: "banner error", role: "alert" }, message), h("div", { class: "actions start" }, h("button", { class: "primary", onclick: retry }, "Try again")));
  };

  const run = async (list?: { question: string; answer: string }[]) => {
    busy = true;
    waiting(list ? "Writing your improved prompt…" : "Revising with AI… This does not touch your session.");
    const r = await call<Revision>("revise", { missionId: o.missionId, text: o.text, answers: list ?? [] });
    busy = false;
    if (closed || !dlg.isConnected) return null;
    if (!r.ok || !r.data) {
      if ((r as any).data?.cancelled) { dlg.remove(); closed = true; return null; }
      failed(r.error ?? "The revision did not finish.", () => void (list ? final(list) : first()));
      return null;
    }
    return r.data;
  };

  const meta = (d: Revision) => h("p", { class: "muted small revise-meta" },
    `Uses ${d.account}'s Claude Code${d.billed ? " · API account: billed per use" : " usage"}. Your session and its queue are not touched.`);

  const final = async (list: { question: string; answer: string }[]) => {
    const d = await run(list);
    if (!d) return;
    clear(body);
    body.append(meta(d), block("Improved prompt", d.improved, "Built from your answers."), h("details", { class: "revise-more" }, h("summary", null, "Show the corrected version"), block("Corrected", d.corrected)));
    body.querySelector<HTMLElement>(".revise-step .primary")?.focus();
  };

  const first = async () => {
    const d = await run();
    if (!d) return;
    clear(body);
    body.append(meta(d), block("1 · Corrected", d.corrected, "Spelling and grammar fixed, your intent kept."));
    if (d.questions.length) {
      const ask = h("section", { class: "revise-step revise-questions" }, h("h4", null, "2 · A few quick questions"),
        h("p", { class: "muted small" }, "Pick the answer that fits. Skip any you do not care about."));
      const go = h("button", { class: "primary", disabled: true, onclick: () => void final(d.questions.map((q, i) => ({ question: q.question, answer: answers.get(i) ?? "" })).filter((x) => x.answer)) }, "Get improved prompt") as HTMLButtonElement;
      d.questions.forEach((q, i) => {
        const group = h("div", { class: "revise-options", role: "radiogroup", "aria-label": q.question });
        const buttons = q.options.map((opt) => h("button", { class: "revise-option", role: "radio", "aria-checked": "false", onclick: () => {
          answers.set(i, opt);
          for (const b of buttons) { const on = b === btn(opt); b.classList.toggle("on", on); b.setAttribute("aria-checked", String(on)); }
          go.disabled = answers.size === 0;
        } }, opt) as HTMLButtonElement);
        const btn = (opt: string) => buttons[q.options.indexOf(opt)];
        group.append(...buttons);
        ask.append(h("div", { class: "revise-question" }, h("p", null, (i + 1) + ". " + q.question), group));
      });
      ask.append(h("div", { class: "actions start" }, go));
      body.append(ask, block("3 · Improved prompt (draft)", d.improved, "Answer the questions above to make it fit better."));
    } else {
      body.append(block("2 · Improved prompt", d.improved, "Clearer goal, context and finish line."));
    }
    body.querySelector<HTMLElement>(".revise-option, .revise-step .primary")?.focus();
  };

  const askCost = () => {
    clear(body);
    const remember = h("input", { type: "checkbox", dataset: { fk: "revise-remember" } }) as HTMLInputElement;
    body.append(h("p", { class: "revise-cost" }, "This account uses an API key, so revising is billed per use."),
      h("label", { class: "row check small" }, remember, " Don't ask again"),
      h("div", { class: "actions start" },
        h("button", { class: "primary", dataset: { fk: "revise-go" }, onclick: () => { if (remember.checked) try { localStorage.setItem(REVISE_BILLED_OK, "1"); } catch { } void first(); } }, "Revise (billed)"),
        h("button", { onclick: () => { closed = true; dlg.remove(); } }, "Cancel")));
    body.querySelector<HTMLElement>(".primary")?.focus();
  };
  let skipAsk = false;
  try { skipAsk = localStorage.getItem(REVISE_BILLED_OK) === "1"; } catch { }
  if (o.billed && !skipAsk) askCost(); else void first();
  return dlg;
}
