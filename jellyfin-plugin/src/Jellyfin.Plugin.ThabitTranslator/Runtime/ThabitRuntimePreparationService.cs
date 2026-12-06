using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ThabitTranslator.Runtime;

/// <summary>
/// Warms the embedded Python runtime when Jellyfin starts the plugin.
/// </summary>
public sealed class ThabitRuntimePreparationService : IHostedService
{
    private readonly ThabitRunner _runner;
    private readonly ILogger<ThabitRuntimePreparationService> _logger;
    private Task? _preparation;

    public ThabitRuntimePreparationService(
        ThabitRunner runner,
        ILogger<ThabitRuntimePreparationService> logger)
    {
        _runner = runner;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Do not hold up Jellyfin startup while Python, pip and the dependencies
        // (about 1.6 GB on first install) are downloaded and installed.
        _preparation = PrepareAsync();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_preparation is null)
        {
            return;
        }

        try
        {
            await _preparation.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Jellyfin is shutting down; do not turn an interrupted preparation
            // into a shutdown failure.
        }
    }

    private async Task PrepareAsync()
    {
        try
        {
            var reason = await _runner.PrepareRuntimeAsync(null, CancellationToken.None)
                .ConfigureAwait(false);
            if (reason is null)
            {
                _logger.LogInformation("Python runtime prepared automatically.");
            }
            else
            {
                _logger.LogWarning("Automatic Python runtime preparation failed: {Reason}", reason);
            }
        }
        catch (Exception ex)
        {
            // A failed warm-up must not prevent Jellyfin or the plugin from loading.
            _logger.LogError(ex, "Automatic Python runtime preparation failed.");
        }
    }
}
