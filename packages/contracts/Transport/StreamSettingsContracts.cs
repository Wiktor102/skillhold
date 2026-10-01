namespace Skillhold.Contracts.Transport;

public sealed record StreamEntry(string Id, string Platform, string Url);

public sealed record StreamSettingsResponse(long Revision, IReadOnlyList<StreamEntry> Streams);

public sealed record UpdateStreamSettingsRequest(long ExpectedRevision, IReadOnlyList<StreamEntry> Streams);
