import type { ReactNode } from "react";
import styles from "./SkillHeader.module.css";

/** The skill page's header card: name and menu, description, then where the skill lives. Shared and local skills use it. */
export function SkillHeader({
	title,
	description,
	menu,
	children
}: {
	title: string;
	description?: string | null;
	menu?: ReactNode;
	children?: ReactNode;
}) {
	return (
		<header className={styles.card}>
			<div className={styles.titleRow}>
				<h1>{title}</h1>
				{menu && <div className={styles.menu}>{menu}</div>}
			</div>
			{description && <p className={styles.description}>{description}</p>}
			{children}
		</header>
	);
}

/** One line under the description: where the skill lives and what you can do about it. Items are separated by dots. */
export function SkillSummary({ children }: { children: ReactNode }) {
	return <div className={styles.summary}>{children}</div>;
}
