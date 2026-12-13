import type { components } from "@skillhold/api-client";
import { deviceOnline, type DeploymentState, type LocalInventory } from "../api/deployments";
import type { DeviceSummary } from "../api/devices";
import { builtinLabel, isBuiltin } from "../api/skillLabels";

type SharedSkill = components["schemas"]["LibrarySkillSummary"];

export type LibraryComputer = { device: DeviceSummary; state: DeploymentState | undefined };

/** A skill's presence on one computer: a shared copy, or a copy that exists only there. */
export type SkillCopy = {
	kind: "shared" | "local";
	device: DeviceSummary;
	online: boolean;
	attention: boolean;
	to: string;
	local?: LocalInventory;
};

export type LibraryRowStatus = { label: string; tone?: "warning" | "danger"; title?: string };

/**
 * Where a skill lives, summarized so the cell reads the same for two computers or twenty. `linked` holds the
 * copies named in the label that open on their own: only computer-only copies, which have no shared page.
 */
export type LibraryRowWhere = { label: string; title?: string; linked?: SkillCopy[] };

export type LibraryRow = {
	key: string;
	name: string;
	description?: string;
	to: string;
	shared?: SharedSkill;
	builtin: boolean;
	copies: Map<string, SkillCopy>;
	where?: LibraryRowWhere;
	status?: LibraryRowStatus;
	attention: boolean;
	/** The only copy of a computer-only skill, when it can start sharing from here. */
	shareable?: SkillCopy;
};

// Deliveries that leave no copy of the shared skill on the computer.
const absent = new Set(["disabled", "retained", "not-present"]);

function describeWhere(row: LibraryRow, total: number): LibraryRowWhere {
	const copies = [...row.copies.values()].filter(copy => !row.shared || copy.kind === "shared");
	const names = copies.map(copy => copy.device.name);
	const title = names.join(", ") || undefined;
	if (row.shared) {
		if (!copies.length) return { label: "Not on any computer" };
		if (copies.length === total && total > 1) return { label: "All computers", title };
		if (copies.length <= 2) return { label: title!, title };
		return { label: `${copies.length} of ${total} computers`, title };
	}
	if (copies.length === 1) return { label: `Only ${names[0]}`, title, linked: copies };
	if (copies.length === 2) return { label: title!, title, linked: copies };
	return { label: `${copies.length} computers`, title };
}

function count(items: string[], one: (name: string) => string, many: (count: number) => string) {
	return items.length === 1 ? one(items[0]) : many(items.length);
}

