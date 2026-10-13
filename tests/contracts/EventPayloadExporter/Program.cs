using System.Text.Json;
using Skillhold.Contracts.Events;

if (args.Length != 1) throw new ArgumentException("An output file is required.");

var eventId = Guid.Parse("11111111-1111-4111-8111-111111111111");
var deviceId = Guid.Parse("22222222-2222-4222-8222-222222222222");
var skillId = Guid.Parse("33333333-3333-4333-8333-333333333333");
var revisionId = Guid.Parse("44444444-4444-4444-8444-444444444444");
var operationId = Guid.Parse("55555555-5555-4555-8555-555555555555");
var occurredAt = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
// SignalR's default JSON protocol uses camelCase property names. The server
// registers no custom JSON protocol options; web defaults produce the same payloads.
var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
object Fixture<T>(string schema, T record) => new {
	Schema = schema,
	Payload = JsonSerializer.SerializeToElement(record, options),
};
// Representative DTO shapes, not coverage of the server's emitted event kinds.
var fixtures = new[] {
	Fixture("device-authority-event.schema.json", new DeviceAuthorityEvent(eventId, "pairing-approved", deviceId, occurredAt)),
	Fixture("library-sync-prompt.schema.json", new LibrarySyncPrompt(eventId, 1, "revision-published", skillId, revisionId, operationId, occurredAt)),
	Fixture("deployment-sync-prompt.schema.json", new DeploymentSyncPrompt(eventId, 1, deviceId, occurredAt)),
};
await File.WriteAllTextAsync(args[0], JsonSerializer.Serialize(fixtures, options));