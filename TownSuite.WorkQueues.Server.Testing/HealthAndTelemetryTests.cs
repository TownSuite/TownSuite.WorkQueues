using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using TownSuite.WorkQueues.Client;
using TownSuite.WorkQueues.OpenTelemetry;
using TownSuite.WorkQueues.Server.Stores;

namespace TownSuite.WorkQueues.Server.Testing;

/// <summary>The probe endpoints and the OpenTelemetry wiring, over the in-memory backend.</summary>
[TestFixture]
public class HealthAndTelemetryTests
{
    private static WebApplicationFactory<Program> Server(Action<IWebHostBuilder>? configure = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseSetting("WorkQueuesServer:Backend", "memory");
            host.UseSetting("WorkQueuesServer:Jwt:Issuer", "https://auth.test");
            host.UseSetting("WorkQueuesServer:Jwt:Audience", "workqueues");
            host.UseSetting("WorkQueuesServer:Jwt:SigningKey", "test-signing-key-that-is-at-least-32-bytes-long");
            configure?.Invoke(host);
        });

    private static HttpClient PlainHttp(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://localhost/") });

    [TestCase("healthz")]
    [TestCase("healthz/live")]
    [TestCase("healthz/ready")]
    public async Task Probes_AreHealthy_OverPlainHttp_WithoutAToken(string path)
    {
        using var factory = Server();
        using var http = PlainHttp(factory);
        Assert.That((await http.GetAsync(path)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task StoreOutage_FailsReadiness_ButNotLiveness()
    {
        using var factory = Server(host => host.ConfigureTestServices(services =>
        {
            services.RemoveAll<ITopicStore>();
            services.AddSingleton<ITopicStore, UnreachableStore>();
        }));
        using var http = PlainHttp(factory);

        Assert.Multiple(async () =>
        {
            Assert.That((await http.GetAsync("healthz/ready")).StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That((await http.GetAsync("healthz")).StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That((await http.GetAsync("healthz/live")).StatusCode, Is.EqualTo(HttpStatusCode.OK),
                "Restarting the pod does not bring the store back.");
        });
    }

    [Test]
    public void Telemetry_IsOff_UntilAnOtlpEndpointIsConfigured()
    {
        using var factory = Server();
        Assert.Multiple(() =>
        {
            Assert.That(factory.Services.GetService<TracerProvider>(), Is.Null);
            Assert.That(factory.Services.GetService<MeterProvider>(), Is.Null);
        });
    }

    [Test]
    public void Telemetry_IsOn_WhenAnOtlpEndpointIsConfigured()
    {
        // Nothing listens here; the exporter only connects when it has something to send.
        using var factory = Server(host => host.UseSetting("OTEL_EXPORTER_OTLP_ENDPOINT", "http://127.0.0.1:1"));
        Assert.Multiple(() =>
        {
            Assert.That(factory.Services.GetService<TracerProvider>(), Is.Not.Null);
            Assert.That(factory.Services.GetService<MeterProvider>(), Is.Not.Null);
        });
    }

    [Test]
    public void Instrumentation_ListensToTheBusAndClientSources()
    {
        Assert.That(WorkQueuesInstrumentationExtensions.ClientActivitySourceName, Is.EqualTo(WorkQueuesClient.ActivitySourceName));

        using var bus = new ActivitySource(WorkQueueTracing.ActivitySourceName);
        using var client = new ActivitySource(WorkQueuesClient.ActivitySourceName);
        using var other = new ActivitySource("TownSuite.WorkQueues.Testing.NotSubscribed");
        Assert.That(bus.HasListeners(), Is.False, "No listener before the provider is built.");

        using var provider = global::OpenTelemetry.Sdk.CreateTracerProviderBuilder().AddWorkQueuesInstrumentation().Build();
        Assert.Multiple(() =>
        {
            Assert.That(bus.HasListeners(), Is.True);
            Assert.That(client.HasListeners(), Is.True);
            Assert.That(other.HasListeners(), Is.False);
        });
    }

    [Test]
    public void Instrumentation_CollectsTheBusMeter()
    {
        var names = new List<string>();
        using var provider = global::OpenTelemetry.Sdk.CreateMeterProviderBuilder()
            .AddWorkQueuesInstrumentation()
            .AddReader(new BaseExportingMetricReader(new NameCollector(names)))
            .Build();

        WorkQueueMetrics.RecordPublished("sqlite", "telemetry-test");
        provider.ForceFlush();

        Assert.That(names, Does.Contain("townsuite.workqueues.messages.published"));
    }

    private sealed class NameCollector(List<string> names) : global::OpenTelemetry.BaseExporter<Metric>
    {
        public override global::OpenTelemetry.ExportResult Export(in global::OpenTelemetry.Batch<Metric> batch)
        {
            foreach (var metric in batch) names.Add(metric.Name);
            return global::OpenTelemetry.ExportResult.Success;
        }
    }

    /// <summary>A store that never answers its ping.</summary>
    private sealed class UnreachableStore : ITopicStore
    {
        public Task<bool> PingAsync(CancellationToken cancellationToken) => throw new TimeoutException("store unreachable");
        public Task MigrateAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task CleanupAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<DateTimeOffset> UpsertSubscriptionAsync(string topic, string subscriberId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> TouchSubscriptionAsync(string topic, string subscriberId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> RemoveSubscriptionAsync(string topic, string subscriberId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<int> PublishAsync(string topic, TopicMessage message, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<TopicDelivery>> ClaimAsync(string topic, string subscriberId, int maxMessages, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ReceiptOutcome> AckAsync(string topic, string subscriberId, string receipt, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ReceiptOutcome> NackAsync(string topic, string subscriberId, string receipt, string? error, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SubscriptionStats?> GetStatsAsync(string topic, string subscriberId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
