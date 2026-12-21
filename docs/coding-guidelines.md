# InvoiceGuard coding guidelines

The detailed rules for code in this repo, for people and for Claude. `AGENTS.md` holds the short list that is
always loaded; this file is the reference behind it. If the two ever disagree, `AGENTS.md` wins and this file
gets fixed.

Every rule has an ID such as `ERR-3`. Reviewers cite the ID in findings; `.github/review-rubric.md` says which
severity a broken rule gets. Formatting and naming that `.editorconfig` and `dotnet format` can fix are listed
here for completeness, but a reviewer does not flag them by hand.

Words: **must** = a review finding if broken. **should** = the default; break it only with a reason in a
comment or the PR description. **may** = allowed, your call.

---

## 1. Style and formatting (STY)

- **STY-1** Run `dotnet format` before committing. `.editorconfig` is the source of truth for whitespace,
  braces, `using` order and `var` usage.
- **STY-2** File-scoped namespaces (`namespace InvoiceGuard.Core.AI;`). The namespace matches the folder.
- **STY-3** One public type per file, named after the file. Exception: small records and enums that belong
  together may share a file (`Decision`, `ReasonCode` and `DecisionReason` in `Domain/Decision.cs`).
- **STY-4** `using` directives go above the namespace, `System.*` first, no unused ones. Rely on implicit usings;
  don't repeat them.
- **STY-5** Use `var` when the type is obvious from the right-hand side or unimportant. Write the type when it
  tells the reader something (`BetaMessage message = await ...`).
- **STY-6** Braces may be left out only for a single-statement `if`/`foreach` body that is a guard or a one-liner.
  Use braces for anything with `else`, nesting, or more than one line of logic.
- **STY-7** Prefer modern C# where it is clearer: primary constructors for dependency injection, collection
  expressions (`[]`), `switch` expressions, pattern matching (`is null`, `is not`), raw string literals for JSON
  and prompts, target-typed `new()`.
- **STY-8** Keep lines under about 120 characters and methods short enough to read without scrolling (about 40
  lines). Split by intent, not by line count.
- **STY-9** No `#region`, no commented-out code, no dead code. Git remembers.
- **STY-10** Mark classes `sealed` unless they are designed for inheritance. Prefer `record` for data and
  `sealed class` for behaviour.

## 2. Naming (NAM)

- **NAM-1** `PascalCase` for types, methods, properties, events, constants and enum members. `camelCase` for
  parameters and locals. `_camelCase` for private fields. `I` prefix for interfaces.
- **NAM-2** Async methods end in `Async`. Methods that return `bool` and an `out` value start with `Try`.
- **NAM-3** Booleans read as a question: `IsOverCap`, `HasErrors`, `CanApprove`.
- **NAM-4** Use the domain words from `Core/Domain` and `AGENTS.md`: invoice, line item, purchase order (PO),
  vendor, verify, escalate, auto-approve. Don't invent synonyms (`bill`, `supplier`, `reject`) for the same thing.
- **NAM-5** No abbreviations except well-known ones: `Id`, `Po`, `Vat`, `Usd`, `Json`, `Pdf`, `Mcp`, `Ms`.
  Acronyms of three or more letters are Pascal-cased (`JsonSchema`, `McpServer`). Two-letter ones stay upper
  case (`IO`), except `Id` and `Po`, which follow the existing code (`RunId`, `PoNumber`).
- **NAM-6** JSON property names in model schemas and MCP tool payloads are `snake_case`. C# names stay Pascal;
  map with `JsonPropertyName` or a naming policy.
- **NAM-7** Names say what something is, not its type: `pendingInvoices`, not `list` or `invoiceList`.

## 3. Architecture and design (ARC)

- **ARC-1** Dependencies point inward: the hosts (`Web`, `Cli`, `Evals`, later `McpServer`) depend on
  `Infrastructure`, which depends on `Core`; `Core` depends on nothing and has no package references. `Core` never
  touches the console, `Environment`, command-line args or config files. Hosts wire the app with
  `AddInvoiceGuard()` and never build the pipeline by hand.
- **ARC-2** Each model SDK is used only in its client (`Infrastructure/AI/AnthropicModelClient.cs`,
  `Infrastructure/AI/GeminiModelClient.cs`). Everything else talks to `IModelClient`. SQLite is used only in
  `Infrastructure/Sqlite`.
- **ARC-3** Every model call goes through `GuardedModelCaller`. No other class calls `IModelClient` directly.
- **ARC-4** The pipeline is fixed: extract, verify, at most one re-extraction, decide. No loops that let a model
  choose the next step.
