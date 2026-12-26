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

function mount(serverOrigin: string, releaseOrigin: string | null, serverVersion = "0.8.0-rc.1") {
	const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
	client.setQueryData(["bootstrap"], { isDevelopment: false, serverVersion });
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
it("pins public downloads to the running server and explains how to trust the Windows certificate", () => {
	mount(server, null);
	fireEvent.click(screen.getByText("Windows"));
	const root = "https://github.com/Wiktor102/skillhold/releases/download/v0.8.0-rc.1";
	expect(screen.getByRole("link", { name: "Download Skillhold for Windows" })).toHaveAttribute(
		"href",
		root + "/skillhold-windows-x64.msix"
	);
	expect(screen.getByRole("link", { name: "Skillhold.cer" })).toHaveAttribute("href", root + "/Skillhold.cer");
	expect(screen.getByText(/check that its SHA-256 fingerprint matches/)).toBeInTheDocument();
	expect(screen.queryByText("Install a different version")).toBeNull();
	fireEvent.click(screen.getByText(/I’ve installed it/));
	expect(screen.getByText(server)).toBeInTheDocument();
	fireEvent.click(screen.getByText(/Back/));
	fireEvent.click(screen.getByText("Linux"));
	expect(screen.getByText(/curl/).textContent).toBe(
		`curl -fsSL --proto '=https' '${root}/install.sh' -o install.sh && sh install.sh --origin 'https://github.com/Wiktor102/skillhold/releases/download' --release-version '0.8.0-rc.1' --pair --server '${server}'`
	);
});
it("retains an explicitly configured private release origin", () => {
	mount(server, origin);
	fireEvent.click(screen.getByText("Windows"));
	expect(screen.getByRole("link", { name: "Download Skillhold for Windows" })).toHaveAttribute(
		"href",
		origin + "/0.8.0-rc.1/skillhold-windows-x64.msix"
	);
});
it("offers matching public assets without a local catalog", () => {
	mount(server, null, "0.8.2");
	fireEvent.click(screen.getByText("Windows"));
	expect(screen.getByRole("link", { name: "Download Skillhold for Windows" })).toHaveAttribute(
		"href",
		"https://github.com/Wiktor102/skillhold/releases/download/v0.8.2/skillhold-client-0.8.2-windows-x64.msix"
	);
});
it.each(["0.8.0-dev.012345", "0.8.0-dev.012345.dirty", "0.8.0';touch bad", "unknown"])(
	"withholds downloads for a non-release server version",
	version => {
		mount(server, null, version);
		fireEvent.click(screen.getByText("Windows"));
		expect(screen.queryByRole("link")).toBeNull();
		fireEvent.click(screen.getByText("Linux"));
		expect(screen.queryByText(/curl/)).toBeNull();
	}
);
it.each([
	[server, "https://user:pass@fixture.invalid"],
	["http://dashboard.example.invalid", origin]
])("withholds unsafe commands and links", (dashboard, location) => {
	mount(dashboard, location);
	fireEvent.click(screen.getByText("Windows"));
	expect(screen.queryByRole("link")).toBeNull();
	fireEvent.click(screen.getByText("Linux"));
	expect(screen.queryByText(/curl/)).toBeNull();
});

it("uses version-prefixed GitHub paths when the catalog normalizes its trailing slash", () => {
	mount(server, "https://github.com/Wiktor102/skillhold/releases/download/");
	fireEvent.click(screen.getByText("Windows"));
	expect(screen.getByRole("link", { name: "Download Skillhold for Windows" })).toHaveAttribute(
		"href",
		"https://github.com/Wiktor102/skillhold/releases/download/v0.8.0-rc.1/skillhold-windows-x64.msix"
	);
});
