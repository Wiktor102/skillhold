import { queryOptions } from "@tanstack/react-query";
import { fetchRecentChanges, fetchLocalActivity } from "./activity";
import { fetchBootstrap } from "./bootstrap";
import { fetchConflicts } from "./conflicts";
import { listSkills } from "./library";
import { fetchDevices } from "./devices";
import { fetchDeployments } from "./deployments";

const mutableResource = { staleTime: 30_000, retry: false } as const;
export const bootstrapQuery = queryOptions({
	queryKey: ["bootstrap"],
	queryFn: ({ signal }) => fetchBootstrap(signal),
	staleTime: 60_000,
	retry: false
});
export const devicesQuery = queryOptions({
	queryKey: ["devices"],
	queryFn: ({ signal }) => fetchDevices(signal),
	...mutableResource
});
export const libraryQuery = (includeDeleted = false) =>
	queryOptions({
		queryKey: ["library", includeDeleted],
		queryFn: ({ signal }) => listSkills(includeDeleted, signal),
		...mutableResource
	});
export const deploymentQuery = (deviceId: string) =>
	queryOptions({
		queryKey: ["deployment", deviceId],
		queryFn: ({ signal }) => fetchDeployments(deviceId, signal),
		...mutableResource
	});

export const recentChangesQuery = queryOptions({
	queryKey: ["activity", "shared"],
	queryFn: ({ signal }) => fetchRecentChanges(signal),
	...mutableResource
});
export const localActivityQuery = queryOptions({
	queryKey: ["activity", "local"],
	queryFn: ({ signal }) => fetchLocalActivity(signal),
	...mutableResource
});
export const conflictsQuery = queryOptions({
	queryKey: ["conflicts"],
	queryFn: ({ signal }) => fetchConflicts(signal),
	...mutableResource
});
