namespace TownSuite.WorkQueues;

/// <summary>
/// The fields every queued message carries, so a consumer can deduplicate it, run it for the
/// right tenant and user, and report its outcome. Implement it on each message type.
/// </summary>
/// <remarks>
/// <see cref="ConsumeContext{T}.MessageId"/> is not the idempotency key: it identifies one
/// publish. Two publishes of the same request have different message ids and the same
/// <see cref="IdempotencyKey"/>.
/// </remarks>
public interface IQueuedMessage
{
    /// <summary>
    /// Supplied by the original caller and reused when the caller retries. At most 100 characters.
    /// Delivery is at least once, so the consumer claims this key in the same transaction as its
    /// own work; the bus does not do it.
    /// </summary>
    string IdempotencyKey { get; }

    /// <summary>The tenant the work belongs to.</summary>
    string TenantCode { get; }

    /// <summary>The id of the user who submitted the work. An id, not a name or an email address.</summary>
    string SubmittedBy { get; }

    /// <summary>The id the caller uses to read the outcome. Created once, when the work is accepted.</summary>
    Guid OperationId { get; }
}
