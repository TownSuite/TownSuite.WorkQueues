using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TownSuite.WorkQueues;

/// <summary>Settings for the scheduled purge registered by <c>AddWorkQueuePurge</c>.</summary>
public sealed class WorkQueuePurgeOptions
{
    /// <summary>
    /// Processed messages older than this are deleted. Defaults to
    /// <see cref="TownSuiteDefaults.ProcessedRetention"/> (30 days).
    /// </summary>
    public TimeSpan ProcessedRetention { get; set; } = TownSuiteDefaults.ProcessedRetention;

    /// <summary>How often the purge runs. Defaults to once a day.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromDays(1);

    /// <summary>
    /// How long after start-up the first purge runs. Defaults to five minutes, so a restart does
    /// not add purge load while the host is still starting.
    /// </summary>
    public TimeSpan InitialDelay { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The buses to purge, read on every run so buses added later (a new tenant) are included.
    /// Defaults to every <see cref="IMessageBus"/> registered in the container. A host with one
    /// bus per tenant database returns them all here.
    /// </summary>
    public Func<IServiceProvider, IEnumerable<IMessageBus>> Buses { get; set; } =
        sp => sp.GetServices<IMessageBus>();
}

/// <summary>Registration for the scheduled purge of processed messages.</summary>
public static class WorkQueuePurgeExtensions
{
    /// <summary>
    /// Registers a hosted service that deletes processed messages older than
    /// <paramref name="processedRetention"/> (30 days by default) from every registered bus, once a day.
    /// Dead-lettered messages are never purged: they stay until someone replays or discards them.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="processedRetention">How long processed messages are kept. <see langword="null"/> keeps the default.</param>
    /// <param name="configure">Further settings: the interval, the first-run delay and which buses to purge.</param>
    public static IServiceCollection AddWorkQueuePurge(this IServiceCollection services,
        TimeSpan? processedRetention = null, Action<WorkQueuePurgeOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new WorkQueuePurgeOptions();
        if (processedRetention is { } retention) options.ProcessedRetention = retention;
        configure?.Invoke(options);

        if (options.ProcessedRetention <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(processedRetention), "The retention must be greater than zero.");
        if (options.Interval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(configure), "The purge interval must be greater than zero.");

        services.AddSingleton<IHostedService>(sp => new WorkQueuePurgeHostedService(
            sp, options, sp.GetRequiredService<ILogger<WorkQueuePurgeHostedService>>()));
        return services;
    }
}

/// <summary>
/// Deletes processed messages older than the retention from each bus, on a schedule.
/// Register it with <see cref="WorkQueuePurgeExtensions.AddWorkQueuePurge"/>.
/// </summary>
public sealed class WorkQueuePurgeHostedService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly WorkQueuePurgeOptions _options;
    private readonly ILogger _logger;

    /// <param name="services">Used to resolve the buses on every run.</param>
    /// <param name="options">The retention and schedule.</param>
    /// <param name="logger">Receives one line per bus purged and any failure.</param>
    public WorkQueuePurgeHostedService(IServiceProvider services, WorkQueuePurgeOptions options,
        ILogger<WorkQueuePurgeHostedService> logger)
    {
        _services = services;
        _options  = options;
        _logger   = logger;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            if (_options.InitialDelay > TimeSpan.Zero)
                await Task.Delay(_options.InitialDelay, stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                await PurgeOnceAsync(stoppingToken);
                await Task.Delay(_options.Interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    /// <summary>
    /// Purges every bus once. A bus that fails is logged and does not stop the others.
    /// </summary>
    /// <returns>The number of messages deleted.</returns>
    public async Task<long> PurgeOnceAsync(CancellationToken cancellationToken = default)
    {
        var before = DateTimeOffset.UtcNow - _options.ProcessedRetention;
        long total = 0;

        foreach (var bus in _options.Buses(_services))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var deleted = await bus.PurgeProcessed(before, cancellationToken);
                total += deleted;
                if (deleted > 0)
                    _logger.LogInformation("Purged {Count} processed messages older than {Before:u} from {Bus}",
                        deleted, before, bus.GetType().Name);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Purging processed messages from {Bus} failed; it is tried again on the next run",
                    bus.GetType().Name);
            }
        }
        return total;
    }
}
