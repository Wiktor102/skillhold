import { queryOptions, type Query, type QueryClient } from "@tanstack/react-query";
import { fetchRecentChanges, fetchLocalActivity } from "./activity";
import { fetchSession, fetchSetupStatus, signedOutSession } from "./auth";
import { fetchBootstrap } from "./bootstrap";
import { fetchConflicts } from "./conflicts";
import { getHistory, getSkill, getSnapshot, listSkills } from "./library";
import { fetchDevices } from "./devices";
import { fetchDeployments } from "./deployments";
import { ApiRequestError } from "./request";
import { fetchReleases, fetchUpdates } from "./updates";

const mutableResource = { staleTime: 30_000, retry: false } as const;
/** Nothing announces that a device went quiet, so pages that show who is online also ask on a timer. */
export const onlinePollInterval = 30_000;

export const setupStatusQuery = queryOptions({
	queryKey: ["setup-status"],
	queryFn: ({ signal }) => fetchSetupStatus(signal),
	retry: false
});
export const currentSessionQuery = queryOptions({
	queryKey: ["auth-session"],
	queryFn: async ({ signal }) => {
		try {
			return await fetchSession(signal);
		} catch (error) {
			// A 401 is authoritative even when React Query retains older data.
			// Keep it signed out through later network failures until login succeeds.
			if (error instanceof ApiRequestError && error.status === 401) return signedOutSession;
			throw error;
		}
	},
	retry: false
});
const accountKeys: unknown[] = [setupStatusQuery.queryKey[0], currentSessionQuery.queryKey[0]];
const isSnapshot = ({ queryKey }: Query) => queryKey[0] === "library" && queryKey[2] === "snapshot";

/** Skills, devices and everything else a session can see. It is cleared on sign-out and loaded again after sign-in. */
export const isWorkspaceQuery = ({ queryKey }: Query) => !accountKeys.includes(queryKey[0]);
/** What a live update can change. One exact version never does. */
export const isLiveQuery = (query: Query) => isWorkspaceQuery(query) && !isSnapshot(query);
/** What to load again after a change or an outage: everything but the exact versions that did load. */
export const isRefreshable = (query: Query) => isLiveQuery(query) || (isSnapshot(query) && query.state.status !== "success");

type Resource = "library" | "conflicts" | "deployment" | "activity";
export const refreshResources = (client: QueryClient, ...resources: Resource[]) =>
	client.invalidateQueries({
		predicate: query => resources.some(resource => resource === query.queryKey[0]) && isRefreshable(query)
	});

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
export const skillQuery = (skillId: string) =>
	queryOptions({ queryKey: ["library", skillId], queryFn: ({ signal }) => getSkill(skillId, signal) });
export const historyQuery = (skillId: string) =>
	queryOptions({ queryKey: ["library", skillId, "history"], queryFn: ({ signal }) => getHistory(skillId, signal) });
/** One exact version. Versions never change, so a loaded one stays current. */
export const snapshotQuery = (skillId: string, revisionId: string) =>
	queryOptions({
		queryKey: ["library", skillId, "snapshot", revisionId],
		queryFn: ({ signal }) => getSnapshot(skillId, revisionId, signal),
		staleTime: Infinity,
		retry: false
	});
export const conflictsQuery = queryOptions({
	queryKey: ["conflicts"],
	queryFn: ({ signal }) => fetchConflicts(signal),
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
export const releasesQuery = queryOptions({
	queryKey: ["releases"],
	queryFn: ({ signal }) => fetchReleases(signal),
	staleTime: 60_000,
	retry: false
});
export const updatesQuery = queryOptions({
	queryKey: ["updates"],
	queryFn: ({ signal }) => fetchUpdates(signal),
	retry: false
});
