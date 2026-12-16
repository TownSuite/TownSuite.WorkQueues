using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TownSuite.WorkQueues.Sqlite;

namespace TownSuite.WorkQueues.Dashboard.Testing;

/// <summary>
/// A test host with the dashboard mounted at <c>/admin/queues</c> over one SQLite bus, shown as
/// tenant "town-a". The bus dead-letters on the first failure.
/// </summary>
internal sealed class DashboardHost : IAsyncDisposable
{
    public const string Tenant = "town-a";
    public const string Root = "/admin/queues";
    public const string AdminRole = "queue-admin";
    public const string PayloadRole = "queue-payload";
    public const string PersonalRole = "queue-personal";

    private readonly string _path;
    private readonly WebApplication _app;

    public SqliteMessageBus Bus { get; }
    public InvoiceConsumer Consumer { get; } = new();
    public ConcurrentQueue<DashboardAuditEntry> Audit { get; } = new();
    public static string Channel => typeof(PostMiscInvoice).FullName!;

    private DashboardHost(string path, WebApplication app, SqliteMessageBus bus)
    {
        _path = path;
        _app = app;
        Bus = bus;
        Bus.Subscribe(Consumer);
    }

    public static async Task<DashboardHost> StartAsync(Action<WorkQueuesDashboardOptions>? configure = null)
    {
        var path = Path.Combine(Path.GetTempPath(), $"wq-dashboard-{Guid.NewGuid()}.db");
        var options = new SqliteTransportOptions
        {
            ConnectionString = $"Data Source={path}", ContinuousPolling = true, MaxBatchSize = 10,
            MaxWaitTime = TimeSpan.FromMilliseconds(50), MaxRetries = 1
        };
        var migrationServices = new ServiceCollection().AddSingleton(options).AddLogging().BuildServiceProvider();
        await new SqliteMigrationHostedService(migrationServices,
            migrationServices.GetRequiredService<ILogger<SqliteMigrationHostedService>>()).StartAsync(CancellationToken.None);
        var bus = new SqliteMessageBus(options, NullLogger<SqliteMessageBus>.Instance);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddAuthentication(TestAuth.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuth>(TestAuth.SchemeName, null);
        builder.Services.AddAuthorization(o =>
        {
            o.AddPolicy("QueueAdmin", p => p.RequireRole(AdminRole));
            o.AddPolicy("QueuePayload", p => p.RequireRole(PayloadRole));
            o.AddPolicy("QueuePersonal", p => p.RequireRole(PersonalRole));
        });

        DashboardHost? host = null;
        builder.Services.AddSingleton<IWorkQueuesDashboardAudit>(new RecordingAudit(entry => host!.Audit.Enqueue(entry)));
        builder.Services.AddWorkQueuesDashboard(o =>
        {
            o.UseQueues(new DashboardQueue(Tenant, bus));
            o.PayloadPolicy = "QueuePayload";
            o.PersonalDataPolicy = "QueuePersonal";
            configure?.Invoke(o);
        });

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapWorkQueuesDashboard(Root, "QueueAdmin");
        await app.StartAsync();

        host = new DashboardHost(path, app, bus);
        return host;
    }

    /// <summary>A client signed in as <paramref name="user"/> with <paramref name="roles"/>; no user means anonymous.</summary>
    public HttpClient Client(string? user = "sam", params string[] roles)
    {
        var client = _app.GetTestClient();
        if (user != null)
            client.DefaultRequestHeaders.Add(TestAuth.Header, $"{user};{string.Join(',', roles)}");
        return client;
    }

    public HttpClient Admin(params string[] extraRoles) => Client("sam", extraRoles.Prepend(AdminRole).ToArray());

    /// <summary>Publishes an invoice and waits until it is dead-lettered.</summary>
    public async Task<Guid> DeadLetterAsync(PostMiscInvoice? message = null, PublishOptions? options = null)
    {
        Consumer.Failing = true;
        long before = (await Bus.GetQueueStatistics<PostMiscInvoice>()).DeadLetteredCount;
        var id = await Bus.Publish(message ?? PostMiscInvoice.Sample(), options ?? new PublishOptions());
        await WaitFor(async () => (await Bus.GetQueueStatistics<PostMiscInvoice>()).DeadLetteredCount == before + 1);
        return id;
    }

    public static async Task WaitFor(Func<Task<bool>> predicate, int timeoutMs = 10000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!await predicate())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("Timed out waiting for the queue.");
            await Task.Delay(25);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await Bus.DisposeAsync();
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _path, _path + "-wal", _path + "-shm" })
            if (File.Exists(f)) File.Delete(f);
    }

    private sealed class RecordingAudit(Action<DashboardAuditEntry> record) : IWorkQueuesDashboardAudit
    {
        public Task RecordAsync(DashboardAuditEntry entry, CancellationToken cancellationToken)
        {
            record(entry);
            return Task.CompletedTask;
        }
    }
}

/// <summary>Signs a request in from a test header: <c>name;role1,role2</c>.</summary>
internal sealed class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Test";
    public const string Header = "X-Test-User";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(Header, out var value)) return Task.FromResult(AuthenticateResult.NoResult());

        var parts = value.ToString().Split(';');
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, parts[0]) };
        if (parts.Length > 1)
            claims.AddRange(parts[1].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(r => new Claim(ClaimTypes.Role, r)));

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }
}

/// <summary>A message shaped like the conventions ask: the required fields, and personal data marked.</summary>
public sealed record PostMiscInvoice : IQueuedMessage
{
    public required string IdempotencyKey { get; init; }
    public required string TenantCode { get; init; }
    public required string SubmittedBy { get; init; }
    public required Guid OperationId { get; init; }

    public required string CustomerCode { get; init; }
    [PersonalData] public string? CustomerName { get; init; }
    public decimal Amount { get; init; }
    public List<InvoiceLine> Lines { get; init; } = new();

    public static PostMiscInvoice Sample(string customerName = "Jane Citizen") => new()
    {
        IdempotencyKey = $"key-{Guid.NewGuid():N}",
        TenantCode     = "TOWNA",
        SubmittedBy    = "user-42",
        OperationId    = Guid.NewGuid(),
        CustomerCode   = "C1001",
        CustomerName   = customerName,
        Amount         = 125.50m,
        Lines          = { new InvoiceLine("Dog licence", 25.50m, "Deliver to 12 Harbour Road") }
    };
}

public sealed record InvoiceLine(string Description, decimal Amount, [PersonalData] string? Note);

internal sealed class InvoiceConsumer : IConsumer<PostMiscInvoice>
{
    private readonly ConcurrentQueue<Guid> _processed = new();

    public volatile bool Failing = true;
    public IReadOnlyCollection<Guid> Processed => _processed;

    public Task Consume(ConsumeContext<PostMiscInvoice> context)
    {
        if (Failing) throw new InvalidOperationException("Customer C1001 not found");
        _processed.Enqueue(context.Message.OperationId);
        return Task.CompletedTask;
    }
}
