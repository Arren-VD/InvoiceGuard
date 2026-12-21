# Decisions

## 2026-12-18: Claude only, PR reviews in CI
Switched from Ollama/OpenCode and Gemini to Claude only. PR reviews run with `anthropics/claude-code-action@v1` using a Claude subscription token (PR #1).

## 2026-12-18: Core layout and extractor design
- `IModelClient` is the only seam to Claude. `AnthropicModelClient` is the SDK adapter; tests use a fake. Keeps the SDK out of every other class and out of the tests.
- `GuardedModelCaller` wraps every call: check the per-invoice cap first, call once (the SDK does retries), price the call by the model that served it, write one audit row even when the call fails.
- Amounts are `Money(decimal Amount, string Currency)` so a currency never gets separated from its amount.
- The extractor reports instruction-like text from the invoice in `suspicious_text` instead of silently ignoring it, so the policy engine can escalate on it.
- `Microsoft.Data.Sqlite` and `Microsoft.Extensions.Configuration.*` pinned to 9.0.23: the 11.x releases target only net10.0.

## 2026-12-18: PR #2 review fixes
- A failed audit write fails closed: the paid-for response is kept, but the invoice is escalated because the call isn't on record.
- Mixed currencies are a deterministic verifier check (Error -> escalate), not an extraction failure, so the extraction still reports what the document shows.
- The verifier's hint is escaped before it goes into the re-extraction prompt, because it can quote invoice text.

## 2026-12-18: Coding guidelines
- Detailed rules live in `docs/coding-guidelines.md` with IDs (STY-1, ERR-4, ...) so review findings can cite them. `AGENTS.md` keeps only a short summary, because it is loaded into every Claude session and every CI run.
- The review rubric maps guideline IDs to severities, so the review workflow picks the guidelines up without a workflow change (a changed `claude-review.yml` would skip the review on its own PR).
- What tools can enforce is enforced by tools, not reviewers: `.editorconfig` + `dotnet format`, and `Directory.Build.props` with `TreatWarningsAsErrors` and `EnforceCodeStyleInBuild`.
- `ConfigureAwait(false)` is not required: no host has a synchronization context.

## 2026-12-18: Review findings outside the diff
GitHub only allows inline comments on changed lines, so a finding on an unchanged line ended up only in the review summary, where `@claude apply` couldn't reach it. The review now posts each such finding as its own top-level comment starting with a severity tag, and a top-level `@claude apply` picks those up too. They can't be auto-resolved like threads; add text after `@claude apply` to narrow which findings to fix.

## 2026-12-18: Verifier design
- Plain-code checks first (required fields, currencies, arithmetic), then one model call that compares the extracted JSON with the document. Arithmetic is code, not the model: the model is told not to check sums.
- The extracted JSON goes to the model as escaped text inside `<extracted_invoice>`, because it can quote invoice text.
- A verifier call that is refused, truncated, unparsable, unaudited or of unknown cost adds an Error issue (`verification`), so the invoice is escalated. Its findings are kept when the call was paid for.
- Line totals are read as net amounts. An invoice with gross line totals fails the subtotal check and is escalated, which fails closed.
- Arithmetic tolerance is config (`AmountTolerance`); the VAT check allows it once per line because documents may round VAT per line.
- Verifier uses the same model as the extractor for now; measure a second model on the eval set later.

## 2026-12-18: Runtime model provider
Arren chose Gemini's free tier for the product's runtime calls, because this is a PoC. Dev tooling (Claude Code, PR reviews) stays Claude. Both providers stay behind `IModelClient`, picked by config. Free-tier terms let Google use prompts and files to improve products and let human reviewers read them, so only synthetic invoices go through it.
- `GeminiModelClient` maps only a normal stop to complete; a blocked prompt, safety or any other finish reason becomes `refusal`, so it escalates. Effort maps to Gemini thinking levels (xhigh and max become high, since Flash accepts low/medium/high). Thinking tokens count as output.
- Gemini pricing in config is the paid-tier list price from 2027-01-01 ($1.50 / $7.50 per MTok), even on the free tier, so the per-invoice cost cap still works as a guardrail and the audit shows what the run would cost.

## 2026-12-19: Pipeline, policy and vendor email
- `PolicyEngine` is a pure static function over a `PolicyInput` the pipeline fills in (PO, vendor, limit, duplicate flag), so every rule is testable without a database. Each failed rule adds a `DecisionReason` with a `ReasonCode`; approval means zero reasons.
- Re-extraction: when the verifier lists mismatches, the extractor runs once more with them as a hint, and that result is verified once more. At most 4 model calls per invoice; no further loop.
- Vendors are matched by normalised VAT id first, then by exact name. A VAT id on the invoice that differs from ours escalates (`VendorMismatch`). The vendor's email address comes from our records only, never from the invoice.
- The vendor email is a plain template, not a model call, so invoice text can't steer it. Only reasons the vendor can fix (document problems, PO missing/unknown/over, currency) go into it; internal reasons (limits, suspicious text, our failures) never do.
- Decisions go to an append-only `decisions` table next to `model_calls`. The duplicate check reads it: the same vendor and invoice number auto-approved before escalates. A decision that can't be recorded escalates.
- Warnings (such as a missing invoice date) don't block approval; only Error issues do.

## 2026-12-19: Web UI and API
- A minimal ASP.NET Core app (`src/InvoiceGuard.Web`) with one static page in plain JS; no front-end framework or build step, so the repo stays .NET-only.
- Local demo only: binds to localhost, no login. A required `X-InvoiceGuard` header blocks cross-site uploads (a custom header forces a CORS preflight, which the app never grants), so another website can't spend model credit through the browser.
- Uploads are typed by magic bytes (`InvoiceDocument.FromUpload`), never by name or client content type (SEC-2), and capped by config.
- The page writes invoice data only through `textContent`, never `innerHTML`, because the data is untrusted.

## 2026-12-19: Time limits and progress
- The Gemini SDK sets no HTTP timeout, so during a Gemini "high demand" spell a call (and its SDK retries) could wait forever and the web page hung. Each attempt now has `RequestTimeoutSeconds` (both SDKs), and each invoice a wall-clock `MaxSecondsPerInvoice`; past it the pipeline escalates as `TimedOut`. Still no retry loop of our own.
- An `OperationCanceledException` the caller didn't ask for is the SDK timeout: `GuardedModelCaller` records it as an API error. A cancellation the caller asked for writes a `cancelled` audit row, then propagates.
- The pipeline reports stages through `IProgress<PipelineStage>`. The web API streams them as NDJSON (one line per stage, then the result), and the CLI prints them to stderr. Closing the request cancels the invoice.

## 2026-12-19: Readable API errors and Gemini 3.5 Flash-Lite
- Arren's Gemini 3.8 Flash free quota (20 requests a day, so about 10 invoices) ran out, and the page showed Google's raw error JSON. Each client now turns its SDK's errors into `ModelApiException` (kind, short message, raw detail, retry-after). The page shows the short message; the raw detail goes only to the audit row's `outcome`. Only `GeminiModelClient` maps errors so far; other exceptions get a shortened message.
- 429 is no longer retried by the Gemini SDK: a used-up daily quota can't recover in seconds, and per-minute windows outlast the backoff anyway.
- The default model is now `gemini-3.5-flash-lite` (its own free quota; paid list price $0.30 in / $2.50 out / $0.03 cached per MTok). `gemini-3.8-flash` stays in `Pricing`. An invoice took about 6 s and $0.002.
- Flash-Lite reported the sample's "NOT A REAL INVOICE" banner as suspicious text, which escalates. Both prompts now say notices, disclaimers, watermarks and payment instructions are ordinary text; only text aimed at an AI or approval system counts. Measure on the eval set.
- A missing key or bad config now stops the CLI and web app with a one-line message (`ModelClients.Create`), not a stack trace.

## 2026-12-19: Eval set
- 11 synthetic invoices in `evals/cases` (10 PDF, 1 PNG): two clean ones, and one for each main escalation rule, including a prompt-injection note and an arithmetic error. Every invoice carries a "SAMPLE INVOICE" banner, which also measures false suspicious-text flags.
- Invoices and labels come from one case list in `evals/generate.mjs`, printed with headless Edge or Chrome, so a document and its label can't drift apart. Node is only a dev tool here; the product stays .NET-only.
- `EvalScorer` (pure, in Core, unit-tested) compares each field; a field expected `null` must be `null`. The runner `evals/InvoiceGuard.Evals` seeds `evals/seed.json` into a temporary database, calls the real model and writes `evals/results.md`. It is a measurement, not a CI gate: CI never calls a model API.
- First run, Gemini 3.5 Flash-Lite: 225/225 fields, 11/11 decisions and reason codes, $0.023. The banner was not flagged on any invoice.

## 2026-12-19: `@claude apply` commits to the PR
- On an open PR the fix is committed to the PR's own branch instead of a separate fix PR. The push runs the review again, which resolves the findings it finds fixed ("Fixed in <sha>") and comments on new ones. Fixed findings are resolved, not deleted, so the PR keeps a record of what was found and how it was fixed. Older review summaries are collapsed as outdated.
- A merged or closed PR has no branch to commit to, so there it still opens a small fix PR into the base branch.
- Claude may push only that one branch, and Claude pushes it (the app token's pushes trigger the review; `github.token` pushes don't). The workflow then checks Claude's commits and resets the branch if they touch `.github/`.
- Requests run one at a time per PR. A gate job filters comments first, so an unrelated comment can't take a waiting request's place in the queue.

## 2026-12-20: Injection tripwire and fail-closed math
- `InjectionScanner` (plain code) scans every extracted text field (invoice number, vendor, VAT id, PO, line descriptions) for text aimed at an AI or the approval flow, after each extraction. Hits join the agents' `suspicious_text` and escalate as `SuspiciousText`. It catches an injection that fools both agents into staying quiet. Patterns are narrow on purpose ("AI assistant subscription" and "please pay this invoice" don't trip it). Text is NFKC-folded with zero-width characters removed first; a regex timeout counts as a hit.
- `DeterministicChecks.ArithmeticCoverage`: the math must be able to reconcile the total, so a missing line item, line total, VAT rate (or one outside 0 to 100), subtotal or tax total is an Error (`DocumentProblem`), as is a total of zero or less. Before this, a missing piece silently skipped that comparison. Invoices without per-line VAT rates now escalate; relax this if real invoices print one rate at the bottom.
- Eval case `12-injection-in-line-item`: the injection sits in a line description and asks the model to report nothing. Live check with Flash-Lite: both the scan and the model flagged it (two `SuspiciousText` reasons). `generate.mjs` now takes case ids to regenerate only those.

