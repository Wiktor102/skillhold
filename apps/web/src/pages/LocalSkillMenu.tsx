import { useEffect, useId, useRef, useState, type ReactNode } from "react";
import styles from "./LocalSkillMenu.module.css";

export function LocalSkillMenu({ children }: { children: ReactNode }) {
	const [open, setOpen] = useState(false);
	const root = useRef<HTMLDivElement>(null);
	const trigger = useRef<HTMLButtonElement>(null);
	const id = useId();
	useEffect(() => {
		if (!open) return;
		function outside(event: PointerEvent) {
			if (!root.current?.contains(event.target as Node)) setOpen(false);
		}
		function escape(event: KeyboardEvent) {
			if (event.key === "Escape") {
				event.preventDefault();
				setOpen(false);
				trigger.current?.focus();
			}
		}
		document.addEventListener("pointerdown", outside);
		document.addEventListener("keydown", escape);
		return () => {
			document.removeEventListener("pointerdown", outside);
			document.removeEventListener("keydown", escape);
		};
	}, [open]);
	return (
		<div
			ref={root}
			className={styles.root}
			onBlur={event => {
				if (!event.currentTarget.contains(event.relatedTarget)) setOpen(false);
			}}
		>
			<button
				ref={trigger}
				type="button"
				className={styles.trigger}
				aria-label="Skill actions"
				aria-expanded={open}
				aria-controls={id}
				onClick={() => setOpen(value => !value)}
			>
				•••
			</button>
			{open && (
				<div
					id={id}
					className={styles.dropdown}
					onClick={event => {
						if ((event.target as Element).closest("button, a")) {
							setOpen(false);
							trigger.current?.focus();
						}
					}}
				>
					{children}
				</div>
			)}
		</div>
	);
}
