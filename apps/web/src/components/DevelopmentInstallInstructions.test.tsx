import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { InstallInstructions } from "./InstallInstructions";
import { describe, expect, it } from "vitest";
import { fireEvent, render, screen } from "@testing-library/react";
import type { DevelopmentPackagesResponse } from "@skillhold/api-client";
import { DevelopmentInstallInstructions } from "./DevelopmentInstallInstructions";
import { developmentOrigin, isLoopback } from "./developmentOrigin";

const packages: DevelopmentPackagesResponse = {
	version: "0.1.0",
	sourceCommit: "0123456789abcdef",
	dirty: true,
	inputFingerprint: "fixture",
	builtAt: null,
	stale: true,
	platforms: [
		{
			platform: "linux",
			architecture: "x64",
			installerFileName: "install.sh",
			artifactFileName: "skillhold-linux-x64.tar.gz"
		}
	],
	windowsPrerequisite: "Supply a matching Windows-host build."
};

describe("development server addresses", () => {
	it("accepts explicit HTTP and HTTPS and recognizes loopback", () => {
		expect(developmentOrigin("http://192.0.2.10:5173/")).toBe("http://192.0.2.10:5173");
		expect(developmentOrigin("https://fixture.invalid")).toBe("https://fixture.invalid");
		for (const value of ["http://localhost:5173", "http://127.0.0.2:5173", "http://[::1]:5173"])
			expect(isLoopback(value)).toBe(true);
	});
	it("rejects secrets, shell syntax and non-origin URLs", () => {
		for (const value of [
			"javascript:alert(1)",
			"http://owner:secret@fixture.invalid",
			"http://fixture.invalid?token=secret",
			"http://fixture.invalid/#x",
			"http://fixture.invalid/path",
			"http://fixture.invalid/';touch x;'",
			"http://fixture.invalid/$(id)",
			"http://fixture.invalid/`id`",
			"http://fixture.invalid\n"
		])
			expect(developmentOrigin(value)).toBeNull();
	});
});

it("offers only built platforms and shows stale identity with loopback guidance", () => {
	const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
	client.setQueryData(["bootstrap"], { isDevelopment: true });
	client.setQueryData(["development-packages"], packages);
	render(
		<QueryClientProvider client={client}>
			<InstallInstructions
				onClose={() => {}}
				onAnother={() => {}}
				connected={null}
				busy={false}
				serverOrigin="http://localhost:5173"
			/>
		</QueryClientProvider>
	);
	fireEvent.click(screen.getByText("Linux"));
	fireEvent.click(screen.getByText("Development files"));
	expect(screen.getByText(/0.1.0 · 01234567 · dirty/)).toBeInTheDocument();
	expect(screen.getByText(/Downloads are stale/)).toBeInTheDocument();
	expect(screen.getByText(/host's LAN IP/)).toBeInTheDocument();
	expect(screen.getByRole("link", { name: "Download Linux installer" })).toHaveAttribute(
		"href",
		"http://localhost:5173/api/development/downloads/install.sh"
	);
	expect(screen.queryByRole("link", { name: "Download Skillhold for Windows" })).toBeNull();
	fireEvent.change(screen.getByLabelText("Development server address"), { target: { value: "http://192.0.2.10:5173" } });
	expect(screen.getByText(/sh install.sh/).textContent).toContain(
		"--development --public-key ./release-public-key.pem --allow-http --pair --server 'http://192.0.2.10:5173'"
	);
	fireEvent.change(screen.getByLabelText("Development server address"), {
		target: { value: "http://fixture.invalid?token=secret" }
	});
	expect(screen.getByRole("alert")).toBeInTheDocument();
	expect(screen.queryByText(/sh install.sh/)).toBeNull();
	expect(screen.queryByRole("link")).toBeNull();
});

it("offers graphical Windows setup only when a native package exists", () => {
	render(
		<DevelopmentInstallInstructions
			windows
			server="http://192.0.2.10:5173"
			packages={{
				...packages,
				stale: false,
				platforms: [
					{
						platform: "windows",
						architecture: "x64",
						installerFileName: "skillhold-windows-x64.msix",
						artifactFileName: "skillhold-windows-x64.msix"
					}
				]
			}}
			error={false}
		/>
	);
	expect(screen.getByRole("link", { name: "Download Skillhold for Windows" })).toBeInTheDocument();
	expect(screen.getByRole("link", { name: "Download Skillhold for Windows" })).toHaveAttribute(
		"href",
		"http://192.0.2.10:5173/api/development/downloads/skillhold-windows-x64.msix"
	);
	expect(screen.queryByText(/Invoke-WebRequest/)).toBeNull();
});

it("does not offer a legacy Windows ZIP as an ordinary installer", () => {
	render(
		<DevelopmentInstallInstructions
			windows
			server="http://192.0.2.10:5173"
			error={false}
			packages={{
				...packages,
				windowsPrerequisite: "",
				platforms: [
					{
						platform: "windows",
						architecture: "x64",
						installerFileName: "install.ps1",
						artifactFileName: "skillhold-windows-x64.zip"
					}
				]
			}}
		/>
	);
	expect(screen.queryByRole("link", { name: "Download Skillhold for Windows" })).toBeNull();
	expect(screen.queryByText(/Invoke-WebRequest/)).toBeNull();
	expect(screen.getByText(/Legacy ZIP packages are not native installers/)).toBeInTheDocument();
});
