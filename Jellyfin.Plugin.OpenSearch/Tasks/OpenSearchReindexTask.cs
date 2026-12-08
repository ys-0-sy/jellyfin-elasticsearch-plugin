using Jellyfin.Plugin.OpenSearch.Services;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.OpenSearch.Tasks;

/// <summary>
/// Scheduled task that performs a full library reindex into OpenSearch.
/// </summary>
public sealed class OpenSearchReindexTask : IScheduledTask
{
    private readonly IOpenSearchIndexService _indexService;

    public OpenSearchReindexTask(IOpenSearchIndexService indexService)
    {
        _indexService = indexService;
    }

    public string Name => "Reindex OpenSearch Library";

    public string Key => "OpenSearchReindexLibrary";

    public string Description =>
        "Indexes all Jellyfin library items into OpenSearch (supports zero-downtime alias swap).";

    public string Category => "OpenSearch";

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        await _indexService.ReindexAllAsync(progress, cancellationToken).ConfigureAwait(false);
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return
        [
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfoType.DailyTrigger,
                TimeOfDayTicks = TimeSpan.FromHours(4).Ticks
            }
        ];
    }
}
