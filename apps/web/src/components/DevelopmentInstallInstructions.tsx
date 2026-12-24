import type { DevelopmentPackagesResponse } from "@skillhold/api-client";
import { developmentIdentity } from "../hooks/useDevelopment";
import { CopyBox, WindowsDownload } from "./InstallControls";

export function DevelopmentInstallInstructions({
	server,
	packages,
	error,
	windows
}: {
	server: string;
	packages?: DevelopmentPackagesResponse;
	error: boolean;
	windows: boolean;
}) {
	if (!packages)
		return (
			<p>
				{error
					? "Development downloads could not be checked. Refresh and try again."
					: "Checking development downloads…"}
			</p>
		);
	const origin = server + "/api/development/downloads";
	const platform = packages.platforms.find(p =>
		windows
			? p.platform === "windows" &&
				p.architecture === "x64" &&
				p.artifactFileName.endsWith(".msix") &&
				p.installerFileName === p.artifactFileName
			: p.platform === "linux" && p.architecture === "x64"
	);
	const installer = platform && origin + "/" + encodeURIComponent(platform.installerFileName);
	return (
		<>
			{packages.stale && <p role="status">Downloads are stale. Refresh development packages before installing.</p>}
			{platform && installer ? (
				windows ? (
					<WindowsDownload url={installer} version={packages.version} />
				) : (
					<>
						<p>
							Run this on the new device on a trusted network. Verify the public key with your operator before
							running the installer.
						</p>
						<CopyBox
							key={server}
							value={`curl -fsSL '${installer}' -o install.sh\ncurl -fsSL '${origin}/release-public-key.pem' -o release-public-key.pem\nsh install.sh --origin '${origin}' --development --public-key ./release-public-key.pem${server.startsWith("http:") ? " --allow-http" : ""} --pair --server '${server}'`}
						/>
						<details>
							<summary>Development files</summary>
							<a href={installer} download>
								Download Linux installer
							</a>
							<a href={origin + "/" + encodeURIComponent(platform.artifactFileName)} download>
								Download {platform.architecture} package
							</a>
							<a href={origin + "/release-public-key.pem"} download>
								Download public verification key
							</a>
						</details>
					</>
				)
			) : (
				<p>No validated {windows ? "Windows" : "Linux"} installer is available.</p>
			)}
			<details>
				<summary>Development build</summary>
				{developmentIdentity(packages)}
				{windows && !platform && (
					<p>
						{packages.windowsPrerequisite ||
							"Build and sign a matching MSIX on Windows. Legacy ZIP packages are not native installers."}
					</p>
				)}
			</details>
		</>
	);
}
