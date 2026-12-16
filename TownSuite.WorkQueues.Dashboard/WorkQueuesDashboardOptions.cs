using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json.Nodes;

namespace TownSuite.WorkQueues.Dashboard;

/// <summary>One queue store the dashboard shows: a tenant and the bus that reads its queue.</summary>
/// <param name="Tenant">The name shown for the tenant, also used in the dashboard's URLs. Unique per dashboard.</param>
/// <param name="Bus">A bus on the tenant's queue store. Every built-in bus works; it must implement <see cref="IMessageBusAdmin"/>.</param>
public sealed record DashboardQueue(string Tenant, IMessageBus Bus);

/// <summary>Settings for the dashboard registered by <c>AddWorkQueuesDashboard</c>.</summary>
public sealed class WorkQueuesDashboardOptions
{
    private readonly ConcurrentDictionary<string, Type> _messageTypes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Func<JsonNode?, JsonNode?>> _redactors = new(StringComparer.Ordinal);

    /// <summary>
    /// Returns the queues to show. Read on every request, so tenants added later appear without a
    /// restart. Required. A host with one queue uses <see cref="UseQueues(DashboardQueue[])"/>.
    /// </summary>
    public Func<IServiceProvider, CancellationToken, ValueTask<IReadOnlyList<DashboardQueue>>>? Queues { get; set; }

    /// <summary>
    /// Authorization policy a viewer needs to see payload values. <see langword="null"/> (the
    /// default) shows field names only to everyone. Every view of payload values is audited.
    /// </summary>
    public string? PayloadPolicy { get; set; }

    /// <summary>
    /// Authorization policy a viewer needs, on top of <see cref="PayloadPolicy"/>, to see
    /// properties marked <see cref="PersonalDataAttribute"/>. <see langword="null"/> (the default)
    /// masks them for everyone.
    /// </summary>
    public string? PersonalDataPolicy { get; set; }

    /// <summary>
    /// Returns the id recorded in the audit for the signed-in user. Defaults to the name
    /// identifier claim, then <c>sub</c>, then the identity's name.
    /// </summary>
    public Func<ClaimsPrincipal, string> UserId { get; set; } = DefaultUserId;

    /// <summary>The heading shown on the page.</summary>
    public string Title { get; set; } = "Work queues";

    /// <summary>Dead-lettered messages listed per page. Between 1 and 500.</summary>
    public int PageSize { get; set; } = 50;

    /// <summary>Shows the same queues on every request.</summary>
    public WorkQueuesDashboardOptions UseQueues(params DashboardQueue[] queues)
    {
        ArgumentNullException.ThrowIfNull(queues);
        Queues = (_, _) => ValueTask.FromResult<IReadOnlyList<DashboardQueue>>(queues);
        return this;
    }

    /// <summary>Resolves the queues from the container on every request.</summary>
    public WorkQueuesDashboardOptions UseQueues(Func<IServiceProvider, IEnumerable<DashboardQueue>> queues)
    {
        ArgumentNullException.ThrowIfNull(queues);
        Queues = (sp, _) => ValueTask.FromResult<IReadOnlyList<DashboardQueue>>(queues(sp).ToArray());
        return this;
    }

    /// <summary>
    /// Tells the dashboard the type behind a channel, so it knows which properties are marked
    /// <see cref="PersonalDataAttribute"/>. Without it the type is looked up by name in the loaded
    /// assemblies; a channel whose type is not found shows field names only.
    /// </summary>
    public WorkQueuesDashboardOptions AddMessageType<T>() => AddMessageType(typeof(T));

    /// <inheritdoc cref="AddMessageType{T}"/>
    public WorkQueuesDashboardOptions AddMessageType(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (type.FullName is { } channel) _messageTypes[channel] = type;
        return this;
    }

    /// <summary>Registers every public, concrete type in <paramref name="assembly"/> whose namespace ends with <c>.Messages</c>.</summary>
    public WorkQueuesDashboardOptions AddMessageTypes(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        foreach (var type in assembly.GetExportedTypes())
            if (type is { IsClass: true, IsAbstract: false, Namespace: { } ns } && ns.EndsWith(".Messages", StringComparison.Ordinal))
                AddMessageType(type);
        return this;
    }

    /// <summary>
    /// Adds a redactor for one channel. It runs on the payload after the built-in masking, whenever
    /// payload values are shown, and returns what to show. Use it for payloads the attribute cannot
    /// describe, such as a free-text field that may hold personal data.
    /// </summary>
    /// <param name="channel">The channel name (the message type's full name).</param>
    /// <param name="redactor">Receives the payload and returns the payload to show.</param>
    public WorkQueuesDashboardOptions Redact(string channel, Func<JsonNode?, JsonNode?> redactor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        ArgumentNullException.ThrowIfNull(redactor);
        _redactors[channel] = redactor;
        return this;
    }

    internal Func<JsonNode?, JsonNode?>? RedactorFor(string channel) =>
        _redactors.TryGetValue(channel, out var redactor) ? redactor : null;

    // Registered types first, then a type of that full name in any loaded assembly.
    internal Type? MessageTypeFor(string channel)
    {
        if (_messageTypes.TryGetValue(channel, out var known)) return known;

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic) continue;
            Type? type;
            try { type = assembly.GetType(channel, throwOnError: false); }
            catch (Exception) { continue; }
            if (type != null)
            {
                _messageTypes[channel] = type;
                return type;
            }
        }
        return null;
    }

    private static string DefaultUserId(ClaimsPrincipal user) =>
        user.FindFirst(ClaimTypes.NameIdentifier)?.Value
        ?? user.FindFirst("sub")?.Value
        ?? user.Identity?.Name
        ?? "unknown";
}
