using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;

namespace InvoiceGuard.Infrastructure;

/// <summary>Loads <c>invoiceguard.json</c>, the one settings file every host shares (model, limits, prices).</summary>
public static class InvoiceGuardConfiguration
{
    public const string FileName = "invoiceguard.json";

    /// <summary>
    /// Adds <c>invoiceguard.json</c> from the app's output folder as the lowest-priority source, so a host's own
    /// appsettings, environment variables (<c>InvoiceGuard__Model</c>) and command line still override it.
    /// </summary>
    public static IConfigurationBuilder AddInvoiceGuardSettings(this IConfigurationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var source = new JsonConfigurationSource
        {
            Path = Path.Combine(AppContext.BaseDirectory, FileName),
            Optional = false,
        };
        source.ResolveFileProvider();
        builder.Sources.Insert(0, source);
        return builder;
    }
}