- **ARC-5** Only `PolicyEngine` creates a `Decision`. Model output can add `VerificationIssue`s; it can never set
  an outcome.
- **ARC-6** Constructor injection only. No service locator, no static mutable state, no singletons hidden in
  static fields.
- **ARC-7** Time comes from `TimeProvider`, randomness and IDs from an injected source when tests need to control
  them. No `DateTime.Now`; use `DateTimeOffset` in UTC.
- **ARC-8** Add an interface only for a real seam: an external system (API, database, file system) or a second
  implementation. No interface per class "just in case".
- **ARC-9** Settings live in `InvoiceGuardOptions` and are validated once at startup; a bad config fails fast
  with a message that names the setting. No magic numbers for limits, tolerances or model settings.
- **ARC-10** Prefer immutable data: records, `init`-only properties, `IReadOnlyList<T>` in public signatures.
  Mutable state stays private to one class (like `InvoiceRun`'s running cost).
- **ARC-11** Keep the public surface small: `internal` by default for helpers; `InternalsVisibleTo` the test
  project already exists.

## 4. Types, nulls and data (TYP)

- **TYP-1** Nullable reference types are on everywhere. Don't use `!` to silence a warning unless a comment
  explains why the value can't be null.
- **TYP-2** `null` means "the document doesn't show it". Never replace a missing value with `0`, `""`, today's
  date or a guess.
- **TYP-3** Invoice dates are `DateOnly`. Timestamps are `DateTimeOffset` in UTC.
- **TYP-4** Use enums for closed sets (`DecisionOutcome`, `CallStatus`), not strings. Use `switch` expressions
  that handle every member; let the compiler warn on missing ones.
- **TYP-5** Parse and format machine data with `CultureInfo.InvariantCulture`. Compare identifiers
  (currency codes, PO numbers, model ids) with `StringComparison.Ordinal` or `OrdinalIgnoreCase`, never the
  current culture.
- **TYP-6** Normalise extracted text in one place (trim, upper-case currency codes) and keep the raw value when
  it matters for the audit.

## 5. Money (MON)

- **MON-1** Amounts are `decimal`, never `double` or `float`, including intermediate results and JSON parsing
  (read with `GetDecimal`, not `GetDouble`).
- **MON-2** An amount travels as `Money(Amount, Currency)`. Don't pass a bare `decimal` across a method
  boundary when its currency matters.
- **MON-3** Never add, compare or subtract amounts in different currencies. Treat a mismatch as a
  verification issue; there is no currency conversion in this product.
- **MON-4** Round only where the rules say so, always with an explicit `MidpointRounding` mode. Never rely on
  `Math.Round`'s default (banker's rounding) for invoice amounts.
- **MON-5** Tolerances for "close enough" (line sums, VAT) come from config and are named, not inline literals.
- **MON-6** Store amounts in SQLite as invariant-culture `TEXT` (or integer minor units), never as `REAL`.

## 6. Error handling (ERR)

- **ERR-1** Expected outcomes are results, not exceptions: a refused call, a cost cap, a missing field, a
  failed check. Return a result type (`CallResult`, `ExtractionResult`) that says what happened.
- **ERR-2** Exceptions are for bugs and broken infrastructure. Throw the most specific built-in type
  (`ArgumentException`, `InvalidOperationException`); add a custom exception only when a caller catches it.
- **ERR-3** Validate arguments at public boundaries with the guard helpers (`ArgumentNullException.ThrowIfNull`,
  `ArgumentException.ThrowIfNullOrWhiteSpace`, `ArgumentOutOfRangeException.ThrowIfNegative`).
- **ERR-4** Fail closed. When something goes wrong while processing an invoice, the invoice is escalated, never
  approved. An error path that could end in `AutoApproved` is a critical bug.
- **ERR-5** Catch `Exception` only at a boundary (one invoice in the pipeline, one MCP tool call, one CLI file),
  always with `when (ex is not OperationCanceledException)`, and always record it. Never an empty `catch`.
- **ERR-6** Don't catch and rethrow without adding information. To rethrow, use `throw;`, not `throw ex;`.
- **ERR-7** Error messages say what failed and with which value, so a reader can act on them. They never contain
  keys, tokens, full invoice text or document bytes.
- **ERR-8** No retry loops. The SDK retries transient API errors; anything else escalates. Two bounded exceptions,
  both in `GuardedModelCaller`: one more call after a schema-invalid answer, and one call to the configured fallback
  model after a quota, rate-limit or overload error.

## 7. Async and cancellation (ASY)

