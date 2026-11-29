namespace ThinkFan.Service;

public sealed class ServiceOptions
{
    public bool EnableWrites { get; set; } = false;
    public int HeartbeatTimeoutSeconds { get; set; } = 5;
    public int PollIntervalMilliseconds { get; set; } = 250;
}
