using System.Text.Json;
using System.Text.Json.Serialization;

namespace TownSuite.WorkQueues.Dashboard.Testing;

/// <summary>Payload masking. It fails closed: what it cannot vouch for is masked.</summary>
[TestFixture]
public class PayloadRedactorTests
{
    private const string Mask = PayloadRedactor.Mask;

    private static JsonElement Redact(object message, PayloadView view, Type? type = null, bool useType = true) =>
        JsonDocument.Parse(PayloadRedactor.Redact(JsonSerializer.Serialize(message, message.GetType()),
            useType ? type ?? message.GetType() : null, view)!.ToJsonString()).RootElement;

    private sealed class Notice
    {
        public int Id { get; set; }
        public string Code { get; set; } = "N1";
        [PersonalData] public string Email { get; set; } = "jane@example.test";
        [PersonalData] public Person? Recipient { get; set; } = new("Jane", new DateOnly(1980, 1, 2));
        [JsonPropertyName("sent_on")] public DateTimeOffset SentOn { get; set; } = DateTimeOffset.UnixEpoch;
        public Dictionary<string, decimal> Totals { get; set; } = new() { ["tax"] = 1.5m };
        public Dictionary<string, Person> People { get; set; } = new() { ["owner"] = new("Sam", new DateOnly(1970, 3, 4)) };
        public string[] Tags { get; set; } = { "a", "b" };
        public object? Extra { get; set; } = "free text";
        public Guid? Reference { get; set; } = Guid.Empty;
        public string? Missing { get; set; }
    }

    private sealed record Person([PersonalData] string Name, [property: PersonalData] DateOnly Born)
    {
        public string Kind { get; init; } = "resident";
    }

    [Test]
    public void FieldNames_MasksEveryValue_AndKeepsTheShape()
    {
        var payload = Redact(new Notice(), PayloadView.FieldNames);

        Assert.That(payload.GetProperty("Id").GetString(), Is.EqualTo(Mask));
        Assert.That(payload.GetProperty("Recipient").GetProperty("Name").GetString(), Is.EqualTo(Mask));
        Assert.That(payload.GetProperty("Tags").EnumerateArray().Select(t => t.GetString()), Is.EqualTo(new[] { Mask, Mask }));
        Assert.That(payload.GetProperty("Missing").ValueKind, Is.EqualTo(JsonValueKind.Null), "A null stays null: nothing was there.");
        Assert.That(payload.GetRawText(), Does.Not.Contain("jane").And.Not.Contain("free text"));
    }

    [Test]
    public void Values_ShowsPlainProperties_AndMasksMarkedOnes()
    {
        var payload = Redact(new Notice(), PayloadView.Values);

        Assert.That(payload.GetProperty("Id").GetInt32(), Is.Zero);
        Assert.That(payload.GetProperty("Code").GetString(), Is.EqualTo("N1"));
        Assert.That(payload.GetProperty("sent_on").GetDateTimeOffset(), Is.EqualTo(DateTimeOffset.UnixEpoch), "Matched by its JSON name.");
        Assert.That(payload.GetProperty("Totals").GetProperty("tax").GetDecimal(), Is.EqualTo(1.5m));
        Assert.That(payload.GetProperty("Tags")[1].GetString(), Is.EqualTo("b"));
        Assert.That(payload.GetProperty("Reference").GetGuid(), Is.EqualTo(Guid.Empty));

        Assert.That(payload.GetProperty("Email").GetString(), Is.EqualTo(Mask));
        Assert.That(payload.GetProperty("Recipient").GetString(), Is.EqualTo(Mask), "A marked object is masked whole.");
        var owner = payload.GetProperty("People").GetProperty("owner");
        Assert.That(owner.GetProperty("Name").GetString(), Is.EqualTo(Mask), "Marked on the record's constructor parameter.");
        Assert.That(owner.GetProperty("Born").GetString(), Is.EqualTo(Mask));
        Assert.That(owner.GetProperty("Kind").GetString(), Is.EqualTo("resident"));
        Assert.That(payload.GetProperty("Extra").GetString(), Is.EqualTo(Mask), "An untyped property could hold anything.");
    }

    [Test]
    public void Values_MasksPropertiesTheTypeDoesNotHave()
    {
        var json = """{"$type":"Some.Type, Assembly","Code":"N1","AddedLater":"Jane","Nested":{"a":1}}""";

        var payload = JsonDocument.Parse(PayloadRedactor.Redact(json, typeof(Notice), PayloadView.Values)!.ToJsonString()).RootElement;

        Assert.That(payload.GetProperty("Code").GetString(), Is.EqualTo("N1"));
        Assert.That(payload.GetProperty("AddedLater").GetString(), Is.EqualTo(Mask));
        Assert.That(payload.GetProperty("Nested").GetString(), Is.EqualTo(Mask));
        Assert.That(payload.GetProperty("$type").GetString(), Is.EqualTo("Some.Type, Assembly"), "The legacy type annotation is not data.");
    }

    [Test]
    public void Values_WithoutTheMessageType_FallsBackToFieldNames()
    {
        var payload = Redact(new Notice(), PayloadView.Values, useType: false);

        Assert.That(payload.GetProperty("Code").GetString(), Is.EqualTo(Mask));
        Assert.That(payload.GetRawText(), Does.Not.Contain("jane"));
    }

    [Test]
    public void Full_ShowsThePayloadAsStored()
    {
        var payload = Redact(new Notice(), PayloadView.Full);

        Assert.That(payload.GetProperty("Email").GetString(), Is.EqualTo("jane@example.test"));
        Assert.That(payload.GetProperty("Recipient").GetProperty("Name").GetString(), Is.EqualTo("Jane"));
    }

    [Test]
    public void APayloadThatIsNotJson_IsNotEchoed()
    {
        var shown = PayloadRedactor.Redact("Jane Citizen, not json", typeof(Notice), PayloadView.Full)!.ToJsonString();
        Assert.That(shown, Does.Not.Contain("Jane"));
    }

    [Test]
    public void TopLevelValue_ReadsRequiredFields_IgnoringCase()
    {
        var json = """{"operationId":"5b0c1f0e-0000-0000-0000-000000000001","TenantCode":"TOWNA","Nested":{"SubmittedBy":"no"}}""";

        Assert.That(PayloadRedactor.TopLevelValue(json, "OperationId"), Is.EqualTo("5b0c1f0e-0000-0000-0000-000000000001"));
        Assert.That(PayloadRedactor.TopLevelValue(json, "TenantCode"), Is.EqualTo("TOWNA"));
        Assert.That(PayloadRedactor.TopLevelValue(json, "SubmittedBy"), Is.Null);
        Assert.That(PayloadRedactor.TopLevelValue("[1,2]", "TenantCode"), Is.Null);
        Assert.That(PayloadRedactor.TopLevelValue("not json", "TenantCode"), Is.Null);
    }

    [Test]
    public void Options_ResolveAMessageTypeByChannelName()
    {
        var options = new WorkQueuesDashboardOptions();

        Assert.That(options.MessageTypeFor(typeof(PostMiscInvoice).FullName!), Is.EqualTo(typeof(PostMiscInvoice)));
        Assert.That(options.MessageTypeFor("No.Such.Type"), Is.Null);
        options.AddMessageType<Notice>();
        Assert.That(options.MessageTypeFor(typeof(Notice).FullName!), Is.EqualTo(typeof(Notice)));
    }
}
