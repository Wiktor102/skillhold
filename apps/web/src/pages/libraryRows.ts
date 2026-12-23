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
 * Where a skill lives, summarized so the cell reads the same for two devices or twenty. `linked` holds the
 * copies named in the label that open on their own: only device-only copies, which have no shared page.
 */
export type LibraryRowWhere = { label: string; title?: string; linked?: SkillCopy[] };

export type LibraryRow = {
	key: string;
	name: string;
	description?: string;
	/** What the name opens. Missing when several copies match, so the name never picks one for the user. */
	to?: string;
	shared?: SharedSkill;
	builtin: boolean;
	/** Every copy, including several on one computer. */
	copies: SkillCopy[];
	where?: LibraryRowWhere;
	status?: LibraryRowStatus;
	attention: boolean;
	/** The only copy of a computer-only skill, when it can start sharing from here. */
	shareable?: SkillCopy;
};

// Deliveries that leave no copy of the shared skill on the computer.
const absent = new Set(["disabled", "retained", "not-present"]);

type Unsettled = "edited" | "failed" | "requested";

/**
 * What a device still has to settle after a shared skill was deleted. A device that removed its copy, or keeps it as
 * a separate one, is settled. A requested keep or discard stays unsettled until the device reports it done.
 */
function unsettledDeletion(state: DeploymentState | undefined, skillId: string): Unsettled | undefined {
	const observed = state?.observed.find(item => item.skillId === skillId && item.targetId === "agents");
	const copies = state?.localSkills.filter(item => item.sharedSkillId === skillId) ?? [];
	if (!observed || observed.status === "local" || absent.has(observed.status)) return;
	if (copies.some(item => item.relationship === "exception")) return;
	// An offline device hides its last status, but still reports why delivery stopped.
	if (observed.status === "conflict" || observed.errorCode === "versions_differ") return "edited";
	if (observed.needsAttention) return "failed";
	const requested = state?.desired.some(
		item => item.operationId === observed.operationId && /^(keep|discard)-local$/.test(item.action ?? "")
	);
	if (requested && copies.some(item => item.relationship === "following" && item.status !== "missing")) return "requested";
}

function describeDeletion(devices: { name: string; state: Unsettled }[]): LibraryRowStatus {
	const groups = [
		{ state: "edited", label: "Unsynced changes on", tone: "danger" as const },
		{ state: "failed", label: "Needs attention on", tone: "danger" as const },
		{ state: "requested", label: "Waiting for", tone: "warning" as const }
	]
		.map(group => ({ ...group, names: devices.filter(item => item.state === group.state).map(item => item.name) }))
		.filter(group => group.names.length);
	// The most urgent group names the row. The title lists every device.
	const [{ label, tone, names }] = groups;
	return {
		label: `Deleted · ${label} ${names.length === 1 ? names[0] : `${names.length} devices`}`,
		tone,
		title: groups.map(group => `${group.label} ${group.names.join(", ")}`).join(". ")
	};
}

function describeWhere(row: LibraryRow, total: number): LibraryRowWhere {
	const copies = row.copies.filter(copy => !row.shared || copy.kind === "shared");
	const names = [...new Map(copies.map(copy => [copy.device.deviceId, copy.device.name])).values()];
	const title = names.join(", ") || undefined;
	if (row.shared) {
		if (!copies.length) return { label: "Not on any device" };
		if (copies.length === total && total > 1 && !row.shared.isDeleted) return { label: "All devices", title };
		if (copies.length <= 2) return { label: title!, title };
		return { label: `${copies.length} of ${total} devices`, title };
	}
	const linked = copies.length === names.length ? copies : undefined;
	if (names.length === 1) return { label: `Only ${names[0]}`, title: `Only ${names[0]}`, linked };
	if (names.length === 2) return { label: title!, title, linked };
	return { label: `${names.length} devices`, title };
}

/** Names a copy by its device, adding the folder when that device has more than one of the copies. */
function describeCopy(copy: SkillCopy, copies: SkillCopy[]) {
	const { device, local } = copy;
	const repeated = copies.filter(other => other.device.deviceId === device.deviceId).length > 1;
	return repeated && local?.location ? `${device.name} (${local.location})` : device.name;
}

function count(items: string[], one: (name: string) => string, many: (count: number) => string) {
	return items.length === 1 ? one(items[0]) : many(items.length);
}

