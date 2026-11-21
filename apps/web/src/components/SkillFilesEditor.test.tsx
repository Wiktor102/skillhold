import { useState } from "react";
import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import type { LibraryFileInput } from "../api/library";
import { decodeText, textFile } from "../editor/files";
import { SkillFilesEditor } from "./SkillFilesEditor";

vi.mock("../editor/CodeEditor", () => ({
	default: ({ value, onChange }: { value: string; onChange: (value: string) => void }) => (
		<textarea aria-label="Code" value={value} onChange={event => onChange(event.target.value)} />
	)
}));
afterEach(cleanup);

function deferredFile(name: string) {
	let finish!: (value: ArrayBuffer) => void;
	const file = new File(["asset"], name);
	Object.defineProperty(file, "arrayBuffer", {
		value: () => new Promise<ArrayBuffer>(resolve => (finish = resolve))
	});
	return { file, finish: () => finish(new TextEncoder().encode("asset").buffer) };
}
function upload(file: File) {
	fireEvent.change(screen.getByLabelText("Upload files"), { target: { files: [file] } });
}

it("opens on SKILL.md and lets users browse nested files through collapsed folders", async () => {
	render(
		<SkillFilesEditor
			files={[textFile("references/examples/usage.md", "example"), textFile("SKILL.md", "entry")]}
			onChange={vi.fn()}
			readOnly
		/>
	);
	expect(screen.queryByRole("combobox")).not.toBeInTheDocument();
	expect(screen.getByRole("button", { name: "SKILL.md" })).toHaveAttribute("aria-pressed", "true");
	const references = screen.getByRole("button", { name: /^Folder references,/ });
	expect(references).toHaveAttribute("aria-expanded", "false");
	expect(screen.queryByRole("button", { name: /^Folder references\/examples,/ })).not.toBeInTheDocument();
	fireEvent.click(references);
	const examples = screen.getByRole("button", { name: /^Folder references\/examples,/ });
	expect(examples).toHaveAttribute("aria-expanded", "false");
	fireEvent.click(examples);
	const usage = screen.getByRole("button", { name: "references/examples/usage.md" });
	fireEvent.click(usage);
	expect(usage).toHaveAttribute("aria-pressed", "true");
	expect(await screen.findByRole("textbox", { name: "Code" })).toHaveValue("example");
	fireEvent.click(references);
	expect(screen.queryByRole("button", { name: "references/examples/usage.md" })).not.toBeInTheDocument();
	expect(screen.getByRole("textbox", { name: "Code" })).toHaveValue("example");
});

it("shows SKILL.md details above the body and preserves the block on body edits", async () => {
	const onChange = vi.fn();
	let latest: LibraryFileInput[] = [
		textFile("SKILL.md", "---\nname: demo\n# kept\ndescription: does things\n---\n\n# Body\n")
	];
	function Harness() {
		const [files, setFiles] = useState(latest);
		latest = files;
		return (
			<SkillFilesEditor
				files={files}
				onChange={files => {
					onChange(files);
					setFiles(files);
				}}
			/>
		);
	}
	render(<Harness />);
	expect(screen.getByLabelText("Frontmatter name")).toHaveValue("demo");
	expect(screen.getByLabelText("Frontmatter description")).toHaveValue("does things");
	const editor = await screen.findByRole("textbox", { name: "Code" });
	expect(editor).toHaveValue("\n# Body\n");
	fireEvent.change(editor, { target: { value: "# Edited\n" } });
	expect(decodeText(latest[0])).toBe("---\nname: demo\n# kept\ndescription: does things\n---\n# Edited\n");
	fireEvent.change(screen.getByLabelText("Frontmatter name"), { target: { value: "renamed" } });
	expect(decodeText(latest[0])).toBe("---\nname: renamed\n# kept\ndescription: does things\n---\n# Edited\n");
	expect(onChange).toHaveBeenCalled();
});

