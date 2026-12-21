using InvoiceGuard.Core.AI;
using InvoiceGuard.Core.Audit;
using InvoiceGuard.Core.Configuration;
using InvoiceGuard.Core.Contracts;
using InvoiceGuard.Core.Data;
using InvoiceGuard.Core.Extraction;
using InvoiceGuard.Core.Pipeline;
using InvoiceGuard.Core.Retrieval;
using InvoiceGuard.Core.Verification;
using InvoiceGuard.Infrastructure.AI;
using InvoiceGuard.Infrastructure.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace InvoiceGuard.Infrastructure;

/// <summary>
/// The one place the pipeline is wired to its adapters, shared by the CLI, the web app and the eval runner.
/// </summary>
public static class InvoiceGuardServiceCollectionExtensions
{
    /// <summary>The config section that holds <see cref="InvoiceGuardOptions"/> and <c>DatabasePath</c>.</summary>
    public const string SectionName = "InvoiceGuard";

    private const string DefaultDatabasePath = "invoiceguard.db";

    /// <summary>
    /// Registers <see cref="InvoicePipeline"/>, its agents, retrieval (when config <c>Retrieval</c> is set) and the SQLite
    /// stores (including the knowledge index and the audit log's read side,
    /// <see cref="IAuditQueries"/>) as singletons. Nothing is built yet:
    /// the options are validated and the model client starts when first resolved, so a command that only needs the
    /// database (seeding) runs without an API key. Resolve <see cref="InvoicePipeline"/> at startup to fail fast: a
    /// bad config or a missing key throws <see cref="InvalidOperationException"/> with a message a person can act on.
    /// </summary>
    public static IServiceCollection AddInvoiceGuard(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(SectionName);
        var connectionString = ConnectionString(section["DatabasePath"]);

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(_ => LoadOptions(section));
        services.AddSingleton(provider => ModelClientFactory.Create(provider.GetRequiredService<InvoiceGuardOptions>()));
        services.AddSingleton(_ => new SqlitePoDatabase(connectionString));
        services.AddSingleton<IPoDatabase>(provider => provider.GetRequiredService<SqlitePoDatabase>());
        services.AddSingleton(_ => new SqliteAuditLog(connectionString));
        services.AddSingleton<IAuditLog>(provider => provider.GetRequiredService<SqliteAuditLog>());
        services.AddSingleton<IAuditQueries>(provider => provider.GetRequiredService<SqliteAuditLog>());
        services.AddSingleton(_ => new SqliteKnowledgeIndex(connectionString));
        services.AddSingleton<IKnowledgeIndex>(provider => provider.GetRequiredService<SqliteKnowledgeIndex>());
        services.AddSingleton(provider =>
        {
            var options = provider.GetRequiredService<InvoiceGuardOptions>();
            return new GuardedModelCaller(provider.GetRequiredService<IModelClient>(),
                provider.GetRequiredService<IAuditLog>(), options, provider.GetRequiredService<TimeProvider>(),
                ModelClientFactory.CreateFallback(options), ModelClientFactory.CreateEmbeddingClient(options));
        });
        services.AddSingleton<InvoiceExtractor>();
        services.AddSingleton<InvoiceVerifier>();
        // Retrieval and the contract check exist only with config 'Retrieval'; resolving them without it throws.
        services.AddSingleton<ClauseRetriever>();
        services.AddSingleton<ClauseReranker>();
        services.AddSingleton<ContractTermsChecker>();
        services.AddSingleton<KnowledgeIngester>();
        services.AddSingleton(provider => new InvoicePipeline(
            provider.GetRequiredService<InvoiceExtractor>(),
            provider.GetRequiredService<InvoiceVerifier>(),
            provider.GetRequiredService<IPoDatabase>(),
            provider.GetRequiredService<IAuditLog>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<InvoiceGuardOptions>().Retrieval is null
                ? null
                : provider.GetRequiredService<ContractTermsChecker>()));
        return services;
    }

    /// <summary>
    /// The SQLite connection string for a database file, <c>invoiceguard.db</c> when none is configured. The builder
    /// escapes the path, so a ';' in it can't add connection-string keywords.
    /// </summary>
    internal static string ConnectionString(string? databasePath) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = string.IsNullOrEmpty(databasePath) ? DefaultDatabasePath : databasePath,
        }.ToString();

    private static InvoiceGuardOptions LoadOptions(IConfigurationSection section)
    {
        var options = section.Get<InvoiceGuardOptions>()
                      ?? throw new InvalidOperationException($"Missing the '{SectionName}' config section.");
        options.Validate();
        return options;
    }
}
