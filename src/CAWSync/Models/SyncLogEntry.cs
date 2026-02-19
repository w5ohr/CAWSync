namespace CAWSync.Models;

/// <summary>
/// Represents a single sync execution log entry written to Admin.dbo.CaseAwareSyncLog.
/// </summary>
public class SyncLogEntry
{
    public int SyncLogId { get; set; }
    public string TableName { get; set; } = string.Empty;
    public DateTime ExecutionStartTime { get; set; }
    public DateTime? ExecutionEndTime { get; set; }
    public int RecordsSynced { get; set; }
    public string Status { get; set; } = string.Empty; // "Success" or "Failed"
    public string? ErrorMessage { get; set; }
}
