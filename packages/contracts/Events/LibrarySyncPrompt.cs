namespace Skillhold.Contracts.Events;

public sealed record LibrarySyncPrompt(
    Guid EventId,
    int ProtocolVersion,
    string Kind,
    Guid SkillId,
    Guid RevisionId,
    Guid OperationId,
    DateTimeOffset OccurredAt);
