@AGENTS.md

## Claude Code specifics
- Keep `HANDOFF.md` current. Update it at the end of each task: what changed, what's next, any open risk. Keep it under 60 lines; move finished items to `docs/decisions.md` instead of letting it grow.
- After a clean `dotnet build` of a coherent change in `src/InvoiceGuard.Core` or `src/InvoiceGuard.McpServer`, delegate to the `test-writer` subagent. Give it only: the changed files, the intended behaviour and edge cases, and the public contracts. Don't pass your own reasoning.
- If `test-writer` reports failing tests or a suspected bug, fix the production code yourself and run `test-writer` once more. Stop after 2 rounds and write what's still open in `HANDOFF.md`.
- Don't delegate for doc-only or config-only changes.
- If the same command fails 3 times in a row with the same error, stop and report instead of trying variations.
