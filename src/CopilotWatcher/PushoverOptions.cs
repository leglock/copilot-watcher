namespace CopilotWatcher;

public sealed class PushoverOptions
{
    public const string SectionName = "Pushover";

    public string? Token { get; set; }
    public string? User { get; set; }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Token) && !string.IsNullOrWhiteSpace(User);
}
