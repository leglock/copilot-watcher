namespace CopilotWatcher;

public sealed class WorkerOptions
{
    public const string SectionName = "Worker";
    public const int DefaultIntervalHours = 1;
    public static readonly IReadOnlyList<int> AllowedIntervalHours =
        new[] { 1, 2, 3, 4, 6, 8, 12, 24 };

    public int IntervalHours { get; set; } = DefaultIntervalHours;
}
