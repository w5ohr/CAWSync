using CAWSync.Configuration;
using CAWSync.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CAWSync;

/// <summary>
/// CAWSync - MySQL to SQL Server Data Synchronization Tool
///
/// Syncs tables listed in Admin.dbo.CaseAwareTableList from a MySQL database
/// (cware-cms on capp-822) to a SQL Server database (CaseAware on CAPP-967).
///
/// Usage:
///   CAWSync                     Run sync only
///   CAWSync --generate-scripts  Pull MySQL schema model and generate TSQL scripts, then sync
///   CAWSync --scripts-only      Generate TSQL scripts without syncing
/// </summary>
public class Program
{
    public static async Task<int> Main(string[] args)
    {
        // Build configuration
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
            .AddEnvironmentVariables(prefix: "CAWSYNC_")
            .Build();

        // Read connection strings
        var mysqlConnectionString = configuration.GetConnectionString("MySqlSource")
            ?? throw new InvalidOperationException("MySqlSource connection string is required.");
        var sqlServerConnectionString = configuration.GetConnectionString("SqlServerDestination")
            ?? throw new InvalidOperationException("SqlServerDestination connection string is required.");
        var adminConnectionString = configuration.GetConnectionString("SqlServerAdmin")
            ?? throw new InvalidOperationException("SqlServerAdmin connection string is required.");

        // Read sync settings
        var syncSettings = new SyncSettings();
        configuration.GetSection("SyncSettings").Bind(syncSettings);

        // Configure logging
        using var loggerFactory = LoggerFactory.Create(builder =>
        {
            builder
                .AddConfiguration(configuration.GetSection("Logging"))
                .AddConsole();
        });

        var logger = loggerFactory.CreateLogger<Program>();

        // Parse command line arguments
        bool generateScripts = args.Contains("--generate-scripts", StringComparer.OrdinalIgnoreCase);
        bool scriptsOnly = args.Contains("--scripts-only", StringComparer.OrdinalIgnoreCase);
        string scriptOutputDir = GetArgValue(args, "--script-dir") ?? Path.Combine(AppContext.BaseDirectory, "sql", "generated");

        try
        {
            // Create services
            var schemaService = new MySqlSchemaService(
                mysqlConnectionString,
                loggerFactory.CreateLogger<MySqlSchemaService>());

            var logService = new SyncLogService(
                adminConnectionString,
                loggerFactory.CreateLogger<SyncLogService>());

            var tableSyncService = new TableSyncService(
                mysqlConnectionString,
                sqlServerConnectionString,
                syncSettings,
                schemaService,
                loggerFactory.CreateLogger<TableSyncService>());

            var scriptGenerator = new TsqlScriptGenerator(
                loggerFactory.CreateLogger<TsqlScriptGenerator>());

            var orchestrator = new SyncOrchestrator(
                logService,
                tableSyncService,
                schemaService,
                scriptGenerator,
                syncSettings,
                loggerFactory.CreateLogger<SyncOrchestrator>());

            if (scriptsOnly)
            {
                // Generate scripts only mode
                logger.LogInformation("Running in scripts-only mode...");
                var tables = await schemaService.GetDatabaseModelAsync();
                await scriptGenerator.GenerateScriptFilesAsync(tables, scriptOutputDir);
                logger.LogInformation("TSQL scripts generated at: {Dir}", Path.GetFullPath(scriptOutputDir));
                return 0;
            }

            // Run full sync (optionally with script generation)
            bool allSucceeded = await orchestrator.RunAsync(
                generateScripts: generateScripts,
                scriptOutputDir: scriptOutputDir);

            return allSucceeded ? 0 : 1;
        }
        catch (Exception ex)
        {
            logger.LogCritical(ex, "CAWSync encountered a fatal error");
            return 2;
        }
    }

    private static string? GetArgValue(string[] args, string argName)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(argName, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }
}
