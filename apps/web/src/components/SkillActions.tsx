import type { ReactNode } from "react";
import { usePopover } from "../hooks/usePopover";
import styles from "./SkillActions.module.css";

export function SkillActions({
	children,
	label = "Skill actions",
	text,
	compact = false
}: {
	children: ReactNode;
	label?: string;
	text?: string;
	compact?: boolean;
}) {
	return (
		<SkillPopover
			label={label}
			compact={compact}
			triggerContent={
				<>
					{!compact && (
						<svg className={styles.actionsIcon} aria-hidden="true" focusable="false" viewBox="0 0 24 24">
							<circle cx="5" cy="12" r="2" />
							<circle cx="12" cy="12" r="2" />
							<circle cx="19" cy="12" r="2" />
						</svg>
					)}
					{text}
				</>
			}
		>
			{children}
		</SkillPopover>
	);
}

export function SkillPopover({
	children,
	label,
	triggerContent,
	hover = false,
	compact = false
}: {
	children: ReactNode;
	label: string;
	triggerContent: ReactNode;
	hover?: boolean;
	compact?: boolean;
}) {
	const { open, setOpen, root, trigger, id, closeToTrigger, onBlur } = usePopover({ ignoreHandledEscape: true });
	return (
		<div
			ref={root}
			className={`${styles.root}${hover ? ` ${styles.information}` : ""}${compact ? ` ${styles.compact}` : ""}`}
			onPointerEnter={event => {
				if (hover && event.pointerType === "mouse") setOpen(true);
			}}
			onPointerLeave={event => {
				if (hover && event.pointerType === "mouse" && !event.currentTarget.querySelector(":focus-visible"))
					setOpen(false);
			}}
			onFocus={event => {
				if (hover && !event.currentTarget.contains(event.relatedTarget) && event.target.matches(":focus-visible"))
					setOpen(true);
			}}
			onBlur={onBlur}
		>
			<button
				ref={trigger}
				type="button"
				className={styles.trigger}
				aria-label={label}
				title={compact ? label : undefined}
				aria-expanded={open}
				aria-controls={id}
				onClick={() => setOpen(value => hover || !value)}
			>
				{triggerContent}
			</button>
			{open && (
				<div
					id={id}
					className={styles.dropdown}
					onClick={event => {
						if ((event.target as Element).closest("button, a")) closeToTrigger();
					}}
				>
					{children}
				</div>
			)}
		</div>
	);
}
