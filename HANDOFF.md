# Handoff: InvoiceGuard

## Goal
An AI invoice pipeline in C#/.NET: read PDF/image invoices, extract the data with one Claude agent, check it with a second (verifier) agent plus plain-code rules, then auto-approve or escalate with a drafted vendor email. Exposed as an MCP server. Built with Claude Code and Claude-powered PR reviews as a portfolio showcase.

Rules, stack and architecture are in `AGENTS.md`. Don't repeat them here. Past decisions: `docs/decisions.md`.

## Current state (2026-12-18)
- PRs #1 to #8 merged. Branch `feat/invoice-verifier` adds `InvoiceVerifier` (not pushed yet).
- Coding rules: `docs/coding-guidelines.md` (rule IDs cited in reviews), summary in `AGENTS.md`, severities in `.github/review-rubric.md`. `.editorconfig` and `Directory.Build.props` (warnings as errors, code style enforced in build).
- Layout: `src/InvoiceGuard.Core`, `src/InvoiceGuard.Cli`, `tests/InvoiceGuard.Core.Tests` (xUnit).
- Core has: `Models.cs`, `InvoiceGuardOptions`, `AI/IModelClient` + `AnthropicModelClient` (SDK 13.22.0, beta endpoint for server-side refusal fallback), `AI/GuardedModelCaller` (cost cap check, cost estimate, audit row per call), `Cost/` (InvoiceRun, CostCalculator), `Audit/SqliteAuditLog`, `InvoiceExtractor` (structured outputs, untrusted-content prompt, `suspicious_text` field, optional `correctionHint` for the one re-extraction).
- CLI: `dotnet run --project src/InvoiceGuard.Cli -- extract <file-or-folder>`; config in `src/InvoiceGuard.Cli/appsettings.json`.
- `dotnet build` clean (0 warnings, now enforced), `dotnet test` 290/290 passing (fake model client, no API calls).
- Audit write failure and cost-estimate failure both fail closed (`CallStatus.AuditFailed` / `CostUnknown` -> extraction `Failed`; a cost-unknown run makes no more calls). Pricing must be >= 0 (validated). The audit table rejects UPDATE/DELETE via triggers; the CLI isolates per-file errors and handles Ctrl+C. `InvoiceVerifier` runs `DeterministicChecks.RunAll` (required fields, currencies, line/subtotal/VAT/total arithmetic within `AmountTolerance`) then one model pass that lists extraction mismatches; any failure of that pass adds an Error issue (fail closed).
- Runtime provider: Arren chose Gemini free tier (PoC); see `docs/decisions.md`. Only synthetic invoices. Nothing has called a live API yet.

## Next up
1. `GeminiModelClient` (NuGet `Google.GenAI`, pin a net8 version) behind `IModelClient`, provider picked by config; Gemini pricing in config (free tier = 0, so the cost cap never trips: decide a notional price). Then a live smoke test with a `GEMINI_API_KEY`.
2. `evals/`: 3+ synthetic sample invoices (PDF + PNG) with expected JSON, and a small eval runner. Not done in this PR.
3. `PolicyEngine`, `PoDatabase`, pipeline with at most one re-extraction.

## Open risks / checks
- Extraction schema is near the structured-outputs limit of 16 union-type (nullable) fields: 15 now. Adding a nullable field means removing one or restructuring.
- With server-side fallback, a refused call is re-served by another model; cost is priced by the served model (highest configured rate if unknown). Check how `usage` reports both attempts once live.
- Effort for extraction is `medium` (the Opus 5.5 default). Tune on the eval set.
- Verifier uses the same model as the extractor. Measure a second model on the eval set.
- Structured-output schema rules differ between Anthropic and Gemini (e.g. `$defs`/`anyOf`, `format`). Check the extractor schema against Gemini before the first live call.
- Set a monthly spend limit on the Anthropic Console workspace before any CI workflow calls Claude.
- `build.yml` runs build, test and format on every PR. Make its `build` check required on `main` (branch protection, Arren).
