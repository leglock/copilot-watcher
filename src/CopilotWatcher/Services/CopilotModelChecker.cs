namespace CopilotWatcher.Services;

public interface ICopilotModelChecker
{
    Task CheckAsync(CancellationToken cancellationToken);
}

public sealed class CopilotModelChecker : ICopilotModelChecker
{
    private readonly ILogger<CopilotModelChecker> _logger;

    public CopilotModelChecker(ILogger<CopilotModelChecker> logger)
    {
        _logger = logger;
    }

    public Task CheckAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("CheckCopilotModels ran at {Timestamp:o}", DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }
}
