import type { DeploymentState } from "./deployments";

type DeploymentObservation = DeploymentState["observed"][number];

export function deploymentNeedsAttention(observation: DeploymentObservation | undefined): boolean {
	if (!observation) return false;
	if (observation.needsAttention != null) return observation.needsAttention;
	// Older servers only returned the companion status and error code.
	if (observation.status === "conflict" || observation.status === "failed") return true;
	if (!observation.errorCode) return false;
	return !(
		observation.status === "pending" &&
		(observation.errorCode === "revision_pending" || observation.errorCode === "publishing_local_version")
	);
}

export function deliveryLabel(status: string) {
	if (status === "local") return "Using a computer-specific version";
	if (status === "not-present") return "No existing copy";
	if (status === "offline") return "Pending delivery check";
	return status.replaceAll("-", " ").replace(/^./, first => first.toUpperCase());
}
