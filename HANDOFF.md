# Handoff: InvoiceGuard

## Goal
An AI invoice pipeline in C#/.NET: read PDF/image invoices, extract the data with one model agent, check it with a second (verifier) agent plus plain-code rules, then auto-approve or escalate with a drafted vendor email. Exposed as an MCP server. Built with Claude Code and Claude-powered PR reviews as a portfolio showcase.

Rules, stack and architecture are in `AGENTS.md`. Don't repeat them here. Past decisions: `docs/decisions.md`.

## Current state (2026-12-19)
- PRs #1 to #13 merged. PR #14 (`feat/invoice-pipeline`, full pipeline) open. `feat/web-ui` (on top of #14) adds the web UI/API; not pushed yet.
- Portfolio plan, in Arren's order: 2 full pipeline in CLI (PR #14), 4 simple web UI/API (`feat/web-ui`), 5 polish (required CI check, badges, license), 1 README (demo GIF, diagram, quick start), 3 eval set (~10 synthetic invoices + accuracy score). One PR each.
- Core: `Models.cs`, `InvoiceGuardOptions`, `AI/` (IModelClient, Anthropic + Gemini clients, GuardedModelCaller), `Cost/`, `Audit/SqliteAuditLog` (model_calls + decisions, both append-only), `Data/PoDatabase` (vendors, POs, auto-approve limits), `InvoiceExtractor`, `InvoiceVerifier`, `PolicyEngine`, `VendorEmailDrafter`, `InvoicePipeline`.
- CLI: `seed samples/demo-data.json`, then `process <file-or-folder>` (or `extract` for extraction only). Config `DatabasePath` (was `AuditDatabasePath`) holds POs, audit and decisions.
- Web: `dotnet run --project src/InvoiceGuard.Web`, then http://localhost:5080. Seeds `samples/demo-data.json` at startup. `POST /api/invoices` (multipart `file`, header `X-InvoiceGuard` required as a CSRF guard), `GET /api/health`. The POST streams NDJSON: stage lines, then a result line. Localhost only, no login. Upload type is checked by magic bytes, size by `InvoiceGuard:Web:MaxUploadBytes`.
- First successful live run 2026-12-19 (Gemini, `samples/sample-invoice-moonbeam.pdf`): extracted correctly, verified, AutoApproved, about $0.017. Re-running it escalates as `DuplicateInvoice`, as intended.
- Model: `gemini-3.5-flash-lite` since 2026-12-19 (3.8 Flash free quota of 20/day ran out). API errors show as one line (`ModelApiException`); raw detail is in the audit `outcome`. No retry on 429.
- Time limits: `RequestTimeoutSeconds` (90) per model-call attempt, `MaxSecondsPerInvoice` (300) per invoice, then `TimedOut` escalation. Added after Gemini "high demand" 503s made the web page hang on 2026-12-19.
- `dotnet build` clean (0 warnings), `dotnet test` 637/637, `dotnet format` clean.

## Next up
1. Step 5: polish (required CI check on main, badges, license), then step 1 README (use a UI screenshot), then step 3 eval set.
2. The web project has no automated endpoint tests yet (checked by hand: 200, 403 without header, 415 for non-invoice bytes).
3. Duplicate check only sees auto-approved invoices; manual approvals arrive with the MCP `approve_invoice` tool.
4. PO matching is on the total only; line-level price/quantity drift against PO lines is not checked yet.
5. A timeout during verification reports the extraction as Failed with no invoice, even though it had succeeded (the decision is still a correct `TimedOut` escalation). Keep the partial result if the UI should show it.

## Open risks / checks
- Extraction schema is near the structured-outputs limit of 16 union-type (nullable) fields: 15 now.
- Effort for extraction is `medium`. Tune on the eval set. Verifier uses the same model as the extractor.
- Gemini may report a versioned model id (e.g. `-001`), which prices at the highest configured rate until added to `Pricing`.
- Set a monthly spend limit on the Anthropic Console workspace before any CI workflow calls Claude.
- `build.yml` runs build, test and format on every PR. Make its `build` check required on `main` (branch protection, Arren).
