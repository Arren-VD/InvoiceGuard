# InvoiceGuard review rubric

Used by the Claude PR review workflow and by local reviews. Tag every finding with exactly one severity.

The coding rules are in `docs/coding-guidelines.md`; read the sections that cover the files in the diff. When a
finding breaks one of those rules, cite its ID in the comment (for example `[Major] ERR-4: ...`). The lists below
say which severity a broken rule gets; a rule not listed is Minor.

## Critical (must fix before merge)
Only these count as critical:
- A security hole: injection, unsafe deserialization, secrets in code or logs, missing auth on an MCP tool, path traversal (SEC-1 to SEC-5, DAT-1).
- A leaked key, token or real customer data in the diff (SEC-1, SEC-7, GIT-7).
- Code that breaks `dotnet build` or `dotnet test`.
- Wrong money math: `double`/`float` for amounts, VAT or rounding errors, mixed currencies (MON-1, MON-3, MON-4).
- Possible data loss or corruption in the SQLite store or audit log (DAT-3, DAT-4).
- A model output that can approve an invoice without going through `PolicyEngine`, or an error path that can end in approval (ARC-5, ERR-4, AI-7).
- Invoice text that is treated as an instruction to the model (AI-2, AI-3).

## Major
A bug that gives wrong results in some cases, a missing null check on extracted fields, a Claude call without `max_tokens`, effort, audit logging or the cost cap, a unit test that calls the live API, logging to stdout in the MCP server.

Guideline rules that are Major when broken: ARC-1 to ARC-4, ARC-7, TYP-2, TYP-5, MON-2, MON-5, MON-6, ERR-1, ERR-5, ERR-7, ERR-8, ASY-1 to ASY-3, ASY-8, DAT-2, DAT-5, AI-1, AI-4 to AI-6, SEC-6, SEC-8, LOG-3, LOG-5, TST-3, TST-4, TST-9, TST-11, DEP-1, DEP-2.

## Minor
Naming, small duplication, missing test for an edge case, unclear error message, and any other guideline rule that a formatter can't fix (for example NAM-4, ARC-8, ERR-3, DOC-1, TST-2).

## Suggestion
Optional improvements and matters of taste, including "should" rules where the author may have had a reason. Say it is optional.

## Don't flag
- Formatting, `using` order, `var` choice or anything else `.editorconfig` and `dotnet format` handle (most of STY and NAM-1).
- Anything outside the diff unless the diff makes it worse. Existing code that predates a guideline is not a finding.
