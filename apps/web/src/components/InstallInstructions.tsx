import { useState } from "react";
import styles from "./InstallInstructions.module.css";

import { releaseOrigin } from "./releaseOrigin";
import { useDevelopment } from "../hooks/useDevelopment";
import { DevelopmentInstallInstructions } from "./DevelopmentInstallInstructions";

export function InstallInstructions({ serverOrigin = window.location.origin }: { serverOrigin?: string }) {
	const { isDevelopment, packages } = useDevelopment();
	return isDevelopment ? (
		<DevelopmentInstallInstructions serverOrigin={serverOrigin} packages={packages.data} error={packages.isError} />
	) : (
		<ProductionInstallInstructions serverOrigin={serverOrigin} />
	);
}

function ProductionInstallInstructions({ serverOrigin }: { serverOrigin: string }) {
	const configured = import.meta.env.VITE_RELEASE_ORIGIN as string | undefined;
	const [origin, setOrigin] = useState(configured ?? "");
	const trustedOrigin = releaseOrigin(origin);
	const server = releaseOrigin(serverOrigin);

	return (
		<details className={styles.panel}>
			<summary>Install on a computer</summary>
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
					<h3>Windows x64 · PowerShell 7.4+</h3>
					<pre>
						<code>{`& ([scriptblock]::Create((Invoke-WebRequest '${trustedOrigin}/install.ps1').Content)) -Origin '${trustedOrigin}' -Server '${server}'`}</code>
					</pre>
					<p>Run the command on that computer, then approve its displayed code below.</p>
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
		</details>
	);
}
