namespace CAWSync.Configuration;

public class SyncSettings
{
    public int BatchSize { get; set; } = 10000;
    public int CommandTimeoutSeconds { get; set; } = 300;
    public int MaxRetryCount { get; set; } = 3;
    public int RetryDelaySeconds { get; set; } = 5;
}
