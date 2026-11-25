using Microsoft.Extensions.Options;
using MusicHoarder.Api.Enrichment;
using MusicHoarder.Api.Options;

namespace MusicHoarder.Api.Catalog.Ingestion;

/// <summary>Drains images discovered through browsing and ingestion, independently of backfill runs.</summary>
public sealed class CatalogImageWorker(
    IServiceScopeFactory scopes,
    IOptionsMonitor<DiscogsOptions> options,
    ILogger<CatalogImageWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delay = TimeSpan.FromSeconds(30);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(delay, stoppingToken);
                delay = TimeSpan.FromMinutes(1);
                if (!options.CurrentValue.Enabled || !options.CurrentValue.DownloadImages)
                    continue;
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<ICatalogImageDownloader>()
                    .DownloadPendingAsync(20, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (ProviderRateLimitedException ex)
            {
                delay = ex.RetryAfter > TimeSpan.FromMinutes(1) ? ex.RetryAfter : TimeSpan.FromMinutes(1);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Catalog image download pass failed");
            }
        }
    }
}
