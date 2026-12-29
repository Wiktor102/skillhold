import { useQuery } from "@tanstack/react-query";
import { Link } from "react-router-dom";
import { isRevoked, platformName } from "../api/devices";
import { bootstrapQuery, devicesQuery, onlinePollInterval, releasesQuery } from "../api/queries";
import { CopyBox } from "../components/InstallControls";
import page from "../styles/Page.module.css";
import styles from "./UpdatesPage.module.css";

const project = "https://github.com/Wiktor102/skillhold";

function InstalledVersions() {
	const server = useQuery(bootstrapQuery);
	const devices = useQuery({ ...devicesQuery, refetchInterval: onlinePollInterval });
	const paired = devices.data?.devices.filter(device => !isRevoked(device));
	return (
		<section>
			<h2>Installed versions</h2>
			<dl>
				<div>
					<dt>Server</dt>
					<dd>{server.isPending ? "Loading…" : server.data?.serverVersion.trim() || "Unknown"}</dd>
				</div>
				{paired?.map(device => (
					<div key={device.deviceId}>
						<dt>
							{device.name} <span>{platformName(device.platform)}</span>
						</dt>
						<dd>{device.agentVersion.trim() || "Unknown"}</dd>
					</div>
				))}
			</dl>
			{devices.isPending && <p role="status">Loading devices…</p>}
			{devices.isError ? (
				<p role="alert">
					Couldn’t refresh device versions. <button onClick={() => void devices.refetch()}>Try again</button>
				</p>
			) : paired?.length === 0 ? (
				<p>No paired devices.</p>
			) : (
				paired && <p>Devices show the last version they reported.</p>
			)}
		</section>
	);
}

function CatalogStatus() {
	const catalog = useQuery(releasesQuery);
	if (catalog.isPending) return "Checking catalog…";
	if (catalog.isError) return "Catalog status unknown";
	if (!catalog.data.isConfigured) return "Catalog not configured";
	if (catalog.data.unavailableReason) return "Catalog unavailable";
	return catalog.data.releases.length ? "Catalog configured" : "Catalog empty";
}

export function UpdatesPage() {
	return (
		<div className={styles.page}>
			<header className={page.titleScope}>
				<h1>Updates</h1>
				<p className={page.subline}>
					Compare your versions with{" "}
					<a href={project + "/releases"} target="_blank" rel="noreferrer">
						Skillhold releases
					</a>
					, then choose how to update.
				</p>
			</header>
			<InstalledVersions />
			<section>
				<h2>How to update</h2>
				<details>
					<summary>Server · Docker Compose</summary>
					<ol>
						<li>
							Note the current version and pause all companions. Open the{" "}
							<a
								href={project + "/blob/main/operations/docker-maintenance.md#back-up-the-stopped-server"}
								target="_blank"
								rel="noreferrer"
							>
								backup guide
							</a>{" "}
							and stop the server. Back up and verify the database and full revision store together. Save
							deployment files, TLS material and the current image separately.
						</li>
						<li>
							In <code>.env</code>, set <code>SKILLHOLD_IMAGE</code> to{" "}
							<code>ghcr.io/wiktor102/skillhold-server:VERSION</code>. Replace VERSION with the chosen release
							number without the leading v.
						</li>
						<li>
							From the folder containing <code>compose.yaml</code>, restart the server with the new image.
							<CopyBox value="docker compose up -d --wait" />
						</li>
						<li>
							Sign in again and check the server version here. Check skill history and sync one companion
							before resuming the rest.
						</li>
					</ol>
				</details>
				<details>
					<summary>Windows · MSIX</summary>
					<ol>
						<li>
							On the paired computer, download the newer Windows x64 <code>.msix</code> from{" "}
							<a href={project + "/releases"} target="_blank" rel="noreferrer">
								Skillhold releases
							</a>
							. Use the same publisher and edition as your installed app.
						</li>
						<li>
							Open the package and choose <strong>Update</strong> in App Installer. Leave the existing app
							installed.
						</li>
						<li>
							Launch Skillhold from Start. Once it reconnects, check that the same device reports the new
							version here.
						</li>
					</ol>
				</details>
				<details>
					<summary>Linux · systemd</summary>
					<ol>
						<li>
							Check <Link to="/devices">Devices</Link> first. If no update is offered, download{" "}
							<code>install.sh</code> from the chosen{" "}
							<a href={project + "/releases"} target="_blank" rel="noreferrer">
								Skillhold release
							</a>
							. Save it outside the installation folder.
						</li>
						<li>
							Use the original account and any custom paths for both commands. The installer requires removing
							the old version first. It keeps settings, pairing and data. Run only the block for your
							installation from the download folder.
						</li>
						<li>
							<strong>System service</strong> (as root)
							<CopyBox
								value={
									"sh ./install.sh uninstall --allow-root &&\nsh ./install.sh install --allow-root &&\nsystemctl status skillhold-agent"
								}
							/>
							<strong>Per-user service</strong> (as the enrolled user)
							<CopyBox
								value={
									"sh ./install.sh uninstall &&\nsh ./install.sh install &&\nsystemctl --user status skillhold-agent"
								}
							/>
						</li>
						<li>Check that the service is active and the same device reports the new version here.</li>
					</ol>
				</details>
				<details>
					<summary>
						Devices · Dashboard{" "}
						<span>
							<CatalogStatus />
						</span>
					</summary>
					<ol>
						<li>
							If the catalog is already configured, skip to step 3. For Docker Compose, follow the{" "}
							<a
								href={project + "/blob/main/operations/releasing.md#offer-an-update-to-existing-devices"}
								target="_blank"
								rel="noreferrer"
							>
								signed catalog setup
							</a>
							. In <code>SKILLHOLD_UPDATES_DIR</code>, put the trusted <code>release-public-key.pem</code> at
							the top level and each approved release’s <code>release.json</code> and <code>release.sig</code>{" "}
							in <code>catalog/VERSION</code> without the leading v. Give UID 1654 read access.
						</li>
						<li>
							Place <code>compose.updates.yaml</code> beside <code>compose.yaml</code>. In <code>.env</code>,
							set <code>SKILLHOLD_UPDATES_DIR</code> to that host directory and add{" "}
							<code>COMPOSE_FILE=compose.yaml:compose.updates.yaml</code>. Apply the settings.
							<CopyBox value="docker compose up -d --wait" />
						</li>
						<li>
							Open <Link to="/devices">Devices</Link>. When an update is offered, select{" "}
							<strong>Choose version…</strong>, pick a release and eligible devices, then press{" "}
							<strong>Update</strong> to queue them. For a stable release, use <strong>Update to</strong> on a
							single row.
						</li>
						<li>
							Track progress in Devices. Offline devices update when they reconnect. Check the reported
							versions afterward. Dashboard updates only change device apps.
						</li>
					</ol>
				</details>
			</section>
		</div>
	);
}
