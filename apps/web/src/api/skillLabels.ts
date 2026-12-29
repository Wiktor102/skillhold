import type { LocalInventory } from "./deployments";

export function isBuiltin(skill: LocalInventory) {
	return skill.kind === "system";
}
export function isPersonal(skill: LocalInventory) {
	return skill.kind === "personal";
}
/** A copy whose files belong to its device, so they can change there without changing a shared skill. */
export function isOwnCopy(skill: LocalInventory) {
	return isPersonal(skill) && skill.relationship !== "following";
}
export function isReadyToShare(skill: LocalInventory) {
	return isOwnCopy(skill) && skill.status === "available" && !!skill.revisionId;
}
export function builtinLabel(skill: LocalInventory) {
	const targets = skill.targetIds?.length ? skill.targetIds : skill.targetId ? [skill.targetId] : [];
	const names: Record<string, string> = {
		codex: "Codex",
		"claude-code": "Claude Code",
		cursor: "Cursor",
		opencode: "OpenCode"
	};
	return ["Built-in", ...targets.map(target => names[target] ?? target)].join(" · ");
}
