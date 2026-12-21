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
  ] : [["Extraction", "Nothing was extracted. The reason is shown above."]]);
  $("lines-box").hidden = !invoice;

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

const STAGE_LABELS = {
  Extracting: "Extracting",
  Verifying: "Verifying",
  ReExtracting: "Re-extracting (verifier found mismatches)",
  ReVerifying: "Verifying again",
  CheckingContract: "Checking contract terms",
  Deciding: "Deciding",
};

let maxSecondsPerInvoice = 300;
let controller = null;

function setStage(stage) {
  const list = $("stages");
  for (const li of list.children) li.className = "done";
  const li = el("li", STAGE_LABELS[stage] ?? stage, "active");
  list.append(li);
}

function finishStages() {
  for (const li of $("stages").children) li.className = "done";
}

// Reads the NDJSON stream: stage lines while the pipeline runs, then one result line.
async function readStream(response) {
  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  let buffer = "";
  for (;;) {
    const { value, done } = await reader.read();
    if (done) break;
    buffer += decoder.decode(value, { stream: true });
    let newline;
    while ((newline = buffer.indexOf("\n")) >= 0) {
      const line = buffer.slice(0, newline).trim();
      buffer = buffer.slice(newline + 1);
      if (!line) continue;
      const message = JSON.parse(line);
      if (message.type === "stage") {
        setStage(message.stage);
        $("spent").textContent = `$${Number(message.costUsd).toFixed(4)}`;
      } else if (message.type === "result") {
        return message.result;
      }
    }
  }
  throw new Error("The server closed the connection before sending a result. Check its console for errors.");
}

async function submit(event) {
  event.preventDefault();
  const file = $("file").files[0];
  if (!file) return;

  const body = new FormData();
  body.append("file", file);
  $("submit").disabled = true;
  $("result").hidden = true;
  $("status").textContent = "";
  $("status").className = "";
  $("stages").replaceChildren();
  $("spent").textContent = "$0.0000";
  $("progress").hidden = false;

  controller = new AbortController();
  const started = Date.now();
  const timer = setInterval(() => {
    $("elapsed").textContent = `${Math.round((Date.now() - started) / 1000)} s`;
  }, 500);
  // The server stops itself at its own limit; this is a backstop in case the connection hangs.
  const backstop = setTimeout(() => controller.abort("timeout"), (maxSecondsPerInvoice + 30) * 1000);

  try {
    const response = await fetch("/api/invoices", {
      method: "POST", body, headers: { "X-InvoiceGuard": "1" }, signal: controller.signal,
    });
    if (!response.ok) {
      const problem = await response.json().catch(() => null);
      throw new Error(problem?.detail ?? `The server answered ${response.status}.`);
    }
    const result = await readStream(response);
    finishStages();
    render(result);
    refreshQueueCount();
  } catch (error) {
    const reason = controller.signal.reason;
    $("status").textContent = reason === "cancelled"
      ? "Cancelled. No further model calls were made for this invoice."
      : reason === "timeout"
        ? "No answer in time. The server may be stuck; check its console window."
        : error.message;
    $("status").className = "error";
  } finally {
    clearInterval(timer);
    clearTimeout(backstop);
    $("progress").hidden = true;
    $("submit").disabled = false;
    controller = null;
  }
}

$("cancel").addEventListener("click", () => controller?.abort("cancelled"));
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
  if (h.maxSecondsPerInvoice) {
    maxSecondsPerInvoice = h.maxSecondsPerInvoice;
    $("limit").textContent = `${Math.round(maxSecondsPerInvoice / 60)} minutes`;
  }
}).catch(() => {});

// The audit log views: review queue, decision history, cost per run. Read-only; every value goes into textContent.
const when = (ts) => new Date(ts).toLocaleString();
const usd = (n) => `$${Number(n).toFixed(4)}`;

