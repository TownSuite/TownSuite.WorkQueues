using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using TownSuite.WorkQueues.Redis;
using TownSuite.WorkQueues.SqlServer;

namespace TownSuite.WorkQueues.Testing;

/// <summary>
/// The shared defaults (<see cref="TownSuiteDefaults"/>). Every value in the conventions table is
/// asserted here, so changing a default is a deliberate change to this test too.
/// </summary>
[TestFixture]
public class ConventionsTests
{
    [Test]
    public void PostingProfile_SetsEveryDefault()
    {
        var options = new SqlServerTransportOptions().UseTownSuiteDefaults(QueueProfile.Posting);

        Assert.Multiple(() =>
        {
            Assert.That(options.MaxRetries, Is.EqualTo(6));
            Assert.That(options.RetryDelay, Is.EqualTo(TimeSpan.FromSeconds(30)));
            Assert.That(options.RetryBackoffMultiplier, Is.EqualTo(2.0));
            Assert.That(options.MaxRetryDelay, Is.EqualTo(TimeSpan.FromMinutes(10)));
            Assert.That(options.ClaimLease, Is.EqualTo(TimeSpan.FromMinutes(2)));
            Assert.That(options.MaxBatchSize, Is.EqualTo(10));
            Assert.That(options.MaxConcurrency, Is.EqualTo(1));
            Assert.That(options.MaxMessageSize, Is.EqualTo(16 * 1024 * 1024));
            Assert.That(options.DrainTimeout, Is.EqualTo(TimeSpan.FromSeconds(25)));
            Assert.That(options.IsRetryable, Is.Not.Null);
            // About 15 minutes from the first failure to the dead letter.
            Assert.That(TimeToDeadLetter(options), Is.EqualTo(TimeSpan.FromMinutes(15.5)));
        });
    }

    [Test]
    public void CrossSystemProfile_SetsEveryDefault()
    {
        var options = new RedisOptions().UseTownSuiteDefaults(QueueProfile.CrossSystem);

        Assert.Multiple(() =>
        {
            Assert.That(options.MaxRetries, Is.EqualTo(10));
            Assert.That(options.RetryDelay, Is.EqualTo(TimeSpan.FromSeconds(30)));
            Assert.That(options.RetryBackoffMultiplier, Is.EqualTo(2.0));
            Assert.That(options.MaxRetryDelay, Is.EqualTo(TimeSpan.FromMinutes(30)));
            Assert.That(options.ClaimLease, Is.EqualTo(TimeSpan.FromMinutes(5)));
            Assert.That(options.MaxBatchSize, Is.EqualTo(10));
            Assert.That(options.MaxConcurrency, Is.EqualTo(4));
            Assert.That(options.MaxMessageSize, Is.EqualTo(16 * 1024 * 1024));
            Assert.That(options.DrainTimeout, Is.EqualTo(TimeSpan.FromSeconds(25)));
            Assert.That(options.IsRetryable, Is.Not.Null);
            // About two hours from the first failure to the dead letter.
            Assert.That(TimeToDeadLetter(options), Is.EqualTo(TimeSpan.FromMinutes(121.5)));
        });
    }

    [Test]
    public void Profile_LeavesOtherOptionsAlone()
    {
        var options = new SqlServerTransportOptions { ConnectionString = "cs", Schema = "queue", MaxWaitTime = TimeSpan.FromSeconds(9) };

        var returned = options.UseTownSuiteDefaults(QueueProfile.Posting);

        Assert.That(returned, Is.SameAs(options), "The transport's own options type comes back, for chaining.");
        Assert.That(options.ConnectionString, Is.EqualTo("cs"));
        Assert.That(options.Schema, Is.EqualTo("queue"));
        Assert.That(options.MaxWaitTime, Is.EqualTo(TimeSpan.FromSeconds(9)));
        Assert.That(options.MessagesPerSecond, Is.Zero);
    }

    [Test]
    public void RetentionDefaults()
    {
        Assert.That(TownSuiteDefaults.ProcessedRetention, Is.EqualTo(TimeSpan.FromDays(30)));
        Assert.That(TownSuiteDefaults.IdempotencyRetention, Is.EqualTo(TimeSpan.FromDays(90)));
        Assert.That(new WorkQueuePurgeOptions().ProcessedRetention, Is.EqualTo(TimeSpan.FromDays(30)));
        Assert.That(new WorkQueuePurgeOptions().Interval, Is.EqualTo(TimeSpan.FromDays(1)));
    }

    private static readonly object[] NonRetryableByDefault =
    {
        new ValidationException("invalid"),
        new ArgumentException("bad argument"),
        new ArgumentNullException("name"),
        new FormatException("bad format"),
        new JsonException("bad json"),
        new NotSupportedException("no"),
        new HttpRequestException("bad request", null, HttpStatusCode.BadRequest),
        new HttpRequestException("not found", null, HttpStatusCode.NotFound),
        new HttpRequestException("conflict", null, HttpStatusCode.Conflict)
    };

