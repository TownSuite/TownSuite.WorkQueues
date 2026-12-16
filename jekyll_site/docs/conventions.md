---
layout: docs
title: Conventions — TownSuite.WorkQueues
description: Which writes to queue, how to name and version message types, retention, tenancy, personal data, and the shared retry defaults.
permalink: /docs/conventions/
---

# Conventions

These are the rules TownSuite services follow when they use the message bus, and the defaults the library ships so every service applies the same values. Use them as they are, or as a starting point for your own.

## Which writes are queued

A write goes through a message when any of these is true:

1. **It crosses a boundary.** The write lands in another system, another database or another process, including anything sent over HTTP to another service.
2. **It posts a transaction for another system, or it cannot finish inside the request.** A posting endpoint queues when its caller is another system, or when the post is a batch or long-running.
3. **It notifies someone.** Email, SMS and push.

A posting may run synchronously when all of these hold: an interactive user of the same system is waiting for it, it commits in one transaction in one database, and it carries an idempotency key, so a retry after a timeout cannot post twice.

A write that stays inside one system's database and commits in one transaction is not queued. Reads are never queued.

How a queued write is made:

- **Validate first, in the request.** Reject what can be rejected without doing the work. Only valid requests are queued.
- **Publish in the caller's transaction.** Use `Publish(message, connection, transaction)`, in the same transaction as the business rows and the operation's status row. A plain `Publish` after the commit can lose the message if the process stops between the two.
- **Answer with the operation id.** Return `202 Accepted` and the `OperationId`. The caller reads the outcome from a status endpoint.
- **Use the message bus.** New code uses `IMessageBus`. The obsolete `IWorkQueue` has no retry limit and no dead-letter queue.

## Channels and contracts

The channel is `typeof(T).FullName`, so a message type's name and namespace are part of the wire format.

- **Where types live.** In a `<Company>.<Product>.<Area>.Messages` namespace, in a contracts project that references nothing but the base class library, so publishers and consumers can both reference it.
- **Never renamed, never moved.** No rename, no namespace change, no nesting inside another class. Give each contracts project a test that compares `typeof(T).FullName` for every message type against a checked-in list, so a rename fails the build instead of stranding queued messages.
- **No generic message types.** For a closed generic type, `FullName` contains the type argument's assembly-qualified name, including the assembly version. A version bump would change the channel and strand everything queued. Message types are plain, non-generic, sealed records.
- **Names.** A command is imperative and has exactly one consumer (`PostInvoice`). An event is past tense and may have many (`InvoicePosted`).
- **Compatible changes.** Adding a nullable or defaulted property is allowed. Removing a property, renaming it, or changing its type or meaning is a breaking change.
- **Breaking changes.** Add a new type with a `V2` suffix. Publishers switch to it. Both types are consumed until `GetQueueStatistics` shows no pending messages and no dead letters for the old type. The old type and its consumer are removed in the following release.
- **Payload content.** Ids and the values needed to do the work. No object graphs and no file content: pass a reference to the file. Times are UTC `DateTimeOffset`; money is `decimal`.

Every message implements `IQueuedMessage`:

| Field | Type | Meaning |
|---|---|---|
| `IdempotencyKey` | string, 100 characters or fewer | Supplied by the original caller. A caller's retry reuses it. |
| `TenantCode` | string | The tenant the work belongs to. |
| `SubmittedBy` | string | The user's id. Not a name or an email address. |
| `OperationId` | Guid | The id the caller polls for status. Created once, when the work is accepted. |

```csharp
public sealed record PostInvoice : IQueuedMessage
{
    public required string IdempotencyKey { get; init; }
    public required string TenantCode { get; init; }
    public required string SubmittedBy { get; init; }
    public required Guid OperationId { get; init; }

    public required string CustomerCode { get; init; }
    public decimal Amount { get; init; }
}
```

`MessageId` is not the idempotency key. `MessageId` identifies one publish; two publishes of the same request have different message ids and the same idempotency key.

**Consumers are idempotent.** Delivery is at least once. The consumer claims the idempotency key in the same transaction as its own work. The bus does not do this for you.

## Retention

| What | Kept for | Removed by |
|---|---|---|
| Processed messages | 30 days | `AddWorkQueuePurge`, once a day |
| Dead letters | Until someone replays or discards them | A person, through the [dashboard]({{ '/docs/dashboard/' | relative_url }}) |
| A consumer's idempotency records | 90 days | The consumer's own clean-up |

Dead letters are never purged on a schedule. Idempotency records outlive processed messages, so a late replay is still recognised as a repeat.

```csharp
services.AddWorkQueuePurge();   // 30 days, every registered IMessageBus, once a day
```

A host with one bus per tenant database tells the purge where they are:

```csharp
services.AddWorkQueuePurge(configure: o => o.Buses = sp => sp.GetRequiredService<TenantBuses>().All);
```

The constants are `TownSuiteDefaults.ProcessedRetention` and `TownSuiteDefaults.IdempotencyRetention`.

## Tenancy

**The queue table lives in each tenant's database**, next to the rows the message is about. A central queue is used only for work that belongs to no tenant.

