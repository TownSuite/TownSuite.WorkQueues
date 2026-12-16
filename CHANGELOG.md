# Changelog

All notable changes to this project will be documented in this file.

---

## [26.2.0] — 2026-11-30

### New features

- **Graceful drain** (#11) — `IMessageBus.DrainAsync(timeout, cancellationToken)` stops claiming, lets
  in-flight messages finish without cancelling their token, and releases the rest of the claimed batch
  without counting an attempt. When the timeout passes, consumers' `CancellationToken` is cancelled and
  their messages are released. `DisposeAsync` now drains for `BatchOptions.DrainTimeout` (default 30 s)
  instead of cancelling consumers at once and waiting a fixed 10 s. All transports; on Redis a
  released entry is re-added so it is claimable at once.
- **Trace propagation** (#12) — spans on the `TownSuite.WorkQueues` `ActivitySource`
  (`WorkQueueTracing.ActivitySourceName`): a producer span per publish, whose W3C context is stored
  with the message, and a consumer span per delivery parented on it and current while consumers run.
  Kept through retries, scheduled delivery and replay. No new package dependency. All transports.
- **Priority** (#15) — `PublishOptions.Priority` (default `0`, lower first). PostgreSQL, SQL Server and
  SQLite; Redis throws `NotSupportedException` for a non-zero priority.
- **Batch publish** (#16) — `IMessageBus.PublishBatch<T>(messages, options?)` and
  `PublishBatch<T>(messages, connection, transaction, options?)`, all or none, in input order;
  `RedisMessageBus.PublishBatch<T>(messages, ITransaction, options?)`. All transports.
- **Message size limit** (#17) — `BatchOptions.MaxMessageSize` (default `null`, no limit). Publish
  throws `MessageTooLargeException`; an oversized stored message is dead-lettered unread, non-retryable.
- **Rate limiting** (#18) — `BatchOptions.MessagesPerSecond` (default `0`, no limit), a token bucket
  shared by the bus's polling loops. All transports.
- **HTTPS publish/subscribe server and client** (#19) — new `TownSuite.WorkQueues.Server` (Docker image
  `townsuite/workqueues-server`) and `TownSuite.WorkQueues.Client` (NuGet). Topics with a copy per
  subscription, long-poll receive, ack/nack, lease redelivery and dead-lettering, idle subscription
  expiry, JWT bearer auth with per-topic `publish:`/`subscribe:` claims, HTTPS only, size limit, and
  trace propagation across data centres. SQL Server, PostgreSQL and Redis backends, chosen with
  `WorkQueuesServer:Backend`. Works with Valkey as well as Redis.
- **Administration by channel name** — new `IMessageBusAdmin`, implemented by every built-in bus:
  `GetChannels`, `GetQueueStatistics(channel)`, `GetDeadLettered(channel, skip, take)`,
  `FindDeadLettered(channel, messageId)`, `ReplayDeadLettered(channel)` / `(channel, messageId)`, and two
  calls that had no typed form: `DiscardDeadLettered(channel, messageId)` deletes one dead-letter for good,
  and `DiscardExpiredDeadLettered(channel)` deletes those that expired. The non-generic
  `DeadLetteredMessage` carries the fields of `DeadLetteredMessage<T>` without the deserialised message.
  All transports.
- **Dashboard** — new `TownSuite.WorkQueues.Dashboard` package (NuGet). `AddWorkQueuesDashboard` and
  `MapWorkQueuesDashboard(pattern, policy)` mount a page and JSON API in an ASP.NET Core host: counts per
  tenant and channel, dead-lettered messages with their error, replay one or all, discard with a required
  reason, and discard expired. Payloads show field names only unless the viewer meets `PayloadPolicy`;
  `[PersonalData]` properties stay masked unless they also meet `PersonalDataPolicy`. Replays, discards and
  views of payload values go to the log and to every registered `IWorkQueuesDashboardAudit`.
- **Shared defaults** — `options.UseTownSuiteDefaults(QueueProfile.Posting | CrossSystem)` sets retries,
  backoff, lease, batch size, concurrency, message size and drain timeout, and a default `IsRetryable`
  (`TownSuiteDefaults.IsRetryableByDefault`). `NonRetryable<TException>()` and
  `NonRetryable<TException>(predicate)` add exception types to whatever `IsRetryable` is already set.
- **Message conventions** — `IQueuedMessage` (`IdempotencyKey`, `TenantCode`, `SubmittedBy`, `OperationId`)
  and `[PersonalData]` for properties that tools must mask.
- **Scheduled purge** — `services.AddWorkQueuePurge(processedRetention?, configure?)` registers a hosted
  service that runs `PurgeProcessed` on every registered bus (or the buses you supply) once a day, keeping
  30 days by default. Dead-letters are never purged by it.
- **Load test and performance gate** — `TownSuite.WorkQueues.Server.LoadTest` and `run_loadtest.sh` run the
  server against Valkey in Docker. The Jenkins **Performance** stage fails the build when a scenario falls
  outside `TownSuite.WorkQueues.Server.LoadTest/baseline.json`.
- **OpenTelemetry package** — new `TownSuite.WorkQueues.OpenTelemetry` (NuGet):
  `AddWorkQueuesInstrumentation()` on a tracer provider adds the bus and HTTP client activity sources,
  and on a meter provider adds the `TownSuite.WorkQueues` meter. Depends on `OpenTelemetry.Api` only.
- **Server probes and telemetry** — `TownSuite.WorkQueues.Server` adds `GET /healthz/live` (no backend
  query) and `GET /healthz/ready` (backend reachability) beside `/healthz`, and exports traces and
  metrics over OTLP when a standard `OTEL_EXPORTER_OTLP_*ENDPOINT` setting is present. Off otherwise.

### Changes

- `DisposeAsync` waits up to `DrainTimeout` (30 s) for in-flight consumers before cancelling them; it
  used to cancel them immediately. Set `DrainTimeout` lower if shutdown must be faster.
- Claim order is now `priority, timecreatedutc, id`. Messages published in one transaction (or one
  batch), which share a timestamp, are now delivered in insertion order.
- `WorkQueueMetrics.RecordPublished(transport, channel, count)` overload.
- **Dependencies:** `Microsoft.Extensions.*` 9.0.10 → 10.0.15 (still supports net8.0), so consumers now
  need 10.x of those packages; `Microsoft.Data.Sqlite` 9.0.6 → 10.0.15, which brings
  `SQLitePCLRaw` 2.1.13 and clears the NU1902 vulnerability warning on 2.1.10;
  `Microsoft.Data.SqlClient` 6.1.8, `StackExchange.Redis` 2.13.23, `Dapper` 2.1.100. Npgsql stays on
  8.0.x. Test and benchmark packages updated within their current major versions.
- Messages written by v1.x (Newtonsoft, `TypeNameHandling.All`) with a collection in a property now
  deserialise. The `{"$type":…,"$values":[…]}` wrapper was unwrapped only at the root, so such a message
  reached its consumer as `null`.
- `TownSuite.WorkQueues` now references `Microsoft.Extensions.Hosting.Abstractions`, for the purge service.

### Upgrading

- **Schema:** new `priority` (`INT NOT NULL DEFAULT 0`) and `tracecontext` (`TEXT` / `NVARCHAR(1000)`, nullable)
  columns and a `(channel, priority, timecreatedutc[, id])` partial index for unprocessed rows. The migration
  hosted services add them. **Every claim query reads both columns**, so a schema managed elsewhere
  (for example WebPortals' WebDbMigrations) must add them before this version is deployed.
- Transports' `Publish(message, connection, transaction, …)` overrides moved into `MessageBusBase`;
  callers are unaffected.
- The typed `ReplayDeadLettered<T>`, `GetDeadLettered<T>` and `GetQueueStatistics<T>` are implemented once
  in `MessageBusBase` on top of the channel-name calls; callers are unaffected. No schema change.

---

## [26.1.0] — 2026-10-05

### New features

- **Retry backoff** — `BatchOptions.RetryBackoffMultiplier` (default `1.0`) grows `RetryDelay` on each
  attempt; `BatchOptions.MaxRetryDelay` caps it (default one day). All transports (Redis now honours
  `RetryDelay` too; without it Redis still retries after `ReclaimIdleTime`).
  ```csharp
  options.RetryDelay = TimeSpan.FromSeconds(1);
  options.RetryBackoffMultiplier = 2.0;              // 1s, 2s, 4s, 8s …
  options.MaxRetryDelay = TimeSpan.FromMinutes(5);
  ```
- **Non-retryable exceptions** — `BatchOptions.IsRetryable` (`Func<Exception, bool>`). Returning `false`
  dead-letters the message on its first failure; `Fault<T>.NonRetryable` is `true`. All transports.
- **Replay one dead-lettered message** — `IMessageBus.ReplayDeadLettered<T>(Guid messageId)`.
  `Fault<T>.MessageId` carries the id. All transports.
- **Transactional publish (outbox)** — `IMessageBus.Publish<T>(message, DbConnection, DbTransaction?, PublishOptions?)`
  inserts on the caller's transaction and returns the message id. PostgreSQL, SQL Server and SQLite.
  On Redis, `RedisMessageBus.Publish<T>(message, ITransaction, PublishOptions?)` queues the publish on the
  caller's `MULTI`/`EXEC`. Replaces using `IWorkQueue.Enqueue` as an outbox.
- **Message expiry** — `PublishOptions.ExpiresAt` / `TimeToLive`, via the new
  `IMessageBus.Publish<T>(message, PublishOptions)`. A message still undelivered when it expires is
  dead-lettered without calling consumers; `Fault<T>.Expired` and `DeadLetteredMessage<T>.Expired` are set
  and the exception type is `MessageExpiredException`. All transports.
- **Lease-based claiming** — `BatchOptions.ClaimLease` (PostgreSQL, SQL Server). Claims are held by a
  lease (`lockeduntil` / `locktoken`) instead of an open transaction, so no row locks stay open while
  consumers run. A crashed claim becomes available when the lease expires. SQLite uses `ClaimLease`
  in place of `LockTimeout` when set.
- **Purging** — `IMessageBus.PurgeProcessed(processedBefore)` and `PurgeDeadLettered<T>(failedBefore)`
  delete old rows in batches. All transports; on Redis, streams are trimmed no further than any
  consumer group still needs.
- **Redis scheduled delivery** — `Publish(message, deliverAfter)` / `PublishOptions.DeliverAfter` now
  work on Redis (previously `NotSupportedException`), using a `{prefix}:stream:{type}:scheduled` sorted set.
- **Bounded concurrency** — `BatchOptions.MaxConcurrency` (default `1`) runs that many polling loops
  in one bus. `IsPolling` is `true` only while every loop is running. All transports.
- **Metrics** — every transport emits counters for published, processed, retried, dead-lettered and
  expired messages and a consumer duration histogram on the `TownSuite.WorkQueues` meter
  (`WorkQueueMetrics`). `WorkQueueMetrics.TrackQueue<T>(bus)` adds `queue.pending`, `queue.deadlettered`,
  `queue.pending_faults` and `queue.oldest_ready_age` gauges, refreshed in the background.
- **Health checks** — new `TownSuite.WorkQueues.HealthChecks` package:
  `AddHealthChecks().AddMessageBus(o => o.Queue<T>(q => …))` reports a stopped polling loop as
  unhealthy and per-queue thresholds (oldest age, pending, dead-lettered, undelivered faults) as degraded.
- **Queue statistics** — `IMessageBus.GetQueueStatistics<T>()` returns pending, dead-lettered and
  pending-fault counts and the age of the oldest deliverable message, for health checks and alerting.
  All transports.
- **At-least-once `Fault<T>` delivery** — a fault whose consumer throws, or whose process stops before
  the consumer finishes, is delivered again after `BatchOptions.FaultRedeliveryDelay` (default one
  minute) by any bus with a fault consumer for the type. `Fault<T>.IsRedelivery` marks redeliveries.
  A bus with only `SubscribeFault<T>` now delivers faults too. All transports.
- **List dead-lettered messages** — `IMessageBus.GetDeadLettered<T>(skip, take)` returns dead-letters
  newest first with the last exception type, message and stack trace, and whether the fault was
  delivered. All transports.

### Fixes

- **PostgreSQL timestamps depended on the session time zone** — `CURRENT_TIMESTAMP` was stored in
  `TIMESTAMP` columns and compared with UTC values, so a non-UTC session shifted scheduled delivery
  and retry times. All PostgreSQL timestamps now use `now() AT TIME ZONE 'utc'`, and the
  `timecreatedutc` default is changed to match. Rows written earlier by a non-UTC session keep their
  local-time values.
- **`Fault<T>` consumers ran before the dead-letter was committed** (PostgreSQL, SQL Server). They now
  run after the claim transaction commits, so a failed commit no longer reports a dead-letter that
  did not happen, and a fault consumer that reads the row no longer blocks on its lock.
- **A throwing `Fault<T>` consumer lost the fault** — it was logged and dropped. It is now redelivered.

### Schema changes

The migration hosted services apply these automatically. For manually managed schemas, apply them in
order — **the backfill matters**: without it, every existing dead-letter is treated as a fault that was
never delivered and is sent to fault consumers after the upgrade.

| Change | SQL Server |
|---|---|
| `lasterror` column | `ALTER TABLE dbo.workqueue ADD lasterror NVARCHAR(MAX) NULL` |
| `faultdispatchedat` column | `ALTER TABLE dbo.workqueue ADD faultdispatchedat DATETIME NULL` |
| Backfill existing dead-letters | `UPDATE dbo.workqueue SET faultdispatchedat = failedat WHERE failedat IS NOT NULL` |
| Dead-letter index | `CREATE NONCLUSTERED INDEX IX_workqueue_channel_deadlettered ON dbo.workqueue (channel, messageid) WHERE failedat IS NOT NULL` |
| Pending-fault index | `CREATE NONCLUSTERED INDEX IX_workqueue_channel_pendingfault ON dbo.workqueue (channel, failedat) WHERE failedat IS NOT NULL AND faultdispatchedat IS NULL` |
| `expiresat`, `lockeduntil`, `locktoken` columns | `ALTER TABLE dbo.workqueue ADD expiresat DATETIME NULL, lockeduntil DATETIME NULL, locktoken UNIQUEIDENTIFIER NULL` |
| Processed index (purge) | `CREATE NONCLUSTERED INDEX IX_workqueue_processed ON dbo.workqueue (timeprocessedutc) WHERE timeprocessedutc IS NOT NULL` |

PostgreSQL and SQLite use the same columns (`TIMESTAMP`/`UUID`/`TEXT`), backfill and partial indexes; see
`scripts/postgresql/public.WorkQueue.sql` and `SqliteMigrationHostedService`. PostgreSQL also changes the
`timecreatedutc` default to `(now() AT TIME ZONE 'utc')`.

Redis adds `{prefix}:stream:{type}:scheduled` (sorted set) and `{prefix}:channels` (set of known
streams, used by `PurgeProcessed`), and keeps pending faults in `{prefix}:stream:{type}:faults` (sorted set) and
`{prefix}:stream:{type}:faultdata` (hash), and adds `sentat`, `failedat`, `attempts` and `lasterror`
fields to dead-letter entries. Entries dead-lettered by earlier versions list as fault-delivered.

### Deprecations

- `IWorkQueue`, `DbBackedWorkQueue`, `DbBackedWorkQueue_NonDestructive`, `IRedisWorkQueue`,
  `RedisWorkQueue` and `AddRedisWorkQueue` are `[Obsolete]` with diagnostic id `TSWQ001`. They keep
  working; use the message bus for new code (see MIGRATING.md) and suppress `TSWQ001` while migrating.

### Internal

- The four transports now share `MessageBusBase` (subscriptions, polling, dispatch, retry and
  dead-letter decisions, expiry, fault delivery, metrics); each supplies only storage operations.
- Tests run on both `net8.0` and `net10.0`.

### Behaviour notes

- `Publish` now writes `messageid` explicitly instead of relying on the column default.
- A dead-lettered row's `scheduledfor` now holds its fault redelivery time.
- `lasterror` is recorded on every failed attempt, not only the last.
- New `IMessageBus` members have default implementations that throw `NotSupportedException`, so
  third-party implementations keep compiling.
- The core package now depends on `Microsoft.Extensions.Logging.Abstractions` and
  `Microsoft.Extensions.DependencyInjection.Abstractions` (already dependencies of every transport).
- Every claim query skips rows with a live lease, so `lockeduntil` / `locktoken` must exist even if
  `ClaimLease` is not used.

---

## [2.5.0] — 2026-06-14

### New features

- **SQLite backend** (`TownSuite.WorkQueues.Sqlite`) — A new `SqliteMessageBus` backed by a
  local SQLite file. Designed for local development scenarios where multiple processes on the
  same machine (e.g. a frontend that enqueues and a separate worker that dequeues) need to
  share a queue without running a database server. WAL mode is enabled automatically so readers
  and writers do not block each other. Claiming is emulated with a `lockeduntil` / `locktoken`
  column pair — SQLite's single-writer serialization makes this race-free across processes.
  Supports all `IMessageBus` features: at-least-once delivery, retry, retry delay, scheduled
  delivery, dead-lettering, `Fault<T>` consumers, `ReplayDeadLettered<T>`, and scoped consumers.
  See [SQLite Backend (local development)](Readme.md#sqlite-backend-local-development) for setup
  and a note on the `LockTimeout` difference vs. the transaction-based backends.

---

## [2.4.0] — 2026-06-13

### New features

- **Scoped consumers** (`bus.Subscribe<TMessage, TConsumer>()`) — Resolves a fresh `IConsumer<TMessage>` instance from a new `IServiceScope` for each message dispatch. Ideal for consumers that depend on scoped services (e.g. EF Core `DbContext`). Requires `IServiceProvider` to be passed to the bus constructor; the DI extensions (`AddPostgresMessageBus`, `AddSqlServerMessageBus`, `AddRedisMessageBus`) now supply it automatically:
  ```csharp
  // Registration:
  services.AddScoped<OrderConsumer>();
  services.AddPostgresMessageBus((sp, bus) =>
  {
      bus.Subscribe<OrderSubmitted, OrderConsumer>();
  });
  ```

- **`Fault<T>` dead-letter hook consumer** — When a message exhausts all retries and is dead-lettered, any registered `IConsumer<Fault<T>>` receives a `Fault<T>` notification in-process:
  ```csharp
  bus.SubscribeFault(new DeadLetterAlerter<OrderSubmitted>());
  
  class DeadLetterAlerter<T> : IConsumer<Fault<T>>
  {
      public Task Consume(ConsumeContext<Fault<T>> ctx)
      {
          Console.WriteLine($"Dead-lettered: {ctx.Message.ExceptionMessage}");
          return Task.CompletedTask;
      }
  }
  ```
  `Fault<T>` carries: `OriginalMessage`, `ExceptionType`, `ExceptionMessage`, `StackTrace` (null for Redis), `FaultedAt`, `AttemptCount`.

- **Scheduled / delayed delivery** — `IMessageBus` gains an overload `Publish<T>(T message, DateTimeOffset deliverAfter, CancellationToken ct = default)`. Messages are withheld from polling until the scheduled time via a new `scheduledfor` column. Supported by Postgres and SQL Server; throws `NotSupportedException` on Redis:
  ```csharp
  await bus.Publish(message, deliverAfter: DateTimeOffset.UtcNow.AddHours(2));
  ```

- **Retry delay / backoff** (`BatchOptions.RetryDelay`) — New `TimeSpan` property (default `TimeSpan.Zero`). When non-zero, a failed message's `scheduledfor` column is set to `NOW() + RetryDelay`, so it is withheld from the next polling cycle for the configured duration. Applies to Postgres and SQL Server; Redis transports use `ReclaimIdleTime` for the same effect:
  ```csharp
  options.RetryDelay = TimeSpan.FromSeconds(30);  // 30-second back-off between retries
  ```

- **`MessageId` + `SentTime` on `ConsumeContext<T>`** — New default interface members `Guid MessageId` and `DateTimeOffset SentTime`. All three buses populate these from the backing store. Use `MessageId` for idempotency checks:
  ```csharp
  public async Task Consume(ConsumeContext<OrderSubmitted> ctx)
  {
      if (await _idempotency.IsProcessed(ctx.MessageId)) return;
      // ...
  }
  ```
  Requires schema migrations: a `messageid` column (`UUID`/`UNIQUEIDENTIFIER`, default `gen_random_uuid()`/`NEWID()`) and a `scheduledfor` column (`TIMESTAMP`/`DATETIME`) are added to the `workqueue` table (idempotent `ADD COLUMN IF NOT EXISTS` / `IF NOT EXISTS` guards).

### Schema migration notes

`PostgresMigrationHostedService` and `SqlServerMigrationHostedService` apply all changes automatically on startup. For manually managed schemas, run the updated scripts in `scripts/`.

| Change | Postgres | SQL Server |
|---|---|---|
| New `scheduledfor` column | `ADD COLUMN IF NOT EXISTS scheduledfor TIMESTAMP NULL` | `IF NOT EXISTS ... ADD [scheduledfor] DATETIME NULL` |
| New `messageid` column | `ADD COLUMN IF NOT EXISTS messageid UUID NOT NULL DEFAULT gen_random_uuid()` | `IF NOT EXISTS ... ADD [messageid] UNIQUEIDENTIFIER NOT NULL DEFAULT NEWID() WITH VALUES` |

Both changes are idempotent and non-destructive against existing data.

### DI extension updates

- `AddPostgresMessageBus`, `AddSqlServerMessageBus`, and `AddRedisMessageBus` now pass the root `IServiceProvider` to the bus constructor automatically, enabling `bus.Subscribe<TMessage, TConsumer>()` inside the configure callback without any additional wiring.

---

## [2.3.0] — 2026-06-12

### Bug fixes

- **Duplicate `Subscribe` calls no longer cause double-dispatch** — Handler storage changed from `ConcurrentBag<Func>` to `ConcurrentDictionary<object, Func>` keyed on the consumer instance. Calling `bus.Subscribe(consumer)` twice silently no-ops instead of registering the same handler twice and delivering every message twice.

- **`AllowEmptyBatches` was not honoured** — The between-poll `Task.Delay` was always executed regardless of the option value. Fixed by extracting a `WaitAsync()` helper in each bus that checks the flag before delaying.

- **`LegacyJsonDeserializer` `$values` false positives** — The fallback that unwrapped `$values` arrays could trigger on malformed payloads that contained `$values` without `$type`. The guard now requires both fields to be present before attempting the fallback.

### New features

- **`IMessageBus.IsPolling`** — New read-only property on the interface and all three bus implementations. Returns `true` while the background polling loop is alive and `false` if it has stopped unexpectedly. Use this to implement health checks:
  ```csharp
  builder.Services.AddHealthChecks()
      .AddCheck("message-bus", () =>
          sp.GetRequiredService<IMessageBus>().IsPolling
              ? HealthCheckResult.Healthy()
              : HealthCheckResult.Unhealthy("Bus polling loop has stopped"));
  ```

- **`IMessageBus.ReplayDeadLettered<T>()`** — Resets `failedat` and `retrycount` for all dead-lettered messages of a given type so they are redelivered on the next polling cycle. Returns the count of rows (or stream entries for Redis) that were replayed:
  ```csharp
  int replayed = await bus.ReplayDeadLettered<OrderSubmitted>();
  ```
  The Redis implementation reads the `{stream}:dead` key and re-enqueues each entry to the main stream.

- **`ConsumeContext<T>.CancellationToken`** — New default interface property (returns `CancellationToken.None` for custom implementations). All three bus backends now pass their shutdown `CancellationToken` to consumers via `SimpleConsumeContext<T>`, so consumers doing async I/O can observe graceful shutdown:
  ```csharp
  public async Task Consume(ConsumeContext<OrderSubmitted> context)
  {
      await _db.SaveAsync(context.Message, context.CancellationToken);
  }
  ```

- **`IRedisWorkQueue` gains `CancellationToken` parameters** — `EnqueueAsync` and `DequeueAsync` now accept an optional `CancellationToken cancellationToken = default`. No breaking change — existing callers compile unchanged.

- **`BatchOptions.ContinuousPolling`** renames `AllowEmptyBatches`. The old name is kept as an `[Obsolete]` computed alias that redirects to `ContinuousPolling`. The new name accurately describes the behaviour: "poll again immediately without waiting `MaxWaitTime` when the last batch was empty."

### Production readiness

- **`Task.Yield()` in bus constructors** — Ensures `Subscribe()` calls made immediately after `new PostgresMessageBus(...)` are registered before the first polling cycle executes, eliminating a rare race where the loop could fire before any handlers were registered.

- **`RedisOptions.ConsumerName` default includes `ProcessId`** — Default changed from `Environment.MachineName` to `$"{MachineName}-{ProcessId}"`. Multiple processes on the same host no longer share a pending-entry list, which previously caused incorrect retry counts and missed reclaims.

- **`AdminConnectionString` fallback** — `SqlTransportOptions` (Postgres) and `SqlServerTransportOptions` now fall back to `ConnectionString` when `AdminConnectionString` is not set. Migration services no longer require the admin string to be specified separately.

- **`AddPostgresMessageBus` DI extension added** — `PostgresMigrationHostedServiceExtensions` now exposes `AddPostgresMessageBus(Action<IServiceProvider, PostgresMessageBus>)`, matching the pattern already present in the SQL Server package.

- **`AddRedisMessageBus` optional `subscribe` callback** — The DI helper now accepts an optional `Action<IServiceProvider, RedisMessageBus>? subscribe` parameter for registering consumers in the factory, matching the Postgres/SqlServer pattern.

### Documentation

- XML documentation added to `MessageDto`, `DbBackedWorkQueue`, `DbBackedWorkQueue_NonDestructive`, and `BatchOptions` classes (previously undocumented).
- README updated: `ContinuousPolling` replaces `AllowEmptyBatches` in config table; `ReplayDeadLettered<T>` and health check patterns added to Dead-Letter section; `ConsumerName` default corrected; bus instantiation examples updated to `await using`.

---

## [2.2.0] — 2026-06-10

### New features

- **SQL Server message bus** (`TownSuite.WorkQueues.SqlServer`) — `SqlServerMessageBus` using `UPDLOCK + ROWLOCK + READPAST` for concurrent-safe polling; `SqlServerMigrationHostedService` for idempotent startup DDL; `SqlServerServiceExtensions` DI helpers. Requires SQL Server 2016+.

---

## [2.1.0] — 2026-06-09

### New features

- **Redis backend** (`TownSuite.WorkQueues.Redis`) — `RedisWorkQueue` (Redis Lists, FIFO) and `RedisMessageBus` (Redis Streams with consumer groups, automatic retry, dead-lettering, and `XAUTOCLAIM`-based reclaim). No database required.

---

## [2.0.0] — 2026-06-09

### Breaking changes

- **`Newtonsoft.Json` removed** from `TownSuite.WorkQueues`. If your application depended on the transitive reference, add an explicit package reference.

### Serialisation change (not breaking for most users)

`DbBackedWorkQueue` now writes payloads with `System.Text.Json` (compact JSON, no `$type`
metadata). **Reading** old Newtonsoft.Json payloads from the queue is handled automatically:

| Legacy payload type | Handled? |
|---|---|
| Simple POCO with `$type` annotation | ✓ — `$type` is silently ignored |
| Nested POCO, each level with `$type` | ✓ — ignored at every level |
| Collection root wrapped in `$values` (`List<T>`, `T[]`) | ✓ — `$values` array is extracted before deserialising |
| Polymorphic base-class usage (derived type written, base type read) | ✗ — derived-only properties are dropped; drain those channels before upgrading |

Draining the queue before upgrading is no longer required for the common case. The only
scenario that still requires a drain (or a manual replay) is polymorphic payloads where
the stored `$type` pointed to a concrete derived class and the call site deserialises to an
abstract base type — an unusual pattern.

- **Schema changes** (see migration notes below).

### Bug fixes

- **Crash in `PostgresMessageBus` polling loop** — `reader.GetDateTime(4)` was called on a column that is always `NULL` for unprocessed rows, throwing `InvalidCastException` on every poll cycle.

- **SQL parameter type mismatch in `PostgresMessageBus`** — The `channels` filter was passed as a comma-joined string but cast to `text[]`, causing a PostgreSQL type error. Now passed as a proper `string[]` via Npgsql.

- **Handler exceptions silently crashed the polling loop** — An unhandled exception thrown by any consumer would propagate through `Task.WhenAll`, roll back the entire batch, and restart the poll. All batched messages would retry indefinitely. Each message is now dispatched in its own `try/catch`; a failing message increments its retry count while successful messages in the same batch are still committed.

- **`PostgresMigrationHostedService` was entirely broken** — Four embedded-resource names contained the typo `WorkeQueue` instead of `WorkQueue`, causing every startup migration to throw `InvalidOperationException: Resource not found`. Fixed.

- **`DbBackedWorkQueue_NonDestructive.Dequeue` returned wrong result on SQL Server** — Reader was opened but never read; relied on output parameter value that isn't populated until after the reader closes. The method now reads from the result set first and falls back to the output parameter after reader disposal, covering both PostgreSQL (result-set OUT params) and SQL Server (post-close OUTPUT params).

### Security fixes

- **`TypeNameHandling.All` removed** — Newtonsoft.Json `TypeNameHandling.All` allows arbitrary type instantiation from attacker-controlled JSON. `DbBackedWorkQueue` now uses `System.Text.Json` with no type metadata.

### New features

- **Dead-letter queue** — Failed messages are retried up to `BatchOptions.MaxRetries` times (default 3). Once the limit is reached, `failedat` is set and the message is permanently excluded from polling. Dead-lettered rows remain in the table for inspection and can be replayed by clearing `failedat` and `retrycount`.

- **`BatchOptions.MaxRetries`** — new property (default `3`) that controls how many delivery attempts are made before dead-lettering.

- **`DbBackedWorkQueue` now implements `IWorkQueue`** — the base class carries the interface directly; `DbBackedWorkQueue_NonDestructive` retains it for documentation clarity.

- **Channel name validation** — `Enqueue` and `Publish` now throw if the channel name exceeds 500 characters.

### Performance

- **Partial index on `workqueue`** — Added `ix_workqueue_channel_unprocessed` on `(channel, timecreatedutc) WHERE timeprocessedutc IS NULL AND failedat IS NULL`, covering the hot polling query for both PostgreSQL and SQL Server.

### Schema migration notes

The `PostgresMigrationHostedService` applies all changes automatically on startup. For SQL Server, run the updated scripts in `scripts/sql-server/` manually.

| Change | SQL |
|---|---|
| Widen `channel` column | `ALTER TABLE workqueue ALTER COLUMN channel TYPE VARCHAR(500)` |
| Add `failedat` column | `ALTER TABLE workqueue ADD COLUMN IF NOT EXISTS failedat TIMESTAMP NULL` |
| Add `retrycount` column | `ALTER TABLE workqueue ADD COLUMN IF NOT EXISTS retrycount INT NOT NULL DEFAULT 0` |
| Add partial index | `CREATE INDEX IF NOT EXISTS ix_workqueue_channel_unprocessed ...` |

All PostgreSQL migration statements are idempotent (`IF NOT EXISTS`, `ADD COLUMN IF NOT EXISTS`, `DO` block guards).

---

## [1.0.3] and earlier

Initial releases. Work queue and message bus backed by PostgreSQL and SQL Server.
Message bus and consumer lifecycle were marked as work in progress.
