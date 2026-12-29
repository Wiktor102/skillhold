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
const github = "https://github.com/Wiktor102/skillhold/releases/download";
const choose = (name: string | RegExp) => fireEvent.click(screen.getByRole("button", { name }));
const link = (name: string) => screen.getByRole("link", { name });

it("sets up the certificate before the first Windows install, with one action on each screen", () => {
	mount(server, null);
	expect(screen.queryByRole("link")).toBeNull();
	choose("Windows");
	expect(screen.getByRole("heading", { name: /had Skillhold before/ })).toHaveFocus();
	expect(screen.queryByRole("link")).toBeNull();

	choose(/first time/);
	expect(screen.getAllByRole("link")).toEqual([link("Download certificate")]);
	expect(link("Download certificate")).toHaveAttribute("href", github + "/v0.8.0-rc.1/Skillhold.cer");
	expect(screen.getByText(/Only continue if it prints the fingerprint below/)).toBeVisible();
	expect(screen.getByText("certutil -hashfile Skillhold.cer SHA256")).toBeVisible();
	expect(screen.getByText(/^[0-9a-f]{64}$/)).toBeVisible();

	choose(/It matches/);
	expect(screen.queryByRole("link")).toBeNull();
	expect(screen.getByRole("button", { name: "Open the file" })).toHaveAttribute("aria-pressed", "true");
	expect(screen.getByText("Install Certificate…")).toBeVisible();
	choose("PowerShell");
	expect(screen.queryByText("Install Certificate…")).toBeNull();
	expect(screen.getByText(/-addstore TrustedPeople/).textContent).toBe(
		'Start-Process cmd -Verb RunAs -ArgumentList "/k certutil -addstore TrustedPeople ""$PWD\\Skillhold.cer"""'
	);

	choose(/It’s set up/);
	expect(screen.getAllByRole("link")).toEqual([link("Download Skillhold for Windows")]);
	expect(link("Download Skillhold for Windows")).toHaveAttribute(
		"href",
		github + "/v0.8.0-rc.1/skillhold-windows-x64.msix"
	);
	expect(screen.queryByText(/still trusts our certificate/)).toBeNull();

	choose(/I’ve installed it/);
	expect(screen.getByText(server)).toBeInTheDocument();
	choose(/Back/);
	expect(link("Download Skillhold for Windows")).toBeInTheDocument();
	choose(/Back/);
	expect(screen.getByText("Install Certificate…")).toBeInTheDocument();
	choose(/Back/);
	expect(link("Download certificate")).toBeInTheDocument();
});
it("takes a computer that had Skillhold straight to the download, with a way back to the certificate", () => {
	mount(server, null);
	choose("Windows");
	choose(/Yes, it has/);
	expect(link("Download Skillhold for Windows")).toBeInTheDocument();
	choose(/Set up the certificate/);
	expect(link("Download certificate")).toBeInTheDocument();
	choose(/It matches/);
	choose(/It’s set up/);
	expect(link("Download Skillhold for Windows")).toBeInTheDocument();
});
it("pins the Linux command to the running server", () => {
	mount(server, null);
	choose("Linux");
	expect(screen.getByText(/curl/).textContent).toBe(
		`curl -fsSL --proto '=https' '${github}/v0.8.0-rc.1/install.sh' -o install.sh && sh install.sh --origin '${github}' --release-version '0.8.0-rc.1' --pair --server '${server}'`
	);
	choose(/Back/);
	expect(screen.getByRole("button", { name: "Windows" })).toBeInTheDocument();
});
it("skips our certificate for an explicitly configured private release origin", () => {
	mount(server, origin);
	choose("Windows");
	expect(link("Download Skillhold for Windows")).toHaveAttribute(
		"href",
		origin + "/0.8.0-rc.1/skillhold-windows-x64.msix"
	);
	choose(/Back/);
	expect(screen.getByRole("button", { name: "Linux" })).toBeInTheDocument();
});
it("offers matching public assets without a local catalog", () => {
	mount(server, null, "0.8.2");
	choose("Windows");
	choose(/Yes, it has/);
	expect(link("Download Skillhold for Windows")).toHaveAttribute(
		"href",
		github + "/v0.8.2/skillhold-client-0.8.2-windows-x64.msix"
	);
});
it.each(["0.8.0-dev.012345", "0.8.0-dev.012345.dirty", "0.8.0';touch bad", "unknown"])(
	"withholds downloads for a non-release server version",
	version => {
		mount(server, null, version);
		expect(screen.getByRole("status")).toHaveTextContent(/production release version/);
		expect(screen.queryByRole("button", { name: /Windows|Linux/ })).toBeNull();
	}
);
it.each([
	[server, "https://user:pass@fixture.invalid"],
	["http://dashboard.example.invalid", origin]
])("withholds unsafe commands and links", (dashboard, location) => {
	mount(dashboard, location);
	expect(screen.getByText(/Check the HTTPS download address|Open your dashboard over HTTPS/)).toBeInTheDocument();
	expect(screen.queryByRole("button", { name: /Windows|Linux/ })).toBeNull();
});
it("uses version-prefixed GitHub paths when the catalog normalizes its trailing slash", () => {
	mount(server, github + "/");
	choose("Windows");
	choose(/Yes, it has/);
	expect(link("Download Skillhold for Windows")).toHaveAttribute(
		"href",
		github + "/v0.8.0-rc.1/skillhold-windows-x64.msix"
	);
});
