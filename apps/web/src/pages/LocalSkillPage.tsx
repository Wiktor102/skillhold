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
import { SkillActions } from "../components/SkillActions";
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
					setMessage(request.action === "edit" ? "Saved on this computer." : "Loaded from the owning device.");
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
	return (
		<div className={styles.page}>
			<LibraryBackLink />
			<header className={styles.header}>
				<div className={styles.heading}>
					<div className={styles.titleBlock}>
						<h1>{skill?.name ?? "Machine-local skill"}</h1>
						{files && revision && (
							<span className={`${styles.statusPill} ${dirty ? styles.statusDraft : styles.statusSaved}`}>
								{dirty ? "Unsaved draft" : "Saved"}
							</span>
						)}
					</div>
					<p className={styles.subline}>
						{following
							? "Shared delivery on this computer"
							: personal
								? `Not shared · Only on ${owner?.name ?? "this computer"}`
								: skill
									? builtinLabel(skill)
									: "Built-in"}
					</p>
				</div>
				{skill && (
					<div className={styles.actions}>
						<button
							className={styles.secondaryButton}
							type="button"
							disabled={!csrfToken || !online || busy || dirty || pending !== null}
							onClick={() => command("read")}
						>
							{files ? "Reload from computer" : "Read from computer"}
						</button>
						{(canStartSharing || sharingSkillId) && (
							<button
								className={styles.primaryButton}
								type="button"
								disabled={
									!canStartSharing ||
									!csrfToken ||
									!online ||
									busy ||
									dirty ||
									!skill.revisionId ||
									pending !== null
								}
								onClick={() => command("promote")}
							>
								{sharingSkillId ? "Publishing…" : "Start sharing"}
							</button>
						)}
					</div>
				)}
			</header>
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
					Loading metadata…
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
								? "This device is revoked. Local actions are unavailable."
								: "Reconnect this computer to read or change this skill."}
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
				<p className={styles.notice}>This skill is absent from the device inventory.</p>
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
					The device reports a different revision. Your draft remains here. Save will check the loaded revision;
					discard your changes and read again to load the device copy.
				</p>
			)}
			{message && (
				<p role="status" className={styles.message}>
					{message}
				</p>
			)}
			{busy && (
				<p role="status" className={styles.line}>
					Waiting for the owning device…
				</p>
			)}
			{files && (
				<section className={styles.editorCard}>
					<div className={styles.controls}>
						<label>
							Skill name
							<input
								value={name}
								disabled={!editable || busy || pending !== null}
								onChange={event => {
									setName(event.target.value);
									setDirty(true);
								}}
							/>
						</label>
						{editable && (
							<button
								className={styles.primaryButton}
								type="button"
								disabled={!csrfToken || !online || busy || !dirty || pending !== null}
								onClick={() => command("edit")}
							>
								Save
							</button>
						)}
						{dirty && (
							<button
								className={styles.secondaryButton}
								type="button"
								disabled={busy || pending !== null}
								onClick={() => {
									if (window.confirm("Discard this local draft?")) {
										setFiles(null);
										setRevision(null);
										setDirty(false);
									}
								}}
							>
								Discard draft
							</button>
						)}
					</div>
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
						/>
					</Suspense>
				</section>
			)}
			{skill && (
				<div className={styles.footer}>
					<details>
						<summary>Computer details</summary>
						<dl className={styles.metaGrid}>
							<div>
								<dt>Status</dt>
								<dd>{skill.status}</dd>
							</div>
							<div>
								<dt>Computer</dt>
								<dd>
									{revoked
										? "Revoked"
										: isUnavailable
											? lastSeenLabel(owner?.lastSeenAt)
											: online
												? "Online"
												: "Offline"}
								</dd>
							</div>
						</dl>
						{skill.location && (
							<details>
								<summary>Location</summary>
								<code>{skill.location}</code>
							</details>
						)}
					</details>
					{skill && editable && (
						<SkillActions>
							{skill.sharedSkillId && !canReshare ? (
								<Link to={`/skills/${skill.sharedSkillId}`}>Manage sharing</Link>
							) : null}
							<button
								type="button"
								data-danger
								disabled={!csrfToken || !online || busy || dirty || !skill.revisionId || pending !== null}
								onClick={() => {
									if (window.confirm("Delete this skill from this computer?")) command("delete");
								}}
							>
								Delete from this computer
							</button>
						</SkillActions>
					)}
				</div>
			)}
		</div>
	);
}
