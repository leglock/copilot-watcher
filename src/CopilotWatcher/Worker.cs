using CopilotWatcher.Services;

namespace CopilotWatcher;

public sealed class Worker : BackgroundService
{
    private const int IntervalMinutes = 15;

    private readonly ICopilotModelChecker _checker;
    private readonly ILogger<Worker> _logger;
    private readonly TimeProvider _timeProvider;

    public Worker(ICopilotModelChecker checker, ILogger<Worker> logger, TimeProvider timeProvider)
    {
        _checker = checker;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "CopilotWatcher worker started; aligning to {Interval}-minute boundaries.",
            IntervalMinutes);

        while (!stoppingToken.IsCancellationRequested)
        {
            var now = _timeProvider.GetLocalNow();
            var nextTick = NextBoundary(now);
            var delay = nextTick - now;

            _logger.LogDebug("Next CheckCopilotModels run scheduled for {NextTick:o}.", nextTick);

            try
            {
                await Task.Delay(delay, _timeProvider, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            await _checker.CheckAsync(stoppingToken);
        }
    }

    internal static DateTimeOffset NextBoundary(DateTimeOffset now)
    {
        var minutesToAdd = IntervalMinutes - (now.Minute % IntervalMinutes);
        var candidate = new DateTimeOffset(
                now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, now.Offset)
            .AddMinutes(minutesToAdd);

        return candidate <= now ? candidate.AddMinutes(IntervalMinutes) : candidate;
    }
}
