import { useState } from "react";
import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import type { LibraryFileInput } from "../api/library";
import { decodeText, textFile } from "../editor/files";
// The editor loads the preview on demand. Load it here, so no test waits for the Markdown packages.
import "./MarkdownPreview";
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

it("opens file creation and upload actions from the compact Add files button", async () => {
	render(<SkillFilesEditor files={[textFile("SKILL.md", "entry")]} onChange={vi.fn()} />);
	await screen.findByRole("textbox", { name: "Code" });
	const addFiles = screen.getByRole("button", { name: "Add files" });
	expect(addFiles).toHaveAttribute("title", "Add files");
	expect(addFiles).toHaveAttribute("aria-expanded", "false");
	fireEvent.click(addFiles);
	expect(addFiles).toHaveAttribute("aria-expanded", "true");
	expect(screen.getByRole("button", { name: "New text file…" })).toBeVisible();
	expect(screen.getByRole("button", { name: "Upload files…" })).toBeVisible();
	expect(screen.getByRole("button", { name: "Upload folder…" })).toBeVisible();
});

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

it("edits SKILL.md as one document with frontmatter and body together", async () => {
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
	// No separate details panel: the shared Markdown editor owns the text.
	expect(screen.queryByLabelText("Frontmatter name")).not.toBeInTheDocument();
	const editor = await screen.findByRole("textbox", { name: "Code" });
	expect(editor).toHaveValue("---\nname: demo\n# kept\ndescription: does things\n---\n\n# Body\n");
	const draft = "---\nname: demo\n# kept\ndescription: |\n  edited\n  ---\n---\n\n# Draft body\n";
	fireEvent.change(editor, { target: { value: draft } });
	expect(decodeText(latest[0])).toBe(draft);
	const preview = screen.getByRole("button", { name: "Preview" });
	fireEvent.click(preview);
	expect(await screen.findByRole("heading", { name: "Draft body", level: 1 })).toBeInTheDocument();
	expect(screen.getByRole("article", { name: "Markdown preview" })).not.toHaveTextContent("name: demo");
	fireEvent.click(preview);
	expect(await screen.findByRole("textbox", { name: "Code" })).toHaveValue(draft);
	expect(onChange).toHaveBeenCalledTimes(1);
});

it("explains unclosed SKILL.md frontmatter while still rendering supporting Markdown", async () => {
	const draft = "---\nname: demo\n\n# Draft body\n";
	render(<SkillFilesEditor files={[textFile("SKILL.md", draft), textFile("notes.md", draft)]} onChange={vi.fn()} />);
	fireEvent.click(screen.getByRole("button", { name: "Preview" }));
	expect(screen.getByRole("status")).toHaveTextContent("Close the front matter in the editor to see the preview.");
	fireEvent.click(screen.getByRole("button", { name: "notes.md" }));
	expect(await screen.findByRole("heading", { name: "Draft body", level: 1 })).toBeInTheDocument();
	expect(screen.getByRole("article", { name: "Markdown preview" })).toHaveTextContent("name: demo");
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
	fireEvent.click(screen.getByRole("button", { name: "File options" }));
	const showModal = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, "showModal");
	const close = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, "close");
	Object.defineProperties(HTMLDialogElement.prototype, {
		showModal: {
			configurable: true,
			value(this: HTMLDialogElement) {
				this.setAttribute("open", "");
			}
		},
		close: {
			configurable: true,
			value(this: HTMLDialogElement) {
				this.removeAttribute("open");
				fireEvent(this, new Event("close"));
			}
		}
	});
	try {
		fireEvent.click(screen.getByRole("button", { name: "Rename file…" }));
		fireEvent.change(screen.getByLabelText("File path"), { target: { value: "renamed.txt" } });
		fireEvent.click(screen.getByRole("button", { name: "Rename file" }));
	} finally {
		if (showModal) Object.defineProperty(HTMLDialogElement.prototype, "showModal", showModal);
		else Reflect.deleteProperty(HTMLDialogElement.prototype, "showModal");
		if (close) Object.defineProperty(HTMLDialogElement.prototype, "close", close);
		else Reflect.deleteProperty(HTMLDialogElement.prototype, "close");
	}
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

it.each(["SKILL.md", "skill.md"])("opens %s first and keeps it from being renamed or removed", async path => {
	render(<SkillFilesEditor files={[textFile("notes.txt", "notes"), textFile(path, "skill")]} onChange={() => {}} />);
	expect(await screen.findByRole("textbox", { name: "Code" })).toHaveValue("skill");
	fireEvent.click(screen.getByRole("button", { name: "File options" }));
	expect(screen.queryByRole("button", { name: "Rename file…" })).not.toBeInTheDocument();
	expect(screen.getByRole("button", { name: "Remove file" })).toBeDisabled();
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

it("puts the skill's own actions in the toolbar after the open file's options", async () => {
	render(
		<SkillFilesEditor
			files={[textFile("SKILL.md", "entry")]}
			onChange={vi.fn()}
			actions={<button type="button">Save</button>}
		/>
	);
	await screen.findByRole("textbox", { name: "Code" });
	const save = screen.getByRole("button", { name: "Save" });
	const fileOptions = screen.getByRole("button", { name: "File options" });
	expect(save.parentElement?.parentElement).toBe(fileOptions.closest("div")?.parentElement);
	expect(fileOptions.compareDocumentPosition(save) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
});

it("closes the file and add menus from outside or with Escape, and returns focus to their buttons", async () => {
	render(
		<>
			<SkillFilesEditor files={[textFile("SKILL.md", "entry")]} onChange={vi.fn()} />
			<button type="button">Elsewhere</button>
		</>
	);
	await screen.findByRole("textbox", { name: "Code" });
	const fileOptions = screen.getByRole("button", { name: "File options" });
	const addFiles = screen.getByRole("button", { name: "Add files" });
	const expanded = (button: HTMLElement) => button.getAttribute("aria-expanded") === "true";
	const escape = (handled = false) => {
		const event = new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true });
		if (handled) event.preventDefault();
		fireEvent(document, event);
		return event;
	};
	for (const button of [fileOptions, addFiles]) {
		fireEvent.click(button);
		fireEvent.pointerDown(button);
		expect(expanded(button)).toBe(true);
		fireEvent.pointerDown(screen.getByRole("button", { name: "Elsewhere" }));
		expect(expanded(button)).toBe(false);
		fireEvent.click(button);
		fireEvent.blur(button, { relatedTarget: screen.getByRole("button", { name: "Elsewhere" }) });
		expect(expanded(button)).toBe(false);
		fireEvent.click(button);
		expect(escape().defaultPrevented).toBe(true);
		expect(expanded(button)).toBe(false);
		expect(button).toHaveFocus();
	}
	// Only the file menu closes on an Escape that something else already handled.
	fireEvent.click(fileOptions);
	escape(true);
	expect(expanded(fileOptions)).toBe(false);
	fireEvent.click(addFiles);
	escape(true);
	expect(expanded(addFiles)).toBe(true);
});
