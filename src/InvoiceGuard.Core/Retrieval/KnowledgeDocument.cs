namespace InvoiceGuard.Core.Retrieval;

/// <summary>What a knowledge document is: an agreement with one vendor, or a purchasing policy for all of them.</summary>
public enum KnowledgeKind { Contract, Policy }

/// <summary>
/// A contract or purchasing policy that the contract-terms check retrieves clauses from. The text is Markdown: each
/// <c>## heading</c> starts a section, and a section becomes one or more <see cref="Clause"/>s.
/// </summary>
/// <param name="DocumentId">Stable id, lower-case letters, digits and dashes, such as <c>contract-moonbeam-2026</c>.</param>
/// <param name="VendorId">The vendor a contract is with; null for a policy that applies to every vendor.</param>
/// <param name="EffectiveFrom">First day the document applies; null for no start.</param>
/// <param name="EffectiveTo">Last day the document applies; null for no end.</param>
public sealed record KnowledgeDocument(
    string DocumentId,
    string Title,
    KnowledgeKind Kind,
    string? VendorId,
    DateOnly? EffectiveFrom,
    DateOnly? EffectiveTo,
    string Text);
