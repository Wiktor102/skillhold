import { useQuery } from "@tanstack/react-query";
import { bootstrapQuery, releasesQuery } from "../api/queries";
import { CopyBox, WindowsDownload } from "./InstallControls";
import { Choices, Disclosure, Note, Screen, Steps, WindowsControl } from "./InstallScreen";
import styles from "./InstallInstructions.module.css";
import page from "../pages/DevicesPage.module.css";
import { releaseOrigin } from "./releaseOrigin";

/** Each screen asks one question or offers one action. */
export type InstallScreen = "platform" | "linux" | "history" | "certificate" | "download" | "reinstall";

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
	const configuredOrigin = releases.data.releaseOrigin?.replace(/\/$/, "");
	const privateOrigin = configuredOrigin && configuredOrigin !== github ? releaseOrigin(configuredOrigin) : null;
	if (configuredOrigin && configuredOrigin !== github && !privateOrigin)
		return "Downloads are unavailable. Check the HTTPS download address on the server.";
	const origin = privateOrigin ?? github;
	const releasePath = `${origin}/${privateOrigin ? "" : "v"}${version}`;
	const artifact = releases.data.releases
		.find(release => release.version === version)
		?.artifacts.find(
			item =>
				item.component === "client" &&
				item.platform === "windows" &&
				item.architecture === "x64" &&
				/^[a-zA-Z0-9_-][a-zA-Z0-9._-]*\.msix$/.test(item.fileName) &&
				!item.fileName.includes("..")
		);
	const fileName = artifact?.fileName ?? (privateOrigin ? null : `skillhold-client-${version}-windows-x64.msix`);
	return {
		version,
		installer: `curl -fsSL --proto '=https' '${privateOrigin ?? releasePath}/install.sh' -o install.sh && sh install.sh --origin '${origin}' --release-version '${version}'`,
		windows: fileName && `${releasePath}/${encodeURIComponent(fileName)}`,
		// A private mirror may use a certificate that Windows already trusts, so only ours needs setting up.
		certificate: privateOrigin ? null : `${releasePath}/Skillhold.cer`
	};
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
					title="Set up our certificate"
					onBack={() => onScreen("history")}
					next={{ label: "It’s set up", onClick: () => onScreen("download") }}
				>
					<div className={styles.download}>
						<a className={page.primaryButton} download href={certificate ?? undefined}>
							Download certificate
						</a>
					</div>
					<Note title="Why do I need this?">
						Windows only installs apps from publishers it trusts. You do this once per computer.
					</Note>
					<Disclosure icon="list" title="How to set it up in Windows">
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
											<WindowsControl option>
												Place all certificates in the following store
											</WindowsControl>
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
						<Disclosure icon="help" title="Check the file is genuine (optional)">
							<p>
								Run this next to the file. The result should match the fingerprint from whoever runs this
								server.
							</p>
							<CopyBox value="certutil -hashfile Skillhold.cer SHA256" />
						</Disclosure>
					</Disclosure>
				</Screen>
			);
		case "download":
		case "reinstall":
			return (
				<Screen
					title="Install Skillhold"
					onBack={() => onScreen(screen === "reinstall" ? "history" : certificate ? "certificate" : "platform")}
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
