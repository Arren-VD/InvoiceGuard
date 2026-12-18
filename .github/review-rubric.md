# InvoiceGuard review rubric

Used by the Claude PR review workflow and by local reviews. Tag every finding with exactly one severity.

## Critical (must fix before merge)
Only these count as critical:
- A security hole: injection, unsafe deserialization, secrets in code or logs, missing auth on an MCP tool.
- A leaked key, token or real customer data in the diff.
- Code that breaks `dotnet build` or `dotnet test`.
- Wrong money math: `double`/`float` for amounts, VAT or rounding errors, mixed currencies.
- Possible data loss or corruption in the SQLite store or audit log.
- A model output that can approve an invoice without going through `PolicyEngine`.
- Invoice text that is treated as an instruction to the model.

## Major
A bug that gives wrong results in some cases, a missing null check on extracted fields, a Claude call without `max_tokens`, effort, audit logging or the cost cap, a unit test that calls the live API, logging to stdout in the MCP server.

## Minor
Naming, small duplication, missing test for an edge case, unclear error message.

## Suggestion
Optional improvements and matters of taste. Say it is optional.

## Don't flag
Formatting a formatter would fix, or anything outside the diff unless the diff makes it worse.
