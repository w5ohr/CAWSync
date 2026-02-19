using System.Data;
using MySqlConnector;
using Microsoft.Data.SqlClient;
using CAWSync.Configuration;
using Microsoft.Extensions.Logging;

namespace CAWSync.Services;

/// <summary>
/// Core sync engine that transfers data from a MySQL source table to a SQL Server
/// destination table. Supports incremental sync using create_dt and upd_dt columns,
/// and picks up from where the last successful sync left off.
///
/// On failure, all records inserted/updated during this attempt for the failed table
/// are rolled back, the error is logged, and processing continues with the next table.
/// </summary>
public class TableSyncService
{
    private readonly string _mysqlConnectionString;
    private readonly string _sqlServerConnectionString;
    private readonly SyncSettings _settings;
    private readonly MySqlSchemaService _schemaService;
    private readonly ILogger<TableSyncService> _logger;

    public TableSyncService(
        string mysqlConnectionString,
        string sqlServerConnectionString,
        SyncSettings settings,
        MySqlSchemaService schemaService,
        ILogger<TableSyncService> logger)
    {
        _mysqlConnectionString = mysqlConnectionString;
        _sqlServerConnectionString = sqlServerConnectionString;
        _settings = settings;
        _schemaService = schemaService;
        _logger = logger;
    }

    /// <summary>
    /// Syncs a single table from MySQL to SQL Server.
    /// Uses create_dt and upd_dt to identify new/changed records since lastSyncTime.
    /// If lastSyncTime is null, performs a full initial load (truncate + bulk copy).
    /// Returns the number of records synced.
    ///
    /// The entire operation for this table runs in a SQL Server transaction.
    /// If any error occurs, the transaction is rolled back so no partial data remains.
    /// </summary>
    public async Task<int> SyncTableAsync(string tableName, DateTime? lastSyncTime)
    {
        _logger.LogInformation("Syncing table: {Table} (last sync: {LastSync})",
            tableName, lastSyncTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? "FULL LOAD");

        // Get column information from MySQL
        var columns = await _schemaService.GetColumnNamesAsync(tableName);
        var primaryKeys = await _schemaService.GetPrimaryKeyColumnsAsync(tableName);

        if (columns.Count == 0)
        {
            throw new InvalidOperationException($"Table '{tableName}' has no columns or does not exist in MySQL source.");
        }

        bool hasCreateDt = columns.Contains("create_dt", StringComparer.OrdinalIgnoreCase);
        bool hasUpdDt = columns.Contains("upd_dt", StringComparer.OrdinalIgnoreCase);

        // Build the SELECT query from MySQL
        var columnList = string.Join(", ", columns.Select(c => $"`{c}`"));
        string mysqlQuery;

        if (lastSyncTime == null)
        {
            // Full initial load - get all records
            mysqlQuery = $"SELECT {columnList} FROM `{tableName}`";
            _logger.LogInformation("  Performing FULL initial load for {Table}", tableName);
        }
        else if (hasCreateDt && hasUpdDt)
        {
            // Incremental sync - get records created or updated since last sync
            mysqlQuery = $"SELECT {columnList} FROM `{tableName}` WHERE `create_dt` >= @since OR `upd_dt` >= @since";
            _logger.LogInformation("  Performing incremental sync for {Table} (create_dt/upd_dt >= {Since})",
                tableName, lastSyncTime.Value.ToString("yyyy-MM-dd HH:mm:ss"));
        }
        else if (hasCreateDt)
        {
            mysqlQuery = $"SELECT {columnList} FROM `{tableName}` WHERE `create_dt` >= @since";
            _logger.LogInformation("  Performing incremental sync for {Table} using create_dt only", tableName);
        }
        else if (hasUpdDt)
        {
            mysqlQuery = $"SELECT {columnList} FROM `{tableName}` WHERE `upd_dt` >= @since";
            _logger.LogInformation("  Performing incremental sync for {Table} using upd_dt only", tableName);
        }
        else
        {
            // No date columns available - must do full load every time
            mysqlQuery = $"SELECT {columnList} FROM `{tableName}`";
            _logger.LogWarning("  Table {Table} has no create_dt or upd_dt columns. Performing full load.", tableName);
            lastSyncTime = null; // Force full load behavior
        }

        // Read data from MySQL
        DataTable sourceData;
        await using (var mysqlConn = new MySqlConnection(_mysqlConnectionString))
        {
            await mysqlConn.OpenAsync();
            await using var cmd = new MySqlCommand(mysqlQuery, mysqlConn);
            cmd.CommandTimeout = _settings.CommandTimeoutSeconds;

            if (lastSyncTime != null)
            {
                cmd.Parameters.AddWithValue("@since", lastSyncTime.Value);
            }

            var adapter = new MySqlDataAdapter(cmd);
            sourceData = new DataTable();
            adapter.Fill(sourceData);
        }

        int recordCount = sourceData.Rows.Count;
        _logger.LogInformation("  Read {Count} records from MySQL for table {Table}", recordCount, tableName);

        if (recordCount == 0)
        {
            _logger.LogInformation("  No new/updated records for table {Table}", tableName);
            return 0;
        }

        // Write data to SQL Server within a transaction
        await using var sqlConn = new SqlConnection(_sqlServerConnectionString);
        await sqlConn.OpenAsync();
        await using var transaction = (SqlTransaction)await sqlConn.BeginTransactionAsync();

        try
        {
            if (lastSyncTime == null)
            {
                // Full load: truncate destination first
                await TruncateDestinationTableAsync(sqlConn, transaction, tableName);
                // Bulk insert all records
                await BulkCopyAsync(sqlConn, transaction, tableName, sourceData, columns);
            }
            else if (primaryKeys.Count > 0)
            {
                // Incremental: use MERGE (upsert) via a temp table
                await UpsertViaTempTableAsync(sqlConn, transaction, tableName, sourceData, columns, primaryKeys);
            }
            else
            {
                // No PK - fallback: truncate and reload
                _logger.LogWarning("  Table {Table} has no primary key. Falling back to full reload.", tableName);
                await TruncateDestinationTableAsync(sqlConn, transaction, tableName);
                await BulkCopyAsync(sqlConn, transaction, tableName, sourceData, columns);
            }

            await transaction.CommitAsync();
            _logger.LogInformation("  Committed {Count} records to SQL Server for table {Table}", recordCount, tableName);
            return recordCount;
        }
        catch
        {
            // Rollback removes all records for this attempt for this table
            await transaction.RollbackAsync();
            _logger.LogWarning("  Rolled back all changes for table {Table} due to failure", tableName);
            throw; // Re-throw so caller can log the error
        }
    }

