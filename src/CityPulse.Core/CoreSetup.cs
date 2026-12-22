using Azure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CityPulse.Core;

// One place decides laptop vs Azure. A setting present = use the Azure service.
//   Cosmos:Endpoint      → device state in Cosmos DB        (else SQLite)
//   Kusto:ClusterUri     → history in Azure Data Explorer   (else SQLite on the laptop, none in Azure)
//   Alerts:TopicEndpoint → alerts to Event Grid             (else just logged)
//   SignalR:Endpoint     → pushes through Azure SignalR Service (Functions host only)
public static class CoreSetup
{
    public static IServiceCollection AddCityPulseCore(this IServiceCollection services, IConfiguration config)
    {
        // Locally DefaultAzureCredential is never used. In Azure it picks up the managed identity;
        // AZURE_CLIENT_ID tells it which one (we use a user-assigned identity).
        var credential = new DefaultAzureCredential(new DefaultAzureCredentialOptions
        {
            ManagedIdentityClientId = config["AZURE_CLIENT_ID"],
        });
        services.AddSingleton<Azure.Core.TokenCredential>(credential);
        services.AddSingleton(TimeProvider.System);

        var cosmos = config["Cosmos:Endpoint"];
        var sqlitePath = config.GetConnectionString("City") ?? Path.Combine(".data", "citypulse.db");
        if (!string.IsNullOrEmpty(cosmos))
            services.AddDbContext<StateDb>(o => o.UseCosmos(cosmos, credential, config["Cosmos:Database"] ?? "citypulse"));
        else
            services.AddDbContext<StateDb>(o => o.UseSqlite($"Data Source={sqlitePath}"));
        services.AddScoped<IStateStore, EfStateStore>();

        var kusto = config["Kusto:ClusterUri"];
        if (!string.IsNullOrEmpty(kusto))
            services.AddSingleton<IHistoryStore>(_ => new KustoHistory(kusto, config["Kusto:Database"] ?? "CityPulse", credential));
        else if (!string.IsNullOrEmpty(cosmos))
            services.AddSingleton<IHistoryStore, NoHistory>();   // Azure without Data Explorer: no shared history store
        else
        {
            services.AddDbContext<HistoryDb>(o => o.UseSqlite($"Data Source={sqlitePath}"));
            services.AddScoped<IHistoryStore, SqliteHistory>();
        }

        var topic = config["Alerts:TopicEndpoint"];
        if (!string.IsNullOrEmpty(topic))
            services.AddSingleton<IAlertPublisher>(_ => new EventGridAlertPublisher(new Uri(topic), credential));
        else
            services.AddSingleton<IAlertPublisher, LogAlertPublisher>();

        services.AddScoped<Pipeline>();
        return services;
    }

    public static IServiceCollection AddSignalRServiceRealtime(this IServiceCollection services, IConfiguration config)
    {
        var endpoint = config["SignalR:Endpoint"];
        if (string.IsNullOrEmpty(endpoint)) services.AddSingleton<IRealtime, NoRealtime>();
        else services.AddSingleton<IRealtime>(sp => new SignalRServiceRealtime(
            new Uri(endpoint), sp.GetRequiredService<Azure.Core.TokenCredential>(), sp.GetRequiredService<ILoggerFactory>()));
        return services;
    }

    /// Creates the SQLite tables on the laptop. Cosmos containers come from Bicep, Kusto tables from the setup script.
    public static async Task EnsureLocalDatabasesAsync(this IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var state = scope.ServiceProvider.GetRequiredService<StateDb>();
        if (state.Database.IsCosmos()) return;
        Directory.CreateDirectory(".data");

        // Two contexts share one SQLite file, so create the tables by hand instead of EnsureCreated
        // (which would skip the second context once the file exists).
        await state.Database.EnsureCreatedAsync();
        if (scope.ServiceProvider.GetService<HistoryDb>() is { } history)
        {
            var creator = (Microsoft.EntityFrameworkCore.Storage.RelationalDatabaseCreator)
                history.Database.GetService<Microsoft.EntityFrameworkCore.Storage.IDatabaseCreator>();
            try { await creator.CreateTablesAsync(); } catch (Microsoft.Data.Sqlite.SqliteException) { /* already there */ }
        }
    }
}
