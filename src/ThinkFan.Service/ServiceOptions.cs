namespace ThinkFan.Service;

public sealed record ServiceOptions(bool EnableWrites = false)
{
    public TimeSpan HeartbeatTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(500);
    public TimeSpan FrameTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan ReplyTimeout { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan KernelWatchdogTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public int MaxConsecutiveReadFailures { get; init; } = 3;
}
