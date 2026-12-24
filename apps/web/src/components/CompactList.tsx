import { useId, type CSSProperties, type ReactNode } from "react";
import { Link } from "react-router-dom";
import styles from "./CompactList.module.css";

/**
 * `aligned` turns the list into one grid whose rows are subgrids, so every row shares the same column tracks.
 * The caller sets the tracks through `--compact-columns`; they must end with the `end` and `action` tracks.
 * Each child of `secondary` then becomes its own cell.
 */
export function CompactList({
	children,
	aligned = false,
	className,
	style
}: {
	children: ReactNode;
	aligned?: boolean;
	className?: string;
	style?: CSSProperties;
}) {
	return (
		<ul
			className={[styles.list, aligned && styles.aligned, className].filter(Boolean).join(" ")}
			style={style}
			role="list"
		>
			{children}
		</ul>
	);
}

export function CompactListGroup({
	title,
	meta,
	children,
	headingLevel = 2,
	disclosure
}: {
	title: ReactNode;
	meta?: ReactNode;
	children: ReactNode;
	headingLevel?: 2 | 3;
	disclosure?: { open: boolean; onToggle: () => void };
}) {
	const id = useId();
	const headingId = `${id}-title`;
	const contentId = `${id}-content`;
	const Heading = headingLevel === 2 ? "h2" : "h3";
	const label = (
		<>
			<span id={headingId}>{title}</span>
			{meta != null && <span className={styles.groupMeta}>{meta}</span>}
		</>
	);
	return (
		<section className={styles.group} aria-labelledby={headingId}>
			<Heading className={styles.heading}>
				{disclosure ? (
					<button
						className={styles.toggle}
						type="button"
						aria-expanded={disclosure.open}
						aria-controls={contentId}
						onClick={disclosure.onToggle}
					>
						{label}
					</button>
				) : (
					<span className={styles.groupLabel}>{label}</span>
				)}
			</Heading>
			<div id={contentId} hidden={disclosure?.open === false}>
				{disclosure?.open !== false && children}
			</div>
		</section>
	);
}

export function CompactListRow({
	title,
	description,
	secondary,
	end,
	action,
	to,
	linkState
}: {
	title: ReactNode;
	description?: ReactNode;
	secondary?: ReactNode;
	end?: ReactNode;
	action?: ReactNode;
	to?: string;
	linkState?: unknown;
}) {
	// The title link covers the whole row, so links and buttons in other cells stay valid and clickable.
	return (
		<li className={styles.item}>
			<div className={to ? `${styles.row} ${styles.link}` : styles.row}>
				<div className={styles.primary} data-cell="primary">
					<strong>
						{to ? (
							<Link className={styles.rowLink} to={to} state={linkState}>
								{title}
							</Link>
						) : (
							title
						)}
					</strong>
					{description != null && <div className={styles.description}>{description}</div>}
				</div>
				{secondary != null && (
					<div className={styles.secondary} data-cell="secondary">
						{secondary}
					</div>
				)}
				{end != null && (
					<div className={styles.end} data-cell="end">
						{end}
					</div>
				)}
				{action != null && (
					<div className={styles.action} data-cell="action">
						{action}
					</div>
				)}
			</div>
		</li>
	);
}

export function CompactListStatus({ children, tone }: { children: ReactNode; tone?: "good" | "warning" | "danger" }) {
	return (
		<span className={styles.status} data-tone={tone}>
			{tone && <span className={styles.dot} aria-hidden="true" />}
			<span className={styles.statusLabel}>{children}</span>
		</span>
	);
}
