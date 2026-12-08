using System.Diagnostics;
using System.Net.Mime;
using Jellyfin.Plugin.OpenSearch.Configuration;
using Jellyfin.Plugin.OpenSearch.Models;
using Jellyfin.Plugin.OpenSearch.Search;
using Jellyfin.Plugin.OpenSearch.Services;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.OpenSearch.Api;

/// <summary>
/// Admin REST API endpoints for managing OpenSearch integration, runtime credentials, reindexing, and search testing.
/// </summary>
[ApiController]
[Route("OpenSearch")]
[Authorize(Policy = "RequiresElevation")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class OpenSearchController : ControllerBase
{
    private readonly IOpenSearchClient _client;
    private readonly IOpenSearchIndexService _indexService;
    private readonly ICredentialProvider _credentialProvider;
    private readonly OpenSearchSearchProvider _searchProvider;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<OpenSearchController> _logger;

    public OpenSearchController(
        IOpenSearchClient client,
        IOpenSearchIndexService indexService,
        ICredentialProvider credentialProvider,
        OpenSearchSearchProvider searchProvider,
        ILibraryManager libraryManager,
        ILogger<OpenSearchController> logger)
    {
        _client = client;
        _indexService = indexService;
        _credentialProvider = credentialProvider;
        _searchProvider = searchProvider;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    /// <summary>
    /// Returns current OpenSearch connection status, index statistics, and circuit breaker state. Never returns secrets.
    /// </summary>
    [HttpGet("Status")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<OpenSearchStatusDto>> GetStatusAsync(CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var creds = _credentialProvider.Resolve(config);
        var cluster = await _client.GetClusterInfoAsync(config, cancellationToken).ConfigureAwait(false);

        OpenSearchIndexStats? stats = null;
        if (cluster.Connected)
        {
            try
            {
                stats = await _client.GetIndexStatsAsync(config, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to retrieve OpenSearch index stats.");
            }
        }

        var dto = new OpenSearchStatusDto
        {
            Enabled = config.Enabled,
            OpenSearchUrl = config.OpenSearchUrl,
            IndexName = OpenSearchHttpClient.SanitizeIndexName(config.IndexName),
            AuthMode = config.AuthMode,
            HasActiveCredentials = config.AuthMode == OpenSearchAuthMode.None || !string.Equals(creds.Source, "Missing", StringComparison.Ordinal),
            CredentialSource = creds.Source,
            Connected = cluster.Connected,
            ClusterName = cluster.ClusterName,
            OpenSearchVersion = cluster.Version,
            HasKuromojiPlugin = cluster.HasKuromojiPlugin,
            IndexExists = stats?.Exists ?? false,
            BackingIndexName = stats?.BackingIndexName,
            IndexedDocumentCount = stats?.DocumentCount ?? 0,
            StoreSizeBytes = stats?.StoreSizeBytes ?? 0,
            IsReindexing = _indexService.IsReindexing,
            ReindexProgress = _indexService.ReindexProgress,
            LastReindexUtc = _indexService.LastReindexUtc,
            CircuitBreakerOpen = _searchProvider.IsCircuitOpen,
            CircuitBreakerResetUtc = _searchProvider.CircuitResetUtc,
            ErrorMessage = cluster.ErrorMessage ?? _searchProvider.LastError
        };

        return Ok(dto);
    }

    /// <summary>
    /// Tests connectivity against OpenSearch using either current settings or ephemeral credentials from the request (never saved).
    /// </summary>
    [HttpPost("TestConnection")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<OpenSearchClusterInfo>> TestConnectionAsync(
        [FromBody] TestConnectionRequest? request,
        CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var info = await _client.GetClusterInfoAsync(
            config,
            cancellationToken,
            overrideUrl: request?.OpenSearchUrl,
            overrideAuthMode: request?.AuthMode,
            overrideIgnoreCert: request?.IgnoreCertificateErrors,
            overrideUsername: request?.Username,
            overridePassword: request?.Password,
            overrideToken: request?.Token).ConfigureAwait(false);

        if (info.Connected)
        {
            _searchProvider.ResetCircuitBreaker();
        }

        return Ok(info);
    }

    /// <summary>
    /// Sets in-memory OpenSearch credentials for the current server session only. Never persisted to disk.
    /// </summary>
    [HttpPost("RuntimeCredentials")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public IActionResult SetRuntimeCredentials([FromBody] RuntimeCredentialsRequest request)
    {
        _credentialProvider.SetRuntimeCredentials(request.Username, request.Password, request.Token);
        _searchProvider.ResetCircuitBreaker();
        _logger.LogInformation("Updated in-memory OpenSearch runtime credentials (not persisted to disk).");
        return NoContent();
    }

    /// <summary>
    /// Clears in-memory OpenSearch credentials.
    /// </summary>
    [HttpDelete("RuntimeCredentials")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public IActionResult ClearRuntimeCredentials()
    {
        _credentialProvider.ClearRuntimeCredentials();
        _logger.LogInformation("Cleared in-memory OpenSearch runtime credentials.");
        return NoContent();
    }

    /// <summary>
    /// Triggers a full library reindex into OpenSearch.
    /// </summary>
    [HttpPost("Reindex")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public IActionResult TriggerReindex()
    {
        if (_indexService.IsReindexing)
        {
            return Conflict(new { message = "A reindex operation is already running." });
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _indexService.ReindexAllAsync(null, CancellationToken.None).ConfigureAwait(false);
                _searchProvider.ResetCircuitBreaker();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Background OpenSearch reindex failed.");
            }
        });

        return Accepted(new { message = "OpenSearch reindex started." });
    }

    /// <summary>
    /// Runs a live preview query directly against OpenSearch and resolves Jellyfin item metadata for diagnostics.
    /// </summary>
    [HttpGet("SearchPreview")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<SearchPreviewResponseDto>> SearchPreviewAsync(
        [FromQuery] string q,
        [FromQuery] int limit = 20,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(q))
        {
            return BadRequest(new { message = "Query parameter 'q' is required." });
        }

        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var sw = Stopwatch.StartNew();

        var searchQuery = new SearchProviderQuery
        {
            SearchTerm = q.Trim(),
            Limit = Math.Clamp(limit, 1, 100)
        };

        var result = await _client.SearchAsync(config, searchQuery, cancellationToken).ConfigureAwait(false);
        var hits = new List<SearchPreviewHitDto>(result.Hits.Count);

        foreach (var hit in result.Hits)
        {
            var item = _libraryManager.GetItemById(hit.ItemId);
            hits.Add(new SearchPreviewHitDto
            {
                ItemId = hit.ItemId,
                Name = item?.Name ?? "(Not found in Jellyfin DB)",
                ItemType = item?.GetBaseItemKind().ToString() ?? "Unknown",
                ProductionYear = item?.ProductionYear,
                Score = hit.Score
            });
        }

        sw.Stop();
        return Ok(new SearchPreviewResponseDto
        {
            Query = q.Trim(),
            OpenSearchTookMs = result.TookMs,
            TotalElapsedMs = sw.ElapsedMilliseconds,
            TotalHits = result.TotalHits,
            Hits = hits
        });
    }
}
