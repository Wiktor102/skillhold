import { useEffect, useId, useRef, useState } from "react";
import type { LibraryFileInput } from "../api/library";
import { fileBytes } from "../editor/files";
import styles from "./SkillFilesEditor.module.css";

function download(file: LibraryFileInput) {
	const url = URL.createObjectURL(new Blob([new Uint8Array(fileBytes(file)).buffer]));
	const anchor = document.createElement("a");
	anchor.href = url;
	anchor.download = file.relativePath.split("/").at(-1) ?? "file";
	anchor.click();
	URL.revokeObjectURL(url);
}

/** What you can do with the open file. */
export function FileOptionsMenu({
	file,
	readOnly,
	saving,
	onRename,
	onChange,
	onRemove
}: {
	file: LibraryFileInput;
	readOnly: boolean;
	saving: boolean;
	onRename: () => void;
	onChange: (file: LibraryFileInput) => void;
	onRemove: () => void;
}) {
	const [open, setOpen] = useState(false);
	const root = useRef<HTMLDivElement>(null);
	const trigger = useRef<HTMLButtonElement>(null);
	const id = useId();
	useEffect(() => {
		if (!open) return;
		function outside(event: PointerEvent) {
			if (!root.current?.contains(event.target as Node)) setOpen(false);
		}
		function escape(event: KeyboardEvent) {
			if (event.key === "Escape") {
				event.preventDefault();
				setOpen(false);
				trigger.current?.focus();
			}
		}
		document.addEventListener("pointerdown", outside);
		document.addEventListener("keydown", escape);
		return () => {
			document.removeEventListener("pointerdown", outside);
			document.removeEventListener("keydown", escape);
		};
	}, [open]);
	return (
		<div
			ref={root}
			className={styles.actionMenu}
			onBlur={event => {
				if (!event.currentTarget.contains(event.relatedTarget)) setOpen(false);
			}}
		>
			<button
				ref={trigger}
				type="button"
				className={styles.menuTrigger}
				aria-label="File options"
				title="File options"
				aria-expanded={open}
				aria-controls={id}
				onClick={() => setOpen(value => !value)}
			>
				•••
			</button>
			{open && (
				<div id={id} className={styles.menuPanel} role="group" aria-label="File options">
					{!readOnly && file.relativePath !== "SKILL.md" && (
						<button
							type="button"
							disabled={saving}
							onClick={() => {
								setOpen(false);
								trigger.current?.focus();
								onRename();
							}}
						>
							<svg className={styles.actionIcon} aria-hidden="true" focusable="false" viewBox="0 0 24 24">
								<path d="m5 15-1 5 5-1L20 8l-4-4L5 15Zm9-9 4 4" />
							</svg>
							Rename file…
						</button>
					)}
					<button
						type="button"
						onClick={() => {
							download(file);
							setOpen(false);
							trigger.current?.focus();
						}}
					>
						<svg className={styles.actionIcon} aria-hidden="true" focusable="false" viewBox="0 0 24 24">
							<path d="M12 3v11m0 0 4-4m-4 4-4-4M5 16v4h14v-4" />
						</svg>
						Download
					</button>
					{!readOnly && (
						<label className={styles.menuCheck}>
							<input
								type="checkbox"
								checked={file.isExecutable}
								onChange={event => onChange({ ...file, isExecutable: event.target.checked })}
							/>
							Executable
						</label>
					)}
					{!readOnly && (
						<button
							type="button"
							className={styles.dangerItem}
							disabled={file.relativePath === "SKILL.md"}
							onClick={() => {
								onRemove();
								setOpen(false);
								trigger.current?.focus();
							}}
						>
							<svg className={styles.actionIcon} aria-hidden="true" focusable="false" viewBox="0 0 24 24">
								<path d="M4 7h16M9 7V4h6v3m-9 0 1 13h10l1-13m-8 4v5m4-5v5" />
							</svg>
							Remove file
						</button>
					)}
				</div>
			)}
		</div>
	);
}
