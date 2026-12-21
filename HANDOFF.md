# Handoff: InvoiceGuard

## Goal
An AI invoice pipeline in C#/.NET: read PDF/image invoices, extract the data with one model agent, check it with a second (verifier) agent plus plain-code rules, then auto-approve or escalate with a drafted vendor email. Built with Claude Code and Claude-powered PR reviews as a portfolio showcase.

Rules, stack and layout are in `AGENTS.md`, the design in `docs/architecture.md`, past decisions in `docs/decisions.md`. Don't repeat them here.

## Current state (2026-12-21)
- PRs #1 to #26 merged (26: harder evals, review queue). `build` is a required check on main (repo public).
- Branch `claude/project-thread-sfpwwz` (not pushed yet): strict output validation with one retry, daily cost and call limits, an optional fallback model (new Ollama provider), injection scan in German, French and Dutch. See `docs/decisions.md` 2026-12-21.
- Run: `dotnet run --project src/InvoiceGuard.Web` (http://localhost:5080, seeds `samples/demo-data.json`), or the CLI `seed` / `process` / `extract`. Settings: `src/InvoiceGuard.Infrastructure/invoiceguard.json`, overridable with `InvoiceGuard__*` env vars.
- Model: `gemini-3.5-flash-lite` (free tier), no fallback set. Limits: `RequestTimeoutSeconds` 90 per attempt, `MaxSecondsPerInvoice` 300, `MaxCostPerInvoiceUsd` 0.50, `MaxDailyCostUsd` 2.00, `MaxDailyModelCalls` 200 (UTC day).
- Evals: 20 cases; run 2026-12-21 12:33 UTC (`--pause 20`): 554/555 fields, 19/20 decisions, $0.067. Case 17 escalated because the model returned `tax_total` null once (fail closed); 3 repeat extractions of it were all correct.
- `dotnet build` clean (0 warnings), `dotnet test` 1095/1095 (Core 741, Infrastructure 284, Evals 70), `dotnet format` clean.

## Next up
1. Pick a fallback: a second Gemini model with its own free quota (reads PDFs) or Ollama (local, images only). Try Ollama live once; its client is only unit-tested.
2. Evals that break it: the harder cases all passed, so add rougher ones (crumpled or partly cut photo, handwriting, a credit note, line-level PO drift, a French or Dutch injection).
3. MCP server (`list_exceptions` can use `IAuditQueries`) (`process_invoice`, `list_exceptions`, `approve_invoice`), planned in `AGENTS.md`, not built.
4. The web project has no automated endpoint tests (checked by hand: security headers, health, 403 without header, 415 for non-invoice bytes, 400 for a bad `outcome`/`limit` on the audit endpoints, and the three audit tabs in a browser).
5. Duplicate check only sees auto-approved invoices; manual approvals arrive with `approve_invoice`.
6. PO matching is on the total only; line-level price/quantity drift against PO lines is not checked yet.
7. A timeout during verification reports the extraction as Failed with no invoice, even though it had succeeded (the decision is still a correct `TimedOut` escalation).
8. Portfolio extras: an animated demo GIF; a screenshot of the review queue for the README. The web UI could show today's usage against the daily limits.
9. The review queue lists every escalation; there is no "resolved" state until manual approval exists (`approve_invoice`).

## Open risks / checks
- Extraction schema is near the structured-outputs limit of 16 union-type (nullable) fields: 15 now.
- Effort for extraction is `medium`; tune on harder eval cases. Verifier uses the same model as the extractor.
- Gemini may report a versioned model id (e.g. `-001`), which prices at the highest configured rate until added to `Pricing`.
- Daily limits are checked before each call, so invoices processed at the same time can overshoot by the calls in flight.
- Set a monthly spend limit on the Anthropic Console workspace before any CI workflow calls Claude.
