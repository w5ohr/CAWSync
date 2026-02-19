namespace CAWSync.Models;

/// <summary>
/// Represents a column definition discovered from MySQL schema.
/// </summary>
public class ColumnDefinition
{
    public string ColumnName { get; set; } = string.Empty;
    public string DataType { get; set; } = string.Empty;
    public string ColumnType { get; set; } = string.Empty;
    public bool IsNullable { get; set; }
    public long? CharacterMaxLength { get; set; }
    public int? NumericPrecision { get; set; }
    public int? NumericScale { get; set; }
    public string? ColumnKey { get; set; }
    public string? Extra { get; set; }
    public string? ColumnDefault { get; set; }
    public int OrdinalPosition { get; set; }
}
