using CAWSync.Configuration;
using CAWSync.Models;
using Microsoft.Extensions.Logging;

namespace CAWSync.Services;

/// <summary>
/// Orchestrates the full sync process:
/// 1. Ensures log table exists
/// 2. Optionally discovers and generates TSQL scripts from MySQL schema
/// 3. Reads the table list from Admin.CaseAwareTableList
/// 4. For each table, determines last sync point, syncs data, and logs the result
/// 5. On failure for any table, rolls back that table's changes, logs the error,
///    and continues with the remaining tables
/// </summary>
public class SyncOrchestrator
{
    private readonly SyncLogService _logService;
    private readonly TableSyncService _tableSyncService;
    private readonly MySqlSchemaService _schemaService;
    private readonly TsqlScriptGenerator _scriptGenerator;
    private readonly SyncSettings _settings;
    private readonly ILogger<SyncOrchestrator> _logger;

    public SyncOrchestrator(
        SyncLogService logService,
        TableSyncService tableSyncService,
        MySqlSchemaService schemaService,
        TsqlScriptGenerator scriptGenerator,
        SyncSettings settings,
        ILogger<SyncOrchestrator> logger)
    {
        _logService = logService;
        _tableSyncService = tableSyncService;
        _schemaService = schemaService;
        _scriptGenerator = scriptGenerator;
        _settings = settings;
        _logger = logger;
    }

    /// <summary>
    /// Runs the full sync pipeline. Returns true if all tables synced successfully,
    /// false if any table encountered an error (even though processing continued).
    /// </summary>
    public async Task<bool> RunAsync(bool generateScripts = false, string? scriptOutputDir = null)
    {
        _logger.LogInformation("========================================");
        _logger.LogInformation("CAWSync - MySQL to SQL Server Sync");
        _logger.LogInformation("Started at: {Time:yyyy-MM-dd HH:mm:ss} UTC", DateTime.UtcNow);
        _logger.LogInformation("========================================");

        // Step 1: Ensure the sync log table exists
        _logger.LogInformation("Step 1: Verifying CaseAwareSyncLog table...");
        await _logService.EnsureLogTableExistsAsync();

        // Step 2: Optionally pull DB model and generate TSQL scripts
        if (generateScripts)
        {
            _logger.LogInformation("Step 2: Pulling MySQL database model and generating TSQL scripts...");
            await GenerateSchemaScriptsAsync(scriptOutputDir ?? "sql/generated");
        }

        // Step 3: Get table list from Admin.CaseAwareTableList
        _logger.LogInformation("Step 3: Reading table list from Admin.CaseAwareTableList...");
        List<string> tablesToSync;
        try
        {
            tablesToSync = await _logService.GetTableListAsync();
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "Failed to read table list from Admin.CaseAwareTableList. Aborting sync.");
            throw;
        }

        if (tablesToSync.Count == 0)
        {
            _logger.LogWarning("No tables found in CaseAwareTableList. Nothing to sync.");
            return true;
        }

        // Step 4: Sync each table
        _logger.LogInformation("Step 4: Syncing {Count} tables...", tablesToSync.Count);
        _logger.LogInformation("----------------------------------------");

        int successCount = 0;
        int failureCount = 0;
        int totalRecords = 0;

        foreach (var tableName in tablesToSync)
        {
            int syncLogId = 0;
            try
            {
                // Log the start of this sync attempt
                syncLogId = await _logService.LogSyncStartAsync(tableName);

                // Determine where to pick up from
                var lastSyncTime = await _logService.GetLastSuccessfulSyncTimeAsync(tableName);

                // Perform the sync (with transaction + rollback on failure)
                var recordsSynced = await _tableSyncService.SyncTableAsync(tableName, lastSyncTime);

                // Log success
                await _logService.LogSyncSuccessAsync(syncLogId, tableName, recordsSynced);

                successCount++;
                totalRecords += recordsSynced;
            }
            catch (Exception ex)
            {
                // The TableSyncService already rolled back the SQL Server transaction,
                // so no partial data remains for this table's attempt.
                failureCount++;

                var errorMessage = $"{ex.GetType().Name}: {ex.Message}";
                if (ex.InnerException != null)
                {
                    errorMessage += $" --> {ex.InnerException.GetType().Name}: {ex.InnerException.Message}";
                }

                // Log the failure and continue with the next table
                if (syncLogId > 0)
                {
                    await _logService.LogSyncFailureAsync(syncLogId, tableName, errorMessage);
                }
                else
                {
                    _logger.LogError("Table {Table}: Failed before log entry could be created - {Error}",
                        tableName, errorMessage);
                }

                _logger.LogWarning("Continuing with next table after failure on {Table}...", tableName);
            }
        }

