using CopilotWatcher.Services;

namespace CopilotWatcher;

public class Program
{
    public static async Task Main(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddHttpClient();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IPushoverNotifier, PushoverNotifier>();
        builder.Services.AddSingleton<ICopilotModelChecker, CopilotModelChecker>();

        builder.Services.AddOptions<WorkerOptions>()
            .Bind(builder.Configuration.GetSection(WorkerOptions.SectionName))
            .Validate(
                o => WorkerOptions.AllowedIntervalHours.Contains(o.IntervalHours),
                $"Worker:IntervalHours must be one of {string.Join(", ", WorkerOptions.AllowedIntervalHours)} " +
                "(divisors of 24 so boundaries land on clean clock-face positions).")
            .ValidateOnStart();

        builder.Services.AddOptions<PushoverOptions>()
            .Bind(builder.Configuration.GetSection(PushoverOptions.SectionName));

        var runOnce = args.Any(a => string.Equals(a, "--run-once", StringComparison.OrdinalIgnoreCase));

        if (runOnce)
        {
            using var host = builder.Build();
            var checker = host.Services.GetRequiredService<ICopilotModelChecker>();
            await checker.CheckAsync(CancellationToken.None);
            return;
        }

        builder.Services.AddHostedService<Worker>();
        await builder.Build().RunAsync();
    }
}
