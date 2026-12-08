using System.Runtime.CompilerServices;
using Jellyfin.Plugin.OpenSearch.Configuration;
using Jellyfin.Plugin.OpenSearch.Services;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.OpenSearch.Search;

/// <summary>
/// Jellyfin 12+ native external search provider backed by OpenSearch with automatic circuit-breaker fallback.
/// </summary>
public sealed class OpenSearchSearchProvider : IExternalSearchProvider
{
    private readonly IOpenSearchClient _client;
    private readonly ICredentialProvider _credentialProvider;
    private readonly Func<PluginConfiguration> _configAccessor;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<OpenSearchSearchProvider> _logger;
    private readonly Lock _breakerLock = new();

    private int _consecutiveFailures;
    private DateTimeOffset? _circuitOpenUntilUtc;
    private string? _lastError;

    public OpenSearchSearchProvider(
        IOpenSearchClient client,
        ICredentialProvider credentialProvider,
        ILogger<OpenSearchSearchProvider> logger)
        : this(
            client,
            credentialProvider,
            () => Plugin.Instance?.Configuration ?? new PluginConfiguration(),
            TimeProvider.System,
            logger)
    {
    }

    internal OpenSearchSearchProvider(
        IOpenSearchClient client,
        ICredentialProvider credentialProvider,
        Func<PluginConfiguration> configAccessor,
        TimeProvider timeProvider,
        ILogger<OpenSearchSearchProvider> logger)
    {
        _client = client;
        _credentialProvider = credentialProvider;
        _configAccessor = configAccessor;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public string Name => "OpenSearch";

    public MetadataPluginType Type => MetadataPluginType.SearchProvider;

    public int Priority => _configAccessor().SearchPriority;

    public bool IsCircuitOpen
    {
        get
        {
            lock (_breakerLock)
            {
                return _circuitOpenUntilUtc.HasValue && _timeProvider.GetUtcNow() < _circuitOpenUntilUtc.Value;
            }
        }
    }

    public DateTime? CircuitResetUtc
    {
        get
        {
            lock (_breakerLock)
            {
                if (_circuitOpenUntilUtc.HasValue && _timeProvider.GetUtcNow() < _circuitOpenUntilUtc.Value)
                {
                    return _circuitOpenUntilUtc.Value.UtcDateTime;
                }

                return null;
            }
        }
    }

    public string? LastError
    {
        get
        {
            lock (_breakerLock)
            {
                return _lastError;
            }
        }
    }

    public void ResetCircuitBreaker()
    {
        lock (_breakerLock)
        {
            _consecutiveFailures = 0;
            _circuitOpenUntilUtc = null;
            _lastError = null;
        }
    }

    public bool CanSearch(SearchProviderQuery query)
    {
        if (query is null || string.IsNullOrWhiteSpace(query.SearchTerm))
        {
            return false;
        }

        var config = _configAccessor();
        if (!config.Enabled || string.IsNullOrWhiteSpace(config.OpenSearchUrl))
        {
            return false;
        }

        if (config.AuthMode != OpenSearchAuthMode.None)
        {
            var creds = _credentialProvider.Resolve(config);
            if (string.Equals(creds.Source, "Missing", StringComparison.Ordinal))
            {
                return false;
            }
        }

        return !IsCircuitOpen;
    }

    public async Task<IReadOnlyList<SearchResult>> SearchAsync(
        SearchProviderQuery query,
        CancellationToken cancellationToken)
    {
        if (!CanSearch(query))
        {
            return [];
        }

        var config = _configAccessor();

        try
        {
            var response = await _client.SearchAsync(config, query, cancellationToken).ConfigureAwait(false);
            RecordSuccess();

            if (response.Hits.Count == 0)
            {
                return [];
            }

            var results = new List<SearchResult>(response.Hits.Count);
            foreach (var hit in response.Hits)
            {
                results.Add(new SearchResult(hit.ItemId, hit.Score));
            }

            _logger.LogDebug(
                "OpenSearch returned {Count}/{Total} results for '{Term}' in {TookMs}ms.",
                results.Count,
                response.TotalHits,
                query.SearchTerm,
                response.TookMs);

            return results;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            RecordFailure(ex.Message, config.CircuitBreakerCooldownSeconds);
            _logger.LogWarning(
                ex,
                "OpenSearch query failed for '{Term}'. Falling back to Jellyfin built-in search.",
                query.SearchTerm);
            return [];
        }
    }

    async IAsyncEnumerable<SearchResult> IExternalSearchProvider.SearchAsync(
        SearchProviderQuery query,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var results = await SearchAsync(query, cancellationToken).ConfigureAwait(false);
        foreach (var result in results)
        {
            yield return result;
        }
    }

    private void RecordSuccess()
    {
        lock (_breakerLock)
        {
            _consecutiveFailures = 0;
            _circuitOpenUntilUtc = null;
            _lastError = null;
        }
    }

    private void RecordFailure(string errorMessage, int cooldownSeconds)
    {
        lock (_breakerLock)
        {
            _consecutiveFailures++;
            _lastError = errorMessage;

            var clampedCooldown = Math.Clamp(cooldownSeconds, 5, 600);
            _circuitOpenUntilUtc = _timeProvider.GetUtcNow().AddSeconds(clampedCooldown);
        }
    }
}
