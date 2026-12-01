import { useId, type ReactNode } from "react";
import { Link } from "react-router-dom";
import styles from "./CompactList.module.css";

export function CompactList({ children }: { children: ReactNode }) {
	return (
		<ul className={styles.list} role="list">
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
	to,
	linkState
}: {
	title: ReactNode;
	description?: ReactNode;
	secondary?: ReactNode;
	end?: ReactNode;
	to?: string;
	linkState?: unknown;
}) {
	const content = (
		<>
			<div className={styles.primary}>
				<strong>{title}</strong>
				{description != null && <div className={styles.description}>{description}</div>}
			</div>
			{secondary != null && <div className={styles.secondary}>{secondary}</div>}
			{end != null && <div className={styles.end}>{end}</div>}
		</>
	);
	return (
		<li className={styles.item}>
			{to ? (
				<Link className={`${styles.row} ${styles.link}`} to={to} state={linkState}>
					{content}
				</Link>
			) : (
				<div className={styles.row}>{content}</div>
			)}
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
