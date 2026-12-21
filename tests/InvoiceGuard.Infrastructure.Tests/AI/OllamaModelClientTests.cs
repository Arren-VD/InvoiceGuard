using System.Net;
using System.Text;
using System.Text.Json;
using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Domain;
using InvoiceGuard.Infrastructure.AI;

namespace InvoiceGuard.Infrastructure.Tests.AI;

public class OllamaModelClientTests
{
    private const string Schema = """{"type":"object","properties":{"a":{"type":"string"}}}""";

    private static readonly InvoiceDocument Png = new("a.png", "image/png", [1, 2, 3]);
    private static readonly InvoiceDocument Jpg = new("b.jpg", "image/jpeg", [9, 8]);
    private static readonly InvoiceDocument Pdf = new("a.pdf", "application/pdf", [1]);

    private const string StopBody =
        """{"model":"served-model","message":{"role":"assistant","content":"{\"a\":\"b\"}"},"done":true,"done_reason":"stop","prompt_eval_count":111,"eval_count":22}""";

    private static ModelRequest Request(params InvoiceDocument[] docs)
    {
        using var schema = JsonDocument.Parse(Schema);
        return new ModelRequest("req-model", "system text", docs, "user text", schema.RootElement.Clone(), 777, "high");
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return respond(request, Body ?? "");
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static (OllamaModelClient Client, FakeHandler Handler) Setup(HttpStatusCode status, string body)
    {
        var handler = new FakeHandler((_, _) => Json(status, body));
        return (new OllamaModelClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434/") }), handler);
    }

    private static async Task<ModelResponse> Complete(string body, ModelRequest? request = null)
    {
        var (client, _) = Setup(HttpStatusCode.OK, body);
        return await client.CompleteAsync(request ?? Request(Png));
    }

    [Fact]
    public async Task CompleteAsync_Request_PostsToApiChatOnConfiguredBase()
    {
        var (client, handler) = Setup(HttpStatusCode.OK, StopBody);

        await client.CompleteAsync(Request(Png));

        Assert.Equal(HttpMethod.Post, handler.Request!.Method);
        Assert.Equal("http://localhost:11434/api/chat", handler.Request.RequestUri!.ToString());
    }

    [Fact]
    public async Task CompleteAsync_Request_BodyHasModelNonStreamingSchemaAndOptions()
    {
        var (client, handler) = Setup(HttpStatusCode.OK, StopBody);

        await client.CompleteAsync(Request(Png));

        using var doc = JsonDocument.Parse(handler.Body!);
        var root = doc.RootElement;
        Assert.Equal("req-model", root.GetProperty("model").GetString());
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.Equal(JsonDocument.Parse(Schema).RootElement.GetRawText(), root.GetProperty("format").GetRawText());
        Assert.Equal(777, root.GetProperty("options").GetProperty("num_predict").GetInt32());
        Assert.Equal(0, root.GetProperty("options").GetProperty("temperature").GetInt32());
    }

    [Fact]
    public async Task CompleteAsync_Request_SendsSystemThenUserMessageWithBase64Images()
    {
        var (client, handler) = Setup(HttpStatusCode.OK, StopBody);

        await client.CompleteAsync(Request(Png, Jpg));

        using var doc = JsonDocument.Parse(handler.Body!);
        var messages = doc.RootElement.GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("system text", messages[0].GetProperty("content").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Equal("user text", messages[1].GetProperty("content").GetString());
        var images = messages[1].GetProperty("images").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal([Convert.ToBase64String(Png.Content), Convert.ToBase64String(Jpg.Content)], images);
    }

    [Fact]
    public async Task CompleteAsync_PdfDocument_ThrowsBadRequestWithoutHttpCall()
    {
        var (client, handler) = Setup(HttpStatusCode.OK, StopBody);

        var ex = await Assert.ThrowsAsync<ModelApiException>(() => client.CompleteAsync(Request(Png, Pdf)));

        Assert.Equal(ModelErrorKind.BadRequest, ex.Kind);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task CompleteAsync_HttpRequestException_BecomesOtherModelApiException()
    {
        var handler = new FakeHandler((_, _) => throw new HttpRequestException("connection refused"));
        var client = new OllamaModelClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434/") });

        var ex = await Assert.ThrowsAsync<ModelApiException>(() => client.CompleteAsync(Request(Png)));

        Assert.Equal(ModelErrorKind.Other, ex.Kind);
        Assert.Contains("connection refused", ex.Detail);
        Assert.IsType<HttpRequestException>(ex.InnerException);
    }

    [Fact]
    public async Task CompleteAsync_NotFound_IsBadRequestMentioningOllamaPull()
    {
        var (client, _) = Setup(HttpStatusCode.NotFound, """{"error":"model not found"}""");

        var ex = await Assert.ThrowsAsync<ModelApiException>(() => client.CompleteAsync(Request(Png)));

        Assert.Equal(ModelErrorKind.BadRequest, ex.Kind);
        Assert.Contains("`ollama pull req-model`", ex.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, ModelErrorKind.RateLimited)]
    [InlineData(HttpStatusCode.InternalServerError, ModelErrorKind.Overloaded)]
    [InlineData(HttpStatusCode.BadGateway, ModelErrorKind.Overloaded)]
    [InlineData(HttpStatusCode.ServiceUnavailable, ModelErrorKind.Overloaded)]
    [InlineData(HttpStatusCode.BadRequest, ModelErrorKind.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized, ModelErrorKind.BadRequest)]
    [InlineData(HttpStatusCode.Forbidden, ModelErrorKind.BadRequest)]
    public async Task CompleteAsync_ErrorStatus_MapsToErrorKind(HttpStatusCode status, ModelErrorKind kind)
    {
        var (client, _) = Setup(status, """{"error":"nope"}""");

        var ex = await Assert.ThrowsAsync<ModelApiException>(() => client.CompleteAsync(Request(Png)));

        Assert.Equal(kind, ex.Kind);
        Assert.Contains("nope", ex.Detail);
    }

    [Fact]
    public async Task CompleteAsync_ErrorBodyVeryLong_DetailIsShortened()
    {
        var (client, _) = Setup(HttpStatusCode.InternalServerError, new string('x', 5000));

        var ex = await Assert.ThrowsAsync<ModelApiException>(() => client.CompleteAsync(Request(Png)));

        Assert.True(ex.Detail.Length < 600);
    }

    [Fact]
    public async Task CompleteAsync_StopResponse_MapsTextTokensModelAndEndTurn()
    {
        var r = await Complete(StopBody);

        Assert.Equal("end_turn", r.StopReason);
        Assert.Equal("{\"a\":\"b\"}", r.Text);
        Assert.Equal("served-model", r.Model);
        Assert.Equal(new TokenUsage(111, 22, 0, 0), r.Usage);
    }

    [Theory]
    [InlineData("""{"done":true,"done_reason":"length","message":{"content":"x"}}""", "max_tokens")]
    [InlineData("""{"done":true,"done_reason":"load","message":{"content":"x"}}""", "refusal")]
    [InlineData("""{"done":true,"message":{"content":"x"}}""", "refusal")]
    [InlineData("""{"done":false,"done_reason":"stop","message":{"content":"x"}}""", "refusal")]
    [InlineData("""{"done":false,"done_reason":"length","message":{"content":"x"}}""", "refusal")]
    [InlineData("""{"message":{"content":"x"}}""", "refusal")]
    public async Task CompleteAsync_DoneReason_MapsToStopReason(string body, string expected)
    {
        var r = await Complete(body);
        Assert.Equal(expected, r.StopReason);
    }

    [Fact]
    public async Task CompleteAsync_ResponseWithoutModel_UsesRequestedModel()
    {
        var r = await Complete("""{"done":true,"done_reason":"stop","message":{"content":"x"}}""");
        Assert.Equal("req-model", r.Model);
    }

    [Fact]
    public async Task CompleteAsync_ResponseWithoutCounts_UsesZeroTokens()
    {
        var r = await Complete("""{"done":true,"done_reason":"stop","message":{"content":"x"}}""");
        Assert.Equal(new TokenUsage(0, 0, 0, 0), r.Usage);
    }

    [Theory]
    [InlineData("""{"done":true,"done_reason":"stop","message":{"content":""}}""")]
    [InlineData("""{"done":true,"done_reason":"stop","message":{"content":null}}""")]
    [InlineData("""{"done":true,"done_reason":"stop","message":null}""")]
    [InlineData("""{"done":true,"done_reason":"stop"}""")]
    public async Task CompleteAsync_EmptyContent_HasNullText(string body)
    {
        var r = await Complete(body);
        Assert.Null(r.Text);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("")]
    public async Task CompleteAsync_InvalidJsonBody_ThrowsOtherModelApiException(string body)
    {
        var (client, _) = Setup(HttpStatusCode.OK, body);

        var ex = await Assert.ThrowsAsync<ModelApiException>(() => client.CompleteAsync(Request(Png)));

        Assert.Equal(ModelErrorKind.Other, ex.Kind);
    }

    [Fact]
    public async Task CompleteAsync_NoDocuments_StillSendsEmptyImageList()
    {
        var (client, handler) = Setup(HttpStatusCode.OK, StopBody);

        await client.CompleteAsync(Request());

        using var doc = JsonDocument.Parse(handler.Body!);
        Assert.Equal(0, doc.RootElement.GetProperty("messages")[1].GetProperty("images").GetArrayLength());
    }

    [Fact]
    public async Task CompleteAsync_NullRequest_Throws()
    {
        var (client, _) = Setup(HttpStatusCode.OK, StopBody);
        await Assert.ThrowsAsync<ArgumentNullException>(() => client.CompleteAsync(null!));
    }
}
