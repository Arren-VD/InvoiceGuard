# Handoff: InvoiceGuard

## Goal
An AI invoice pipeline in C#/.NET: read PDF/image invoices, extract the data with one Claude agent, check it with a second (verifier) agent plus plain-code rules, then auto-approve or escalate with a drafted vendor email. Exposed as an MCP server. Built with Claude Code and Claude-powered PR reviews as a portfolio showcase.

Rules, stack and architecture are in `AGENTS.md`. Don't repeat them here. Past decisions: `docs/decisions.md`.

## Current state (2026-12-18)
- PRs #1 to #6 merged (review workflow, Core + extractor, review fixes, `@claude apply`, coding guidelines, CI build). Branch `fix/cost-estimate-fail-closed` fixes a Major finding from the PR #5 review.
- Coding rules: `docs/coding-guidelines.md` (rule IDs cited in reviews), summary in `AGENTS.md`, severities in `.github/review-rubric.md`. `.editorconfig` and `Directory.Build.props` (warnings as errors, code style enforced in build).
- Layout: `src/InvoiceGuard.Core`, `src/InvoiceGuard.Cli`, `tests/InvoiceGuard.Core.Tests` (xUnit).
- Core has: `Models.cs`, `InvoiceGuardOptions`, `AI/IModelClient` + `AnthropicModelClient` (SDK 13.22.0, beta endpoint for server-side refusal fallback), `AI/GuardedModelCaller` (cost cap check, cost estimate, audit row per call), `Cost/` (InvoiceRun, CostCalculator), `Audit/SqliteAuditLog`, `InvoiceExtractor` (structured outputs, untrusted-content prompt, `suspicious_text` field, optional `correctionHint` for the one re-extraction).
- CLI: `dotnet run --project src/InvoiceGuard.Cli -- extract <file-or-folder>`; config in `src/InvoiceGuard.Cli/appsettings.json`.
- `dotnet build` clean (0 warnings, now enforced), `dotnet test` 191/191 passing (fake model client, no API calls).
- Audit write failure and cost-estimate failure both fail closed (`CallStatus.AuditFailed` / `CostUnknown` -> extraction `Failed`; a cost-unknown run makes no more calls). Pricing must be >= 0 (validated). The audit table rejects UPDATE/DELETE via triggers; the CLI isolates per-file errors and handles Ctrl+C. `Verification/DeterministicChecks.CurrencyConsistency` exists but nothing calls it until the verifier is built.
- Nothing has called the live API yet. It needs `ant auth login` or `ANTHROPIC_API_KEY` on a Console account with a spend limit.

## Next up
1. Live smoke test of the extractor on a synthetic invoice once Arren has Console credentials.
2. `evals/`: 3+ synthetic sample invoices (PDF + PNG) with expected JSON, and a small eval runner. Not done in this PR.
3. `InvoiceVerifier`: call `DeterministicChecks` (currency done; add line sums, VAT) + second Claude pass; then `PolicyEngine`, `PoDatabase`, pipeline with at most one re-extraction.

## Open risks / checks
- Extraction schema is near the structured-outputs limit of 16 union-type (nullable) fields: 15 now. Adding a nullable field means removing one or restructuring.
- With server-side fallback, a refused call is re-served by another model; cost is priced by the served model (highest configured rate if unknown). Check how `usage` reports both attempts once live.
- Effort for extraction is `medium` (the Opus 5.5 default). Tune on the eval set.
- Decide the verifier's model: same model with a different prompt, or a second model for independence. Measure on the eval set.
- Set a monthly spend limit on the Anthropic Console workspace before any CI workflow calls Claude.
- `build.yml` runs build, test and format on every PR. Make its `build` check required on `main` (branch protection, Arren).
