import { useEffect, useId, useRef, useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { resolution, resolveConflict, type Conflict } from "../api/conflicts";
import { deviceOnline, newSkillAction, skillDeviceAction, type SkillAction } from "../api/deployments";
import type { DeviceSummary } from "../api/devices";
import type { LibrarySnapshot } from "../api/library";
import { newOperationId } from "../api/operationId";
import { deploymentQuery, snapshotQuery } from "../api/queries";
import { ApiRequestError, describeApiError, isNetworkError } from "../api/request";
import {
	describeRevision,
	revisionTime,
	sourceAction,
	sourceDeviceId,
	sourceName,
	type Revision
} from "../api/revisionSource";
import { useServerConnection } from "../hooks/useServerConnection";
import { SkillPopover } from "./SkillActions";
import { ComparisonViewToggle, VersionComparison } from "./VersionComparison";
import styles from "./SkillConflicts.module.css";

type LibraryChoice = {
	kind: "library";
	request: Parameters<typeof resolveConflict>[1];
};
/** Only a device can keep its own copy, or give one up after sharing ended. */
type DeviceChoice = { kind: "device"; action: SkillAction };
type Choice = (LibraryChoice | DeviceChoice) & { message: string };

export type SettledConflict = {
	conflict: Conflict;
	/** The current shared version after this choice, when the choice made a new one. */
	revisionId?: string;
	keptShared: boolean;
	message: string;
	createdSkill?: { skillId: string; name: string };
};

type Props = {
	conflict: Conflict;
	/** The shared version now, which can be newer than the one the conflict started from. */
	shared: LibrarySnapshot | undefined;
	revisions: Revision[] | undefined;
	devices: DeviceSummary[] | undefined;
	/** Why the history or the devices are missing. */
	loadError: unknown;
	onReload: () => void;
	isShared: boolean;
	csrfToken: string | null;
	revealed: { conflictId: string } | null;
	onSettled: (settled: SettledConflict) => void;
	onSessionExpired?: () => void;
};

/** A refused choice changed nothing. Any other failure can hide a choice the server already applied. */
const wasRefused = (error: unknown) => error instanceof ApiRequestError && error.status !== null && error.status < 500;

/** Two versions of one skill that both changed, and the choice between them. */
export function SkillConflict({
	conflict,
	shared,
	revisions,
	devices,
	loadError,
	onReload,
	isShared,
	csrfToken,
	revealed,
	onSettled,
	onSessionExpired
}: Props) {
	const client = useQueryClient();
	const { isUnavailable } = useServerConnection();
	const heading = useRef<HTMLHeadingElement>(null);
	const headingId = useId();
	const [naming, setNaming] = useState(false);
	const { skillId } = conflict;
	const incoming = useQuery(snapshotQuery(skillId, conflict.incomingRevisionId));
	const incomingRevision = revisions?.find(revision => revision.revisionId === conflict.incomingRevisionId);
	const sharedRevision = revisions?.find(revision => revision.revisionId === shared?.revisionId);
	const deviceId = sourceDeviceId(incomingRevision?.source);
	const device = devices?.find(item => item.deviceId === deviceId && item.revokedAt === null);
	const inventory = useQuery({ ...deploymentQuery(device?.deviceId ?? ""), enabled: !!device });
	const observed = inventory.data?.observed.find(item => item.skillId === skillId && item.targetId === "agents");
	const can = (action: string) => observed?.allowedActions?.includes(action) === true;

	const settle = useMutation({
		mutationFn: async (choice: Choice) => {
			if (!csrfToken) throw new Error("Sign in again before choosing a version.");
			if (choice.kind === "library") return resolveConflict(conflict.conflictId, choice.request, csrfToken);
			await skillDeviceAction(choice.action, csrfToken);
		},
		onSuccess: (result, choice) => {
			const created = choice.kind === "library" && choice.request.resolution === resolution.saveAsNew;
			onSettled({
				conflict,
				revisionId: created ? undefined : (result?.revisionId ?? undefined),
				keptShared: choice.kind === "library" && choice.request.resolution === resolution.keepShared,
				message: choice.message,
				createdSkill: created && result ? { skillId: result.skillId, name: choice.request.newSkillName! } : undefined
			});
		},
		onError: error => {
			if (error instanceof ApiRequestError && error.status === 401) onSessionExpired?.();
			else if (wasRefused(error)) refresh();
		}
	});
	function refresh() {
		for (const key of ["conflicts", "library", "deployment"]) void client.invalidateQueries({ queryKey: [key] });
	}
	useEffect(() => {
		if (incoming.error instanceof ApiRequestError && incoming.error.status === 401) onSessionExpired?.();
	}, [incoming.error, onSessionExpired]);
	useEffect(() => {
		if (revealed?.conflictId !== conflict.conflictId) return;
		heading.current?.focus({ preventScroll: true });
		heading.current?.scrollIntoView?.({ block: "center" });
	}, [revealed, conflict.conflictId]);

	const error = incoming.error ?? (revisions && devices ? null : loadError);
	if (error && !isNetworkError(error))
		return (
			<section className={styles.panel} aria-label="Two versions of this skill">
				<p className={styles.note} role="alert">
					Couldn't load the versions to compare. {describeApiError(error)}{" "}
					<button
						type="button"
						className={styles.link}
						onClick={() => (incoming.error ? void incoming.refetch() : onReload())}
					>
						Retry
					</button>
				</p>
			</section>
		);
	if (!shared || !incoming.data || !incomingRevision || !sharedRevision || !devices)
		return (
			<section className={styles.panel} aria-label="Two versions of this skill">
				<p className={styles.note} role="status">
					{isUnavailable
						? "The versions to compare will load when the connection returns."
						: "Loading the versions to compare…"}
				</p>
			</section>
		);

	// Ended sharing froze the shared version, and a deletion can't become a new skill, so nothing is left to choose.
	if (!isShared && incoming.data.isTombstone && !device) return null;

	const name = deviceId ? sourceName(incomingRevision.source, devices) : null;
	const theirs = name ? `${name}'s version` : "your edits";
	const theirsTitle = name ? `${name}'s version` : "Your edits";
	const incomingVersion = incoming.data;
	const sharedDeleted = shared.isTombstone;
	const incomingDeleted = incomingVersion.isTombstone;
	const waiting = device && !deviceOnline(inventory.data) ? ` ${name} will update when it reconnects.` : "";
	const unconfirmed = settle.isError && !wasRefused(settle.error);
	// Which choices need the device depends on its state, so none is offered before that is known.
	const disabled = isUnavailable || !csrfToken || settle.isPending || unconfirmed || (!!device && inventory.isPending);

	function resolve(value: number, message: string, newSkillName: string | null = null) {
		settle.mutate({
			kind: "library",
			request: {
				operationId: newOperationId(),
				expectedBaseRevisionId: shared!.revisionId,
				resolution: value,
				newSkillName
			},
			message
		});
	}
	function act(action: string, message: string) {
		if (device)
			settle.mutate({
				kind: "device",
				action: newSkillAction(device.deviceId, skillId, shared!.revisionId, action, observed),
				message
			});
	}
	const keepOnDevice = () =>
		act("keep-local", `${name} keeps its own version and no longer follows the shared one.${waiting}`);

	function keepShared() {
		// The device removes files here, and may hold edits newer than the ones shown.
		if (sharedDeleted && can("discard-local")) {
			if (window.confirm(`Remove this skill from ${name}? Any edits made there since this version are removed too.`))
				act("discard-local", `The skill stays deleted. ${theirsTitle} is in History.${waiting}`);
		} else if (!isShared) {
			if (window.confirm(`Replace the copy on ${name}? Any edits made there since this version are replaced too.`))
				act("use-shared", `${name} gets the last shared version.${waiting}`);
		} else
			resolve(
				resolution.keepShared,
				sharedDeleted
					? `The skill stays deleted. ${theirsTitle} ${name ? "is" : "are"} in History.`
					: `Kept the shared version. ${theirsTitle} ${name ? "is" : "are"} in History.${waiting}`
			);
	}
	// Ended sharing froze the shared version. Only a device's copy can still change.
	const canKeepShared = isShared || can("use-shared");
	const canUseIncoming = isShared || can("keep-local");
	const canKeepOnDevice = isShared && can("keep-local");
	const title = sharedDeleted
		? `This skill was deleted, but ${name ?? "you"} edited it`
		: incomingDeleted
			? "You deleted this skill while it was being edited"
			: name
				? `${name} has a different version`
				: "The shared version changed while you were editing";
	return (
		<section className={styles.panel} aria-labelledby={headingId}>
			<header className={styles.header}>
				<div>
					<h2 id={headingId} ref={heading} tabIndex={-1}>
						{title}
					</h2>
					<p>
						{isShared
							? "Pick one to use everywhere. The other stays in History."
							: canKeepShared || canUseIncoming
								? `Sharing has stopped. Pick what stays on ${name}.`
								: "Sharing has stopped, so the shared version can no longer change. You can still save this one as a new skill."}
					</p>
				</div>
				<ComparisonViewToggle />
			</header>
			<VersionComparison
				left={{
					name: "Shared",
					detail: describeRevision(sharedRevision, devices),
					only: "only in the shared version",
					tone: "shared",
					snapshot: shared
				}}
				right={{
					name: name ?? "Yours",
					detail: `${sourceAction(incomingRevision)} ${revisionTime(incomingRevision.createdAt)}`,
					only: name ? `only on ${name}` : "only in your edits",
					tone: "other",
					snapshot: incomingVersion
				}}
			/>
			{!!settle.error && (!isNetworkError(settle.error) || !isUnavailable) && (
				<p className={styles.note} role="alert">
					{!unconfirmed
						? describeApiError(settle.error)
						: "The connection was interrupted, so your choice may or may not have been saved. Retry it to find out."}{" "}
					{unconfirmed && (
						<>
							<button
								type="button"
								className={styles.link}
								disabled={isUnavailable || !csrfToken}
								onClick={() => settle.mutate(settle.variables!)}
							>
								Retry the same choice
							</button>{" "}
							<button
								type="button"
								className={styles.link}
								disabled={isUnavailable}
								onClick={() => {
									settle.reset();
									refresh();
								}}
							>
								Compare again
							</button>
						</>
					)}
				</p>
			)}
			<div className={styles.actions}>
				{canKeepShared && (
					<button type="button" data-tone="shared" disabled={disabled} onClick={keepShared}>
						{sharedDeleted ? "Keep it deleted" : "Keep shared version"}
					</button>
				)}
				{canUseIncoming && (
					<button
						type="button"
						data-tone="other"
						disabled={disabled}
						onClick={() =>
							isShared
								? resolve(
										resolution.useIncoming,
										incomingDeleted
											? "Skill deleted. The version you replaced is in History."
											: `${theirsTitle} ${name ? "is" : "are"} now shared. The version you replaced is in History.`
									)
								: keepOnDevice()
						}
					>
						{!isShared ? `Keep ${theirs}` : incomingDeleted ? "Delete it everywhere" : `Use ${theirs}`}
					</button>
				)}
				{settle.isPending ? (
					<span className={styles.saving} role="status">
						Saving your choice…
					</span>
				) : (
					(canKeepOnDevice || !incomingDeleted) && (
						<div className={styles.other}>
							<SkillPopover
								label="Other options"
								triggerContent={
									<>
										Other options
										<svg aria-hidden="true" focusable="false" viewBox="0 0 24 24">
											<path d="m6 9 6 6 6-6" />
										</svg>
									</>
								}
							>
								{canKeepOnDevice && (
									<button type="button" disabled={disabled} onClick={keepOnDevice}>
										<span>
											Keep it only on {name}
											<small>{name} stops getting updates</small>
										</span>
									</button>
								)}
								{!incomingDeleted && (
									<button type="button" disabled={disabled} onClick={() => setNaming(true)}>
										<span>
											Save {name ? "it" : "them"} as a new skill…
											<small>
												{sharedDeleted
													? "This skill stays deleted"
													: "You keep both, under two names"}
											</small>
										</span>
									</button>
								)}
							</SkillPopover>
						</div>
					)
				)}
			</div>
			{naming && (
				<NewSkillDialog
					suggestion={`${incomingVersion.name}-${name ?? "copy"}`
						.toLowerCase()
						.replace(/[^a-z0-9]+/g, "-")
						.replace(/^-|-$/g, "")}
					description={`${theirsTitle} ${name ? "becomes" : "become"} a separate shared skill. ${
						sharedDeleted ? `${shared.name} stays deleted.` : `${shared.name} keeps the shared version.`
					}`}
					disabled={disabled}
					onClose={() => setNaming(false)}
					onSave={value => {
						setNaming(false);
						resolve(resolution.saveAsNew, `Saved ${theirs} as`, value);
					}}
				/>
			)}
		</section>
	);
}

function NewSkillDialog({
	suggestion,
	description,
	disabled,
	onClose,
	onSave
}: {
	suggestion: string;
	description: string;
	disabled: boolean;
	onClose: () => void;
	onSave: (name: string) => void;
}) {
	const dialog = useRef<HTMLDialogElement>(null);
	const titleId = useId();
	const [name, setName] = useState(suggestion);
	useEffect(() => dialog.current?.showModal(), []);
	return (
		<dialog
			ref={dialog}
			className="draft-dialog"
			aria-labelledby={titleId}
			onCancel={event => {
				event.preventDefault();
				onClose();
			}}
		>
			<form
				className={styles.newSkill}
				onSubmit={event => {
					event.preventDefault();
					if (!disabled && name.trim()) onSave(name.trim());
				}}
			>
				<h2 id={titleId}>Save as a new skill</h2>
				<p>{description}</p>
				<label>
					Skill name
					<input value={name} onChange={event => setName(event.target.value)} required />
				</label>
				<div className="dialog-actions">
					<button type="button" onClick={onClose}>
						Cancel
					</button>
					<button className={styles.primary} disabled={disabled || !name.trim()}>
						Save new skill
					</button>
				</div>
			</form>
		</dialog>
	);
}
