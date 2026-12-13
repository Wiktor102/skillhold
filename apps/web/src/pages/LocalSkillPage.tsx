import { builtinLabel } from "../api/skillLabels";
import { newOperationId } from "../api/operationId";
import { lazy, Suspense, useState, useEffect, useRef, useCallback } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Link, useNavigate, useParams } from "react-router-dom";
import { localCommand, deviceOnline, type LocalCommand, type LocalInventory } from "../api/deployments";
import { deploymentQuery, devicesQuery, libraryQuery } from "../api/queries";
import type { LibraryFileInput } from "../api/library";
import { describeApiError, ApiRequestError, isNetworkError } from "../api/request";
import { useServerConnection } from "../hooks/useServerConnection";
import { lastSeenLabel } from "../components/lastSeenLabel";
import { LibraryBackLink } from "../components/LibraryBackLink";
import { useUnsavedChanges } from "../hooks/useUnsavedChanges";
import styles from "./LocalSkillPage.module.css";
import { SkillActions, SkillPopover } from "../components/SkillActions";
import { SkillHeader, SkillSummary } from "../components/SkillHeader";
import { decodeText } from "../editor/files";
import { frontmatterDescription } from "../editor/frontmatter";
const SkillFilesEditor = lazy(() =>
	import("../components/SkillFilesEditor").then(module => ({ default: module.SkillFilesEditor }))
);
type LocalSkillPageProps = {
	csrfToken: string | null;
	onSessionExpired?: () => void;
};
export function LocalSkillPage(props: LocalSkillPageProps) {
	const { deviceId = "", skillId = "" } = useParams();
	return <LocalSkillSession key={JSON.stringify([deviceId, skillId])} {...props} deviceId={deviceId} skillId={skillId} />;
}
function LocalSkillSession({
	csrfToken,
	onSessionExpired,
	deviceId,
	skillId
}: LocalSkillPageProps & { deviceId: string; skillId: string }) {
	const client = useQueryClient();
	const { isUnavailable } = useServerConnection();
	const navigate = useNavigate();
	const inventory = useQuery({
		...deploymentQuery(deviceId),
		retry: false,
		refetchInterval: 30_000
	});
	const devices = useQuery({
		...devicesQuery,
		retry: false,
		refetchInterval: 30_000
	});
	useEffect(() => {
		if ([inventory.error, devices.error].some(error => error instanceof ApiRequestError && error.status === 401))
			onSessionExpired?.();
	}, [inventory.error, devices.error, onSessionExpired]);
	const [files, setFiles] = useState<LibraryFileInput[] | null>(null);
	const [revision, setRevision] = useState<string | null>(null);
	const [name, setName] = useState("");
	const [dirty, setDirty] = useState(false);
	const [busy, setBusy] = useState(false);
	const [error, setError] = useState<unknown>(null);
	const [pending, setPending] = useState<LocalCommand | null>(null);
	const [message, setMessage] = useState("");
	const [sharingSkillId, setSharingSkillId] = useState<string | null>(null);
	const [renaming, setRenaming] = useState<string | null>(null);
	const renameDialog = useRef<HTMLDialogElement>(null);
	const renameOpen = renaming !== null;
	useEffect(() => {
		if (renameOpen) renameDialog.current?.showModal();
	}, [renameOpen]);
	function closeRename() {
		renameDialog.current?.close();
		setRenaming(null);
	}
	useUnsavedChanges(dirty);
	const skill: LocalInventory | undefined = inventory.data?.localSkills.find(item => item.skillId === skillId);
	const sharedLibrary = useQuery({
		...libraryQuery(true),
		enabled: !!skill?.sharedSkillId || sharingSkillId !== null,
		refetchInterval: sharingSkillId ? 1_000 : false
	});
	const published = sharedLibrary.data?.skills.some(
		item => item.skillId === sharingSkillId && item.isShared && !item.isDeleted
	);
	useEffect(() => {
		if (sharingSkillId && published) navigate(`/skills/${sharingSkillId}`, { replace: true });
	}, [navigate, published, sharingSkillId]);
	const sharedSkill = sharedLibrary.data?.skills.find(item => item.skillId === skill?.sharedSkillId);
	const sharedName = sharedSkill?.name;
	const canReshare = sharedSkill?.isShared === false && !sharedSkill.isDeleted;
	const following = skill?.relationship === "following";
	const personal = skill?.kind === "personal" || skill?.kind === "managed";
	const alias = skill?.relationship === "alias";
	const editable = personal && !following && !alias && sharingSkillId === null;
	const canStartSharing = editable && (!skill?.sharedSkillId || canReshare);
	const owner = devices.data?.devices.find(device => device.deviceId === deviceId);
	const revoked = owner?.revokedAt != null || owner?.state.toLowerCase() === "revoked";
	const online = !isUnavailable && owner !== undefined && !revoked && deviceOnline(inventory.data);
	const mounted = useRef(false);
	const autoReadStarted = useRef(false);
	useEffect(() => {
		mounted.current = true;
		return () => {
			mounted.current = false;
		};
	}, []);
	const execute = useCallback(
		async (request: LocalCommand) => {
			if (!online) return;
			if (!csrfToken) {
				setError(new Error("Sign in again to access this device. Your draft remains here."));
				return;
			}
			setBusy(true);
			setError(null);
			setPending(request);
			setMessage("");
			try {
				const result = await localCommand(deviceId, request, csrfToken);
				if (!mounted.current) return;
				if (request.action === "read" || request.action === "edit") {
					if (!result.revisionId || !result.name || (!result.files && request.action === "read"))
						throw new Error("The device returned incomplete skill content.");
					if (result.files) setFiles(result.files);
					setRevision(result.revisionId);
					setName(result.name);
					setDirty(false);
					if (request.action === "edit") setMessage("Saved on this computer.");
				} else if (request.action === "delete") {
					setDirty(false);
					navigate("/");
				} else if (request.action === "promote") {
					if (!result.skillId) throw new Error("The device returned no shared skill identity.");
					setSharingSkillId(result.skillId);
					setMessage("Sharing queued. Opening the shared skill when publication completes.");
				} else {
					setMessage("Sharing queued. This skill will follow shared changes on all paired computers.");
				}
				setPending(null);
				void client.invalidateQueries({ queryKey: ["deployment", deviceId] });
				if (request.action === "promote") void client.invalidateQueries({ queryKey: ["library"] });
			} catch (failure) {
				if (!mounted.current) return;
				setError(failure);
				if (failure instanceof ApiRequestError && failure.status === 401) onSessionExpired?.();
			} finally {
				if (mounted.current) setBusy(false);
			}
		},
		[csrfToken, online, deviceId, navigate, client, onSessionExpired]
	);
	const inventoryRevision = skill?.revisionId;
	const hasSkill = skill !== undefined;
	useEffect(() => {
		if (!hasSkill || !online || !csrfToken || autoReadStarted.current) return;
		autoReadStarted.current = true;
		void execute({
			operationId: newOperationId(),
			skillId,
			action: "read",
			expectedRevisionId: inventoryRevision ?? null
		});
	}, [hasSkill, online, csrfToken, inventoryRevision, skillId, execute]);
	function command(action: string) {
		if (!csrfToken || !online || busy || pending !== null || (action === "edit" && (!dirty || !editable))) return;
		if (action === "promote" && (!canStartSharing || dirty)) return;
		void execute({
			operationId: newOperationId(),
			skillId,
			action,
			expectedRevisionId: revision ?? skill?.revisionId ?? null,
			...(action === "edit" ? { name, files } : {})
		});
	}
	const canRename = editable && !!csrfToken && online && !busy && pending === null;
	function rename(next: string) {
		if (!canRename) return;
		setName(next);
		setDirty(true);
		void execute({
			operationId: newOperationId(),
			skillId,
			action: "edit",
			expectedRevisionId: revision ?? skill?.revisionId ?? null,
			name: next,
			files
		});
	}
	function discard() {
		if (!window.confirm("Discard your unsaved changes and load the version on this computer?")) return;
		setFiles(null);
		setRevision(null);
		setDirty(false);
		if (csrfToken && online)
			void execute({
				operationId: newOperationId(),
				skillId,
				action: "read",
				expectedRevisionId: skill?.revisionId ?? null
			});
	}
	const computer = owner?.name ?? "this computer";
	const skillFile = files?.find(file => file.relativePath === "SKILL.md");
	const skillText = skillFile ? decodeText(skillFile) : null;
	const shareBlocked =
		!canStartSharing || !csrfToken || !online || busy || dirty || !skill?.revisionId || pending !== null;
	return (
		<div className={styles.page}>
			<LibraryBackLink />
			<SkillHeader
				title={(files && name) || skill?.name || "Skill"}
				description={skillText === null ? undefined : frontmatterDescription(skillText)}
				menu={
					skill && (
						<SkillActions label="Skill actions">
							{editable && files && (
								<button type="button" disabled={!canRename} onClick={() => setRenaming(name)}>
									<svg aria-hidden="true" focusable="false" viewBox="0 0 24 24">
										<path d="m15 5 4 4M4 20l4-1 12-12a2.83 2.83 0 0 0-4-4L4 15l-1 5h1Z" />
									</svg>
									Rename
								</button>
							)}
							<button
								type="button"
								disabled={!csrfToken || !online || busy || dirty || pending !== null}
								onClick={() => command("read")}
							>
								<svg aria-hidden="true" focusable="false" viewBox="0 0 24 24">
									<path d="M21 4v6h-6M3 20v-6h6M20.7 10a9 9 0 0 0-15-4.7L3.5 8m-.2 6a9 9 0 0 0 15 4.7l2.2-2.7" />
								</svg>
								{files ? `Reload from ${computer}` : `Read from ${computer}`}
							</button>
							{skill.sharedSkillId && !canReshare ? (
								<Link to={`/skills/${skill.sharedSkillId}`}>Open the shared skill</Link>
							) : null}
							{editable && (
								<button
									type="button"
									data-danger
									disabled={
										!csrfToken || !online || busy || dirty || !skill.revisionId || pending !== null
									}
									onClick={() => {
										if (window.confirm(`Delete this skill from ${computer}?`)) command("delete");
									}}
								>
									<svg aria-hidden="true" focusable="false" viewBox="0 0 24 24">
										<path d="M4 7h16M9 7V4h6v3m-9 0 1 13h10l1-13m-8 4v5m4-5v5" />
									</svg>
									Delete from {computer}
								</button>
							)}
						</SkillActions>
					)
				}
			>
				{skill && (
					<SkillSummary>
						<span className={styles.where}>
							{following
								? `Shared copy on ${computer}`
								: personal
									? `Only on ${computer}`
									: `${builtinLabel(skill)} on ${computer}`}
							{skill.location && (
								<span className={styles.folder}>
									<SkillPopover
										hover
										label={`Skill folder on ${computer}`}
										triggerContent={
											<svg aria-hidden="true" focusable="false" viewBox="0 0 24 24">
												<path d="M3 6a2 2 0 0 1 2-2h4l2 3h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2Z" />
											</svg>
										}
									>
										<code>{skill.location}</code>
									</SkillPopover>
								</span>
							)}
						</span>
						{revoked ? (
							<span>Computer removed</span>
						) : isUnavailable ? (
							<span>{lastSeenLabel(owner?.lastSeenAt)}</span>
						) : !online ? (
							<span>Offline</span>
						) : null}
						{(skill.status === "conflict" || skill.status === "invalid") && (
							<span className={styles.attention}>Needs attention</span>
						)}
						{(canStartSharing || sharingSkillId) && (
							<button
								type="button"
								data-pill=""
								disabled={shareBlocked}
								title={sharingSkillId ? undefined : `Share ${skill.name} with all computers`}
								onClick={() => command("promote")}
							>
								{sharingSkillId ? "Sharing…" : "Share"}
							</button>
						)}
					</SkillSummary>
				)}
			</SkillHeader>
			{!csrfToken && (
				<p role="alert" className={styles.error}>
					Sign in again to read or change this skill. Your draft remains here.
				</p>
			)}
			{devices.isError && !isNetworkError(devices.error) && (
				<p role="alert" className={styles.error}>
					{describeApiError(devices.error)}{" "}
					<button className={styles.secondaryButton} type="button" onClick={() => void devices.refetch()}>
						Retry device metadata
					</button>
				</p>
			)}
			{inventory.isPending && !isUnavailable && (
				<p role="status" className={styles.notice}>
					Loading skill…
				</p>
			)}
			{isUnavailable && !inventory.data && (
				<p className={styles.notice}>Skill details will load when the connection returns.</p>
			)}
			{inventory.isError && !isNetworkError(inventory.error) && (
				<p role="alert" className={styles.error}>
					{describeApiError(inventory.error)}{" "}
					<button className={styles.secondaryButton} type="button" onClick={() => void inventory.refetch()}>
						Retry metadata
					</button>
				</p>
			)}
			{alias && skill?.sourceSkillId && (
				<p className={styles.notice}>
					This retained copy matches{" "}
					<Link to={`/devices/${deviceId}/local/${skill.sourceSkillId}`}>the original skill</Link>.
				</p>
			)}
			{following && skill?.sharedSkillId && (
				<p className={styles.notice}>
					This copy follows shared changes.{" "}
					<Link to={`/skills/${skill.sharedSkillId}`}>Edit the shared skill</Link>.
				</p>
			)}
			{skill?.relationship === "source" && sharedSkill?.isShared !== false && !sharedSkill?.isDeleted && (
				<p className={styles.notice}>
					The original in this location stays on this computer. Changes here do not synchronize.{" "}
					<Link to={`/skills/${skill.sharedSkillId}`}>Open the shared skill</Link> to edit it across computers.
				</p>
			)}
			{skill && (
				<>
					{!online && (!isUnavailable || revoked) && (
						<p className={styles.notice}>
							{revoked
								? `${computer} was removed from Skillhold, so this skill can't be read or changed.`
								: `Reconnect ${computer} to read or change this skill.`}
						</p>
					)}
					{skill.sharedSkillId && skill.relationship === "exception" && (
						<p className={styles.notice}>
							Kept separate from shared{" "}
							<Link to={`/skills/${skill.sharedSkillId}`}>{sharedName ?? "version"}</Link>.
						</p>
					)}
				</>
			)}
			{!inventory.isPending && inventory.data && !skill && (
				<p className={styles.notice}>This skill is no longer on {computer}.</p>
			)}
			{error != null && (!isNetworkError(error) || !isUnavailable) && (
				<p role="alert" className={styles.error}>
					{isNetworkError(error)
						? "The connection interrupted this action. Retry to check its result."
						: describeApiError(error)}{" "}
					{pending && (
						<button
							className={styles.secondaryButton}
							type="button"
							disabled={busy || !online || !csrfToken}
							onClick={() => void execute(pending)}
						>
							Retry same action
						</button>
					)}{" "}
					<button
						className={styles.secondaryButton}
						type="button"
						disabled={busy}
						onClick={() => {
							setPending(null);
							setError(null);
							void inventory.refetch();
						}}
					>
						Reload metadata
					</button>
				</p>
			)}
			{revision && skill?.revisionId && revision !== skill.revisionId && (
				<p role="status" className={styles.notice}>
					{computer} has a newer version. Your draft stays here. Saving checks the version you loaded; discard your
					changes to load the newer one.
				</p>
			)}
			{message && (
				<p role="status" className={styles.message}>
					{message}
				</p>
			)}
			{busy && (
				<p role="status" className={styles.line}>
					{pending?.action === "read" ? `Loading from ${computer}…` : `Waiting for ${computer}…`}
				</p>
			)}
			{renaming !== null && (
				<dialog
					ref={renameDialog}
					className="draft-dialog"
					aria-labelledby="rename-local-skill-title"
					onCancel={event => {
						event.preventDefault();
						closeRename();
					}}
				>
					<form
						className={styles.renameForm}
						onSubmit={event => {
							event.preventDefault();
							const next = renaming.trim();
							if (!next || next === name) return;
							closeRename();
							rename(next);
						}}
					>
						<h2 id="rename-local-skill-title">Rename skill</h2>
						<label>
							Skill name
							<input value={renaming} onChange={event => setRenaming(event.target.value)} required />
						</label>
						<div className="dialog-actions">
							<button className={styles.secondaryButton} type="button" onClick={closeRename}>
								Cancel
							</button>
							<button
								className={styles.primaryButton}
								disabled={!canRename || !renaming.trim() || renaming.trim() === name}
							>
								{dirty ? "Save name and draft" : "Save name"}
							</button>
						</div>
					</form>
				</dialog>
			)}
			{files && (
				<Suspense fallback={<p>Loading editor…</p>}>
					<SkillFilesEditor
						editSessionKey={`${deviceId}:${skillId}:${revision}`}
						files={files}
						onChange={next => {
							setFiles(next);
							setDirty(true);
						}}
						readOnly={!editable || busy || pending !== null}
						onSave={() => command("edit")}
						saving={busy}
						actions={
							(editable || dirty) && (
								<>
									<span className={styles.draftState} role="status" aria-hidden={!dirty}>
										Unsaved draft
									</span>
									<button
										className={styles.secondaryButton}
										type="button"
										disabled={!dirty || busy || pending !== null}
										onClick={discard}
									>
										Discard
									</button>
									{editable && (
										<button
											className={styles.primaryButton}
											type="button"
											disabled={!csrfToken || !online || busy || !dirty || pending !== null}
											onClick={() => command("edit")}
										>
											{dirty && busy ? "Saving…" : "Save"}
										</button>
									)}
								</>
							)
						}
					/>
				</Suspense>
			)}
		</div>
	);
}
