import { useState, type ReactNode } from "react";
import { useQuery } from "@tanstack/react-query";
import { fetchReleases } from "../api/updates";
import { libraryQuery } from "../api/queries";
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
	const [releaseId, setReleaseId] = useState("");
	const releases = useQuery({
		queryKey: ["releases"],
		queryFn: ({ signal }) => fetchReleases(signal),
		staleTime: 60_000,
		retry: false
	});
	const trustedOrigin = releaseOrigin(releases.data?.releaseOrigin ?? "");
	const nativeReleases = (releases.data?.releases ?? []).flatMap(release => {
		const artifact = release.artifacts.find(
			item =>
				item.component === "client" &&
				item.platform === "windows" &&
				item.architecture === "x64" &&
				/^[a-zA-Z0-9_-][a-zA-Z0-9._-]*\.msix$/.test(item.fileName) &&
				!item.fileName.includes("..")
		);
		return artifact && /^[a-zA-Z0-9][a-zA-Z0-9.+-]*$/.test(release.version) && !release.version.includes("..")
			? [{ release, artifact }]
			: [];
	});
	const selected = nativeReleases.find(item => item.release.releaseId === releaseId) ?? nativeReleases[0];

	if (!trustedOrigin || releases.isError)
		return (
			<p role="status">
				{releases.isPending
					? "Checking downloads…"
					: "Downloads are unavailable. Check the signed release catalog and HTTPS download address on the server."}
			</p>
		);
	if (!windows)
		return (
			<>
				<p>Run this in a terminal on the new device to install Skillhold and connect it to this server.</p>
				<CopyBox
					value={`curl -fsSL '${trustedOrigin}/install.sh' | sh -s -- --origin '${trustedOrigin}' --pair --server '${server}'`}
				/>
			</>
		);
	if (!selected) return <p>No native Windows installer is available in the trusted release catalog.</p>;
	return (
		<>
			<WindowsDownload
				url={`${trustedOrigin}/${encodeURIComponent(selected.release.version)}/${encodeURIComponent(selected.artifact.fileName)}`}
				version={selected.release.version}
			/>
			{nativeReleases.length > 1 && (
				<details>
					<summary>Install a different version</summary>
					<label>
						Windows release
						<select value={selected.release.releaseId} onChange={event => setReleaseId(event.target.value)}>
							{nativeReleases.map(({ release }) => (
								<option key={release.releaseId} value={release.releaseId}>
									{release.version}
								</option>
							))}
						</select>
					</label>
				</details>
			)}
		</>
	);
}