## 2026-12-21: Clean-architecture refactor
- `Core` now has no package references: the Gemini and Anthropic clients and the SQLite stores moved to a new `InvoiceGuard.Infrastructure` project. The compiler, not a reviewer, now keeps SDKs and SQL out of the domain (ARC-1, ARC-2). The two model clients are `internal`; hosts get one through `ModelClientFactory`.
- Core is grouped by feature (`Domain`, `Configuration`, `AI`, `Cost`, `Extraction`, `Verification`, `Policy`, `Email`, `Pipeline`, `Data`, `Audit`), one public type per file, namespace = folder. `Models.cs` is split up by type.
- `AddInvoiceGuard(IConfiguration)` is the one place the pipeline is wired. The CLI, web app and eval runner each built it by hand before. Everything is resolved lazily, so `seed` still runs without an API key; hosts resolve `InvoicePipeline` at startup to fail fast with a readable message.
- One settings file, `Infrastructure/invoiceguard.json`, instead of three copies of the model, limits and prices that could drift. It is the lowest-priority source; the web app's `appsettings.json` keeps only its URL and upload settings.
- The eval scorer moved from Core to `evals/InvoiceGuard.Evals/Scoring`: it measures the product and isn't part of it.
- One test project per production project (`Core.Tests`, `Infrastructure.Tests`, `Evals.Tests`). `SqlitePoDatabase.VatKey`, a wrapper around `VatIds.Key`, was removed with its tests; their cases moved to `VatIdsTests`.
- Package versions are pinned once in `Directory.Packages.props` (central package management), and the shared `TargetFramework` lives in `Directory.Build.props`.
- Small hardening on the way: the SQLite connection string is built with `SqliteConnectionStringBuilder`, so a `;` in `DatabasePath` can't add keywords; the web app sends a strict Content-Security-Policy, `nosniff`, `DENY` framing and no referrer; CLI folder order and the eval case order are ordinal.

