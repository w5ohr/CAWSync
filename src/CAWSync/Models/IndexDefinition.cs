namespace CAWSync.Models;

public class IndexDefinition
{
    public string IndexName { get; set; } = string.Empty;
    public bool IsUnique { get; set; }
    public bool IsPrimary { get; set; }
    public List<string> Columns { get; set; } = new();
}
