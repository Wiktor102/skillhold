import { useEffect, useRef, useState } from "react";
import { useNavigate } from "react-router-dom";
import { useQueryClient } from "@tanstack/react-query";
import { mutateLibrary } from "../api/library";
import { refreshResources } from "../api/queries";
import { describeActionError } from "../api/request";
import { bytesToBase64, textFile } from "../editor/files";
import { useOperationId } from "../hooks/useOperationId";
import { useServerConnection } from "../hooks/useServerConnection";
import { useUnsavedChanges } from "../hooks/useUnsavedChanges";
import page from "../pages/LibraryPage.module.css";
import { Dialog } from "./Dialog";
import dialog from "./Dialog.module.css";

/** Creates a skill from scratch or from a ZIP. Keep it rendered while closed, so closing it does not lose the draft. */
export function CreateSkillDialog({
	open,
	csrfToken,
	onClose
}: {
	open: boolean;
	csrfToken: string | null;
	onClose: () => void;
}) {
	const { isUnavailable } = useServerConnection();
	const [importing, setImporting] = useState(false);
	const firstField = useRef<HTMLInputElement>(null);
	const [name, setName] = useState("");
	const [description, setDescription] = useState("");
	const [archive, setArchive] = useState<File | null>(null);
	const [busy, setBusy] = useState(false);
	const [error, setError] = useState<unknown>(null);
	const errorMessage = describeActionError(
		error,
		isUnavailable,
		"The connection interrupted this action. Submit again to check its result."
	);
	const [createdId, setCreatedId] = useState<string | null>(null);
	const clearUnsaved = useUnsavedChanges(!createdId && !!(name || description || archive));
	const operation = useOperationId();
	const navigate = useNavigate();
	const client = useQueryClient();
	useEffect(() => {
		if (createdId) {
			clearUnsaved();
			navigate(`/skills/${createdId}`);
		}
	}, [createdId, navigate, clearUnsaved]);

	async function create() {
		if (isUnavailable || !csrfToken || busy) return;
		setBusy(true);
		setError("");
		try {
			const content = importing && archive ? bytesToBase64(new Uint8Array(await archive.arrayBuffer())) : "";
			const operationId = operation.idFor(importing, name, importing ? content : description);
			const result = await mutateLibrary(
				importing ? "imports/archive" : "skills",
				importing
					? { operationId, name, archiveBase64: content }
					: {
							operationId,
							name,
							files: [
								textFile(
									"SKILL.md",
									`---\nname: ${name}\ndescription: ${JSON.stringify(description)}\n---\n\n# ${name}\n\n`
								)
							]
						},
				csrfToken
			);
			if (result.outcome === "conflict") {
				setError("This change created a conflict. Open the skill to choose a version.");
				return;
			}
			await refreshResources(client, "library");
			setCreatedId(result.skillId);
		} catch (error) {
			setError(error);
		} finally {
			setBusy(false);
		}
	}

	if (!open) return null;
	return (
		<Dialog title="New skill" busy={busy} initialFocus={firstField} onClose={onClose}>
			<form
				onSubmit={event => {
					event.preventDefault();
					void create();
				}}
			>
				<div className={dialog.tabs}>
					{["From scratch", "Import a ZIP"].map((label, i) => (
						<button
							key={label}
							type="button"
							aria-pressed={importing === !!i}
							disabled={busy}
							onClick={() => {
								setImporting(!!i);
								setError(null);
							}}
						>
							{label}
						</button>
					))}
				</div>
				{importing && (
					<label>
						ZIP file
						<input
							// A reopened dialog has a new, empty file input.
							ref={input => {
								if (input && archive && !input.files?.length) {
									const chosen = new DataTransfer();
									chosen.items.add(archive);
									input.files = chosen.files;
								}
							}}
							required
							disabled={busy}
							type="file"
							accept=".zip,application/zip"
							onChange={event => setArchive(event.target.files?.[0] ?? null)}
						/>
					</label>
				)}
				<label>
					Name
					<input
						ref={firstField}
						required
						readOnly={busy}
						value={name}
						onChange={event => setName(event.target.value)}
						pattern={"[a-z0-9][a-z0-9\\-]*"}
						placeholder="my-skill"
					/>
				</label>
				{importing ? (
					<p>The description comes from SKILL.md in the ZIP.</p>
				) : (
					<label>
						Description
						<input
							required
							readOnly={busy}
							value={description}
							onChange={event => setDescription(event.target.value)}
						/>
					</label>
				)}
				{errorMessage && <p role="alert">{errorMessage}</p>}
				<footer>
					<button className={page.primary} disabled={isUnavailable || busy}>
						{busy ? "Saving…" : importing ? "Import ZIP" : "Create skill"}
					</button>
				</footer>
			</form>
		</Dialog>
	);
}
