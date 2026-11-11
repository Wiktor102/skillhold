import type { DeploymentState } from "./deployments";

type DeploymentObservation = DeploymentState["observed"][number];

export function deploymentNeedsAttention(observation: DeploymentObservation | undefined): boolean {
	if (!observation) return false;
	if (observation.status === "conflict" || observation.status === "failed") return true;
	if (!observation.errorCode) return false;
	return !(
		observation.status === "pending" &&
		(observation.errorCode === "revision_pending" || observation.errorCode === "publishing_local_version")
	);
}
