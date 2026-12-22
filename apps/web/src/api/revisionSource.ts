import type { components } from "@skillhold/api-client";
import type { DeviceSummary } from "./devices";

export type Revision = components["schemas"]["LibraryRevisionSummary"];

// The dashboard records how the owner made a version. Everything else comes from a device.
const ownerActions: Record<string, string> = {
	restore: "Restored",
	"archive-import": "Imported",
	"conflict-resolution": "Chosen"
};

export function sourceDeviceId(source: string | undefined): string | undefined {
	return source?.startsWith("device:") ? source.slice("device:".length) : undefined;
}

/** Who made a version, in the words a person uses for them. Revoked devices keep their name. */
export function sourceName(source: string, devices: DeviceSummary[] | undefined): string {
	const deviceId = sourceDeviceId(source);
	if (!deviceId) return "You";
	return devices?.find(device => device.deviceId === deviceId)?.name ?? (devices ? "Removed device" : "Device");
}

export function sourceAction(revision: Revision): string {
	return revision.isTombstone
		? "Deleted"
		: (ownerActions[revision.source] ?? (revision.parentRevisionId ? "Edited" : "Added"));
}

export function revisionTime(createdAt: string): string {
	return new Date(createdAt).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" });
}

/** For example "Edited on Laptop, Dec 16, 2026, 8:42 AM". */
export function describeRevision(revision: Revision, devices: DeviceSummary[] | undefined): string {
	const name = sourceName(revision.source, devices);
	return `${sourceAction(revision)} ${name === "You" ? "by you" : `on ${name}`}, ${revisionTime(revision.createdAt)}`;
}
