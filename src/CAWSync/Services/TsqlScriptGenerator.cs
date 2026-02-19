using CAWSync.Models;
using Microsoft.Extensions.Logging;

namespace CAWSync.Services;

/// <summary>
/// Generates T-SQL CREATE TABLE scripts from MySQL table definitions,
/// mapping MySQL data types to their SQL Server equivalents.
/// </summary>
public class TsqlScriptGenerator
{
    private readonly ILogger<TsqlScriptGenerator> _logger;

    public TsqlScriptGenerator(ILogger<TsqlScriptGenerator> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Generates a T-SQL CREATE TABLE script for each table definition.
    /// </summary>
    public string GenerateCreateTableScript(TableDefinition table)
    {
        var sb = new System.Text.StringBuilder();

        sb.AppendLine($"-- ============================================");
        sb.AppendLine($"-- Table: [dbo].[{table.TableName}]");
        if (!string.IsNullOrWhiteSpace(table.TableComment))
            sb.AppendLine($"-- Comment: {table.TableComment}");
        sb.AppendLine($"-- ============================================");
        sb.AppendLine();

        sb.AppendLine($"IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[{table.TableName}]') AND type in (N'U'))");
        sb.AppendLine("BEGIN");
        sb.AppendLine($"    CREATE TABLE [dbo].[{table.TableName}] (");

        // Columns
        for (int i = 0; i < table.Columns.Count; i++)
        {
            var col = table.Columns[i];
            var comma = i < table.Columns.Count - 1 || table.Indexes.Any(idx => idx.IsPrimary) ? "," : "";
            var sqlType = MapMySqlToSqlServerType(col);
            var nullable = col.IsNullable ? "NULL" : "NOT NULL";
            var identity = (col.Extra?.Contains("auto_increment", StringComparison.OrdinalIgnoreCase) == true)
                ? " IDENTITY(1,1)" : "";

            sb.AppendLine($"        [{col.ColumnName}] {sqlType}{identity} {nullable}{comma}");
        }

        // Primary key constraint
        var pk = table.Indexes.FirstOrDefault(idx => idx.IsPrimary);
        if (pk != null)
        {
            var pkCols = string.Join(", ", pk.Columns.Select(c => $"[{c}]"));
            sb.AppendLine($"        CONSTRAINT [PK_{table.TableName}] PRIMARY KEY CLUSTERED ({pkCols})");
        }

        sb.AppendLine("    );");
        sb.AppendLine("END");
        sb.AppendLine("GO");
        sb.AppendLine();

        // Non-primary indexes
        foreach (var idx in table.Indexes.Where(i => !i.IsPrimary))
        {
            var unique = idx.IsUnique ? "UNIQUE " : "";
            var idxCols = string.Join(", ", idx.Columns.Select(c => $"[{c}]"));
            var safeIdxName = idx.IndexName.Length > 128 ? idx.IndexName.Substring(0, 128) : idx.IndexName;

            sb.AppendLine($"IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = N'{safeIdxName}' AND object_id = OBJECT_ID(N'[dbo].[{table.TableName}]'))");
            sb.AppendLine($"    CREATE {unique}NONCLUSTERED INDEX [{safeIdxName}] ON [dbo].[{table.TableName}] ({idxCols});");
            sb.AppendLine("GO");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    /// <summary>
    /// Generates a combined script for all tables, including foreign keys at the end.
    /// </summary>
    public string GenerateAllTablesScript(List<TableDefinition> tables)
    {
        var sb = new System.Text.StringBuilder();

        sb.AppendLine("-- ============================================");
        sb.AppendLine("-- CaseAware Destination Tables");
        sb.AppendLine($"-- Generated: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine("-- Target Database: [CaseAware] on CAPP-967");
        sb.AppendLine("-- ============================================");
        sb.AppendLine();
        sb.AppendLine("USE [CaseAware];");
        sb.AppendLine("GO");
        sb.AppendLine();

        // Create all tables first
        foreach (var table in tables)
        {
            sb.Append(GenerateCreateTableScript(table));
        }

        // Add foreign keys after all tables are created
        sb.AppendLine("-- ============================================");
        sb.AppendLine("-- Foreign Key Constraints");
        sb.AppendLine("-- ============================================");
        sb.AppendLine();

        foreach (var table in tables)
        {
            foreach (var fk in table.ForeignKeys)
            {
                sb.AppendLine($"IF NOT EXISTS (SELECT * FROM sys.foreign_keys WHERE name = N'{fk.ConstraintName}')");
                sb.AppendLine($"    ALTER TABLE [dbo].[{table.TableName}]");
                sb.AppendLine($"        ADD CONSTRAINT [{fk.ConstraintName}]");
                sb.AppendLine($"        FOREIGN KEY ([{fk.ColumnName}])");
                sb.AppendLine($"        REFERENCES [dbo].[{fk.ReferencedTableName}] ([{fk.ReferencedColumnName}]);");
                sb.AppendLine("GO");
                sb.AppendLine();
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Generates individual script files per table and writes them to disk.
    /// </summary>
    public async Task GenerateScriptFilesAsync(List<TableDefinition> tables, string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);

        // Combined script
        var allScript = GenerateAllTablesScript(tables);
        var combinedPath = Path.Combine(outputDirectory, "CreateAllTables.sql");
        await File.WriteAllTextAsync(combinedPath, allScript);
        _logger.LogInformation("Generated combined TSQL script: {Path}", combinedPath);

        // Individual table scripts
        foreach (var table in tables)
        {
            var script = GenerateCreateTableScript(table);
            var filePath = Path.Combine(outputDirectory, $"Create_{table.TableName}.sql");
            await File.WriteAllTextAsync(filePath, script);
        }
        _logger.LogInformation("Generated {Count} individual table TSQL scripts in {Dir}", tables.Count, outputDirectory);
    }

    /// <summary>
    /// Maps a MySQL data type to its SQL Server equivalent.
    /// </summary>
    public static string MapMySqlToSqlServerType(ColumnDefinition col)
    {
        var mysqlType = col.DataType.ToLowerInvariant();

        return mysqlType switch
        {
            // Integer types
            "tinyint" => col.ColumnType.Contains("tinyint(1)") ? "BIT" : "TINYINT",
            "smallint" => "SMALLINT",
            "mediumint" => "INT",
            "int" or "integer" => "INT",
            "bigint" => "BIGINT",

            // Decimal / numeric
            "decimal" or "numeric" => $"DECIMAL({col.NumericPrecision ?? 18}, {col.NumericScale ?? 0})",
            "float" => "FLOAT",
            "double" => "FLOAT(53)",

            // String types
            "char" => $"NCHAR({Math.Min(col.CharacterMaxLength ?? 1, 4000)})",
            "varchar" => col.CharacterMaxLength > 8000 || col.CharacterMaxLength == null
                ? "NVARCHAR(MAX)"
                : $"NVARCHAR({col.CharacterMaxLength})",
            "tinytext" => "NVARCHAR(255)",
            "text" => "NVARCHAR(MAX)",
            "mediumtext" => "NVARCHAR(MAX)",
            "longtext" => "NVARCHAR(MAX)",

            // Binary types
            "binary" => $"BINARY({Math.Min(col.CharacterMaxLength ?? 1, 8000)})",
            "varbinary" => col.CharacterMaxLength > 8000
                ? "VARBINARY(MAX)"
                : $"VARBINARY({col.CharacterMaxLength ?? 8000})",
            "tinyblob" => "VARBINARY(255)",
            "blob" => "VARBINARY(MAX)",
            "mediumblob" => "VARBINARY(MAX)",
            "longblob" => "VARBINARY(MAX)",

            // Date/time types
            "date" => "DATE",
            "datetime" => "DATETIME2(3)",
            "timestamp" => "DATETIME2(3)",
            "time" => "TIME",
            "year" => "SMALLINT",

            // Other types
            "bit" => $"VARBINARY({Math.Max((col.NumericPrecision ?? 1) / 8 + 1, 1)})",
            "enum" => "NVARCHAR(255)",
            "set" => "NVARCHAR(1000)",
            "json" => "NVARCHAR(MAX)",
            "geometry" or "point" or "linestring" or "polygon"
                or "multipoint" or "multilinestring" or "multipolygon"
                or "geometrycollection" => "NVARCHAR(MAX)",
            "boolean" or "bool" => "BIT",

            _ => "NVARCHAR(MAX)" // fallback
        };
    }
}
