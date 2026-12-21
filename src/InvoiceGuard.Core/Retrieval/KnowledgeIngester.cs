using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Cost;

namespace InvoiceGuard.Core.Retrieval;

/// <summary>
/// Brings the index in line with a set of knowledge documents: chunk, embed, store. The set is the whole knowledge
/// base, so a document that is no longer in it is removed: stale clauses must not keep answering. A document whose
/// fingerprint (its text, its metadata and the chunking and embedding settings) is unchanged is skipped, so a rerun
/// costs nothing. A document whose embedding fails keeps its old version and is reported; the run then stops at the
/// first cost cap or daily limit instead of trying the rest.
/// </summary>
public sealed class KnowledgeIngester(IKnowledgeIndex index, GuardedModelCaller caller, InvoiceGuardOptions options)
{
    public const string AgentName = "embed-document";

    private readonly RetrievalSettings _settings = options.Retrieval
        ?? throw new InvalidOperationException("Config 'Retrieval' is required for ingestion.");

    public async Task<IngestionReport> IngestAsync(InvoiceRun run, IReadOnlyList<KnowledgeDocument> documents,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(documents);
        var duplicate = documents.GroupBy(d => d.DocumentId, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new ArgumentException($"Two knowledge documents have the id '{duplicate.Key}'.", nameof(documents));

        var indexed = await index.GetFingerprintsAsync(cancellationToken);
        int added = 0, updated = 0, unchanged = 0, clauses = 0;
        var errors = new List<string>();
        foreach (var document in documents.OrderBy(d => d.DocumentId, StringComparer.Ordinal))
        {
            var fingerprint = Fingerprint(document);
            var known = indexed.TryGetValue(document.DocumentId, out var previous);
            if (known && string.Equals(previous, fingerprint, StringComparison.Ordinal))
            {
                unchanged++;
                continue;
            }

            var (embedded, error, mustStop) = await EmbedAsync(run, document, cancellationToken);
            if (embedded is null)
            {
                errors.Add($"{document.DocumentId}: {error}");
                if (mustStop)
                    break;
                continue;
            }

            await index.ReplaceDocumentAsync(document, fingerprint, _settings.EmbeddingModel, embedded, cancellationToken);
            clauses += embedded.Count;
            if (known) updated++; else added++;
        }

        var current = documents.Select(d => d.DocumentId).ToHashSet(StringComparer.Ordinal);
        var removed = 0;
        foreach (var stale in indexed.Keys.Where(id => !current.Contains(id)).Order(StringComparer.Ordinal))
        {
            await index.RemoveDocumentAsync(stale, cancellationToken);
            removed++;
        }

        return new IngestionReport(added, updated, unchanged, removed, clauses, errors);
    }

    private async Task<(IReadOnlyList<EmbeddedClause>? Clauses, string? Error, bool MustStop)> EmbedAsync(
        InvoiceRun run, KnowledgeDocument document, CancellationToken cancellationToken)
    {
        var parts = DocumentChunker.Split(document, _settings.MaxClauseChars);
        var embedded = new List<EmbeddedClause>(parts.Count);
        foreach (var batch in parts.Chunk(_settings.EmbeddingBatchSize))
        {
            var request = new EmbeddingRequest(_settings.EmbeddingModel, [.. batch.Select(c => c.SearchText)],
                EmbeddingPurpose.Document, _settings.EmbeddingDimensions);
            var result = await caller.EmbedAsync(run, AgentName, request, cancellationToken);
            // A clause whose call is not on record or whose cost is unknown is not stored (fail closed).
            if (result.Vectors is not { } vectors || result.Call.Status != CallStatus.Completed)
            {
                var stop = result.Call.Status is CallStatus.SkippedCostCap or CallStatus.SkippedDailyLimit
                    or CallStatus.CostUnknown || run.IsOverCap;
                return (null, result.Error ?? result.Call.Error, stop);
            }
            embedded.AddRange(batch.Zip(vectors, (clause, vector) => new EmbeddedClause(clause, vector)));
        }
        return (embedded, null, false);
    }

    /// <summary>Changes whenever the document or a setting that shapes its clauses or vectors changes.</summary>
    internal string Fingerprint(KnowledgeDocument document)
    {
        var text = string.Join('\u001f',
            DocumentChunker.Version.ToString(CultureInfo.InvariantCulture),
            _settings.MaxClauseChars.ToString(CultureInfo.InvariantCulture),
            _settings.EmbeddingModel,
            _settings.EmbeddingDimensions.ToString(CultureInfo.InvariantCulture),
            document.DocumentId, document.Title, document.Kind.ToString(), document.VendorId ?? "",
            document.EffectiveFrom?.ToString("O", CultureInfo.InvariantCulture) ?? "",
            document.EffectiveTo?.ToString("O", CultureInfo.InvariantCulture) ?? "",
            document.Text);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}

/// <summary>What an ingestion run changed. <see cref="Errors"/> lists the documents that kept their old version.</summary>
/// <param name="Clauses">Clauses written by this run (added and updated documents).</param>
public sealed record IngestionReport(int Added, int Updated, int Unchanged, int Removed, int Clauses,
    IReadOnlyList<string> Errors)
{
    public bool Succeeded => Errors.Count == 0;
}
