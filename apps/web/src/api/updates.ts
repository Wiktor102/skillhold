import type { components } from "@skillhold/api-client";
import { requestJson, postJson } from "./request";
export type ReleaseCatalog = components["schemas"]["ReleaseCatalogResponse"];
export type ReleaseSummary = components["schemas"]["ReleaseSummaryResponse"];
export type UpdateJobs = components["schemas"]["UpdateJobListResponse"];
export type UpdateJob = components["schemas"]["UpdateJobResponse"];
export type CreateUpdates = components["schemas"]["CreateUpdateJobsRequest"];
function parse<T>(value: unknown): T {
	if (typeof value !== "object" || value === null) throw new Error("The server returned an invalid update response.");
	return value as T;
}
export function fetchReleases(signal?: AbortSignal): Promise<ReleaseCatalog> {
	return requestJson("/api/releases", "loading trusted releases", { signal }, value => {
		const catalog = parse<ReleaseCatalog>(value);
		if (!Array.isArray(catalog.releases)) throw new Error("The server returned an invalid release catalog.");
		return catalog;
	});
}
export function fetchUpdates(signal?: AbortSignal): Promise<UpdateJobs> {
	return requestJson("/api/updates", "loading update jobs", { signal }, value => {
		const result = parse<UpdateJobs>(value);
		if (!Array.isArray(result.jobs)) throw new Error("The server returned invalid update jobs.");
		return result;
	});
}

export const createUpdates = (body: CreateUpdates, csrf: string) =>
	postJson("/api/updates", "updating devices", body, csrf, parse<UpdateJobs>);
export const cancelUpdate = (id: string, csrf: string) =>
	postJson(`/api/updates/${encodeURIComponent(id)}/cancel`, "updating devices", {}, csrf, parse<UpdateJob>);
