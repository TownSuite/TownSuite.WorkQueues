using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using Testcontainers.Redis;
using TownSuite.WorkQueues.Postgres;
using TownSuite.WorkQueues.Redis;
using TownSuite.WorkQueues.Sqlite;
using TownSuite.WorkQueues.SqlServer;

namespace TownSuite.WorkQueues.Testing;

/// <summary>
/// <see cref="IMessageBusAdmin"/>: the calls a dashboard makes by channel name, without the
/// message type. The same scenario runs on every transport.
/// </summary>
[TestFixture]
public class MessageBusAdminTests
{
    private static readonly string Channel = typeof(AdminProbe).FullName!;

    // The bus must dead-letter on the first failure (MaxRetries = 1).
    private static async Task AssertAdminByChannel(MessageBusBase bus)
    {
        IMessageBusAdmin admin = bus;
        var consumer = new AdminProbeConsumer { Failing = true };
        bus.Subscribe(consumer);

        var idA = await bus.Publish(new AdminProbe { Name = "first" }, PublishOptions.None);
        var idB = await bus.Publish(new AdminProbe { Name = "second" }, PublishOptions.None);
        await WaitFor(async () => (await admin.GetQueueStatistics(Channel)).DeadLetteredCount == 2);

        Assert.That(await admin.GetChannels(), Does.Contain(Channel));

        var dead = await admin.GetDeadLettered(Channel);
        Assert.That(dead.Select(d => d.MessageId), Is.EquivalentTo(new[] { idA, idB }));
        Assert.That(dead, Has.All.Property(nameof(DeadLetteredMessage.Channel)).EqualTo(Channel));
        Assert.That(dead, Has.All.Property(nameof(DeadLetteredMessage.ExceptionType)).EqualTo(typeof(InvalidOperationException).FullName));
        Assert.That(dead, Has.All.Property(nameof(DeadLetteredMessage.AttemptCount)).EqualTo(1));
        Assert.That(await admin.GetDeadLettered(Channel, skip: 1, take: 5), Has.Count.EqualTo(1), "Paging skips the newest.");

        var found = await admin.FindDeadLettered(Channel, idA);
        Assert.That(found, Is.Not.Null);
        Assert.That(found!.Payload, Does.Contain("first"));
        Assert.That(await admin.FindDeadLettered(Channel, Guid.NewGuid()), Is.Null);
        Assert.That(await admin.FindDeadLettered("no.such.Channel", idA), Is.Null);

        // Discard removes the message for good, with its pending fault.
        Assert.That(await admin.DiscardDeadLettered(Channel, idB), Is.True);
        Assert.That(await admin.DiscardDeadLettered(Channel, idB), Is.False, "It is already gone.");
        var afterDiscard = await admin.GetQueueStatistics(Channel);
        Assert.That(afterDiscard.DeadLetteredCount, Is.EqualTo(1));
        Assert.That(afterDiscard.PendingFaultCount, Is.LessThanOrEqualTo(1));

        // Replay one: it is delivered again and, now that the consumer works, processed.
        consumer.Failing = false;
        Assert.That(await admin.ReplayDeadLettered(Channel, idB), Is.False, "A discarded message cannot be replayed.");
        Assert.That(await admin.ReplayDeadLettered(Channel, idA), Is.True);
        await WaitFor(() => Task.FromResult(consumer.Processed.Contains("first")));
        Assert.That(consumer.Processed, Is.EqualTo(new[] { "first" }));
        Assert.That((await admin.GetQueueStatistics(Channel)).DeadLetteredCount, Is.Zero);

        // Discard expired: only the expired dead-letter goes.
        consumer.Failing = true;
        var expiredId = await bus.Publish(new AdminProbe { Name = "expired" },
            new PublishOptions { ExpiresAt = DateTimeOffset.UtcNow.AddMilliseconds(-1) });
        var failedId = await bus.Publish(new AdminProbe { Name = "failed" }, PublishOptions.None);
        await WaitFor(async () => (await admin.GetQueueStatistics(Channel)).DeadLetteredCount == 2);

        Assert.That(await admin.DiscardExpiredDeadLettered(Channel), Is.EqualTo(new[] { expiredId }));
        Assert.That((await admin.GetDeadLettered(Channel)).Select(d => d.MessageId), Is.EqualTo(new[] { failedId }));

        // Replay all, and the typed calls see the same store.
        consumer.Failing = false;
        Assert.That(await admin.ReplayDeadLettered(Channel), Is.EqualTo(1));
        await WaitFor(() => Task.FromResult(consumer.Processed.Contains("failed")));
        Assert.That(consumer.Processed, Does.Contain("failed"));
        Assert.That(await bus.GetDeadLettered<AdminProbe>(), Is.Empty);
        Assert.That((await bus.GetQueueStatistics<AdminProbe>()).DeadLetteredCount, Is.Zero);
    }