- Publishing in the same transaction as the business rows needs the queue in the same database.
- A backup or restore of a tenant database keeps the queue consistent with the data.
- Payloads stay inside the tenant's boundary, with the same at-rest protection as the tenant's tables.
- A stuck tenant cannot hold up another tenant's messages.

It costs one polling bus per tenant database, and there is no single table to look at. The dashboard lists tenants and queries each one, and metrics carry a tenant tag, so alerts work across tenants without a central table. If idle polling adds too much load, give quiet tenants a longer `MaxWaitTime`.

## Personal data

| Class | Examples | In a payload? |
|---|---|---|
| Never | Card numbers, bank account numbers, passwords, tokens, API keys, government identity numbers | No. Not even encrypted. |
| Avoid | Names, postal addresses, email addresses, phone numbers, dates of birth | Send the id and let the consumer look it up. Allowed only when the consumer's system does not hold the record, such as a notification's recipient. Mark the property `[PersonalData]`. |
| Fine | Internal ids, amounts, dates, document numbers | Yes. |

- **Encryption.** Payloads are not encrypted by the library. They rely on the at-rest encryption of the database they are stored in. The "Never" class stays out of the queue, so no field-level encryption is needed.
- **Exception messages.** The last error is stored with the message in clear text. Write `Customer 12345 not found`, not the customer's name.
- **Logs.** Log `MessageId`, `OperationId`, `TenantCode` and the message type. Never log a payload.
- **Dashboard.** The list shows only the required fields, the message type, the attempt count and the exception type. Payload values need a separate permission, every view of them is audited, and `[PersonalData]` properties are masked unless the viewer may see personal data.

```csharp
public sealed record SendReceiptEmail : IQueuedMessage
{
    // … the required fields …
    [PersonalData] public required string RecipientEmail { get; init; }
}
```

## Failures

**Not retried** (dead-lettered on the first failure):

- Validation and business-rule failures.
- `ValidationException`, `ArgumentException`, `FormatException`, `JsonException`, `NotSupportedException`.
- An HTTP 4xx response from another service, except 408 and 429.

**Retried:** everything else, including timeouts, database deadlocks and connection failures, `HttpRequestException` without a status code, and HTTP 5xx, 408 and 429. An unknown exception is retried, because `MaxRetries` bounds it.

**Expected outcomes are not exceptions.** When a consumer can tell that the work is rejected, it records the result on the operation's status row and returns normally. A dead letter means a person has to look.

**Every message type has a `Fault<T>` consumer.** It sets the operation's status to failed, with a reason that is safe to show the caller. Fault consumers are idempotent.

## The shared defaults

`UseTownSuiteDefaults` sets the retry, lease and batch values and the non-retryable rules above. It works on every transport's options.

```csharp
var options = new SqlServerTransportOptions { ConnectionString = tenantConnectionString };
options.UseTownSuiteDefaults(QueueProfile.Posting)
       .NonRetryable<PostingException>(e => e.Kind != PostingFailure.ClaimInProgress);
```

| Option | `Posting` | `CrossSystem` | Library default |
|---|---|---|---|
| `MaxRetries` (delivery attempts) | 6 | 10 | 3 |
| `RetryDelay` | 30 s | 30 s | 0 |
| `RetryBackoffMultiplier` | 2 | 2 | 1 |
| `MaxRetryDelay` | 10 min | 30 min | 1 day |
| Time from first failure to dead letter | about 15 min | about 2 h | seconds |
| `ClaimLease` | 2 min | 5 min | none (open transaction) |
| `MaxBatchSize` | 10 | 10 | 100 |
| `MaxConcurrency` | 1 | 4 | 1 |
| `MaxMessageSize` | 16 MB | 16 MB | no limit |
| `DrainTimeout` | 25 s | 25 s | 30 s |
| Expiry | none | none | none |

- **`Posting`** is for work done in the consumer's own database. Fifteen minutes covers a deployment or a database failover; after that a person should see it. `MaxConcurrency` is 1, so postings in one tenant run in order.
- **`CrossSystem`** is for calls to another service, and for notifications. Two hours covers a longer outage of the other side without dead-lettering every message.
- **`ClaimLease` is always set**, so no transaction or row lock stays open while a consumer runs. A consumer's own timeouts (HTTP, SQL command) must be shorter than the lease. Redis ignores `ClaimLease`; set `RedisOptions.ReclaimIdleTime` to the same value there.
- **`DrainTimeout` is 25 seconds**, below the Kubernetes default `terminationGracePeriodSeconds` of 30.
- **`MaxMessageSize` is a guard, not a target.** A batch with many lines must fit, but file content still goes by reference.
- **Expiry.** Postings and cross-system writes never expire. A notification that is useless when late, such as a sign-in code, sets its own `TimeToLive` when it is published.

`NonRetryable<TException>()` adds an exception type of your own, and `NonRetryable<TException>(predicate)` adds it only for some values. Both add to the rules already set. Call `UseTownSuiteDefaults` first: it replaces `IsRetryable`.
