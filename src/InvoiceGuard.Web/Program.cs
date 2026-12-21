using System.Text.Json.Serialization;
using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Pipeline;
using InvoiceGuard.Core.Retrieval;
using InvoiceGuard.Infrastructure;
using InvoiceGuard.Infrastructure.Sqlite;
using InvoiceGuard.Web;

// Local web UI and API: upload an invoice, get the extracted fields, issues, decision and email draft back, and
// browse the audit log (review queue, decision history, cost per run).
// Listens on localhost only and has no login: it's a local demo, not a hosted service.
// Credentials are read by the provider's SDK (GEMINI_API_KEY or ANTHROPIC_API_KEY), never by this program.

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddInvoiceGuardSettings();
var web = builder.Configuration.GetSection(WebOptions.SectionName).Get<WebOptions>() ?? new WebOptions();
web.Validate();

builder.Services.AddInvoiceGuard(builder.Configuration);
builder.Services.AddSingleton(web);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
// Kestrel's own cap, a little above the file limit so the endpoint can answer with a clear 413 message.
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = web.MaxRequestBytes);

var app = builder.Build();

InvoiceGuardOptions options;
try
{
    // Fail fast: a config or key problem stops the app with a message, not on the first upload.
    app.Services.GetRequiredService<InvoicePipeline>();
    options = app.Services.GetRequiredService<InvoiceGuardOptions>();
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine($"InvoiceGuard can't start: {ex.Message}");
    return 1;
}

if (web.SeedDataPath is { Length: > 0 } seedPath)
{
    await DemoData.SeedAsync(app.Services.GetRequiredService<SqlitePoDatabase>(),
        Path.Combine(app.Environment.ContentRootPath, seedPath), app.Logger);
}

if (options.Retrieval is not null && web.KnowledgePath is { Length: > 0 } knowledgePath)
{
    await DemoData.IngestAsync(app.Services.GetRequiredService<KnowledgeIngester>(), options,
        Path.Combine(app.Environment.ContentRootPath, knowledgePath), app.Logger);
}

app.UseSecurityHeaders();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/api/health", () => Results.Ok(new
{
    status = "ok",
    provider = options.Provider,
    model = options.Model,
    maxSecondsPerInvoice = options.MaxSecondsPerInvoice,
}));
app.MapPost("/api/invoices", InvoiceEndpoint.ProcessAsync);
app.MapAuditEndpoints();

app.Run();
return 0;
