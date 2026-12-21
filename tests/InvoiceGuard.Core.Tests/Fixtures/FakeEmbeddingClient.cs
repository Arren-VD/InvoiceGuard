using InvoiceGuard.Core.AI;

namespace InvoiceGuard.Core.Tests.Fixtures;

/// <summary>Scripted IEmbeddingClient. Never touches the network.</summary>
public sealed class FakeEmbeddingClient : IEmbeddingClient
{
    private readonly Func<EmbeddingRequest, EmbeddingResponse> _handler;
    public List<EmbeddingRequest> Requests { get; } = [];

    public FakeEmbeddingClient(Func<EmbeddingRequest, EmbeddingResponse> handler) => _handler = handler;

    /// <summary>Returns one non-zero vector per text, sized as requested, and 100 input tokens per call.</summary>
    public FakeEmbeddingClient() : this(Default) { }

    public static EmbeddingResponse Default(EmbeddingRequest request) => new(request.Model,
        [.. request.Texts.Select((_, i) => Enumerable.Repeat((float)(i + 1), request.Dimensions).ToArray())], 100, 7);

    public static FakeEmbeddingClient Throwing(Exception ex) => new(_ => throw ex);

    public static FakeEmbeddingClient Returning(IReadOnlyList<float[]> vectors, long inputTokens = 100) =>
        new(r => new EmbeddingResponse(r.Model, vectors, inputTokens, 7));

    public Task<EmbeddingResponse> EmbedAsync(EmbeddingRequest request, CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        return Task.FromResult(_handler(request));
    }
}
