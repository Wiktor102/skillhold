import { lazy, Suspense, useEffect, useId, useLayoutEffect, useMemo, useRef, useState, type ReactElement } from "react";
import type { LibraryFileInput } from "../api/library";
import { bytesToBase64, decodeText, fileBytes, textFile, updateText } from "../editor/files";
import { replaceFrontmatterBody, splitFrontmatter } from "../editor/frontmatter";
import { FrontmatterEditor } from "./FrontmatterEditor";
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
	const [expandedFolders, setExpandedFolders] = useState<Set<string>>(() => new Set());
	const [preview, setPreview] = useState(false);
	const [actionsOpen, setActionsOpen] = useState(false);
	const [path, setPath] = useState("");
	const [error, setError] = useState("");
	const actionsRoot = useRef<HTMLDivElement>(null);
	const actionsTrigger = useRef<HTMLButtonElement>(null);
	const actionsId = useId();
	const railId = useId();
	const folderUploadHelpId = useId();
	const file =
		files.find(item => item.relativePath === selected) ??
		files.find(item => item.relativePath === "SKILL.md") ??
		files[0];
	const text = file ? decodeText(file) : null;
	const isSkillFile = file?.relativePath.split("/").at(-1) === "SKILL.md";
	const frontmatter = useMemo(() => (text !== null ? splitFrontmatter(text) : null), [text]);
	// The details panel owns the frontmatter block; the code and preview panes
	// show only the Markdown body so the two never fight over the same lines.
	const body = frontmatter?.hasBlock ? frontmatter.body.replace(/\r\n/g, "\n") : text;
	function changeBody(nextBody: string) {
		if (!file || frontmatter === null) return;
		const next = frontmatter.hasBlock ? replaceFrontmatterBody(frontmatter, nextBody) : nextBody;
		changeFiles(files.map(item => (item === file ? updateText(item, next) : item)));
	}
	const fileTree = buildFileTree(files);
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
	function add(next: LibraryFileInput) {
		if (!next.relativePath || files.some(item => item.relativePath.toLowerCase() === next.relativePath.toLowerCase())) {
			setError("Choose a new file path.");
			return;
		}
		changeFiles([...files, next]);
		selectFile(next.relativePath);
		setPath("");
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
			<aside className={styles.files}>
				<ul className={styles.rail} aria-label="Files and folders">
					{renderTree(fileTree)}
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
									selectFile(nextPath);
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
								disabled={saving}
								onChange={event => {
									const uploaded = Array.from(event.target.files ?? []);
									event.currentTarget.value = "";
									void uploadFiles(uploaded);
								}}
							/>
						</label>
						<label className={styles.upload}>
							Upload folder
							<input
								type="file"
								multiple
								{...{ webkitdirectory: "" }}
								disabled={saving}
								aria-describedby={folderUploadHelpId}
								onChange={event => {
									const uploaded = Array.from(event.target.files ?? []);
									event.currentTarget.value = "";
									void uploadFiles(uploaded, true);
								}}
							/>
						</label>
						<p id={folderUploadHelpId} className={styles.uploadHelp}>
							Keeps the selected folder and nested paths. Empty folders are skipped.
						</p>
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
						{file && isSkillFile && text !== null && (
							<FrontmatterEditor
								text={text}
								readOnly={readOnly}
								onChange={value =>
									changeFiles(files.map(item => (item === file ? updateText(item, value) : item)))
								}
							/>
						)}
						{text === null ? (
							<p className={styles.binary}>
								Binary file, {fileBytes(file).length} bytes. Download to inspect it.
							</p>
						) : (
							<Suspense fallback={<p>Loading editor…</p>}>
								{preview && extension === "md" ? (
									<MarkdownPreview text={body ?? ""} />
								) : (
									<div className={styles.codePane}>
										<CodeEditor
											key={file.relativePath}
											value={body ?? ""}
											readOnly={readOnly}
											extension={extension}
											onChange={value => changeBody(value)}
											label={`Edit ${file.relativePath}`}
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
		</section>
	);
}
