import { useEffect, useId, useRef, useState, type FocusEvent } from "react";

/** A button that opens a panel. Clicking or tabbing away closes it, and so does Escape, which returns to the button. */
export function usePopover({ ignoreHandledEscape = false } = {}) {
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
			if (event.key !== "Escape" || (ignoreHandledEscape && event.defaultPrevented)) return;
			event.preventDefault();
			setOpen(false);
			trigger.current?.focus();
		}
		document.addEventListener("pointerdown", outside);
		document.addEventListener("keydown", escape);
		return () => {
			document.removeEventListener("pointerdown", outside);
			document.removeEventListener("keydown", escape);
		};
	}, [open, ignoreHandledEscape]);
	return {
		open,
		setOpen,
		root,
		trigger,
		id,
		closeToTrigger() {
			setOpen(false);
			trigger.current?.focus();
		},
		onBlur(event: FocusEvent<HTMLElement>) {
			if (!event.currentTarget.contains(event.relatedTarget)) setOpen(false);
		}
	};
}
