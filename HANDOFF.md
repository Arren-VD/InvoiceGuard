# Handoff: InvoiceGuard

## Goal
An AI invoice pipeline in C#/.NET: read PDF/image invoices, extract the data with one model agent, check it with a second (verifier) agent plus plain-code rules, then auto-approve or escalate with a drafted vendor email. Built with Claude Code and Claude-powered PR reviews as a portfolio showcase.

Rules, stack and layout are in `AGENTS.md`, the design in `docs/architecture.md`, past decisions in `docs/decisions.md`. Don't repeat them here.

## Current state (2026-12-21)
- PRs #1 to #24 merged. `build` is a required check on main (repo public).
- Branch `claude/project-thread-4gw7ac` (not pushed yet): clean-architecture refactor. Core has no packages; `InvoiceGuard.Infrastructure` holds the model clients, SQLite, `invoiceguard.json` and `AddInvoiceGuard()`; one test project per production project; CSP and security headers on the web app. No behaviour change in the pipeline. See `docs/decisions.md` 2026-12-21.
- Run: `dotnet run --project src/InvoiceGuard.Web` (http://localhost:5080, seeds `samples/demo-data.json`), or the CLI `seed` / `process` / `extract`. Settings: `src/InvoiceGuard.Infrastructure/invoiceguard.json`, overridable with `InvoiceGuard__*` env vars.
- Model: `gemini-3.5-flash-lite` (free tier). Limits: `RequestTimeoutSeconds` 90 per attempt, `MaxSecondsPerInvoice` 300, `MaxCostPerInvoiceUsd` 0.50.
- Evals: 12 cases; last full run (first 11) 225/225 fields, 11/11 decisions, $0.023. Case 12 checked alone.
- `dotnet build` clean (0 warnings), `dotnet test` 828/828 (Core 584, Infrastructure 192, Evals 52), `dotnet format` clean.

## Next up
0. Re-run the full eval (12 cases) when the Gemini per-minute quota allows; update `evals/results.md` and the README score.
1. Read side of the audit log: an exceptions list and history in the web UI, cost per run from `model_calls`. Arren asked about it on 2026-12-21; agreed to do it after the refactor.
2. MCP server (`process_invoice`, `list_exceptions`, `approve_invoice`), planned in `AGENTS.md`, not built.
3. The web project has no automated endpoint tests (checked by hand after the refactor: 200 with security headers, health, 403 without header, 415 for non-invoice bytes).
4. Duplicate check only sees auto-approved invoices; manual approvals arrive with `approve_invoice`.
5. PO matching is on the total only; line-level price/quantity drift against PO lines is not checked yet.
6. A timeout during verification reports the extraction as Failed with no invoice, even though it had succeeded (the decision is still a correct `TimedOut` escalation).
7. Portfolio extras: an animated demo GIF; harder eval cases (scans, rotated or blurry images, multi-page).

## Open risks / checks
- Extraction schema is near the structured-outputs limit of 16 union-type (nullable) fields: 15 now.
- Effort for extraction is `medium`; tune on harder eval cases. Verifier uses the same model as the extractor.
- Gemini may report a versioned model id (e.g. `-001`), which prices at the highest configured rate until added to `Pricing`.
- Set a monthly spend limit on the Anthropic Console workspace before any CI workflow calls Claude.