function row(cells) {
  const tr = el("tr");
  for (const cell of cells) {
    if (cell instanceof Node) {
      const td = el("td");
      td.append(cell);
      tr.append(td);
    } else {
      const [text, className] = Array.isArray(cell) ? cell : [cell];
      tr.append(el("td", show(text), className));
    }
  }
  return tr;
}

function reasonList(reasons) {
  const ul = el("ul", null, "reasons compact");
  for (const r of reasons) {
    const li = el("li");
    li.append(el("code", r.code), document.createTextNode(` ${r.message}`));
    ul.append(li);
  }
  return ul;
}

function placeholder(tbody, columns, text) {
  const td = el("td", text, "muted");
  td.colSpan = columns;
  const tr = el("tr");
  tr.append(td);
  tbody.replaceChildren(tr);
}

async function getJson(url) {
  const response = await fetch(url, { headers: { Accept: "application/json" } });
  if (!response.ok) {
    const problem = await response.json().catch(() => null);
    throw new Error(problem?.detail ?? `The server answered ${response.status}.`);
  }
  return response.json();
}

async function loadInto(tbody, columns, url, toRow, empty) {
  placeholder(tbody, columns, "Loading…");
  try {
    const items = await getJson(url);
    if (items.length === 0) placeholder(tbody, columns, empty);
    else tbody.replaceChildren(...items.map(toRow));
    return items;
  } catch (error) {
    placeholder(tbody, columns, error.message);
    return null;
  }
}

const decisionLabel = (outcome) => (outcome === "AutoApproved" ? "Auto-approved" : "Escalated");

function setQueueCount(count) {
  $("queue-count").textContent = count > 0 ? String(count) : "";
}

async function refreshQueueCount() {
  try {
    setQueueCount((await getJson("/api/decisions?outcome=Escalated&limit=500")).length);
  } catch {
    setQueueCount(0);
  }
}

const views = {
  process: () => {},
  queue: async () => {
    const items = await loadInto($("queue-rows"), 6, "/api/decisions?outcome=Escalated&limit=500",
      (d) => row([when(d.timestamp), d.fileName, d.vendorName, [d.invoiceNumber, "id"], [money(d.total), "n"], reasonList(d.reasons)]),
      "Nothing to review: no invoice has been escalated yet.");
    if (items) setQueueCount(items.length);
  },
  history: () => loadInto($("history-rows"), 7, "/api/decisions?limit=200",
    (d) => row([when(d.timestamp), d.fileName, d.vendorName, [d.invoiceNumber, "id"], [money(d.total), "n"],
      [decisionLabel(d.outcome), d.outcome === "AutoApproved" ? "ok" : "escalated"], [usd(d.costUsd), "n"]]),
    "No decisions yet. Process an invoice first."),
  costs: async () => {
    const runs = await loadInto($("cost-rows"), 8, "/api/runs?limit=200",
      (r) => row([when(r.startedAt), r.fileName ?? "(no decision)", r.outcome ? decisionLabel(r.outcome) : "",
        r.models.join(", "), [r.calls, "n"], [`${r.inputTokens} / ${r.outputTokens}`, "n"],
        [`${(r.latencyMs / 1000).toFixed(1)} s`, "n"], [usd(r.costUsd), "n"]]),
      "No model calls yet.");
    const total = (runs ?? []).reduce((sum, r) => sum + Number(r.costUsd), 0);
    $("cost-summary").textContent = runs && runs.length
      ? `${runs.length} runs, ${usd(total)} in total, ${usd(total / runs.length)} per run on average.`
      : "";
  },
};

function selectTab(name) {
  for (const key of Object.keys(views)) {
    const selected = key === name;
    $(`tab-${key}`).setAttribute("aria-selected", String(selected));
    $(`panel-${key}`).hidden = !selected;
  }
  views[name]();
}

for (const key of Object.keys(views)) {
  $(`tab-${key}`).addEventListener("click", () => selectTab(key));
}
refreshQueueCount();
