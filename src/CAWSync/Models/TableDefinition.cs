namespace CAWSync.Models;

/// <summary>
/// Represents a full table definition including all columns and indexes.
/// </summary>
public class TableDefinition
{
    public string TableName { get; set; } = string.Empty;
    public string? TableComment { get; set; }
    public List<ColumnDefinition> Columns { get; set; } = new();
    public List<IndexDefinition> Indexes { get; set; } = new();
    public List<ForeignKeyDefinition> ForeignKeys { get; set; } = new();
}
