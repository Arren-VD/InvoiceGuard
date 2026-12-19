# Handoff: InvoiceGuard

## Goal
An AI invoice pipeline in C#/.NET: read PDF/image invoices, extract the data with one Claude agent, check it with a second (verifier) agent plus plain-code rules, then auto-approve or escalate with a drafted vendor email. Exposed as an MCP server. Built with Claude Code and Claude-powered PR reviews as a portfolio showcase.

Rules, stack and architecture are in `AGENTS.md`. Don't repeat them here. Past decisions: `docs/decisions.md`.

## Current state (2026-12-18)
- PRs #1 to #8 merged. Branch `feat/invoice-verifier` adds `InvoiceVerifier`; `feat/gemini-model-client` (on top of it) adds `GeminiModelClient`. Neither pushed yet.
- Coding rules: `docs/coding-guidelines.md` (rule IDs cited in reviews), summary in `AGENTS.md`, severities in `.github/review-rubric.md`. `.editorconfig` and `Directory.Build.props` (warnings as errors, code style enforced in build).
- Layout: `src/InvoiceGuard.Core`, `src/InvoiceGuard.Cli`, `tests/InvoiceGuard.Core.Tests` (xUnit).
- Core has: `Models.cs`, `InvoiceGuardOptions`, `AI/IModelClient` + `AnthropicModelClient` (SDK 13.22.0, beta endpoint for server-side refusal fallback), `AI/GuardedModelCaller` (cost cap check, cost estimate, audit row per call), `Cost/` (InvoiceRun, CostCalculator), `Audit/SqliteAuditLog`, `InvoiceExtractor` (structured outputs, untrusted-content prompt, `suspicious_text` field, optional `correctionHint` for the one re-extraction).
- CLI: `dotnet run --project src/InvoiceGuard.Cli -- extract <file-or-folder>`; config in `src/InvoiceGuard.Cli/appsettings.json`.
- `dotnet build` clean (0 warnings, now enforced), `dotnet test` 331/331 passing on `feat/gemini-model-client` (fake model client, no API calls).
- Audit write failure and cost-estimate failure both fail closed (`CallStatus.AuditFailed` / `CostUnknown` -> extraction `Failed`; a cost-unknown run makes no more calls). Pricing must be >= 0 (validated). The audit table rejects UPDATE/DELETE via triggers; the CLI isolates per-file errors and handles Ctrl+C. `InvoiceVerifier` runs `DeterministicChecks.RunAll` (required fields, currencies, line/subtotal/VAT/total arithmetic within `AmountTolerance`) then one model pass that lists extraction mismatches; any failure of that pass adds an Error issue (fail closed).
- Runtime provider: config `Provider` (`gemini` default, or `anthropic`); CLI picks the client. Gemini key: `GEMINI_API_KEY` (read by the SDK). Only synthetic invoices. The Gemini SDK makes one attempt unless retry options are set, so `GeminiModelClient` sets them (4 attempts, backoff 2s/4s/8s, on 408/429/5xx). First live run (2026-12-19, `samples/sample-invoice-moonbeam.pdf`) got a 503 "high demand" before retries existed; no successful live call yet.

## Next up
1. Re-run the live smoke test: `dotnet run --project src/InvoiceGuard.Cli -- extract samples/sample-invoice-moonbeam.pdf` (synthetic; expected total EUR 2,420.00). A fallback model was deferred until the eval set shows retries are not enough.
2. `evals/`: 3+ synthetic sample invoices (PDF + PNG) with expected JSON, and a small eval runner. Not done in this PR.
3. `PolicyEngine`, `PoDatabase`, pipeline with at most one re-extraction.

## Open risks / checks
- Extraction schema is near the structured-outputs limit of 16 union-type (nullable) fields: 15 now. Adding a nullable field means removing one or restructuring.
- With server-side fallback, a refused call is re-served by another model; cost is priced by the served model (highest configured rate if unknown). Check how `usage` reports both attempts once live.
- Effort for extraction is `medium` (the Opus 5.5 default). Tune on the eval set.
- Verifier uses the same model as the extractor. Measure a second model on the eval set.
- Gemini JSON-schema support is a subset (it lists `$defs`, `$ref`, `anyOf`, `format`, `additionalProperties`; type arrays like `["string","null"]` are not confirmed). First live call checks the extractor schema. Gemini may report a versioned model id (e.g. `-001`), which prices at the highest configured rate until added to `Pricing`.
- Set a monthly spend limit on the Anthropic Console workspace before any CI workflow calls Claude.
- `build.yml` runs build, test and format on every PR. Make its `build` check required on `main` (branch protection, Arren).
