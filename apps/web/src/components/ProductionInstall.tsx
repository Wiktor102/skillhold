import { useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { bootstrapQuery, releasesQuery } from "../api/queries";
import { CopyBox, WindowsDownload } from "./InstallControls";
import { Choices, Disclosure, Note, Screen, Steps, WindowsControl } from "./InstallScreen";
import styles from "./InstallInstructions.module.css";
import dialog from "./Dialog.module.css";
import page from "../pages/DevicesPage.module.css";
import { releaseOrigin } from "./releaseOrigin";
// Releases fail verification if this is not the certificate that signed them.
import windowsCertificate from "./windowsCertificate.json";

/** Each screen asks one question or offers one action. */
export type InstallScreen = "platform" | "linux" | "history" | "certificate" | "trust" | "download" | "reinstall";

// Asks for administrator rights itself, because PowerShell opened from a folder does not have them.
// The window stays open to show the result.
const trustCommand =
	'Start-Process cmd -Verb RunAs -ArgumentList "/k certutil -addstore TrustedPeople ""$PWD\\Skillhold.cer"""';
const github = "https://github.com/Wiktor102/skillhold/releases/download";

type Downloads = { version: string; installer: string; windows: string | null; certificate: string | null };

function useDownloads(): Downloads | string {
	const version = useQuery(bootstrapQuery).data?.serverVersion;
	const releases = useQuery(releasesQuery);
	const validVersion =
		typeof version === "string" && /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-rc\.[1-9]\d*)?$/.test(version);
	if (!validVersion) return "Downloads require a production release version of the server.";
	if (releases.isPending) return "Checking downloads…";
	if (releases.isError || (releases.data.isConfigured && releases.data.unavailableReason))
		return "Downloads are unavailable. Check the release settings on the server.";
	const origin = releaseOrigin(releases.data.releaseOrigin || github);
	if (!origin) return "Downloads are unavailable. Check the HTTPS download address on the server.";
	const isGitHub = origin === github;
	const releasePath = `${origin}/${isGitHub ? "v" : ""}${version}`;
	const artifact = releases.data.releases
		.find(release => release.version === version)
		?.artifacts.find(item => item.component === "client" && item.platform === "windows");
	const fileName = artifact?.fileName ?? (isGitHub ? `skillhold-client-${version}-windows-x64.msix` : null);
	return {
		version,
		installer: `curl -fsSL --proto '=https' '${isGitHub ? releasePath : origin}/install.sh' -o install.sh && sh install.sh --origin '${origin}' --release-version '${version}'`,
		windows: fileName && `${releasePath}/${encodeURIComponent(fileName)}`,
		// A private mirror may use a certificate that Windows already trusts, so only ours needs setting up.
		certificate: isGitHub ? `${releasePath}/Skillhold.cer` : null
	};
}

/** Two ways to do the same thing. The command is for computers where another app opens .cer files. */
function TrustSteps() {
	const [powerShell, setPowerShell] = useState(false);
	return (
		<>
			<div className={dialog.tabs} role="group" aria-label="How to set it up">
				<button aria-pressed={!powerShell} onClick={() => setPowerShell(false)}>
					Open the file
				</button>
				<button aria-pressed={powerShell} onClick={() => setPowerShell(true)}>
					PowerShell
				</button>
			</div>
			{powerShell ? (
				<Steps
					steps={[
						{
							title: "Open PowerShell in the folder with Skillhold.cer",
							actions: [
								<>
									In File Explorer, click the address bar, type <WindowsControl>powershell</WindowsControl>{" "}
									and press Enter
								</>
							]
						},
						{
							title: "Paste this command and press Enter",
							actions: [<CopyBox value={trustCommand} />, "Allow the change when Windows asks"]
						},
						{
							title: "Check the result",
							actions: ["The new window should say the command completed successfully"]
						}
					]}
				/>
			) : (
				<>
					<Steps
						steps={[
							{
								title: "Open Skillhold.cer on that computer",
								actions: [
									<>
										Click <WindowsControl>Install Certificate…</WindowsControl>
									</>
								]
							},
							{
								title: "Install it for the whole computer",
								actions: [
									<>
										Select <WindowsControl option>Local Machine</WindowsControl>
									</>,
									<>
										Click <WindowsControl>Next</WindowsControl> and allow the change
									</>
								]
							},
							{
								title: "Put it in Trusted People",
								actions: [
									<>
										Select the second option{" "}
										<WindowsControl option>Place all certificates in the following store</WindowsControl>
									</>,
									<>
										Click <WindowsControl>Browse…</WindowsControl> and pick{" "}
										<WindowsControl>Trusted People</WindowsControl>
									</>
								]
							},
							{
								title: "Finish",
								actions: [
									<>
										Click <WindowsControl>Next</WindowsControl> and then{" "}
										<WindowsControl>Finish</WindowsControl>
									</>
								]
							}
						]}
					/>
					<p>Does another app open the file? Use the PowerShell tab.</p>
				</>
			)}
		</>
	);
}

