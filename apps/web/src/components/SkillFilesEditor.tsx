import { lazy, Suspense, useEffect, useId, useLayoutEffect, useRef, useState, type ReactNode } from "react";
import type { LibraryFileInput } from "../api/library";
import { bytesToBase64, decodeText, fileBytes, isSafeUploadPath, isSkillFile, textFile, updateText } from "../editor/files";
import { parentFolderPaths } from "../editor/fileTree";
import { splitFrontmatter } from "../editor/frontmatter";
import { FileOptionsMenu } from "./FileOptionsMenu";
import { FilePathDialog } from "./FilePathDialog";
import { SkillActions } from "./SkillActions";
import { SkillFileTree } from "./SkillFileTree";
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
	/** Discard, Save and other actions for the whole skill, at the end of the editor toolbar. */
	actions?: ReactNode;
}
export function SkillFilesEditor({
	files,
	onChange,
	readOnly = false,
	onSave,
	saving = false,
	editSessionKey,
	actions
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
	const [expandedFolders, setExpandedFolders] = useState<Set<string>>(() => new Set());
	const [preview, setPreview] = useState(false);
	const [pathAction, setPathAction] = useState<{ originalPath?: string } | null>(null);
	const [error, setError] = useState("");
	const fileInput = useRef<HTMLInputElement>(null);
	const folderInput = useRef<HTMLInputElement>(null);
	const folderUploadHelpId = useId();
	const file =
		files.find(item => item.relativePath === selected) ?? files.find(item => isSkillFile(item.relativePath)) ?? files[0];
	const text = file ? decodeText(file) : null;
	// SKILL.md files edit frontmatter inline in the shared Markdown editor:
	// one document, subtle key tinting, Tab stops and key completion.
	const hasFrontmatter = !!file && isSkillFile(file.relativePath.split("/").at(-1) ?? "");
	const previewFrontmatter = preview && hasFrontmatter && text !== null ? splitFrontmatter(text) : null;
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
	function selectFile(path: string) {
		setSelected(path);
		const ancestors = parentFolderPaths(path);
		setExpandedFolders(previous => {
			if (ancestors.every(folder => previous.has(folder))) return previous;
			return new Set([...previous, ...ancestors]);
		});
	}
	function toggleFolder(path: string) {
		setExpandedFolders(previous => {
			const next = new Set(previous);
			if (previous.has(path)) next.delete(path);
			else next.add(path);
			return next;
		});
	}
	function savePath(path: string) {
		const originalPath = pathAction?.originalPath;
		changeFiles(
			originalPath === undefined
				? [...files, textFile(path, "")]
				: files.map(item => (item.relativePath === originalPath ? { ...item, relativePath: path } : item))
		);
		selectFile(path);
		setError("");
	}
	async function uploadFiles(uploaded: File[], fromFolder = false) {
		if (!uploaded.length || latest.current.readOnly || latest.current.saving) return;
		if (fromFolder && uploaded.some(item => !item.webkitRelativePath)) {
			setError("Your browser did not provide folder paths. Try a browser with folder upload support.");
			return;
		}
		// Keep the selected folder itself, as well as every nested folder.
		const relativePaths = uploaded.map(item => item.webkitRelativePath || item.name);
		if (relativePaths.some(path => !isSafeUploadPath(path))) {
			setError("The selected files contain an unsafe relative path.");
			return;
		}
		const generation = uploadGeneration.current;
		const active = () => generation === uploadGeneration.current && !latest.current.readOnly && !latest.current.saving;
		try {
			const inputs = await Promise.all(
				uploaded.map(async (item, index) => ({
					relativePath: relativePaths[index],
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
			selectFile(inputs[0].relativePath);
		} catch {
			if (active()) setError("Could not read the uploaded files. Try again.");
		}
	}
	const extension = file?.relativePath.split(".").at(-1)?.toLowerCase();
	return (
		<section className={styles.editor} aria-label="Skill files">
			<div className={styles.toolbar}>
				{file && (
					<>
						<strong>{file.relativePath}</strong>
						{extension === "md" && text !== null && (
							<button
								type="button"
								className={`${preview ? styles.activeToggle : styles.small} ${styles.previewToggle}`}
								aria-pressed={preview}
								onClick={() => setPreview(!preview)}
							>
								<svg className={styles.actionIcon} aria-hidden="true" focusable="false" viewBox="0 0 24 24">
									<path d="M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12Z" />
									<circle cx="12" cy="12" r="3" />
								</svg>
								Preview
							</button>
						)}
						<FileOptionsMenu
							file={file}
							readOnly={readOnly}
							saving={saving}
							onRename={() => setPathAction({ originalPath: file.relativePath })}
							onChange={next => changeFiles(files.map(item => (item === file ? next : item)))}
							onRemove={() => changeFiles(files.filter(item => item !== file))}
						/>
					</>
				)}
				{actions && <div className={styles.skillActions}>{actions}</div>}
			</div>
			<aside className={styles.files}>
				<div className={styles.fileHeader}>
					<span>Files</span>
					{!readOnly && (
						<>
							<SkillActions label="Add files" text="+" compact>
								<button type="button" disabled={saving} onClick={() => setPathAction({})}>
									<svg
										className={styles.actionIcon}
										aria-hidden="true"
										focusable="false"
										viewBox="0 0 24 24"
									>
										<path d="M13 3H5v18h14V9l-6-6Zm0 0v6h6M9 15h6m-3-3v6" />
									</svg>
									New text file…
								</button>
								<button type="button" disabled={saving} onClick={() => fileInput.current?.click()}>
									<svg
										className={styles.actionIcon}
										aria-hidden="true"
										focusable="false"
										viewBox="0 0 24 24"
									>
										<path d="M12 15V4m-4 4 4-4 4 4M5 16v4h14v-4" />
									</svg>
									Upload files…
								</button>
								<button
									type="button"
									disabled={saving}
									aria-describedby={folderUploadHelpId}
									onClick={() => folderInput.current?.click()}
								>
									<svg
										className={styles.actionIcon}
										aria-hidden="true"
										focusable="false"
										viewBox="0 0 24 24"
									>
										<path d="M3 6h6l2 2h10v12H3V6Zm9 11v-6m-2.5 2.5L12 11l2.5 2.5" />
									</svg>
									Upload folder…
								</button>
								<p id={folderUploadHelpId} className={styles.uploadHelp}>
									Keeps folder paths. Skips empty folders.
								</p>
							</SkillActions>
							<input
								ref={fileInput}
								type="file"
								aria-label="Upload files"
								hidden
								multiple
								disabled={saving}
								onChange={event => {
									const uploaded = Array.from(event.target.files ?? []);
									event.currentTarget.value = "";
									void uploadFiles(uploaded);
								}}
							/>
							<input
								ref={folderInput}
								type="file"
								aria-label="Upload folder"
								multiple
								{...{ webkitdirectory: "" }}
								disabled={saving}
								hidden
								onChange={event => {
									const uploaded = Array.from(event.target.files ?? []);
									event.currentTarget.value = "";
									void uploadFiles(uploaded, true);
								}}
							/>
						</>
					)}
				</div>
				{error && (
					<p className={styles.fileError} role="alert">
						{error}
					</p>
				)}
				<SkillFileTree
					files={files}
					selected={file}
					expanded={expandedFolders}
					onSelect={selectFile}
					onToggle={toggleFolder}
				/>
			</aside>
			<div className={styles.content}>
				{file ? (
					<>
						{text === null ? (
							<p className={styles.binary}>
								Binary file, {fileBytes(file).length} bytes. Download to inspect it.
							</p>
						) : (
							<Suspense fallback={<p>Loading editor…</p>}>
								{preview && extension === "md" ? (
									previewFrontmatter?.hasBlock && !previewFrontmatter.closed ? (
										<p className={styles.empty} role="status">
											Close the front matter in the editor to see the preview.
										</p>
									) : (
										<MarkdownPreview text={previewFrontmatter?.body ?? text} />
									)
								) : (
									<div className={styles.codePane}>
										<CodeEditor
											key={file.relativePath}
											value={text}
											readOnly={readOnly}
											extension={extension}
											onChange={value =>
												changeFiles(
													files.map(item => (item === file ? updateText(item, value) : item))
												)
											}
											label={`Edit ${file.relativePath}`}
											inlineFrontmatter={hasFrontmatter}
										/>
									</div>
								)}
							</Suspense>
						)}
					</>
				) : (
					<p className={styles.empty}>No files.</p>
				)}
			</div>
			{pathAction && (
				<FilePathDialog
					files={files}
					originalPath={pathAction.originalPath}
					disabled={readOnly || saving}
					onClose={() => setPathAction(null)}
					onSave={savePath}
				/>
			)}
		</section>
	);
}