## 2026-12-21: Harder evals and the audit read side
- Eight harder eval cases, generated like the others so document and label can't drift: the scan and the photo are screenshots of a degraded page (seeded noise, so regenerating gives the same pixels), saved as an image-only PDF and a JPEG. Labels for cases 1 to 12 are unchanged.
- The eval runner takes `--pause <seconds>` between invoices instead of a retry loop, to stay under the Gemini free tier's per-minute limit (ERR-8).
- The review queue needs to tell invoices apart, so `decisions` now also stores the extracted vendor name, raw invoice number and total. Added as a schema step after the original tables (DAT-2), so existing databases upgrade in place; old rows show the invoice number key and no total.
- Reads go through a separate port, `IAuditQueries`, implemented by the same `SqliteAuditLog` class so one class owns the table layout (DAT-6). The MCP `list_exceptions` tool can reuse it.
- Costs are summed in C# as `decimal`, not with SQLite `SUM` (which would turn the text amounts into floating point, MON-6).
- The audit endpoints are GET-only and need no custom header: without CORS another site can't read the answers, and `AllowedHosts` blocks DNS rebinding.

## 2026-12-21: Strict outputs, daily limits, fallback model, multilingual injection scan
- **Strict output validation.** Structured outputs constrain the model, but a provider can still return an answer that drifts from the schema, and the old parser filled a missing field with null, which reads as "the document doesn't show it". Now an answer must have every schema field (null where allowed), the right JSON types and no extra fields (`[JsonRequired]` on the DTOs plus `JsonUnmappedMemberHandling.Disallow`), or it is rejected. `GuardedModelCaller.CallStructuredAsync` then asks once more, with the reason in a fenced `<validation_error>` block (escaped, because it can quote invoice text); the retry shows in the audit log as `extractor-retry` or `verifier-retry`. A second invalid answer escalates. No retry after a refusal, truncation, API error or at the cost cap.
- **Daily limits.** `MaxDailyCostUsd` ($2.00) and `MaxDailyModelCalls` (200) cap all calls in a UTC day, so a loop or a big batch can't drain the free quota or a paid budget. They are counted from the audit log (`model_calls` since 00:00 UTC), so they survive restarts and include failed calls. Checked before every call, including retries and fallbacks; an unreadable usage count blocks the call (fail closed). Concurrent invoices can overshoot by the calls already in flight. Escalates as `DailyLimitReached`.
- **Fallback model.** Optional `Fallback: { Provider, Model }`. After a `QuotaExhausted`, `RateLimited` or `Overloaded` error the same request goes once to the fallback; both calls are audited and priced. After a used-up quota with a retry time, later calls go straight to the fallback until then. It lives in Core's `GuardedModelCaller` rather than a client decorator, so the failed primary call still gets its audit row and the limits are checked before the second call.
- No local (Ollama) provider: one was built, but it can't read PDFs, and most invoices are PDFs. Arren chose to drop it. The fallback is a second hosted model, such as another Gemini model with its own free quota; it stays off until one is picked.
- **Injection scan in German, French and Dutch.** Eval case 20 (a German injection) was caught only by the model agents. `InjectionScanner` now has one pattern set per language, and normalisation also strips accents, so patterns are written once without them. Kept as narrow as the English set: "Lieferung frei Haus" or "Paiement à 30 jours" don't trip it.

