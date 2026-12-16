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

function mount(serverOrigin: string, releaseOrigin: string | null) {
	const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
	client.setQueryData(["bootstrap"], { isDevelopment: false });
	client.setQueryData(["releases"], {
		releaseOrigin,
		releases: [
			{
				releaseId: "native-fixture",
				version: "0.8.0-rc.1",
				artifacts: [
					{ component: "client", platform: "windows", architecture: "x64", fileName: "skillhold-windows-x64.msix" }
				]
			},
			{
				releaseId: "previous",
				version: "0.7.5",
				artifacts: [{ component: "client", platform: "windows", architecture: "x64", fileName: "previous.msix" }]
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
			<InstallInstructions
				serverOrigin={serverOrigin}
				onAnother={() => {}}
				onClose={() => {}}
				busy={false}
				connected={null}
			/>
		</QueryClientProvider>
	);
}
const server = "https://dashboard.example.invalid",
	origin = "https://releases.example.invalid/skillhold";
it("defaults to a safe native download and generates the Linux command from the catalog", () => {
	mount(server, origin);
	expect(screen.queryByLabelText("Trusted release origin")).toBeNull();
	fireEvent.click(screen.getByText("Windows"));
	expect(screen.getByRole("link")).toHaveAttribute("href", origin + "/0.8.0-rc.1/skillhold-windows-x64.msix");
	fireEvent.click(screen.getByText("Install a different version"));
	expect(screen.getAllByRole("option")).toHaveLength(2);
	fireEvent.change(screen.getByLabelText("Windows release"), { target: { value: "previous" } });
	expect(screen.getByRole("link")).toHaveAttribute("href", origin + "/0.7.5/previous.msix");
	fireEvent.click(screen.getByText(/I’ve installed it/));
	expect(screen.getByText(server)).toBeInTheDocument();
	fireEvent.click(screen.getByText(/Back/));
	fireEvent.click(screen.getByText("Linux"));
	expect(screen.getByText(/curl/).textContent).toBe(
		"curl -fsSL '" + origin + "/install.sh' | sh -s -- --origin '" + origin + "' --pair --server '" + server + "'"
	);
});
it.each([
	[server, null],
	[server, "https://user:pass@fixture.invalid"],
	["http://dashboard.example.invalid", origin]
])("withholds unsafe commands and links", (dashboard, location) => {
	mount(dashboard!, location);
	fireEvent.click(screen.getByText("Windows"));
	expect(screen.queryByRole("link")).toBeNull();
	fireEvent.click(screen.getByText("Linux"));
	expect(screen.queryByText(/curl/)).toBeNull();
});
