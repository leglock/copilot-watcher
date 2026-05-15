using System.Text.Json;
using Microsoft.Extensions.Options;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace CopilotWatcher.Services;

public interface ICopilotModelChecker
{
    Task CheckAsync(CancellationToken cancellationToken);
}

public sealed class CopilotModelChecker : ICopilotModelChecker
{
    private const string ModelListUrl =
        "https://raw.githubusercontent.com/github/docs/refs/heads/main/data/tables/copilot/model-release-status.yml";
    private const string CacheFileName = "models.json";

    private static readonly IDeserializer YamlDeserializer = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private readonly string _dataDirectory;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IPushoverNotifier _notifier;
    private readonly ILogger<CopilotModelChecker> _logger;

    public CopilotModelChecker(
        IHttpClientFactory httpClientFactory,
        IPushoverNotifier notifier,
        IOptions<DataOptions> dataOptions,
        ILogger<CopilotModelChecker> logger)
    {
        _httpClientFactory = httpClientFactory;
        _notifier = notifier;
        _dataDirectory = DataOptions.ResolveDirectory(dataOptions.Value.Directory);
        _logger = logger;
    }

    public async Task CheckAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<CopilotModel> current;
        try
        {
            current = await FetchAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to fetch or parse the Copilot model list from {Url}.", ModelListUrl);
            return;
        }

        var cachePath = EnsureCachePath();
        var previous = await LoadCacheAsync(cachePath, cancellationToken);

        if (previous is null)
        {
            _logger.LogInformation(
                "Initial Copilot model snapshot captured ({Count} models). Cached at {Path}.",
                current.Count, cachePath);
        }
        else
        {
            var (added, removed) = ComputeDiff(previous, current);
            LogDiff(added, removed, current.Count);
            await _notifier.NotifyChangesAsync(added, removed, cancellationToken);
        }

        await SaveCacheAsync(cachePath, current, cancellationToken);
    }

    private async Task<IReadOnlyList<CopilotModel>> FetchAsync(CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient(nameof(CopilotModelChecker));
        var yaml = await client.GetStringAsync(ModelListUrl, cancellationToken);
        return YamlDeserializer.Deserialize<List<CopilotModel>>(yaml) ?? new List<CopilotModel>();
    }

    private string EnsureCachePath()
    {
        Directory.CreateDirectory(_dataDirectory);
        return Path.Combine(_dataDirectory, CacheFileName);
    }

    private async Task<IReadOnlyList<CopilotModel>?> LoadCacheAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return null;
        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<List<CopilotModel>>(stream, JsonOptions, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to read cached model list at {Path}; treating as no prior snapshot.", path);
            return null;
        }
    }

    private static async Task SaveCacheAsync(string path, IReadOnlyList<CopilotModel> models, CancellationToken cancellationToken)
    {
        var tmp = path + ".tmp";
        await using (var stream = File.Create(tmp))
        {
            await JsonSerializer.SerializeAsync(stream, models, JsonOptions, cancellationToken);
        }
        File.Move(tmp, path, overwrite: true);
    }

    private static (IReadOnlyList<CopilotModel> Added, IReadOnlyList<CopilotModel> Removed) ComputeDiff(
        IReadOnlyList<CopilotModel> previous, IReadOnlyList<CopilotModel> current)
    {
        var previousByName = previous.ToDictionary(m => m.Name, StringComparer.Ordinal);
        var currentByName = current.ToDictionary(m => m.Name, StringComparer.Ordinal);

        var added = currentByName.Keys.Except(previousByName.Keys)
            .OrderBy(n => n, StringComparer.Ordinal)
            .Select(n => currentByName[n])
            .ToList();
        var removed = previousByName.Keys.Except(currentByName.Keys)
            .OrderBy(n => n, StringComparer.Ordinal)
            .Select(n => previousByName[n])
            .ToList();

        return (added, removed);
    }

    private void LogDiff(IReadOnlyList<CopilotModel> added, IReadOnlyList<CopilotModel> removed, int totalCount)
    {
        foreach (var model in added)
        {
            _logger.LogInformation(
                "Copilot model added: {Name} (provider={Provider}, status={Status}).",
                model.Name, model.Provider, model.ReleaseStatus);
        }

        foreach (var model in removed)
        {
            _logger.LogInformation(
                "Copilot model removed: {Name} (was provider={Provider}, status={Status}).",
                model.Name, model.Provider, model.ReleaseStatus);
        }

        if (added.Count == 0 && removed.Count == 0)
        {
            _logger.LogInformation("Copilot model list unchanged ({Count} models).", totalCount);
        }
    }
}
