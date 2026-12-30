using Microsoft.Extensions.Options;
using RemotePrintServer.Models;

namespace RemotePrintServer.Services;

public sealed class TempCleanupService(
    TempFileStore store,
    PrintJobService jobs,
    IOptions<StorageOptions> options,
    ILogger<TempCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var maxAge = TimeSpan.FromMinutes(Math.Max(5, options.Value.MaxFileAgeMinutes));
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        try
        {
            do
            {
                try
                {
                    var removed = store.Cleanup(maxAge);
                    if (removed > 0) logger.LogInformation("Limpeza: {Count} arquivo(s) temporário(s) removido(s)", removed);
                    jobs.Prune(TimeSpan.FromHours(1));
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Falha na limpeza de temporários");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // Encerramento normal.
        }
    }
}
