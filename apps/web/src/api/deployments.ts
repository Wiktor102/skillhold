import type { components } from "@skillhold/api-client";
import { newOperationId } from "./operationId";
import { ApiRequestError, requestJson, postJson } from "./request";
export type DeploymentState = components["schemas"]["DeploymentStateResponse"];
export type LocalCommand = components["schemas"]["LocalSkillCommandRequest"];
export type LocalResult = components["schemas"]["LocalSkillCommandResponse"];
export type LocalInventory = components["schemas"]["LocalSkillInventoryItem"];
function parse<T>(value: unknown): T {
	if (typeof value !== "object" || value === null) throw new Error("The server returned an invalid deployment response.");
	return value as T;
}
const endpoint = (id: string) => `/api/devices/${encodeURIComponent(id)}/deployment`;
export function fetchDeployments(id: string, signal?: AbortSignal): Promise<DeploymentState> {
	return requestJson(`${endpoint(id)}/`, "loading target inventory", { signal }, value => {
		const state = parse<DeploymentState>(value);
		if (![state.targets, state.localSkills, state.desired, state.observed].every(Array.isArray))
			throw new Error("The server returned invalid target inventory.");
		return state;
	});
}

/** A command checked against the revision this page last read, so the device refuses it once its copy changed. */
export function newLocalCommand(
	skillId: string,
	action: string,
	revisionId: string | null | undefined,
	content: Pick<LocalCommand, "name" | "files"> = {}
): LocalCommand {
	return { operationId: newOperationId(), skillId, action, expectedRevisionId: revisionId ?? null, ...content };
}

/** The device or the server refused a skill for its size, so running the same action again cannot work. */
export class SkillTooLargeError extends Error {}

const tooLargeMessages: Record<string, string> = {
	local_skill_too_large:
		"This skill is too large for Skillhold. A skill can have up to 2,000 files and 64 MB in total, with no file over 16 MB.",
	local_transfer_limit: "This skill is too large to open or save in the dashboard. Edit it on the device instead."
};

export async function localCommand(id: string, request: LocalCommand, csrf: string): Promise<LocalResult> {
	const result = await postJson(
		`${endpoint(id)}/local-commands`,
		"updating device skills",
		request,
		csrf,
		parse<LocalResult>
	).catch((error: unknown) => {
		if (error instanceof ApiRequestError && error.status === 413)
			throw new SkillTooLargeError(tooLargeMessages.local_transfer_limit);
		throw error;
	});
	const tooLarge = tooLargeMessages[result.errorCode ?? ""];
	if (tooLarge) throw new SkillTooLargeError(tooLarge);
	if (result.status !== "ok")
		throw new Error(
			`Local action ${result.status}: ${result.errorCode ?? "The device rejected the request. Reload its metadata before trying again."}`
		);
	return result;
}
/** The shared skill a device's "promote" command created. */
export function promotedSkillId(result: LocalResult): string {
	if (!result.skillId) throw new Error("The device returned no shared skill identity.");
	return result.skillId;
}
export function deviceOnline(state: DeploymentState | undefined): boolean {
	return state?.lastReportedAt != null && Date.now() - new Date(state.lastReportedAt).getTime() < 90_000;
}

export type SkillAction = {
	deviceId: string;
	skillId: string;
	request: components["schemas"]["DeviceSkillActionRequest"];
};

/** An action checked against the versions this page last read, so the server refuses it once either has changed. */
export function newSkillAction(
	deviceId: string,
	skillId: string,
	revisionId: string,
	action: string,
	observed: DeploymentState["observed"][number] | undefined
): SkillAction {
	return {
		deviceId,
		skillId,
		request: {
			operationId: newOperationId(),
			expectedOperationId: observed?.operationId ?? null,
			action,
			expectedSharedRevisionId: revisionId,
			expectedLocalRevisionId: observed?.localRevisionId ?? null,
			localSkillId: observed?.localSkillId ?? null
		}
	};
}

export function skillDeviceAction({ deviceId, skillId, request }: SkillAction, csrf: string) {
	return postJson(
		`${endpoint(deviceId)}/skills/${encodeURIComponent(skillId)}/action`,
		"changing computer skill",
		request,
		csrf,
		parse<components["schemas"]["DeploymentSelection"]>
	);
}