    private async Task TruncateDestinationTableAsync(SqlConnection conn, SqlTransaction transaction, string tableName)
    {
        // Attempt TRUNCATE; if it fails due to FK constraints, fall back to DELETE
        try
        {
            var truncateSql = $"TRUNCATE TABLE [dbo].[{tableName}]";
            await using var cmd = new SqlCommand(truncateSql, conn, transaction);
            cmd.CommandTimeout = _settings.CommandTimeoutSeconds;
            await cmd.ExecuteNonQueryAsync();
            _logger.LogDebug("  Truncated destination table {Table}", tableName);
        }
        catch (SqlException)
        {
            var deleteSql = $"DELETE FROM [dbo].[{tableName}]";
            await using var cmd = new SqlCommand(deleteSql, conn, transaction);
            cmd.CommandTimeout = _settings.CommandTimeoutSeconds;
            await cmd.ExecuteNonQueryAsync();
            _logger.LogDebug("  Deleted all rows from destination table {Table} (TRUNCATE failed due to FK)", tableName);
        }
    }

    private async Task BulkCopyAsync(SqlConnection conn, SqlTransaction transaction,
        string tableName, DataTable data, List<string> columns)
    {
        using var bulkCopy = new SqlBulkCopy(conn, SqlBulkCopyOptions.KeepIdentity | SqlBulkCopyOptions.TableLock, transaction)
        {
            DestinationTableName = $"[dbo].[{tableName}]",
            BatchSize = _settings.BatchSize,
            BulkCopyTimeout = _settings.CommandTimeoutSeconds,
            EnableStreaming = true
        };

        // Map columns explicitly
        foreach (var col in columns)
        {
            bulkCopy.ColumnMappings.Add(col, col);
        }

        await bulkCopy.WriteToServerAsync(data);
    }

    /// <summary>
    /// Performs an upsert (INSERT or UPDATE) using a staging temp table and MERGE statement.
    /// 1. Creates a temp table matching the destination schema.
    /// 2. Bulk copies source data into the temp table.
    /// 3. Uses MERGE to insert new records and update existing ones.
    /// 4. Drops the temp table.
    /// </summary>
    private async Task UpsertViaTempTableAsync(SqlConnection conn, SqlTransaction transaction,
        string tableName, DataTable data, List<string> columns, List<string> primaryKeys)
    {
        var tempTableName = $"#Staging_{tableName}";

        // Create temp table with same structure as destination
        var createTempSql = $@"
            SELECT TOP 0 * INTO [{tempTableName}] FROM [dbo].[{tableName}]";

        await using (var cmd = new SqlCommand(createTempSql, conn, transaction))
        {
            cmd.CommandTimeout = _settings.CommandTimeoutSeconds;
            await cmd.ExecuteNonQueryAsync();
        }

        // Bulk copy source data into temp table
        using (var bulkCopy = new SqlBulkCopy(conn, SqlBulkCopyOptions.KeepIdentity, transaction))
        {
            bulkCopy.DestinationTableName = $"[{tempTableName}]";
            bulkCopy.BatchSize = _settings.BatchSize;
            bulkCopy.BulkCopyTimeout = _settings.CommandTimeoutSeconds;

            foreach (var col in columns)
            {
                bulkCopy.ColumnMappings.Add(col, col);
            }

            await bulkCopy.WriteToServerAsync(data);
        }

        // Build MERGE statement
        var joinCondition = string.Join(" AND ",
            primaryKeys.Select(pk => $"Target.[{pk}] = Source.[{pk}]"));

        var nonKeyColumns = columns.Where(c => !primaryKeys.Contains(c, StringComparer.OrdinalIgnoreCase)).ToList();

        var updateSet = string.Join(",\n                ",
            nonKeyColumns.Select(c => $"Target.[{c}] = Source.[{c}]"));

        var insertColumns = string.Join(", ", columns.Select(c => $"[{c}]"));
        var insertValues = string.Join(", ", columns.Select(c => $"Source.[{c}]"));

        var mergeSql = $@"
            MERGE [dbo].[{tableName}] AS Target
            USING [{tempTableName}] AS Source
            ON {joinCondition}
            WHEN MATCHED THEN
                UPDATE SET {updateSet}
            WHEN NOT MATCHED BY TARGET THEN
                INSERT ({insertColumns})
                VALUES ({insertValues});";

        await using (var cmd = new SqlCommand(mergeSql, conn, transaction))
        {
            cmd.CommandTimeout = _settings.CommandTimeoutSeconds;
            await cmd.ExecuteNonQueryAsync();
        }

        // Drop temp table
        await using (var cmd = new SqlCommand($"DROP TABLE [{tempTableName}]", conn, transaction))
        {
            await cmd.ExecuteNonQueryAsync();
        }

        _logger.LogDebug("  MERGE completed for table {Table}", tableName);
    }
}
