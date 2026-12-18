# Handoff: InvoiceGuard

## Goal
An AI invoice pipeline in C#/.NET: read PDF/image invoices, extract the data with one Claude agent, check it with a second (verifier) agent plus plain-code rules, then auto-approve or escalate with a drafted vendor email. Exposed as an MCP server. Built with Claude Code and Claude-powered PR reviews as a portfolio showcase.

Rules, stack and architecture are in `AGENTS.md`. Don't repeat them here.

## Tooling
- Product AI: Claude via the Anthropic C# SDK (default model `claude-opus-5-5`, set in config).
- Coding agent: Claude Code, with subagents in `.claude/agents/`.
- CI (planned): GitHub Actions with `anthropics/claude-code-action@v1` for PR reviews.

## Current state (2026-12-18)
- Switched from Ollama/OpenCode and Gemini to Claude only. The old `.opencode/` folder and `opencode.jsonc` can be deleted.
- Code is still the `dotnet new console` template. No packages, no tests, no git repo yet.

## Next up
1. `git init`, .NET `.gitignore`, push to a private GitHub repo, install the Claude GitHub App.
2. Restructure into the `src/` and `tests/` layout from `AGENTS.md`; add the xUnit project.
3. `Models.cs` and `InvoiceExtractor` with 3 synthetic sample invoices and their expected JSON.

## Open risks / checks
- Set a monthly spend limit on the Anthropic Console workspace before any CI workflow calls Claude.
- Decide the verifier's model: same model with a different prompt, or a second model for independence. Measure on the eval set.
- Cap the coder -> test-writer cycle at 2 rounds per task; log anything unresolved here.