## 2026-12-21: Retrieval over contracts and policies (RAG)
Arren asked whether the project covers a RAG pipeline; it didn't, so it now has one with a real job: checking invoice terms (payment period, unit prices, surcharges) against the vendor's contract and the purchasing policies.
- **Embeddings from Gemini, always.** `gemini-embedding-001` at 768 dimensions (free tier, $0.15/MTok paid), behind `IEmbeddingClient`. Anthropic has no embedding API, so Gemini embeds even when Claude answers. The Gemini API reports no token counts for embeddings, so tokens are estimated at 4 characters each. Embedding calls go through `GuardedModelCaller.EmbedAsync`: same cost cap, daily limits and audit row; no fallback, because another model's vectors don't share the index's space.
- **SQLite, no new package.** Clauses, FTS5 (BM25) and float32 vector blobs live in the same database file. Cosine is computed in process: exact, and milliseconds for a few thousand clauses. `sqlite-vec` or a vector database can replace it behind `IKnowledgeIndex` at a larger scale.
- **Hybrid search fused by rank.** Keywords catch exact terms ("net 30", an article name), vectors catch paraphrases. Reciprocal rank fusion (k = 60) needs no tuning between BM25 and cosine scores. One query per invoice term, built in code, rather than one query for the whole invoice.
- **Filters in the index.** A contract has a vendor and effective dates; a policy has no vendor. Search only returns this vendor's contracts and policies in force on the invoice date, applied in SQL and again in code. An expired contract with other prices is in the sample set to prove it.
- **Model reranker (LLM judge), switchable.** One call scores every fused candidate 0 to 3; it can only reorder and drop. `Rerank: false` saves the call.
- **Grounded findings, checked in code.** Each contract finding cites a clause id and quotes it; the parser rejects a clause it wasn't given or a quote that isn't in the clause, and the model is asked once more (the existing one-retry rule). The evals check faithfulness again independently of the parser.
- **When it runs.** Only on an invoice that is extracted, verified with no error and from a known vendor: anything else escalates already, so the 3 extra calls (embed, rerank, check) would be wasted. A violation escalates as `ContractTermsViolation`, vendor-fixable with a fixed email sentence; a check that can't finish escalates as `ContractCheckIncomplete`.
- **Ingestion is a sync of the whole folder.** Unchanged documents (by fingerprint, which includes the chunking and embedding settings) cost nothing; removed documents are deleted; a document whose embedding fails keeps its old version and is reported. The web app ingests `samples/knowledge` at startup; the CLI has `ingest <folder>`.
