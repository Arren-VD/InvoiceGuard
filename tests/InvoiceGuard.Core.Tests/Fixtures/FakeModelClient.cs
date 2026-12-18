using InvoiceGuard.Core.AI;

namespace InvoiceGuard.Core.Tests.Fixtures;

/// <summary>Scripted IModelClient. Never touches the network.</summary>
public sealed class FakeModelClient : IModelClient
{
    private readonly Func<ModelRequest, ModelResponse> _handler;
    public List<ModelRequest> Requests { get; } = [];

    public FakeModelClient(Func<ModelRequest, ModelResponse> handler) => _handler = handler;

    public FakeModelClient(ModelResponse response) : this(_ => response) { }

    public static FakeModelClient Throwing(Exception ex) => new(_ => throw ex);

    public static FakeModelClient ReturningText(string? text, string stopReason = "end_turn",
        string model = "test-model", TokenUsage? usage = null) =>
        new(new ModelResponse(model, text, stopReason, usage ?? new TokenUsage(1000, 500, 0, 0), 42));

    public Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        return Task.FromResult(_handler(request));
    }
}