export function ProductionInstall({
	server,
	screen,
	onScreen,
	onInstalled
}: {
	server: string;
	screen: InstallScreen;
	onScreen: (screen: InstallScreen) => void;
	onInstalled: () => void;
}) {
	const downloads = useDownloads();
	if (typeof downloads === "string") return <p role="status">{downloads}</p>;
	const { version, installer, windows, certificate } = downloads;
	const installed = { label: "I’ve installed it", onClick: onInstalled };

	switch (screen) {
		case "platform":
			return (
				<Screen title="What are you installing it on?">
					<Choices
						options={[
							{
								icon: "windows",
								label: "Windows",
								onChoose: () => onScreen(certificate ? "history" : "download")
							},
							{ icon: "terminal", label: "Linux", onChoose: () => onScreen("linux") }
						]}
					/>
				</Screen>
			);
		case "linux":
			return (
				<Screen
					title="Run this in a terminal on that computer"
					onBack={() => onScreen("platform")}
					next={{ label: "I’ve run it", onClick: onInstalled }}
				>
					<CopyBox value={`${installer} --pair --server '${server}'`} />
					<Disclosure icon="help" title="Troubleshooting">
						<p>
							Over SSH, run the command as the account that owns the coding agents. User services need a
							working systemd user manager and lingering to survive logout. For a root-owned home, add{" "}
							<code>--allow-root</code> for system services that start at boot.
						</p>
						<p>
							Stop Skillhold before reinstalling. Your device identity, settings, private data and pending
							edits are preserved.
						</p>
					</Disclosure>
				</Screen>
			);
		case "history":
			return (
				<Screen title="Has that computer had Skillhold before?" onBack={() => onScreen("platform")}>
					<Choices
						options={[
							{
								icon: "first",
								label: "No, this is the first time",
								onChoose: () => onScreen("certificate")
							},
							{ icon: "again", label: "Yes, it has", onChoose: () => onScreen("reinstall") }
						]}
					/>
				</Screen>
			);
		case "certificate":
			return (
				<Screen
					title="Download our certificate"
					onBack={() => onScreen("history")}
					next={{ label: "It matches", onClick: () => onScreen("trust") }}
				>
					<div className={styles.download}>
						<a className={page.primaryButton} download href={certificate ?? undefined}>
							Download certificate
						</a>
					</div>
					<Note title="Check the certificate before installing it">
						Run this command in PowerShell in the download folder. Only continue if it prints the fingerprint
						below.
					</Note>
					<CopyBox value="certutil -hashfile Skillhold.cer SHA256" />
					<p className={styles.fingerprint}>
						Expected fingerprint
						<code>{windowsCertificate.sha256}</code>
					</p>
				</Screen>
			);
		case "trust":
			return (
				<Screen
					title="Make Windows trust the certificate"
					onBack={() => onScreen("certificate")}
					next={{ label: "It’s set up", onClick: () => onScreen("download") }}
				>
					<TrustSteps />
				</Screen>
			);
		case "download":
		case "reinstall":
			return (
				<Screen
					title="Install Skillhold"
					onBack={() => onScreen(screen === "reinstall" ? "history" : certificate ? "trust" : "platform")}
					next={windows ? installed : undefined}
				>
					{windows ? (
						<WindowsDownload url={windows} version={version} />
					) : (
						<p>No Windows installer for this server version is in the catalog.</p>
					)}
					{screen === "reinstall" && (
						<Note
							title="Hopefully it still trusts our certificate"
							action={{ label: "Set up the certificate", onClick: () => onScreen("certificate") }}
						>
							Windows will block the installer if it doesn’t.
						</Note>
					)}
				</Screen>
			);
	}
}
