---
layout: docs
title: Dashboard — TownSuite.WorkQueues
description: Mount an admin dashboard in your ASP.NET Core host to see queue counts and dead-lettered messages, and to replay or discard them with an audit trail.
permalink: /docs/dashboard/
---

# Dashboard

`TownSuite.WorkQueues.Dashboard` is a page and a small API that you mount in an ASP.NET Core host you already run. Support staff use it to see what is waiting and what failed, and to replay or discard dead-lettered messages without running SQL.

It shows, per tenant and channel, the pending count, the age of the oldest ready message, dead letters, and faults not yet delivered. For a dead-lettered message it shows the attempts, the exception type, message and stack trace, and the payload with redaction applied.

## Install and mount

```sh
dotnet add package TownSuite.WorkQueues.Dashboard
```

```csharp
builder.Services.AddAuthorization(o =>
{
    o.AddPolicy("QueueAdmin",    p => p.RequireRole("queue-admin"));
    o.AddPolicy("QueuePayload",  p => p.RequireRole("queue-payload"));
    o.AddPolicy("QueuePersonal", p => p.RequireRole("queue-personal-data"));
});

builder.Services.AddWorkQueuesDashboard(o =>
{
    // One entry per queue store: a tenant name and a bus on that tenant's queue.
    o.UseQueues(sp => sp.GetRequiredService<TenantBuses>().All
        .Select(t => new DashboardQueue(t.TenantCode, t.Bus)));

    o.PayloadPolicy      = "QueuePayload";    // may see payload values
    o.PersonalDataPolicy = "QueuePersonal";   // may also see [PersonalData] properties
});
builder.Services.AddSingleton<IWorkQueuesDashboardAudit, MyAuditSink>();

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapWorkQueuesDashboard("/admin/queues", "QueueAdmin");
```

A host with a single queue passes it directly: `o.UseQueues(new DashboardQueue("default", bus))`.

Every built-in bus works. The bus does not need consumers; a bus created only to read a tenant's queue is enough.

## Access

- **Every route requires the policy** passed to `MapWorkQueuesDashboard`. There is no anonymous access, and the dashboard brings no sign-in of its own: the host supplies authentication. For browser use that means a cookie sign-in.
- **Every POST must carry the `X-WorkQueues-Dashboard` header.** The page sends it. A browser will not let another site send it without a CORS preflight, so a signed-in user's cookie cannot be used from a page on another origin. Do not add a CORS policy that allows this header from other origins.
- The page is served with a content security policy that allows only its own script and styles, and it cannot be framed.

## What a viewer sees

| Viewer has | Payload shown as |
|---|---|
| The dashboard policy only | Field names; every value is masked |
| `PayloadPolicy` as well | Values, with `[PersonalData]` properties masked |
| `PayloadPolicy` and `PersonalDataPolicy` | Everything |

Both policies are `null` by default, so until you set them the dashboard shows field names only to everyone.

The list of dead letters never carries payload values or the exception message. It shows the message id, the times, the attempt count, the exception type, and the `IQueuedMessage` fields (`OperationId`, `IdempotencyKey`, `TenantCode`, `SubmittedBy`) when the message has them.

Masking fails closed. A value is shown only when the dashboard can match it to a property of the message type that is not marked `[PersonalData]` and has a simple type. A property the type does not have, an `object` property, or a channel whose type cannot be found is masked.

The dashboard finds a channel's type by its full name in the loaded assemblies. If the host does not reference the contracts assembly, register the types:

```csharp
o.AddMessageType<PostInvoice>();
o.AddMessageTypes(typeof(PostInvoice).Assembly);   // every public class in a *.Messages namespace
```

For a payload the attribute cannot describe, add a redactor for the channel. It runs after the built-in masking, whenever values are shown:

```csharp
o.Redact(typeof(ImportRow).FullName!, payload =>
{
    payload!["FreeText"] = "•••";
    return payload;
});
```

## Actions

| Action | What it does | Needs a reason |
|---|---|---|
| Replay | Puts one dead-lettered message back on the queue, with its attempts reset | No |
| Replay all | The same, for every dead letter on the channel | No |
| Discard | Deletes one dead-lettered message for good | Yes |
| Discard expired | Deletes every dead letter on the channel that was dead-lettered because it expired | Yes |

A discarded message cannot be replayed. Replaying a message runs its consumer again, so consumers must be idempotent.

Messages published by early versions of the library have no message id. They are listed, and can only be replayed with the rest of their channel.

## Audit

Every replay, every discard, and every view of payload values is written to the log (category `TownSuite.WorkQueues.Dashboard`) and passed to each registered `IWorkQueuesDashboardAudit`:

```csharp
public sealed class MyAuditSink(IAuditStore store) : IWorkQueuesDashboardAudit
{
    public Task RecordAsync(DashboardAuditEntry entry, CancellationToken cancellationToken) =>
        store.WriteAsync(entry.UserId, entry.Action.ToString(), entry.Tenant, entry.Channel,
            entry.MessageIds, entry.OperationId, entry.Reason, entry.At, cancellationToken);
}
```

An entry carries the action, the user, the time, the tenant, the channel, the message ids, the count, the reason, and the message's `OperationId` and `IdempotencyKey` when one message was acted on. `WorkQueuesDashboardOptions.UserId` chooses the user id recorded; it defaults to the name identifier claim.

The sink is called after the action has been carried out. If it throws, the request fails and the log line is the only record, so make the sink dependable.

## The API behind the page

The page uses these routes, relative to the mount path. They return JSON and follow the same access rules.

| Route | Returns or does |
|---|---|
| `GET api/tenants` | The tenants shown |
| `GET api/tenants/{tenant}/channels` | Counts per channel |
| `GET api/tenants/{tenant}/channels/{channel}/dead-letters?skip=0` | A page of dead letters, newest first |
| `GET …/dead-letters/{messageId}` | One dead letter with its error and redacted payload |
| `POST …/dead-letters/{messageId}/replay` | Replay one |
| `POST …/dead-letters/replay` | Replay all |
| `POST …/dead-letters/{messageId}/discard` with `{"reason": "…"}` | Discard one |
| `POST …/dead-letters/discard-expired` with `{"reason": "…"}` | Discard expired |

## Without the dashboard

The same operations are available in code through `IMessageBusAdmin`, which every built-in bus implements. It takes channel names, so a tool does not need the message types:

```csharp
IMessageBusAdmin admin = bus;

foreach (var channel in await admin.GetChannels())
{
    var stats = await admin.GetQueueStatistics(channel);
    var dead  = await admin.GetDeadLettered(channel, skip: 0, take: 50);
}

await admin.ReplayDeadLettered(channel, messageId);
await admin.DiscardDeadLettered(channel, messageId);
await admin.DiscardExpiredDeadLettered(channel);
```

`GetChannels` lists channels that have waiting or dead-lettered messages, plus the channels the bus consumes. On Redis it lists every channel ever published to. On Redis, finding one message by id scans the channel's dead-letter stream.
