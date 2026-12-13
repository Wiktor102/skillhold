import {
	lazy,
	Suspense,
	useEffect,
	useId,
	useLayoutEffect,
	useRef,
	useState,
	type ReactElement,
	type ReactNode
} from "react";
import type { LibraryFileInput } from "../api/library";
import { bytesToBase64, decodeText, fileBytes, textFile, updateText } from "../editor/files";
import { splitFrontmatter } from "../editor/frontmatter";
import { SkillActions } from "./SkillActions";
import styles from "./SkillFilesEditor.module.css";
const CodeEditor = lazy(() => import("../editor/CodeEditor"));
const MarkdownPreview = lazy(() => import("./MarkdownPreview"));

function isSafeUploadPath(path: string) {
	// Reject unsafe browser paths here; saving still applies the server's full portable-path policy.
	return (
		!/[\\:<>"|?*]/u.test(path) &&
		!Array.from(path).some(character => {
			const code = character.charCodeAt(0);
			return code < 32 || (code >= 127 && code <= 159);
		}) &&
		path.split("/").every(segment => segment !== "" && segment !== "." && segment !== "..")
	);
}

type FolderNode = {
	kind: "folder";
	name: string;
	path: string;
	children: FileTreeNode[];
	fileCount: number;
};
type FileTreeNode = FolderNode | { kind: "file"; file: LibraryFileInput };

function parentFolderPaths(path: string) {
	let current = "";
	return path
		.split("/")
		.slice(0, -1)
		.map(segment => {
			current = current ? `${current}/${segment}` : segment;
			return current;
		});
}

function buildFileTree(files: LibraryFileInput[]) {
	const root: FolderNode = { kind: "folder", name: "", path: "", children: [], fileCount: files.length };
	const folders = new Map<string, FolderNode>();
	for (const file of files) {
		let parent = root;
		for (const path of parentFolderPaths(file.relativePath)) {
			const name = path.slice(path.lastIndexOf("/") + 1);
			let folder = folders.get(path);
			if (!folder) {
				folder = { kind: "folder", name, path, children: [], fileCount: 0 };
				folders.set(path, folder);
				parent.children.push(folder);
			}
			folder.fileCount += 1;
			parent = folder;
		}
		parent.children.push({ kind: "file", file });
	}
	function sort(nodes: FileTreeNode[], rootLevel = false) {
		nodes.sort((left, right) => {
			if (rootLevel) {
				const leftSkill = left.kind === "file" && left.file.relativePath === "SKILL.md";
				const rightSkill = right.kind === "file" && right.file.relativePath === "SKILL.md";
				if (leftSkill !== rightSkill) return leftSkill ? -1 : 1;
			} else if (left.kind !== right.kind) {
				return left.kind === "folder" ? -1 : 1;
			}
			const leftName = left.kind === "folder" ? left.name : (left.file.relativePath.split("/").at(-1) ?? "");
			const rightName = right.kind === "folder" ? right.name : (right.file.relativePath.split("/").at(-1) ?? "");
			return leftName.localeCompare(rightName);
		});
		for (const node of nodes) {
			if (node.kind === "folder") sort(node.children);
		}
	}
	sort(root.children, true);
	return root.children;
}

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
	const [actionsOpen, setActionsOpen] = useState(false);
	const [pathAction, setPathAction] = useState<{ originalPath?: string } | null>(null);
	const [path, setPath] = useState("");
	const [pathError, setPathError] = useState("");
	const [error, setError] = useState("");
	const actionsRoot = useRef<HTMLDivElement>(null);
	const actionsTrigger = useRef<HTMLButtonElement>(null);
	const pathDialog = useRef<HTMLDialogElement>(null);
	const fileInput = useRef<HTMLInputElement>(null);
	const folderInput = useRef<HTMLInputElement>(null);
	const actionsId = useId();
	const railId = useId();
	const pathTitleId = useId();
	const folderUploadHelpId = useId();
	const file =
		files.find(item => item.relativePath === selected) ??
		files.find(item => item.relativePath === "SKILL.md") ??
		files[0];
	const text = file ? decodeText(file) : null;
	// SKILL.md files edit frontmatter inline in the shared Markdown editor:
	// one document, subtle key tinting, Tab stops and key completion.
	const isSkillFile = file?.relativePath.split("/").at(-1) === "SKILL.md";
	const previewFrontmatter = preview && isSkillFile && text !== null ? splitFrontmatter(text) : null;
	const fileTree = buildFileTree(files);
	const pathActionLabel = pathAction?.originalPath === undefined ? "New text file" : "Rename file";
	useEffect(() => {
		if (pathAction) pathDialog.current?.showModal();
	}, [pathAction]);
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
	function selectFile(path: string) {
		setSelected(path);
		const ancestors = parentFolderPaths(path);
		setExpandedFolders(previous => {
			if (ancestors.every(folder => previous.has(folder))) return previous;
			return new Set([...previous, ...ancestors]);
		});
	}
	function openPathDialog(originalPath?: string) {
		setPath(originalPath ?? "");
		setPathError("");
		setPathAction({ originalPath });
	}
	function savePath() {
		if (!pathAction || readOnly || saving) return;
		const nextPath = path.trim();
		const originalPath = pathAction.originalPath;
		if (
			!nextPath ||
			files.some(
				item => item.relativePath !== originalPath && item.relativePath.toLowerCase() === nextPath.toLowerCase()
			)
		) {
			setPathError("Choose a new file path.");
			return;
		}
		changeFiles(
			originalPath === undefined
				? [...files, textFile(nextPath, "")]
				: files.map(item => (item.relativePath === originalPath ? { ...item, relativePath: nextPath } : item))
		);
		selectFile(nextPath);
		setError("");
		pathDialog.current?.close();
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
	function fileItem(item: LibraryFileInput, paddingInlineStart: string) {
		return (
			<li key={item.relativePath}>
				<button
					type="button"
					style={{ paddingInlineStart }}
					aria-label={item.relativePath}
					aria-pressed={file === item}
					title={item.relativePath}
					onClick={() => selectFile(item.relativePath)}
				>
					<svg aria-hidden="true" focusable="false" viewBox="0 0 16 16">
						<path d="M9 1.5H3.5v13h9v-9L9 1.5Z M9 1.5v4h3.5" />
					</svg>
					<span className={styles.fileName}>{item.relativePath.split("/").at(-1)}</span>
				</button>
			</li>
		);
	}
	let folderIndex = 0;
	function renderTree(nodes: FileTreeNode[], depth = 0): ReactElement[] {
		// Cap indentation so deeply nested paths still fit in the explorer.
		const paddingInlineStart = `calc(0.4rem + ${Math.min(depth, 4) * 0.75}rem)`;
		return nodes.map(node => {
			if (node.kind === "file") return fileItem(node.file, paddingInlineStart);
			const id = `${railId}-${folderIndex++}`;
			const expanded = expandedFolders.has(node.path);
			return (
				<li key={node.path}>
					<button
						type="button"
						style={{ paddingInlineStart }}
						aria-label={`Folder ${node.path}, ${node.fileCount} ${node.fileCount === 1 ? "file" : "files"}`}
						aria-expanded={expanded}
						aria-controls={id}
						title={node.path}
						onClick={() =>
							setExpandedFolders(previous => {
								const next = new Set(previous);
								if (previous.has(node.path)) next.delete(node.path);
								else next.add(node.path);
								return next;
							})
						}
					>
						<svg className={styles.folderChevron} aria-hidden="true" focusable="false" viewBox="0 0 16 16">
							<path d="m6 4 4 4-4 4" />
						</svg>
						<svg aria-hidden="true" focusable="false" viewBox="0 0 16 16">
							<path d="M1.5 4V2.5h4l1.5 2h7.5v9h-13V4Z" />
						</svg>
						<span className={styles.fileName}>{node.name}</span>
						<span className={styles.folderCount} aria-hidden="true">
							{node.fileCount}
						</span>
					</button>
					<ul id={id} hidden={!expanded}>
						{renderTree(node.children, depth + 1)}
					</ul>
				</li>
			);
		});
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
									{!readOnly && file.relativePath !== "SKILL.md" && (
										<button
											type="button"
											disabled={saving}
											onClick={() => {
												setActionsOpen(false);
												actionsTrigger.current?.focus();
												openPathDialog(file.relativePath);
											}}
										>
											<svg
												className={styles.actionIcon}
												aria-hidden="true"
												focusable="false"
												viewBox="0 0 24 24"
											>
												<path d="m5 15-1 5 5-1L20 8l-4-4L5 15Zm9-9 4 4" />
											</svg>
											Rename file…
										</button>
									)}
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
								<button type="button" disabled={saving} onClick={() => openPathDialog()}>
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
				<ul className={styles.rail} aria-label="Files and folders">
					{renderTree(fileTree)}
				</ul>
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
											inlineFrontmatter={isSkillFile}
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
				<dialog
					ref={pathDialog}
					className={`draft-dialog ${styles.pathDialog}`}
					aria-labelledby={pathTitleId}
					onClose={() => setPathAction(null)}
				>
					<form
						onSubmit={event => {
							event.preventDefault();
							savePath();
						}}
					>
						<h2 id={pathTitleId}>{pathActionLabel}</h2>
						<label className={styles.field}>
							File path
							<input
								value={path}
								onChange={event => setPath(event.target.value)}
								placeholder="references/notes.md"
								required
							/>
						</label>
						{pathError && (
							<p className={styles.fileError} role="alert">
								{pathError}
							</p>
						)}
						<div className="dialog-actions">
							<button type="button" onClick={() => pathDialog.current?.close()}>
								Cancel
							</button>
							<button type="submit" disabled={readOnly || saving || !path.trim()}>
								{pathAction.originalPath === undefined ? "Create file" : "Rename file"}
							</button>
						</div>
					</form>
				</dialog>
			)}
		</section>
	);
}
