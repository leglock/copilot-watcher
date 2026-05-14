using CopilotWatcher.Services;

namespace CopilotWatcher;

public class Program
{
    public static async Task Main(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddHttpClient();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<ICopilotModelChecker, CopilotModelChecker>();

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
