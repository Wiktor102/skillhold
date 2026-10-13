import type { components } from "@skillhold/api-client";
import { getSkill, getSnapshot } from "./library";
import { requestJson, postJson, ApiResponseError } from "./request";
type Schema = components["schemas"];
export type Snapshot = Schema["DeviceLibrarySnapshotResponse"];
export type Conflict = Schema["LibraryConflictResponse"];
export const fetchConflicts = (signal?: AbortSignal) =>
	requestJson("/api/library/conflicts", "loading conflicts", { signal }, value => {
		if (!value || typeof value !== "object" || !Array.isArray((value as Record<string, unknown>).conflicts))
			throw new ApiResponseError("The server returned invalid conflict metadata.");
		return value as Schema["LibraryConflictListResponse"];
	});
export async function fetchVariants(conflict: Conflict, signal?: AbortSignal) {
	const detail = await getSkill(conflict.skillId, signal);
	const [canonical, incoming] = await Promise.all(
		[detail.skill.revisionId, conflict.incomingRevisionId].map(revision =>
			getSnapshot(conflict.skillId, revision ?? undefined, signal)
		)
	);
	return { canonical, incoming, files: detail.files };
}
export async function resolveConflict(id: string, request: Schema["ResolveLibraryConflictRequest"], csrfToken: string) {
	const result = await postJson<Schema["LibraryMutationResponse"]>(
		`/api/library/conflicts/${id}/resolve`,
		"resolving conflict",
		request,
		csrfToken,
		value => value as Schema["LibraryMutationResponse"]
	);
	if (result.outcome === "conflict")
		throw new Error("The canonical skill changed. Refresh variants before resolving again.");
	if (!["resolved", "created-from-conflict"].includes(result.outcome))
		throw new Error("The server did not confirm resolution. Refresh conflicts before trying again.");
	return result;
}