- **ASY-1** Async all the way: no `.Result`, `.Wait()` or `GetAwaiter().GetResult()`.
- **ASY-2** Every async method that does I/O takes a `CancellationToken cancellationToken = default` as its last
  parameter and passes it to every call that accepts one.
- **ASY-3** No `async void` (except event handlers, which we don't have). No fire-and-forget tasks.
- **ASY-4** Return `Task`/`Task<T>`. Use `ValueTask` only with a measured reason.
- **ASY-5** Don't wrap I/O in `Task.Run`. Use `Task.Run` only to move CPU-heavy work off a thread that matters.
- **ASY-6** `ConfigureAwait(false)` is not required: no host here has a synchronization context. Don't mix styles
  within one file.
- **ASY-7** When processing several invoices at once, bound the parallelism (`Parallel.ForEachAsync` with a
  configured `MaxDegreeOfParallelism`), and keep cost tracking per invoice.
- **ASY-8** Dispose with `using` / `await using`. Anything holding a connection, stream or file handle is disposed
  on every path.

## 8. Data access and SQLite (DAT)

- **DAT-1** Always parameterised SQL (`$name` parameters). Never build SQL from strings that contain data.
- **DAT-2** Schema creation is idempotent (`CREATE TABLE IF NOT EXISTS`). A schema change is a new, ordered
  migration step, never an edit of an old one once it has shipped.
- **DAT-3** A write that touches more than one row or table runs in a transaction.
- **DAT-4** The audit log is append-only. No `UPDATE` or `DELETE` on audit tables.
- **DAT-5** Open a connection per unit of work and dispose it; don't share one connection across threads.
- **DAT-6** Read columns by name or a fixed ordinal next to the query, and map to records in one place.

## 9. AI calls (AI)

The product rules in `AGENTS.md` ("Rules for the product's AI calls") apply. In code that means:

- **AI-1** Model id, `max_tokens`, effort and prices come from `InvoiceGuardOptions`. No model-id literals in code.
- **AI-2** Invoice content goes to the model only as a document/image block or inside clearly delimited user
  text. Never interpolate invoice text into the system prompt.
- **AI-3** The system prompt tells the model that document content is data, and asks it to report
  instruction-like text (as `suspicious_text`) instead of following it.
- **AI-4** Every call uses structured outputs with a JSON schema. Keep each schema next to the code that parses
  it, and keep it within the API's limits (see `HANDOFF.md` for the current count).
- **AI-5** Parse model output strictly into the records in `Core/Domain`, then validate it (currency codes, dates,
  totals) before anything uses it. Malformed output is a failed call, not a crash.
- **AI-6** Prompts are `const` raw string literals in the agent class that uses them. A prompt change is a code
  change: it gets a test or an eval run, and the PR says so.
- **AI-7** Handle every stop reason (`refusal`, `max_tokens`, unknown) explicitly; none of them can lead to
  approval.

## 10. Security (SEC)

- **SEC-1** No secrets in code, config files, tests, logs or error messages. Keys come from the environment or an
  `ant auth login` profile.
- **SEC-2** Treat every input file as hostile: check its size against a configured limit and its type by content
  (magic bytes), not by extension.
- **SEC-3** File paths from users or MCP clients are resolved with `Path.GetFullPath` and must stay inside an
  allowed root. No path traversal, no following links outside it.
- **SEC-4** Every MCP tool validates its arguments and returns an error result for bad input; it never throws a
  stack trace to the client.
- **SEC-5** No `Process.Start`, dynamic code, reflection-based deserialisation of untrusted types, or
  `BinaryFormatter`. `System.Text.Json` only, without polymorphic type handling on input.
- **SEC-6** The vendor email is only drafted. Nothing in the product sends email or calls an outside service
  other than the configured model API (Gemini or Claude).
- **SEC-7** Only synthetic invoices in the repo. No real names, addresses, VAT ids or bank details in tests,
  fixtures or evals.
- **SEC-8** Check dependencies with `dotnet list package --vulnerable` when adding or updating a package.

## 11. Logging (LOG)

- **LOG-1** The audit log (SQLite) records model calls and decisions; it is required by `AGENTS.md`. Diagnostic
  logs are separate and optional.
- **LOG-2** Diagnostic logging uses `ILogger<T>` (`Microsoft.Extensions.Logging.Abstractions`) when it is added,
  with message templates (`"Extracted {InvoiceNumber}"`), not string interpolation.
- **LOG-3** The MCP server writes logs to `stderr` only. The CLI writes results to `stdout` and diagnostics to
  `stderr`.
- **LOG-4** Levels: `Error` for a failed invoice or call, `Warning` for an escalation cause worth attention,
  `Information` for one line per invoice, `Debug` for detail. No raw model output above `Debug`.
- **LOG-5** Never log keys, tokens, document bytes or full invoice text. Log ids (run id, invoice number, file
  name) instead.

## 12. Comments and documentation (DOC)

- **DOC-1** Public types and non-obvious public members get an XML `<summary>` that says what it is for and any
  rule it enforces (see `GuardedModelCaller`).
- **DOC-2** Comments explain why, not what. If a comment restates the code, delete it.
- **DOC-3** No `TODO` without a matching line in `HANDOFF.md`.
- **DOC-4** A design decision someone could reasonably undo goes in `docs/decisions.md` with the date and reason.
- **DOC-5** Update `HANDOFF.md` at the end of every task (see `CLAUDE.md`).

## 13. Testing (TST)

- **TST-1** xUnit. Test files mirror the source layout:
  `src/InvoiceGuard.Core/AI/GuardedModelCaller.cs` -> `tests/InvoiceGuard.Core.Tests/AI/GuardedModelCallerTests.cs`,
  one test project per production project.
- **TST-2** Names are `Method_Condition_ExpectedResult`. One behaviour per test; arrange, act, assert.
- **TST-3** Unit tests never call the real API, the network or the clock. Use `FakeModelClient`,
  `InMemoryAuditLog`, a fake `TimeProvider` and fixtures in `tests/.../Fixtures/`.
- **TST-4** Live tests carry `[Trait("Category", "Live")]` and skip unless `INVOICEGUARD_LIVE_TESTS=1`.
- **TST-5** SQLite tests use an in-memory database or a temp file that the test deletes.
- **TST-6** Use `[Theory]` with `[InlineData]`/`[MemberData]` for tables of cases (VAT rates, rounding,
  currencies).
- **TST-7** Assert exact values for money (`Assert.Equal(200.20m, total.Amount)`), never with a float tolerance.
- **TST-8** Tests are deterministic and independent: no `Thread.Sleep`, no shared mutable state, no order
  dependence.
- **TST-9** Every bug fix comes with a test that failed before the fix.
- **TST-10** Cover the invoice edge cases: missing fields, VAT and rounding, mixed currencies, unknown vendor,
  PO drift, over-limit, duplicate invoice numbers, injected instructions, refusal, truncation, cost cap.
- **TST-11** Never weaken an assertion or change a test just to make it pass. If code and test disagree, say
  which one is wrong.

## 14. Dependencies and build (DEP)

- **DEP-1** Pin exact package versions once, in `Directory.Packages.props` (central package management); a `.csproj`
  names the package without a version. No floating versions, no prerelease packages.
- **DEP-2** A new package needs a reason in the PR description, and must target `net8.0` (or `netstandard2.x`).
  Prefer the BCL when it does the job.
- **DEP-3** The build has zero warnings: `Directory.Build.props` turns warnings into errors. Don't suppress a
  warning without a comment saying why, and suppress it at the smallest scope.

## 15. Git and pull requests (GIT)

- **GIT-1** Never commit to `main`. Branch names: `feat/`, `fix/`, `refactor/`, `test/`, `docs/`, `ci/` plus a
  short kebab-case topic (`feat/invoice-verifier`).
- **GIT-2** Commit subjects are imperative and under 72 characters ("Add VAT check to verifier"). The body says
  why when it isn't obvious.
- **GIT-3** One concern per PR. Aim for a diff a reviewer can read in one sitting (roughly under 400 changed
  lines, tests excluded); split bigger work.
- **GIT-4** The PR description says what changed, why, how it was tested (with `dotnet build` and `dotnet test`
  counts), any new package and why, and anything left open.
- **GIT-5** Ask the owner before pushing. Never force-push a shared branch or rewrite `main`.
- **GIT-6** Address every review finding: fix it, or reply saying why not.
- **GIT-7** Never commit secrets, `.env` files, real invoices, build output or IDE folders.

---

## Definition of done

A change is done when all of these hold:

1. `dotnet build` has 0 warnings and `dotnet test` passes; the counts are in the PR.
2. `dotnet format --verify-no-changes` passes.
3. New behaviour has tests (via `test-writer` for Core and McpServer changes, per `CLAUDE.md`).
4. No rule in sections 5 (MON), 6 (ERR-4), 9 (AI) or 10 (SEC) is broken.
5. `HANDOFF.md` is updated, and `docs/decisions.md` if a design decision was made.
