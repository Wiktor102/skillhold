import { useState, type ReactNode } from "react";
import { useQuery } from "@tanstack/react-query";
import { bootstrapQuery, libraryQuery, releasesQuery } from "../api/queries";
import styles from "./InstallInstructions.module.css";
import page from "../pages/DevicesPage.module.css";
import { releaseOrigin } from "./releaseOrigin";
import { developmentOrigin, isLoopback } from "./developmentOrigin";
import { useDevelopment } from "../hooks/useDevelopment";
import { DevelopmentInstallInstructions } from "./DevelopmentInstallInstructions";
import { Dialog } from "./Dialog";
import dialog from "./Dialog.module.css";
import { CopyBox, WindowsDownload } from "./InstallControls";

export function InstallInstructions({
	serverOrigin = window.location.origin,
	onClose,
	onAnother,
	connected,
	confirmation,
	pending,
	busy,
	error
}: {
	serverOrigin?: string;
	onClose: () => void;
	onAnother: () => void;
	connected: string | null;
	busy: boolean;
	error?: ReactNode;
	confirmation?: ReactNode;
	pending?: ReactNode;
}) {
	const { isDevelopment, packages, checking } = useDevelopment();
	const [address, setAddress] = useState(serverOrigin);
	const [windows, setWindows] = useState(/^win/i.test(navigator.platform));
	const [waiting, setWaiting] = useState(false);
	const server = isDevelopment ? developmentOrigin(address) : releaseOrigin(serverOrigin);
	const library = useQuery({ ...libraryQuery(), enabled: !!connected });
	const count = library.data?.skills.filter(skill => skill.isShared && !skill.isDeleted).length;
	const step = confirmation ? 2 : waiting ? 1 : 0;
	return (
		<Dialog title={connected ? connected + " is connected" : "Add a device"} busy={busy} onClose={onClose}>
			{connected ? (
				<>
					<p>
						{count === undefined
							? "Your shared skills will sync automatically."
							: count === 0
								? "You have no shared skills yet."
								: "It’s downloading your " + count + " shared skill" + (count === 1 ? "" : "s") + " now."}
					</p>
					<footer>
						<button
							className={page.secondaryButton}
							onClick={() => {
								setWaiting(false);
								onAnother();
							}}
						>
							Add another
						</button>
						<button className={page.primaryButton} onClick={onClose}>
							Done
						</button>
					</footer>
				</>
			) : (
				<>
					<ol className={styles.steps}>
						{["Install", "Connect", "Confirm"].map((label, i) => (
							<li key={label} aria-current={i === step ? "step" : undefined}>
								{i + 1} {label}
								{step > i && " ✓"}
							</li>
						))}
					</ol>
					{confirmation ? (
						confirmation
					) : waiting ? (
						<>
							{windows && server && (
								<>
									<p>Open Skillhold on the new device and enter this address.</p>
									<CopyBox value={server} />
									{server.startsWith("http:") && (
										<p>Select “Allow HTTP for a Development server” only on a trusted network.</p>
									)}
								</>
							)}
							<p role="status" className={styles.waiting}>
								Waiting for the device to connect…
							</p>
							{pending}
							<footer>
								<button className={page.secondaryButton} onClick={() => setWaiting(false)}>
									← Back
								</button>
							</footer>
						</>
					) : (
						<>
							<div className={dialog.tabs}>
								{["Windows", "Linux"].map(platform => (
									<button
										key={platform}
										aria-pressed={windows === (platform === "Windows")}
										onClick={() => setWindows(platform === "Windows")}
									>
										{platform}
									</button>
								))}
							</div>
							{isDevelopment && isLoopback(serverOrigin) && (
								<label>
									Development server address
									<input
										type="url"
										aria-invalid={!server}
										value={address}
										onChange={event => setAddress(event.target.value)}
									/>
								</label>
							)}
							{checking ? (
								<p>Checking downloads…</p>
							) : !server ? (
								<p role="alert">
									{isDevelopment
										? "Enter an HTTP or HTTPS address without credentials, paths, query parameters or fragments."
										: "Open your dashboard over HTTPS to generate pairing commands."}
								</p>
							) : isDevelopment ? (
								<DevelopmentInstallInstructions
									windows={windows}
									server={server}
									packages={packages.data}
									error={packages.isError}
								/>
							) : (
								<ProductionInstallInstructions server={server} windows={windows} />
							)}
							<details>
								<summary>Troubleshooting</summary>
								{isDevelopment && (
									<>
										{isLoopback(address) && (
											<p>
												This loopback address works only on this device. Enter the host's LAN IP for
												other devices, for example http://192.0.2.10:5173.
											</p>
										)}
										<p>
											Use only a trusted network. Allow the dashboard port through the host firewall.
											Keep the API private. Run <code>pnpm dev:packages</code> on the server host to
											refresh downloads.
										</p>
										{windows && (
											<p>
												Get the development signing certificate (.cer) through a trusted channel.
												Compare its fingerprint and publisher identity with the operator before
												trusting it. The release verification key is separate.
											</p>
										)}
									</>
								)}
								{windows ? (
									<p>
										Use an MSIX signed by your trusted publisher. Double-click to install it. No separate
										PowerShell installation is required.
									</p>
								) : (
									<p>
										Over SSH, run the command as the account that owns the coding agents. User services
										need a working systemd user manager and lingering to survive logout. For a root-owned
										home, add <code>--allow-root</code> for system services that start at boot.
									</p>
								)}
								<p>
									Stop Skillhold before reinstalling. Your device identity, settings, private data and
									pending edits are preserved. Revoke access separately in Devices.
								</p>
							</details>
							<footer>
								<button
									className={page.secondaryButton}
									disabled={!server || checking}
									onClick={() => setWaiting(true)}
								>
									{windows ? "I’ve installed it →" : "I’ve run it →"}
								</button>
							</footer>
						</>
					)}
					{error}
				</>
			)}
		</Dialog>
	);
}

