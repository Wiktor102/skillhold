import type { ReactNode } from "react";
import styles from "./InstallScreen.module.css";
import page from "../pages/DevicesPage.module.css";

const icons = {
	windows: "M4 5.5 11 4.5V11.5H4ZM13 4.2 20 3.2V11.5H13ZM4 13.5H11V20.5L4 19.5ZM13 13.5H20V21.8L13 20.8Z",
	terminal: "M3 6a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2Zm4 3 3 3-3 3m6 0h4",
	first: "M12 5v14M5 12h14",
	again: "M21 4v6h-6M20.7 10a9 9 0 1 0 .3 4",
	shield: "M12 3l8 3v5c0 5-3.4 8.4-8 10-4.6-1.6-8-5-8-10V6Zm-3.5 9 2.5 2.5 4.5-5",
	list: "M9 6h11M9 12h11M9 18h11M4.5 6h.01M4.5 12h.01M4.5 18h.01",
	help: "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18Zm-2.6-11.4a2.7 2.7 0 1 1 3.9 2.4c-.8.4-1.3 1-1.3 1.9m0 2.9h.01",
	open: "m9 6 6 6-6 6",
	back: "M19 12H5m6-6-6 6 6 6",
	forward: "M5 12h14m-6-6 6 6-6 6",
	done: "m5 12 5 5L20 7"
};
type IconName = keyof typeof icons;

export function Icon({ name }: { name: IconName }) {
	return (
		<svg className={styles.icon} aria-hidden="true" focusable="false" viewBox="0 0 24 24">
			<path d={icons[name]} />
		</svg>
	);
}

// Defined once, so React calls it when a screen opens and not on every render.
function focus(element: HTMLElement | null) {
	element?.focus();
}

export function BackButton({ onClick }: { onClick: () => void }) {
	return (
		<button className={`${page.secondaryButton} ${styles.back}`} onClick={onClick}>
			<Icon name="back" />
			Back
		</button>
	);
}

export function NextButton({ children, onClick, disabled }: { children: string; onClick: () => void; disabled?: boolean }) {
	return (
		<button className={`${page.secondaryButton} ${styles.next}`} disabled={disabled} onClick={onClick}>
			{children}
			<Icon name="forward" />
		</button>
	);
}

export function Screen({
	title,
	children,
	onBack,
	next
}: {
	title: string;
	children: ReactNode;
	onBack?: () => void;
	next?: { label: string; onClick: () => void };
}) {
	return (
		<>
			{/* The button that led here is gone, so move focus to the new screen. */}
			<h3 className={styles.title} tabIndex={-1} ref={focus}>
				{title}
			</h3>
			{children}
			{(onBack || next) && (
				<footer>
					{onBack && <BackButton onClick={onBack} />}
					{next && <NextButton onClick={next.onClick}>{next.label}</NextButton>}
				</footer>
			)}
		</>
	);
}

export function Choices({ options }: { options: { icon: IconName; label: string; onChoose: () => void }[] }) {
	return (
		<div className={styles.choices}>
			{options.map(({ icon, label, onChoose }) => (
				<button key={label} onClick={onChoose}>
					<Icon name={icon} />
					{label}
					<Icon name="open" />
				</button>
			))}
		</div>
	);
}

/** A short aside under the main action. It never holds steps. */
export function Note({
	title,
	children,
	action
}: {
	title: string;
	children: ReactNode;
	action?: { label: string; onClick: () => void };
}) {
	return (
		<aside className={styles.note}>
			<Icon name="shield" />
			<div>
				<strong>{title}</strong>
				<p>{children}</p>
				{action && (
					<button className={page.link} onClick={action.onClick}>
						{action.label}
						<Icon name="forward" />
					</button>
				)}
			</div>
		</aside>
	);
}

export function Disclosure({ icon, title, children }: { icon: "list" | "help"; title: string; children: ReactNode }) {
	return (
		<details className={styles.disclosure}>
			<summary>
				<Icon name={icon} />
				{title}
				<Icon name="open" />
			</summary>
			<div>{children}</div>
		</details>
	);
}

/** Numbered steps with one action on each line. */
export function Steps({ steps }: { steps: { title: string; actions: ReactNode[] }[] }) {
	return (
		<ol className={styles.steps}>
			{steps.map(({ title, actions }) => (
				<li key={title}>
					<strong>{title}</strong>
					{actions.map((action, i) => (
						<span key={i}>{action}</span>
					))}
				</li>
			))}
		</ol>
	);
}

/** The name of a button or option in Windows, drawn so it is easy to spot there. */
export function WindowsControl({ children, option = false }: { children: string; option?: boolean }) {
	return <span className={option ? `${styles.control} ${styles.option}` : styles.control}>{children}</span>;
}
