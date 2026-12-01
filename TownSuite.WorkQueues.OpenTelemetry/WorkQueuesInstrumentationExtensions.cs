using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace TownSuite.WorkQueues.OpenTelemetry;

/// <summary>Subscribes OpenTelemetry providers to the spans and metrics TownSuite.WorkQueues emits.</summary>
public static class WorkQueuesInstrumentationExtensions
{
    /// <summary>
    /// The activity source of <c>TownSuite.WorkQueues.Client</c>. Repeated here so that this package
    /// does not bring the HTTP client into applications that only host a message bus.
    /// </summary>
    public const string ClientActivitySourceName = "TownSuite.WorkQueues.Client";

    /// <summary>
    /// Adds the message bus publish and process spans (<see cref="WorkQueueTracing.ActivitySourceName"/>)
    /// and the HTTP client's consume spans (<see cref="ClientActivitySourceName"/>).
    /// </summary>
    /// <example>
    /// <code>
    /// builder.Services.AddOpenTelemetry()
    ///     .WithTracing(t => t.AddWorkQueuesInstrumentation().AddOtlpExporter())
    ///     .WithMetrics(m => m.AddWorkQueuesInstrumentation().AddOtlpExporter());
    /// </code>
    /// </example>
    public static TracerProviderBuilder AddWorkQueuesInstrumentation(this TracerProviderBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddSource(WorkQueueTracing.ActivitySourceName, ClientActivitySourceName);
    }

    /// <summary>
    /// Adds the message bus meter (<see cref="WorkQueueMetrics.MeterName"/>): the published, processed,
    /// retried, dead-lettered and expired counters, the consumer duration histogram, and the queue
    /// gauges of every queue tracked with <see cref="WorkQueueMetrics.TrackQueue{T}"/>.
    /// </summary>
    public static MeterProviderBuilder AddWorkQueuesInstrumentation(this MeterProviderBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddMeter(WorkQueueMetrics.MeterName);
    }
}