function ProductionInstallInstructions({ server, windows }: { server: string; windows: boolean }) {
	const version = useQuery(bootstrapQuery).data?.serverVersion;
	const releases = useQuery(releasesQuery);
	const validVersion =
		typeof version === "string" && /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-rc\.[1-9]\d*)?$/.test(version);
	if (!validVersion) return <p role="status">Downloads require a production release version of the server.</p>;

	if (releases.isPending) return <p role="status">Checking downloads…</p>;
	if (releases.isError || (releases.data.isConfigured && releases.data.unavailableReason))
		return <p role="status">Downloads are unavailable. Check the release settings on the server.</p>;
	const github = "https://github.com/Wiktor102/skillhold/releases/download";
	const configuredOrigin = releases.data?.releaseOrigin?.replace(/\/$/, "");
	const privateOrigin = configuredOrigin && configuredOrigin !== github ? releaseOrigin(configuredOrigin) : null;
	if (configuredOrigin && configuredOrigin !== github && !privateOrigin)
		return <p role="status">Downloads are unavailable. Check the HTTPS download address on the server.</p>;
	const origin = privateOrigin ?? github;
	const releasePath = `${origin}/${privateOrigin ? "" : "v"}${version}`;
	const catalogRelease = releases.data?.releases.find(release => release.version === version);
	const artifact = catalogRelease?.artifacts.find(
		item =>
			item.component === "client" &&
			item.platform === "windows" &&
			item.architecture === "x64" &&
			/^[a-zA-Z0-9_-][a-zA-Z0-9._-]*\.msix$/.test(item.fileName) &&
			!item.fileName.includes("..")
	);
	if (!windows)
		return (
			<>
				<p>Run this in a terminal on the new device to install Skillhold {version} and connect it to this server.</p>
				<CopyBox
					value={`curl -fsSL --proto '=https' '${privateOrigin ?? releasePath}/install.sh' -o install.sh && sh install.sh --origin '${origin}' --release-version '${version}' --pair --server '${server}'`}
				/>
			</>
		);
	if (privateOrigin && !artifact) return <p>No Windows installer for this server version is in the catalog.</p>;
	const fileName = artifact?.fileName ?? `skillhold-client-${version}-windows-x64.msix`;
	return (
		<>
			<WindowsDownload url={`${releasePath}/${encodeURIComponent(fileName)}`} version={version} />
			{!privateOrigin && (
				<p>
					First time on this computer? Windows blocks the installer until you trust its certificate. Download{" "}
					<a href={`${releasePath}/Skillhold.cer`}>Skillhold.cer</a> and check that its SHA-256 fingerprint matches
					the one you got from whoever runs this server. Then add it to Local Machine → Trusted People.
				</p>
			)}
		</>
	);
}
