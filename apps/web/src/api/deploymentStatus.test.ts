import { expect, it } from "vitest";
import type { DeploymentState } from "./deployments";
import { deploymentNeedsAttention } from "./deploymentStatus";

it.each(["revision_pending", "publishing_local_version"])("only treats %s as normal while pending", errorCode => {
	for (const status of ["pending", "failed", "conflict", "applied"]) {
		const observation = {
			skillId: "skill",
			targetId: "agents",
			status,
			errorCode
		} as DeploymentState["observed"][number];
		expect(deploymentNeedsAttention(observation)).toBe(status !== "pending");
	}
});
it.each([
	["pending", "unknown_error", true],
	["failed", null, true],
	["conflict", null, true],
	["pending", null, false],
	["applied", "", false]
])("classifies %s with code %s", (status, errorCode, expected) => {
	expect(deploymentNeedsAttention({ status, errorCode } as DeploymentState["observed"][number])).toBe(expected);
});
