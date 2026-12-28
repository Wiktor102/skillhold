import type { LibraryFileInput } from "../api/library";
import { isSkillFile } from "./files";

export type FolderNode = {
	kind: "folder";
	name: string;
	path: string;
	children: FileTreeNode[];
	fileCount: number;
};
export type FileTreeNode = FolderNode | { kind: "file"; file: LibraryFileInput };

/** The folders a file is in, outermost first. */
export function parentFolderPaths(path: string) {
	let current = "";
	return path
		.split("/")
		.slice(0, -1)
		.map(segment => {
			current = current ? `${current}/${segment}` : segment;
			return current;
		});
}

export function buildFileTree(files: LibraryFileInput[]) {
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
				const leftSkill = left.kind === "file" && isSkillFile(left.file.relativePath);
				const rightSkill = right.kind === "file" && isSkillFile(right.file.relativePath);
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
