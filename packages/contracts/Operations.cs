namespace Skillhold.Contracts;

public sealed record MutationEnvelope<T>(
    OperationId OperationId,
    RevisionId? ExpectedBaseRevisionId,
    T Payload);

public sealed record RevisionConflict(
    SkillId SkillId,
    RevisionId CanonicalRevisionId,
    RevisionId IncomingRevisionId,
    RevisionId ExpectedBaseRevisionId);
