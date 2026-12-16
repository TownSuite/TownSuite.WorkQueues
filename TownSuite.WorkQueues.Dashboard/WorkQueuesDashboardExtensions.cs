using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace TownSuite.WorkQueues.Dashboard;

/// <summary>Registration and routing for the work queues dashboard.</summary>
public static class WorkQueuesDashboardExtensions
{
    /// <summary>
    /// Registers the dashboard's settings. <see cref="WorkQueuesDashboardOptions.Queues"/> must be
    /// set. Register an <see cref="IWorkQueuesDashboardAudit"/> as well, to record actions in the
    /// host's audit store.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Sets the queues to show, the payload policies and message types.</param>
    public static IServiceCollection AddWorkQueuesDashboard(this IServiceCollection services,
        Action<WorkQueuesDashboardOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddAuthorization();
        services.AddOptions<WorkQueuesDashboardOptions>()
            .Configure(configure)
            .Validate(o => o.Queues != null, "WorkQueuesDashboardOptions.Queues must be set (see UseQueues).")
            .Validate(o => o.PageSize is >= 1 and <= 500, "WorkQueuesDashboardOptions.PageSize must be between 1 and 500.");
        return services;
    }

    /// <summary>
    /// Mounts the dashboard page and its API under <paramref name="pattern"/>. Every route requires
    /// <paramref name="policy"/>; there is no anonymous access. The host supplies authentication
    /// (a cookie sign-in for browser use) and defines the policy.
    /// </summary>
    /// <param name="endpoints">The application's endpoint route builder.</param>
    /// <param name="pattern">The mount path, for example <c>/admin/queues</c>.</param>
    /// <param name="policy">The name of the authorization policy every dashboard request must meet.</param>
    /// <returns>The route group, for further conventions such as rate limiting.</returns>
    public static RouteGroupBuilder MapWorkQueuesDashboard(this IEndpointRouteBuilder endpoints, string pattern, string policy)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        ArgumentException.ThrowIfNullOrWhiteSpace(policy);

        var group = endpoints.MapGroup(pattern).RequireAuthorization(policy);
        DashboardEndpoints.Map(group);
        return group;
    }
}