    private static readonly object[] RetryableByDefault =
    {
        new TimeoutException("slow"),
        new InvalidOperationException("unknown"),
        new IOException("connection reset"),
        new OperationCanceledException(),
        new HttpRequestException("no status"),
        new HttpRequestException("timeout", null, HttpStatusCode.RequestTimeout),
        new HttpRequestException("throttled", null, HttpStatusCode.TooManyRequests),
        new HttpRequestException("server error", null, HttpStatusCode.InternalServerError),
        new HttpRequestException("unavailable", null, HttpStatusCode.ServiceUnavailable)
    };

    [TestCaseSource(nameof(NonRetryableByDefault))]
    public void DefaultRule_DoesNotRetry(Exception exception)
    {
        var options = new BatchOptions().UseTownSuiteDefaults(QueueProfile.Posting);
        Assert.That(options.ShouldRetry(exception), Is.False);
    }

    [TestCaseSource(nameof(RetryableByDefault))]
    public void DefaultRule_Retries(Exception exception)
    {
        var options = new BatchOptions().UseTownSuiteDefaults(QueueProfile.CrossSystem);
        Assert.That(options.ShouldRetry(exception), Is.True);
    }

    [Test]
    public void NonRetryable_AddsToTheDefaultRule()
    {
        var options = new BatchOptions();
        options.UseTownSuiteDefaults(QueueProfile.Posting)
               .NonRetryable<PostingProbeException>(e => e.Final)
               .NonRetryable<UnauthorizedAccessException>();

        Assert.That(options.ShouldRetry(new PostingProbeException(final: true)), Is.False);
        Assert.That(options.ShouldRetry(new PostingProbeException(final: false)), Is.True,
            "The predicate decides: a claim still in progress is retried.");
        Assert.That(options.ShouldRetry(new UnauthorizedAccessException()), Is.False);
        Assert.That(options.ShouldRetry(new ArgumentException()), Is.False, "The default rule still applies.");
        Assert.That(options.ShouldRetry(new TimeoutException()), Is.True);
    }

    [Test]
    public void NonRetryable_WithoutTheProfile_RetriesEverythingElse()
    {
        var options = new BatchOptions();
        options.NonRetryable<PostingProbeException>();

        Assert.That(options.ShouldRetry(new PostingProbeException(final: false)), Is.False);
        Assert.That(options.ShouldRetry(new ArgumentException()), Is.True);
    }

    [Test]
    public async Task Purge_PurgesEveryBus_AndKeepsGoingWhenOneFails()
    {
        var good = new Moq.Mock<IMessageBus>();
        DateTimeOffset? cutOff = null;
        good.Setup(b => b.PurgeProcessed(Moq.It.IsAny<DateTimeOffset>(), Moq.It.IsAny<CancellationToken>()))
            .Callback<DateTimeOffset, CancellationToken>((before, _) => cutOff = before)
            .ReturnsAsync(7);
        var broken = new Moq.Mock<IMessageBus>();
        broken.Setup(b => b.PurgeProcessed(Moq.It.IsAny<DateTimeOffset>(), Moq.It.IsAny<CancellationToken>()))
              .ThrowsAsync(new InvalidOperationException("database offline"));

        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(broken.Object).AddSingleton(good.Object);
        services.AddWorkQueuePurge(TimeSpan.FromDays(3));
        await using var sp = services.BuildServiceProvider();

        var purge = sp.GetServices<IHostedService>().OfType<WorkQueuePurgeHostedService>().Single();
        var deleted = await purge.PurgeOnceAsync();

        Assert.That(deleted, Is.EqualTo(7));
        Assert.That(cutOff, Is.EqualTo(DateTimeOffset.UtcNow.AddDays(-3)).Within(TimeSpan.FromMinutes(1)));
        good.Verify(b => b.PurgeDeadLettered<OrderSubmitted>(Moq.It.IsAny<DateTimeOffset>(), Moq.It.IsAny<CancellationToken>()),
            Moq.Times.Never, "Dead letters are never purged on a schedule.");
    }

    [Test]
    public async Task Purge_UsesTheBusesTheHostSupplies()
    {
        var tenantA = new Moq.Mock<IMessageBus>();
        var tenantB = new Moq.Mock<IMessageBus>();
        foreach (var bus in new[] { tenantA, tenantB })
            bus.Setup(b => b.PurgeProcessed(Moq.It.IsAny<DateTimeOffset>(), Moq.It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var purge = new WorkQueuePurgeHostedService(
            new ServiceCollection().BuildServiceProvider(),
            new WorkQueuePurgeOptions { Buses = _ => new[] { tenantA.Object, tenantB.Object } },
            NullLogger<WorkQueuePurgeHostedService>.Instance);

        Assert.That(await purge.PurgeOnceAsync(), Is.EqualTo(2));
    }

    [Test]
    public void Purge_RejectsARetentionOfZero() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddWorkQueuePurge(TimeSpan.Zero));

    // The retry delays between the first failure and the attempt that dead-letters the message.
    private static TimeSpan TimeToDeadLetter(BatchOptions options) =>
        TimeSpan.FromTicks(Enumerable.Range(1, options.MaxRetries - 1).Sum(attempt => options.GetRetryDelay(attempt).Ticks));

    private sealed class PostingProbeException(bool final) : Exception("posting failed")
    {
        public bool Final { get; } = final;
    }
}
