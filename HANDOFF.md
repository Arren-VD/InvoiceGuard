# Handoff: InvoiceGuard

## Goal
An AI invoice pipeline in C#/.NET: read PDF/image invoices, extract the data with one model agent, check it with a second (verifier) agent plus plain-code rules, then auto-approve or escalate with a drafted vendor email. Exposed as an MCP server. Built with Claude Code and Claude-powered PR reviews as a portfolio showcase.

Rules, stack and architecture are in `AGENTS.md`. Don't repeat them here. Past decisions: `docs/decisions.md`.

## Current state (2026-12-19)
- PRs #1 to #11 merged. PR #13 (`feat/gemini-client-retry`: Gemini SDK retries + sample invoice) open. `feat/invoice-pipeline` (on top of #13) wires the full pipeline; not pushed yet.
- Portfolio plan, in Arren's order: 2 full pipeline in CLI (this branch), 4 simple web UI/API, 5 polish (required CI check, badges, license), 1 README (demo GIF, diagram, quick start), 3 eval set (~10 synthetic invoices + accuracy score). One PR each.
- Core: `Models.cs`, `InvoiceGuardOptions`, `AI/` (IModelClient, Anthropic + Gemini clients, GuardedModelCaller), `Cost/`, `Audit/SqliteAuditLog` (model_calls + decisions, both append-only), `Data/PoDatabase` (vendors, POs, auto-approve limits), `InvoiceExtractor`, `InvoiceVerifier`, `PolicyEngine`, `VendorEmailDrafter`, `InvoicePipeline`.
- CLI: `seed samples/demo-data.json`, then `process <file-or-folder>` (or `extract` for extraction only). Config `DatabasePath` (was `AuditDatabasePath`) holds POs, audit and decisions.
- First successful live run 2026-12-19 (Gemini, `samples/sample-invoice-moonbeam.pdf`): extracted correctly, verified, AutoApproved, about $0.017. Re-running it escalates as `DuplicateInvoice`, as intended.
- `dotnet build` clean (0 warnings), `dotnet test` 514/514, `dotnet format` clean.

## Next up
1. Step 4: simple web UI or API (upload a PDF, see fields, issues and decision).
2. Duplicate check only sees auto-approved invoices; manual approvals arrive with the MCP `approve_invoice` tool.
3. PO matching is on the total only; line-level price/quantity drift against PO lines is not checked yet.

## Open risks / checks
- Extraction schema is near the structured-outputs limit of 16 union-type (nullable) fields: 15 now.
- Effort for extraction is `medium`. Tune on the eval set. Verifier uses the same model as the extractor.
- Gemini may report a versioned model id (e.g. `-001`), which prices at the highest configured rate until added to `Pricing`.
- Set a monthly spend limit on the Anthropic Console workspace before any CI workflow calls Claude.
- `build.yml` runs build, test and format on every PR. Make its `build` check required on `main` (branch protection, Arren).
