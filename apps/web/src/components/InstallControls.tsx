import { useState } from "react";
import styles from "./InstallInstructions.module.css";
import page from "../pages/DevicesPage.module.css";

export function CopyBox({ value }: { value: string }) {
	const [result, setResult] = useState("");
	return (
		<div className={styles.command}>
			<code>{value}</code>
			<button
				className={page.secondaryButton}
				onClick={async () => {
					try {
						await navigator.clipboard.writeText(value);
						setResult("Copied");
					} catch {
						setResult("Select and copy the text manually.");
					}
				}}
			>
				{result === "Copied" ? result : "Copy"}
			</button>
			{result && result !== "Copied" && <span role="alert">{result}</span>}
		</div>
	);
}
export function WindowsDownload({ url, version }: { url: string; version: string }) {
	return (
		<div className={styles.download}>
			<a className={page.primaryButton} download href={url}>
				Download Skillhold for Windows
			</a>
			<p>Version {version} · 64-bit · Open the file to install</p>
		</div>
	);
}
