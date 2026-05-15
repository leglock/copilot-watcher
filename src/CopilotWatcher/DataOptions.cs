namespace CopilotWatcher;

public sealed class DataOptions
{
    public const string SectionName = "Data";
    private const string DefaultDirectoryName = ".copilot-watcher";

    public string? Directory { get; set; }

    public static string ResolveDirectory(string? configuredDirectory)
    {
        if (!string.IsNullOrWhiteSpace(configuredDirectory))
        {
            return configuredDirectory;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, DefaultDirectoryName);
    }
}
