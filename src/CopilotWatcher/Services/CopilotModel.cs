namespace CopilotWatcher.Services;

public sealed record CopilotModel
{
    public string Name { get; init; } = "";
    public string Provider { get; init; } = "";
    public string ReleaseStatus { get; init; } = "";
    public bool AgentMode { get; init; }
    public bool AskMode { get; init; }
    public bool EditMode { get; init; }
}
