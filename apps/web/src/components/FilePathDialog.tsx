import { useEffect, useId, useRef, useState } from "react";
import type { LibraryFileInput } from "../api/library";
import styles from "./SkillFilesEditor.module.css";

/** Names a new file, or renames the one at `originalPath`. */
export function FilePathDialog({
	files,
	originalPath,
	disabled,
	onClose,
	onSave
}: {
	files: LibraryFileInput[];
	originalPath: string | undefined;
	disabled: boolean;
	onClose: () => void;
	onSave: (path: string) => void;
}) {
	const dialog = useRef<HTMLDialogElement>(null);
	const titleId = useId();
	const [path, setPath] = useState(originalPath ?? "");
	const [error, setError] = useState("");
	useEffect(() => dialog.current?.showModal(), []);
	function save() {
		if (disabled) return;
		const next = path.trim();
		const taken = files.some(
			item => item.relativePath !== originalPath && item.relativePath.toLowerCase() === next.toLowerCase()
		);
		if (!next || taken) {
			setError("Choose a new file path.");
			return;
		}
		onSave(next);
		dialog.current?.close();
	}
	return (
		<dialog ref={dialog} className={`draft-dialog ${styles.pathDialog}`} aria-labelledby={titleId} onClose={onClose}>
			<form
				onSubmit={event => {
					event.preventDefault();
					save();
				}}
			>
				<h2 id={titleId}>{originalPath === undefined ? "New text file" : "Rename file"}</h2>
				<label className={styles.field}>
					File path
					<input
						value={path}
						onChange={event => setPath(event.target.value)}
						placeholder="references/notes.md"
						required
					/>
				</label>
				{error && (
					<p className={styles.fileError} role="alert">
						{error}
					</p>
				)}
				<div className="dialog-actions">
					<button type="button" onClick={() => dialog.current?.close()}>
						Cancel
					</button>
					<button type="submit" disabled={disabled || !path.trim()}>
						{originalPath === undefined ? "Create file" : "Rename file"}
					</button>
				</div>
			</form>
		</dialog>
	);
}
