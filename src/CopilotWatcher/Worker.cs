using CopilotWatcher.Services;
using Microsoft.Extensions.Options;

namespace CopilotWatcher;

public sealed class Worker : BackgroundService
{
    private readonly ICopilotModelChecker _checker;
    private readonly ILogger<Worker> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly int _intervalHours;

    public Worker(
        ICopilotModelChecker checker,
        ILogger<Worker> logger,
        TimeProvider timeProvider,
        IOptions<WorkerOptions> options)
    {
        _checker = checker;
        _logger = logger;
        _timeProvider = timeProvider;
        _intervalHours = options.Value.IntervalHours;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "CopilotWatcher worker started; aligning to {Interval}-hour boundaries (anchored to local midnight).",
            _intervalHours);

        while (!stoppingToken.IsCancellationRequested)
        {
            var now = _timeProvider.GetLocalNow();
            var nextTick = NextBoundary(now, _intervalHours);

            _logger.LogInformation("Next CheckCopilotModels run scheduled for {NextTick:o}.", nextTick);

            try
            {
                await Task.Delay(nextTick - now, _timeProvider, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            await _checker.CheckAsync(stoppingToken);
        }
    }

    internal static DateTimeOffset NextBoundary(DateTimeOffset now, int intervalHours)
    {
        var midnight = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, now.Offset);
        var hoursToAdd = intervalHours - (now.Hour % intervalHours);
        return midnight.AddHours(now.Hour + hoursToAdd);
    }
}
