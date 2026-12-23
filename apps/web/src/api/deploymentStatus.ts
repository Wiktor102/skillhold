import type { DeploymentState, LocalInventory } from "./deployments";

type Observation = DeploymentState["observed"][number];

// Deliveries that leave no copy of the shared skill on the device.
const absent = new Set(["disabled", "retained", "not-present"]);
export const hasSharedCopy = (observed: Observation | undefined): observed is Observation =>
	!!observed && !absent.has(observed.status);

export const isBroken = (copy: LocalInventory) => copy.status === "conflict" || copy.status === "invalid";

/** What one device last reported about a shared skill. */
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

export function deliveryLabel(status: string) {
	if (status === "local") return "Using a computer-specific version";
	if (status === "not-present") return "No existing copy";
	if (status === "offline") return "Pending delivery check";
	return status.replaceAll("-", " ").replace(/^./, first => first.toUpperCase());
}
