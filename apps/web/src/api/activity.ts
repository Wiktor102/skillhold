import type { components } from "@skillhold/api-client";
import { ApiResponseError, requestJson } from "./request";

type Schema = components["schemas"];
function readList<T>(endpoint: string, field: string, signal?: AbortSignal): Promise<T> {
	return requestJson(endpoint, "loading activity", { signal }, value => {
		if (!value || typeof value !== "object" || !Array.isArray((value as Record<string, unknown>)[field]))
			throw new ApiResponseError("The server returned invalid activity metadata.");
		return value as T;
	});
}
export function fetchRecentChanges(signal?: AbortSignal) {
	return readList<Schema["LibraryChangeListResponse"]>("/api/library/changes?recent=true&limit=200", "changes", signal);
}
export function fetchLocalActivity(signal?: AbortSignal) {
	return readList<Schema["LocalActivityListResponse"]>("/api/activity/local?limit=200", "activities", signal);
}
export function fetchWatcher(signal?: AbortSignal) {
	return requestJson("/api/library/watcher", "loading library watcher status", { signal }, value => {
		if (!value || typeof value !== "object") throw new ApiResponseError("The library watcher status was invalid.");
		const status = value as Schema["LibraryWatcherStatusResponse"];
		if (typeof status.state !== "string" || !Array.isArray(status.issues))
			throw new ApiResponseError("The library watcher status was invalid.");
		return status;
	});
}
