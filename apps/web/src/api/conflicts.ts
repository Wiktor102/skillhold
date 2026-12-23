import type { components } from "@skillhold/api-client";
import { requestJson, postJson, ApiResponseError } from "./request";
type Schema = components["schemas"];
export type Conflict = Schema["LibraryConflictResponse"];
/** What the server does with a conflict. The order matches the server's LibraryConflictResolution. */
export const resolution = { keepShared: 0, useIncoming: 1, saveAsNew: 2 } as const;
export const fetchConflicts = (signal?: AbortSignal) =>
	requestJson("/api/library/conflicts", "loading conflicts", { signal }, value => {
		if (!value || typeof value !== "object" || !Array.isArray((value as Record<string, unknown>).conflicts))
			throw new ApiResponseError("The server returned invalid conflict metadata.");
		return value as Schema["LibraryConflictListResponse"];
	});
export async function resolveConflict(id: string, request: Schema["ResolveLibraryConflictRequest"], csrfToken: string) {
	const result = await postJson<Schema["LibraryMutationResponse"]>(
		`/api/library/conflicts/${id}/resolve`,
		"resolving conflict",
		request,
		csrfToken,
		value => value as Schema["LibraryMutationResponse"]
	);
	if (result.outcome === "conflict")
		throw new Error("The shared version changed. Compare the versions again before choosing.");
	if (!["resolved", "created-from-conflict"].includes(result.outcome))
		throw new Error("The server did not confirm your choice.");
	return result;
}
