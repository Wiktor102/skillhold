import styles from "./ComputerChip.module.css";

/**
 * One computer in a skill's summary line. Solid: it follows the shared skill, with a dot for online or offline.
 * Dashed: it keeps its own version. "more" counts computers left out of the line.
 */
export function ComputerChip({
	name,
	kind = "shared",
	online = false,
	attention = false,
	title
}: {
	name: string;
	kind?: "shared" | "local" | "more";
	online?: boolean;
	attention?: boolean;
	title?: string;
}) {
	return (
		<span
			className={styles.chip}
			data-kind={kind}
			data-attention={attention || undefined}
			title={title}
			aria-label={title}
			role={title ? "img" : undefined}
		>
			{kind === "shared" && <span className={styles.dot} data-online={online || undefined} aria-hidden="true" />}
			<span className={styles.label}>{name}</span>
		</span>
	);
}

export function StatusDot({ online }: { online: boolean }) {
	return <span className={styles.dot} data-online={online || undefined} aria-hidden="true" />;
}
