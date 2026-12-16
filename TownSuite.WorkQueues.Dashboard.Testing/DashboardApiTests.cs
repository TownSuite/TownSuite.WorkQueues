using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace TownSuite.WorkQueues.Dashboard.Testing;

/// <summary>The dashboard's page and API over a real (SQLite) bus: access, redaction, actions and audit.</summary>
[TestFixture]
public class DashboardApiTests
{
    private static string DeadLetters => $"{DashboardHost.Root}/api/tenants/{DashboardHost.Tenant}/channels/{Uri.EscapeDataString(DashboardHost.Channel)}/dead-letters";

    private static HttpRequestMessage Post(string url, object? body = null, bool withHeader = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body ?? new { }) };
        if (withHeader) request.Headers.Add("X-WorkQueues-Dashboard", "1");
        return request;
    }

    // ── Access ────────────────────────────────────────────────────────────────

    [Test]
    public async Task EveryRoute_RequiresTheDashboardPolicy()
    {
        await using var host = await DashboardHost.StartAsync();
        var messageId = await host.DeadLetterAsync();

        string[] gets = { DashboardHost.Root, $"{DashboardHost.Root}/api/tenants",
            $"{DashboardHost.Root}/api/tenants/{DashboardHost.Tenant}/channels", DeadLetters, $"{DeadLetters}/{messageId}" };

        foreach (var url in gets)
        {
            Assert.That((await host.Client(user: null).GetAsync(url)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), url);
            Assert.That((await host.Client("pat", DashboardHost.PayloadRole).GetAsync(url)).StatusCode,
                Is.EqualTo(HttpStatusCode.Forbidden), $"{url}: the payload role alone does not open the dashboard.");
            Assert.That((await host.Admin().GetAsync(url)).StatusCode, Is.EqualTo(HttpStatusCode.OK), url);
        }

        string[] posts = { $"{DeadLetters}/replay", $"{DeadLetters}/discard-expired",
            $"{DeadLetters}/{messageId}/replay", $"{DeadLetters}/{messageId}/discard" };
        foreach (var url in posts)
        {
            Assert.That((await host.Client(user: null).SendAsync(Post(url, new { reason = "x" }))).StatusCode,
                Is.EqualTo(HttpStatusCode.Unauthorized), url);
            Assert.That((await host.Client("pat").SendAsync(Post(url, new { reason = "x" }))).StatusCode,
                Is.EqualTo(HttpStatusCode.Forbidden), url);
        }

        Assert.That((await host.Bus.GetQueueStatistics<PostMiscInvoice>()).DeadLetteredCount, Is.EqualTo(1),
            "A refused request changes nothing.");
        Assert.That(host.Audit, Is.Empty);
    }

    [Test]
    public async Task Page_IsServedWithARestrictiveContentSecurityPolicy()
    {
        await using var host = await DashboardHost.StartAsync(o => o.Title = "Queues <test>");

        var response = await host.Admin().GetAsync(DashboardHost.Root);
        var html = await response.Content.ReadAsStringAsync();
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();

        Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo("text/html"));
        Assert.That(csp, Does.Contain("default-src 'none'").And.Contain("frame-ancestors 'none'").And.Not.Contain("unsafe-inline"));
        var nonce = csp.Split("'nonce-")[1].Split('\'')[0];
        Assert.That(html, Does.Contain($"<script nonce=\"{nonce}\">").And.Contain($"<style nonce=\"{nonce}\">"));
        Assert.That(html, Does.Contain("Queues &lt;test&gt;").And.Not.Contain("{{"), "The title is encoded and no placeholder is left.");
        Assert.That(response.Headers.GetValues("X-Frame-Options").Single(), Is.EqualTo("DENY"));
    }

    [Test]
    public async Task UnknownTenant_IsNotFound()
    {
        await using var host = await DashboardHost.StartAsync();
        var response = await host.Admin().GetAsync($"{DashboardHost.Root}/api/tenants/town-z/channels");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    // ── Views ─────────────────────────────────────────────────────────────────

    [Test]
    public async Task Channels_ShowCountsPerChannel()
    {
        await using var host = await DashboardHost.StartAsync();
        await host.DeadLetterAsync();
        await host.DeadLetterAsync();

        var tenants = await host.Admin().GetFromJsonAsync<JsonElement>($"{DashboardHost.Root}/api/tenants");
        Assert.That(tenants[0].GetProperty("tenant").GetString(), Is.EqualTo(DashboardHost.Tenant));

        var data = await host.Admin().GetFromJsonAsync<JsonElement>($"{DashboardHost.Root}/api/tenants/{DashboardHost.Tenant}/channels");
        var channel = data.GetProperty("channels").EnumerateArray().Single();
        Assert.That(channel.GetProperty("channel").GetString(), Is.EqualTo(DashboardHost.Channel));
        Assert.That(channel.GetProperty("deadLettered").GetInt64(), Is.EqualTo(2));
        Assert.That(channel.GetProperty("pending").GetInt64(), Is.Zero);
    }

    [Test]
    public async Task List_ShowsTheRequiredFields_AndNoPayloadOrErrorText()
    {
        await using var host = await DashboardHost.StartAsync();
        var invoice = PostMiscInvoice.Sample();
        var messageId = await host.DeadLetterAsync(invoice);

        var json = await host.Admin(DashboardHost.PayloadRole, DashboardHost.PersonalRole).GetStringAsync(DeadLetters);
        var page = JsonDocument.Parse(json).RootElement;
        var item = page.GetProperty("messages").EnumerateArray().Single();

        Assert.That(page.GetProperty("total").GetInt64(), Is.EqualTo(1));
        Assert.That(item.GetProperty("messageId").GetGuid(), Is.EqualTo(messageId));
        Assert.That(item.GetProperty("operationId").GetGuid(), Is.EqualTo(invoice.OperationId));
        Assert.That(item.GetProperty("idempotencyKey").GetString(), Is.EqualTo(invoice.IdempotencyKey));
        Assert.That(item.GetProperty("tenantCode").GetString(), Is.EqualTo("TOWNA"));
        Assert.That(item.GetProperty("submittedBy").GetString(), Is.EqualTo("user-42"));
        Assert.That(item.GetProperty("attemptCount").GetInt32(), Is.EqualTo(1));
        Assert.That(item.GetProperty("exceptionType").GetString(), Is.EqualTo(typeof(InvalidOperationException).FullName));
        Assert.That(json, Does.Not.Contain("Jane").And.Not.Contain("C1001").And.Not.Contain("payload"),
            "The list never carries payload values or the exception message, whatever the viewer may see.");
        Assert.That(host.Audit, Is.Empty, "Listing is not a payload view.");
    }

    [Test]
    public async Task Detail_WithoutThePayloadPolicy_ShowsFieldNamesOnly()
    {
        await using var host = await DashboardHost.StartAsync();
        var messageId = await host.DeadLetterAsync();

        var json = await host.Admin().GetStringAsync($"{DeadLetters}/{messageId}");
        var detail = JsonDocument.Parse(json).RootElement;
        var payload = detail.GetProperty("payload");

        Assert.That(detail.GetProperty("payloadView").GetString(), Is.EqualTo("fieldNames"));
        Assert.That(payload.GetProperty("CustomerCode").GetString(), Is.EqualTo("•••"));
        Assert.That(payload.GetProperty("Amount").GetString(), Is.EqualTo("•••"));
        Assert.That(payload.GetProperty("Lines")[0].GetProperty("Description").GetString(), Is.EqualTo("•••"));
        Assert.That(json, Does.Not.Contain("Jane").And.Not.Contain("Harbour").And.Not.Contain("125.5"));
        Assert.That(detail.GetProperty("exceptionMessage").GetString(), Is.EqualTo("Customer C1001 not found"));
        Assert.That(detail.GetProperty("stackTrace").GetString(), Does.Contain(nameof(InvoiceConsumer)));
        Assert.That(host.Audit, Is.Empty, "Nothing was shown that needs auditing.");
    }

    [Test]
    public async Task Detail_WithThePayloadPolicy_ShowsValuesAndMasksPersonalData()
    {
        await using var host = await DashboardHost.StartAsync();
        var invoice = PostMiscInvoice.Sample();
        var messageId = await host.DeadLetterAsync(invoice);

        var json = await host.Admin(DashboardHost.PayloadRole).GetStringAsync($"{DeadLetters}/{messageId}");
        var detail = JsonDocument.Parse(json).RootElement;
        var payload = detail.GetProperty("payload");

        Assert.That(detail.GetProperty("payloadView").GetString(), Is.EqualTo("values"));
        Assert.That(payload.GetProperty("CustomerCode").GetString(), Is.EqualTo("C1001"));
        Assert.That(payload.GetProperty("Amount").GetDecimal(), Is.EqualTo(125.50m));
        Assert.That(payload.GetProperty("CustomerName").GetString(), Is.EqualTo("•••"));
        Assert.That(payload.GetProperty("Lines")[0].GetProperty("Description").GetString(), Is.EqualTo("Dog licence"));
        Assert.That(payload.GetProperty("Lines")[0].GetProperty("Note").GetString(), Is.EqualTo("•••"),
            "A marked constructor parameter of a nested record is masked too.");
        Assert.That(json, Does.Not.Contain("Jane").And.Not.Contain("Harbour"));

        var audit = host.Audit.Single();
        Assert.That(audit.Action, Is.EqualTo(DashboardAuditAction.ViewPayload));
        Assert.That(audit.UserId, Is.EqualTo("sam"));
        Assert.That(audit.Tenant, Is.EqualTo(DashboardHost.Tenant));
        Assert.That(audit.Channel, Is.EqualTo(DashboardHost.Channel));
        Assert.That(audit.MessageIds, Is.EqualTo(new[] { messageId }));
        Assert.That(audit.OperationId, Is.EqualTo(invoice.OperationId));
        Assert.That(audit.PersonalDataShown, Is.False);
    }

    [Test]
    public async Task Detail_WithThePersonalDataPolicy_ShowsEverything()
    {
        await using var host = await DashboardHost.StartAsync();
        var messageId = await host.DeadLetterAsync();

        var personalOnly = await host.Admin(DashboardHost.PersonalRole).GetFromJsonAsync<JsonElement>($"{DeadLetters}/{messageId}");
        Assert.That(personalOnly.GetProperty("payloadView").GetString(), Is.EqualTo("fieldNames"),
            "The personal data policy adds to the payload policy; it does not replace it.");

        var detail = await host.Admin(DashboardHost.PayloadRole, DashboardHost.PersonalRole)
            .GetFromJsonAsync<JsonElement>($"{DeadLetters}/{messageId}");
        Assert.That(detail.GetProperty("payloadView").GetString(), Is.EqualTo("full"));
        Assert.That(detail.GetProperty("payload").GetProperty("CustomerName").GetString(), Is.EqualTo("Jane Citizen"));
        Assert.That(host.Audit.Single().PersonalDataShown, Is.True);
    }

    [Test]
    public async Task Detail_AppliesTheChannelRedactor_WhenValuesAreShown()
    {
        await using var host = await DashboardHost.StartAsync(o => o.Redact(DashboardHost.Channel, payload =>
        {
            payload!["CustomerCode"] = "hidden by the host";
            return payload;
        }));
        var messageId = await host.DeadLetterAsync();

        var detail = await host.Admin(DashboardHost.PayloadRole, DashboardHost.PersonalRole)
            .GetFromJsonAsync<JsonElement>($"{DeadLetters}/{messageId}");
        Assert.That(detail.GetProperty("payload").GetProperty("CustomerCode").GetString(), Is.EqualTo("hidden by the host"));
    }

    [Test]
    public async Task Detail_OfAnUnknownMessage_IsNotFound()
    {
        await using var host = await DashboardHost.StartAsync();
        var response = await host.Admin().GetAsync($"{DeadLetters}/{Guid.NewGuid()}");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    // ── Actions ───────────────────────────────────────────────────────────────

    [Test]
    public async Task Replay_PutsTheMessageBack_AndIsAudited()
    {
        await using var host = await DashboardHost.StartAsync();
        var invoice = PostMiscInvoice.Sample();
        var messageId = await host.DeadLetterAsync(invoice);
        host.Consumer.Failing = false;

        var refused = await host.Admin().SendAsync(Post($"{DeadLetters}/{messageId}/replay", withHeader: false));
        Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "A POST without the dashboard header is refused.");
        Assert.That(host.Consumer.Processed, Is.Empty);

        var response = await host.Admin().SendAsync(Post($"{DeadLetters}/{messageId}/replay"));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await DashboardHost.WaitFor(() => Task.FromResult(host.Consumer.Processed.Contains(invoice.OperationId)));
        Assert.That((await host.Bus.GetQueueStatistics<PostMiscInvoice>()).DeadLetteredCount, Is.Zero);

        var audit = host.Audit.Single();
        Assert.That(audit.Action, Is.EqualTo(DashboardAuditAction.Replay));
        Assert.That(audit.UserId, Is.EqualTo("sam"));
        Assert.That(audit.MessageIds, Is.EqualTo(new[] { messageId }));
        Assert.That(audit.OperationId, Is.EqualTo(invoice.OperationId));
        Assert.That(audit.IdempotencyKey, Is.EqualTo(invoice.IdempotencyKey));
        Assert.That(audit.At, Is.EqualTo(DateTimeOffset.UtcNow).Within(TimeSpan.FromMinutes(1)));

        var again = await host.Admin().SendAsync(Post($"{DeadLetters}/{messageId}/replay"));
        Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "It is no longer dead-lettered.");
        Assert.That(host.Audit, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ReplayAll_ReplaysTheChannel_AndIsAudited()
    {
        await using var host = await DashboardHost.StartAsync();
        await host.DeadLetterAsync();
        await host.DeadLetterAsync();
        host.Consumer.Failing = false;

        var response = await host.Admin().SendAsync(Post($"{DeadLetters}/replay"));
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.That(result.GetProperty("count").GetInt32(), Is.EqualTo(2));
        await DashboardHost.WaitFor(() => Task.FromResult(host.Consumer.Processed.Count == 2));
        var audit = host.Audit.Single();
        Assert.That(audit.Action, Is.EqualTo(DashboardAuditAction.ReplayAll));
        Assert.That(audit.Count, Is.EqualTo(2));

        await host.Admin().SendAsync(Post($"{DeadLetters}/replay"));
        Assert.That(host.Audit, Has.Count.EqualTo(1), "Replaying an empty channel is not recorded.");
    }

    [Test]
    public async Task Discard_NeedsAReason_DeletesTheMessage_AndIsAudited()
    {
        await using var host = await DashboardHost.StartAsync();
        var keep = await host.DeadLetterAsync();
        var messageId = await host.DeadLetterAsync();

        foreach (var body in new object[] { new { }, new { reason = "   " }, new { reason = new string('x', 501) } })
        {
            var refused = await host.Admin().SendAsync(Post($"{DeadLetters}/{messageId}/discard", body));
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }
        Assert.That((await host.Bus.GetQueueStatistics<PostMiscInvoice>()).DeadLetteredCount, Is.EqualTo(2));

        var response = await host.Admin().SendAsync(Post($"{DeadLetters}/{messageId}/discard", new { reason = " Duplicate of invoice 1234 " }));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var remaining = await host.Bus.GetDeadLettered<PostMiscInvoice>();
        Assert.That(remaining.Select(m => m.MessageId), Is.EqualTo(new[] { keep }));

        var audit = host.Audit.Single();
        Assert.That(audit.Action, Is.EqualTo(DashboardAuditAction.Discard));
        Assert.That(audit.UserId, Is.EqualTo("sam"));
        Assert.That(audit.Reason, Is.EqualTo("Duplicate of invoice 1234"));
        Assert.That(audit.MessageIds, Is.EqualTo(new[] { messageId }));

        var again = await host.Admin().SendAsync(Post($"{DeadLetters}/{messageId}/discard", new { reason = "again" }));
        Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(host.Audit, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task DiscardExpired_DeletesOnlyExpiredMessages_AndIsAudited()
    {
        await using var host = await DashboardHost.StartAsync();
        var failed = await host.DeadLetterAsync();
        var expired = await host.DeadLetterAsync(options: new PublishOptions { ExpiresAt = DateTimeOffset.UtcNow.AddMilliseconds(-1) });

        var noReason = await host.Admin().SendAsync(Post($"{DeadLetters}/discard-expired"));
        Assert.That(noReason.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));

        var response = await host.Admin().SendAsync(Post($"{DeadLetters}/discard-expired", new { reason = "Past their deadline" }));
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.That(result.GetProperty("count").GetInt32(), Is.EqualTo(1));
        Assert.That((await host.Bus.GetDeadLettered<PostMiscInvoice>()).Select(m => m.MessageId), Is.EqualTo(new[] { failed }));
        var audit = host.Audit.Single();
        Assert.That(audit.Action, Is.EqualTo(DashboardAuditAction.DiscardExpired));
        Assert.That(audit.MessageIds, Is.EqualTo(new[] { expired }));
        Assert.That(audit.Reason, Is.EqualTo("Past their deadline"));
    }
}
