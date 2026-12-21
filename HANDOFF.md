# Handoff: InvoiceGuard

## Goal
An AI invoice pipeline in C#/.NET: read PDF/image invoices, extract the data with one model agent, check it with a second (verifier) agent plus plain-code rules, then auto-approve or escalate with a drafted vendor email. Built with Claude Code and Claude-powered PR reviews as a portfolio showcase.

Rules, stack and layout are in `AGENTS.md`, the design in `docs/architecture.md`, past decisions in `docs/decisions.md`. Don't repeat them here.

## Current state (2026-12-21)
- PRs #1 to #26 merged (26: harder evals, review queue). `build` is a required check on main (repo public).
- Branch `claude/project-thread-sfpwwz` (PR #27): strict output validation with one retry, daily cost and call limits, an optional fallback model, injection scan in German, French and Dutch. See `docs/decisions.md` 2026-12-21.
- Branch `claude/project-thread-d0ej9s` (on top of #27, not pushed yet): RAG over vendor contracts and purchasing policies. Markdown docs in `samples/knowledge`, section chunking, Gemini embeddings + SQLite FTS5 in one index, RRF fusion, vendor/date filter, model reranker, and a contract-terms check whose findings must quote a retrieved clause. New reason codes `ContractTermsViolation`, `ContractCheckIncomplete`. See `docs/decisions.md` 2026-12-21 (RAG).
- Run: `dotnet run --project src/InvoiceGuard.Web` (http://localhost:5080, seeds `samples/demo-data.json`), or the CLI `seed` / `ingest` / `process` / `extract`. Settings: `src/InvoiceGuard.Infrastructure/invoiceguard.json`, overridable with `InvoiceGuard__*` env vars.
- Model: `gemini-3.5-flash-lite` (free tier), no fallback set. Limits: `RequestTimeoutSeconds` 90 per attempt, `MaxSecondsPerInvoice` 300, `MaxCostPerInvoiceUsd` 0.50, `MaxDailyCostUsd` 2.00, `MaxDailyModelCalls` 200 (UTC day).
- Evals: 20 cases; run 2026-12-21 12:33 UTC (`--pause 20`): 554/555 fields, 19/20 decisions, $0.067. Case 17 escalated because the model returned `tax_total` null once (fail closed); 3 repeat extractions of it were all correct.
- `dotnet build` clean (0 warnings), `dotnet test` 1390/1390 (Core 954, Infrastructure 342, Evals 94), `dotnet format` clean.
- RAG evals 2026-12-21 15:31 UTC: retrieval (16 queries) MRR keyword 0.92, vector 1.00, hybrid 0.97, hybrid + rerank 1.00 (`evals/retrieval-results.md`). Invoice run with the contract check (2 runs): cases 21-23 always escalated with `ContractTermsViolation`, no false contract violations on 1-20, faithfulness 100 % (55 findings). Both runs lost cases to Gemini 503 "overloaded" errors (10, then 3 extraction failures), so `evals/results.md` still holds the 20-case run; rerun when Gemini is calm.

## Next up
1. Retrieval evals are easy (vector search alone scores MRR 1.0): add harder queries (paraphrases, two vendors with similar contracts, clauses that only match on meaning) before tuning candidates or the reranker.
2. Pick a fallback model and switch it on (`Fallback` in `invoiceguard.json`): a second Gemini model has its own free quota and reads PDFs. Arren removed the Ollama option.
3. Evals that break it: the harder cases all passed, so add rougher ones (crumpled or partly cut photo, handwriting, a credit note, line-level PO drift, a French or Dutch injection).
4. MCP server (`list_exceptions` can use `IAuditQueries`) (`process_invoice`, `list_exceptions`, `approve_invoice`), planned in `AGENTS.md`, not built.
5. The web project has no automated endpoint tests (checked by hand: security headers, health, 403 without header, 415 for non-invoice bytes, 400 for a bad `outcome`/`limit` on the audit endpoints, and the three audit tabs in a browser).
6. Duplicate check only sees auto-approved invoices; manual approvals arrive with `approve_invoice`.
7. PO matching is on the total only; line-level price/quantity drift against PO lines is not checked yet.
8. A timeout during verification reports the extraction as Failed with no invoice, even though it had succeeded (the decision is still a correct `TimedOut` escalation).
9. Portfolio extras: an animated demo GIF; a screenshot of the review queue for the README. The web UI could show today's usage against the daily limits.
10. The review queue lists every escalation; there is no "resolved" state until manual approval exists (`approve_invoice`).

## Open risks / checks
- Extraction schema is near the structured-outputs limit of 16 union-type (nullable) fields: 15 now.
- Effort for extraction is `medium`; tune on harder eval cases. Verifier uses the same model as the extractor.
- Gemini may report a versioned model id (e.g. `-001`), which prices at the highest configured rate until added to `Pricing`.
- Daily limits are checked before each call, so invoices processed at the same time can overshoot by the calls in flight.
- The contract check adds 3 calls per clean invoice (query embedding, reranker, checker), so `MaxDailyModelCalls` 200 now covers about 35 to 40 invoices a day.
- Gemini's embed API reports no token counts; the audit log estimates them as characters / 4, so embedding cost is approximate (and $0 on the free tier).
- A reranker failure (for example a 503) fails the contract check, which escalates the invoice. Falling back to the fused order instead would be kinder; left fail-closed for now.
- Changing `EmbeddingModel`, `EmbeddingDimensions` or `MaxClauseChars` re-embeds every document on the next ingest (they are part of the fingerprint): about 42 embed inputs today.
- Set a monthly spend limit on the Anthropic Console workspace before any CI workflow calls Claude.
