using Microsoft.Data.SqlClient;
using CAWSync.Models;
using Microsoft.Extensions.Logging;

namespace CAWSync.Services;

/// <summary>
/// Manages execution logging to the Admin.dbo.CaseAwareSyncLog table.
/// Records sync attempts, record counts, errors, and determines where
/// the last successful sync left off for incremental processing.
/// </summary>
public class SyncLogService
{
    private readonly string _adminConnectionString;
    private readonly ILogger<SyncLogService> _logger;

    public SyncLogService(string adminConnectionString, ILogger<SyncLogService> logger)
    {
        _adminConnectionString = adminConnectionString;
        _logger = logger;
    }

    /// <summary>
    /// Ensures the CaseAwareSyncLog table exists in the Admin database.
    /// </summary>
    public async Task EnsureLogTableExistsAsync()
    {
        await using var connection = new SqlConnection(_adminConnectionString);
        await connection.OpenAsync();

        var sql = @"
            IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[CaseAwareSyncLog]') AND type in (N'U'))
            BEGIN
                CREATE TABLE [dbo].[CaseAwareSyncLog] (
                    [SyncLogId]          INT              IDENTITY(1,1) NOT NULL,
                    [TableName]          NVARCHAR(255)    NOT NULL,
                    [ExecutionStartTime] DATETIME2(3)     NOT NULL,
                    [ExecutionEndTime]   DATETIME2(3)     NULL,
                    [RecordsSynced]      INT              NOT NULL DEFAULT 0,
                    [Status]             NVARCHAR(50)     NOT NULL,
                    [ErrorMessage]       NVARCHAR(MAX)    NULL,
                    CONSTRAINT [PK_CaseAwareSyncLog] PRIMARY KEY CLUSTERED ([SyncLogId] ASC)
                );

                CREATE NONCLUSTERED INDEX [IX_CaseAwareSyncLog_TableName_Status]
                    ON [dbo].[CaseAwareSyncLog] ([TableName], [Status], [ExecutionStartTime] DESC);

                CREATE NONCLUSTERED INDEX [IX_CaseAwareSyncLog_ExecutionStartTime]
                    ON [dbo].[CaseAwareSyncLog] ([ExecutionStartTime] DESC)
                    INCLUDE ([TableName], [Status], [RecordsSynced]);
            END";

        await using var cmd = new SqlCommand(sql, connection);
        await cmd.ExecuteNonQueryAsync();
        _logger.LogInformation("CaseAwareSyncLog table verified/created in Admin database");
    }

    /// <summary>
    /// Logs the start of a sync attempt for a table. Returns the SyncLogId.
    /// </summary>
    public async Task<int> LogSyncStartAsync(string tableName)
    {
        await using var connection = new SqlConnection(_adminConnectionString);
        await connection.OpenAsync();

        var sql = @"
            INSERT INTO [dbo].[CaseAwareSyncLog] ([TableName], [ExecutionStartTime], [RecordsSynced], [Status])
            OUTPUT INSERTED.SyncLogId
            VALUES (@TableName, @StartTime, 0, 'Running')";

        await using var cmd = new SqlCommand(sql, connection);
        cmd.Parameters.AddWithValue("@TableName", tableName);
        cmd.Parameters.AddWithValue("@StartTime", DateTime.UtcNow);

        var syncLogId = (int)(await cmd.ExecuteScalarAsync())!;
        _logger.LogDebug("Sync started for table {Table}, SyncLogId={Id}", tableName, syncLogId);
        return syncLogId;
    }

    /// <summary>
    /// Logs a successful sync completion.
    /// </summary>
    public async Task LogSyncSuccessAsync(int syncLogId, string tableName, int recordsSynced)
    {
        await using var connection = new SqlConnection(_adminConnectionString);
        await connection.OpenAsync();

        var sql = @"
            UPDATE [dbo].[CaseAwareSyncLog]
            SET [ExecutionEndTime] = @EndTime,
                [RecordsSynced] = @RecordsSynced,
                [Status] = 'Success',
                [ErrorMessage] = NULL
            WHERE [SyncLogId] = @SyncLogId";

        await using var cmd = new SqlCommand(sql, connection);
        cmd.Parameters.AddWithValue("@EndTime", DateTime.UtcNow);
        cmd.Parameters.AddWithValue("@RecordsSynced", recordsSynced);
        cmd.Parameters.AddWithValue("@SyncLogId", syncLogId);

        await cmd.ExecuteNonQueryAsync();
        _logger.LogInformation("Table {Table}: Successfully synced {Count} records", tableName, recordsSynced);
    }

    /// <summary>
    /// Logs a failed sync attempt with the error message.
    /// </summary>
    public async Task LogSyncFailureAsync(int syncLogId, string tableName, string errorMessage)
    {
        await using var connection = new SqlConnection(_adminConnectionString);
        await connection.OpenAsync();

        var sql = @"
            UPDATE [dbo].[CaseAwareSyncLog]
            SET [ExecutionEndTime] = @EndTime,
                [RecordsSynced] = 0,
                [Status] = 'Failed',
                [ErrorMessage] = @ErrorMessage
            WHERE [SyncLogId] = @SyncLogId";

        await using var cmd = new SqlCommand(sql, connection);
        cmd.Parameters.AddWithValue("@EndTime", DateTime.UtcNow);
        cmd.Parameters.AddWithValue("@ErrorMessage", errorMessage);
        cmd.Parameters.AddWithValue("@SyncLogId", syncLogId);

        await cmd.ExecuteNonQueryAsync();
        _logger.LogError("Table {Table}: Sync failed - {Error}", tableName, errorMessage);
    }

    /// <summary>
    /// Gets the last successful sync timestamp for a given table.
    /// This is used to determine where to pick up from on subsequent executions.
    /// Returns null if the table has never been successfully synced.
    /// </summary>
    public async Task<DateTime?> GetLastSuccessfulSyncTimeAsync(string tableName)
    {
        await using var connection = new SqlConnection(_adminConnectionString);
        await connection.OpenAsync();

        var sql = @"
            SELECT TOP 1 [ExecutionStartTime]
            FROM [dbo].[CaseAwareSyncLog]
            WHERE [TableName] = @TableName AND [Status] = 'Success'
            ORDER BY [ExecutionStartTime] DESC";

        await using var cmd = new SqlCommand(sql, connection);
        cmd.Parameters.AddWithValue("@TableName", tableName);

        var result = await cmd.ExecuteScalarAsync();
        if (result == null || result == DBNull.Value)
        {
            _logger.LogDebug("No previous successful sync found for table {Table} - will perform full sync", tableName);
            return null;
        }

        var lastSync = (DateTime)result;
        _logger.LogDebug("Last successful sync for table {Table}: {Time:yyyy-MM-dd HH:mm:ss}", tableName, lastSync);
        return lastSync;
    }

    /// <summary>
    /// Gets the list of table names to sync from Admin.dbo.CaseAwareTableList.
    /// </summary>
    public async Task<List<string>> GetTableListAsync()
    {
        var tables = new List<string>();

        await using var connection = new SqlConnection(_adminConnectionString);
        await connection.OpenAsync();

        var sql = "SELECT [CaseAwareTableName] FROM [dbo].[CaseAwareTableList] ORDER BY [CaseAwareTableName]";

        await using var cmd = new SqlCommand(sql, connection);
        await using var reader = await cmd.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            tables.Add(reader.GetString(0));
        }

        _logger.LogInformation("Retrieved {Count} tables to sync from CaseAwareTableList", tables.Count);
        return tables;
    }
}
