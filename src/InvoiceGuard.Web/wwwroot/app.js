// Renders the pipeline result. Invoice data is untrusted, so it only ever goes into textContent, never innerHTML.
"use strict";

const $ = (id) => document.getElementById(id);

function el(tag, text, className) {
  const node = document.createElement(tag);
  if (text !== undefined && text !== null) node.textContent = String(text);
  if (className) node.className = className;
  return node;
}

const money = (m) => (m ? `${m.currency} ${Number(m.amount).toFixed(2)}` : "—");
const show = (v) => (v === null || v === undefined || v === "" ? "—" : v);

function definitionList(target, rows) {
  target.replaceChildren();
  for (const [label, value] of rows) {
    target.append(el("dt", label), el("dd", show(value)));
  }
}

function render(result) {
  const decision = result.decision;
  const approved = decision.outcome === "AutoApproved";
  const box = $("decision");
  box.textContent = approved ? "Auto-approved" : "Escalated for review";
  box.className = `decision ${approved ? "ok" : "escalated"}`;

  $("reasons").replaceChildren(
    ...decision.reasons.map((r) => {
      const li = el("li");
      li.append(el("code", r.code), document.createTextNode(` ${r.message}`));
      return li;
    }));

  const invoice = result.extraction.invoice;
  definitionList($("fields"), invoice ? [
    ["Invoice number", invoice.invoiceNumber],
    ["Invoice date", invoice.invoiceDate],
    ["Due date", invoice.dueDate],
    ["Vendor", invoice.vendorName],
    ["Vendor VAT id", invoice.vendorVatId],
    ["PO number", invoice.poNumber],
    ["Subtotal", money(invoice.subtotal)],
    ["Tax", money(invoice.taxTotal)],
    ["Total", money(invoice.total)],
  ] : [["Extraction", `${result.extraction.status}: ${show(result.extraction.error)}`]]);

  definitionList($("run"), [
    ["File", result.fileName],
    ["Run id", result.runId],
    ["Extraction", result.extraction.status],
    ["Verification", result.verification ? result.verification.status : "not run"],
    ["Re-extracted", result.reExtracted ? "yes" : "no"],
    ["Matched vendor", result.vendor ? `${result.vendor.name} (${result.vendor.vendorId})` : "none"],
    ["Model cost", `$${Number(result.costUsd).toFixed(4)}`],
  ]);

  $("lines").replaceChildren(...(invoice ? invoice.lineItems : []).map((l) => {
    const tr = el("tr");
    tr.append(el("td", show(l.description)), el("td", show(l.quantity)), el("td", money(l.unitPrice)),
      el("td", l.taxRatePercent === null ? "—" : `${l.taxRatePercent}%`), el("td", money(l.lineTotal)));
    return tr;
  }));

  const issues = result.verification ? result.verification.result.issues : [];
  $("issues").replaceChildren(...(issues.length ? issues.map((i) => {
    const li = el("li", null, i.severity.toLowerCase());
    li.append(el("code", `${i.severity} · ${i.source} · ${i.field}`), document.createTextNode(` ${i.message}`));
    return li;
  }) : [el("li", "None found.", "muted")]));

  const email = result.emailDraft;
  $("email-box").hidden = !email;
  if (email) {
    $("email-to").textContent = `To: ${email.to ?? "(no address on file)"}`;
    $("email-subject").textContent = email.subject;
    $("email-body").textContent = email.body;
  }

  $("result").hidden = false;
}

async function submit(event) {
  event.preventDefault();
  const file = $("file").files[0];
  if (!file) return;

  const body = new FormData();
  body.append("file", file);
  $("submit").disabled = true;
  $("result").hidden = true;
  $("status").textContent = "Extracting, verifying and deciding… this takes a few seconds.";
  $("status").className = "";
  try {
    const response = await fetch("/api/invoices", { method: "POST", body, headers: { "X-InvoiceGuard": "1" } });
    const data = await response.json().catch(() => null);
    if (!response.ok) throw new Error(data?.detail ?? `The server answered ${response.status}.`);
    $("status").textContent = "";
    render(data);
  } catch (error) {
    $("status").textContent = error.message;
    $("status").className = "error";
  } finally {
    $("submit").disabled = false;
  }
}

$("upload").addEventListener("submit", submit);
$("file").addEventListener("change", () => {
  const file = $("file").files[0];
  $("drop-text").textContent = file ? file.name : "Drop a PDF or image here, or click to choose";
});
const drop = $("drop");
drop.addEventListener("dragover", (e) => { e.preventDefault(); drop.classList.add("over"); });
drop.addEventListener("dragleave", () => drop.classList.remove("over"));
drop.addEventListener("drop", (e) => {
  e.preventDefault();
  drop.classList.remove("over");
  if (e.dataTransfer.files.length) {
    $("file").files = e.dataTransfer.files;
    $("file").dispatchEvent(new Event("change"));
  }
});

fetch("/api/health").then((r) => r.json()).then((h) => {
  $("model").textContent = `Model: ${h.provider} / ${h.model}`;
}).catch(() => {});
