namespace TownSuite.WorkQueues.Dashboard;

/// <summary>What a dashboard user did.</summary>
public enum DashboardAuditAction
{
    /// <summary>Opened a message and was shown payload values.</summary>
    ViewPayload,
    /// <summary>Replayed one dead-lettered message.</summary>
    Replay,
    /// <summary>Replayed every dead-lettered message on a channel.</summary>
    ReplayAll,
    /// <summary>Discarded one dead-lettered message.</summary>
    Discard,
    /// <summary>Discarded every expired dead-lettered message on a channel.</summary>
    DiscardExpired
}

/// <summary>One audited dashboard action: who, when, what and why.</summary>
public sealed record DashboardAuditEntry
{
    /// <summary>What was done.</summary>
    public required DashboardAuditAction Action { get; init; }

    /// <summary>The user who did it, from <see cref="WorkQueuesDashboardOptions.UserId"/>.</summary>
    public required string UserId { get; init; }

    /// <summary>When it was done (UTC).</summary>
    public required DateTimeOffset At { get; init; }

    /// <summary>The tenant whose queue was acted on.</summary>
    public required string Tenant { get; init; }

    /// <summary>The channel (the message type's full name).</summary>
    public required string Channel { get; init; }

    /// <summary>The messages acted on. Empty for <see cref="DashboardAuditAction.ReplayAll"/>, which does not list them.</summary>
    public IReadOnlyList<Guid> MessageIds { get; init; } = Array.Empty<Guid>();

    /// <summary>How many messages were affected.</summary>
    public int Count { get; init; }

    /// <summary>The reason the user gave. Required for a discard.</summary>
    public string? Reason { get; init; }

    /// <summary>The message's <see cref="IQueuedMessage.OperationId"/>, when one message was acted on and it carries one.</summary>
    public Guid? OperationId { get; init; }

    /// <summary>The message's <see cref="IQueuedMessage.IdempotencyKey"/>, when one message was acted on and it carries one.</summary>
    public string? IdempotencyKey { get; init; }

    /// <summary>For <see cref="DashboardAuditAction.ViewPayload"/>: whether personal data was shown unmasked.</summary>
    public bool PersonalDataShown { get; init; }
}

/// <summary>
/// Receives every audited dashboard action. Register an implementation that writes to the host's
/// audit store; several may be registered. The dashboard also writes each action to the log.
/// </summary>
/// <remarks>
/// It is called after the action has been carried out. If it throws, the request fails with a
/// 500 and the log line is the only record, so make it dependable.
/// </remarks>
public interface IWorkQueuesDashboardAudit
{
    /// <summary>Records one action.</summary>
    /// <param name="entry">Who, when, what and why.</param>
    /// <param name="cancellationToken">Cancelled when the request is aborted.</param>
    Task RecordAsync(DashboardAuditEntry entry, CancellationToken cancellationToken);
}