export function buildLibraryRows({
	skills,
	computers,
	deviceId,
	deleted,
	showBuiltins
}: {
	skills: SharedSkill[] | undefined;
	computers: LibraryComputer[];
	/** The device the list is filtered to; names then open that device's copy. */
	deviceId?: string | null;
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
		const unsettled = !skill.isDeleted
			? []
			: computers.flatMap(({ device, state: inventory }) => {
					const state = unsettledDeletion(inventory, skill.skillId);
					return state ? [{ device, online: deviceOnline(inventory), name: device.name, state }] : [];
				});
		const visible = skill.isDeleted
			? deleted || unsettled.length > 0
			: !deleted && (skill.isShared !== false || reportedAttention.has(skill.skillId));
		if (!visible) continue;
		const row: LibraryRow = {
			key: `shared:${skill.skillId}`,
			name: skill.name,
			description: skill.description || undefined,
			to: `/skills/${skill.skillId}`,
			shared: skill,
			builtin: false,
			copies: [],
			attention: skill.isDeleted ? unsettled.length > 0 : reportedAttention.has(skill.skillId)
		};
		rows.push(row);
		if (skill.isDeleted) {
			// Only devices with something to settle belong to the row. Other copies with its name stand alone.
			row.copies = unsettled.map(({ device, online }) => ({
				kind: "shared",
				device,
				online,
				attention: true,
				to: `/skills/${skill.skillId}#computer-${device.deviceId}`
			}));
			if (unsettled.length) row.status = describeDeletion(unsettled);
			continue;
		}
		if (!byName.has(skill.name)) byName.set(skill.name, row);
		for (const { device, state } of computers) {
			const observed = state?.observed.find(item => item.skillId === skill.skillId && item.targetId === "agents");
			if (!observed || absent.has(observed.status)) continue;
			const localCopies = state?.localSkills.filter(item => item.sharedSkillId === skill.skillId) ?? [];
			row.copies.push({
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
				// Discarding or deleting a copy leaves a record of it behind, without any files to open.
				if (skill.relationship === "alias" || skill.status === "missing" || (builtin && !showBuiltins)) continue;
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
							builtin,
							copies: [],
							attention: false
						};
						byName.set(key, row);
						rows.push(row);
					}
				}
				const attention = skill.status === "conflict" || skill.status === "invalid";
				row.attention ||= attention;
				row.copies.push({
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
		if (!deleted || row.copies.length) row.where = describeWhere(row, computers.length);
		const localCopies = row.copies.filter(copy => copy.kind === "local");
		const inScope = deviceId ? row.copies.filter(copy => copy.device.deviceId === deviceId) : row.copies;
		// A shared skill opens its own page unless the filtered device only has separate copies with its name.
		if (!row.shared || (deviceId && inScope.length && inScope.every(copy => copy.kind === "local")))
			row.to = inScope.length === 1 ? inScope[0].to : undefined;
		if (!row.shared) {
			// Copies can disagree. The first listed device that reports a description speaks for the row; older ones send none.
			if (!row.builtin)
				row.description = inScope.find(copy => copy.local?.description)?.local?.description ?? undefined;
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
		const names = localCopies.map(copy => describeCopy(copy, localCopies));
		if (row.shared?.isDeleted) continue;
		if (row.shared && !row.shared.isShared)
			row.status = { label: "Sharing stopped", tone: "danger", title: "Resolve the copies that still need attention" };
		else if (row.attention || row.copies.some(copy => copy.attention)) {
			row.attention = true;
			row.status = { label: "Needs attention", tone: "danger" };
		} else if (row.shared && localCopies.length)
			row.status = {
				label: count(
					names,
					name => `Separate copy on ${name}`,
					total => `${total} separate copies`
				),
				tone: "warning",
				title: `Not synced with the shared skill: ${names.join(", ")}`
			};
		else if (!row.shared && !row.builtin && localCopies.length > 1)
			row.status = {
				label: `${localCopies.length} separate copies`,
				tone: "warning",
				title: `Separate skills with the same name: ${names.join(", ")}`
			};
		else if (specific.has(row)) {
			const devices = specific.get(row)!;
			row.status = {
				label: count(
					devices,
					() => "Device-specific copy",
					total => `${total} device-specific copies`
				),
				title: `Uses its own version: ${devices.join(", ")}`
			};
		} else if (waiting.has(row)) {
			const devices = waiting.get(row)!;
			row.status = {
				label: count(
					devices,
					name => `Waiting for ${name}`,
					total => `Waiting for ${total} devices`
				),
				title: `Not updated yet: ${devices.join(", ")}`
			};
		}
	}
	return rows.sort((left, right) => left.name.localeCompare(right.name) || Number(!left.shared) - Number(!right.shared));
}
