import { useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { fetchReleases } from "../api/updates";
import styles from "./InstallInstructions.module.css";

import { releaseOrigin } from "./releaseOrigin";
import { useDevelopment } from "../hooks/useDevelopment";
import { DevelopmentInstallInstructions } from "./DevelopmentInstallInstructions";

export function InstallInstructions({
	serverOrigin = window.location.origin,
	open = false
}: {
	serverOrigin?: string;
	open?: boolean;
}) {
	const { isDevelopment, packages } = useDevelopment();
	return (
		<details className={styles.panel} open={open}>
			<summary>
				Install the companion
				<span className={styles.hint}>For local editing and coding agents, even on the server host</span>
			</summary>
			{isDevelopment ? (
				<DevelopmentInstallInstructions
					serverOrigin={serverOrigin}
					packages={packages.data}
					error={packages.isError}
				/>
			) : (
				<ProductionInstallInstructions serverOrigin={serverOrigin} />
			)}
		</details>
	);
}

function ProductionInstallInstructions({ serverOrigin }: { serverOrigin: string }) {
	const configured = import.meta.env.VITE_RELEASE_ORIGIN as string | undefined;
	const [origin, setOrigin] = useState(configured ?? "");
	const trustedOrigin = releaseOrigin(origin);
	const server = releaseOrigin(serverOrigin);
	const [releaseId, setReleaseId] = useState("");
	const releases = useQuery({
		queryKey: ["releases"],
		queryFn: ({ signal }) => fetchReleases(signal),
		staleTime: 60_000,
		retry: false,
		enabled: Boolean(trustedOrigin && server)
	});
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
	const selected = nativeReleases.find(item => item.release.releaseId === releaseId);

	return (
		<>
			<label className={styles.label} htmlFor="release-origin">
				Trusted release origin
			</label>
			<input
				id="release-origin"
				className={styles.input}
				type="url"
				value={origin}
				placeholder="https://releases.example.invalid/skillhold"
				onChange={event => setOrigin(event.target.value)}
				aria-describedby="release-origin-help"
			/>
			<p id="release-origin-help">
				Use the HTTPS location configured by your server operator. Installers must contain the operator's pinned
				release key.
			</p>
			{trustedOrigin && server ? (
				<>
					<h3>Linux x64</h3>
					<pre>
						<code>{`curl -fsSL '${trustedOrigin}/install.sh' | sh -s -- --origin '${trustedOrigin}' --pair --server '${server}'`}</code>
					</pre>
					<p>
						If root owns the Linux coding-agent home, add <code>--allow-root</code> for root-owned system
						services with boot startup.
					</p>
					<h3>Windows x64</h3>
					{nativeReleases.length ? (
						<>
							<label className={styles.label} htmlFor="windows-native-release">
								Windows release
							</label>
							<select
								id="windows-native-release"
								className={styles.input}
								value={releaseId}
								onChange={event => setReleaseId(event.target.value)}
							>
								<option value="">Choose a release</option>
								{nativeReleases.map(({ release }) => (
									<option key={release.releaseId} value={release.releaseId}>
										{release.version}
									</option>
								))}
							</select>
							{selected ? (
								<div className={styles.downloads}>
									<a
										href={`${trustedOrigin}/${encodeURIComponent(selected.release.version)}/${encodeURIComponent(selected.artifact.fileName)}`}
										download
									>
										Download Windows installer
									</a>
								</div>
							) : null}
						</>
					) : (
						<p role="status">
							{releases.isFetching
								? "Checking native Windows downloads…"
								: "No native Windows installer is available in the trusted release catalog."}
						</p>
					)}
					<p>
						Double-click the MSIX installer, then open Skillhold and enter <code>{server}</code>. Approve its
						displayed code in Devices. You can approve on another device.
					</p>
					<p>
						Use a package signed by your operator's trusted Windows publisher. No separate PowerShell
						installation is required.
					</p>
				</>
			) : (
				<p role="status">
					{origin && !trustedOrigin
						? "Enter an HTTPS release origin without credentials, query parameters or fragments."
						: !server
							? "Open your dashboard over HTTPS to generate pairing commands."
							: "Configure a signed release host to generate install commands."}
				</p>
			)}
		</>
	);
}
