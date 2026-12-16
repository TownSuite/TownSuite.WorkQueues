using System.Text.Json.Nodes;

namespace TownSuite.WorkQueues.Dashboard;

// The shapes the dashboard API returns. Serialised with the web defaults (camelCase).

internal sealed record TenantDto(string Tenant);

internal sealed record ChannelDto(string Channel, long Pending, double? OldestReadyAgeSeconds, long DeadLettered,
    long PendingFaults);

internal sealed record TenantChannelsDto(string Tenant, DateTimeOffset CapturedAt, IReadOnlyList<ChannelDto> Channels);

// The list carries no payload and no exception message: only the fields every message has.
internal record DeadLetterDto
{
    public required Guid MessageId { get; init; }
    public required DateTimeOffset SentTime { get; init; }
    public required DateTimeOffset FailedAt { get; init; }
    public required int AttemptCount { get; init; }
    public string? ExceptionType { get; init; }
    public bool NonRetryable { get; init; }
    public bool Expired { get; init; }
    public bool FaultDelivered { get; init; }
    public string? OperationId { get; init; }
    public string? IdempotencyKey { get; init; }
    public string? TenantCode { get; init; }
    public string? SubmittedBy { get; init; }
}

internal sealed record DeadLetterPageDto(string Tenant, string Channel, int Skip, int Take, long Total,
    IReadOnlyList<DeadLetterDto> Messages);

internal sealed record DeadLetterDetailDto : DeadLetterDto
{
    public required string Channel { get; init; }
    public string? ExceptionMessage { get; init; }
    public string? StackTrace { get; init; }
    public JsonNode? Payload { get; init; }

    /// <summary>"fieldNames", "values" (personal data masked) or "full".</summary>
    public required string PayloadView { get; init; }
}

internal sealed record ReasonRequest(string? Reason);

internal sealed record ActionResultDto(int Count, IReadOnlyList<Guid> MessageIds);
