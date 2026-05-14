using System.Text;
using Microsoft.Extensions.Options;

namespace CopilotWatcher.Services;

public interface IPushoverNotifier
{
    Task NotifyChangesAsync(
        IReadOnlyList<CopilotModel> added,
        IReadOnlyList<CopilotModel> removed,
        CancellationToken cancellationToken);
}

public sealed class PushoverNotifier : IPushoverNotifier
{
    private const string Endpoint = "https://api.pushover.net/1/messages.json";
    private const string Title = "CopilotWatcher";
    private const int PushoverMessageLimit = 1024;

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly PushoverOptions _options;
    private readonly ILogger<PushoverNotifier> _logger;

    public PushoverNotifier(
        IHttpClientFactory httpClientFactory,
        IOptions<PushoverOptions> options,
        ILogger<PushoverNotifier> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
        _logger = logger;
    }

    public async Task NotifyChangesAsync(
        IReadOnlyList<CopilotModel> added,
        IReadOnlyList<CopilotModel> removed,
        CancellationToken cancellationToken)
    {
        if (!_options.IsConfigured) return;
        if (added.Count == 0 && removed.Count == 0) return;

        var form = new Dictionary<string, string>
        {
            ["token"] = _options.Token!,
            ["user"] = _options.User!,
            ["title"] = Title,
            ["message"] = BuildMessage(added, removed),
        };

        try
        {
            var client = _httpClientFactory.CreateClient(nameof(PushoverNotifier));
            using var content = new FormUrlEncodedContent(form);
            using var response = await client.PostAsync(Endpoint, content, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogWarning(
                    "Pushover notification failed (HTTP {Status}): {Body}",
                    (int)response.StatusCode, body);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to send Pushover notification.");
        }
    }

    private static string BuildMessage(
        IReadOnlyList<CopilotModel> added,
        IReadOnlyList<CopilotModel> removed)
    {
        var sb = new StringBuilder();

        if (added.Count > 0)
        {
            sb.Append("Added (").Append(added.Count).AppendLine("):");
            foreach (var m in added) sb.Append("  + ").AppendLine(m.Name);
        }

        if (removed.Count > 0)
        {
            if (sb.Length > 0) sb.AppendLine();
            sb.Append("Removed (").Append(removed.Count).AppendLine("):");
            foreach (var m in removed) sb.Append("  - ").AppendLine(m.Name);
        }

        var text = sb.ToString().TrimEnd();
        return text.Length <= PushoverMessageLimit
            ? text
            : text[..(PushoverMessageLimit - 3)] + "...";
    }
}
