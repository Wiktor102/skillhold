import { useState } from "react";
import { cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, expect, it, vi } from "vitest";
import { FrontmatterEditor } from "./FrontmatterEditor";

afterEach(cleanup);

function Harness({ initial, readOnly = false }: { initial: string; readOnly?: boolean }) {
	const [text, setText] = useState(initial);
	return (
		<>
			<FrontmatterEditor text={text} onChange={setText} readOnly={readOnly} />
			<output aria-label="Result">{text}</output>
		</>
	);
}

const SKILL = "---\nname: demo\n# kept comment\ndescription: does things\n---\n\n# Body\n";

it("shows editable key/value lines between delimiters above the body", () => {
	render(<Harness initial={SKILL} />);
	expect(screen.getByLabelText("Frontmatter name")).toHaveValue("demo");
	expect(screen.getByLabelText("Frontmatter description")).toHaveValue("does things");
	expect(screen.getByText("# kept comment")).toBeInTheDocument();
	expect(screen.getByLabelText("Result")).toHaveTextContent("# Body");
});

it("edits a value in place while preserving comments, order and body", async () => {
	render(<Harness initial={SKILL} />);
	const user = userEvent.setup();
	await user.click(screen.getByLabelText("Frontmatter name"));
	await user.clear(screen.getByLabelText("Frontmatter name"));
	await user.type(screen.getByLabelText("Frontmatter name"), "renamed");
	expect(screen.getByLabelText("Result").textContent).toBe(
		"---\nname: renamed\n# kept comment\ndescription: does things\n---\n\n# Body\n"
	);
});

it("tabs through values in order", async () => {
	render(<Harness initial={SKILL} />);
	const user = userEvent.setup();
	await user.click(screen.getByLabelText("Frontmatter name"));
	expect(screen.getByLabelText("Frontmatter name")).toHaveFocus();
	await user.tab();
	expect(screen.getByLabelText("Frontmatter description")).toHaveFocus();
	await user.tab();
	expect(screen.getByLabelText("Add a field by name")).toHaveFocus();
});

it("inserts a field from a typed key prefix on Enter", async () => {
	render(<Harness initial={SKILL} />);
	const user = userEvent.setup();
	await user.click(screen.getByLabelText("Add a field by name"));
	await user.type(screen.getByLabelText("Add a field by name"), "lic");
	await user.keyboard("{Enter}");
	expect(screen.getByLabelText("Frontmatter license")).toBeInTheDocument();
	expect(screen.getByLabelText("Frontmatter license")).toHaveFocus();
	expect(screen.getByLabelText("Result").textContent).toContain("\nlicense:\n---\n");
});

it("offers picker suggestions with harness-specific labels", async () => {
	render(<Harness initial={SKILL} />);
	const user = userEvent.setup();
	await user.click(screen.getByRole("button", { name: "Choose a field" }));
	const menu = screen.getByRole("listbox", { name: "Field suggestions" });
	expect(menu).toHaveTextContent("Harness-specific");
	await user.click(within(screen.getByRole("option", { name: /allowed-tools/ })).getByRole("button"));
	expect(screen.getByLabelText("Frontmatter allowed-tools")).toHaveFocus();
	expect(screen.getByLabelText("Result").textContent).toContain("\nallowed-tools:\n---\n");
});

it("edits nested metadata entries and inserts dotted keys", async () => {
	render(<Harness initial={"---\nname: demo\nmetadata:\n  author: ada\n---\nBody\n"} />);
	const user = userEvent.setup();
	expect(screen.getByLabelText("Frontmatter metadata.author")).toHaveValue("ada");
	await user.clear(screen.getByLabelText("Frontmatter metadata.author"));
	await user.type(screen.getByLabelText("Frontmatter metadata.author"), "grace");
	expect(screen.getByLabelText("Result").textContent).toContain("  author: grace\n");
	await user.click(screen.getByLabelText("Add a field by name"));
	await user.type(screen.getByLabelText("Add a field by name"), "metadata.version");
	await user.keyboard("{Enter}");
	expect(screen.getByLabelText("Frontmatter metadata.version")).toHaveFocus();
	expect(screen.getByLabelText("Result").textContent).toContain("  version:\n");
});

it("preserves arbitrary nested blocks through raw editing", async () => {
	const initial = "---\nname: demo\ntags:\n  - a\n  - b\ndescription: |\n  kept\n---\nBody\n";
	render(<Harness initial={initial} />);
	const user = userEvent.setup();
	expect(screen.getByLabelText("Result").textContent).toContain("- a");
	await user.click(screen.getByRole("button", { name: "Edit raw YAML" }));
	const raw = screen.getByLabelText("Frontmatter raw YAML");
	expect(raw).toHaveValue("name: demo\ntags:\n  - a\n  - b\ndescription: |\n  kept");
	fireEvent.change(raw, { target: { value: "name: demo\ntags:\n  - a\n  - b\n  - c\ndescription: |\n  kept" } });
	expect(screen.getByLabelText("Result").textContent).toBe(
		"---\nname: demo\ntags:\n  - a\n  - b\n  - c\ndescription: |\n  kept\n---\nBody\n"
	);
});

it("keeps unclosed in-progress drafts editable without a body", () => {
	const onChange = vi.fn();
	render(<FrontmatterEditor text={"---\nname: half"} onChange={onChange} />);
	expect(screen.getByLabelText("Frontmatter name")).toHaveValue("half");
	expect(screen.getByText(/closing --- is missing/i)).toBeInTheDocument();
});

it("inserts a minimal four-line block for skills without details", async () => {
	render(<Harness initial={"# Body only\n"} />);
	const user = userEvent.setup();
	await user.click(screen.getByRole("button", { name: "Add name and description" }));
	expect(screen.getByLabelText("Frontmatter name")).toBeInTheDocument();
	expect(screen.getByLabelText("Result").textContent).toBe("---\nname:\ndescription:\n---\n\n# Body only\n");
});

it("renders read-only values without editing controls", () => {
	render(<Harness initial={SKILL} readOnly />);
	expect(screen.queryByLabelText("Frontmatter name")).not.toBeInTheDocument();
	expect(screen.getByText("demo")).toBeInTheDocument();
	expect(screen.queryByLabelText("Add a field by name")).not.toBeInTheDocument();
	expect(screen.queryByRole("button", { name: "Choose a field" })).not.toBeInTheDocument();
});
