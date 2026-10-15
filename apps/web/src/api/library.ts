import type { components } from "@skillhold/api-client";
import { requestJson, postJson, ApiResponseError } from "./request";

type Schema = components["schemas"];
export type LibraryFileInput = Schema["LibraryFileInput"];
export type LibrarySnapshot = Schema["DeviceLibrarySnapshotResponse"];
export type LibraryMutation = Schema["LibraryMutationResponse"];
const root = "/api/library";
function parse<T>(value: unknown, valid: (record: Record<string, unknown>) => boolean, message: string): T {
	if (!value || typeof value !== "object" || !valid(value as Record<string, unknown>)) throw new ApiResponseError(message);
	return value as T;
}
const parseList = (value: unknown) =>
	parse<Schema["LibraryListResponse"]>(value, record => Array.isArray(record.skills), "The skill list was invalid.");
const parseDetail = (value: unknown) =>
	parse<Schema["LibrarySkillDetail"]>(
		value,
		record => !!record.skill && typeof record.skill === "object" && Array.isArray(record.files),
		"The skill detail was invalid."
	);
const parseHistory = (value: unknown) =>
	parse<Schema["LibraryHistoryResponse"]>(
		value,
		record => Array.isArray(record.revisions),
		"The skill history was invalid."
	);
const parseSnapshot = (value: unknown) =>
	parse<LibrarySnapshot>(
		value,
		record =>
			typeof record.revisionId === "string" &&
			typeof record.name === "string" &&
			Array.isArray(record.files) &&
			record.files.every(
				file =>
					file &&
					typeof file === "object" &&
					typeof file.relativePath === "string" &&
					typeof file.contentBase64 === "string" &&
					typeof file.isExecutable === "boolean"
			),
		"The skill snapshot was invalid."
	);
const parseMutation = (value: unknown) =>
	parse<LibraryMutation>(
		value,
		record =>
			typeof record.operationId === "string" &&
			typeof record.skillId === "string" &&
			["published", "conflict"].includes(String(record.outcome)),
		"The library mutation response was invalid. Your draft is retained; retry the operation."
	);
export function listSkills(includeDeleted = false, signal?: AbortSignal) {
	return requestJson(`${root}/skills?includeDeleted=${includeDeleted}`, "loading shared skills", { signal }, parseList);
}
export function getSkill(id: string, signal?: AbortSignal) {
	return requestJson(`${root}/skills/${encodeURIComponent(id)}`, "loading skill details", { signal }, parseDetail);
}
export function getHistory(id: string, signal?: AbortSignal) {
	return requestJson(
		`${root}/skills/${encodeURIComponent(id)}/history`,
		"loading skill history",
		{ signal },
		parseHistory
	);
}
export function getSnapshot(id: string, revisionId?: string, signal?: AbortSignal) {
	return requestJson(
		`${root}/skills/${encodeURIComponent(id)}/snapshot${revisionId ? `?revisionId=${encodeURIComponent(revisionId)}` : ""}`,
		"loading the skill snapshot",
		{ signal },
		parseSnapshot
	);
}
export function mutateLibrary(
	endpoint: string,
	body:
		| Schema["CreateSkillRequest"]
		| Schema["PublishSkillRevisionRequest"]
		| Schema["RenameSkillRequest"]
		| Schema["DeleteSkillRequest"]
		| Schema["RestoreSkillRequest"]
		| Schema["ImportSkillArchiveRequest"],
	csrfToken: string
) {
	return postJson(`${root}/${endpoint}`, "updating the library", body, csrfToken, parseMutation);
}
export function exportUrl(id: string, revisionId?: string) {
	return `${root}/skills/${encodeURIComponent(id)}/export${revisionId ? `?revisionId=${encodeURIComponent(revisionId)}` : ""}`;
}

export function stopSharing(id: string, request: Schema["StopSharingRequest"], csrf: string) {
	return postJson(
		`${root}/skills/${encodeURIComponent(id)}/stop-sharing`,
		"stopping skill sharing",
		request,
		csrf,
		value =>
			parse<Schema["SkillSharingState"]>(
				value,
				record => typeof record.isShared === "boolean",
				"The sharing response was invalid."
			)
	);
}
