import type { DeploymentState, LocalInventory } from "./deployments";

type Observation = DeploymentState["observed"][number];

// Deliveries that leave no copy of the shared skill on the device.
const absent = new Set(["disabled", "retained", "not-present"]);
export const hasSharedCopy = (observed: Observation | undefined): observed is Observation =>
	!!observed && !absent.has(observed.status);

export const isBroken = (copy: LocalInventory) => copy.status === "conflict" || copy.status === "invalid";

/** What one device last reported about a shared skill. */
export type SharedSkillDelivery = ReturnType<typeof sharedSkillOn>;
export function sharedSkillOn(state: DeploymentState | undefined, skillId: string) {
	const observed = state?.observed.find(item => item.skillId === skillId && item.targetId === "agents");
	const copies = state?.localSkills.filter(item => item.sharedSkillId === skillId) ?? [];
	return {
		observed,
		copies,
		attention: observed?.needsAttention === true || copies.some(isBroken),
		/** The device keeps its own version instead of following the shared one. */
		separate: observed?.status === "local" || copies.some(item => item.relationship === "exception")
	};
}

function deliveryLabel(status: string) {
	if (status === "local") return "Using a computer-specific version";
	if (status === "not-present") return "No existing copy";
	if (status === "offline") return "Pending delivery check";
	return status.replaceAll("-", " ").replace(/^./, first => first.toUpperCase());
}

/** What a device's copy of the skill is doing, in words a person reads at a glance. */
export function describeDelivery({
	name,
	observed,
	attention,
	conflictId,
	online,
	revisionId
}: {
	name: string;
	conflictId?: string;
	observed: Observation | undefined;
	attention: boolean;
	online: boolean;
	revisionId: string;
}) {
	if (conflictId) return "Changed on this device · choose a version";
	if (attention)
		return observed?.status === "conflict"
			? "Changed on this device · choose a version"
			: observed?.status === "failed"
				? "Couldn't update · needs attention"
				: "Needs attention";
	if (!observed) return online ? `Waiting for ${name}` : "Offline · will update when it reconnects";
	switch (observed.status) {
		case "applied":
		case "coupled":
			return "Up to date";
		case "pending":
			return `Waiting for ${name}`;
		case "offline":
			return observed.appliedRevisionId === revisionId
				? "Offline · up to date"
				: "Offline · will update when it reconnects";
		case "local":
			return "Uses its own version";
		case "disabled":
			return "Turned off on this device";
		case "retained":
			return "Keeps a copy that no longer syncs";
		case "not-present":
			return "Not on this device";
		case "conflict":
			return "Changed on this device";
		case "failed":
			return "Couldn't update";
		default:
			return deliveryLabel(observed.status);
	}
}
