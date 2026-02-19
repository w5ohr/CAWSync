using MySqlConnector;
using CAWSync.Models;
using Microsoft.Extensions.Logging;

namespace CAWSync.Services;

/// <summary>
/// Discovers the MySQL database schema: tables, columns, indexes, and foreign keys.
/// Provides the database model from the source MySQL instance.
/// </summary>
public class MySqlSchemaService
{
    private readonly string _connectionString;
    private readonly ILogger<MySqlSchemaService> _logger;

    public MySqlSchemaService(string connectionString, ILogger<MySqlSchemaService> logger)
    {
        _connectionString = connectionString;
        _logger = logger;
    }

    /// <summary>
    /// Pulls the complete database model from MySQL, including all tables, columns,
    /// indexes, and foreign key relationships.
    /// </summary>
    public async Task<List<TableDefinition>> GetDatabaseModelAsync()
    {
        var tables = new List<TableDefinition>();

        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();

        var databaseName = connection.Database;
        _logger.LogInformation("Discovering schema for MySQL database: {Database}", databaseName);

        // Get all tables
        var tableNames = await GetTableNamesAsync(connection, databaseName);
        _logger.LogInformation("Found {Count} tables in database", tableNames.Count);

        foreach (var tableName in tableNames)
        {
            var tableDef = new TableDefinition { TableName = tableName };

            tableDef.Columns = await GetColumnsAsync(connection, databaseName, tableName);
            tableDef.Indexes = await GetIndexesAsync(connection, databaseName, tableName);
            tableDef.ForeignKeys = await GetForeignKeysAsync(connection, databaseName, tableName);
            tableDef.TableComment = await GetTableCommentAsync(connection, databaseName, tableName);

            tables.Add(tableDef);
            _logger.LogDebug("  Table: {Table} - {ColCount} columns, {IdxCount} indexes, {FkCount} foreign keys",
                tableName, tableDef.Columns.Count, tableDef.Indexes.Count, tableDef.ForeignKeys.Count);
        }

        return tables;
    }

    private async Task<List<string>> GetTableNamesAsync(MySqlConnection connection, string database)
    {
        var tables = new List<string>();
        await using var cmd = new MySqlCommand(
            @"SELECT TABLE_NAME
              FROM INFORMATION_SCHEMA.TABLES
              WHERE TABLE_SCHEMA = @db AND TABLE_TYPE = 'BASE TABLE'
              ORDER BY TABLE_NAME", connection);
        cmd.Parameters.AddWithValue("@db", database);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            tables.Add(reader.GetString(0));
        }
        return tables;
    }

    private async Task<List<ColumnDefinition>> GetColumnsAsync(MySqlConnection connection, string database, string tableName)
    {
        var columns = new List<ColumnDefinition>();
        await using var cmd = new MySqlCommand(
            @"SELECT COLUMN_NAME, DATA_TYPE, COLUMN_TYPE, IS_NULLABLE,
                     CHARACTER_MAXIMUM_LENGTH, NUMERIC_PRECISION, NUMERIC_SCALE,
                     COLUMN_KEY, EXTRA, COLUMN_DEFAULT, ORDINAL_POSITION
              FROM INFORMATION_SCHEMA.COLUMNS
              WHERE TABLE_SCHEMA = @db AND TABLE_NAME = @table
              ORDER BY ORDINAL_POSITION", connection);
        cmd.Parameters.AddWithValue("@db", database);
        cmd.Parameters.AddWithValue("@table", tableName);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            columns.Add(new ColumnDefinition
            {
                ColumnName = reader.GetString("COLUMN_NAME"),
                DataType = reader.GetString("DATA_TYPE"),
                ColumnType = reader.GetString("COLUMN_TYPE"),
                IsNullable = reader.GetString("IS_NULLABLE") == "YES",
                CharacterMaxLength = reader.IsDBNull(reader.GetOrdinal("CHARACTER_MAXIMUM_LENGTH"))
                    ? null : reader.GetInt64("CHARACTER_MAXIMUM_LENGTH"),
                NumericPrecision = reader.IsDBNull(reader.GetOrdinal("NUMERIC_PRECISION"))
                    ? null : Convert.ToInt32(reader.GetValue(reader.GetOrdinal("NUMERIC_PRECISION"))),
                NumericScale = reader.IsDBNull(reader.GetOrdinal("NUMERIC_SCALE"))
                    ? null : Convert.ToInt32(reader.GetValue(reader.GetOrdinal("NUMERIC_SCALE"))),
                ColumnKey = reader.IsDBNull(reader.GetOrdinal("COLUMN_KEY"))
                    ? null : reader.GetString("COLUMN_KEY"),
                Extra = reader.IsDBNull(reader.GetOrdinal("EXTRA"))
                    ? null : reader.GetString("EXTRA"),
                ColumnDefault = reader.IsDBNull(reader.GetOrdinal("COLUMN_DEFAULT"))
                    ? null : reader.GetString("COLUMN_DEFAULT"),
                OrdinalPosition = reader.GetInt32("ORDINAL_POSITION")
            });
        }
        return columns;
    }

