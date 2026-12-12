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
	fireEvent.click(screen.getByText("Install the companion"));
	fireEvent.change(screen.getByLabelText("Trusted release origin"), {
		target: { value: "https://releases.example.invalid/skillhold" }
	});
	expect(screen.getByText(/curl -fsSL/).textContent).toContain("--pair --server 'https://dashboard.example.invalid'");
	expect(screen.queryByText(/Invoke-WebRequest/)).toBeNull();
	expect(screen.getByText(/No separate PowerShell/)).toBeInTheDocument();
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

it("downloads only a selected native artifact from the trusted catalog and retains Linux commands", () => {
	const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
	client.setQueryData(["releases"], {
		releases: [
			{
				releaseId: "native-fixture",
				version: "0.8.0-rc.1",
				artifacts: [
					{ component: "client", platform: "windows", architecture: "x64", fileName: "skillhold-windows-x64.msix" }
				]
			},
			{
				releaseId: "legacy-fixture",
				version: "0.7.0",
				artifacts: [
					{ component: "client", platform: "windows", architecture: "x64", fileName: "skillhold-windows-x64.zip" }
				]
			},
			{
				releaseId: "unsafe-fixture",
				version: "0.8.1",
				artifacts: [{ component: "client", platform: "windows", architecture: "x64", fileName: "../unsafe.msix" }]
			}
		],
		unavailableReason: null
	});
	render(
		<QueryClientProvider client={client}>
			<InstallInstructions serverOrigin="https://dashboard.example.invalid" />
		</QueryClientProvider>
	);
	fireEvent.change(screen.getByLabelText("Trusted release origin"), {
		target: { value: "https://releases.example.invalid/skillhold" }
	});
	expect(screen.queryByRole("link", { name: "Download Windows installer" })).toBeNull();
	fireEvent.change(screen.getByLabelText("Windows release"), { target: { value: "native-fixture" } });
	expect(screen.getByRole("link", { name: "Download Windows installer" })).toHaveAttribute(
		"href",
		"https://releases.example.invalid/skillhold/0.8.0-rc.1/skillhold-windows-x64.msix"
	);
	expect(screen.queryByRole("option", { name: "0.7.0" })).toBeNull();
	expect(screen.queryByRole("option", { name: "0.8.1" })).toBeNull();
	expect(screen.getByText(/curl -fsSL/)).toBeInTheDocument();
	expect(screen.getByText(/You can approve on another device/)).toBeInTheDocument();
});