export function buildLibraryRows({
	skills,
	computers,
	deleted,
	showBuiltins
}: {
	skills: SharedSkill[] | undefined;
	computers: LibraryComputer[];
	deleted: boolean;
	showBuiltins: boolean;
}): LibraryRow[] {
	const sharedById = new Map(skills?.map(skill => [skill.skillId, skill]));
	const activeIds = new Set(
		skills?.filter(skill => !skill.isDeleted && skill.isShared !== false).map(skill => skill.skillId)
	);
	const reportedAttention = new Set<string>();
	for (const { state } of computers) {
		for (const observation of state?.observed ?? []) {
			if (observation.needsAttention) reportedAttention.add(observation.skillId);
		}
		for (const skill of state?.localSkills ?? []) {
			if (skill.sharedSkillId && (skill.status === "conflict" || skill.status === "invalid"))
				reportedAttention.add(skill.sharedSkillId);
		}
	}

	const rows: LibraryRow[] = [];
	const byName = new Map<string, LibraryRow>();
	const waiting = new Map<LibraryRow, string[]>();
	const specific = new Map<LibraryRow, string[]>();
	for (const skill of skills ?? []) {
		const visible = deleted
			? skill.isDeleted
			: !skill.isDeleted && (skill.isShared !== false || reportedAttention.has(skill.skillId));
		if (!visible) continue;
		const row: LibraryRow = {
			key: `shared:${skill.skillId}`,
			name: skill.name,
			description: skill.description || undefined,
			to: `/skills/${skill.skillId}`,
			shared: skill,
			builtin: false,
			copies: new Map(),
			attention: reportedAttention.has(skill.skillId)
		};
		rows.push(row);
		if (deleted) continue;
		if (!byName.has(skill.name)) byName.set(skill.name, row);
		for (const { device, state } of computers) {
			const observed = state?.observed.find(item => item.skillId === skill.skillId && item.targetId === "agents");
			if (!observed || absent.has(observed.status)) continue;
			const localCopies = state?.localSkills.filter(item => item.sharedSkillId === skill.skillId) ?? [];
			row.copies.set(device.deviceId, {
				kind: "shared",
				device,
				online: deviceOnline(state),
				attention:
					observed.needsAttention === true ||
					localCopies.some(item => item.status === "conflict" || item.status === "invalid"),
				to: `/skills/${skill.skillId}#computer-${device.deviceId}`
			});
			if (observed.status === "local" || localCopies.some(item => item.relationship === "exception"))
				specific.set(row, [...(specific.get(row) ?? []), device.name]);
			// An offline computer may already hold the current revision; only a stale one is still waiting.
			else if (
				observed.status === "pending" ||
				(observed.status === "offline" && observed.appliedRevisionId !== skill.revisionId)
			)
				waiting.set(row, [...(waiting.get(row) ?? []), device.name]);
		}
	}

	if (!deleted) {
		for (const { device, state } of computers) {
			for (const skill of state?.localSkills ?? []) {
				const builtin = isBuiltin(skill);
				if (skill.relationship === "alias" || (builtin && !showBuiltins)) continue;
				// Copies tied to a live shared skill are part of that skill. Originals and kept copies stand alone
				// once sharing ends; wait for the library before deciding that.
				const independent =
					!skill.sharedSkillId ||
					(skills !== undefined &&
						(skill.relationship === "exception" || skill.relationship === "source") &&
						!activeIds.has(skill.sharedSkillId));
				if (!independent) continue;
				const key = builtin ? `builtin:${skill.name}` : `local:${skill.name}`;
				let row = builtin ? undefined : byName.get(skill.name);
				if (!row) {
					row = byName.get(key);
					if (!row) {
						row = {
							key,
							name: skill.name,
							description: builtin ? builtinLabel(skill) : undefined,
							to: "",
							builtin,
							copies: new Map(),
							attention: false
						};
						byName.set(key, row);
						rows.push(row);
					}
				}
				if (row.copies.has(device.deviceId)) continue;
				const attention = skill.status === "conflict" || skill.status === "invalid";
				row.attention ||= attention;
				row.copies.set(device.deviceId, {
					kind: "local",
					device,
					online: deviceOnline(state),
					attention,
					to: `/devices/${device.deviceId}/local/${skill.skillId}`,
					local: skill
				});
			}
		}
	}

	for (const row of rows) {
		if (!deleted) row.where = describeWhere(row, computers.length);
		const localCopies = [...row.copies.values()].filter(copy => copy.kind === "local");
		if (!row.shared) {
			row.to = localCopies[0].to;
			const only = localCopies.length === 1 ? localCopies[0] : undefined;
			const skill = only?.local;
			const sharedId = skill?.sharedSkillId;
			const stopped = sharedId ? sharedById.get(sharedId) : undefined;
			if (
				skill &&
				(skill.kind === "personal" || skill.kind === "managed") &&
				skill.relationship !== "following" &&
				skill.status === "available" &&
				skill.revisionId &&
				(!sharedId || (stopped?.isShared === false && !stopped.isDeleted))
			)
				row.shareable = only;
		}
		const names = (copies: SkillCopy[]) => copies.map(copy => copy.device.name);
		if (row.shared && !row.shared.isShared && !row.shared.isDeleted)
			row.status = { label: "Sharing stopped", tone: "danger", title: "Resolve the copies that still need attention" };
		else if (row.attention || [...row.copies.values()].some(copy => copy.attention)) {
			row.attention = true;
			row.status = { label: "Needs attention", tone: "danger" };
		} else if (row.shared && localCopies.length)
			row.status = {
				label: count(
					names(localCopies),
					name => `Separate copy on ${name}`,
					total => `${total} separate copies`
				),
				tone: "warning",
				title: `Not synced with the shared skill: ${names(localCopies).join(", ")}`
			};
		else if (!row.shared && !row.builtin && localCopies.length > 1)
			row.status = {
				label: `${localCopies.length} separate copies`,
				tone: "warning",
				title: `Separate skills with the same name: ${names(localCopies).join(", ")}`
			};
		else if (specific.has(row)) {
			const devices = specific.get(row)!;
			row.status = {
				label: count(
					devices,
					() => "Computer-specific copy",
					total => `${total} computer-specific copies`
				),
				title: `Uses its own version: ${devices.join(", ")}`
			};
		} else if (waiting.has(row)) {
			const devices = waiting.get(row)!;
			row.status = {
				label: count(
					devices,
					name => `Waiting for ${name}`,
					total => `Waiting for ${total} computers`
				),
				title: `Not updated yet: ${devices.join(", ")}`
			};
		}
	}
	return rows.sort((left, right) => left.name.localeCompare(right.name) || Number(!left.shared) - Number(!right.shared));
}