    private async Task<List<IndexDefinition>> GetIndexesAsync(MySqlConnection connection, string database, string tableName)
    {
        var indexDict = new Dictionary<string, IndexDefinition>();
        await using var cmd = new MySqlCommand(
            @"SELECT INDEX_NAME, NON_UNIQUE, COLUMN_NAME, SEQ_IN_INDEX
              FROM INFORMATION_SCHEMA.STATISTICS
              WHERE TABLE_SCHEMA = @db AND TABLE_NAME = @table
              ORDER BY INDEX_NAME, SEQ_IN_INDEX", connection);
        cmd.Parameters.AddWithValue("@db", database);
        cmd.Parameters.AddWithValue("@table", tableName);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var indexName = reader.GetString("INDEX_NAME");
            var nonUnique = reader.GetInt32("NON_UNIQUE");
            var columnName = reader.GetString("COLUMN_NAME");

            if (!indexDict.TryGetValue(indexName, out var idx))
            {
                idx = new IndexDefinition
                {
                    IndexName = indexName,
                    IsUnique = nonUnique == 0,
                    IsPrimary = indexName == "PRIMARY"
                };
                indexDict[indexName] = idx;
            }
            idx.Columns.Add(columnName);
        }
        return indexDict.Values.ToList();
    }

    private async Task<List<ForeignKeyDefinition>> GetForeignKeysAsync(MySqlConnection connection, string database, string tableName)
    {
        var fks = new List<ForeignKeyDefinition>();
        await using var cmd = new MySqlCommand(
            @"SELECT CONSTRAINT_NAME, COLUMN_NAME, REFERENCED_TABLE_NAME, REFERENCED_COLUMN_NAME
              FROM INFORMATION_SCHEMA.KEY_COLUMN_USAGE
              WHERE TABLE_SCHEMA = @db AND TABLE_NAME = @table
                AND REFERENCED_TABLE_NAME IS NOT NULL
              ORDER BY CONSTRAINT_NAME, ORDINAL_POSITION", connection);
        cmd.Parameters.AddWithValue("@db", database);
        cmd.Parameters.AddWithValue("@table", tableName);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            fks.Add(new ForeignKeyDefinition
            {
                ConstraintName = reader.GetString("CONSTRAINT_NAME"),
                ColumnName = reader.GetString("COLUMN_NAME"),
                ReferencedTableName = reader.GetString("REFERENCED_TABLE_NAME"),
                ReferencedColumnName = reader.GetString("REFERENCED_COLUMN_NAME")
            });
        }
        return fks;
    }

    private async Task<string?> GetTableCommentAsync(MySqlConnection connection, string database, string tableName)
    {
        await using var cmd = new MySqlCommand(
            @"SELECT TABLE_COMMENT
              FROM INFORMATION_SCHEMA.TABLES
              WHERE TABLE_SCHEMA = @db AND TABLE_NAME = @table", connection);
        cmd.Parameters.AddWithValue("@db", database);
        cmd.Parameters.AddWithValue("@table", tableName);

        var result = await cmd.ExecuteScalarAsync();
        var comment = result?.ToString();
        return string.IsNullOrWhiteSpace(comment) ? null : comment;
    }

    /// <summary>
    /// Gets the primary key columns for a specific table.
    /// </summary>
    public async Task<List<string>> GetPrimaryKeyColumnsAsync(string tableName)
    {
        var pkColumns = new List<string>();
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();

        await using var cmd = new MySqlCommand(
            @"SELECT COLUMN_NAME
              FROM INFORMATION_SCHEMA.KEY_COLUMN_USAGE
              WHERE TABLE_SCHEMA = @db AND TABLE_NAME = @table
                AND CONSTRAINT_NAME = 'PRIMARY'
              ORDER BY ORDINAL_POSITION", connection);
        cmd.Parameters.AddWithValue("@db", connection.Database);
        cmd.Parameters.AddWithValue("@table", tableName);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            pkColumns.Add(reader.GetString(0));
        }
        return pkColumns;
    }

    /// <summary>
    /// Gets all column names for a specific table.
    /// </summary>
    public async Task<List<string>> GetColumnNamesAsync(string tableName)
    {
        var columns = new List<string>();
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();

        await using var cmd = new MySqlCommand(
            @"SELECT COLUMN_NAME
              FROM INFORMATION_SCHEMA.COLUMNS
              WHERE TABLE_SCHEMA = @db AND TABLE_NAME = @table
              ORDER BY ORDINAL_POSITION", connection);
        cmd.Parameters.AddWithValue("@db", connection.Database);
        cmd.Parameters.AddWithValue("@table", tableName);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            columns.Add(reader.GetString(0));
        }
        return columns;
    }
}
