# Architecture

InvoiceGuard is a small clean-architecture solution. The domain and the pipeline sit in `Core`, which knows nothing
about model SDKs, databases, the console or config files. `Infrastructure` implements Core's interfaces, and the
hosts (web app, CLI, eval runner) only wire things up and handle input and output.

## Layers

```mermaid
flowchart TB
    subgraph hosts[Hosts]
        web[InvoiceGuard.Web<br/>minimal API + static UI]
        cli[InvoiceGuard.Cli<br/>seed, extract, process]
        evals[InvoiceGuard.Evals<br/>eval runner + scorer]
    end
    infra[InvoiceGuard.Infrastructure<br/>Gemini, Anthropic and Ollama clients,<br/>SQLite stores, AddInvoiceGuard]
    core[InvoiceGuard.Core<br/>domain, agents, rules, pipeline<br/>no package references]
    web --> infra
    cli --> infra
    evals --> infra
    infra --> core
```

Dependencies point inward only (ARC-1). `Core` has no package references at all, so a model SDK or SQLite can't
leak into the domain by accident: the compiler would refuse it.

| Project | Responsibility | Depends on |
| --- | --- | --- |
| `InvoiceGuard.Core` | Domain records, the two agents, plain-code checks, `PolicyEngine`, `InvoicePipeline`, and the interfaces it needs (`IModelClient`, `IPoDatabase`, `IAuditLog`, `IAuditQueries`) | nothing |
| `InvoiceGuard.Infrastructure` | `GeminiModelClient`, `AnthropicModelClient`, `OllamaModelClient`, `SqlitePoDatabase`, `SqliteAuditLog`, the shared `invoiceguard.json` and `AddInvoiceGuard()`, the one place everything is wired | Core, the SDKs, SQLite |
| `InvoiceGuard.Web` | Upload endpoint that streams progress as NDJSON, read-only audit endpoints (review queue, decision history, cost per run), health endpoint, static page, security headers | Infrastructure |
| `InvoiceGuard.Cli` | `seed`, `extract` and `process` for a file or a folder; JSON to stdout, progress to stderr | Infrastructure |
| `InvoiceGuard.Evals` | Runs the labelled invoices through the real pipeline and scores them | Infrastructure |

Each production project has its own test project under `tests/`, with the same folder layout.

## Inside Core

Core is grouped by feature. Each folder is a namespace.

| Folder | What's in it |
| --- | --- |
| `Domain/` | `Invoice`, `LineItem`, `Money`, `PurchaseOrder`, `Vendor`, `VerificationResult`, `Decision` and `ReasonCode`, `InvoiceDocument`, `VatIds` |
| `Configuration/` | `InvoiceGuardOptions`, validated once at startup (ARC-9) |
| `AI/` | `IModelClient`, the request and response records, and `GuardedModelCaller`, which every model call goes through (ARC-3) |
| `Cost/` | `InvoiceRun` (one invoice's spend, cap and time limit) and `CostCalculator` |
| `Extraction/` | Agent 1, `InvoiceExtractor`: the document goes in, JSON matching `Invoice` comes out |
| `Verification/` | Agent 2, `InvoiceVerifier`, plus `DeterministicChecks` (fields, currencies, arithmetic) and `InjectionScanner` |
| `Policy/` | `PolicyEngine`, the only code that makes a `Decision` (ARC-5) |
| `Email/` | `VendorEmailDrafter`: a fixed template per reason code, never sent |
| `Pipeline/` | `InvoicePipeline`, the fixed flow and the per-invoice error boundary |
| `Data/`, `Audit/` | The `IPoDatabase` interface, and the audit log: `IAuditLog` (write) and `IAuditQueries` (read, for review screens), all implemented in Infrastructure |

## One invoice, step by step

```mermaid
sequenceDiagram
    participant H as Host
    participant P as InvoicePipeline
    participant E as InvoiceExtractor
    participant V as InvoiceVerifier
    participant G as GuardedModelCaller
    participant DB as IPoDatabase
    participant R as PolicyEngine
    participant A as IAuditLog
    H->>P: ProcessAsync(run, document)
    P->>E: ExtractAsync
    E->>G: CallStructuredAsync (cost cap, daily limits, audit row)
    Note over G: an invalid answer is asked for once more;<br/>quota or overload goes once to the fallback model
    P->>V: VerifyAsync (rules first, then the model)
    V->>G: CallStructuredAsync
    opt the verifier found a mismatch (at most once)
        P->>E: ExtractAsync with a correction hint
        P->>V: VerifyAsync
    end
    P->>DB: vendor, PO, auto-approve limit
    P->>A: was this invoice approved before?
    P->>R: Decide(PolicyInput)
    P->>A: RecordDecisionAsync
    P-->>H: PipelineResult (decision, issues, email draft, cost)
```

Anything that goes wrong inside `ProcessAsync` (an API error, a timeout, a crash, an audit write that fails) becomes
an escalation with a reason code. No error path can end in `AutoApproved` (ERR-4).

## Where the AI is, and where it isn't

| Step | Model | Plain code |
| --- | --- | --- |
| Read the document into JSON | Extractor | Parses strictly into `Invoice`: every field present, right types, no extras, valid currencies and dates; one retry if not |
| Check the JSON against the document | Verifier | Required fields, one currency, every sum recomputed |
| Spot injected instructions | Both agents report them | `InjectionScanner` checks the extracted text on its own (EN, DE, FR, NL) |
| Stay within budget | Never | `GuardedModelCaller`: per-invoice cost cap, daily spend and call limits, fallback model |
| Approve or escalate | Never | `PolicyEngine` |
| Email to the vendor | Never | Fixed sentence per reason code |

The prompts and JSON schemas are `const` strings in `InvoiceExtractor` and `InvoiceVerifier`, next to the code that
parses the answers (AI-4, AI-6).

## Storage

One SQLite file (`DatabasePath`, default `invoiceguard.db`) holds:

- **Reference data:** `vendors`, `purchase_orders`, `purchase_order_lines` and `approval_limits`. The pipeline reads
  them for every invoice. They are only written by `seed`.
- **Audit log:** `model_calls` (model, tokens, latency, estimated cost and outcome of every call) and `decisions`.
  Triggers make both tables append-only (DAT-4). `decisions` is also read for the duplicate-invoice check, and with
  the extracted vendor name, invoice number and total it feeds the web UI's review queue and decision history;
  `model_calls` summed per run gives the cost report.

Schema changes are ordered steps after the original `CREATE TABLE`s, never edits of them (DAT-2), so an older
database file upgrades in place when the app opens it.

Money is stored as invariant-culture text, so a `decimal` round-trips exactly (MON-6). All SQL is parameterised.

## Configuration

`src/InvoiceGuard.Infrastructure/invoiceguard.json` is the one settings file: provider, model, token budgets,
effort, cost cap, daily limits (`MaxDailyCostUsd`, `MaxDailyModelCalls`, per UTC day), time limits, amount
tolerance, the optional `Fallback` model, `OllamaEndpoint` and model prices. It is copied next to every host. A host's own
`appsettings.json` (only the web app has one, for its URL and upload limit) and `InvoiceGuard__*` environment
variables override it.

## Adding a model provider

1. Add a client in `Infrastructure/AI/` that implements `IModelClient`. Map the provider's stop reasons onto
   `end_turn`, `max_tokens` and `refusal`, and translate its errors into `ModelApiException`.
2. Add the provider name to `InvoiceGuardOptions.AllowedProviders` and a case in `ModelClientFactory`.
3. Add its models to `Pricing` in `invoiceguard.json`.

Nothing in Core changes.
