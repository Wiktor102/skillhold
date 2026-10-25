import { lazy, Suspense, useEffect, useId, useLayoutEffect, useRef, useState } from "react";
import type { LibraryFileInput } from "../api/library";
import { bytesToBase64, decodeText, fileBytes, textFile, updateText } from "../editor/files";
import styles from "./SkillFilesEditor.module.css";
const CodeEditor = lazy(() => import("../editor/CodeEditor"));
const MarkdownPreview = lazy(() => import("./MarkdownPreview"));
export interface SkillFilesEditorProps {
	files: LibraryFileInput[];
	onChange: (files: LibraryFileInput[]) => void;
	readOnly?: boolean;
	onSave?: () => void;
	saving?: boolean;
	editSessionKey?: string | number;
}
export function SkillFilesEditor({
	files,
	onChange,
	readOnly = false,
	onSave,
	saving = false,
	editSessionKey
}: SkillFilesEditorProps) {
	const latest = useRef({ files, onChange, readOnly, saving });
	const uploadGeneration = useRef(0);
	useLayoutEffect(() => {
		latest.current = { files, onChange, readOnly, saving };
	});
	useLayoutEffect(() => {
		uploadGeneration.current += 1;
		return () => {
			uploadGeneration.current += 1;
		};
	}, [editSessionKey, readOnly, saving]);
	const [selected, setSelected] = useState("SKILL.md");
	const [preview, setPreview] = useState(false);
	const [actionsOpen, setActionsOpen] = useState(false);
	const [path, setPath] = useState("");
	const [error, setError] = useState("");
	const actionsRoot = useRef<HTMLDivElement>(null);
	const actionsTrigger = useRef<HTMLButtonElement>(null);
	const actionsId = useId();
	const file = files.find(item => item.relativePath === selected) ?? files[0];
	const text = file ? decodeText(file) : null;
	useEffect(() => {
		if (!actionsOpen) return;
		function outside(event: PointerEvent) {
			if (!actionsRoot.current?.contains(event.target as Node)) setActionsOpen(false);
		}
		function escape(event: KeyboardEvent) {
			if (event.key === "Escape") {
				event.preventDefault();
				setActionsOpen(false);
				actionsTrigger.current?.focus();
			}
		}
		document.addEventListener("pointerdown", outside);
		document.addEventListener("keydown", escape);
		return () => {
			document.removeEventListener("pointerdown", outside);
			document.removeEventListener("keydown", escape);
		};
	}, [actionsOpen]);
	useEffect(() => {
		function save(event: KeyboardEvent) {
			if (!event.defaultPrevented && (event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "s") {
				event.preventDefault();
				if (!readOnly && !saving) onSave?.();
			}
		}
		window.addEventListener("keydown", save);
		return () => window.removeEventListener("keydown", save);
	}, [onSave, readOnly, saving]);
	function changeFiles(next: LibraryFileInput[]) {
		latest.current = { ...latest.current, files: next };
		onChange(next);
	}
	function add(next: LibraryFileInput) {
		if (!next.relativePath || files.some(item => item.relativePath.toLowerCase() === next.relativePath.toLowerCase())) {
			setError("Choose a new file path.");
			return;
		}
		changeFiles([...files, next]);
		setSelected(next.relativePath);
		setPath("");
		setError("");
	}
	function download() {
		if (!file) return;
		const url = URL.createObjectURL(new Blob([new Uint8Array(fileBytes(file)).buffer]));
		const anchor = document.createElement("a");
		anchor.href = url;
		anchor.download = file.relativePath.split("/").at(-1) ?? "file";
		anchor.click();
		URL.revokeObjectURL(url);
	}
	const extension = file?.relativePath.split(".").at(-1)?.toLowerCase();
	return (
		<section className={styles.editor} aria-label="Skill files">
			<aside className={styles.files}>
				<label className={styles.field}>
					File
					<select value={file?.relativePath ?? ""} onChange={event => setSelected(event.target.value)}>
						{files.map(item => (
							<option key={item.relativePath}>{item.relativePath}</option>
						))}
					</select>
				</label>
				<ul className={styles.rail}>
					{files.map(item => (
						<li key={item.relativePath}>
							<button
								type="button"
								className={file === item ? styles.activeFile : undefined}
								aria-pressed={file === item}
								onClick={() => setSelected(item.relativePath)}
							>
								{item.relativePath}
							</button>
						</li>
					))}
				</ul>
				{!readOnly && (
					<>
						<form
							className={styles.miniForm}
							onSubmit={event => {
								event.preventDefault();
								add(textFile(path.trim(), ""));
							}}
						>
							<label className={styles.field}>
								New file path
								<input
									value={path}
									onChange={event => setPath(event.target.value)}
									placeholder="references/notes.md"
								/>
							</label>
							<button className={styles.small} disabled={!path.trim()}>
								Add text file
							</button>
						</form>
						{file && file.relativePath !== "SKILL.md" && (
							<form
								className={styles.miniForm}
								key={file.relativePath}
								onSubmit={event => {
									event.preventDefault();
									const nextPath = String(new FormData(event.currentTarget).get("path") ?? "").trim();
									if (
										!nextPath ||
										files.some(
											item =>
												item !== file && item.relativePath.toLowerCase() === nextPath.toLowerCase()
										)
									) {
										setError("Choose a new file path.");
										return;
									}
									changeFiles(
										files.map(item => (item === file ? { ...item, relativePath: nextPath } : item))
									);
									setSelected(nextPath);
									setError("");
								}}
							>
								<label className={styles.field}>
									File path
									<input name="path" required defaultValue={file.relativePath} />
								</label>
								<button className={styles.small}>Rename file</button>
							</form>
						)}
						<label className={styles.upload}>
							Upload files
							<input
								type="file"
								multiple
								onChange={async event => {
									const uploaded = Array.from(event.target.files ?? []);
									const generation = uploadGeneration.current;
									const active = () =>
										generation === uploadGeneration.current &&
										!latest.current.readOnly &&
										!latest.current.saving;
									try {
										const inputs = await Promise.all(
											uploaded.map(async item => ({
												relativePath: item.name,
												contentBase64: bytesToBase64(new Uint8Array(await item.arrayBuffer())),
												isExecutable: false
											}))
										);
										if (!active()) return;
										const current = latest.current;
										const paths = new Set(current.files.map(item => item.relativePath.toLowerCase()));
										for (const item of inputs) {
											const key = item.relativePath.toLowerCase();
											if (paths.has(key)) {
												setError("A file with that name already exists.");
												return;
											}
											paths.add(key);
										}
										const next = [...current.files, ...inputs];
										latest.current = { ...current, files: next };
										current.onChange(next);
										setError("");
										if (inputs[0]) setSelected(inputs[0].relativePath);
									} catch {
										if (active()) setError("Could not read the uploaded files. Try again.");
									}
								}}
							/>
						</label>
					</>
				)}
				{error && <p role="alert">{error}</p>}
			</aside>
			<div className={styles.content}>
				{file ? (
					<>
						<div className={styles.toolbar}>
							<strong>{file.relativePath}</strong>
							{extension === "md" && text !== null && (
								<button
									type="button"
									className={`${preview ? styles.activeToggle : styles.small} ${styles.previewToggle}`}
									aria-pressed={preview}
									onClick={() => setPreview(!preview)}
								>
									<svg
										className={styles.actionIcon}
										aria-hidden="true"
										focusable="false"
										viewBox="0 0 24 24"
									>
										<path d="M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12Z" />
										<circle cx="12" cy="12" r="3" />
									</svg>
									Preview
								</button>
							)}
							<div
								ref={actionsRoot}
								className={styles.actionMenu}
								onBlur={event => {
									if (!event.currentTarget.contains(event.relatedTarget)) setActionsOpen(false);
								}}
							>
								<button
									ref={actionsTrigger}
									type="button"
									className={styles.menuTrigger}
									aria-label="File options"
									title="File options"
									aria-expanded={actionsOpen}
									aria-controls={actionsId}
									onClick={() => setActionsOpen(value => !value)}
								>
									•••
								</button>
								{actionsOpen && (
									<div id={actionsId} className={styles.menuPanel} role="group" aria-label="File options">
										<button
											type="button"
											onClick={() => {
												download();
												setActionsOpen(false);
												actionsTrigger.current?.focus();
											}}
										>
											<svg
												className={styles.actionIcon}
												aria-hidden="true"
												focusable="false"
												viewBox="0 0 24 24"
											>
												<path d="M12 3v11m0 0 4-4m-4 4-4-4M5 16v4h14v-4" />
											</svg>
											Download
										</button>
										{!readOnly && (
											<label className={styles.menuCheck}>
												<input
													type="checkbox"
													checked={file.isExecutable}
													onChange={event =>
														changeFiles(
															files.map(item =>
																item === file
																	? { ...item, isExecutable: event.target.checked }
																	: item
															)
														)
													}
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
													changeFiles(files.filter(item => item !== file));
													setActionsOpen(false);
													actionsTrigger.current?.focus();
												}}
											>
												<svg
													className={styles.actionIcon}
													aria-hidden="true"
													focusable="false"
													viewBox="0 0 24 24"
												>
													<path d="M4 7h16M9 7V4h6v3m-9 0 1 13h10l1-13m-8 4v5m4-5v5" />
												</svg>
												Remove file
											</button>
										)}
									</div>
								)}
							</div>
						</div>
						{text === null ? (
							<p className={styles.binary}>
								Binary file, {fileBytes(file).length} bytes. Download to inspect it.
							</p>
						) : (
							<Suspense fallback={<p>Loading editor…</p>}>
								{preview && extension === "md" ? (
									<MarkdownPreview text={text} />
								) : (
									<CodeEditor
										key={file.relativePath}
										value={text}
										readOnly={readOnly}
										extension={extension}
										onChange={value =>
											changeFiles(files.map(item => (item === file ? updateText(item, value) : item)))
										}
										label={`Edit ${file.relativePath}`}
									/>
								)}
							</Suspense>
						)}
					</>
				) : (
					<p className={styles.empty}>No files.</p>
				)}
			</div>
		</section>
	);
}
