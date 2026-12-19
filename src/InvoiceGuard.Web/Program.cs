using System.Text.Json.Serialization;
using InvoiceGuard.Core;
using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Audit;
using InvoiceGuard.Core.Data;
using InvoiceGuard.Web;

// Local web UI and API: upload an invoice, get the extracted fields, issues, decision and email draft back.
// Listens on localhost only and has no login: it's a local demo, not a hosted service.
// Credentials are read by the provider's SDK (GEMINI_API_KEY or ANTHROPIC_API_KEY), never by this program.

var builder = WebApplication.CreateBuilder(args);
var section = builder.Configuration.GetSection("InvoiceGuard");
var options = section.Get<InvoiceGuardOptions>()
              ?? throw new InvalidOperationException("Missing 'InvoiceGuard' config section.");
options.Validate();
var maxUploadBytes = section.GetValue<long?>("Web:MaxUploadBytes") ?? 10 * 1024 * 1024;
if (maxUploadBytes <= 0)
    throw new InvalidOperationException("Config 'InvoiceGuard:Web:MaxUploadBytes' must be greater than 0.");
var connectionString = $"Data Source={section["DatabasePath"] ?? "invoiceguard.db"}";

builder.Services.AddSingleton(options);
builder.Services.AddSingleton<IModelClient>(options.Provider switch
{
    "gemini" => new GeminiModelClient(TimeSpan.FromSeconds(options.RequestTimeoutSeconds)),
    "anthropic" => new AnthropicModelClient(TimeSpan.FromSeconds(options.RequestTimeoutSeconds)),
    _ => throw new InvalidOperationException($"Unknown provider '{options.Provider}'."),
});
builder.Services.AddSingleton<IAuditLog>(new SqliteAuditLog(connectionString));
var poDatabase = new SqlitePoDatabase(connectionString);
builder.Services.AddSingleton<IPoDatabase>(poDatabase);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<GuardedModelCaller>();
builder.Services.AddSingleton<InvoiceExtractor>();
builder.Services.AddSingleton<InvoiceVerifier>();
builder.Services.AddSingleton<InvoicePipeline>();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
// Kestrel's own cap, a little above ours so the endpoint can answer with a clear 413 message.
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = maxUploadBytes + 64 * 1024);

var app = builder.Build();

if (section["Web:SeedDataPath"] is { Length: > 0 } seedPath)
    await DemoData.SeedAsync(poDatabase, Path.Combine(app.Environment.ContentRootPath, seedPath), app.Logger);

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/api/health", () => Results.Ok(new
{
    status = "ok",
    provider = options.Provider,
    model = options.Model,
    maxSecondsPerInvoice = options.MaxSecondsPerInvoice,
}));
app.MapPost("/api/invoices", (HttpRequest request, InvoicePipeline pipeline, ILogger<Program> logger,
        CancellationToken cancellationToken) =>
    InvoiceEndpoint.ProcessAsync(request, pipeline, options, maxUploadBytes, logger, cancellationToken));

app.Run();
