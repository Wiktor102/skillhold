import { describe, expect, it } from "vitest";
import { fireEvent, render, screen } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { InstallInstructions } from "./InstallInstructions";
import { releaseOrigin } from "./releaseOrigin";

describe("release origin validation", () => {
	it("accepts HTTPS release paths and removes a trailing slash", () => {
		expect(releaseOrigin("https://releases.example.invalid/skillhold/")).toBe(
			"https://releases.example.invalid/skillhold"
		);
	});

	it("rejects credentials, HTTP, query secrets and command injection", () => {
		for (const value of [
			"http://fixture.invalid",
			"https://user:secret@fixture.invalid",
			"https://fixture.invalid?token=secret",
			"https://fixture.invalid/#fragment",
			"https://fixture.invalid/';touch /tmp/injected;'",
			"https://fixture.invalid/$(id)",
			"https://fixture.invalid/`id`"
		]) {
			expect(releaseOrigin(value)).toBeNull();
		}
	});
});

it("generates pairing commands with no credentials from explicit HTTPS origins", () => {
	render(
		<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
			<InstallInstructions serverOrigin="https://dashboard.example.invalid" />
		</QueryClientProvider>
	);
	fireEvent.click(screen.getByText("Install on a computer"));
	fireEvent.change(screen.getByLabelText("Trusted release origin"), {
		target: { value: "https://releases.example.invalid/skillhold" }
	});
	expect(screen.getByText(/curl -fsSL/).textContent).toContain("--pair --server 'https://dashboard.example.invalid'");
	expect(screen.getByText(/Invoke-WebRequest/).textContent).toContain("-Server 'https://dashboard.example.invalid'");
});

it("keeps insecure dashboards from generating authenticated install commands", () => {
	render(
		<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
			<InstallInstructions serverOrigin="http://dashboard.example.invalid" />
		</QueryClientProvider>
	);
	fireEvent.change(screen.getByLabelText("Trusted release origin"), {
		target: { value: "https://releases.example.invalid/skillhold" }
	});
	expect(screen.getByRole("status")).toHaveTextContent("Open your dashboard over HTTPS");
	expect(screen.queryByText(/curl -fsSL/)).toBeNull();
});