it("merges overlapping uploads with current text, renamed paths, removals and executable flags", async () => {
	const first = deferredFile("first.bin");
	const second = deferredFile("second.bin");
	let latest: LibraryFileInput[] = [];
	function Harness() {
		const [files, setFiles] = useState([
			textFile("SKILL.md", "original"),
			textFile("notes.txt", "notes"),
			textFile("remove.txt", "remove")
		]);
		latest = files;
		return <SkillFilesEditor files={files} onChange={setFiles} />;
	}
	render(<Harness />);
	const editor = await screen.findByRole("textbox", { name: "Code" });
	upload(first.file);
	upload(second.file);
	fireEvent.change(editor, { target: { value: "edited" } });
	fireEvent.click(screen.getByRole("button", { name: "notes.txt" }));
	fireEvent.change(screen.getByLabelText("File path"), { target: { value: "renamed.txt" } });
	fireEvent.click(screen.getByRole("button", { name: "Rename file" }));
	fireEvent.click(screen.getByRole("button", { name: "File options" }));
	fireEvent.click(screen.getByLabelText("Executable"));
	fireEvent.click(screen.getByRole("button", { name: "File options" }));
	fireEvent.click(screen.getByRole("button", { name: "remove.txt" }));
	fireEvent.click(screen.getByRole("button", { name: "File options" }));
	fireEvent.click(screen.getByRole("button", { name: "Remove file" }));
	await act(async () => {
		second.finish();
		first.finish();
	});
	expect(latest.map(file => file.relativePath)).toEqual(["SKILL.md", "renamed.txt", "second.bin", "first.bin"]);
	expect(decodeText(latest[0])).toBe("edited");
	expect(latest[1].isExecutable).toBe(true);
});

it("uses the current callback so an upload preserves a renamed skill", async () => {
	const pending = deferredFile("asset.bin");
	function Harness() {
		const [draft, setDraft] = useState({ name: "Original", files: [textFile("SKILL.md", "text")] });
		return (
			<>
				<input
					aria-label="Skill name"
					value={draft.name}
					onChange={event => setDraft({ ...draft, name: event.target.value })}
				/>
				<SkillFilesEditor files={draft.files} onChange={files => setDraft({ ...draft, files })} />
			</>
		);
	}
	render(<Harness />);
	upload(pending.file);
	fireEvent.change(screen.getByLabelText("Skill name"), { target: { value: "Renamed" } });
	await act(async () => pending.finish());
	expect(screen.getByLabelText("Skill name")).toHaveValue("Renamed");
	expect(screen.getByRole("button", { name: "asset.bin" })).toBeInTheDocument();
});

it.each(["discard", "revision", "save", "readOnly", "unmount"])(
	"ignores a pending upload after %s even when editing resumes",
	async transition => {
		const pending = deferredFile("asset.bin");
		const onChange = vi.fn();
		const files = [textFile("SKILL.md", "text")];
		const view = render(<SkillFilesEditor files={files} onChange={onChange} editSessionKey="revision-1:0" />);
		upload(pending.file);
		if (transition === "unmount") view.unmount();
		else {
			view.rerender(
				<SkillFilesEditor
					files={files}
					onChange={onChange}
					editSessionKey={
						transition === "discard"
							? "revision-1:1"
							: transition === "revision"
								? "revision-2:0"
								: "revision-1:0"
					}
					saving={transition === "save"}
					readOnly={transition === "readOnly"}
				/>
			);
			view.rerender(<SkillFilesEditor files={files} onChange={onChange} editSessionKey="revision-1:0" />);
		}
		await act(async () => pending.finish());
		expect(onChange).not.toHaveBeenCalled();
	}
);

it("checks collisions against paths added while the upload was pending", async () => {
	const pending = deferredFile("asset.bin");
	const onChange = vi.fn();
	const files = [textFile("SKILL.md", "text")];
	const view = render(<SkillFilesEditor files={files} onChange={onChange} />);
	upload(pending.file);
	view.rerender(<SkillFilesEditor files={[...files, textFile("ASSET.bin", "existing")]} onChange={onChange} />);
	await act(async () => pending.finish());
	expect(onChange).not.toHaveBeenCalled();
	expect(screen.getByRole("alert")).toHaveTextContent("already exists");
});

it("preserves a batched text edit and name change when an upload finishes before the next commit", async () => {
	const pending = deferredFile("asset.bin");
	let latest = { name: "Original", files: [textFile("SKILL.md", "original")] };
	function Harness() {
		const [draft, setDraft] = useState(latest);
		latest = draft;
		return (
			<>
				<input
					aria-label="Skill name"
					value={draft.name}
					onChange={event => {
						const name = event.target.value;
						setDraft(previous => ({ ...previous, name }));
					}}
				/>
				<SkillFilesEditor files={draft.files} onChange={files => setDraft(previous => ({ ...previous, files }))} />
			</>
		);
	}
	render(<Harness />);
	const editor = await screen.findByRole("textbox", { name: "Code" });
	upload(pending.file);
	await act(async () => {
		fireEvent.change(editor, { target: { value: "edited before commit" } });
		fireEvent.change(screen.getByLabelText("Skill name"), { target: { value: "Renamed" } });
		pending.finish();
	});
	expect(latest.name).toBe("Renamed");
	expect(decodeText(latest.files[0])).toBe("edited before commit");
	expect(latest.files.map(file => file.relativePath)).toEqual(["SKILL.md", "asset.bin"]);
});
