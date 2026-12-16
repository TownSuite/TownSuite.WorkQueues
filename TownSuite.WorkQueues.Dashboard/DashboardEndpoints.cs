using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace TownSuite.WorkQueues.Dashboard;

internal static class DashboardEndpoints
{
    /// <summary>
    /// Every POST must carry this header. A browser does not let another site send it without a
    /// CORS preflight, so a signed-in user's cookie cannot be used from a page on another origin.
    /// </summary>
    public const string RequestHeader = "X-WorkQueues-Dashboard";

    private const int MaxReasonLength = 500;

    private static readonly Lazy<string> PageTemplate = new(() =>
    {
        using var stream = typeof(DashboardEndpoints).Assembly
            .GetManifestResourceStream("TownSuite.WorkQueues.Dashboard.dashboard.html")
            ?? throw new InvalidOperationException("The dashboard page is missing from the assembly.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/", Page).ExcludeFromDescription();

        var api = group.MapGroup("/api");
        api.MapGet("/tenants", Tenants);
        api.MapGet("/tenants/{tenant}/channels", Channels);

        var channel = api.MapGroup("/tenants/{tenant}/channels/{channel}/dead-letters");
        channel.MapGet("/", DeadLetters);
        channel.MapGet("/{messageId:guid}", DeadLetter);
        channel.MapPost("/replay", ReplayAll).AddEndpointFilter(RequireHeader);
        channel.MapPost("/discard-expired", DiscardExpired).AddEndpointFilter(RequireHeader);
        channel.MapPost("/{messageId:guid}/replay", Replay).AddEndpointFilter(RequireHeader);
        channel.MapPost("/{messageId:guid}/discard", Discard).AddEndpointFilter(RequireHeader);
    }

    private static async ValueTask<object?> RequireHeader(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        context.HttpContext.Request.Headers.ContainsKey(RequestHeader)
            ? await next(context)
            : Results.Problem($"The {RequestHeader} header is required.", statusCode: StatusCodes.Status400BadRequest);

    // ── Page ────────────────────────────────────────────────────────────────

    private static IResult Page(HttpContext http, IOptions<WorkQueuesDashboardOptions> options)
    {
        var nonce = Convert.ToBase64String(Guid.NewGuid().ToByteArray());
        var headers = http.Response.Headers;
        headers.ContentSecurityPolicy =
            $"default-src 'none'; script-src 'nonce-{nonce}'; style-src 'nonce-{nonce}'; connect-src 'self'; " +
            "base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers.CacheControl = "no-store";
        headers["Referrer-Policy"] = "no-referrer";

        var html = PageTemplate.Value
            .Replace("{{nonce}}", nonce)
            .Replace("{{title}}", System.Net.WebUtility.HtmlEncode(options.Value.Title))
            .Replace("{{header}}", RequestHeader);
        return Results.Content(html, "text/html; charset=utf-8");
    }

    // ── Queries ─────────────────────────────────────────────────────────────

    private static async Task<IResult> Tenants(HttpContext http, IOptions<WorkQueuesDashboardOptions> options,
        CancellationToken cancellationToken)
    {
        NoStore(http);
        var queues = await options.Value.Queues!(http.RequestServices, cancellationToken);
        return Results.Ok(queues.Select(q => new TenantDto(q.Tenant)).OrderBy(t => t.Tenant, StringComparer.OrdinalIgnoreCase));
    }

    private static async Task<IResult> Channels(string tenant, HttpContext http, IOptions<WorkQueuesDashboardOptions> options,
        CancellationToken cancellationToken)
    {
        NoStore(http);
        var (admin, problem) = await ResolveAsync(tenant, http, options.Value, cancellationToken);
        if (admin == null) return problem!;

        var channels = new List<ChannelDto>();
        foreach (var channel in await admin.GetChannels(cancellationToken))
        {
            var stats = await admin.GetQueueStatistics(channel, cancellationToken);
            channels.Add(new ChannelDto(channel, stats.PendingCount, stats.OldestReadyAge?.TotalSeconds,
                stats.DeadLetteredCount, stats.PendingFaultCount));
        }
        return Results.Ok(new TenantChannelsDto(tenant, DateTimeOffset.UtcNow, channels));
    }

    private static async Task<IResult> DeadLetters(string tenant, string channel, int? skip, HttpContext http,
        IOptions<WorkQueuesDashboardOptions> options, CancellationToken cancellationToken)
    {
        NoStore(http);
        var (admin, problem) = await ResolveAsync(tenant, http, options.Value, cancellationToken);
        if (admin == null) return problem!;

        int offset = Math.Max(0, skip ?? 0);
        int take = options.Value.PageSize;
        var stats = await admin.GetQueueStatistics(channel, cancellationToken);
        var messages = await admin.GetDeadLettered(channel, offset, take, cancellationToken);
        return Results.Ok(new DeadLetterPageDto(tenant, channel, offset, take, stats.DeadLetteredCount,
            messages.Select(ToListItem).ToArray()));
    }

    private static async Task<IResult> DeadLetter(string tenant, string channel, Guid messageId, HttpContext http,
        IOptions<WorkQueuesDashboardOptions> options, IAuthorizationService authorization, CancellationToken cancellationToken)
    {
        NoStore(http);
        var (admin, problem) = await ResolveAsync(tenant, http, options.Value, cancellationToken);
        if (admin == null) return problem!;

        var message = await admin.FindDeadLettered(channel, messageId, cancellationToken);
        if (message == null) return NotDeadLettered(messageId);

        var view = await PayloadViewFor(http.User, options.Value, authorization);
        var payload = PayloadRedactor.Redact(message.Payload, options.Value.MessageTypeFor(channel), view);
        if (view != PayloadView.FieldNames && options.Value.RedactorFor(channel) is { } redactor)
            payload = redactor(payload);

        if (view != PayloadView.FieldNames)
            await AuditAsync(http, options.Value, Entry(DashboardAuditAction.ViewPayload, tenant, message) with
            {
                Count = 1,
                PersonalDataShown = view == PayloadView.Full
            }, cancellationToken);

        var item = ToListItem(message);
        return Results.Ok(new DeadLetterDetailDto
        {
            MessageId        = item.MessageId,
            SentTime         = item.SentTime,
            FailedAt         = item.FailedAt,
            AttemptCount     = item.AttemptCount,
            ExceptionType    = item.ExceptionType,
            NonRetryable     = item.NonRetryable,
            Expired          = item.Expired,
            FaultDelivered   = item.FaultDelivered,
            OperationId      = item.OperationId,
            IdempotencyKey   = item.IdempotencyKey,
            TenantCode       = item.TenantCode,
            SubmittedBy      = item.SubmittedBy,
            Channel          = channel,
            ExceptionMessage = message.ExceptionMessage,
            StackTrace       = message.StackTrace,
            Payload          = payload,
            PayloadView      = view switch
            {
                PayloadView.Full   => "full",
                PayloadView.Values => "values",
                _                  => "fieldNames"
            }
        });
    }

    // ── Actions ─────────────────────────────────────────────────────────────

    private static async Task<IResult> Replay(string tenant, string channel, Guid messageId, HttpContext http,
        IOptions<WorkQueuesDashboardOptions> options, CancellationToken cancellationToken)
    {
        var (admin, problem) = await ResolveAsync(tenant, http, options.Value, cancellationToken);
        if (admin == null) return problem!;

        var message = await admin.FindDeadLettered(channel, messageId, cancellationToken);
        if (message == null || !await admin.ReplayDeadLettered(channel, messageId, cancellationToken))
            return NotDeadLettered(messageId);

        await AuditAsync(http, options.Value, Entry(DashboardAuditAction.Replay, tenant, message) with { Count = 1 },
            cancellationToken);
        return Results.Ok(new ActionResultDto(1, new[] { messageId }));
    }

    private static async Task<IResult> ReplayAll(string tenant, string channel, HttpContext http,
        IOptions<WorkQueuesDashboardOptions> options, CancellationToken cancellationToken)
    {
        var (admin, problem) = await ResolveAsync(tenant, http, options.Value, cancellationToken);
        if (admin == null) return problem!;

        int replayed = await admin.ReplayDeadLettered(channel, cancellationToken);
        if (replayed > 0)
            await AuditAsync(http, options.Value, Entry(DashboardAuditAction.ReplayAll, tenant, channel) with { Count = replayed },
                cancellationToken);
        return Results.Ok(new ActionResultDto(replayed, Array.Empty<Guid>()));
    }

    private static async Task<IResult> Discard(string tenant, string channel, Guid messageId, ReasonRequest? body,
        HttpContext http, IOptions<WorkQueuesDashboardOptions> options, CancellationToken cancellationToken)
    {
        if (ReasonProblem(body, out var reason) is { } invalid) return invalid;
        var (admin, problem) = await ResolveAsync(tenant, http, options.Value, cancellationToken);
        if (admin == null) return problem!;

        var message = await admin.FindDeadLettered(channel, messageId, cancellationToken);
        if (message == null || !await admin.DiscardDeadLettered(channel, messageId, cancellationToken))
            return NotDeadLettered(messageId);

        await AuditAsync(http, options.Value,
            Entry(DashboardAuditAction.Discard, tenant, message) with { Count = 1, Reason = reason }, cancellationToken);
        return Results.Ok(new ActionResultDto(1, new[] { messageId }));
    }

    private static async Task<IResult> DiscardExpired(string tenant, string channel, ReasonRequest? body, HttpContext http,
        IOptions<WorkQueuesDashboardOptions> options, CancellationToken cancellationToken)
    {
        if (ReasonProblem(body, out var reason) is { } invalid) return invalid;
        var (admin, problem) = await ResolveAsync(tenant, http, options.Value, cancellationToken);
        if (admin == null) return problem!;

        var discarded = await admin.DiscardExpiredDeadLettered(channel, cancellationToken);
        if (discarded.Count > 0)
            await AuditAsync(http, options.Value, Entry(DashboardAuditAction.DiscardExpired, tenant, channel) with
            {
                MessageIds = discarded,
                Count = discarded.Count,
                Reason = reason
            }, cancellationToken);
        return Results.Ok(new ActionResultDto(discarded.Count, discarded));
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static async Task<(IMessageBusAdmin? Admin, IResult? Problem)> ResolveAsync(string tenant, HttpContext http,
        WorkQueuesDashboardOptions options, CancellationToken cancellationToken)
    {
        var queues = await options.Queues!(http.RequestServices, cancellationToken);
        var queue = queues.FirstOrDefault(q => string.Equals(q.Tenant, tenant, StringComparison.Ordinal));
        if (queue == null)
            return (null, Results.Problem($"Tenant '{tenant}' is not shown on this dashboard.", statusCode: StatusCodes.Status404NotFound));

        return queue.Bus is IMessageBusAdmin admin
            ? (admin, null)
            : (null, Results.Problem($"{queue.Bus.GetType().Name} does not implement IMessageBusAdmin.",
                statusCode: StatusCodes.Status501NotImplemented));
    }

    private static async Task<PayloadView> PayloadViewFor(ClaimsPrincipal user, WorkQueuesDashboardOptions options,
        IAuthorizationService authorization)
    {
        if (options.PayloadPolicy == null || !(await authorization.AuthorizeAsync(user, options.PayloadPolicy)).Succeeded)
            return PayloadView.FieldNames;

        return options.PersonalDataPolicy != null && (await authorization.AuthorizeAsync(user, options.PersonalDataPolicy)).Succeeded
            ? PayloadView.Full
            : PayloadView.Values;
    }

    private static DeadLetterDto ToListItem(DeadLetteredMessage message) => new()
    {
        MessageId      = message.MessageId,
        SentTime       = message.SentTime,
        FailedAt       = message.FailedAt,
        AttemptCount   = message.AttemptCount,
        ExceptionType  = message.ExceptionType,
        NonRetryable   = message.NonRetryable,
        Expired        = message.Expired,
        FaultDelivered = message.FaultDelivered,
        OperationId    = PayloadRedactor.TopLevelValue(message.Payload, nameof(IQueuedMessage.OperationId)),
        IdempotencyKey = PayloadRedactor.TopLevelValue(message.Payload, nameof(IQueuedMessage.IdempotencyKey)),
        TenantCode     = PayloadRedactor.TopLevelValue(message.Payload, nameof(IQueuedMessage.TenantCode)),
        SubmittedBy    = PayloadRedactor.TopLevelValue(message.Payload, nameof(IQueuedMessage.SubmittedBy))
    };

    private static DashboardAuditEntry Entry(DashboardAuditAction action, string tenant, string channel) => new()
    {
        Action  = action,
        UserId  = string.Empty,
        At      = DateTimeOffset.UtcNow,
        Tenant  = tenant,
        Channel = channel
    };

    private static DashboardAuditEntry Entry(DashboardAuditAction action, string tenant, DeadLetteredMessage message) =>
        Entry(action, tenant, message.Channel) with
        {
            MessageIds     = new[] { message.MessageId },
            OperationId    = Guid.TryParse(PayloadRedactor.TopLevelValue(message.Payload, nameof(IQueuedMessage.OperationId)), out var id) ? id : null,
            IdempotencyKey = PayloadRedactor.TopLevelValue(message.Payload, nameof(IQueuedMessage.IdempotencyKey))
        };

    // Logs the action, then hands it to every registered audit sink.
    private static async Task AuditAsync(HttpContext http, WorkQueuesDashboardOptions options, DashboardAuditEntry entry,
        CancellationToken cancellationToken)
    {
        entry = entry with { UserId = options.UserId(http.User) };

        var logger = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("TownSuite.WorkQueues.Dashboard");
        logger.LogInformation(
            "Work queues dashboard: {Action} by {UserId} on tenant {Tenant}, channel {Channel}; {Count} message(s) {MessageIds}; reason: {Reason}",
            entry.Action, entry.UserId, entry.Tenant, entry.Channel, entry.Count, string.Join(",", entry.MessageIds), entry.Reason);

        // The action has already happened, so the record is not abandoned if the caller disconnects.
        foreach (var audit in http.RequestServices.GetServices<IWorkQueuesDashboardAudit>())
            await audit.RecordAsync(entry, CancellationToken.None);
    }

    private static IResult? ReasonProblem(ReasonRequest? body, out string reason)
    {
        reason = body?.Reason?.Trim() ?? string.Empty;
        if (reason.Length == 0)
            return Results.Problem("A reason is required to discard a message.", statusCode: StatusCodes.Status400BadRequest);
        if (reason.Length > MaxReasonLength)
            return Results.Problem($"The reason must be {MaxReasonLength} characters or fewer.", statusCode: StatusCodes.Status400BadRequest);
        return null;
    }

    private static IResult NotDeadLettered(Guid messageId) =>
        Results.Problem($"Message {messageId} is not dead-lettered on this channel. It may have been replayed or discarded already.",
            statusCode: StatusCodes.Status404NotFound);

    private static void NoStore(HttpContext http) => http.Response.Headers.CacheControl = "no-store";
}
