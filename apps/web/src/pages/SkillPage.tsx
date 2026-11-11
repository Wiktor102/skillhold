import { SkillDelivery } from "../components/SkillDelivery";
import { StopSharingDialog } from "../components/StopSharingDialog";
import { newOperationId } from "../api/operationId";
import { useEffect, useRef, useState } from "react";
import { Link, useParams } from "react-router-dom";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { exportUrl, getHistory, getSkill, getSnapshot, mutateLibrary } from "../api/library";
import { ApiRequestError, describeApiError, isNetworkError } from "../api/request";
import { useServerConnection } from "../hooks/useServerConnection";
import { SkillFilesEditor } from "../components/SkillFilesEditor";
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
	const [draft, setDraft] = useState<SharedDraft | null>(null);
	const [draftLoaded, setDraftLoaded] = useState(false);
	const [storageError, setStorageError] = useState("");
	const storageGeneration = useRef(0);
	const loadGeneration = useRef(0);
	const draftRef = useRef<SharedDraft | null>(null);
	const [editSession, setEditSession] = useState(0);
	const [busy, setBusy] = useState(false);
	const [message, setMessage] = useState("");
	const [error, setError] = useState<unknown>(null);
	const [showHistory, setShowHistory] = useState(false);
	const [showStopSharing, setShowStopSharing] = useState(false);
	const isShared = detail.data?.skill.isShared !== false;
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
	useUnsavedChanges(dirty);
	useEffect(() => {
		const loadState = loadGeneration;
		const generation = ++loadState.current;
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
		return () => {
			loadState.current++;
		};
	}, [skillId]);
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
		else {
			const generation = ++loadGeneration.current;
			void readDraft(skillId)
				.then(saved => {
					if (generation !== loadGeneration.current) return;
					draftRef.current = saved;
					setDraft(saved);
					setDraftLoaded(true);
					setStorageError("");
				})
				.catch(() => {
					if (generation !== loadGeneration.current) return;
					setStorageError(
						"Could not load your browser draft. Retry to recover it, or continue with an in-memory draft."
					);
				});
		}
	}
	useEffect(() => {
		const failure = detail.error ?? snapshot.error ?? history.error;
		if (failure instanceof ApiRequestError && failure.status === 401) onSessionExpired?.();
	}, [detail.error, snapshot.error, history.error, onSessionExpired]);
	const stale = !!current && !!detail.data && current.baseRevisionId !== detail.data.skill.revisionId;
	function change(patch: Partial<Pick<SharedDraft, "name" | "files">>) {
		if (!current) return;
		const operationId = newOperationId();
		loadGeneration.current++;
		const next = { ...(draftRef.current ?? current), ...patch, operationId };
		draftRef.current = next;
		setDraft(next);
		persist(next);
		setMessage("");
	}
	async function mutate(action: "save" | "delete" | "restore", revisionId?: string) {
		if (isUnavailable || !current || !csrfToken || busy || !isShared) return;
		setBusy(true);
		setError("");
		setMessage("");
		try {
			const key = JSON.stringify([action, current.baseRevisionId, revisionId]);
			if (actionOperation.current?.key !== key) actionOperation.current = { key, id: newOperationId() };
			const operationId = action === "save" ? current.operationId || newOperationId() : actionOperation.current.id;
			const common = { operationId, expectedBaseRevisionId: current.baseRevisionId };
			const body =
				action === "save"
					? { ...common, name: current.name, files: current.files }
					: action === "restore"
						? { ...common, revisionId: revisionId! }
						: common;
			const result = await mutateLibrary(
				`skills/${skillId}/${action === "save" ? "revisions" : action}`,
				body,
				csrfToken
			);
			if (result.outcome === "conflict") {
				setError("Your version was preserved as a conflict. Resolve it in Conflicts.");
				await client.invalidateQueries({ queryKey: ["conflicts"] });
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
			loadGeneration.current++;
			draftRef.current = null;
			setDraft(null);
			persist(null);
			setMessage(
				action === "save"
					? "Saved. Changes will sync to your computers."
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
			loadGeneration.current++;
			draftRef.current = null;
			setDraft(null);
			persist(null);
			if (!isUnavailable) {
				void detail.refetch();
				void snapshot.refetch();
			}
			setMessage("");
		}
	}
	return (
		<div className={styles.page}>
			<Link to="/" className={styles.crumb}>
				← Library
			</Link>
			<header className={styles.header}>
				<div className={styles.titleBlock}>
					<h1>{detail.data?.skill.name ?? "Skill"}</h1>
					{current && (
						<span
							className={`${styles.statusPill} ${dirty ? styles.statusDraft : styles.statusSaved} ${detail.data?.skill.isDeleted ? styles.statusDeleted : ""}`}
						>
							{dirty ? "Unsaved draft" : "Saved"}
							{detail.data?.skill.isDeleted ? " · Deleted" : ""}
						</span>
					)}
				</div>
				<div className={styles.actions}>
					<a
						className={styles.ghost}
						href={isUnavailable ? undefined : exportUrl(skillId)}
						aria-disabled={isUnavailable || undefined}
					>
						Export ZIP
					</a>
					<button className={styles.ghost} onClick={() => void detail.refetch()} disabled={isUnavailable || busy}>
						Refresh
					</button>
					<button
						className={styles.ghost}
						onClick={() => setShowHistory(!showHistory)}
						aria-expanded={showHistory}
					>
						History
					</button>
				</div>
			</header>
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
					<span className={styles.hint}>Save this draft to preserve it as a conflict.</span>
				</div>
			)}
			{!!error && (!isNetworkError(error) || !isUnavailable) && (
				<p role="alert" className={styles.alert}>
					{isNetworkError(error)
						? "The connection interrupted this action. Retry to check its result. Your draft is retained."
						: describeApiError(error)}{" "}
					<Link to="/conflicts">Open Conflicts</Link>
				</p>
			)}
			{message && (
				<p role="status" className={styles.message}>
					{message}
				</p>
			)}
			{!isShared && (
				<p role="status">Sharing has stopped. Independent copies are listed under their computers in the Library.</p>
			)}
			{current && (
				<>
					<div className={styles.controls}>
						<label>
							Skill name
							<input
								value={current.name}
								disabled={!isShared || busy || (detail.data?.skill.isDeleted && !dirty)}
								onChange={event => change({ name: event.target.value })}
							/>
						</label>
						<button
							className={styles.save}
							disabled={isUnavailable || !isShared || !dirty || busy || !csrfToken}
							onClick={() => void mutate("save")}
						>
							{busy ? "Saving…" : "Save"}
						</button>
						{dirty && (
							<button className={styles.ghost} disabled={busy || (isUnavailable && !base)} onClick={discard}>
								Discard changes
							</button>
						)}
					</div>
					<SkillFilesEditor
						editSessionKey={`${current.baseRevisionId}:${editSession}`}
						files={current.files}
						onChange={files => change({ files })}
						readOnly={!isShared || busy || (detail.data?.skill.isDeleted && !dirty)}
						onSave={() => {
							if (dirty) void mutate("save");
						}}
						saving={busy}
					/>
					<div className={styles.footer}>
						{isShared && (
							<details className="skill-actions">
								<summary aria-label="Skill actions">•••</summary>
								<div className="skill-action-menu">
									<button
										disabled={
											isUnavailable || busy || dirty || !csrfToken || detail.data?.skill.isDeleted
										}
										onClick={() => setShowStopSharing(true)}
									>
										Stop sharing…
									</button>
									<button
										className={styles.danger}
										disabled={
											isUnavailable || busy || dirty || !csrfToken || detail.data?.skill.isDeleted
										}
										onClick={() => {
											if (
												window.confirm(
													"Delete this shared skill from the library and all shared installations? Computer-specific versions are preserved."
												)
											)
												void mutate("delete");
										}}
									>
										Delete shared skill…
									</button>
								</div>
							</details>
						)}
					</div>
				</>
			)}
			{detail.data && (
				<SkillDelivery
					skillId={skillId}
					name={detail.data.skill.name}
					revisionId={detail.data.skill.revisionId}
					sharingStopped={!isShared}
					isDeleted={detail.data.skill.isDeleted}
					csrfToken={csrfToken}
					onSessionExpired={onSessionExpired}
				/>
			)}
			{showStopSharing && current && csrfToken && (
				<StopSharingDialog
					skillId={skillId}
					revisionId={current.baseRevisionId}
					csrfToken={csrfToken}
					onClose={() => setShowStopSharing(false)}
					onStopped={() =>
						setMessage("Sharing stopped. Computer-specific copies will update when each computer reconnects.")
					}
					onSessionExpired={onSessionExpired}
				/>
			)}
			{showHistory && (
				<section className={styles.history} aria-label="History">
					<h2>History</h2>
					{history.isPending && <p className={styles.line}>Loading history…</p>}
					{history.isError && !isNetworkError(history.error) && (
						<p role="alert">{describeApiError(history.error)}</p>
					)}
					<ul>
						{history.data?.revisions.map(revision => (
							<li key={revision.revisionId}>
								<span>
									{new Date(revision.createdAt).toLocaleString()} · {revision.name} ·{" "}
									{revision.isTombstone ? "Deleted" : revision.source}
								</span>
								<a
									className={styles.ghost}
									href={isUnavailable ? undefined : exportUrl(skillId, revision.revisionId)}
									aria-disabled={isUnavailable || undefined}
								>
									Export
								</a>
								<button
									className={styles.ghost}
									disabled={
										isUnavailable ||
										!isShared ||
										busy ||
										dirty ||
										!csrfToken ||
										revision.isTombstone ||
										revision.revisionId === detail.data?.skill.revisionId
									}
									onClick={() => {
										if (window.confirm("Restore this revision as the current shared skill?"))
											void mutate("restore", revision.revisionId);
									}}
								>
									Restore
								</button>
							</li>
						))}
					</ul>
				</section>
			)}
		</div>
	);
}