        // Summary
        _logger.LogInformation("========================================");
        _logger.LogInformation("Sync Complete");
        _logger.LogInformation("  Tables Succeeded: {Success}/{Total}", successCount, tablesToSync.Count);
        _logger.LogInformation("  Tables Failed:    {Failed}/{Total}", failureCount, tablesToSync.Count);
        _logger.LogInformation("  Total Records:    {Records}", totalRecords);
        _logger.LogInformation("  Finished at:      {Time:yyyy-MM-dd HH:mm:ss} UTC", DateTime.UtcNow);
        _logger.LogInformation("========================================");

        return failureCount == 0;
    }

    /// <summary>
    /// Pulls the MySQL database model and generates TSQL scripts for creating
    /// the destination tables in SQL Server.
    /// </summary>
    private async Task GenerateSchemaScriptsAsync(string outputDirectory)
    {
        try
        {
            var tables = await _schemaService.GetDatabaseModelAsync();
            _logger.LogInformation("Discovered {Count} tables from MySQL schema", tables.Count);

            await _scriptGenerator.GenerateScriptFilesAsync(tables, outputDirectory);
            _logger.LogInformation("TSQL scripts written to: {Dir}", Path.GetFullPath(outputDirectory));

            // Also output a database model summary
            var modelPath = Path.Combine(outputDirectory, "DatabaseModel.txt");
            await WriteDatabaseModelSummaryAsync(tables, modelPath);
            _logger.LogInformation("Database model summary written to: {Path}", modelPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to generate schema scripts. Continuing with sync...");
        }
    }

    private async Task WriteDatabaseModelSummaryAsync(List<TableDefinition> tables, string outputPath)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("========================================");
        sb.AppendLine("MySQL Database Model: cware-cms");
        sb.AppendLine($"Extracted: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine($"Total Tables: {tables.Count}");
        sb.AppendLine("========================================");
        sb.AppendLine();

        foreach (var table in tables.OrderBy(t => t.TableName))
        {
            sb.AppendLine($"TABLE: {table.TableName}");
            if (!string.IsNullOrWhiteSpace(table.TableComment))
                sb.AppendLine($"  Comment: {table.TableComment}");
            sb.AppendLine($"  Columns ({table.Columns.Count}):");

            foreach (var col in table.Columns)
            {
                var pkMarker = col.ColumnKey == "PRI" ? " [PK]" : "";
                var fkMarker = col.ColumnKey == "MUL" ? " [FK]" : "";
                var nullableMarker = col.IsNullable ? " NULL" : " NOT NULL";
                var autoInc = col.Extra?.Contains("auto_increment") == true ? " AUTO_INCREMENT" : "";
                sb.AppendLine($"    {col.OrdinalPosition,3}. {col.ColumnName,-40} {col.ColumnType,-30}{nullableMarker}{pkMarker}{fkMarker}{autoInc}");
            }

            if (table.Indexes.Count > 0)
            {
                sb.AppendLine($"  Indexes ({table.Indexes.Count}):");
                foreach (var idx in table.Indexes)
                {
                    var type = idx.IsPrimary ? "PRIMARY KEY" : idx.IsUnique ? "UNIQUE" : "INDEX";
                    sb.AppendLine($"    - {idx.IndexName} ({type}): [{string.Join(", ", idx.Columns)}]");
                }
            }

            if (table.ForeignKeys.Count > 0)
            {
                sb.AppendLine($"  Foreign Keys ({table.ForeignKeys.Count}):");
                foreach (var fk in table.ForeignKeys)
                {
                    sb.AppendLine($"    - {fk.ConstraintName}: {fk.ColumnName} -> {fk.ReferencedTableName}.{fk.ReferencedColumnName}");
                }
            }

            sb.AppendLine();
        }

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        await File.WriteAllTextAsync(outputPath, sb.ToString());
    }
}
