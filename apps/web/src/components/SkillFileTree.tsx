import { useId } from "react";
import type { LibraryFileInput } from "../api/library";
import { buildFileTree, type FileTreeNode, type FolderNode } from "../editor/fileTree";
import styles from "./SkillFilesEditor.module.css";

type TreeProps = {
	selected: LibraryFileInput | undefined;
	expanded: ReadonlySet<string>;
	onSelect: (path: string) => void;
	onToggle: (folder: string) => void;
};

/** The skill's files in their folders. */
export function SkillFileTree({ files, ...tree }: TreeProps & { files: LibraryFileInput[] }) {
	return (
		<ul className={styles.rail} aria-label="Files and folders">
			<TreeNodes {...tree} nodes={buildFileTree(files)} depth={0} />
		</ul>
	);
}

function TreeNodes({ nodes, depth, ...tree }: TreeProps & { nodes: FileTreeNode[]; depth: number }) {
	return nodes.map(node =>
		node.kind === "file" ? (
			<FileItem key={node.file.relativePath} {...tree} file={node.file} depth={depth} />
		) : (
			<FolderItem key={node.path} {...tree} node={node} depth={depth} />
		)
	);
}

// Cap indentation so deeply nested paths still fit in the explorer.
const indent = (depth: number) => `calc(0.4rem + ${Math.min(depth, 4) * 0.75}rem)`;

function FileItem({ file, depth, selected, onSelect }: TreeProps & { file: LibraryFileInput; depth: number }) {
	return (
		<li>
			<button
				type="button"
				style={{ paddingInlineStart: indent(depth) }}
				aria-label={file.relativePath}
				aria-pressed={selected === file}
				title={file.relativePath}
				onClick={() => onSelect(file.relativePath)}
			>
				<svg aria-hidden="true" focusable="false" viewBox="0 0 16 16">
					<path d="M9 1.5H3.5v13h9v-9L9 1.5Z M9 1.5v4h3.5" />
				</svg>
				<span className={styles.fileName}>{file.relativePath.split("/").at(-1)}</span>
			</button>
		</li>
	);
}

function FolderItem({ node, depth, ...tree }: TreeProps & { node: FolderNode; depth: number }) {
	const id = useId();
	const expanded = tree.expanded.has(node.path);
	return (
		<li>
			<button
				type="button"
				style={{ paddingInlineStart: indent(depth) }}
				aria-label={`Folder ${node.path}, ${node.fileCount} ${node.fileCount === 1 ? "file" : "files"}`}
				aria-expanded={expanded}
				aria-controls={id}
				title={node.path}
				onClick={() => tree.onToggle(node.path)}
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
				<TreeNodes {...tree} nodes={node.children} depth={depth + 1} />
			</ul>
		</li>
	);
}