    [Test]
    public async Task Sqlite_AdminByChannel()
    {
        var path = Path.Combine(Path.GetTempPath(), $"wq-admin-{Guid.NewGuid()}.db");
        var options = new SqliteTransportOptions
        {
            ConnectionString = $"Data Source={path}", ContinuousPolling = true, MaxBatchSize = 10,
            MaxWaitTime = TimeSpan.FromMilliseconds(100), MaxRetries = 1
        };
        try
        {
            var sp = new ServiceCollection().AddSingleton(options).AddLogging().BuildServiceProvider();
            await new SqliteMigrationHostedService(sp, sp.GetRequiredService<ILogger<SqliteMigrationHostedService>>())
                .StartAsync(CancellationToken.None);

            await using var bus = new SqliteMessageBus(options, Moq.Mock.Of<ILogger<SqliteMessageBus>>());
            await AssertAdminByChannel(bus);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var f in new[] { path, path + "-wal", path + "-shm" })
                if (File.Exists(f)) File.Delete(f);
        }
    }

    [Test]
    public async Task SqlServer_AdminByChannel()
    {
        await using var wrapper = await TestContainerWrapper.CreateContainerAsync("mssql");
        await wrapper.StartAsync();

        await using var bus = new SqlServerMessageBus(new SqlServerTransportOptions
        {
            ConnectionString = wrapper.Container.GetConnectionString(), Schema = "dbo", ContinuousPolling = true,
            MaxBatchSize = 10, MaxWaitTime = TimeSpan.FromMilliseconds(100), MaxRetries = 1
        }, Moq.Mock.Of<ILogger<SqlServerMessageBus>>());
        await AssertAdminByChannel(bus);
    }

    [Test]
    public async Task Postgres_AdminByChannel()
    {
        await using var wrapper = await TestContainerWrapper.CreateContainerAsync("postgres");
        await wrapper.StartAsync();

        await using var bus = new PostgresMessageBus(new SqlTransportOptions
        {
            ConnectionString = wrapper.Container.GetConnectionString(), Schema = "public", ContinuousPolling = true,
            MaxBatchSize = 10, MaxWaitTime = TimeSpan.FromMilliseconds(100), MaxRetries = 1
        }, Moq.Mock.Of<ILogger<PostgresMessageBus>>());
        await AssertAdminByChannel(bus);
    }

    [Test]
    public async Task Redis_AdminByChannel()
    {
        await using var container = new RedisBuilder(TestImages.Redis).Build();
        await container.StartAsync();
        using var mux = ConnectionMultiplexer.Connect(container.GetConnectionString());

        await using var bus = new RedisMessageBus(mux, new RedisOptions
        {
            KeyPrefix = "admin", ConsumerGroup = "g", ConsumerName = "c", MaxBatchSize = 10,
            MaxWaitTime = TimeSpan.FromMilliseconds(100), MaxRetries = 1
        }, Moq.Mock.Of<ILogger<RedisMessageBus>>());
        await AssertAdminByChannel(bus);
    }

    private static async Task WaitFor(Func<Task<bool>> predicate, int timeoutMs = 15000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!await predicate() && DateTime.UtcNow < deadline)
            await Task.Delay(50);
    }
}

public class AdminProbe
{
    public string Name { get; set; } = string.Empty;
}

internal class AdminProbeConsumer : IConsumer<AdminProbe>
{
    private readonly List<string> _processed = new();

    public volatile bool Failing;

    public string[] Processed
    {
        get { lock (_processed) return _processed.ToArray(); }
    }

    public Task Consume(ConsumeContext<AdminProbe> context)
    {
        if (Failing) throw new InvalidOperationException("probe is failing");
        lock (_processed) _processed.Add(context.Message.Name);
        return Task.CompletedTask;
    }
}
