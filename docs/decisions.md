# Decisions

## 2026-12-18: Claude only, PR reviews in CI
Switched from Ollama/OpenCode and Gemini to Claude only. PR reviews run with `anthropics/claude-code-action@v1` using a Claude subscription token (PR #1).

## 2026-12-18: Core layout and extractor design
- `IModelClient` is the only seam to Claude. `AnthropicModelClient` is the SDK adapter; tests use a fake. Keeps the SDK out of every other class and out of the tests.
- `GuardedModelCaller` wraps every call: check the per-invoice cap first, call once (the SDK does retries), price the call by the model that served it, write one audit row even when the call fails.
- Amounts are `Money(decimal Amount, string Currency)` so a currency never gets separated from its amount.
- The extractor reports instruction-like text from the invoice in `suspicious_text` instead of silently ignoring it, so the policy engine can escalate on it.
- `Microsoft.Data.Sqlite` and `Microsoft.Extensions.Configuration.*` pinned to 9.0.23: the 11.x releases target only net10.0.
