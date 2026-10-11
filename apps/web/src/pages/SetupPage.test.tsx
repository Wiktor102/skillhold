import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { SetupPage } from "./SetupPage";

function renderSetup() {
	const onComplete = vi.fn();
	const client = new QueryClient({ defaultOptions: { mutations: { retry: false } } });
	render(
		<QueryClientProvider client={client}>
			<SetupPage onComplete={onComplete} />
		</QueryClientProvider>
	);
	return {
		onComplete,
		bootstrap: screen.getByLabelText("Bootstrap secret"),
		password: screen.getByLabelText("Owner password"),
		submit: () => fireEvent.click(screen.getByRole("button", { name: "Create account" }))
	};
}

function fill(bootstrap: HTMLElement, password: HTMLElement, value = "synthetic-password") {
	fireEvent.change(bootstrap, { target: { value: "synthetic-bootstrap" } });
	fireEvent.change(password, { target: { value } });
}

afterEach(() => vi.unstubAllGlobals());

describe("owner account setup", () => {
	it("shows associated field errors and focuses the first invalid field without fetching", () => {
		const fetch = vi.fn();
		vi.stubGlobal("fetch", fetch);
		const { bootstrap, password, submit } = renderSetup();
		submit();
		expect(bootstrap).toHaveFocus();
		expect(bootstrap).toHaveAttribute("aria-invalid", "true");
		expect(bootstrap).toHaveAccessibleDescription(/Enter the bootstrap secret/);
		expect(password).toHaveAccessibleDescription(/Enter an owner password/);
		fill(bootstrap, password, "short");
		submit();
		expect(password).toHaveFocus();
		expect(password).toHaveAttribute("aria-invalid", "true");
		expect(password).toHaveAttribute("aria-describedby", "password-hint password-error");
		expect(screen.getByRole("alert")).toHaveTextContent("Use at least 12 characters.");
		expect(fetch).not.toHaveBeenCalled();
	});

	it("clears old feedback on editing and validates a short password on blur", () => {
		const { bootstrap, password } = renderSetup();
		fill(bootstrap, password, "short");
		fireEvent.blur(password);
		expect(password).toHaveAttribute("aria-invalid", "true");
		fireEvent.change(password, { target: { value: "synthetic-password" } });
		expect(password).not.toHaveAttribute("aria-invalid");
		expect(password).toHaveAccessibleDescription("Use at least 12 characters.");
		expect(screen.queryByRole("alert")).toBeNull();
	});

	it("submits valid values once while pending and completes after success", async () => {
		let resolve!: (response: Response) => void;
		const fetch = vi.fn(
			() =>
				new Promise<Response>(done => {
					resolve = done;
				})
		);
		vi.stubGlobal("fetch", fetch);
		const { bootstrap, password, submit, onComplete } = renderSetup();
		fill(bootstrap, password);
		submit();
		fireEvent.submit(password.closest("form")!);
		await waitFor(() => expect(fetch).toHaveBeenCalledTimes(1));
		expect(screen.getByRole("button", { name: "Creating account…" })).toBeDisabled();
		expect(fetch).toHaveBeenCalledWith(
			"/api/setup",
			expect.objectContaining({
				method: "POST",
				body: JSON.stringify({ bootstrapSecret: "synthetic-bootstrap", password: "synthetic-password" })
			})
		);
		resolve(new Response(null, { status: 204 }));
		await waitFor(() => expect(onComplete).toHaveBeenCalledTimes(1));
	});

	it.each([
		["invalid_password", 400, "Password must contain between 16 and 2048 characters.", "password"],
		["setup_not_authorized", 403, "The bootstrap secret was not accepted.", "bootstrap"]
	])("associates %s with its field and permits correcting and retrying", async (code, status, detail, field) => {
		const fetch = vi
			.fn()
			.mockResolvedValueOnce(new Response(JSON.stringify({ error: code, detail }), { status }))
			.mockResolvedValueOnce(new Response(null, { status: 204 }));
		vi.stubGlobal("fetch", fetch);
		const { bootstrap, password, submit, onComplete } = renderSetup();
		fill(bootstrap, password);
		submit();
		const input = field === "password" ? password : bootstrap;
		await waitFor(() => expect(input).toHaveAttribute("aria-invalid", "true"));
		expect(input).toHaveFocus();
		expect(input).toHaveAccessibleDescription(expect.stringContaining(detail));
		expect(bootstrap).toHaveValue("synthetic-bootstrap");
		expect(password).toHaveValue("synthetic-password");
		fireEvent.change(input, { target: { value: "corrected-synthetic-value" } });
		expect(screen.queryByRole("alert")).toBeNull();
		expect(input).not.toHaveAttribute("aria-invalid");
		submit();
		await waitFor(() => expect(onComplete).toHaveBeenCalledTimes(1));
		expect(fetch).toHaveBeenCalledTimes(2);
	});

	it("allows passwords beyond the default server maximum for configured servers", async () => {
		const fetch = vi.fn().mockResolvedValue(new Response(null, { status: 204 }));
		vi.stubGlobal("fetch", fetch);
		const { bootstrap, password, submit, onComplete } = renderSetup();
		fill(bootstrap, password, "x".repeat(1025));
		submit();
		await waitFor(() => expect(onComplete).toHaveBeenCalled());
	});

	it("shows a network failure as a form alert and clears it when editing", async () => {
		vi.stubGlobal("fetch", vi.fn().mockRejectedValue(new TypeError("synthetic network failure")));
		const { bootstrap, password, submit } = renderSetup();
		fill(bootstrap, password);
		submit();
		expect(await screen.findByRole("alert")).toHaveTextContent("The server could not be reached");
		expect(bootstrap).not.toHaveAttribute("aria-invalid");
		expect(password).not.toHaveAttribute("aria-invalid");
		fireEvent.change(password, { target: { value: "corrected-password" } });
		expect(screen.queryByRole("alert")).toBeNull();
	});
});
