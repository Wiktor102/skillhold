import { useState } from "react";
import type { DevelopmentPackagesResponse } from "@skillhold/api-client";
import { developmentIdentity } from "../hooks/useDevelopment";
import { developmentOrigin, isLoopback } from "./developmentOrigin";
import styles from "./InstallInstructions.module.css";

export function DevelopmentInstallInstructions({
	serverOrigin,
	packages,
	error
}: {
	serverOrigin: string;
	packages?: DevelopmentPackagesResponse;
	error: boolean;
}) {
	const [address, setAddress] = useState(serverOrigin);
	const server = developmentOrigin(address);
	const origin = server ? `${server}/api/development/downloads` : null;
	const platforms = (packages?.platforms ?? []).filter(
		platform =>
			platform.platform !== "windows" ||
			(platform.architecture === "x64" &&
				platform.artifactFileName.endsWith(".msix") &&
				platform.installerFileName === platform.artifactFileName)
	);
	const windowsAvailable = platforms.some(platform => platform.platform === "windows");
	return (
		<details className={styles.panel}>
			<summary>Install on a computer</summary>
			<p>
				{packages
					? developmentIdentity(packages)
					: error
						? "Development downloads could not be checked. Refresh and try again."
						: "Checking development downloads…"}
			</p>
			{packages?.stale ? (
				<p role="status">
					Downloads are stale. Run <code>pnpm dev:packages</code> on the server host, then use the refreshed
					packages.
				</p>
			) : null}
			<label className={styles.label} htmlFor="development-server">
				Development server address
			</label>
			<input
				id="development-server"
				className={styles.input}
				type="url"
				value={address}
				onChange={event => setAddress(event.target.value)}
				aria-describedby="development-address-help"
				aria-invalid={!server}
			/>
			<p id="development-address-help">
				Use the dashboard address reachable from the installing computer. HTTP is permitted only with explicit
				development trust.
			</p>
			{isLoopback(address) ? (
				<p role="status">
					This loopback address reaches only the current computer. Enter the server host's LAN IP, for example
					http://192.0.2.10:5173, before installing on another computer.
				</p>
			) : null}
			{!server ? (
				<p role="alert">
					Enter an HTTP or HTTPS server address without credentials, paths, query parameters or fragments.
				</p>
			) : null}
			<p>
				Only use these downloads on a trusted development network. Pin this server's public verification key and
				approve the displayed pairing code in Devices. Downloads contain no enrollment credentials.
			</p>
			{server && origin
				? platforms.map(platform => {
						const windows = platform.platform === "windows";
						const installer = `${origin}/${encodeURIComponent(platform.installerFileName)}`;
						if (windows)
							return (
								<section key={`${platform.platform}-${platform.architecture}`}>
									<h3>Windows {platform.architecture}</h3>
									<div className={styles.downloads}>
										<a href={installer} download>
											Download Windows installer
										</a>
									</div>
									<p>
										Double-click the MSIX installer, then open Skillhold and enter <code>{server}</code>.
										For HTTP, explicitly select "Allow HTTP for a Development server" in setup.
									</p>
									<p>
										Approve its displayed code in Devices. You can approve on another device. No separate
										PowerShell installation is required.
									</p>
									<p>
										Before installing, obtain the development signing certificate .cer file from your
										operator through a trusted channel. Compare its fingerprint and publisher identity
										with the operator, then follow the operator's Windows certificate trust instructions.
										The release verification key is separate from the Windows signing certificate.
									</p>
								</section>
							);
						return (
							<section key={`${platform.platform}-${platform.architecture}`}>
								<h3>Linux {platform.architecture}</h3>
								<div className={styles.downloads}>
									<a href={installer} download>
										Download Linux installer
									</a>
									<a href={`${origin}/${encodeURIComponent(platform.artifactFileName)}`} download>
										Download {platform.architecture} package
									</a>
									<a href={`${origin}/release-public-key.pem`} download>
										Download public verification key
									</a>
								</div>
								<pre>
									<code>
										{`curl -fsSL '${installer}' -o install.sh\ncurl -fsSL '${origin}/release-public-key.pem' -o release-public-key.pem\nsh install.sh --origin '${origin}' --development --public-key ./release-public-key.pem${server.startsWith("http:") ? " --allow-http" : ""} --pair --server '${server}'`}
									</code>
								</pre>
							</section>
						);
					})
				: null}
			{packages && platforms.length === 0 ? (
				<p>
					No validated packages are available. Run <code>pnpm dev:packages</code> on the server host.
				</p>
			) : null}
			{packages && !windowsAvailable ? (
				<p>
					{packages.windowsPrerequisite ||
						"No native Windows installer is available. Build and sign a matching MSIX on a Windows host; legacy ZIP packages are not native installers."}
				</p>
			) : null}
			<details>
				<summary>Network, headless Linux and repeat installs</summary>
				<p>
					Vite listens on the host's interfaces and proxies API requests to the loopback API. Allow the dashboard
					port {server ? new URL(server).port || (server.startsWith("https:") ? "443" : "80") : "5173"} through
					your host firewall only for your trusted network. The API port does not need LAN exposure.
				</p>
				<p>
					Over SSH, run the Linux command as the account owning the coding agents and approve its code here. For
					root's personal home, add <code>--allow-root</code> to install root-owned system services with boot
					startup. User services need a working user systemd manager and authorized lingering for logout survival.
					Missing managers cause registration to fail.
				</p>
				<p>
					Repeat installation preserves device identity, settings, private data and pending edits. Stop the
					companion before repair. Uninstall preserves skills by default; revoke the device separately in Devices
					to invalidate its credentials. See the repository's development guide for stop, repair, uninstall and
					isolated test-root options.
				</p>
			</details>
		</details>
	);
}
