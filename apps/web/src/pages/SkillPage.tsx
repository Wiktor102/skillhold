import { SkillDelivery } from "../components/SkillDelivery";
import { SkillActions } from "../components/SkillActions";
import { SkillConflict, type SettledConflict } from "../components/SkillConflicts";
import { SkillHistory } from "../components/SkillHistory";
import { StopSharingDialog } from "../components/StopSharingDialog";
import { newOperationId } from "../api/operationId";
import { useCallback, useEffect, useRef, useState, type ReactNode } from "react";
import { Link, useLocation, useParams, useSearchParams } from "react-router-dom";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { exportUrl, getHistory, getSkill, getSnapshot, mutateLibrary } from "../api/library";
import { conflictsQuery, devicesQuery } from "../api/queries";
import { ApiRequestError, describeApiError, isNetworkError } from "../api/request";
import { sourceDeviceId } from "../api/revisionSource";
import { useServerConnection } from "../hooks/useServerConnection";
import { SkillFilesEditor } from "../components/SkillFilesEditor";
import { LibraryBackLink } from "../components/LibraryBackLink";
import { SkillHeader } from "../components/SkillHeader";
import { readDraft, writeDraft, type SharedDraft } from "../editor/files";
import { useUnsavedChanges } from "../hooks/useUnsavedChanges";
import styles from "./SkillPage.module.css";
export function SkillPage({ csrfToken, onSessionExpired }: { csrfToken: string | null; onSessionExpired?: () => void }) {
	const { skillId = "" } = useParams();
	return <SkillEditor key={skillId} skillId={skillId} csrfToken={csrfToken} onSessionExpired={onSessionExpired} />;
}
function SkillEditor({
	skillId,
	csrfToken,
	onSessionExpired
}: {
	skillId: string;
	csrfToken: string | null;
	onSessionExpired?: () => void;
}) {
	const client = useQueryClient();
	const { isUnavailable } = useServerConnection();
	const detail = useQuery({
		queryKey: ["library", skillId],
		queryFn: ({ signal }) => getSkill(skillId, signal)
	});
	const snapshot = useQuery({
		queryKey: ["library", skillId, "snapshot", detail.data?.skill.revisionId],
		queryFn: ({ signal }) => getSnapshot(skillId, detail.data?.skill.revisionId, signal),
		enabled: !!detail.data
	});
	const history = useQuery({
		queryKey: ["library", skillId, "history"],
		queryFn: ({ signal }) => getHistory(skillId, signal)
	});
	const conflicts = useQuery(conflictsQuery);
	const openConflicts = conflicts.data?.conflicts.filter(conflict => conflict.skillId === skillId) ?? [];
	const deviceList = useQuery(devicesQuery);
	const devices = deviceList.data?.devices;
	const findRevision = (revisionId: string | null) =>
		history.data?.revisions.find(revision => revision.revisionId === revisionId);
	const [revealed, setRevealed] = useState<{ conflictId: string } | null>(null);
	const [draft, setDraft] = useState<SharedDraft | null>(null);
	const [draftLoaded, setDraftLoaded] = useState(false);
	const [editorOpened, setEditorOpened] = useState(false);
	const [storageError, setStorageError] = useState("");
	const storageGeneration = useRef(0);
	const loadGeneration = useRef(0);
	const draftRef = useRef<SharedDraft | null>(null);
	const [editSession, setEditSession] = useState(0);
	const [busy, setBusy] = useState(false);
	const [message, setMessage] = useState<ReactNode>("");
	const [error, setError] = useState<unknown>(null);
	const [showHistory, setShowHistory] = useState(false);
	const [openedRevision, setOpenedRevision] = useState<{ revisionId: string; linked: boolean } | null>(null);
	const location = useLocation();
	const linkedRevision = findRevision(useSearchParams()[0].get("revision"));
	// Each visit to a version's link opens its changes once. After that, History opens and closes as usual.
	const [openedLink, setOpenedLink] = useState("");
	if (linkedRevision && openedLink !== location.key) {
		setOpenedLink(location.key);
		setShowHistory(true);
		setOpenedRevision({ revisionId: linkedRevision.revisionId, linked: true });
	}
	const [showStopSharing, setShowStopSharing] = useState(false);
	const [choosingComputer, setChoosingComputer] = useState(false);
	const [rename, setRename] = useState<{ name: string; version: SharedDraft } | null>(null);
	const renameDialog = useRef<HTMLDialogElement>(null);
	const renaming = rename !== null;
	const skill = detail.data?.skill;
	const isShared = skill?.isShared !== false;
	const isDeleted = skill?.isDeleted === true;
	const actionOperation = useRef<{ key: string; id: string } | null>(null);
	const base = snapshot.data;
	const current = !draftLoaded
		? null
		: (draft ??
			(base
				? {
						version: 1 as const,
						baseRevisionId: base.revisionId,
						name: base.name,
						files: base.files,
						operationId: ""
					}
				: null));
	const dirty = draft !== null;
	useUnsavedChanges(dirty || (rename !== null && rename.name !== rename.version.name));
	useEffect(() => {
		if (renaming) renameDialog.current?.showModal();
	}, [renaming]);
	function closeRename() {
		renameDialog.current?.close();
		setRename(null);
	}
	const loadDraft = useCallback(() => {
		const generation = ++loadGeneration.current;
		void readDraft(skillId)
			.then(saved => {
				if (generation === loadGeneration.current) {
					draftRef.current = saved;
					setDraft(saved);
					setDraftLoaded(true);
					setStorageError("");
				}
			})
			.catch(() => {
				if (generation === loadGeneration.current) {
					setStorageError(
						"Could not load your browser draft. Retry to recover it, or continue with an in-memory draft."
					);
				}
			});
	}, [skillId, setDraftLoaded]);
	useEffect(() => {
		const loadState = loadGeneration;
		loadDraft();
		return () => {
			loadState.current++;
		};
	}, [loadDraft]);
	function persist(next: SharedDraft | null) {
		const generation = ++storageGeneration.current;
		void writeDraft(skillId, next)
			.then(() => {
				if (generation === storageGeneration.current) setStorageError("");
			})
			.catch(() => {
				if (generation === storageGeneration.current)
					setStorageError(
						next
							? "Could not store your draft in this browser. Keep this page open until you save on the server or retry storage."
							: "Could not remove your browser draft. Retry removal before leaving, or it may reappear."
					);
			});
	}
	function retryStorage() {
		if (draftLoaded) persist(draft);
		else loadDraft();
	}
	function clearDraft() {
		loadGeneration.current++;
		draftRef.current = null;
		setDraft(null);
		persist(null);
	}

	useEffect(() => {
		const failure = detail.error ?? snapshot.error ?? history.error ?? conflicts.error;
		if (failure instanceof ApiRequestError && failure.status === 401) onSessionExpired?.();
	}, [detail.error, snapshot.error, history.error, conflicts.error, onSessionExpired]);
	// Saving a stale draft stores it as the other side of a conflict, where the choice about it is made.
	const draftInConflict = (conflict: { incomingRevisionId: string }) =>
		!!draft && findRevision(conflict.incomingRevisionId)?.operationId === draft.operationId;
	const draftIsInPanel = openConflicts.some(draftInConflict);
	const stale = !!current && !!detail.data && current.baseRevisionId !== detail.data.skill.revisionId && !draftIsInPanel;
	function change(patch: Partial<Pick<SharedDraft, "name" | "files">>, version = current) {
		if (!version) return;
		const operationId = newOperationId();
		loadGeneration.current++;
		const next = { ...(draftRef.current ?? version), ...patch, operationId };
		draftRef.current = next;
		setDraft(next);
		persist(next);
		setMessage("");
		return next;
	}
	async function mutate(action: "save" | "delete" | "restore", revisionId?: string, version = current) {
		if (isUnavailable || !version || !csrfToken || busy || !isShared) return;
		setBusy(true);
		setError("");
		setMessage("");
		try {
			const key = JSON.stringify([action, version.baseRevisionId, revisionId]);
			if (actionOperation.current?.key !== key) actionOperation.current = { key, id: newOperationId() };
			const operationId = action === "save" ? version.operationId || newOperationId() : actionOperation.current.id;
			const common = { operationId, expectedBaseRevisionId: version.baseRevisionId };
			const body =
				action === "save"
					? { ...common, name: version.name, files: version.files }
					: action === "restore"
						? { ...common, revisionId: revisionId! }
						: common;
			const result = await mutateLibrary(
				`skills/${skillId}/${action === "save" ? "revisions" : action}`,
				body,
				csrfToken
			);
			if (result.outcome === "conflict") {
				setMessage(
					"The shared version changed first, so your version was saved next to it. Choose which one to keep."
				);
				if (result.conflictId) setRevealed({ conflictId: result.conflictId });
				await Promise.all([
					client.invalidateQueries({ queryKey: ["conflicts"] }),
					client.invalidateQueries({ queryKey: ["library"] })
				]);
				return;
			}
			if (!result.revisionId) throw new Error("The server did not return a saved revision. Your draft is retained.");
			// Keep the editor frozen until accepted bytes replace its old base.
			await client.cancelQueries({ queryKey: ["library", skillId] });
			const accepted = await getSnapshot(skillId, result.revisionId);
			client.setQueryData(["library", skillId, "snapshot", result.revisionId], accepted);
			if (detail.data)
				client.setQueryData(["library", skillId], {
					...detail.data,
					skill: {
						...detail.data.skill,
						name: accepted.name,
						revisionId: accepted.revisionId,
						isDeleted: accepted.isTombstone
					}
				});
			clearDraft();
			setMessage(
				action === "save"
					? "Saved. Changes will sync to your devices."
					: action === "delete"
						? "Skill deleted. Its history remains available."
						: "Revision restored."
			);
			await client.invalidateQueries({ queryKey: ["library"] });
		} catch (error) {
			setError(error);
			if (error instanceof ApiRequestError && error.status === 401) onSessionExpired?.();
		} finally {
			setBusy(false);
		}
	}
	function settled({ conflict, revisionId, keptShared, message, createdSkill }: SettledConflict) {
		const saved = draftRef.current;
		if (saved && draftInConflict(conflict)) {
			// The server holds this draft, and the choice about it is made.
			setEditSession(value => value + 1);
			clearDraft();
		} else if (saved && keptShared && revisionId && saved.baseRevisionId === detail.data?.skill.revisionId) {
			// Keeping the shared version republishes the same files, so other unsaved edits still start from them.
			loadGeneration.current++;
			const next = { ...saved, baseRevisionId: revisionId, operationId: newOperationId() };
			draftRef.current = next;
			setDraft(next);
			persist(next);
		}
		setError(null);
		setMessage(
			createdSkill ? (
				<>
					{message} <Link to={`/skills/${createdSkill.skillId}`}>{createdSkill.name}</Link>.
				</>
			) : (
				message
			)
		);
		for (const key of ["conflicts", "library", "deployment", "activity"])
			void client.invalidateQueries({ queryKey: [key] });
	}
	function discard() {
		if (isUnavailable && !base) return;
		if (
			!dirty ||
			window.confirm(
				isUnavailable
					? "Discard your unsaved changes and return to the last loaded version?"
					: "Discard your unsaved changes and load the server version?"
			)
		) {
			setEditSession(value => value + 1);
			clearDraft();
			if (!isUnavailable) {
				void detail.refetch();
				void snapshot.refetch();
			}
			setMessage("");
		}
	}
	// The editor only holds the shared version, so it steps aside while there is another to choose from.
	const canFoldEditor = openConflicts.length > 0 && (editorOpened || !dirty || draftIsInPanel);
	const canSave = !isUnavailable && !!csrfToken && !busy && isShared;
	const canRename = !!current && !busy && isShared && (!isDeleted || dirty);
	const canChangeSharing = !isUnavailable && !!csrfToken && !!current && !busy && !dirty && !isDeleted;
	return (
		<div className={styles.page}>
			<LibraryBackLink />
			<SkillHeader
				title={skill?.name ?? "Skill"}
				description={skill?.description}
				menu={
					<SkillActions label="Skill actions">
						<button
							disabled={!canRename}
							onClick={() => current && setRename({ name: current.name, version: current })}
						>
							<svg aria-hidden="true" focusable="false" viewBox="0 0 24 24">
								<path d="m15 5 4 4M4 20l4-1 12-12a2.83 2.83 0 0 0-4-4L4 15l-1 5h1Z" />
							</svg>
							Rename
						</button>
						<a href={isUnavailable ? undefined : exportUrl(skillId)} aria-disabled={isUnavailable || undefined}>
							<svg aria-hidden="true" focusable="false" viewBox="0 0 24 24">
								<path d="M12 3v11m0 0 4-4m-4 4-4-4M5 16v4h14v-4" />
							</svg>
							Export ZIP
						</a>
						<button onClick={() => setShowHistory(value => !value)} aria-expanded={showHistory}>
							<svg aria-hidden="true" focusable="false" viewBox="0 0 24 24">
								<path d="M3 5v5h5M3.5 10a8.5 8.5 0 1 1 1.4 7M12 7.5V12l3 2" />
							</svg>
							History
						</button>
						<button disabled={isUnavailable || busy} onClick={() => void detail.refetch()}>
							<svg aria-hidden="true" focusable="false" viewBox="0 0 24 24">
								<path d="M21 4v6h-6M3 20v-6h6M20.7 10a9 9 0 0 0-15-4.7L3.5 8m-.2 6a9 9 0 0 0 15 4.7l2.2-2.7" />
							</svg>
							Refresh
						</button>
						{skill && isShared && !isDeleted && (
							<button data-danger disabled={!canChangeSharing} onClick={() => setShowStopSharing(true)}>
								<svg aria-hidden="true" focusable="false" viewBox="0 0 24 24">
									<path d="M10 13a4 4 0 0 0 5.7 0l4-4A4 4 0 0 0 14 3.3L12 5m0 14-2 1.7A4 4 0 0 1 4.3 15l4-4a4 4 0 0 1 5.7 0M3 3l18 18" />
								</svg>
								Stop sharing…
							</button>
						)}
						{skill && isShared && !isDeleted && (
							<button
								data-danger
								disabled={!canChangeSharing}
								onClick={() => {
									if (
										window.confirm(
											"Delete this shared skill from the library and all shared installations? Device-specific versions are preserved."
										)
									)
										void mutate("delete");
								}}
							>
								<svg aria-hidden="true" focusable="false" viewBox="0 0 24 24">
									<path d="M4 7h16M9 7V4h6v3m-9 0 1 13h10l1-13m-8 4v5m4-5v5" />
								</svg>
								Delete shared skill…
							</button>
						)}
					</SkillActions>
				}
			>
				{skill && (
					<SkillDelivery
						skillId={skillId}
						name={skill.name}
						revisionId={skill.revisionId}
						sharingStopped={!isShared}
						isDeleted={isDeleted}
						choosingComputer={choosingComputer && !isShared && !isDeleted}
						action={
							!isDeleted &&
							!isShared && (
								<button
									type="button"
									data-pill=""
									disabled={!canChangeSharing}
									aria-expanded={choosingComputer}
									onClick={() => setChoosingComputer(value => !value)}
								>
									Start sharing
								</button>
							)
						}
						csrfToken={csrfToken}
						conflicts={
							new Map(
								openConflicts.flatMap(conflict => {
									const deviceId = sourceDeviceId(findRevision(conflict.incomingRevisionId)?.source);
									return deviceId ? [[deviceId, conflict.conflictId]] : [];
								})
							)
						}
						checkingConflicts={conflicts.isPending || (openConflicts.length > 0 && history.isPending)}
						onChooseVersion={conflictId => setRevealed({ conflictId })}
						onSessionExpired={onSessionExpired}
					/>
				)}
			</SkillHeader>
			{openConflicts.map(conflict => (
				<SkillConflict
					key={conflict.conflictId}
					conflict={conflict}
					shared={base}
					revisions={history.data?.revisions}
					devices={devices}
					loadError={history.error ?? deviceList.error}
					onReload={() => {
						void history.refetch();
						void deviceList.refetch();
					}}
					isShared={isShared}
					csrfToken={csrfToken}
					revealed={revealed}
					onSettled={settled}
					onSessionExpired={onSessionExpired}
				/>
			))}
			{conflicts.isError && !isNetworkError(conflicts.error) && (
				<p role="alert" className={styles.alert}>
					Couldn't check for conflicting versions. {describeApiError(conflicts.error)}{" "}
					<button className={styles.ghost} onClick={() => void conflicts.refetch()}>
						Retry
					</button>
				</p>
			)}
			{!isUnavailable && (detail.isPending || snapshot.isPending) ? (
				<p role="status" className={styles.line}>
					Loading skill…
				</p>
			) : null}
			{isUnavailable && !current && (
				<p className={styles.line}>Skill details will load when the connection returns.</p>
			)}
			{[detail.error, snapshot.error].some(error => error && !isNetworkError(error)) && (
				<p role="alert" className={styles.alert}>
					{describeApiError([detail.error, snapshot.error].find(error => error && !isNetworkError(error)))}{" "}
					<button
						className={styles.ghost}
						onClick={() => {
							void detail.refetch();
							void snapshot.refetch();
						}}
					>
						Retry
					</button>
				</p>
			)}
			{storageError && (
				<p role="alert" className={styles.alert}>
					{storageError} <button onClick={retryStorage}>Retry draft storage</button>
					{!draftLoaded && (
						<button
							onClick={() => {
								loadGeneration.current++;
								setDraftLoaded(true);
							}}
						>
							Continue without recovered draft
						</button>
					)}
				</p>
			)}
			{!draftLoaded && !storageError && (
				<p role="status" className={styles.line}>
					Loading browser draft…
				</p>
			)}
			{stale && (
				<div className={styles.notice} role="status">
					<strong>Newer version on the server.</strong>
					<span>The server has a newer revision. Your draft is unchanged.</span>{" "}
					<button className={styles.ghost} onClick={discard} disabled={isUnavailable}>
						Discard draft and reload
					</button>
					<span className={styles.hint}>Save this draft to compare the two and choose.</span>
				</div>
			)}
			{!!error && (!isNetworkError(error) || !isUnavailable) && (
				<p role="alert" className={styles.alert}>
					{isNetworkError(error)
						? "The connection interrupted this action. Retry to check its result. Your draft is retained."
						: describeApiError(error)}
				</p>
			)}
			{message && (
				<p role="status" className={styles.message}>
					{message}
				</p>
			)}
			{showStopSharing && current && csrfToken && (
				<StopSharingDialog
					skillId={skillId}
					revisionId={current.baseRevisionId}
					csrfToken={csrfToken}
					onClose={() => setShowStopSharing(false)}
					onStopped={() =>
						setMessage("Sharing stopped. Offline devices will apply your choice when they reconnect.")
					}
					onSessionExpired={onSessionExpired}
				/>
			)}
			{showHistory && (
				<SkillHistory
					skillId={skillId}
					name={skill?.name}
					revisionId={skill?.revisionId}
					revisions={history.data?.revisions}
					devices={devices}
					error={history.error}
					canRestore={!isUnavailable && isShared && !busy && !dirty && !!csrfToken}
					opened={openedRevision}
					onOpen={revisionId => setOpenedRevision(revisionId ? { revisionId, linked: false } : null)}
					onRestore={revisionId => {
						if (window.confirm("Restore this version as the current shared skill?"))
							void mutate("restore", revisionId);
					}}
				/>
			)}
			{rename && (
				<dialog
					ref={renameDialog}
					className="draft-dialog"
					aria-labelledby="rename-skill-title"
					onCancel={event => {
						event.preventDefault();
						closeRename();
					}}
				>
					<form
						className={styles.renameForm}
						onSubmit={event => {
							event.preventDefault();
							const name = rename.name.trim();
							if (!canRename || !name || name === rename.version.name) return;
							const renamed = change({ name }, rename.version);
							closeRename();
							if (canSave && renamed) void mutate("save", undefined, renamed);
						}}
					>
						<h2 id="rename-skill-title">Rename skill</h2>
						<label>
							Skill name
							<input
								value={rename.name}
								onChange={event => setRename({ ...rename, name: event.target.value })}
								required
							/>
						</label>
						<div className="dialog-actions">
							<button className={styles.ghost} type="button" onClick={closeRename}>
								Cancel
							</button>
							<button
								className={styles.save}
								disabled={!canRename || !rename.name.trim() || rename.name.trim() === rename.version.name}
							>
								{canSave ? (dirty ? "Save name and draft" : "Save name") : "Keep in draft"}
							</button>
						</div>
					</form>
				</dialog>
			)}
			{current && canFoldEditor && (
				<div className={styles.fold}>
					<strong>Files</strong>
					<span>
						{draftIsInPanel ? "Your edits" : "Shared version"}, {current.files.length}{" "}
						{current.files.length === 1 ? "file" : "files"}
					</span>
					<button
						type="button"
						aria-expanded={editorOpened}
						disabled={editorOpened && dirty && !draftIsInPanel}
						onClick={() => setEditorOpened(value => !value)}
					>
						{editorOpened ? "Close editor" : "Open editor"}
						<svg aria-hidden="true" focusable="false" viewBox="0 0 24 24">
							<path d="m6 9 6 6 6-6" />
						</svg>
					</button>
				</div>
			)}
			{current && (editorOpened || !canFoldEditor) && (
				<SkillFilesEditor
					editSessionKey={`${current.baseRevisionId}:${editSession}`}
					files={current.files}
					onChange={files => change({ files })}
					readOnly={!isShared || busy || (isDeleted && !dirty)}
					onSave={() => {
						if (dirty && !renaming && !showStopSharing) void mutate("save");
					}}
					saving={busy}
					actions={
						(isShared || dirty) && (
							<>
								<span className={styles.draftState} role="status" aria-hidden={!dirty}>
									Unsaved draft
								</span>
								<button
									type="button"
									className={styles.ghost}
									disabled={!dirty || busy || (isUnavailable && !base)}
									onClick={discard}
								>
									Discard
								</button>
								<button
									type="button"
									className={styles.save}
									disabled={!dirty || !canSave}
									onClick={() => void mutate("save")}
								>
									{dirty && busy ? "Saving…" : "Save"}
								</button>
							</>
						)
					}
				/>
			)}
		</div>
	);
}
